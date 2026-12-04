using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ToolBelt.Process;
using ToolBelt.Resilience;
using ToolBelt.Tests.Framework;
using ToolBelt.Threading;

namespace ToolBelt.Tests.Threading
{
    // Round 297 (concurrency, seventeenth pass): each regression failed on the code before its fix.
    public sealed class ConcurrencyReview297Tests
    {
        // After the clock stepped back, TimeUntilNext reported the whole interval until the clock caught up with the old
        // success (the review's 50 s step: 10 s at every check from t = 50 to 100), and a TryAcquire once that interval
        // had passed was refused. Graded over random walks: whatever TimeUntilNext reports, d, a TryAcquire after d
        // succeeds and one a tick before it fails, and a lone poll counts down.
        public void Throttle_TimeUntilNext_AfterAStepBack_IsKept()
        {
            var t0 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var now = t0.AddSeconds(100);
            var review = new Throttle(TimeSpan.FromSeconds(10), () => now);
            Check.True(review.TryAcquire(), "first");
            now = t0.AddSeconds(50);
            Check.Equal(TimeSpan.FromSeconds(10), review.TimeUntilNext);
            now = t0.AddSeconds(55);
            Check.Equal(TimeSpan.FromSeconds(5), review.TimeUntilNext);
            now = t0.AddSeconds(60);
            Check.True(review.TryAcquire(), "after the interval it reported");

            var rng = new Random(297);
            for (int trial = 0; trial < 2000; trial++)
            {
                long intervalTicks = rng.Next(1, 1000);
                var clock = t0.AddTicks(rng.Next(0, 100000));
                var th = new Throttle(TimeSpan.FromTicks(intervalTicks), () => clock);
                th.TryAcquire();
                for (int step = 0; step < 20; step++)
                {
                    clock = clock.AddTicks(rng.Next(-3000, 1500));   // back more often than far forward
                    TimeSpan d = th.TimeUntilNext;
                    Check.True(d >= TimeSpan.Zero && d.Ticks <= intervalTicks, "bounded, trial " + trial);
                    if (d > TimeSpan.Zero && rng.Next(2) == 0)
                    {
                        clock = clock + d - TimeSpan.FromTicks(1);
                        Check.Equal(TimeSpan.FromTicks(1), th.TimeUntilNext);
                        Check.False(th.TryAcquire(), "a tick early, trial " + trial);
                        clock = clock.AddTicks(1);
                    }
                    else clock = clock + d;
                    Check.True(th.TryAcquire(), "at the reported time, trial " + trial + ", step " + step);
                }
            }
        }

        // The thread completing an attempt's task ran the next attempt inside its SetException when the backoff was
        // already complete (a zero delay, or a custom delay returning a completed task): it returned only when that
        // attempt next waited.
        public void Retry_CompletingThread_IsNotTakenOver()
        {
            foreach (bool customDelay in new[] { false, true })
            {
                var first = new TaskCompletionSource<int>(TaskCreationOptions.None);
                var second = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                int calls = 0;
                var policy = new RetryPolicy { MaxAttempts = 3, BaseDelay = TimeSpan.Zero };
                if (customDelay) policy.DelayAsync = (d, ct) => Task.CompletedTask;
                var run = Retry.ExecuteAsync<int>(ct =>
                {
                    if (Interlocked.Increment(ref calls) == 1) return first.Task;
                    Thread.Sleep(300);   // the second attempt's synchronous part
                    return second.Task;
                }, policy);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                first.SetException(new InvalidOperationException("one"));
                long blocked = sw.ElapsedMilliseconds;
                second.SetResult(7);
                Check.Equal(7, run.GetAwaiter().GetResult());
                Check.True(blocked < 200, "SetException returned after " + blocked + " ms, custom delay " + customDelay);
            }

            // A custom delay completed by another thread: its SetResult ran the next attempt.
            var delay = new TaskCompletionSource<bool>(TaskCreationOptions.None);
            int n = 0;
            var delayed = Retry.ExecuteAsync<int>(ct =>
            {
                if (Interlocked.Increment(ref n) == 1) return Task.FromException<int>(new InvalidOperationException("one"));
                Thread.Sleep(300);
                return Task.FromResult(8);
            }, new RetryPolicy { MaxAttempts = 2, BaseDelay = TimeSpan.FromMilliseconds(1), DelayAsync = (d, ct) => delay.Task });
            var watch = System.Diagnostics.Stopwatch.StartNew();
            delay.SetResult(true);
            long held = watch.ElapsedMilliseconds;
            Check.Equal(8, delayed.GetAwaiter().GetResult());
            Check.True(held < 200, "the delay's SetResult returned after " + held + " ms");
        }

