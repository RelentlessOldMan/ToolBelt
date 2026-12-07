using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using ToolBelt.Net;
using ToolBelt.Security;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Time
{
    /// <summary>Round 303 review regressions (security, net, time, eighteenth pass): each failed on the code before its fix.</summary>
    public sealed class SecurityNetTimeReview303Tests
    {
        // ---- Connecting to a host with more than one address ----

        // Rounds 301 and 302 tried every address at once, so a server listening on both ::1 and 127.0.0.1 got two
        // connections for every PortCheck and TcpLineClient against "localhost", one of them dropped at once. The next
        // address now starts only when the one before fails or has run 250 ms.
        public void PortCheckAndTcpLineClient_Localhost_ServerOnBothFamilies_GetsOneConnection()
        {
            if (!Socket.OSSupportsIPv6) return;
            IPAddress[] local = Dns.GetHostAddresses("localhost");
            if (!local.Any(a => a.AddressFamily == AddressFamily.InterNetwork) || !local.Any(a => a.AddressFamily == AddressFamily.InterNetworkV6)) return;
            TcpListener? v6 = null, v4 = null;
            for (int attempt = 0; attempt < 20 && v4 is null; attempt++)
            {
                v6 = new TcpListener(IPAddress.IPv6Loopback, 0);
                v6.Start();
                v4 = new TcpListener(IPAddress.Loopback, ((IPEndPoint)v6.LocalEndpoint).Port);
                try { v4.Start(); }
                catch (SocketException) { v4 = null; v6.Stop(); }
            }
            if (v4 is null) return;   // no port free on both families: nothing to check
            try
            {
                int port = ((IPEndPoint)v6!.LocalEndpoint).Port;
                Check.True(PortCheck.IsReachable("localhost", port, TimeSpan.FromSeconds(5)));
                Check.Equal(1, Drain(v6, v4));
                using (new TcpLineClient("localhost", port, TimeSpan.FromSeconds(5)))
                    Check.Equal(1, Drain(v6, v4));
            }
            finally { v6!.Stop(); v4.Stop(); }
        }

        // Counts and closes the connections the two listeners have queued, after giving a late one time to arrive.
        private static int Drain(TcpListener a, TcpListener b)
        {
            System.Threading.Tasks.Task.Delay(400).Wait();
            int n = 0;
            foreach (TcpListener l in new[] { a, b })
                while (l.Pending()) { l.AcceptTcpClient().Dispose(); n++; }
            return n;
        }

        // .NET Framework names the DNS API's parameter hostNameOrAddress: "0.0.0.0" came out under that name from
        // HostInfo.Resolve and the TcpLineClient constructor, and PortCheck answered false where .NET throws.
        public void HostInfoPortCheckTcpLineClient_AnyAddress_ThrowsArgumentExceptionNamingHost()
        {
            var calls = new (string Name, Action Call)[]
            {
                ("HostInfo.Resolve", () => HostInfo.Resolve("0.0.0.0", TimeSpan.FromSeconds(5))),
                ("PortCheck.IsReachable", () => PortCheck.IsReachable("0.0.0.0", 80, TimeSpan.FromSeconds(5))),
                ("TcpLineClient", () => new TcpLineClient("0.0.0.0", 80, TimeSpan.FromSeconds(5)).Dispose()),
            };
            foreach (var (name, call) in calls)
            {
                Exception? thrown = null;
                try { call(); }
                catch (Exception ex) { thrown = ex; }
                Check.True(thrown is ArgumentException, name + " threw " + (thrown?.GetType().Name ?? "nothing"));
                Check.Equal("host", ((ArgumentException)thrown!).ParamName);
            }
        }

        // ---- TcpLineClient decoding ----

        // A U+FEFF after undecodable bytes was taken for a byte order mark and dropped, because only decoded characters
        // ended the start of the stream: with a strict UTF-8 and MaxLineLength 3, FF U+FEFF "ab" is four characters, too
        // long, but was reported as a bad line of three.
        public void TcpLineClient_FeffAfterBadBytes_IsNotABom()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                using (var client = new TcpLineClient("127.0.0.1", port, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5), null, new UTF8Encoding(false, true)))
                using (TcpClient server = listener.AcceptTcpClient())
                {
                    client.MaxLineLength = 3;
                    byte[] bytes = { 0xFF, 0xEF, 0xBB, 0xBF, (byte)'a', (byte)'b', (byte)'\n', (byte)'o', (byte)'k', (byte)'\n' };
                    server.GetStream().Write(bytes, 0, bytes.Length);
                    Check.Throws<InvalidDataException>(() => client.ReadLine());
                    Check.Equal("ok", client.ReadLine());
                }
            }
            finally { listener.Stop(); }
        }

        // ---- Paths ----

        // Only null and "" were refused: a blank or malformed path failed inside FileStream, with ParamName null on .NET
        // Framework and an IOException on .NET.
        public void Hashing_FileOverloads_BlankOrMalformedPath_ThrowsArgumentExceptionNamingPath()
        {
            foreach (string p in new[] { "   ", "a|b", "a\0b" })
            {
                Check.Equal("path", Check.Throws<ArgumentException>(() => Hashing.Sha256File(p)).ParamName);
                Check.Equal("path", Check.Throws<ArgumentException>(() => Hashing.Sha512File(p)).ParamName);
            }
        }

#if !NETFRAMEWORK   // SecretsFile is net8.0-only (AES-GCM)
        // File.Exists is false for a path that can't name a file, so LoadOrCreate returned an empty store and only the
        // first save failed, as it once did for a folder; Load refuses the same paths.
        public void SecretsFile_LoadOrCreate_PathThatCantNameAFile_ThrowsArgumentException()
        {
            foreach (string p in new[] { "", "   ", "a\0b", "a|b" })
                Check.Equal("path", Check.Throws<ArgumentException>(() => SecretsFile.LoadOrCreate(p, "pass")).ParamName);
        }
#endif
    }
}
