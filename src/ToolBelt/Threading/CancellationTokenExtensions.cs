// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Threading;
using System.Threading.Tasks;

namespace ToolBelt.Threading
{
    /// <summary>
    /// Small helpers the BCL leaves out: awaiting a <see cref="CancellationToken"/> directly, and building a
    /// linked source that also fires after a timeout.
    /// </summary>
    public static class CancellationTokenExtensions
    {
        /// <summary>
        /// Returns a task that completes when <paramref name="token"/> is canceled. If the token is already
        /// canceled, the task is already completed; if the token can never be canceled
        /// (<see cref="CancellationToken.None"/>), the task never completes. Useful as one arm of a
        /// <see cref="Task.WhenAny(Task[])"/>. The internal registration is released as soon as the task
        /// completes, so there is no leak once cancellation fires — but a long-lived token whose
        /// <c>WhenCanceled</c> task is awaited and never cancels keeps that registration alive; prefer
        /// short-lived or linked tokens.
        /// </summary>
        public static Task WhenCanceled(this CancellationToken token)
        {
            if (token.IsCancellationRequested)
                return Task.CompletedTask;
            if (!token.CanBeCanceled)
                return new TaskCompletionSource<bool>().Task; // never cancels -> never completes

            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationTokenRegistration registration = token.Register(
                static state => ((TaskCompletionSource<bool>)state!).TrySetResult(true), tcs);

            // Dispose the registration once the task completes (i.e. on cancellation) to free the callback.
            tcs.Task.ContinueWith(
                static (_, state) => ((CancellationTokenRegistration)state!).Dispose(),
                registration,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);

            return tcs.Task;
        }

        /// <summary>
        /// Creates a <see cref="CancellationTokenSource"/> that is canceled when either <paramref name="token"/>
        /// is canceled or <paramref name="timeout"/> elapses, whichever comes first. The caller owns and must
        /// dispose the returned source.
        /// </summary>
        public static CancellationTokenSource CreateLinkedTimeout(this CancellationToken token, TimeSpan timeout)
        {
            if (timeout < TimeSpan.Zero && timeout != Timeout.InfiniteTimeSpan)
                throw new ArgumentOutOfRangeException(nameof(timeout), timeout, "Timeout must be non-negative or Timeout.InfiniteTimeSpan.");

            var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            try
            {
                // Rounded up to whole milliseconds, which CancelAfter truncates to: 0.5 ms cancelled at once. Just past the
                // longest whole delay the runtime accepts, the truncated value is kept.
                bool scheduled = false;
                if (timeout.Ticks % TimeSpan.TicksPerMillisecond != 0   // never Infinite (-1 ms, whole)
                    && timeout.Ticks <= long.MaxValue - TimeSpan.TicksPerMillisecond)
                {
                    try
                    {
                        cts.CancelAfter(TimeSpan.FromTicks(timeout.Ticks - timeout.Ticks % TimeSpan.TicksPerMillisecond + TimeSpan.TicksPerMillisecond));
                        scheduled = true;
                    }
                    catch (ArgumentOutOfRangeException) { }
                }
                if (!scheduled) cts.CancelAfter(timeout); // throws above the runtime's limit (about 24.8 days on .NET Framework)
            }
            catch (ArgumentOutOfRangeException ex)
            {
                cts.Dispose(); // don't leave it registered on the caller's token
                // The BCL's exception named "delay", a parameter the caller never saw.
                throw new ArgumentOutOfRangeException(nameof(timeout), timeout,
                    "Timeout exceeds the longest this runtime can schedule (int.MaxValue milliseconds on .NET Framework). " + ex.Message);
            }
            catch
            {
                cts.Dispose();
                throw;
            }
            return cts;
        }
    }
}
