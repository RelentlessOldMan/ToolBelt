// ToolBelt drop-in — fully self-contained (BCL only).
using System;

namespace ToolBelt.Resilience
{
    /// <summary>
    /// A leading-edge throttle: <see cref="TryAcquire"/> succeeds at most once per <c>interval</c>. The
    /// first call always succeeds; subsequent calls succeed only once the interval has elapsed since the
    /// last success. Time is read through an injectable clock so behavior is deterministic in tests; if that clock
    /// steps back, the interval restarts from the new time rather than refusing calls for the length of the jump.
    /// Not thread-safe.
    /// </summary>
    public sealed class Throttle
    {
        private readonly TimeSpan _interval;
        private readonly Func<DateTimeOffset> _clock;
        private DateTimeOffset? _lastAcquired;

        public Throttle(TimeSpan interval, Func<DateTimeOffset>? clock = null)
        {
            if (interval < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(interval), interval, "Interval must not be negative.");
            _interval = interval;
            _clock = clock ?? (static () => DateTimeOffset.UtcNow);
        }

        /// <summary>Attempts to pass the throttle. Returns true (and records "now") if the interval has elapsed.</summary>
        public bool TryAcquire()
        {
            var now = _clock();
            if (_lastAcquired != null && now < _lastAcquired.Value) _lastAcquired = now; // the clock stepped back
            if (_lastAcquired is null || now - _lastAcquired.Value >= _interval)
            {
                _lastAcquired = now;
                return true;
            }
            return false;
        }

        /// <summary>
        /// How long until the next acquire would succeed (zero if it would succeed now). A clock seen stepping back here
        /// restarts the interval, as in <see cref="TryAcquire"/>.
        /// </summary>
        public TimeSpan TimeUntilNext
        {
            get
            {
                if (_lastAcquired is null)
                    return TimeSpan.Zero;
                var now = _clock();
                // Restarted here too: clamped to no time elapsed, it reported the whole interval until the clock caught up
                // with the old success (a 50 s step back waited 50 s), and a TryAcquire when the interval it reported had
                // passed was refused, being the first to see the step and restarting there.
                if (now < _lastAcquired.Value) _lastAcquired = now;
                var elapsed = now - _lastAcquired.Value;
                var remaining = _interval - elapsed;
                return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
            }
        }
    }
}
