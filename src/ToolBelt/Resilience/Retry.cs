// ToolBelt drop-in — self-contained except for Guards/Guard.cs (copy that file too).
using System;
using System.Threading;
using System.Threading.Tasks;
using ToolBelt.Guards;

namespace ToolBelt.Resilience
{
    /// <summary>How the delay between retry attempts grows.</summary>
    public enum BackoffStrategy
    {
        /// <summary>The same delay before every retry.</summary>
        Constant,
        /// <summary>Delay grows linearly: base, 2·base, 3·base, ...</summary>
        Linear,
        /// <summary>Delay doubles each attempt: base, 2·base, 4·base, ... (capped at <see cref="RetryPolicy.MaxDelay"/>).</summary>
        Exponential,
    }

    /// <summary>Configuration for <see cref="Retry"/>. All time-based behavior is driven through an injectable delay delegate so tests are deterministic.</summary>
    public sealed class RetryPolicy
    {
        /// <summary>Total attempts, including the first. Must be at least 1. A value of 1 means "no retries".</summary>
        public int MaxAttempts { get; set; } = 3;

        /// <summary>The base delay used by the backoff strategy. Must not be negative.</summary>
        public TimeSpan BaseDelay { get; set; } = TimeSpan.FromMilliseconds(100);

        /// <summary>
        /// Upper bound on any single computed delay (applies to <see cref="BackoffStrategy.Exponential"/> in particular).
        /// <see cref="Timeout.InfiniteTimeSpan"/> means no cap; any other negative value is rejected.
        /// </summary>
        public TimeSpan MaxDelay { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>The backoff shape between attempts.</summary>
        public BackoffStrategy Backoff { get; set; } = BackoffStrategy.Exponential;

        /// <summary>Decides whether a thrown exception is retryable. Default: retry any exception.</summary>
        public Func<Exception, bool> ShouldRetry { get; set; } = static _ => true;

        /// <summary>
        /// The delay implementation. Defaults to <see cref="Task.Delay(TimeSpan, CancellationToken)"/>, waited
        /// in pieces when the delay is longer than it accepts and rounded up to whole milliseconds (Task.Delay
        /// truncates); a negative delay other than <see cref="Timeout.InfiniteTimeSpan"/> is rejected. Tests replace this with a delegate that records
        /// the requested delay and returns immediately, so no wall-clock time passes. One that throws or faults
        /// (other than for the caller's cancellation) ends the run with an <see cref="AggregateException"/> holding
        /// the operation's exception, then the delay's.
        /// </summary>
        public Func<TimeSpan, CancellationToken, Task> DelayAsync { get; set; } = LongDelay;

        private static async Task LongDelay(TimeSpan delay, CancellationToken cancellationToken)
        {
            // As Task.Delay: truncated, -1.5 ms became -1 (infinite) and waited for good, and -0.5 ms returned at once.
            if (delay < TimeSpan.Zero && delay != Timeout.InfiniteTimeSpan)
                throw new ArgumentOutOfRangeException(nameof(delay), delay, "Delay must not be negative (or Timeout.InfiniteTimeSpan).");
            // Task.Delay takes at most int.MaxValue milliseconds on every target.
            var longest = TimeSpan.FromMilliseconds(int.MaxValue);
            while (delay > longest)
            {
                await Task.Delay(longest, cancellationToken).ConfigureAwait(false);
                delay -= longest;
            }
            await Task.Delay(RoundUp(delay), cancellationToken).ConfigureAwait(false);   // at most longest, rounded
        }

        // Rounded up to whole milliseconds, which Task.Delay truncates to: a 0.5 ms backoff retried at once.
        private static TimeSpan RoundUp(TimeSpan t) => t.Ticks % TimeSpan.TicksPerMillisecond == 0 ? t
            : TimeSpan.FromTicks(t.Ticks - t.Ticks % TimeSpan.TicksPerMillisecond + TimeSpan.TicksPerMillisecond);

        internal void Validate()
        {
            if (BaseDelay < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(BaseDelay), BaseDelay, "BaseDelay must not be negative.");
            if (MaxDelay < TimeSpan.Zero && MaxDelay != Timeout.InfiniteTimeSpan)
                throw new ArgumentOutOfRangeException(nameof(MaxDelay), MaxDelay, "MaxDelay must not be negative (use Timeout.InfiniteTimeSpan for no cap).");
            // Null DelayAsync replaced the operation's exception with a NullReferenceException; null ShouldRetry threw inside
            // the exception filter, which the runtime swallows, so it silently never retried.
            if (DelayAsync is null) throw new ArgumentNullException(nameof(DelayAsync));
            // An undefined strategy backed off as Constant without a word.
            if (Backoff < BackoffStrategy.Constant || Backoff > BackoffStrategy.Exponential)
                throw new ArgumentOutOfRangeException(nameof(Backoff), Backoff, "Must be Constant, Linear or Exponential.");
            if (ShouldRetry is null) throw new ArgumentNullException(nameof(ShouldRetry));
        }

        /// <summary>Computes the delay before the retry that follows a failed attempt (1-based attempt number).</summary>
        public TimeSpan DelayForAttempt(int attempt)
        {
            Guard.Positive(attempt);
            Validate();
            // A zero base stays zero: 0 · 2^1024 is NaN, which mapped to the cap (or to forever with no cap).
            if (BaseDelay == TimeSpan.Zero) return TimeSpan.Zero;
            double factor = Backoff switch
            {
                BackoffStrategy.Constant => 1,
                BackoffStrategy.Linear => attempt,
                BackoffStrategy.Exponential => Math.Pow(2, attempt - 1),
                _ => 1,
            };

            // Return MaxDelay directly when the computed delay meets/exceeds the cap or is non-finite
            // (exponential growth overflows double to Infinity). Reconstructing via FromMilliseconds at
            // the extreme could itself overflow the TimeSpan range.
            TimeSpan cap = MaxDelay == Timeout.InfiniteTimeSpan ? TimeSpan.MaxValue : MaxDelay;
            if (double.IsNaN(factor) || !(factor < 9.2233720368547758e18))
                return cap;
            // In whole ticks: through milliseconds and back, a delay lost a tick (Constant 3 ticks gave 2). The factor is a
            // whole number below 2^63 here. The cap is compared with the exact product, not a double one: near 2^63 ticks
            // the double rounded a delay 200 ticks under the cap up to it.
            long ticks;
            try { ticks = checked(BaseDelay.Ticks * (long)factor); }
            catch (OverflowException) { return cap; }
            return ticks >= cap.Ticks ? cap : TimeSpan.FromTicks(ticks);
        }
    }

