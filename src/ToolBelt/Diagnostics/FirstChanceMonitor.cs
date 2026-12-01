// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace ToolBelt.Diagnostics
{
    /// <summary>One exception seen by a <see cref="FirstChanceMonitor"/>.</summary>
    public sealed class FirstChanceRecord
    {
        internal FirstChanceRecord(Exception exception, DateTimeOffset time, int occurrence, int suppressedSinceLast)
        {
            Exception = exception;
            Time = time;
            Occurrence = occurrence;
            SuppressedSinceLast = suppressedSinceLast;
        }

        public Exception Exception { get; }
        public DateTimeOffset Time { get; }

        /// <summary>How many times this exception type + message has been thrown so far (1 for the first).</summary>
        public int Occurrence { get; }

        /// <summary>Repeats of this signature that were throttled since it was last reported.</summary>
        public int SuppressedSinceLast { get; }

        public override string ToString()
            => Time.ToString("HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture)
               + $" first-chance {Exception.GetType().FullName}: {FirstChanceMonitor.MessageOf(Exception)}"
               + (SuppressedSinceLast > 0 ? $" (+{SuppressedSinceLast} similar suppressed)" : "");
    }

    /// <summary>
    /// Reports exceptions the moment they are <em>thrown</em> — including ones that are later caught and swallowed —
    /// via <see cref="AppDomain.FirstChanceException"/>. This is how you find the <c>catch { }</c> that hides the real
    /// failure, or the parser that throws ten thousand times a second. Safe to leave on: it ignores exceptions thrown
    /// from inside its own callback (no recursion), skips ignored types (e.g. <see cref="OperationCanceledException"/>),
    /// and throttles each distinct type+message to one report per <see cref="ThrottleWindow"/>, counting the rest.
    /// Dispose to detach.
    /// </summary>
    public sealed class FirstChanceMonitor : IDisposable
    {
        private readonly Action<FirstChanceRecord> _report;
        private readonly Func<DateTimeOffset> _clock;
        private readonly ConcurrentDictionary<string, Signature> _seen = new ConcurrentDictionary<string, Signature>();

        /// <summary>Distinct type+message signatures tracked before new messages are folded into one per type.</summary>
        public const int MaxSignatures = 1000;

        /// <summary>Longest message kept in a signature; longer ones are cut and end with "…".</summary>
        public const int MaxMessageLength = 500;

        private int _signatures, _overflowKeys;
        private readonly HashSet<Type> _ignored = new HashSet<Type>();
        private readonly object _ignoredGate = new object();
        private int _attached;

        // The monitors whose callback is running on this thread. One static flag made every other monitor blind to
        // exceptions thrown (or observed) inside one monitor's reporter.
        [ThreadStatic] private static List<FirstChanceMonitor>? t_inCallback;

        private sealed class Signature
        {
            public int Count;
            public int Suppressed;
            // A flag, not a MinValue sentinel: a clock at MinValue left every signature unreported, so none was throttled.
            public bool Reported;
            public DateTimeOffset LastReported;
        }

        /// <param name="report">Called synchronously on the throwing thread — keep it fast and non-blocking.</param>
        /// <param name="attach">Subscribe immediately (default) — pass false to test via <see cref="Observe"/>.</param>
        /// <param name="clock">Time source for throttling (default: UTC now; a clock that steps backwards never mutes reports, and one that throws gives way to UTC now).</param>
        public FirstChanceMonitor(Action<FirstChanceRecord> report, bool attach = true, Func<DateTimeOffset>? clock = null)
        {
            _report = report ?? throw new ArgumentNullException(nameof(report));
            _clock = clock ?? (() => DateTimeOffset.UtcNow);
            Ignore<OperationCanceledException>();
            if (attach)
            {
                _attached = 1;
                AppDomain.CurrentDomain.FirstChanceException += OnFirstChance;
            }
        }

        /// <summary>Minimum time between reports of the same type+message (default 10 s; zero reports everything; negative throws).</summary>
        // A negative window was accepted and silently turned throttling off.
        public TimeSpan ThrottleWindow
        {
            get => _throttleWindow;
            set => _throttleWindow = value >= TimeSpan.Zero ? value
                : throw new ArgumentOutOfRangeException(nameof(value), value, "The throttle window must not be negative.");
        }

        private TimeSpan _throttleWindow = TimeSpan.FromSeconds(10);

        /// <summary>Optional extra filter: return false to skip an exception entirely.</summary>
        public Func<Exception, bool>? Filter { get; set; }

        /// <summary>Ignore an exception type and its subclasses. <see cref="OperationCanceledException"/> is ignored by default.</summary>
        public FirstChanceMonitor Ignore<T>() where T : Exception => Ignore(typeof(T));

        public FirstChanceMonitor Ignore(Type exceptionType)
        {
            if (exceptionType is null) throw new ArgumentNullException(nameof(exceptionType));
            if (!typeof(Exception).IsAssignableFrom(exceptionType)) throw new ArgumentException("Not an exception type.", nameof(exceptionType));
            lock (_ignoredGate) _ignored.Add(exceptionType);
            return this;
        }

        /// <summary>Stop ignoring a type (e.g. to see cancellations too).</summary>
        public FirstChanceMonitor Unignore<T>() where T : Exception
        {
            lock (_ignoredGate) _ignored.Remove(typeof(T));
            return this;
        }

        /// <summary>Counts per "Type: message" signature since creation.</summary>
        public IReadOnlyDictionary<string, int> Counts()
        {
            var d = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var kv in _seen) d[kv.Key] = Volatile.Read(ref kv.Value.Count);
            return d;
        }

        private void OnFirstChance(object? sender, FirstChanceExceptionEventArgs e) => Observe(e.Exception);

        /// <summary>Processes one exception as if it had just been thrown (the event handler calls this).</summary>
        public void Observe(Exception exception)
        {
            if (exception is null) return;
            var active = t_inCallback ??= new List<FirstChanceMonitor>();
            if (active.Contains(this)) return;
            active.Add(this);
            try
            {
                if (IsIgnored(exception.GetType())) return;
                if (Filter != null && !Filter(exception)) return;
                // The message is cut to MaxMessageLength: whole messages were kept, so 300 large ones held 600 MB.
                string message = MessageOf(exception);
                if (message.Length > MaxMessageLength)
                {
                    int cut = MaxMessageLength;
                    if (char.IsHighSurrogate(message[cut - 1])) cut--;
                    message = message.Substring(0, cut) + "…";
                }
                string key = exception.GetType().FullName + ": " + message;
                // Bounded: messages that embed values ("bad value 'x123' at line 4711") would otherwise add a signature per
                // throw for the life of the process. Past the cap, new messages share one per-type signature. The count is
                // kept here: ConcurrentDictionary.Count takes every lock, and the cap was checked apart from the add.
                // The per-type keys count toward the cap too, past which every type shares one key: they were free, so
                // many distinct exception types grew the table without bound.
                if (!_seen.TryGetValue(key, out Signature? sig))
                {
                    if (Interlocked.Increment(ref _signatures) > MaxSignatures)
                    {
                        Interlocked.Decrement(ref _signatures);
                        key = exception.GetType().FullName + ": (other messages)";
                        if (!_seen.TryGetValue(key, out sig))
                        {
                            if (Interlocked.Increment(ref _overflowKeys) > MaxSignatures)
                            {
                                Interlocked.Decrement(ref _overflowKeys);
                                key = "(other types): (other messages)";
                                sig = _seen.GetOrAdd(key, _ => new Signature());
                            }
                            else
                            {
                                var fresh = new Signature();
                                sig = _seen.GetOrAdd(key, fresh);
                                if (!ReferenceEquals(sig, fresh)) Interlocked.Decrement(ref _overflowKeys);
                            }
                        }
                    }
                    else
                    {
                        var fresh = new Signature();
                        sig = _seen.GetOrAdd(key, fresh);
                        if (!ReferenceEquals(sig, fresh)) Interlocked.Decrement(ref _signatures);   // another thread added it
                    }
                }
                // A clock that throws gives way to the system clock, as in Logger: the signature had been counted toward
                // the cap with a count of 0 and the exception was never reported.
                DateTimeOffset now;
                try { now = _clock(); }
                catch (Exception) { now = DateTimeOffset.UtcNow; }
                int occurrence, suppressed;
                lock (sig)
                {
                    if (sig.Count < int.MaxValue) sig.Count++; // saturates: it wrapped negative
                    occurrence = sig.Count;
                    if (sig.Reported && now >= sig.LastReported && now - sig.LastReported < ThrottleWindow)
                    {
                        if (sig.Suppressed < int.MaxValue) sig.Suppressed++;
                        return;
                    }
                    suppressed = sig.Suppressed;
                    sig.Suppressed = 0;
                    sig.Reported = true;
                    sig.LastReported = now;
                }
                _report(new FirstChanceRecord(exception, now, occurrence, suppressed));
            }
            catch
            {
                // A failing reporter must never turn every throw in the process into a second failure.
            }
            finally
            {
                active.Remove(this);
            }
        }

        // An exception whose Message threw was dropped without being counted or reported (and broke ToString).
        internal static string MessageOf(Exception exception)
        {
            try { return ReadMessage(exception) ?? string.Empty; }
            catch (Exception ex) { return "(its Message threw " + ex.GetType().FullName + ")"; }
        }

        // AggregateException.Message (on .NET Core) holds the message of every exception inside it, read recursively: a
        // chain of aggregates thousands deep overflowed the stack (which no catch stops), one made by reflection to contain
        // itself never returned, and a wide or deep one was huge. Past 32 levels or 256 exceptions inside, only the
        // aggregate's own message is read.
        private static string ReadMessage(Exception ex)
        {
            if (ex is AggregateException agg && !Shallow(agg))
                return (OwnMessage(agg) ?? agg.GetType().FullName) + " (the messages inside are nested too deeply to show)";
            return ex.Message;
        }

        private static bool Shallow(AggregateException agg)
        {
            var todo = new System.Collections.Generic.Stack<(AggregateException Aggregate, int Depth)>();
            todo.Push((agg, 0));
            int count = 0;   // the exceptions inside, not the aggregate itself (it started at 1, so exactly 256 cut)
            while (todo.Count > 0)
            {
                var (a, depth) = todo.Pop();
                var inner = a.InnerExceptions;
                if (inner.Count == 0) continue;
                count += inner.Count;
                if (depth == 32 || count > 256) return false;
                foreach (Exception e in inner)
                    if (e is AggregateException nested) todo.Push((nested, depth + 1));
            }
            return true;
        }

        // The message the aggregate was made with, without its members' (Exception's own field, on every runtime).
        private static string? OwnMessage(Exception ex)
        {
            try
            {
                return typeof(Exception).GetField("_message", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(ex) as string;
            }
            catch (Exception) { return null; }
        }

        private bool IsIgnored(Type t)
        {
            lock (_ignoredGate)
            {
                foreach (Type ignored in _ignored)
                    if (ignored.IsAssignableFrom(t)) return true;
            }
            return false;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _attached, 0) == 1)
                AppDomain.CurrentDomain.FirstChanceException -= OnFirstChance;
        }
    }
}
