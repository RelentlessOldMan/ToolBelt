using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using ToolBelt.Net;
using ToolBelt.Security;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Time
{
    /// <summary>Round 301 review regressions (security, net, time, sixteenth pass): each failed on the code before its fix.</summary>
    public sealed class SecurityNetTimeReview301Tests
    {
        // ---- PortCheck ----

        // The addresses were tried one at a time: "localhost" spent about 2 s on a refused ::1 before trying 127.0.0.1, so a
        // listener on IPv4 loopback alone was reported unreachable within 1.5 s though 127.0.0.1 answered at once.
        public void PortCheck_Localhost_ListenerOnIpv4Only_IsReachableWithinAShortTimeout()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                var clock = Stopwatch.StartNew();
                Check.True(PortCheck.IsReachable("localhost", port, TimeSpan.FromSeconds(1)), "took " + clock.ElapsedMilliseconds + " ms");
            }
            finally { listener.Stop(); }
        }

        public void PortCheck_Localhost_ListenerOnIpv6Only_IsReachableWithinAShortTimeout()
        {
            if (!Socket.OSSupportsIPv6) return;
            var listener = new TcpListener(IPAddress.IPv6Loopback, 0);
            listener.Start();
            try
            {
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                Check.True(PortCheck.IsReachable("localhost", port, TimeSpan.FromSeconds(1)));
            }
            finally { listener.Stop(); }
        }

        // Guard: a closed port is still unreachable, and with every address tried at once a long timeout isn't spent.
        public void PortCheck_Localhost_ClosedPort_IsUnreachable()
        {
            int port = PortCheck.FindFreePort();
            var clock = Stopwatch.StartNew();
            Check.False(PortCheck.IsReachable("localhost", port, TimeSpan.FromSeconds(20)));
            Check.True(clock.ElapsedMilliseconds < 15000, "took " + clock.ElapsedMilliseconds + " ms");
            clock.Restart();
            Check.False(PortCheck.IsReachable("localhost", port, TimeSpan.FromMilliseconds(300)));
            Check.True(clock.ElapsedMilliseconds < 5000, "took " + clock.ElapsedMilliseconds + " ms");
        }

        // ---- Hashing ----

        // A hash the platform doesn't support threw PlatformNotSupportedException with no parameter name on .NET 8 (SHA3-256
        // on a Windows build without SHA-3), where the docs and .NET Framework give ArgumentException naming algorithm.
        public void Hashing_CreateIncremental_UnsupportedName_ThrowsArgumentException()
        {
            foreach (string n in new[] { "SHA3-256", "SHA3-384", "SHA3-512" })
            {
                Exception? thrown = null;
                try { using (Hashing.CreateIncremental(new HashAlgorithmName(n))) { } }   // supported here: nothing to check
                catch (Exception ex) { thrown = ex; }
                if (thrown is null) continue;
                Check.Equal(typeof(ArgumentException), thrown.GetType());
                Check.Equal("algorithm", ((ArgumentException)thrown).ParamName);
            }
        }

#if !NETFRAMEWORK   // AuthenticatedEncryption is net8.0-only (AES-GCM)
        // ---- AuthenticatedEncryption ----

        // A plaintext within 28 bytes of the largest array threw OutOfMemoryException making nonce ‖ ciphertext ‖ tag;
        // CryptoRandom and KeyDerivation answer the same limit with an argument exception.
        public void AuthenticatedEncryption_Encrypt_PlaintextTooLongForTheMessage_ThrowsArgumentException()
        {
            byte[] big;
            try { big = new byte[0x7FFFFFC7 - AuthenticatedEncryption.NonceSize - AuthenticatedEncryption.TagSize + 1]; }
            catch (OutOfMemoryException) { return; }   // no room for the input itself: nothing to check
            try
            {
                var ex = Check.Throws<ArgumentException>(() => AuthenticatedEncryption.Encrypt(new byte[32], big));
                Check.Equal("plaintext", ex.ParamName);
            }
            finally
            {
                big = null!;
                GC.Collect();
            }
        }
#endif
    }
}
