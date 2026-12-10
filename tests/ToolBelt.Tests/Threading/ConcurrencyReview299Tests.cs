using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using ToolBelt.Resilience;
using ToolBelt.Tests.Framework;
using ToolBelt.Threading;

namespace ToolBelt.Tests.Threading
{
    // Round 299 (concurrency, nineteenth pass): each regression failed on the code before its fix.
    public sealed class ConcurrencyReview299Tests
    {
        // Task.Delay and CancelAfter truncate to whole milliseconds, so a delay under 1 ms waited nothing: every wait came
        // early. The runtime counts its timers in whole ticks, so a 1 ms timer started just before a tick can still fire
        // within microseconds (about 1 run in 300 in the review); each delay is graded by majority with a 0.2 ms margin.
        private static readonly TimeSpan Margin = TimeSpan.FromMilliseconds(0.2);
        private static readonly TimeSpan[] Fractions = { TimeSpan.FromTicks(5000), TimeSpan.FromTicks(9000), TimeSpan.FromTicks(9999) };
        private const int Trials = 20;

        private static void MostlyOnTime(string what, TimeSpan asked, Func<TimeSpan> measure)
        {
            int early = 0;
            double shortest = double.MaxValue;
            for (int trial = 0; trial < Trials; trial++)
            {
                TimeSpan took = measure();
                shortest = Math.Min(shortest, took.TotalMilliseconds);
                if (took < asked - Margin) early++;
            }
            Check.True(early * 2 < Trials, what + ": " + early + " of " + Trials + " early at " + asked.TotalMilliseconds + " ms (shortest " + shortest + " ms)");
        }

        // PeriodicWorker's default delay: a 0.5 ms interval ran 16 million times in 300 ms, a busy spin.
        public void PeriodicWorker_SubMillisecondInterval_Waits()
        {
            foreach (var interval in Fractions)
            {
                long runs = 0, last = 0, early = 0;
                long asked = (long)((interval - Margin).TotalSeconds * Stopwatch.Frequency);
                var clock = Stopwatch.StartNew();
                using (var worker = new PeriodicWorker(ct =>
                {
                    long now = clock.ElapsedTicks;
                    if (Interlocked.Increment(ref runs) > 1 && now - last < asked) early++;
                    last = now;
                    return Task.CompletedTask;
                }, interval))
                {
                    worker.Start();
                    Thread.Sleep(300);
                }
                Check.True(runs <= 300 / interval.TotalMilliseconds + 10, runs + " runs in 300 ms at " + interval.TotalMilliseconds + " ms");
                Check.True(early * 2 < runs, early + " of " + runs + " gaps early at " + interval.TotalMilliseconds + " ms");
            }
        }

        // TaskRace.Hedged: a 0.5 ms hedgeDelay started the hedge with the first attempt.
        public void TaskRace_Hedged_SubMillisecondDelay_Waits()
        {
            foreach (var delay in Fractions)
            {
                MostlyOnTime("hedged", delay, () =>
                {
                    // From the call, when the hedge's timer starts: timed from the first attempt's own start, a pool that
                    // ran that attempt late under load made the second look early (20 of 20, by −0.02 ms).
                    long second = 0;
                    var clock = Stopwatch.StartNew();
                    int result = TaskRace.Hedged((n, ct) =>
                    {
                        if (n == 1) second = clock.ElapsedTicks;
                        // The first attempt loses; the race cancels it and waits for it to end.
                        return n == 0 ? Task.Delay(30000, ct).ContinueWith(_ => 0, TaskScheduler.Default) : Task.FromResult(1);
                    }, delay, 2).GetAwaiter().GetResult();
                    Check.Equal(1, result);
                    return TimeSpan.FromSeconds((double)second / Stopwatch.Frequency);
                });
            }
        }

        // Retry's default DelayAsync: a 0.5 ms backoff retried at once.
        public void Retry_SubMillisecondBackoff_Waits()
        {
            foreach (var delay in Fractions)
            {
                MostlyOnTime("retried", delay, () =>
                {
                    long failed = 0, retried = 0;
                    int n = 0;
                    var clock = Stopwatch.StartNew();
                    int result = Retry.ExecuteAsync<int>(ct =>
                    {
                        if (++n == 1) { failed = clock.ElapsedTicks; return Task.FromException<int>(new InvalidOperationException()); }
                        retried = clock.ElapsedTicks;
                        return Task.FromResult(2);
                    }, new RetryPolicy { MaxAttempts = 2, BaseDelay = delay, Backoff = BackoffStrategy.Constant }).GetAwaiter().GetResult();
                    Check.Equal(2, result);
                    return TimeSpan.FromSeconds((double)(retried - failed) / Stopwatch.Frequency);
                });
            }
        }

