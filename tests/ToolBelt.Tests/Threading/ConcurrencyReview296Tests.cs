using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ToolBelt.Resilience;
using ToolBelt.Tests.Framework;
using ToolBelt.Threading;

namespace ToolBelt.Tests.Threading
{
    // Round 296 (concurrency, sixteenth pass): each regression failed on the code before its fix.
    public sealed class ConcurrencyReview296Tests
    {
        // The caller cancels during an attempt, which then fails. On an earlier attempt that came out as a cancellation;
        // on the last it came out as the attempt's own exception. Every attempt now gives the same answer, with the
        // attempt's failure kept as the inner exception.
        public async Task Retry_CancelledThenFailed_IsACancellationOnEveryAttempt()
        {
            for (int max = 1; max <= 4; max++)
                for (int failing = 1; failing <= max; failing++)
                {
                    using var cts = new CancellationTokenSource();
                    var boom = new IOException("attempt " + failing);
                    int calls = 0;
                    var policy = new RetryPolicy { MaxAttempts = max, BaseDelay = TimeSpan.Zero };
                    var ex = await Check.ThrowsAsync<OperationCanceledException>(() => Retry.ExecuteAsync<int>(_ =>
                    {
                        if (++calls == failing) cts.Cancel();
                        return Task.FromException<int>(boom);
                    }, policy, cts.Token), "max " + max + ", failing " + failing);
                    Check.Equal(cts.Token, ex.CancellationToken);
                    Check.True(ReferenceEquals(boom, ex.InnerException), "inner, max " + max + ", failing " + failing);
                    Check.Equal(failing, calls);
                }
        }

        // What was right stays: the last attempt's failure without a cancel comes out as itself; the operation's own
        // cancellation comes out as the same instance; a null task is reported as such even after a cancel.
        public async Task Retry_LastAttempt_OtherOutcomesUnchanged()
        {
            var policy = new RetryPolicy { MaxAttempts = 2, BaseDelay = TimeSpan.Zero };
            var boom = new IOException("last");
            Check.True(ReferenceEquals(boom, await Check.ThrowsAsync<IOException>(() =>
                Retry.ExecuteAsync<int>(_ => Task.FromException<int>(boom), policy))), "plain failure");

            using (var cts = new CancellationTokenSource())
            {
                var own = new OperationCanceledException("own", cts.Token);
                int calls = 0;
                var seen = await Check.ThrowsAsync<OperationCanceledException>(() => Retry.ExecuteAsync<int>(_ =>
                {
                    if (++calls == 2) { cts.Cancel(); return Task.FromException<int>(own); }
                    return Task.FromException<int>(new IOException("first"));
                }, policy, cts.Token));
                Check.True(ReferenceEquals(own, seen), "own cancellation");
            }

            using (var cts = new CancellationTokenSource())
            {
                int calls = 0;
                await Check.ThrowsAsync<InvalidOperationException>(() => Retry.ExecuteAsync<int>(_ =>
                {
                    if (++calls == 2) { cts.Cancel(); return null!; }
                    return Task.FromException<int>(new IOException("first"));
                }, policy, cts.Token));
            }
        }

        // The loop awaited the work's task directly, so it went on in the thread that completed it: with a zero interval and
        // synchronous work after that, SetResult never returned (160 million iterations in 3 s) until another thread
        // disposed the worker. The same through a custom delay. Now the completing thread only queues the loop.
        public void PeriodicWorker_CompletingThread_IsNotTakenOver()
        {
            foreach (bool viaDelay in new[] { false, true })
            {
                var gate = new TaskCompletionSource<bool>();
                int runs = 0;
                using var worker = viaDelay
                    ? new PeriodicWorker(_ => { Interlocked.Increment(ref runs); return Task.CompletedTask; }, TimeSpan.Zero,
                        delay: (_, _) => Interlocked.CompareExchange(ref runs, 0, 0) == 1 ? gate.Task : Task.CompletedTask)
                    : new PeriodicWorker(_ => Interlocked.Increment(ref runs) == 1 ? gate.Task : Task.CompletedTask, TimeSpan.Zero);
                worker.Start();
                var sw = Stopwatch.StartNew();
                while (Volatile.Read(ref runs) < 1 && sw.ElapsedMilliseconds < 10000) Thread.Yield();
                Check.Equal(1, Volatile.Read(ref runs));
                var setter = new Thread(() => gate.SetResult(true)) { IsBackground = true };
                setter.Start();
                bool returned = setter.Join(5000);
                sw.Restart();
                while (returned && Volatile.Read(ref runs) < 100 && sw.ElapsedMilliseconds < 10000) Thread.Yield();
                bool wentOn = Volatile.Read(ref runs) >= 100;
                worker.Dispose();   // frees the setter on the old code
                setter.Join(10000);
                Check.True(returned, "SetResult returned" + (viaDelay ? " (via the delay)" : ""));
                Check.True(wentOn, "the loop went on on the pool");
            }
        }

        // The hop passes the task's outcome on: a fault is reported once per failing run, and a cancellation the work
        // throws without the worker's token is reported too (it is a failure), both after an asynchronous completion.
        public async Task PeriodicWorker_AsyncOutcomes_ReportedAsBefore()
        {
            var errors = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
            int runs = 0;
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (var worker = new PeriodicWorker(async _ =>
            {
                int n = Interlocked.Increment(ref runs);
                await Task.Yield();
                if (n == 1) throw new IOException("one");
                if (n == 2) throw new OperationCanceledException("not ours");
                if (n == 3) done.TrySetResult(true);
            }, TimeSpan.Zero, errors.Enqueue))
            {
                worker.Start();
                Check.True(await Task.WhenAny(done.Task, Task.Delay(10000)) == done.Task, "third run");
            }
            var list = errors.ToArray();
            Check.Equal(2, list.Length);
            Check.True(list[0] is IOException, "fault");
            Check.True(list[1] is OperationCanceledException, "foreign cancellation");
        }
    }
}
