// ToolBelt drop-in — also copy Logging/Log.cs.
using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;

namespace ToolBelt.Logging
{
    /// <summary>Wraps a sink with a predicate — only matching events pass through. A composable decorator.</summary>
    public sealed class FilterSink : ILogSink
    {
        private readonly ILogSink _inner;
        private readonly Func<LogEvent, bool> _predicate;
        private readonly bool _ownsInner;
        private volatile bool _disposed;

        public FilterSink(ILogSink inner, Func<LogEvent, bool> predicate, bool ownsInner = false)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _predicate = predicate ?? throw new ArgumentNullException(nameof(predicate));
            _ownsInner = ownsInner;
        }

        /// <summary>A filter that only lets through events at or above <paramref name="minimum"/>.</summary>
        public static FilterSink MinimumLevel(ILogSink inner, LogLevel minimum, bool ownsInner = false)
            => new FilterSink(inner, AtLeast(minimum), ownsInner);

        // An undefined level (99) was accepted, and every event, Fatal too, was dropped without a word.
        internal static Func<LogEvent, bool> AtLeast(LogLevel minimum)
        {
            if (minimum < LogLevel.Trace || minimum > LogLevel.Fatal)
                throw new ArgumentOutOfRangeException(nameof(minimum), minimum, "Level must be a defined LogLevel.");
            return e => e.Level >= minimum;
        }