        // The default DelayAsync passed a negative delay to Task.Delay truncated: -1.5 ms became -1 (infinite) and waited for
        // good, and -0.5 ms returned at once. It is rejected now, as Task.Delay rejects one; infinite still waits.
        public void Retry_DefaultDelay_NegativeIsRejected()
        {
            var delayAsync = new RetryPolicy().DelayAsync;
            foreach (long ticks in new[] { -15000L, -5000L, -1L, -20000L, TimeSpan.MinValue.Ticks })
            {
                var t = delayAsync(TimeSpan.FromTicks(ticks), CancellationToken.None);
                Check.True(((IAsyncResult)t).AsyncWaitHandle.WaitOne(5000), "completed, " + ticks + " ticks");
                Check.True(t.IsFaulted, "rejected, " + ticks + " ticks");
                var ex = t.Exception!.InnerException as ArgumentOutOfRangeException;
                Check.True(ex != null, "an ArgumentOutOfRangeException, " + ticks + " ticks");
                Check.Equal("delay", ex!.ParamName);
            }
            using var cts = new CancellationTokenSource();
            var forever = delayAsync(Timeout.InfiniteTimeSpan, cts.Token);
            Thread.Sleep(50);
            Check.False(forever.IsCompleted, "infinite waits");
            cts.Cancel();
            Check.Throws<TaskCanceledException>(() => forever.GetAwaiter().GetResult());
            delayAsync(TimeSpan.Zero, CancellationToken.None).GetAwaiter().GetResult();
        }

        // CreateLinkedTimeout: 0.5 ms and 0.9999 ms cancelled at once. Whole milliseconds, infinite and the limits as before.
        public void CreateLinkedTimeout_SubMillisecond_Waits()
        {
            foreach (var timeout in Fractions)
            {
                MostlyOnTime("cancelled", timeout, () =>
                {
                    var clock = Stopwatch.StartNew();
                    using var cts = CancellationToken.None.CreateLinkedTimeout(timeout);
                    cts.Token.WaitHandle.WaitOne();   // blocked, not spinning: a spin starved the timer on one core
                    return clock.Elapsed;
                });
            }
            using (var zero = CancellationToken.None.CreateLinkedTimeout(TimeSpan.Zero)) Check.True(zero.IsCancellationRequested || zero.Token.WaitHandle.WaitOne(2000), "zero");
            using (var inf = CancellationToken.None.CreateLinkedTimeout(Timeout.InfiniteTimeSpan)) { Thread.Sleep(20); Check.False(inf.IsCancellationRequested, "infinite"); }
            Check.Equal("timeout", Check.Throws<ArgumentOutOfRangeException>(() => CancellationToken.None.CreateLinkedTimeout(TimeSpan.MaxValue)).ParamName);
            Check.Equal("timeout", Check.Throws<ArgumentOutOfRangeException>(() => CancellationToken.None.CreateLinkedTimeout(TimeSpan.FromTicks(-5000))).ParamName);
            // Half a millisecond over the longest whole delay this runtime accepts: the truncated value is used, as before.
            long longest = (Environment.Version.Major >= 5 ? uint.MaxValue - 1L : int.MaxValue) * TimeSpan.TicksPerMillisecond;
            bool takes;
            using (var probe = new CancellationTokenSource())
            {
                try { probe.CancelAfter(TimeSpan.FromTicks(longest)); takes = true; }
                catch (ArgumentOutOfRangeException) { takes = false; }
            }
            if (takes)
            {
                using var edge = CancellationToken.None.CreateLinkedTimeout(TimeSpan.FromTicks(longest + 5000));
                Check.False(edge.IsCancellationRequested, "the edge");
            }
            else Check.Equal("timeout", Check.Throws<ArgumentOutOfRangeException>(() => CancellationToken.None.CreateLinkedTimeout(TimeSpan.FromTicks(longest + 5000))).ParamName);
        }

        // ConcurrentPipeline.CompleteAsync awaited the consumer loop directly, so the caller went on in the consumer's own
        // dedicated thread (50 of 50 in the review).
        public void ConcurrentPipeline_CompleteAsync_ResumesOffTheConsumer()
        {
            for (int trial = 0; trial < 5; trial++)
            {
                int consumerThread = 0;
                var gate = new ManualResetEventSlim();
                var pipeline = new ConcurrentPipeline<int>((item, ct) =>
                {
                    consumerThread = Environment.CurrentManagedThreadId;
                    gate.Wait();
                    return Task.CompletedTask;
                }, 4);
                Check.True(pipeline.TryEnqueue(1), "enqueued");
                var spin = Stopwatch.StartNew();
                while (Volatile.Read(ref consumerThread) == 0 && spin.ElapsedMilliseconds < 5000) Thread.Sleep(1);
                int callerThread = 0;
                var done = pipeline.CompleteAsync().ContinueWith(_ => callerThread = Environment.CurrentManagedThreadId,
                    CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                Thread.Sleep(20);
                gate.Set();
                Check.True(done.Wait(5000), "completed");
                Check.True(callerThread != consumerThread, "the caller went on in the consumer's thread, trial " + trial);
                pipeline.Dispose();
            }
        }
    }
}
