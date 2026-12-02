// ToolBelt.Wpf drop-in — Windows-only (net8.0-windows), self-contained (WPF only).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Data;

namespace ToolBelt.Wpf
{
    /// <summary>One WPF data-binding failure.</summary>
    public sealed class BindingFailure
    {
        internal BindingFailure(int code, string message)
        {
            Code = code;
            Message = message;
            // WPF follows the path with "; DataItem=": a ';' inside an indexer ("Map[a;b].Name") cut the path at "Map[a".
            Path = PathBeforeDataItem(message) ?? PathBeforeSemicolon(message);
            TargetProperty = Between(message, "target property is '", '\'');
        }

        // These were regular expressions that rescanned the rest of the message from every "Path=" that led nowhere: a
        // 192,000-character message took 99 s inside WPF's binding engine, on the UI thread. Each is one pass now.
        private const string PathTag = "BindingExpression:Path=";

        // As "Path=(.*?); DataItem=": the first "Path=" with a "; DataItem=" after it, up to the first such.
        private static string? PathBeforeDataItem(string s)
        {
            const string Item = "; DataItem=";
            int last = s.LastIndexOf(Item, StringComparison.Ordinal);
            if (last < 0) return null;
            int start = s.IndexOf(PathTag, StringComparison.Ordinal);
            if (start < 0 || start + PathTag.Length > last) return null;
            start += PathTag.Length;
            return s.Substring(start, s.IndexOf(Item, start, StringComparison.Ordinal) - start);
        }

        // As "Path=((?:\[[^\]]*\]|[^;\[])*);": from the first "Path=" whose text, skipping [indexers] (which may hold
        // ';'), reaches a ';' before an unclosed '[' or the end. end[i] is where the scan from i stops, filled from the
        // right so every start shares it.
        private static string? PathBeforeSemicolon(string s)
        {
            int n = s.Length;
            var end = new int[n + 1];
            end[n] = -1;
            int close = -1;   // the nearest ']' at or after i
            for (int i = n - 1; i >= 0; i--)
            {
                char c = s[i];
                if (c == ']') close = i;
                end[i] = c == ';' ? i
                    : c == '[' ? (close < 0 ? -1 : end[close + 1])
                    : end[i + 1];
            }
            for (int at = s.IndexOf(PathTag, StringComparison.Ordinal); at >= 0; at = s.IndexOf(PathTag, at + 1, StringComparison.Ordinal))
            {
                int start = at + PathTag.Length;
                if (end[start] >= 0) return s.Substring(start, end[start] - start);
            }
            return null;
        }

        // As "open([^c]*)c": the first open has the first c after it, or no later open has one either.
        private static string? Between(string s, string open, char c)
        {
            int start = s.IndexOf(open, StringComparison.Ordinal);
            if (start < 0) return null;
            start += open.Length;
            int stop = s.IndexOf(c, start);
            return stop < 0 ? null : s.Substring(start, stop - start);
        }

        /// <summary>
        /// The WPF trace id (40 = path error, 4 = source not found, 23 = conversion failure, …); −1 for a line written
        /// through <see cref="System.Diagnostics.TraceListener.WriteLine(string)"/> whose id is not an int.
        /// </summary>
        public int Code { get; }

        public string Message { get; }

        /// <summary>The binding path, when the message names one.</summary>
        public string? Path { get; }

        /// <summary>The target dependency property, when the message names one.</summary>
        public string? TargetProperty { get; }

        public override string ToString() => $"Binding error {Code}: {Message}";
    }

    /// <summary>
    /// Makes WPF's silent data-binding failures visible. WPF only writes "System.Windows.Data Error: 40 :
    /// BindingExpression path error…" to the debugger output; a typo in a binding path otherwise just shows an empty
    /// field. Install a listener and every failure raises <see cref="BindingFailed"/> and is kept in <see cref="Failures"/>;
    /// with <see cref="ThrowOnFailure"/> the binding throws instead — the right setting in UI tests and debug builds so a
    /// broken binding fails loudly. Dispose to detach. Warnings (e.g. fallback values) are ignored unless
    /// <see cref="IncludeWarnings"/>. At most <see cref="MaxFailures"/> are kept (the oldest go first; every one is still
    /// raised).
    /// </summary>
    public sealed class BindingFailureListener : TraceListener
    {
        private readonly StringBuilder _pending = new StringBuilder();
        // A queue: at the cap, RemoveRange(0, 1) shifted the whole list on every failure.
        private readonly Queue<BindingFailure> _failures = new Queue<BindingFailure>();
        private readonly object _gate = new object();
        private int _disposed;
        private int _maxFailures = 10000;
        private const int MaxPendingChars = 1 << 16;

