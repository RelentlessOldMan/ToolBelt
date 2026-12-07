// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace ToolBelt.Net
{
    /// <summary>
    /// TCP port helpers: test whether a port is accepting connections within a timeout, and find a free
    /// local port. The second is what test fixtures need to avoid hard-coding ports.
    /// </summary>
    public static class PortCheck
    {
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

        /// <summary>True if a TCP connection to <paramref name="host"/>:<paramref name="port"/> succeeds within <paramref name="timeout"/>.</summary>
        public static bool IsReachable(string host, int port, TimeSpan timeout)
        {
            if (host is null) throw new ArgumentNullException(nameof(host));
            // An empty host was a connect failure caught below, so false: a caller's mistake read as "unreachable".
            if (host.Trim().Length == 0) throw new ArgumentException("The host is empty.", nameof(host));
            // Windows cuts a name at a NUL, so "localhost\0.example.com" resolved (and connected) to this machine: a caller
            // that vetted the name was sent somewhere else.
            if (host.IndexOf('\0') >= 0) throw new ArgumentException("The host contains a NUL character.", nameof(host));
            // Port 0 is not one a connection can be made to: it was accepted, and answered false as though closed.
            if (port < 1 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port), port, "Port must be in [1, 65535].");
            if (timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout), timeout, "Timeout must be positive.");

            var clock = Stopwatch.StartNew();
            int wait = WaitMilliseconds(timeout);
            Task<IPAddress[]> resolve;
            try
            {
                resolve = Dns.GetHostAddressesAsync(host);   // may throw before it returns a task
                if (!resolve.Wait(wait)) { Observe(resolve); return false; }
            }
            // A host the DNS API refuses (one over 255 characters) is a caller's mistake, not "unreachable".
            catch (Exception ex) when (BadHost(ex) is Exception bad) { throw bad; }
            catch { return false; } // DNS failure surfaces here

            // The addresses are tried in turn, each started when the one before fails or AttemptDelayMs after it started
            // (RFC 8305's connection attempt delay). One at a time, "localhost" spent about 2 s on a refused ::1 before
            // trying 127.0.0.1, so a listener on IPv4 loopback alone was reported unreachable within a shorter timeout; all
            // at once, a server listening on both made two connections for every check.
            IPAddress[] addresses = resolve.Result;
            var clients = new List<TcpClient>(addresses.Length);
            var connects = new List<Task>(addresses.Length);
            var owners = new List<TcpClient>(addresses.Length);
            int next = 0;
            long nextStart = 0;
            // Capped at an equal share of the time left: a fixed 250 ms left no time for 127.0.0.1 under a connect timeout of
            // 250 ms or less, so "localhost" still missed a service on IPv4 loopback alone.
            long attemptDelay = wait == Timeout.Infinite || addresses.Length == 0
                ? AttemptDelayMs
                : Math.Min(AttemptDelayMs, Math.Max(0, wait - clock.ElapsedMilliseconds) / addresses.Length);
            try
            {
                while (true)
                {
                    long left = wait == Timeout.Infinite ? long.MaxValue : wait - clock.ElapsedMilliseconds;
                    if (left <= 0) return false;
                    if (next < addresses.Length && (connects.Count == 0 || clock.ElapsedMilliseconds >= nextStart))
                    {
                        TcpClient client = NewClient();
                        clients.Add(client);
                        try { connects.Add(client.ConnectAsync(addresses[next], port)); owners.Add(client); }
                        catch (Exception ex) when (!(ex is OutOfMemoryException)) { } // an address this socket can't reach
                        next++;
                        nextStart = clock.ElapsedMilliseconds + attemptDelay;
                        continue;
                    }
                    if (connects.Count == 0) return false;
                    long slice = next < addresses.Length ? Math.Min(left, Math.Max(0, nextStart - clock.ElapsedMilliseconds)) : left;
                    int done = Task.WaitAny(connects.ToArray(), slice == long.MaxValue ? Timeout.Infinite : (int)slice);
                    if (done < 0) continue;
                    if (connects[done].Status == TaskStatus.RanToCompletion && owners[done].Connected) return true;
                    Observe(connects[done]);
                    connects.RemoveAt(done);
                    owners.RemoveAt(done);
                    nextStart = 0;   // a refused address starts the next at once
                }
            }
            finally
            {
                foreach (Task t in connects) Observe(t);
                foreach (TcpClient c in clients) c.Dispose();
            }
        }

        // How long an attempt runs before the next address is tried alongside it (RFC 8305 recommends 250 ms).
        private const int AttemptDelayMs = 250;

        // Observes a task's eventual fault so it is not an unobserved task exception.
        private static void Observe(Task task) => _ = task.ContinueWith(t => { _ = t.Exception; }, TaskScheduler.Default);

        // On .NET Framework a plain TcpClient is IPv4-only (connecting to "::1" throws); a dual-mode IPv6 socket reaches
        // both families, as the default one does on .NET Core.
        private static TcpClient NewClient()
            => Socket.OSSupportsIPv6 ? new TcpClient(AddressFamily.InterNetworkV6) { Client = { DualMode = true } } : new TcpClient();

        /// <summary>Reserves and releases an ephemeral loopback port, returning the number that was free.</summary>
        public static int FindFreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
            finally { listener.Stop(); }
        }
    }
}