    /// <summary>
    /// Retries a delegate according to a <see cref="RetryPolicy"/>. When every attempt fails, the final
    /// exception is rethrown with its original stack trace preserved.
    /// </summary>
    public static class Retry
    {
        /// <summary>Runs an async operation with retries, returning its result.</summary>
        public static async Task<T> ExecuteAsync<T>(
            Func<CancellationToken, Task<T>> operation,
            RetryPolicy policy,
            CancellationToken cancellationToken = default)
        {
            Guard.NotNull(operation);
            Guard.NotNull(policy);
            Guard.Positive(policy.MaxAttempts, nameof(policy) + "." + nameof(policy.MaxAttempts));
            policy.Validate(); // up front, so a bad delay can't replace the operation's own exception later

            for (int attempt = 1; ; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                bool nullTask = false;
                try
                {
                    // A null task threw NullReferenceException, which was retried with backoff until the attempts ran out.
                    Task<T>? running = operation(cancellationToken);
                    if (running is null)
                    {
                        nullTask = true;
                        throw new InvalidOperationException("The operation returned a null task.");
                    }
                    return await OnPool(running).ConfigureAwait(false);
                }
                // ShouldRetry is called in the catch, not a filter: an exception thrown inside a filter is swallowed and the
                // filter taken as false, so a predicate's own bug vanished and the operation's exception came out instead.
                // The last attempt comes in too when the caller cancelled: its failure came out as itself, where the same
                // failure on an earlier attempt came out as a cancellation.
                catch (Exception ex) when (!nullTask && (attempt < policy.MaxAttempts || cancellationToken.IsCancellationRequested))
                {
                    // The caller cancelled: stop now, with the operation's own cancellation if it threw one. It went through
                    // ShouldRetry and a backoff, and came out as the delay's TaskCanceledException (or waited out a delay that
                    // ignored the token). The attempt's own failure is kept as the inner exception.
                    if (cancellationToken.IsCancellationRequested)
                    {
                        if (ex is OperationCanceledException) throw;
                        throw new OperationCanceledException("The operation was canceled; InnerException holds the attempt's failure.", ex, cancellationToken);
                    }
                    if (!policy.ShouldRetry(ex)) throw;   // the last attempt, here only when cancelled, threw above
                    var delay = policy.DelayForAttempt(attempt);
                    // A custom delay that threw (or faulted) came out alone, and the operation's exception was lost: both
                    // come out, the operation's first. The caller's cancellation still comes out as the delay's.
                    Task? wait;
                    try { wait = policy.DelayAsync(delay, cancellationToken); }
                    catch (Exception delayEx) when (!(delayEx is OperationCanceledException && cancellationToken.IsCancellationRequested))
                    {
                        throw DelayFailed(ex, delayEx);
                    }
                    // A custom delay returning null threw NullReferenceException here, and the operation's exception was lost.
                    if (wait is null) throw new InvalidOperationException("RetryPolicy.DelayAsync returned null instead of a task.", ex);
                    try { await OnPool(wait).ConfigureAwait(false); }
                    catch (Exception delayEx) when (!(delayEx is OperationCanceledException && cancellationToken.IsCancellationRequested))
                    {
                        throw DelayFailed(ex, delayEx);
                    }
                }
            }
        }

        /// <summary>Runs an async operation with retries (no return value).</summary>
        public static Task ExecuteAsync(
            Func<CancellationToken, Task> operation,
            RetryPolicy policy,
            CancellationToken cancellationToken = default)
        {
            Guard.NotNull(operation);
            // A null task is passed on as null, so the generic overload reports it rather than retrying it.
            return ExecuteAsync<bool>(ct => operation(ct) is Task t ? Done(t) : null!, policy, cancellationToken);
        }

        // A task not yet complete resumes on the pool, not on the thread that completes it: awaited directly, that thread's
        // SetResult or SetException ran the next attempt inside it and returned only when the loop next waited.
        private static Task<TResult> OnPool<TResult>(Task<TResult> task) => task.IsCompleted ? task
            : task.ContinueWith(t => t, CancellationToken.None, TaskContinuationOptions.DenyChildAttach, TaskScheduler.Default).Unwrap();

        private static Task OnPool(Task task) => task.IsCompleted ? task
            : task.ContinueWith(t => t, CancellationToken.None, TaskContinuationOptions.DenyChildAttach, TaskScheduler.Default).Unwrap();

        private static AggregateException DelayFailed(Exception operation, Exception delay) =>
            new AggregateException("RetryPolicy.DelayAsync failed after the operation did; InnerExceptions holds the operation's exception, then the delay's.", operation, delay);

        private static async Task<bool> Done(Task task)
        {
            await task.ConfigureAwait(false);
            return true;
        }
    }
}