        // The trace level is process-wide: raise it once for the first listener and restore it after the last, so listeners
        // disposed in any order never switch tracing off under one that is still attached.
        private static readonly object LevelGate = new object();
        private static int _activeListeners;
        private static SourceLevels _originalLevel;

        private static readonly PropertyInfo[] OtherSources = typeof(PresentationTraceSources)
            .GetProperties(BindingFlags.Public | BindingFlags.Static)
            .Where(p => p.PropertyType == typeof(TraceSource) && p.Name != nameof(PresentationTraceSources.DataBindingSource))
            .ToArray();

        public BindingFailureListener()
        {
            lock (LevelGate)
            {
                var source = PresentationTraceSources.DataBindingSource;
                // Counted only once set up: a setup that threw left the count raised, so every later listener skipped the
                // setup and left DataBindingSource Off.
                if (_activeListeners == 0)
                {
                    // Refresh() turns binding tracing on when no debugger is attached, but re-reads config and resets the level:
                    // remember the app's level first and re-apply it, adding Warning if it lacks it. (Flags, not ordering:
                    // SourceLevels.All is -1, which a "< Warning" test would wrongly "raise" to Warning.)
                    _originalLevel = source.Switch.Level;
                    // Refresh() resets every WPF source, so the app's RoutedEventSource (and the rest) went Off for good.
                    SourceLevels[] others = OtherSources.Select(p => ((TraceSource)p.GetValue(null)!).Switch.Level).ToArray();
                    // Refresh() also runs Trace.Refresh(), which re-reads config for every Switch and TraceSource in the
                    // process and rebuilds Trace.Listeners: the app's own sources and switches fell back to their defaults
                    // and listeners it added in code were gone. Put them all back.
                    var snapshot = new TraceSnapshot();
                    PresentationTraceSources.Refresh();
                    snapshot.Restore();
                    for (int i = 0; i < OtherSources.Length; i++)
                        ((TraceSource)OtherSources[i].GetValue(null)!).Switch.Level = others[i];
                    source = PresentationTraceSources.DataBindingSource;
                    source.Switch.Level = (_originalLevel & SourceLevels.Warning) == SourceLevels.Warning ? _originalLevel : _originalLevel | SourceLevels.Warning;
                }
                source.Listeners.Add(this);
                _activeListeners++;
            }
        }

        /// <summary>Raised for each failure, on the thread that evaluated the binding (usually the UI thread).</summary>
        public event EventHandler<BindingFailure>? BindingFailed;

        /// <summary>Throw <see cref="BindingFailureException"/> from the failing binding instead of only recording it.</summary>
        public bool ThrowOnFailure { get; set; }

        public bool IncludeWarnings { get; set; }

        public IReadOnlyList<BindingFailure> Failures { get { lock (_gate) return _failures.ToArray(); } }

