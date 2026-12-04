// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace ToolBelt.Threading
{
    /// <summary>
    /// Ergonomic helpers around <see cref="Task"/>: timeouts, cancellation, fire-and-forget with a
    /// mandatory error sink (so swallowed exceptions stop being invisible), and "wait for all or throw the
    /// first exception". The timeout/cancellation helpers do not abort the underlying work — the framework
    /// cannot cancel an arbitrary task — they stop the caller waiting.
    /// </summary>
    public static class TaskExtensions
    {
        public static async Task<TResult> WithTimeout<TResult>(this Task<TResult> task, TimeSpan timeout)
        {
            if (task is null) throw new ArgumentNullException(nameof(task));
            using var cts = new CancellationTokenSource();
            var delay = StartDelay(timeout, cts.Token);
            if (await Task.WhenAny(task, delay).ConfigureAwait(false) == task)
            {
                cts.Cancel();
                return await task.ConfigureAwait(false);
            }
            Observe(task);
            throw new TimeoutException($"Operation timed out after {timeout}.");
        }

        public static async Task WithTimeout(this Task task, TimeSpan timeout)
        {
            if (task is null) throw new ArgumentNullException(nameof(task));
            using var cts = new CancellationTokenSource();
            var delay = StartDelay(timeout, cts.Token);
            if (await Task.WhenAny(task, delay).ConfigureAwait(false) == task)
            {
                cts.Cancel();
                await task.ConfigureAwait(false);
                return;
            }
            Observe(task);
            throw new TimeoutException($"Operation timed out after {timeout}.");
        }

        // A task given up on that faults later: its exception went unobserved (an UnobservedTaskException at a later GC).
        // Once per task: a continuation per give-up piled up on a long-lived task polled with short timeouts (a million
        // WithTimeout(0) calls kept a million continuations, 122 MB).
        private static void Observe(Task task)
        {
            if (task.IsCompleted) { _ = task.Exception; return; }
            s_observed.GetValue(task, t =>
            {
                t.ContinueWith(c => _ = c.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                return s_observedMark;
            });
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Task, object> s_observed =
            new System.Runtime.CompilerServices.ConditionalWeakTable<Task, object>();
        private static readonly object s_observedMark = new object();

        private static Task StartDelay(TimeSpan timeout, CancellationToken cancellationToken)
        {
            // Task.Delay truncates to whole milliseconds before checking: −0.5 ms timed out at once and −1.5 ms never did.
            if (timeout < TimeSpan.Zero && timeout != Timeout.InfiniteTimeSpan)
                throw new ArgumentOutOfRangeException(nameof(timeout), timeout,
                    "Timeout must be Timeout.InfiniteTimeSpan or between zero and the longest delay Task.Delay accepts.");
            // Rounded up to whole milliseconds, so it never fires early: truncated, 0.5 ms timed out at once and 2.9 ms after 2.
            // At the very top of the range, where the rounded value is past the limit, the truncated one is kept.
            if (timeout != Timeout.InfiniteTimeSpan && timeout.Ticks % TimeSpan.TicksPerMillisecond != 0
                && timeout.Ticks <= long.MaxValue - TimeSpan.TicksPerMillisecond)
            {
                var up = TimeSpan.FromTicks(timeout.Ticks - timeout.Ticks % TimeSpan.TicksPerMillisecond + TimeSpan.TicksPerMillisecond);
                try { return Task.Delay(up, cancellationToken); }
                catch (ArgumentOutOfRangeException) { }
            }
            try { return Task.Delay(timeout, cancellationToken); }
            catch (ArgumentOutOfRangeException)
            {
                throw new ArgumentOutOfRangeException(nameof(timeout), timeout,
                    "Timeout must be Timeout.InfiniteTimeSpan or between zero and the longest delay Task.Delay accepts.");
            }
        }

        public static async Task<TResult> WithCancellation<TResult>(this Task<TResult> task, CancellationToken cancellationToken)
        {
            if (task is null) throw new ArgumentNullException(nameof(task));
            // A cancelled token wins, as for AsyncManualResetEvent and SemaphoreSlim: a finished task's result came back.
            if (cancellationToken.IsCancellationRequested)
            {
                Observe(task);
                throw new OperationCanceledException(cancellationToken);
            }
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (cancellationToken.Register(() => tcs.TrySetResult(true)))
            {
                if (await Task.WhenAny(task, tcs.Task).ConfigureAwait(false) != task)
                {
                    Observe(task);
                    throw new OperationCanceledException(cancellationToken);
                }
                return await task.ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Observes the task's completion and routes a fault to <paramref name="onError"/>; a cancelled task has no
        /// exception and is not reported. An exception thrown by
        /// <paramref name="onError"/> itself is dropped, as by the other error sinks here.
        /// </summary>
        public static void FireAndForget(this Task task, Action<Exception> onError)
        {
            if (task is null) throw new ArgumentNullException(nameof(task));
            if (onError is null) throw new ArgumentNullException(nameof(onError));
            task.ContinueWith(
                t =>
                {
                    // Escaping, it faulted the continuation, which nothing observes: an UnobservedTaskException at a later GC.
                    // What await would throw: GetBaseException also unwrapped an AggregateException the task threw itself.
                    AggregateException failure = t.Exception!;
                    try { onError(failure.InnerExceptions.Count == 1 ? failure.InnerException! : failure); }
                    catch { }
                },
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted,
                TaskScheduler.Default);
        }

        /// <summary>
        /// Completes when all tasks succeed, or throws as soon as any one faults (its exception) or is cancelled
        /// (a <see cref="TaskCanceledException"/>).
        /// </summary>
        public static async Task<TResult[]> WhenAllOrFirstException<TResult>(IEnumerable<Task<TResult>> tasks)
        {
            if (tasks is null) throw new ArgumentNullException(nameof(tasks));
            var all = new List<Task<TResult>>(tasks);
            if (all.Count == 0) return Array.Empty<TResult>();
            // One continuation per task into a shared completion: WhenAny over the pending list each round was quadratic
            // (40000 tasks took seconds).
            var first = new TaskCompletionSource<Task<TResult>?>(TaskCreationOptions.RunContinuationsAsynchronously);
            int remaining = all.Count;
            foreach (Task<TResult> task in all)
            {
                if (task is null) throw new ArgumentException("Tasks must not be null.", nameof(tasks));
                _ = task.ContinueWith(t =>
                {
                    // Read even when another task got there first: a later fault went unobserved (an UnobservedTaskException).
                    if (t.IsFaulted) _ = t.Exception;
                    if (t.IsFaulted || t.IsCanceled) first.TrySetResult(t);
                    else if (Interlocked.Decrement(ref remaining) == 0) first.TrySetResult(null);
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            Task<TResult>? done = await first.Task.ConfigureAwait(false);
            if (done != null)
            {
                // What await throws: the first inner exception. GetBaseException unwrapped an AggregateException the task
                // threw itself, and gave the wrapper for a task faulted with several.
                if (done.IsFaulted)
                    ExceptionDispatchInfo.Capture(done.Exception!.InnerException!).Throw();
                throw new TaskCanceledException(done);
            }
            var results = new TResult[all.Count];
            for (int i = 0; i < all.Count; i++)
                results[i] = all[i].Result;
            return results;
        }
    }
}
