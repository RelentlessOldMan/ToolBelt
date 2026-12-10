using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using ToolBelt.Process;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Threading
{
    // Round 300 (concurrency, twentieth pass): each regression failed on the code before its fix.
    public sealed class ConcurrencyReview300Tests
    {
        // 80 lines, a second's pause, then 40 more; the child exits in about a second.
        private const string TwoBatches =
            "/c (for /L %i in (1,1,80) do @echo a%i) & ping -n 2 127.0.0.1 >nul & (for /L %i in (1,1,40) do @echo b%i)";

        // The time a slow callback spends on output is the caller's, but the backlog was measured in chunks the reader
        // thread had read, and that thread ran the callbacks: while it was inside one, what the child wrote before
        // exiting stayed in the pipe and counted against the child. A child that exited on time with code 0 was reported
        // timed out and the callback missed lines (36 of 55 in the review). The likely cause of R297-1.
        private static void SlowCallbackOverTwoBatches(bool async)
        {
            // A child slowed past its timeout by a loaded machine is really killed (exit -1); that trial says nothing.
            for (int attempt = 0; ; attempt++)
            {
                var seen = new List<string>();
                var options = new ProcessRunOptions
                {
                    // 6 s for a child that takes about 1 (3 s was not enough under heavy load), and a backlog of 12 s.
                    Timeout = TimeSpan.FromSeconds(6),
                    OnOutputLine = l => { Thread.Sleep(100); lock (seen) seen.Add(l); },
                };
                var r = async
                    ? ProcessRunner.RunAsync("cmd.exe", TwoBatches, options).GetAwaiter().GetResult()
                    : ProcessRunner.Run("cmd.exe", TwoBatches, options);
                if (r.ExitCode == -1 && attempt < 5) continue;
                Check.Equal(0, r.ExitCode);
                Check.False(r.TimedOut, "a child that exited on time was reported timed out (" + seen.Count + " callbacks)");
                Check.Equal(120, r.StandardOutput.Split(new[] { Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries).Length);
                lock (seen)
                {
                    Check.Equal(120, seen.Count);
                    for (int i = 0; i < 120; i++) Check.Equal(i < 80 ? "a" + (i + 1) : "b" + (i - 79), seen[i]);
                }
                return;
            }
        }

        public void ProcessRunner_SlowCallback_OutputStillInThePipe_IsNotATimeout()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
            SlowCallbackOverTwoBatches(async: false);
        }

        public void ProcessRunner_SlowCallback_OutputStillInThePipe_IsNotATimeout_Async()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
            SlowCallbackOverTwoBatches(async: true);
        }

        // Guard: a callback stuck on one line ends the run timed out, and no call starts after the run has returned, though
        // the lines read go on waiting in the queue.
        public void ProcessRunner_StuckCallback_NoCallAfterTheRunReturns()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
            int started = 0;
            var r = ProcessRunner.Run("cmd.exe", "/c for /L %i in (1,1,50) do @echo l%i", new ProcessRunOptions
            {
                Timeout = TimeSpan.FromSeconds(1),
                OnOutputLine = l => { if (Interlocked.Increment(ref started) == 1) Thread.Sleep(3000); },
            });
            int atReturn = Volatile.Read(ref started);
            Check.True(r.TimedOut, "a stuck callback ends the run timed out");
            Check.Equal(1, atReturn);
            Thread.Sleep(3500);   // the stuck call returns at 3 s
            Check.Equal(1, Volatile.Read(ref started));
        }

        // Guard: lines a grandchild goes on writing after the budget are its own and count against the timeout, however
        // quickly the callback gets through them: the run ends timed out at about the timeout, with the child's exit code.
        public void ProcessRunner_GrandchildStillWriting_StillTimesOut()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
            string dir = Path.Combine(Path.GetTempPath(), "tb300-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, "g.cmd"),
                    "@start /b \"\" cmd /c \"for /L %%i in (1,1,3000) do @(if exist stop.txt (exit) else (echo g%%i & ping -n 1 127.0.0.1 >nul))\"\r\n" +
                    "@echo hi\r\n");
                int calls = 0;
                var sw = Stopwatch.StartNew();
                var r = ProcessRunner.Run("cmd.exe", "/c \"" + Path.Combine(dir, "g.cmd") + "\"", new ProcessRunOptions
                {
                    WorkingDirectory = dir,
                    Timeout = TimeSpan.FromSeconds(5), // 2 s: under heavy load the grandchild had written only 3 lines
                    OnOutputLine = l => Interlocked.Increment(ref calls),
                });
                long took = sw.ElapsedMilliseconds;
                Check.True(r.StandardOutput.Contains("hi"), r.StandardOutput);
                Check.True(Volatile.Read(ref calls) > 5, "the grandchild wrote " + calls + " lines");
                Check.True(r.TimedOut, "a grandchild still writing ends the run timed out");
                Check.Equal(0, r.ExitCode);
                Check.True(took < 20000, "took " + took + " ms");
            }
            finally
            {
                File.WriteAllText(Path.Combine(dir, "stop.txt"), "");
                Thread.Sleep(500);
                try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }
}
