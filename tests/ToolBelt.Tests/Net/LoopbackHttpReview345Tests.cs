using System;
using System.Net;
using ToolBelt.Net;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Net
{
    // Round 345's verify (R345-2): the HttpListener test servers took a port from FindFreePort and started on it, so a
    // port taken in between failed the test with "Access is denied". Each test failed on the code before the fix.
    public sealed class LoopbackHttpReview345Tests
    {
        public void LoopbackHttp_APortAlreadyTaken_RetriesOnAFreshPort()
        {
            using var holder = LoopbackHttp.Start(out int taken);
            int calls = 0;
            int Next() => ++calls == 1 ? taken : PortCheck.FindFreePort();

            // The old pattern, on the same port: Start throws.
            var bare = new HttpListener();
            bare.Prefixes.Add($"http://localhost:{taken}/");
            try { Check.Throws<HttpListenerException>(() => bare.Start()); }
            finally { bare.Close(); }

            using var listener = LoopbackHttp.Start(Next, out int port);
            Check.True(listener.IsListening);
            Check.True(port != taken, $"port {port} is the taken one");
            Check.Equal(2, calls);
        }

        public void LoopbackHttp_EveryPortTaken_ThrowsAfterTheLastAttempt()
        {
            using var holder = LoopbackHttp.Start(out int taken);
            int calls = 0;
            Check.Throws<HttpListenerException>(() => LoopbackHttp.Start(() => { calls++; return taken; }, out _));
            Check.Equal(LoopbackHttp.Attempts, calls);
        }
    }
}
