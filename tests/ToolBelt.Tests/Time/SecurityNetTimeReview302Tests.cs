using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using ToolBelt.Net;
using ToolBelt.Security;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Time
{
    /// <summary>Round 302 review regressions (security, net, time, seventeenth pass): each failed on the code before its fix.</summary>
    public sealed class SecurityNetTimeReview302Tests
    {
        // ---- TcpLineClient ----

        // The addresses were tried one at a time, as PortCheck's were before round 301: "localhost" spent about 2 s on a
        // refused ::1 before trying 127.0.0.1, so a service on IPv4 loopback alone timed out under a 1 s connect timeout.
        public void TcpLineClient_Localhost_ListenerOnIpv4Only_ConnectsWithinAShortTimeout()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                using (var client = new TcpLineClient("localhost", port, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5)))
                using (TcpClient server = listener.AcceptTcpClient())
                {
                    byte[] line = System.Text.Encoding.ASCII.GetBytes("hello\n");
                    server.GetStream().Write(line, 0, line.Length);
                    Check.Equal("hello", client.ReadLine());
                }
            }
            finally { listener.Stop(); }
        }

        public void TcpLineClient_Localhost_ListenerOnIpv6Only_Connects()
        {
            if (!Socket.OSSupportsIPv6) return;
            var listener = new TcpListener(IPAddress.IPv6Loopback, 0);
            listener.Start();
            try
            {
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                using (new TcpLineClient("localhost", port, TimeSpan.FromSeconds(1))) { }
            }
            finally { listener.Stop(); }
        }

        // Guard: a closed port still fails as refused, not as a timeout, once every address has refused.
        public void TcpLineClient_Localhost_ClosedPort_ThrowsSocketException()
        {
            int port = PortCheck.FindFreePort();
            Check.Throws<SocketException>(() => new TcpLineClient("localhost", port, TimeSpan.FromSeconds(20)));
        }

        // ---- Hashing and Hmac ----

#if NET   // the finalization count is .NET's
        // The hash object was made before the argument check, so a null argument left it undisposed for the finalizer:
        // 2,000 calls left 2,000 objects waiting, where the file overloads (fixed in round 192) left none.
        public void HashingAndHmac_NullArgument_LeaveNothingToFinalize()
        {
            var calls = new (string Name, Action Call)[]
            {
                ("Sha256(byte[])", () => Hashing.Sha256((byte[])null!)),
                ("Sha256(Stream)", () => Hashing.Sha256((Stream)null!)),
                ("Sha384(byte[])", () => Hashing.Sha384((byte[])null!)),
                ("Sha384(Stream)", () => Hashing.Sha384((Stream)null!)),
                ("Sha512(byte[])", () => Hashing.Sha512((byte[])null!)),
                ("Sha512(Stream)", () => Hashing.Sha512((Stream)null!)),
                ("Md5", () => Hashing.Md5(null!)),
                ("Hmac.Sha256", () => Hmac.Sha256(new byte[16], (byte[])null!)),
                ("Hmac.Sha384", () => Hmac.Sha384(new byte[16], null!)),
                ("Hmac.Sha512", () => Hmac.Sha512(new byte[16], null!)),
            };
            foreach (var (name, call) in calls)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                for (int i = 0; i < 2000; i++) Check.Throws<ArgumentNullException>(call);
                GC.Collect();
                long pending = GC.GetGCMemoryInfo(GCKind.Any).FinalizationPendingCount;
                Check.True(pending < 1000, name + ": " + pending + " objects waiting for the finalizer");
            }
        }
#endif

        // A null key with a bad text was reported as the text; Verify reported a null expectedMac before a null key or data.
        public void Hmac_NullArguments_ReportedInParameterOrder()
        {
            Check.Equal("key", Check.Throws<ArgumentNullException>(() => Hmac.Sha256(null!, "\uD800")).ParamName);
            Check.Equal("key", Check.Throws<ArgumentNullException>(() => Hmac.Sha256(null!, (string)null!)).ParamName);
            Check.Equal("key", Check.Throws<ArgumentNullException>(() => Hmac.Verify(null!, null!, null!)).ParamName);
            Check.Equal("data", Check.Throws<ArgumentNullException>(() => Hmac.Verify(new byte[16], null!, null!)).ParamName);
            Check.Equal("expectedMac", Check.Throws<ArgumentNullException>(() => Hmac.Verify(new byte[16], new byte[1], null!)).ParamName);
            Check.Equal("text", Check.Throws<ArgumentException>(() => Hmac.Sha256(new byte[16], "\uD800")).ParamName);
        }

        // ---- ConstantTime ----

        // Any argument type but byte[] or string bound silently to the inherited object.Equals(object, object): two
        // ArraySegment<byte> with the same contents compared false, and not in fixed time. It is now a compile error.
        public void ConstantTime_ObjectEquals_IsHiddenAsACompileError()
        {
            MethodInfo? m = typeof(ConstantTime).GetMethod("Equals", BindingFlags.Public | BindingFlags.Static, null,
                new[] { typeof(object), typeof(object) }, null);
            Check.True(m != null, "ConstantTime does not hide object.Equals(object, object)");
            var obsolete = m!.GetCustomAttribute<ObsoleteAttribute>();
            Check.True(obsolete != null && obsolete.IsError, "the hiding method is not an obsolete error");
            var ex = Check.Throws<TargetInvocationException>(() => m!.Invoke(null, new object[] { new ArraySegment<byte>(new byte[1]), new ArraySegment<byte>(new byte[1]) }));
            Check.Equal(typeof(NotSupportedException), ex.InnerException!.GetType());
        }
    }
}
