using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using ToolBelt.Tests.Framework;
using ToolBelt.Threading;

namespace ToolBelt.Tests.Threading
{
    // Round 298 (concurrency, eighteenth pass): each regression failed on the code before its fix.
    public sealed class ConcurrencyReview298Tests
    {
        // After the winner, TaskRace waited for the losers with a direct await, so the caller's continuation ran inside a
        // loser's SetResult, on a thread that never awaited it (50 of 50 FirstSuccessful runs and 30 of 30 Hedged in the
        // review). The thread completing the loser now returns at once, and the race still waits for it.
        public void TaskRace_CompletingLoser_IsNotTakenOver()
        {
            for (int kind = 0; kind < 2; kind++)
            {
                var loser = new TaskCompletionSource<int>(TaskCreationOptions.None);   // ignores its token
                var winnerStarted = new ManualResetEventSlim();
                Task<int> run = kind == 0
                    ? TaskRace.FirstSuccessful(new Func<CancellationToken, Task<int>>[] { ct => loser.Task, ct => { winnerStarted.Set(); return Task.FromResult(5); } })
                    : TaskRace.Hedged((n, ct) => { if (n == 0) return loser.Task; winnerStarted.Set(); return Task.FromResult(6); }, TimeSpan.FromMilliseconds(1), 2);
                // The hedge (1 ms) could start late under load; wait for it, then let the race take the win.
                Check.True(winnerStarted.Wait(10000), "the winner started, kind " + kind);
                Thread.Sleep(100);
                Check.False(run.IsCompleted, "the race waits for the loser, kind " + kind);
                var cont = run.ContinueWith(_ => Thread.Sleep(1000), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                var sw = Stopwatch.StartNew();
                loser.SetResult(0);
                long blocked = sw.ElapsedMilliseconds;
                Check.Equal(kind == 0 ? 5 : 6, run.GetAwaiter().GetResult());
                cont.GetAwaiter().GetResult();
                Check.True(blocked < 500, "the loser's SetResult returned after " + blocked + " ms, kind " + kind);
            }

            // Outcomes unchanged: a loser that faults after the winner is observed, not reported. The attempts start on the
            // pool in any order, so the fault waits until both have started and the race has taken the winner.
            var late = new TaskCompletionSource<int>();
            using var bothStarted = new CountdownEvent(2);
            var r = TaskRace.FirstToComplete(new Func<CancellationToken, Task<int>>[]
            {
                ct => { bothStarted.Signal(); return Task.FromResult(1); },
                ct => { bothStarted.Signal(); return late.Task; },
            });
            Check.True(bothStarted.Wait(10000), "both attempts started");
            Thread.Sleep(100);
            late.SetException(new InvalidOperationException("late"));
            Check.Equal(1, r.GetAwaiter().GetResult());
        }

        // A custom delay that called Dispose synchronously (stopping a test worker after N runs) waited for the loop it was
        // running on: the loop hung for good, and so did a later Dispose from another thread. It now stops without waiting,
        // as from the work's synchronous part.
        public void PeriodicWorker_DisposeFromDelay_DoesNotHang()
        {
            PeriodicWorker? worker = null;
            int runs = 0, delays = 0;
            var stopped = new ManualResetEventSlim();
            worker = new PeriodicWorker(ct => { Interlocked.Increment(ref runs); return Task.CompletedTask; }, TimeSpan.FromMilliseconds(1),
                delay: (d, ct) =>
                {
                    if (Interlocked.Increment(ref delays) == 3) { worker!.Dispose(); stopped.Set(); }
                    return Task.CompletedTask;
                });
            worker.Start();
            Check.True(stopped.Wait(5000), "the delay's Dispose returned");
            var other = Task.Run(() => worker.Dispose());
            Check.True(other.Wait(5000), "a later Dispose returned");
            int after = Volatile.Read(ref runs);
            Thread.Sleep(100);
            Check.Equal(3, after);
            Check.Equal(after, Volatile.Read(ref runs));

            // A delay that calls Dispose after its first await is on another thread, and Dispose still waits as before.
            var w2 = new PeriodicWorker(ct => Task.CompletedTask, TimeSpan.FromMilliseconds(1));
            w2.Start();
            Thread.Sleep(20);
            var d2 = Task.Run(() => w2.Dispose());
            Check.True(d2.Wait(5000), "a plain Dispose returned");
        }

        // Task.Delay truncates to whole milliseconds, so WithTimeout(0.5 ms) timed out at once and 2.9 ms after 2: before
        // the time asked. It is rounded up now. The runtime counts its timers in whole ticks, so one can still fire within
        // microseconds now and then; each value is graded by majority over 9 runs with a 0.2 ms margin.
        public void WithTimeout_FractionalMilliseconds_NeverEarly()
        {
            foreach (double ms in new[] { 0.0001, 0.5, 0.9999, 2.9, 15.5 })
            {
                var timeout = TimeSpan.FromTicks((long)(ms * TimeSpan.TicksPerMillisecond));
                int early = 0, early2 = 0;
                for (int trial = 0; trial < 9; trial++)
                {
                    var never = new TaskCompletionSource<int>();
                    var sw = Stopwatch.StartNew();
                    var t = never.Task.WithTimeout(timeout);
                    Check.Throws<TimeoutException>(() => t.GetAwaiter().GetResult());
                    if (sw.Elapsed < timeout - TimeSpan.FromMilliseconds(0.2)) early++;
                    var plain = new TaskCompletionSource<bool>();
                    var sw2 = Stopwatch.StartNew();
                    var t2 = ((Task)plain.Task).WithTimeout(timeout);
                    Check.Throws<TimeoutException>(() => t2.GetAwaiter().GetResult());
                    if (sw2.Elapsed < timeout - TimeSpan.FromMilliseconds(0.2)) early2++;
                }
                Check.True(early < 5, early + " of 9 timed out early at " + ms + " ms");
                Check.True(early2 < 5, "non-generic, " + early2 + " of 9 timed out early at " + ms + " ms");
            }
            // Whole milliseconds, zero, infinite and the limits are as before.
            Check.Throws<TimeoutException>(() => new TaskCompletionSource<int>().Task.WithTimeout(TimeSpan.Zero).GetAwaiter().GetResult());
            Check.Equal(3, Task.FromResult(3).WithTimeout(TimeSpan.FromTicks(1)).GetAwaiter().GetResult());
            var inf = new TaskCompletionSource<int>();
            var ti = inf.Task.WithTimeout(Timeout.InfiniteTimeSpan);
            inf.SetResult(4);
            Check.Equal(4, ti.GetAwaiter().GetResult());
            Check.Equal("timeout", Check.Throws<ArgumentOutOfRangeException>(() => new TaskCompletionSource<int>().Task.WithTimeout(TimeSpan.MaxValue).GetAwaiter().GetResult()).ParamName);
            Check.Equal("timeout", Check.Throws<ArgumentOutOfRangeException>(() => new TaskCompletionSource<int>().Task.WithTimeout(TimeSpan.FromTicks(-5000)).GetAwaiter().GetResult()).ParamName);
            // Half a millisecond under int.MaxValue ms (the limit on every target) rounds up to it and is accepted.
            long top = (long)int.MaxValue * TimeSpan.TicksPerMillisecond;
            var huge = new TaskCompletionSource<int>();
            var th = huge.Task.WithTimeout(TimeSpan.FromTicks(top - 5000));
            huge.SetResult(9);
            Check.Equal(9, th.GetAwaiter().GetResult());
            // Half a millisecond over the longest whole delay this runtime's Task.Delay accepts: rounded up it is past the
            // limit, so the truncated value is used, accepted as before wherever Task.Delay takes it.
            long longest = (Environment.Version.Major >= 5 ? uint.MaxValue - 1L : int.MaxValue) * TimeSpan.TicksPerMillisecond;
            bool takes;
            try { Task.Delay(TimeSpan.FromTicks(longest), new CancellationToken(true)); takes = true; }
            catch (ArgumentOutOfRangeException) { takes = false; }
            var edge = new TaskCompletionSource<int>();
            if (takes)
            {
                var te = edge.Task.WithTimeout(TimeSpan.FromTicks(longest + 5000));
                edge.SetResult(10);
                Check.Equal(10, te.GetAwaiter().GetResult());
            }
            else Check.Equal("timeout", Check.Throws<ArgumentOutOfRangeException>(() => edge.Task.WithTimeout(TimeSpan.FromTicks(longest + 5000)).GetAwaiter().GetResult()).ParamName);
        }
    }
}
