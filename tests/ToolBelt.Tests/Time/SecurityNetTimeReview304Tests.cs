using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using ToolBelt.Net;
using ToolBelt.Security;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Time
{
    /// <summary>Round 304 review regressions (security, net, time, nineteenth pass): each failed on the code before its fix.</summary>
    public sealed class SecurityNetTimeReview304Tests
    {
        // ---- Host names ----

        // Windows cuts a name at a NUL, so "localhost\0.example.com" resolved to this machine and PortCheck and
        // TcpLineClient connected to a loopback listener: a caller that vetted the name was sent somewhere else.
        public void HostInfoPortCheckTcpLineClient_HostWithNul_ThrowsArgumentExceptionNamingHost()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                foreach (string host in new[] { "localhost\0.example.com", "127.0.0.1\0.example.com" })
                {
                    Check.Equal("host", Check.Throws<ArgumentException>(() => HostInfo.Resolve(host, TimeSpan.FromSeconds(5))).ParamName);
                    Check.Equal("host", Check.Throws<ArgumentException>(() => PortCheck.IsReachable(host, port, TimeSpan.FromSeconds(5))).ParamName);
                    Check.Equal("host", Check.Throws<ArgumentException>(() => new TcpLineClient(host, port, TimeSpan.FromSeconds(5)).Dispose()).ParamName);
                }
                Check.False(listener.Pending(), "a connection was made");
            }
            finally { listener.Stop(); }
        }

        // ---- Connecting under a short timeout ----

        // Round 303's 250 ms between addresses was not capped by the time left, so under a timeout of 250 ms or less
        // "localhost" never got past the refused ::1 (which Windows takes about 2 s to refuse) to a service on 127.0.0.1.
        public void PortCheckAndTcpLineClient_Localhost_ListenerOnIpv4Only_ReachedWithinATimeoutUnder250Ms()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                // Three tries each: under heavy load one 200 ms budget can be spent before the connect; the bug spent
                // every one on ::1.
                bool reached = false;
                for (int i = 0; i < 3 && !reached; i++) reached = PortCheck.IsReachable("localhost", port, TimeSpan.FromMilliseconds(200));
                Check.True(reached, "PortCheck");
                for (int i = 0; ; i++)
                {
                    try { using (new TcpLineClient("localhost", port, TimeSpan.FromMilliseconds(200))) { } break; }
                    catch (Exception) when (i < 2) { }
                }
            }
            finally { listener.Stop(); }
        }

        // ---- TcpLineClient ----

        private sealed class ThrowingEncoding : UTF8Encoding
        {
            public override int GetMaxCharCount(int byteCount) => throw new NotSupportedException("no max char count");
        }

        // The encoding was set up after the connect, so an encoding that threw there left the connected socket open, with
        // no object to dispose it: the server's read waited instead of seeing the connection close.
        public void TcpLineClient_EncodingThrows_LeavesNoConnectionOpen()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                Check.Throws<NotSupportedException>(() => new TcpLineClient("127.0.0.1", port, TimeSpan.FromSeconds(5), null, null, new ThrowingEncoding()));
                Thread.Yield();
                if (!SpinWait.SpinUntil(listener.Pending, 300)) return;   // never connected: nothing left open
                using (TcpClient server = listener.AcceptTcpClient())
                {
                    server.ReceiveTimeout = 2000;
                    int read;
                    try { read = server.GetStream().Read(new byte[1], 0, 1); }
                    catch (IOException ex) when (ex.InnerException is SocketException se && se.SocketErrorCode == SocketError.ConnectionReset) { read = 0; }
                    Check.Equal(0, read);
                }
            }
            finally { listener.Stop(); }
        }

        // ---- HttpDownload ----

        // A destination the file system refuses ("a|b", "a?b") was found only at the first write: the request went out and
        // the body came back first, then IOException with no parameter name. Nothing is sent now.
        public void HttpDownload_DestinationWithInvalidCharacter_ThrowsBeforeTheRequest()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            string dir = Path.Combine(Path.GetTempPath(), "tb304-" + Guid.NewGuid().ToString("N"));
            try
            {
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                foreach (string name in new[] { "a|b", "a?b", "a*b", "a<b", "a>b", "a\"b" })
                {
                    using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
                    {
                        Exception? thrown = null;
                        string destination = dir + Path.DirectorySeparatorChar + name;   // Path.Combine refuses these on .NET Framework
                        try { HttpDownload.ToFileAsync("http://127.0.0.1:" + port + "/f", destination, null, cts.Token).GetAwaiter().GetResult(); }
                        catch (Exception ex) { thrown = ex; }
                        Check.True(thrown is ArgumentException, name + ": " + (thrown?.GetType().Name ?? "nothing thrown"));
                        Check.Equal("destinationPath", ((ArgumentException)thrown!).ParamName);
                    }
                    Check.False(listener.Pending(), name + ": a request was made");
                }
            }
            finally
            {
                listener.Stop();
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

#if !NETFRAMEWORK   // AuthenticatedEncryption is net8.0-only (AES-GCM)
        // ---- AuthenticatedEncryption ----

        // The key was checked after the plaintext or message (after encoding a whole string plaintext), and
        // DecryptDetached checked the plaintext's length before the tag's: each reported a later parameter.
        public void AuthenticatedEncryption_Arguments_ReportedInParameterOrder()
        {
            Check.Equal("key", Check.Throws<ArgumentNullException>(() => AuthenticatedEncryption.Encrypt(null!, (byte[])null!)).ParamName);
            Check.Equal("key", Check.Throws<ArgumentNullException>(() => AuthenticatedEncryption.Encrypt(null!, "\uD800")).ParamName);
            Check.Equal("key", Check.Throws<ArgumentNullException>(() => AuthenticatedEncryption.Encrypt(null!, (string)null!)).ParamName);
            Check.Equal("key", Check.Throws<ArgumentNullException>(() => AuthenticatedEncryption.Decrypt(null!, null!)).ParamName);
            Check.Equal("tag", Check.Throws<ArgumentException>(() => AuthenticatedEncryption.DecryptDetached(
                new byte[32], new byte[AuthenticatedEncryption.NonceSize], new byte[4], new byte[5], new byte[3])).ParamName);
            Check.Equal("plaintext", Check.Throws<ArgumentException>(() => AuthenticatedEncryption.DecryptDetached(
                new byte[32], new byte[AuthenticatedEncryption.NonceSize], new byte[4], new byte[16], new byte[3])).ParamName);
            Check.Equal("plaintext", Check.Throws<ArgumentNullException>(() => AuthenticatedEncryption.Encrypt(new byte[32], (byte[])null!)).ParamName);
        }
#endif
    }
}