        // Outcomes as before: a pending attempt's fault is retried; the last fault and a cancellation come out as such.
        public void Retry_PendingOutcomes_ReportedAsBefore()
        {
            var policy = new RetryPolicy { MaxAttempts = 2, BaseDelay = TimeSpan.Zero };
            int n = 0;
            var t = Retry.ExecuteAsync<int>(async ct => { await Task.Yield(); if (++n == 1) throw new IOException("x"); return 5; }, policy);
            Check.Equal(5, t.GetAwaiter().GetResult());
            var last = Retry.ExecuteAsync<int>(async ct => { await Task.Yield(); throw new IOException("last"); }, policy);
            Check.Equal("last", Check.Throws<IOException>(() => last.GetAwaiter().GetResult()).Message);
            var tcs = new TaskCompletionSource<int>();
            var cancelled = Retry.ExecuteAsync<int>(ct => tcs.Task, new RetryPolicy { MaxAttempts = 1 });
            tcs.SetCanceled();
            Check.Throws<TaskCanceledException>(() => cancelled.GetAwaiter().GetResult());
        }

        // The same takeover in InvokeSequentialAsync: the thread completing handler 1's task ran handler 2's synchronous part.
        public void AsyncEvent_Sequential_CompletingThread_IsNotTakenOver()
        {
            var ev = new AsyncEvent<int>();
            var first = new TaskCompletionSource<bool>(TaskCreationOptions.None);
            int secondThread = 0;
            ev.Subscribe((a, ct) => first.Task);
            ev.Subscribe((a, ct) => { secondThread = Environment.CurrentManagedThreadId; Thread.Sleep(300); return Task.CompletedTask; });
            var run = ev.InvokeSequentialAsync(1);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            first.SetResult(true);
            long blocked = sw.ElapsedMilliseconds;
            run.GetAwaiter().GetResult();
            Check.True(blocked < 200, "SetResult returned after " + blocked + " ms");
            Check.True(secondThread != Environment.CurrentManagedThreadId, "handler 2 ran on the completing thread");

            // Outcomes unchanged: failures collected in order, a pending fault among them.
            var ev2 = new AsyncEvent<int>();
            ev2.Subscribe(async (a, ct) => { await Task.Yield(); throw new IOException("a"); });
            ev2.Subscribe((a, ct) => throw new InvalidOperationException("b"));
            var agg = Check.Throws<AggregateException>(() => ev2.InvokeSequentialAsync(1).GetAwaiter().GetResult());
            Check.Equal("a,b", string.Join(",", agg.InnerExceptions.Select(e => e.Message)));
        }

        // Hedged: a cancel while hedges were left to start threw at once, though with none left the same cancel let the
        // running attempt decide (its success returned). Now every maxAttempts returns what the attempts give.
        public void TaskRace_Hedged_Cancel_SameForEveryMaxAttempts()
        {
            foreach (int max in new[] { 1, 2, 5 })
            {
                using var cts = new CancellationTokenSource();
                var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                int started = 0;
                var run = TaskRace.Hedged((n, ct) => { Interlocked.Increment(ref started); return gate.Task; },   // ignores the token
                    TimeSpan.FromMilliseconds(200), max, cts.Token);
                cts.Cancel();
                // Waiting for the attempt, not looping on a cancelled timer.
                var cpu = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime;
                Thread.Sleep(300);
                var used = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime - cpu;
                Check.True(used < TimeSpan.FromMilliseconds(150), "busy for " + used.TotalMilliseconds + " ms, max " + max);
                Check.False(run.IsCompleted, "decided before the attempt, max " + max);
                gate.SetResult(42);
                Check.Equal(42, run.GetAwaiter().GetResult());
                Check.Equal(1, Volatile.Read(ref started));
            }
            // An attempt that honours the cancel still gives a cancellation.
            using (var cts = new CancellationTokenSource())
            {
                var run = TaskRace.Hedged<int>(async (n, ct) => { await Task.Delay(Timeout.Infinite, ct); return 0; },
                    TimeSpan.FromMilliseconds(200), 5, cts.Token);
                cts.Cancel();
                bool cancelled = false;
                try { run.GetAwaiter().GetResult(); }
                catch (OperationCanceledException) { cancelled = true; }
                Check.True(cancelled, "a cancellation");
            }
        }

        // The caller's Encoding was overridden when the output began with a byte order mark: the framework's reader sniffed
        // for one, so Latin-1 EF BB BF 41 came back "A" and FE FF 00 68 was decoded as UTF-16BE.
        public void ProcessRunner_Encoding_IsReadAsGiven()
        {
            string dir = Path.Combine(Path.GetTempPath(), "tb297-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var latin1 = Encoding.GetEncoding(28591);
                foreach (var bytes in new[] { new byte[] { 0xEF, 0xBB, 0xBF, 0x41 }, new byte[] { 0xFE, 0xFF, 0x00, 0x68 }, new byte[] { 0x41, 0x42 } })
                {
                    string file = Path.Combine(dir, "b.bin");
                    File.WriteAllBytes(file, bytes);
                    var r = ProcessRunner.Run("cmd.exe", "/c type \"" + file + "\"", new ProcessRunOptions { Encoding = latin1, Timeout = TimeSpan.FromSeconds(30) });
                    Check.Equal(latin1.GetString(bytes) + Environment.NewLine, r.StandardOutput);
                }
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}
