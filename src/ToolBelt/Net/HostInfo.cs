// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace ToolBelt.Net
{
    /// <summary>A network interface's name, addresses and hardware (MAC) address.</summary>
    public sealed class InterfaceInfo
    {
        internal InterfaceInfo(string name, IReadOnlyList<IPAddress> addresses, string? macAddress, bool isUp)
        {
            Name = name; Addresses = addresses; MacAddress = macAddress; IsUp = isUp;
        }

        public string Name { get; }
        public IReadOnlyList<IPAddress> Addresses { get; }
        public string? MacAddress { get; }
        public bool IsUp { get; }
    }

    /// <summary>
    /// Local host and interface information, and DNS resolution with a real timeout — the framework's own
    /// resolve has no usable timeout, a frequently painful gap.
    /// </summary>
    public static class HostInfo
    {
        /// <summary>The local machine's host name.</summary>
        public static string LocalHostName => Dns.GetHostName();

        /// <summary>The IP addresses of the local host.</summary>
        public static IReadOnlyList<IPAddress> LocalAddresses() => Dns.GetHostAddresses(Dns.GetHostName());

        /// <summary>Resolves <paramref name="host"/> to addresses, throwing <see cref="TimeoutException"/> if it takes too long.</summary>
        public static IReadOnlyList<IPAddress> Resolve(string host, TimeSpan timeout)
        {
            if (host is null) throw new ArgumentNullException(nameof(host));
            // The DNS API takes "" as this machine, so an empty host resolved to the local addresses (LocalAddresses is
            // the way to ask for those).
            if (host.Trim().Length == 0) throw new ArgumentException("The host is empty.", nameof(host));
            // Windows cuts a name at a NUL, so "localhost\0.example.com" resolved (and connected) to this machine: a caller
            // that vetted the name was sent somewhere else.
            if (host.IndexOf('\0') >= 0) throw new ArgumentException("The host contains a NUL character.", nameof(host));
            if (timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout), timeout, "Timeout must be positive.");

            Task<IPAddress[]> lookup;
            bool completed;
            try
            {
                lookup = Dns.GetHostAddressesAsync(host);
                completed = lookup.Wait(WaitMilliseconds(timeout));
            }
            catch (AggregateException ex)
            {
                throw BadHost(ex) ?? ex.GetBaseException(); // surface the real DNS error (e.g. SocketException), not the wrapper
            }
            catch (ArgumentException ex) when (BadHost(ex) is Exception bad)
            {
                throw bad;
            }
            if (!completed)
            {
                _ = lookup.ContinueWith(t => { _ = t.Exception; }, TaskScheduler.Default);
                throw new TimeoutException($"DNS resolution of '{host}' timed out.");
            }
            return lookup.Result;
        }

        // The DNS API names its parameter hostName (a name over 255 characters, say); the caller's is host.
        private static Exception? BadHost(Exception ex)
        {
            Exception e = ex is AggregateException a ? a.GetBaseException() : ex;
            // .NET Framework names it hostNameOrAddress ("0.0.0.0", say).
            if (!(e is ArgumentException arg) || (arg.ParamName != "hostName" && arg.ParamName != "hostNameOrAddress")) return null;
            return e is ArgumentOutOfRangeException
                ? new ArgumentOutOfRangeException("host", arg.Message)
                : new ArgumentException(arg.Message, "host", arg);
        }

        // Rounds up to whole milliseconds; anything past int.MaxValue ms (about 24.8 days) waits indefinitely.
        private static int WaitMilliseconds(TimeSpan timeout)
        {
            double ms = Math.Ceiling(timeout.TotalMilliseconds);
            return ms >= int.MaxValue ? Timeout.Infinite : (int)ms;
        }

        /// <summary>Enumerates the machine's network interfaces with their addresses and MAC.</summary>
        public static IReadOnlyList<InterfaceInfo> Interfaces()
        {
            var result = new List<InterfaceInfo>();
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                var addresses = new List<IPAddress>();
                foreach (UnicastIPAddressInformation ua in nic.GetIPProperties().UnicastAddresses)
                    addresses.Add(ua.Address);

                string? mac = null;
                byte[] macBytes = nic.GetPhysicalAddress().GetAddressBytes();
                if (macBytes.Length > 0) mac = BitConverter.ToString(macBytes); // AA-BB-CC-...

                result.Add(new InterfaceInfo(nic.Name, addresses, mac, nic.OperationalStatus == OperationalStatus.Up));
            }
            return result;
        }
    }
}
