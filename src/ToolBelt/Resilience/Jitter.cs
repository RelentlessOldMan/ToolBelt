// ToolBelt drop-in — fully self-contained (BCL only).
using System;

namespace ToolBelt.Resilience
{
    /// <summary>How much randomness to fold into a backoff delay.</summary>
    public enum JitterMode
    {
        /// <summary>No jitter — the delay is returned unchanged.</summary>
        None,
        /// <summary>Full jitter: a uniform random delay in <c>[0, delay)</c> (AWS "full jitter").</summary>
        Full,
        /// <summary>Equal jitter: half the delay plus a uniform random part of the other half, so in <c>[delay/2, delay)</c> (a one-tick delay, with no whole tick in that range, is returned unchanged).</summary>
        Equal,
    }

    /// <summary>
    /// Adds randomized jitter to a backoff delay to spread out retries and avoid thundering-herd
    /// synchronization. The randomness source is injected as a function returning a value in [0, 1), so
    /// results are deterministic in tests. Pairs with <c>RetryPolicy</c>. Computed in ticks, so sub-millisecond
    /// delays keep their jitter on every target.
    /// </summary>
    public static class Jitter
    {
        /// <summary>Applies <paramref name="mode"/> to <paramref name="delay"/> using <paramref name="random"/> (values in [0, 1)).</summary>
        public static TimeSpan Apply(TimeSpan delay, JitterMode mode, Func<double> random)
        {
            if (delay < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(delay), delay, "Delay must not be negative.");
            // An undefined mode returned the delay unchanged, as None, so a retry storm went unjittered without a word.
            if (mode < JitterMode.None || mode > JitterMode.Equal)
                throw new ArgumentOutOfRangeException(nameof(mode), mode, "Must be None, Full or Equal.");
            if (mode == JitterMode.None)
                return delay;
            if (random is null)
                throw new ArgumentNullException(nameof(random));

            double r = random();
            if (!(r >= 0 && r < 1)) // written so NaN fails too: it gave a delay of about -10.7 million days
                throw new ArgumentOutOfRangeException(nameof(random), r, "Random source must return a value in [0, 1).");

            long ticks = delay.Ticks;
            // Rounded up: rounded down, an odd tick count fell below delay/2 (3 ticks gave 1).
            long half = ticks - ticks / 2;
            long result = mode switch
            {
                JitterMode.Full => (long)(ticks * r),
                JitterMode.Equal => half + (long)((ticks - half) * r),
                _ => ticks,
            };
            return TimeSpan.FromTicks(result);
        }
    }
}
