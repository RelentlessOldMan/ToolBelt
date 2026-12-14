// ToolBelt test infrastructure — self-contained (BCL only). Not part of the shipping library.
using System;
using System.Net;
using ToolBelt.Net;

namespace ToolBelt.Tests.Framework
{
    /// <summary>Starts an <see cref="HttpListener"/> on a free loopback port for the test HTTP servers.</summary>
    public static class LoopbackHttp
    {
        /// <summary>Attempts before giving up; each takes a fresh port.</summary>
        public const int Attempts = 20;

        /// <summary>
        /// Starts a listener on <c>http://localhost:{port}/</c>. A port found free can be taken before Start binds it,
        /// or sit in a range the OS has reserved, and Start then throws "Access is denied" (round 345's verify), so a
        /// failed start is retried on a fresh port with a fresh listener (a listener whose Start failed is not reused).
        /// </summary>
        public static HttpListener Start(out int port) => Start(PortCheck.FindFreePort, out port);

        /// <summary>As <see cref="Start(out int)"/>, taking candidate ports from <paramref name="nextPort"/>.</summary>
        public static HttpListener Start(Func<int> nextPort, out int port)
        {
            for (int attempt = 1; ; attempt++)
            {
                port = nextPort();
                var listener = new HttpListener();
                listener.Prefixes.Add($"http://localhost:{port}/");
                try
                {
                    listener.Start();
                    return listener;
                }
                catch (HttpListenerException)
                {
                    listener.Close();
                    if (attempt >= Attempts) throw;
                }
            }
        }
    }
}