        /// <summary>How many failures <see cref="Failures"/> keeps (default 10,000): a listener left on for a long session grew without limit.</summary>
        public int MaxFailures
        {
            get => _maxFailures;
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(value), value, "Must not be negative.");
                lock (_gate)
                {
                    _maxFailures = value;
                    Trim();
                }
            }
        }

        /// <summary>How many failures were dropped from <see cref="Failures"/> to stay within <see cref="MaxFailures"/>.</summary>
        public long DroppedFailures { get { lock (_gate) return _dropped; } }

        private long _dropped;

        private void Trim()
        {
            int excess = _failures.Count - _maxFailures;
            if (excess <= 0) return;
            for (int i = 0; i < excess; i++) _failures.Dequeue();
            _dropped += excess;
        }

        // Every live Switch's setting, every live TraceSource's switch and listeners, and Trace.Listeners. The runtime keeps
        // the live switches and sources in private lists of weak references; if a runtime names them differently, only
        // Trace.Listeners and WPF's own sources are restored.
        private sealed class TraceSnapshot
        {
            private static readonly PropertyInfo? SwitchSetting =
                typeof(Switch).GetProperty("SwitchSetting", BindingFlags.Instance | BindingFlags.NonPublic);

            private readonly TraceListener[] _listeners = Copy(Trace.Listeners);
            private readonly List<KeyValuePair<Switch, object>> _switches = new List<KeyValuePair<Switch, object>>();
            private readonly List<(TraceSource Source, SourceSwitch Switch, TraceListener[] Listeners)> _sources =
                new List<(TraceSource, SourceSwitch, TraceListener[])>();

            public TraceSnapshot()
            {
                foreach (TraceSource source in Live<TraceSource>("s_tracesources"))
                    _sources.Add((source, source.Switch, Copy(source.Listeners)));
                if (SwitchSetting != null && SwitchSetting.CanRead && SwitchSetting.CanWrite)
                    foreach (Switch s in Live<Switch>("s_switches"))
                    {
                        // A switch whose configured value doesn't parse throws on first read: one such switch anywhere in
                        // the app made every listener's constructor throw. It is left as it is.
                        try { _switches.Add(new KeyValuePair<Switch, object>(s, SwitchSetting.GetValue(s)!)); }
                        catch (TargetInvocationException) { }
                    }
            }

            public void Restore()
            {
                Put(Trace.Listeners, _listeners);
                foreach (var (source, sw, listeners) in _sources)
                {
                    if (!ReferenceEquals(source.Switch, sw)) source.Switch = sw;
                    Put(source.Listeners, listeners);
                }
                foreach (var pair in _switches)
                {
                    try { if (!Equals(SwitchSetting!.GetValue(pair.Key), pair.Value)) SwitchSetting.SetValue(pair.Key, pair.Value); }
                    catch (TargetInvocationException) { }   // as above: re-read after Refresh, its config may not parse
                }
            }

            private static List<T> Live<T>(string field) where T : class
            {
                var live = new List<T>();
                if (typeof(T).GetField(field, BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null) is List<WeakReference<T>> list)
                    lock (list)
                        foreach (WeakReference<T> w in list)
                            if (w.TryGetTarget(out T? item)) live.Add(item);
                return live;
            }

            private static TraceListener[] Copy(TraceListenerCollection listeners)
            {
                lock (listeners)
                {
                    var copy = new TraceListener[listeners.Count];
                    listeners.CopyTo(copy, 0);
                    return copy;
                }
            }

            private static void Put(TraceListenerCollection listeners, TraceListener[] saved)
            {
                if (Copy(listeners).SequenceEqual(saved)) return;
                listeners.Clear();
                listeners.AddRange(saved);
            }
        }

        public void Clear() { lock (_gate) _failures.Clear(); }

        // Filter was ignored: a filter that refused everything still recorded every failure (the base class's overrides
        // check it; these replaced them without the check).
        public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? message)
        {
            if (eventType > TraceEventType.Warning || (eventType == TraceEventType.Warning && !IncludeWarnings)) return;
            if (Filter != null && !Filter.ShouldTrace(eventCache, source, eventType, id, message, null, null, null)) return;
            Report(id, message ?? "");
        }

        public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? format, params object?[]? args)
        {
            if (eventType > TraceEventType.Warning || (eventType == TraceEventType.Warning && !IncludeWarnings)) return;
            if (Filter != null && !Filter.ShouldTrace(eventCache, source, eventType, id, format, args, null, null)) return;
            Report(id, args is { Length: > 0 } && format != null ? Format(format, args) : format ?? "");
        }

        // A malformed format threw FormatException out of the traced call, which may be inside WPF's binding engine, and
        // an argument whose ToString threw escaped the same way.
        private static string Format(string format, object?[] args)
        {
            try { return string.Format(CultureInfo.InvariantCulture, format, args); }
            catch (Exception) { return format + " " + string.Join(" ", args.Select(Text)); }
        }

        // An object's text, or a placeholder when its ToString throws.
        internal static string Text(object? o)
        {
            try { return o?.ToString() ?? ""; }
            catch (Exception ex) { return "<ToString threw " + ex.GetType().Name + ">"; }
        }

        // TraceSource.TraceData went to the base class, which wrote a "Critical: " or "Warning: " header the line parser
        // never matched: critical failures were always dropped, and warnings even with IncludeWarnings.
        public override void TraceData(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, object? data)
        {
            if (eventType > TraceEventType.Warning || (eventType == TraceEventType.Warning && !IncludeWarnings)) return;
            if (Filter != null && !Filter.ShouldTrace(eventCache, source, eventType, id, null, null, data, null)) return;
            Report(id, Text(data));
        }

        public override void TraceData(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, params object?[]? data)
        {
            if (eventType > TraceEventType.Warning || (eventType == TraceEventType.Warning && !IncludeWarnings)) return;
            if (Filter != null && !Filter.ShouldTrace(eventCache, source, eventType, id, null, null, null, data)) return;
            Report(id, data is null ? "" : string.Join(", ", data.Select(Text)));
        }

        // Plain Write/WriteLine (used by some WPF paths): accumulate until a line ends. Text that never ends a line is
        // capped (it grew for the life of the listener).
        public override void Write(string? message)
        {
            lock (_gate)
            {
                _pending.Append(message);
                if (_pending.Length > MaxPendingChars) _pending.Remove(0, _pending.Length - MaxPendingChars);
            }
        }

        public override void WriteLine(string? message)
        {
            string line;
            lock (_gate)
            {
                _pending.Append(message);
                line = _pending.ToString();
                _pending.Clear();
            }
            // The level is the trace header's, "<source> <level>: <id> : ", before the line's first ':' (an Information line
            // whose text held "Error: 1 : " was raised as a failure, and a warning's text hid a later error). Critical and
            // warning lines count too, as on the TraceData path. An id that is not an int (too long, or non-ASCII digits)
            // is reported as −1: such a line was dropped.
            var m = Header.Match(line);
            if (!m.Success || (m.Groups[1].Value == "Warning" && !IncludeWarnings)) return;
            int id = int.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) ? parsed : -1;
            // Filter is asked here too, with the header's source, level and id: a filter that refused everything still
            // recorded (and raised, and threw for) every failure written as a line.
            if (Filter != null)
            {
                var type = m.Groups[1].Value == "Critical" ? TraceEventType.Critical
                    : m.Groups[1].Value == "Error" ? TraceEventType.Error : TraceEventType.Warning;
                if (!Filter.ShouldTrace(null, line.Substring(0, m.Groups[1].Index).Trim(), type, id, m.Groups[3].Value, null, null, null)) return;
            }
            Report(id, m.Groups[3].Value);
        }

        private static readonly Regex Header = new Regex(@"^[^:]*?(?<![^ ])(Critical|Error|Warning): (\d+) : (.*)",
            RegexOptions.Singleline | RegexOptions.CultureInvariant);

        private void Report(int id, string message)
        {
            var failure = new BindingFailure(id, message.Trim());
            lock (_gate)
            {
                _failures.Enqueue(failure);
                Trim();
            }
            BindingFailed?.Invoke(this, failure);
            if (ThrowOnFailure) throw new BindingFailureException(failure);
        }

        protected override void Dispose(bool disposing)
        {
            // Claimed atomically: two threads disposing at once both passed a plain flag and took the listener count down twice.
            if (disposing && System.Threading.Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                lock (LevelGate)
                {
                    PresentationTraceSources.DataBindingSource.Listeners.Remove(this);
                    if (--_activeListeners == 0) PresentationTraceSources.DataBindingSource.Switch.Level = _originalLevel;
                }
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>Thrown by a <see cref="BindingFailureListener"/> with <c>ThrowOnFailure</c> set.</summary>
    public sealed class BindingFailureException : InvalidOperationException
    {
        public BindingFailureException(BindingFailure failure)
            : base((failure ?? throw new ArgumentNullException(nameof(failure))).ToString()) => Failure = failure;

        public BindingFailure Failure { get; }
    }

    /// <summary>
    /// A pass-through converter for debugging bindings: logs every Convert/ConvertBack call (value, its type, target type,
    /// parameter) and can break into the debugger. Drop it into a misbehaving binding —
    /// <c>{Binding Total, Converter={StaticResource Debug}}</c> — to see exactly what flows through.
    /// </summary>
    public sealed class DebugConverter : IValueConverter
    {
        /// <summary>Where log lines go (default: <see cref="Debug.WriteLine(string)"/>).</summary>
        public Action<string> Log
        {
            get => _log;
            set => _log = value ?? throw new ArgumentNullException(nameof(value));   // null threw NullReferenceException from every conversion
        }

        private Action<string> _log = s => Debug.WriteLine(s);

        /// <summary>Break into an attached debugger on each conversion.</summary>
        public bool BreakOnConvert { get; set; }

        /// <summary>A label prefixed to log lines, to tell several debug converters apart.</summary>
        public string? Name { get; set; }

        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            Trace("Convert", value, targetType, parameter);
            return value;
        }

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            Trace("ConvertBack", value, targetType, parameter);
            return value;
        }

        private void Trace(string direction, object? value, Type targetType, object? parameter)
        {
            // A value or parameter whose ToString threw made Convert throw, so WPF dropped the value the binding carried.
            string shown = value is null ? "null" : value == DependencyProperty.UnsetValue ? "UnsetValue" : $"'{BindingFailureListener.Text(value)}' ({value.GetType().Name})";
            Log($"[{Name ?? "DebugConverter"}] {direction}: value={shown} target={targetType?.Name ?? "?"}" + (parameter != null ? $" parameter='{BindingFailureListener.Text(parameter)}'" : ""));
            if (BreakOnConvert && Debugger.IsAttached) Debugger.Break();
        }
    }
}