        public void Emit(LogEvent logEvent)
        {
            if (logEvent is null) throw new ArgumentNullException(nameof(logEvent));   // every sink does the same
            // Events after Dispose went on to the inner sink; every other sink throws, as this one now does.
            if (_disposed) throw new ObjectDisposedException(nameof(FilterSink));
            if (_predicate(logEvent)) _inner.Emit(logEvent);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_ownsInner) _inner.Dispose();
        }
    }

    /// <summary>
    /// Routes each event to every sink whose predicate matches (e.g. errors to one file, everything to
    /// another). An event matching no route is dropped; add a catch-all route (<c>_ =&gt; true</c>) if that
    /// is not wanted. A route whose predicate or sink throws does not stop the others: every route is tried, then the
    /// failure is rethrown (an <see cref="AggregateException"/> if several failed).
    /// </summary>
    public sealed class RouterSink : ILogSink
    {
        // Copy-on-write: a route added while an event was being routed threw "Collection was modified".
        private (Func<LogEvent, bool> Predicate, ILogSink Sink)[] _routes = new (Func<LogEvent, bool>, ILogSink)[0];
        private readonly object _gate = new object();
        private readonly bool _ownsSinks;
        private volatile bool _disposed;

        public RouterSink(bool ownsSinks = false) => _ownsSinks = ownsSinks;

        public RouterSink AddRoute(Func<LogEvent, bool> predicate, ILogSink sink)
        {
            if (predicate is null) throw new ArgumentNullException(nameof(predicate));
            if (sink is null) throw new ArgumentNullException(nameof(sink));
            lock (_gate)
            {
                // A route added after Dispose was accepted and its owned sink never disposed.
                if (_disposed) throw new ObjectDisposedException(nameof(RouterSink));
                var routes = new (Func<LogEvent, bool>, ILogSink)[_routes.Length + 1];
                Array.Copy(_routes, routes, _routes.Length);
                routes[_routes.Length] = (predicate, sink);
                System.Threading.Volatile.Write(ref _routes, routes);
            }
            return this;
        }

        /// <summary>Routes events at or above <paramref name="minimum"/> to <paramref name="sink"/>.</summary>
        public RouterSink AddLevelRoute(LogLevel minimum, ILogSink sink) => AddRoute(FilterSink.AtLeast(minimum), sink);

        public void Emit(LogEvent logEvent)
        {
            if (logEvent is null) throw new ArgumentNullException(nameof(logEvent));   // every sink does the same
            if (_disposed) throw new ObjectDisposedException(nameof(RouterSink));      // events after Dispose went on
            List<Exception>? errors = null;
            foreach (var route in System.Threading.Volatile.Read(ref _routes))
            {
                try
                {
                    if (route.Predicate(logEvent))
                        route.Sink.Emit(logEvent);
                }
                catch (Exception ex)
                {
                    (errors ??= new List<Exception>()).Add(ex);
                }
            }
            if (errors == null) return;
            if (errors.Count == 1) ExceptionDispatchInfo.Capture(errors[0]).Throw();
            throw new AggregateException(errors);
        }

        public void Dispose()
        {
            (Func<LogEvent, bool> Predicate, ILogSink Sink)[] routes;
            lock (_gate)   // with AddRoute, so a route is either refused or disposed here
            {
                if (_disposed) return;
                _disposed = true;
                routes = _routes;
            }
            if (!_ownsSinks) return;
            foreach (var route in routes)
            {
                try { route.Sink.Dispose(); } catch { /* best-effort */ }
            }
        }
    }

    /// <summary>
    /// Suppresses a flood of the identical message (same level, category and text), forwarding the first occurrence
    /// and a "(repeated N times)" summary for what it swallowed. The summary is written when the next event arrives
    /// after the window has elapsed or with a different message, or on <see cref="Dispose"/>; there is no timer, so a
    /// flood that stops with nothing logged after it is summarized only when the sink is disposed. A
    /// single repeating error can no longer fill a disk. Uses an injectable clock and tracks only the current
    /// run of identical messages, so its memory is bounded.
    /// </summary>
    public sealed class RateLimitedSink : ILogSink
    {
        private readonly ILogSink _inner;
        private readonly TimeSpan _window;
        private readonly Func<DateTimeOffset> _clock;
        private readonly bool _ownsInner;
        private readonly object _gate = new object();

        private bool _hasCurrent;
        private LogLevel _currentLevel;
        private string _currentCategory = string.Empty;
        private string _currentMessage = string.Empty;
        private DateTimeOffset _windowStart;
        private long _suppressed;   // an int wrapped negative after 2^31 repeats and the summary vanished
        private LogEvent? _lastSuppressed;
        private bool _disposed;
        // Each forwarded event starts a run, written outside the lock. A run's "(repeated N times)" summary taken while
        // that first write is still in flight is handed to its writer, which writes it after: under concurrency the
        // summary was written before the event it summarized. Keyed by run, with the summaries handed over. The event that
        // ended the run is handed over after its summary (with its own run, which that writer then carries on): written
        // at once, a thread's A, A, A, B came out as B before "A (repeated 3 times)".
        private long _run;
        private readonly Dictionary<long, List<(LogEvent Event, long Run)>?> _inFlight = new Dictionary<long, List<(LogEvent Event, long Run)>?>();
        private bool _disposeDeferred;
        // Runs whose first event was handed over and not yet written. The thread's next event goes after it even with no
        // summary to hand over: written at once, A (in flight elsewhere), A, B, C came out C before B.
        private readonly HashSet<long> _handedRuns = new HashSet<long>();

        public RateLimitedSink(ILogSink inner, TimeSpan window, Func<DateTimeOffset>? clock = null, bool ownsInner = false)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            if (window <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(window), window, "Window must be positive.");
            _window = window;
            _clock = clock ?? (() => DateTimeOffset.Now);
            _ownsInner = ownsInner;
        }

        public void Emit(LogEvent logEvent)
        {
            if (logEvent is null) throw new ArgumentNullException(nameof(logEvent));   // every sink does the same
            DateTimeOffset now = _clock();
            LogEvent? summary;
            long run;
            bool handedOver = false;
            // The inner sink is called outside the lock: a blocking AsyncLogSink inside, whose consumer logged back
            // through this sink, deadlocked (the consumer waited for the lock, the lock's holder for queue space).
            lock (_gate)
            {
                // After Dispose a repeat was counted and never summarized (and a new message went on to a disposed sink).
                if (_disposed) throw new ObjectDisposedException(nameof(RateLimitedSink));
                bool same = _hasCurrent && logEvent.Level == _currentLevel
                    && string.Equals(logEvent.Category, _currentCategory, StringComparison.Ordinal)
                    && string.Equals(logEvent.Message, _currentMessage, StringComparison.Ordinal);
                // now >= _windowStart: a wall clock stepped back (NTP, a VM resume) muted the message until it passed the old time.
                if (same && now >= _windowStart && now - _windowStart < _window)
                {
                    _suppressed++;
                    _lastSuppressed = logEvent;
                    return;
                }
                summary = TakeSummary();
                long previous = _run;
                run = ++_run;
                _inFlight[run] = null;
                if (_inFlight.ContainsKey(previous) && (summary != null || _handedRuns.Contains(previous)))
                {
                    if (summary != null) Hand(previous, summary, 0);
                    Hand(previous, logEvent, run);
                    _handedRuns.Add(run);
                    summary = null;
                    handedOver = true;
                }
                // The window starts before the write: an inner sink that threw left it unstarted, so a flood of a message
                // that failed to write was never suppressed.
                _hasCurrent = true;
                _currentLevel = logEvent.Level;
                _currentCategory = logEvent.Category;
                _currentMessage = logEvent.Message;
                _windowStart = now;
                _suppressed = 0;
                _lastSuppressed = null;
            }
            if (handedOver) return;   // the earlier run's writer writes it (and reports its errors)
            var errors = new List<Exception>();
            if (summary != null)
            {
                try { _inner.Emit(summary); }
                catch (Exception ex) { errors.Add(ex); }                            // still write the new event
            }
            try { _inner.Emit(logEvent); }
            catch (Exception ex) { errors.Add(ex); }
            // Write what was handed to this run while it was in flight; an event handed over makes its run this writer's.
            for (long current = run; current != 0;)
            {
                List<(LogEvent Event, long Run)>? handed;
                bool dispose = false;
                lock (_gate)
                {
                    _inFlight.TryGetValue(current, out handed);
                    if (handed != null) _inFlight[current] = null;
                    else
                    {
                        _inFlight.Remove(current);
                        dispose = _disposeDeferred && _inFlight.Count == 0;
                        if (dispose) _disposeDeferred = false;
                    }
                }
                if (handed == null)
                {
                    if (dispose)
                    {
                        try { _inner.Dispose(); }
                        catch (Exception ex) { errors.Add(ex); }
                    }
                    break;
                }
                foreach (var (e, next) in handed)
                {
                    try { _inner.Emit(e); }
                    catch (Exception ex) { errors.Add(ex); }
                    if (next == 0) continue;
                    // Handed over last: nothing more comes to this run once a later one has started.
                    lock (_gate)
                    {
                        _inFlight.Remove(current);
                        _handedRuns.Remove(next);   // written: what comes now may go straight to the sink
                    }
                    current = next;
                }
            }
            if (errors.Count == 1) ExceptionDispatchInfo.Capture(errors[0]).Throw();
            if (errors.Count > 1) throw new AggregateException(errors);   // all of them, not just one
        }

        // The summary, or null once handed to the current run's writer while its first write is still in flight.
        private LogEvent? HandOver(LogEvent? summary)
        {
            if (summary == null || !_inFlight.ContainsKey(_run)) return summary;
            Hand(_run, summary, 0);
            return null;
        }

        private void Hand(long run, LogEvent logEvent, long itsRun)
        {
            List<(LogEvent Event, long Run)>? handed = _inFlight[run];
            if (handed == null) _inFlight[run] = handed = new List<(LogEvent Event, long Run)>();
            handed.Add((logEvent, itsRun));
        }

        private LogEvent? TakeSummary()
        {
            long suppressed = _suppressed;
            LogEvent? last = _lastSuppressed;
            _suppressed = 0;
            _lastSuppressed = null;
            if (suppressed > 0 && last != null)
            {
                // Stamped with the last repeat, not the flush, which can come hours later.
                return new LogEvent(last.Timestamp, last.Level, last.Category,
                    last.Message + $" (repeated {suppressed} times)", last.Exception);
            }
            return null;
        }

        public void Dispose()
        {
            LogEvent? summary;
            bool disposeNow;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                summary = HandOver(TakeSummary());
                // An owned sink still being written is disposed by the last of those writes, after any summary handed to it.
                disposeNow = _ownsInner && _inFlight.Count == 0;
                if (_ownsInner && !disposeNow) _disposeDeferred = true;
            }
            try { if (summary != null) _inner.Emit(summary); }
            finally { if (disposeNow) _inner.Dispose(); } // a throwing summary left the owned sink open
        }
    }
}
