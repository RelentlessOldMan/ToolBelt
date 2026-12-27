using System;
using System.Runtime.InteropServices;
using System.Threading;
using ToolBelt.Process;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Threading
{
    // Regressions from review round 393 (ProcessRunner, from round 392's gates). Each test failed before its fix.
    public sealed class ConcurrencyReview393Tests
    {
        // R392-4: a run killed at its 1 s timeout, its callback stuck on the first line, waited the grace budget, a grace
        // period more, then StopCallbacks' second: 4 s on the run's clock, where the docs give a grace period that must
        // finish a call and a second for the one under way. Now 3 s: the budget is the grace period the stuck call had.
        public void ProcessRunner_KilledWithAStuckCallback_ReturnsAfterOneGracePeriod()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
            Stuck(async: false);
        }

        public void ProcessRunner_KilledWithAStuckCallback_ReturnsAfterOneGracePeriod_Async()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
            Stuck(async: true);
        }

        private static void Stuck(bool async)
        {
            int started = 0;
            using var release = new ManualResetEventSlim();
            var options = new ProcessRunOptions
            {
                Timeout = TimeSpan.FromSeconds(1),
                OnOutputLine = l => { if (Interlocked.Increment(ref started) == 1) release.Wait(8000); },
            };
            try
            {
                string args = "/c \"echo l1 & echo l2 & ping -n 10 127.0.0.1 >nul\"";
                var r = async ? ProcessRunner.RunAsync("cmd.exe", args, options).GetAwaiter().GetResult() : ProcessRunner.Run("cmd.exe", args, options);
                double took = r.Elapsed.TotalMilliseconds;
                int atReturn = Volatile.Read(ref started);
                Check.True(r.TimedOut, "killed at the timeout");
                Check.Equal(-1, r.ExitCode);
                Check.Equal(1, atReturn);
                // The old code cannot come in under 4 s (the kill at 1 s, then three timed waits of 1 s each); the fixed one took
                // 3.0 s alone and up to 3.53 beside busy spinners.
                Check.True(took < 3900, "returned " + took + " ms in, with a 1 s timeout and a stuck callback");
            }
            finally
            {
                release.Set();
            }
            Thread.Sleep(300);
            Check.Equal(1, Volatile.Read(ref started));
        }
    }
}
