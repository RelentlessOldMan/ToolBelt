// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace ToolBelt.Configuration
{
    /// <summary>Thrown when binding a flat key space to a typed object fails; carries every problem found.</summary>
    public sealed class ConfigBindingException : Exception
    {
        public ConfigBindingException(IReadOnlyList<string> errors)
            : base("Configuration binding failed:" + Environment.NewLine + string.Join(Environment.NewLine, errors))
            => Errors = errors;

        public IReadOnlyList<string> Errors { get; }
    }

    /// <summary>
    /// Binds a flat key space (as produced by <see cref="ConfigLayers"/>) to a typed options object: nested
    /// sections addressed by a separator, scalar conversion (numbers, booleans, enumerations, <see cref="Guid"/>,
    /// dates), durations, and arrays/lists via indexed keys (<c>section:0</c>, <c>section:1</c>, ...). All conversion
    /// problems are collected and reported together, because configuration errors come in batches. Missing keys leave
    /// the property at its default: a nested object is only touched when a key for its section exists, and then the
    /// existing instance (if any) is bound into rather than replaced.
    /// <list type="bullet">
    /// <item>Booleans accept true/false, 1/0, yes/no, on/off (any case).</item>
    /// <item>Enumerations accept a member name or number, and [Flags] combinations such as "Read, Write"; a value
    /// that is not a defined member (or combination) is an error. A name matches its member's spelling exactly, else
    /// the only member it matches ignoring case (by the fixed rule keys use, the same on every runtime); one that matches
    /// several ignoring case and none exactly is an error.</item>
    /// <item>Durations accept the human form ("1m 30s", "250ms", "2d") or a TimeSpan string with a colon
    /// ("00:05:00", "1.02:00:00"). A bare number is rejected as ambiguous (TimeSpan would read "30" as 30 days), as is an hour field past 23 ("24:00:00",
    /// which TimeSpan reads as 24 days). Either form takes a leading sign.</item>
    /// <item>Lists may be typed as arrays, <see cref="List{T}"/> or the list/collection/enumerable interfaces; their
    /// indexes must run 0, 1, 2, ... without gaps. A get-only list property is filled in place.</item>
    /// <item>Numbers are invariant: "0,5" is an error, not 5.</item>
    /// <item>A configured key is never dropped silently: a type the binder doesn't handle (a dictionary, a list of
    /// objects, <see cref="Uri"/>), a read-only property (one without a public setter), a list given one value
    /// ("Hosts=a,b", also alongside its indexed keys) or a non-numeric index, a section given a value of its own
    /// ("Server=localhost" beside "Server:Port"), a key given twice in different casing with different values ("Port",
    /// "PORT"), a setter that throws, or any key given to a <c>Bind</c> whose type is not a class or struct with
    /// properties (Bind&lt;Dictionary&lt;string, string&gt;&gt;) is reported as an error.</item>
    /// <item>A key whose value is null is unset: the property keeps its default.</item>
    /// <item>Keys and property names match case-insensitively by <see cref="ConfigLayers"/>' rule, the same on every runtime:
    /// ASCII and the Latin, Greek, Cyrillic, Armenian and fullwidth Latin letters with a simple upper/lower pair match their
    /// pair; every other character matches only itself.</item>
    /// <item>A class may contain its own type (a fallback <c>Opts</c> inside <c>Opts</c>): each configured level is bound,
    /// down to <see cref="MaxDepth"/> sections; a key nested deeper is reported as an error.</item>
    /// <item>A <see cref="DateTimeOffset"/> without an offset is read as UTC (not the machine's zone). A
    /// <see cref="DateTime"/> with an offset (or "Z") is converted to UTC (<see cref="DateTimeKind.Utc"/>), not to the
    /// machine's zone; without one it is kept as written (<see cref="DateTimeKind.Unspecified"/>). Two properties whose
    /// names differ only in case cannot be told apart by keys: configuring one is an error. Only a
    /// <see cref="string"/> or <see cref="char"/> setting keeps its whitespace; other scalars are trimmed.</item>
    /// </list>
    /// </summary>
    public static class ConfigBinder
    {
        /// <summary>The deepest section nesting bound (a self-containing type configured deeper is an error). A key nested
        /// about 2,000 sections deep overflowed the stack, which kills the process.</summary>
        public const int MaxDepth = 64;

        public static T Bind<T>(IReadOnlyDictionary<string, string?> values, string separator = ":") where T : new()
        {
            if (values is null) throw new ArgumentNullException(nameof(values));
            if (string.IsNullOrEmpty(separator)) throw new ArgumentException("Separator must not be empty.", nameof(separator));

            var errors = new List<string>();
            // Normalize to case-insensitive lookup so "Server:Port" and "server:port" resolve alike, by ConfigLayers' fixed rule:
            // the runtime's ignore-case differs between .NET Framework and .NET 8 ("Μ" bound a property "µ" on one only).
            var lookup = new Dictionary<string, string?>(KeyComparer.Instance);
            var spelled = new Dictionary<string, string>(KeyComparer.Instance);
            foreach (var kv in values)
            {
                // The dictionary's own ArgumentNullException("key") escaped; ConfigLayers says this.
                if (kv.Key is null) throw new ArgumentException("A source holds a null key.", nameof(values));
                // "Port=1" beside "PORT=2" kept whichever came last, without a word. The same value twice is no conflict.
                if (spelled.TryGetValue(kv.Key, out string? first) && lookup[kv.Key] != kv.Value)
                    errors.Add($"'{first}' and '{kv.Key}' are the same key in different casing, with different values.");
                else spelled[kv.Key] = kv.Key;
                lookup[kv.Key] = kv.Value;
            }

            T result;
            // The root's constructor ran through Activator, so its own exception escaped wrapped in a
            // TargetInvocationException; it is rethrown as it was thrown.
            try { result = new T(); }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
            object boxed = result!;
            // A null value is unset, so its key is no section member either: "Port:0" = null on an int was "nested keys
            // cannot be bound", and "Server:Port" = null created a Server that was meant to stay at its default.
            var scope = new List<string>();
            foreach (var kv in lookup) if (kv.Value != null) scope.Add(kv.Key);
            // A root the binder can't bind into (a dictionary, a list, an int) had no properties to match, so every key
            // was dropped without a word: Bind<Dictionary<string, string>> gave an empty dictionary.
            Type root = typeof(T);
            if (IsScalar(root) || Nullable.GetUnderlyingType(root) != null || !(root.IsValueType || IsBindableClass(root)))
            {
                if (scope.Count > 0)
                    errors.Add($"{FriendlyName(root)} is not a supported type to bind into (a class or struct with properties is), so its {scope.Count} configured key(s) cannot be bound.");
            }
            else BindInto(boxed, root, lookup, scope, "", separator, errors, 0);
            if (errors.Count > 0) throw new ConfigBindingException(errors);
            return (T)boxed;
        }

        // Another bound property whose name differs from prop's only in case, if any.
        private static PropertyInfo? CaseTwin(PropertyInfo prop, PropertyInfo[] props)
        {
            foreach (PropertyInfo p in props)
                if (p.Name != prop.Name && KeyComparer.Instance.Equals(p.Name, prop.Name)
                    && p.GetIndexParameters().Length == 0 && !IsHidden(p, props))
                    return p;
            return null;
        }

        // scope holds the keys under prefix: every key a property of this section can see. Scanning all keys for each
        // property of each section made a self-containing type quadratic (8,000 keys took 29 s).
        private static void BindInto(object obj, Type type, Dictionary<string, string?> values, List<string> sectionScope, string prefix,
            string sep, List<string> errors, int depth)
        {
            PropertyInfo[] props = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
            foreach (PropertyInfo prop in props)
            {
                if (prop.GetIndexParameters().Length != 0) continue;
                // A property hidden with 'new' is listed beside the one hiding it: the key belongs to the most derived. The
                // base one was bound too, so a derived string X over a base int X failed as "cannot convert 'hello'".
                if (IsHidden(prop, props)) continue;
                string key = prefix.Length == 0 ? prop.Name : prefix + sep + prop.Name;
                // "Port" and "port" on one type: keys ignore case, so both were filled from one key without a word.
                if (CaseTwin(prop, props) is PropertyInfo twin)
                {
                    if (string.CompareOrdinal(prop.Name, twin.Name) < 0 && ((values.TryGetValue(key, out string? twinValue) && twinValue != null) || HasSection(sectionScope, key + sep)))
                        errors.Add($"'{key}': the type has properties '{prop.Name}' and '{twin.Name}', which keys cannot tell apart.");
                    continue;
                }
                Type pt = prop.PropertyType;
                List<string> scope = OwnScope(sectionScope, props, prop, prefix, sep);

                if (IsScalar(pt))
                {
                    // Null is unset, as it is for every other kind of property: it overwrote a string's default, and was a
                    // conversion error ("cannot convert ''") for an int.
                    if (values.TryGetValue(key, out string? raw) && raw != null)
                    {
                        if (!CanSet(prop)) errors.Add($"'{key}': the property is read-only, so it cannot be bound.");
                        else if (TryConvertScalar(raw, pt, out object? value)) TrySet(prop, obj, value, key, errors);
                        else errors.Add($"'{key}': cannot convert '{Shown(raw)}' to {FriendlyName(pt)}.");
                    }
                    // "Port:0=5" on an int was dropped without a word.
                    if (HasSection(scope, key + sep))
                        errors.Add($"'{key}': {FriendlyName(pt)} is a single value, so nested keys ('{key}{sep}...') cannot be bound.");
                }
                else if (TryGetElementType(pt, out Type elementType))
                {
                    object? sequence = BindSequence(pt, elementType, values, scope, key, sep, errors);
                    // "Hosts=a,b": a list is not split from one value (EnvironmentVariables.GetList does that). Beside indexed
                    // keys too: there the value was dropped without a word.
                    if (values.TryGetValue(key, out string? whole) && !string.IsNullOrEmpty(whole))
                        errors.Add($"'{key}': a list takes indexed keys ('{key}{sep}0', '{key}{sep}1', ...), not one value.");
                    if (sequence == null) continue;
                    if (CanSet(prop)) { TrySet(prop, obj, sequence, key, errors); continue; }
                    // A get-only list (List<string> Hosts { get; } = new()) is filled in place rather than skipped.
                    if (prop.CanRead && TryGet(prop, obj, key, errors, out object? existing))
                    {
                        if (existing is System.Collections.IList list && !list.IsReadOnly && !list.IsFixedSize)
                        {
                            try
                            {
                                list.Clear();
                                foreach (object? item in (System.Collections.IEnumerable)sequence) list.Add(item);
                            }
                            catch (Exception ex) when (!(ex is OutOfMemoryException)) { errors.Add($"'{key}': {ex.Message}"); }
                        }
                        else errors.Add($"'{key}': the property is read-only and holds no list that can be filled, so it cannot be bound.");
                    }
                }
                else if (!IsBindableClass(pt))
                {
                    // Configured but of a type the binder doesn't handle (Uri, a struct, a dictionary, a list of objects):
                    // say so rather than drop the values.
                    if (IsConfigured(values, scope, key, sep))
                        errors.Add($"'{key}': {FriendlyName(pt)} is not a supported setting type (scalars, lists of scalars and classes are).");
                }
                else if (Under(scope, key + sep) is { Count: > 0 } section)
                {
                    // "Server=localhost" beside "Server:Port=5": the section's own value was dropped without a word.
                    if (values.TryGetValue(key, out string? own) && !string.IsNullOrEmpty(own))
                        errors.Add($"'{key}': a section takes nested keys ('{key}{sep}...'), not a value of its own.");
                    // A type may contain itself (Opts.Fallback is an Opts): recursion still ends, because each level needs
                    // a configured key one section longer, and is capped well before the stack runs out.
                    if (depth >= MaxDepth)
                    {
                        errors.Add($"'{key}': sections nest more than {MaxDepth} deep, so they cannot be bound.");
                        continue;
                    }
                    // Only a section that is actually configured is bound: an untouched property keeps its default
                    // (an initializer's object, or null), and a type the binder can't construct is never instantiated.
                    object? target = null;
                    if (prop.CanRead && !TryGet(prop, obj, key, errors, out target)) continue;
                    if (target == null)
                    {
                        if (!CanSet(prop))
                        {
                            errors.Add($"'{key}': the property is read-only and null, so its section cannot be bound.");
                            continue;
                        }
                        if (pt.IsAbstract || pt.GetConstructor(Type.EmptyTypes) == null)
                        {
                            errors.Add($"'{key}': {FriendlyName(pt)} has no public parameterless constructor, so its section cannot be bound.");
                            continue;
                        }
                        try { target = Activator.CreateInstance(pt)!; }
                        catch (TargetInvocationException ex) { errors.Add($"'{key}': {(ex.InnerException ?? ex).Message}"); continue; }
                    }
                    else if (!CanSet(prop))
                    {
                        // A computed getter (Child => new Inner()) gives a new instance on every read: the section was bound
                        // into one nobody kept, and its values were lost without a word.
                        if (!TryGet(prop, obj, key, errors, out object? again)) continue;
                        if (!ReferenceEquals(again, target))
                        {
                            errors.Add($"'{key}': the property is read-only and returns a new {FriendlyName(pt)} on each read, so its section cannot be bound.");
                            continue;
                        }
                    }
                    // Into the instance's own type: a derived instance's extra properties were dropped silently.
                    BindInto(target, target.GetType(), values, section, key, sep, errors, depth + 1);
                    if (CanSet(prop)) TrySet(prop, obj, target, key, errors);
                }
                else if (values.TryGetValue(key, out string? whole) && !string.IsNullOrEmpty(whole))
                {
                    // A plain value for a class (Uri, Version, or a section such as "Server=localhost") has nothing to
                    // bind into: say so rather than drop it.
                    errors.Add($"'{key}': {FriendlyName(pt)} is not a supported setting type; a section takes nested keys ('{key}{sep}...').");
                }
            }
        }

        // A setter or getter that throws (a validating property) is a binding error for that key, not a crash.
        private static void TrySet(PropertyInfo prop, object obj, object? value, string key, List<string> errors)
        {
            try { prop.SetValue(obj, value); }
            catch (TargetInvocationException ex) { errors.Add($"'{key}': {(ex.InnerException ?? ex).Message}"); }
        }

        private static bool TryGet(PropertyInfo prop, object obj, string key, List<string> errors, out object? value)
        {
            try { value = prop.GetValue(obj); return true; }
            catch (TargetInvocationException ex) { errors.Add($"'{key}': {(ex.InnerException ?? ex).Message}"); value = null; return false; }
        }

        // A class with properties to bind into: not a delegate or a collection (a dictionary or a list of objects).
        private static bool IsBindableClass(Type type)
            => type.IsClass && type != typeof(object) && !typeof(Delegate).IsAssignableFrom(type) && !typeof(System.Collections.IEnumerable).IsAssignableFrom(type);

        // A public setter only: a private one (a value the type keeps out of outside hands) was set from configuration.
        private static bool CanSet(PropertyInfo prop) => prop.GetSetMethod() != null;

        private static bool IsConfigured(Dictionary<string, string?> values, List<string> scope, string key, string sep)
            => (values.TryGetValue(key, out string? v) && !string.IsNullOrEmpty(v)) || HasSection(scope, key + sep);

        // The keys of scope that belong to prop: not those of a sibling whose name extends prop's past a separator
        // ("Port_Name" beside "Port" with "_"). They were read as prop's nested keys: an int Port beside a string
        // Port_Name was "nested keys cannot be bound", and a "Max__Size" key created an empty Max with "__".
        private static List<string> OwnScope(List<string> scope, PropertyInfo[] props, PropertyInfo prop, string prefix, string sep)
        {
            List<string>? longer = null;
            foreach (PropertyInfo p in props)
                if (p.Name.Length > prop.Name.Length + sep.Length && KeyComparer.StartsWith(p.Name, prop.Name + sep)
                    && p.GetIndexParameters().Length == 0 && !IsHidden(p, props))
                    (longer ??= new List<string>()).Add(prefix.Length == 0 ? p.Name : prefix + sep + p.Name);
            if (longer == null) return scope;
            var own = new List<string>();
            foreach (string k in scope)
            {
                bool sibling = false;
                foreach (string s in longer)
                    if (KeyComparer.Instance.Equals(k, s) || KeyComparer.StartsWith(k, s + sep)) { sibling = true; break; }
                if (!sibling) own.Add(k);
            }
            return own;
        }

        // At most 100 characters of a value in an error message, never splitting a surrogate pair: a 1,000,000-character
        // value made a 1,000,000-character exception message.
        private static string Shown(string raw)
        {
            if (raw.Length <= 100) return raw;
            int n = char.IsHighSurrogate(raw[99]) ? 99 : 100;
            return raw.Substring(0, n) + "... (" + raw.Length.ToString(CultureInfo.InvariantCulture) + " characters)";
        }

        private static bool HasSection(List<string> scope, string sectionPrefix)
        {
            foreach (string k in scope)
                if (KeyComparer.StartsWith(k, sectionPrefix)) return true;
            return false;
        }

        private static List<string> Under(List<string> scope, string sectionPrefix)
        {
            var keys = new List<string>();
            foreach (string k in scope)
                if (KeyComparer.StartsWith(k, sectionPrefix)) keys.Add(k);
            return keys;
        }

        private static object? BindSequence(Type sequenceType, Type elementType,
            Dictionary<string, string?> values, List<string> scope, string key, string sep, List<string> errors)
        {
            var items = new List<object?>();
            int contiguous = 0;
            for (int i = 0; ; i++)
            {
                // A null item is unset, as a null key is: converted, it failed for value types ("cannot convert ''") and
                // put a null into a list of strings.
                if (!values.TryGetValue(key + sep + i.ToString(CultureInfo.InvariantCulture), out string? raw) || raw is null) break;
                // Counted even when it fails to convert: "Ports:0=x, Ports:1=2" also reported a gap at the valid ':1'.
                contiguous++;
                if (TryConvertScalar(raw, elementType, out object? value)) items.Add(value);
                else errors.Add($"'{key}{sep}{i}': cannot convert '{Shown(raw)}' to {FriendlyName(elementType)}.");
            }

            // An index past a gap (":0", ":2") would otherwise be dropped silently, along with everything after it.
            string itemPrefix = key + sep;
            foreach (string k in scope)
            {
                // An empty index ("Hosts:") was skipped here, so its value was dropped without a word.
                if (!KeyComparer.StartsWith(k, itemPrefix) || values[k] is null) continue;
                string index = k.Substring(itemPrefix.Length);
                bool digits = index.Length > 0;
                foreach (char ch in index) if (ch < '0' || ch > '9') { digits = false; break; }
                int nested = index.IndexOf(sep, StringComparison.Ordinal);
                string first = nested < 0 ? index : index.Substring(0, nested);
                bool firstDigits = first.Length > 0;
                foreach (char ch in first) if (ch < '0' || ch > '9') { firstDigits = false; break; }
                // The elements are scalars, so "Hosts:0:Name" has nothing to bind into (it was dropped without a word).
                if (!digits && firstDigits)
                {
                    errors.Add($"'{k}': the items of '{key}' are single values, so they take no nested keys.");
                    continue;
                }
                if (!digits)
                {
                    errors.Add($"'{k}': list items are addressed by index ('{itemPrefix}0', '{itemPrefix}1', ...).");
                    continue;
                }
                if (!int.TryParse(index, NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n >= contiguous
                    || n.ToString(CultureInfo.InvariantCulture) != index)
                    errors.Add($"'{k}': list indexes must run 0, 1, 2, ... without gaps (found {contiguous} contiguous item(s)).");
            }
            if (items.Count == 0) return null; // nothing supplied; leave default

            Array array = Array.CreateInstance(elementType, items.Count);
            for (int i = 0; i < items.Count; i++) array.SetValue(items[i], i);
            if (sequenceType.IsArray) return array;

            // List<T> or one of the interfaces it implements: fill via the typed list.
            object list = Activator.CreateInstance(typeof(List<>).MakeGenericType(elementType))!;
            var add = list.GetType().GetMethod("Add")!;
            foreach (object? item in array) add.Invoke(list, new[] { item });
            return list;
        }

        // "1e400" overflows to ∞ on .NET Core but fails on .NET Framework: an error on both. "Infinity" and "∞" are allowed.
        private static bool Overflowed(string s, double v)
            => double.IsInfinity(v) && s.IndexOf("Infinity", StringComparison.OrdinalIgnoreCase) < 0 && s.IndexOf('\u221E') < 0;

        // The same on every runtime: .NET Framework refused "infinity" and "nan" in any case but one, and read "-0" as +0.
        // A sign, then Infinity, ∞ or NaN in any case, is the value it names; otherwise the invariant parse, with the sign
        // of a zero kept.
        private static bool TryParseFloat(string s, out double value)
        {
            string t = s.Trim();
            bool minus = t.StartsWith("-", StringComparison.Ordinal);
            string word = t.Length > 0 && (t[0] == '-' || t[0] == '+') ? t.Substring(1) : t;
            if (word.Equals("Infinity", StringComparison.OrdinalIgnoreCase) || word == "\u221E")
            {
                value = minus ? double.NegativeInfinity : double.PositiveInfinity;
                return true;
            }
            if (word.Equals("NaN", StringComparison.OrdinalIgnoreCase)) { value = double.NaN; return true; }
            if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return false;
#if NETSTANDARD2_0
            // .NET Framework's parse is not correctly rounded: long decimals were a unit in the last place off.
            if (!double.IsInfinity(value) && TryNearestBinary(s, 53, out double nearest)) value = nearest;
#endif
            if (value == 0 && minus) value = -0.0;
            return true;
        }

#if NETSTANDARD2_0
        // The double nearest the decimal in text, ties to even, for text the invariant parse accepts (or a well-formed
        // number past its range); precision is 53 for a double, 24 for a float. .NET Framework's parse is not correctly
        // rounded: long decimals came out a unit in the last place off ("9.8598758830020559e-205"), and a float parsed
        // through a double rounded twice. False when the text holds no digits (a word: NaN, Infinity), left to the caller.
        // CsvDialect, CsvBinder, ConfigBinder and EnvironmentVariables hold this same block: change one, change all four.
        private static bool TryNearestBinary(string text, int precision, out double value)
        {
            value = 0;
            int i = 0, n = text.Length;
            while (i < n && (text[i] == ' ' || (text[i] >= '\t' && text[i] <= '\r'))) i++;
            bool negative = false;
            if (i < n && (text[i] == '+' || text[i] == '-')) { negative = text[i] == '-'; i++; }
            var kept = new System.Text.StringBuilder();
            long exp10 = 0;                         // the value is kept * 10^exp10, before the exponent part
            bool any = false, point = false, sticky = false;
            for (; i < n; i++)
            {
                char c = text[i];
                if (c == '.' && !point) { point = true; continue; }
                if (c < '0' || c > '9') break;
                any = true;
                if (kept.Length == 0 && c == '0') { if (point) exp10--; continue; }
                // 800 significant digits decide the rounding (a midpoint has at most 767); the rest only say "above".
                if (kept.Length < 800) { kept.Append(c); if (point) exp10--; }
                else { if (c != '0') sticky = true; if (!point) exp10++; }
            }
            if (!any) return false;
            if (i < n && (text[i] == 'e' || text[i] == 'E'))
            {
                i++;
                bool minus = i < n && text[i] == '-';
                if (i < n && (text[i] == '+' || text[i] == '-')) i++;
                long e = 0;
                for (; i < n && text[i] >= '0' && text[i] <= '9'; i++) if (e < 100000000) e = e * 10 + (text[i] - '0');
                exp10 += minus ? -e : e;
            }
            double magnitude = 0;
            if (kept.Length > 0)
            {
                long top = exp10 + kept.Length;     // the value is below 10^top and at least 10^(top - 1)
                if (top > 310) magnitude = double.PositiveInfinity;
                else if (top >= -330)
                {
                    var digits = System.Numerics.BigInteger.Parse(kept.ToString(), NumberStyles.None, CultureInfo.InvariantCulture);
                    if (sticky) { digits = digits * 10 + 1; exp10--; }
                    magnitude = NearestBinary(digits, (int)exp10, precision);
                }
            }
            value = negative ? -magnitude : magnitude;
            return true;
        }

        // digits * 10^exp10 to the nearest value of the given precision, ties to even; infinity past the largest finite.
        private static double NearestBinary(System.Numerics.BigInteger digits, int exp10, int precision)
        {
            int least = precision == 53 ? -1074 : -149;      // the exponent of the smallest subnormal
            int limit = precision == 53 ? 1024 : 128;        // 2^limit is past the largest finite value
            System.Numerics.BigInteger num = digits, den = System.Numerics.BigInteger.One;
            if (exp10 >= 0) num *= System.Numerics.BigInteger.Pow(10, exp10);
            else den = System.Numerics.BigInteger.Pow(10, -exp10);
            long e = Math.Max(least, BinaryLength(num) - BinaryLength(den) - precision);
            while (true)
            {
                // q = floor(value / 2^e), with precision bits unless e is the subnormal floor.
                System.Numerics.BigInteger d = e > 0 ? den << (int)e : den;
                System.Numerics.BigInteger q = System.Numerics.BigInteger.DivRem(e < 0 ? num << (int)-e : num, d, out System.Numerics.BigInteger r);
                long bits = BinaryLength(q);
                if (bits > precision) { e++; continue; }
                if (bits < precision && e > least) { e--; continue; }
                int c = (r << 1).CompareTo(d);
                if (c > 0 || (c == 0 && !q.IsEven)) q += 1;
                if (BinaryLength(q) > precision) { q >>= 1; e++; }
                if (e + precision > limit) return double.PositiveInfinity;
                double m = (long)q;                          // exact: below 2^53
                // Scaling by a power of two is exact when the result is representable; a subnormal one goes in two steps.
                return e < -1022 ? m * PowerOfTwo((int)e + 64) * PowerOfTwo(-64) : m * PowerOfTwo((int)e);
            }
        }

        private static long BinaryLength(System.Numerics.BigInteger x)
        {
            byte[] b = x.ToByteArray();
            int top = b.Length - 1;
            while (top > 0 && b[top] == 0) top--;
            int bits = 0;
            for (int v = b[top]; v != 0; v >>= 1) bits++;
            return top * 8L + bits;
        }

        private static double PowerOfTwo(int k) => BitConverter.Int64BitsToDouble((long)(k + 1023) << 52);
#endif

        // The float nearest the decimal s. .NET Framework parses a float as a double and narrows it, rounding twice: a
        // decimal just off a midpoint between two floats rounded onto it as a double, then to even ("1.0000000596046448"
        // was 1, not 1.0000001). Here the narrowed double is checked against the exact decimal at the midpoints on each
        // side and moved one float if the decimal is past one; at a midpoint exactly, to even.
        private static bool TryParseNearestFloat(string s, out float value)
        {
            value = 0;
            if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return false;
            value = (float)d;
            if (d == 0 || double.IsNaN(d) || double.IsInfinity(d) || !TryExactDecimal(s, out BigInteger digits, out int exp10, out bool sticky))
                return true;
            float f = Math.Abs(value);
            if (float.IsInfinity(f)) f = float.MaxValue;                    // past the last midpoint as a double, maybe not exactly
            int bits = FloatBits(f);
            // The midpoint with the next float up (from float.MaxValue, with 2^128, where it overflows).
            double up = bits == 0x7F7FFFFF ? float.MaxValue + Math.Pow(2, 103) : ((double)f + BitsFloat(bits + 1)) / 2;
            int c = CompareExact(digits, exp10, sticky, up);
            if (c > 0 || c == 0 && (bits & 1) == 1) f = BitsFloat(bits + 1);
            else if (bits > 0)
            {
                c = CompareExact(digits, exp10, sticky, ((double)f + BitsFloat(bits - 1)) / 2);
                if (c < 0 || c == 0 && (bits & 1) == 1) f = BitsFloat(bits - 1);
            }
            value = d < 0 ? -f : f;
            return true;
        }

        private static int FloatBits(float f) => BitConverter.ToInt32(BitConverter.GetBytes(f), 0);

        private static float BitsFloat(int bits) => BitConverter.ToSingle(BitConverter.GetBytes(bits), 0);

        // The magnitude of an invariant decimal ("-1.5e3") as digits * 10^exp10. Past 800 significant digits the rest only
        // set sticky (the value is above digits * 10^exp10). False for anything else, or an exponent far out of range.
        private static bool TryExactDecimal(string s, out BigInteger digits, out int exp10, out bool sticky)
        {
            digits = BigInteger.Zero;
            exp10 = 0;
            sticky = false;
            int i = 0;
            if (i < s.Length && (s[i] == '+' || s[i] == '-')) i++;
            var sb = new StringBuilder();
            long scale = 0;
            bool dot = false;
            for (; i < s.Length; i++)
            {
                char ch = s[i];
                if (ch == '.' && !dot) { dot = true; continue; }
                if (ch < '0' || ch > '9') break;
                if (sb.Length == 0 && ch == '0') { if (dot) scale--; continue; }
                if (sb.Length < 800) { sb.Append(ch); if (dot) scale--; }
                else { if (ch != '0') sticky = true; if (!dot) scale++; }
            }
            if (i < s.Length)
            {
                if (s[i] != 'e' && s[i] != 'E') return false;
                if (!int.TryParse(s.Substring(i + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int e)) return false;
                scale += e;
            }
            if (sb.Length == 0 || Math.Abs(scale) > 2000) return false;
            digits = BigInteger.Parse(sb.ToString(), CultureInfo.InvariantCulture);
            exp10 = (int)scale;
            return true;
        }

        // The sign of digits * 10^exp10 (+ sticky) minus m, a positive finite double, exactly.
        private static int CompareExact(BigInteger digits, int exp10, bool sticky, double m)
        {
            long b = BitConverter.DoubleToInt64Bits(m);
            int e = (int)((b >> 52) & 0x7FF);
            BigInteger a = digits, man = b & ((1L << 52) - 1);
            if (e == 0) e = 1; else man += 1L << 52;
            int k = e - 1075;
            if (exp10 >= 0) a *= BigInteger.Pow(10, exp10); else man *= BigInteger.Pow(10, -exp10);
            if (k >= 0) man <<= k; else a <<= -k;
            int c = a.CompareTo(man);
            return c == 0 && sticky ? 1 : c;
        }

        private static Type Unwrap(Type type) => Nullable.GetUnderlyingType(type) ?? type;

        private static bool IsScalar(Type type)
        {
            Type t = Unwrap(type);
            return t.IsPrimitive || t.IsEnum
                || t == typeof(string) || t == typeof(decimal)
                || t == typeof(TimeSpan) || t == typeof(DateTime) || t == typeof(DateTimeOffset) || t == typeof(Guid);
        }

        // Not optimized: on .NET 8.0.3, tier-1 PGO code for this method evaluated the char branch's "nullable and empty"
        // test as false for char? and "" with both operands true (seen by logging them), so an empty char? setting failed
        // to bind in about one run in four; rewriting the test did not help. Binding is not a hot path.
        [MethodImpl(MethodImplOptions.NoOptimization)]
        private static bool TryConvertScalar(string? raw, Type targetType, out object? value)
        {
            Type t = Unwrap(targetType);
            value = null;
            if (raw is null) return !targetType.IsValueType || t != targetType;      // null only for reference/nullable
            if (t == typeof(string)) { value = raw; return true; }
            // Before the trim: a tab or space character setting could not be bound at all.
            if (t == typeof(char))
            {
                if (raw.Length == 1) { value = raw[0]; return true; }
                return t != targetType && raw.Length == 0;                           // empty → null for char?
            }

            string s = raw.Trim();
            // Number parsing stops at a NUL, so "5" followed by NULs bound as 5 (and as an enum's 5), where "Red" so
            // followed was refused. A NUL is never part of a scalar.
            if (s.IndexOf((char)0) >= 0) return false;
            if (t != targetType && s.Length == 0) return true;                       // empty → null for Nullable<T>
            CultureInfo inv = CultureInfo.InvariantCulture;
            if (t == typeof(TimeSpan))
            {
                if (TryParseDuration(s, out TimeSpan ts)) { value = ts; return true; }
                return false;
            }
            if (t == typeof(bool))
            {
                switch (s.ToLowerInvariant())
                {
                    case "true": case "1": case "yes": case "on": value = true; return true;
                    case "false": case "0": case "no": case "off": value = false; return true;
                    default: return false;
                }
            }
            if (t.IsEnum) return TryParseEnum(s, t, out value);
            if (t == typeof(Guid))
            {
                if (Guid.TryParse(s, out Guid g)) { value = g; return true; }
                return false;
            }
            if (t == typeof(DateTimeOffset))
            {
                // UTC when no offset is given: None took the machine's zone, so one file bound differently on each machine.
                if (DateTimeOffset.TryParse(s, inv, DateTimeStyles.AssumeUniversal, out DateTimeOffset dto)) { value = dto; return true; }
                return false;
            }
            if (t == typeof(DateTime))
            {
                if (!DateTime.TryParse(s, inv, DateTimeStyles.RoundtripKind, out DateTime dt)) return false;
                // With an offset the text was converted to the machine's zone (Kind Local), so one file bound to a different
                // wall-clock time on each machine: it is UTC instead, as "Z" is.
                if (dt.Kind == DateTimeKind.Local)
                {
                    if (!DateTimeOffset.TryParse(s, inv, DateTimeStyles.None, out DateTimeOffset withOffset)) return false;
                    dt = withOffset.UtcDateTime;
                }
                value = dt;
                return true;
            }
            // Floating point without AllowThousands: "0,5" (a decimal comma) is an error, not 5.
            if (t == typeof(double))
            {
                if (TryParseFloat(s, out double d) && !Overflowed(s, d)) { value = d; return true; }
                return false;
            }
            if (t == typeof(float))
            {
                // The nearest float to the decimal (.NET Framework's float parse rounded twice); the words and -0 as a double.
                if (TryParseFloat(s, out double fd) && (double.IsNaN(fd) || fd == 0 || (double.IsInfinity(fd) && !Overflowed(s, fd))))
                {
                    value = (float)fd;
                    return true;
                }
                if (TryParseNearestFloat(s, out float fl) && !Overflowed(s, fl)) { value = fl; return true; }
                return false;
            }
            if (t == typeof(decimal))
            {
                if (decimal.TryParse(s, NumberStyles.Float, inv, out decimal m)) { value = m; return true; }
                return false;
            }
            // Convert.ChangeType can't make these, so every value failed.
            if (t == typeof(IntPtr))
            {
                if (long.TryParse(s, NumberStyles.Integer, inv, out long l) && (IntPtr.Size == 8 || (l >= int.MinValue && l <= int.MaxValue)))
                { value = new IntPtr(l); return true; }
                return false;
            }
            if (t == typeof(UIntPtr))
            {
                if (ulong.TryParse(s, NumberStyles.None, inv, out ulong u) && (UIntPtr.Size == 8 || u <= uint.MaxValue))
                { value = new UIntPtr(u); return true; }
                return false;
            }
            try
            {
                value = Convert.ChangeType(s, t, inv);
                return true;
            }
            catch (Exception ex) when (ex is InvalidCastException || ex is FormatException || ex is OverflowException || ex is ArgumentException)
            {
                value = null;
                return false;
            }
        }

        // Each name in an enum value spelled as its member's: the one spelled exactly, else the only one matching ignoring
        // case. Enum.Parse(ignoreCase: true) took the first match, so "M" of { m, M } bound as m. Null when a name matches
        // several members ignoring case and none exactly, which can't be told apart. Case is matched as keys are (by
        // KeyComparer), so both runtimes agree: OrdinalIgnoreCase bound "Μ" (Greek) as a member µ on .NET 8 only.
        private static string? MemberNames(string s, Type enumType)
        {
            string[] names = Enum.GetNames(enumType), parts = s.Split(',');
            for (int i = 0; i < parts.Length; i++)
            {
                string t = parts[i].Trim();
                if (t.Length == 0 || (t[0] >= '0' && t[0] <= '9') || t[0] == '-' || t[0] == '+' || Array.IndexOf(names, t) >= 0) continue;
                string? only = null;
                foreach (string name in names)
                {
                    if (!KeyComparer.Instance.Equals(name, t)) continue;
                    if (only != null) return null;
                    only = name;
                }
                if (only != null) parts[i] = only;
            }
            return string.Join(",", parts);
        }

        // A member name or number; [Flags] enums also accept a combination of defined bits ("Read, Write" or 3).
        private static bool TryParseEnum(string s, Type enumType, out object? value)
        {
            value = null;
            object parsed;
            string? names = MemberNames(s, enumType);
            if (names == null) return false;
            try { parsed = Enum.Parse(enumType, names, ignoreCase: false); }
            catch (Exception ex) when (ex is ArgumentException || ex is OverflowException) { return false; }

            bool flags = enumType.GetCustomAttribute<FlagsAttribute>() != null;
            // Enum.Parse ORs comma-separated names whatever the type: "Red, Green" of a plain enum bound as Blue (1 | 2).
            if (!flags && s.IndexOf(',') >= 0) return false;
            if (Enum.IsDefined(enumType, parsed)) { value = parsed; return true; }
            if (!flags) return false;
            ulong bits = ToBits(parsed), allowed = 0;
            foreach (object member in Enum.GetValues(enumType)) allowed |= ToBits(member);
            if ((bits & ~allowed) != 0) return false;
            value = parsed;
            return true;
        }

        private static bool IsHidden(PropertyInfo prop, PropertyInfo[] props)
        {
            foreach (PropertyInfo other in props)
                if (other != prop && other.Name == prop.Name && other.GetIndexParameters().Length == 0
                    && other.DeclaringType != null && prop.DeclaringType != null && other.DeclaringType.IsSubclassOf(prop.DeclaringType))
                    return true;
            return false;
        }

        private static ulong ToBits(object enumValue)
            => unchecked(Type.GetTypeCode(Enum.GetUnderlyingType(enumValue.GetType())) switch
            {
                TypeCode.SByte or TypeCode.Int16 or TypeCode.Int32 or TypeCode.Int64 => (ulong)Convert.ToInt64(enumValue, CultureInfo.InvariantCulture),
                _ => Convert.ToUInt64(enumValue, CultureInfo.InvariantCulture),
            });

        // "1m 30s", "250ms", "2d" (integer terms, optionally negative), or a TimeSpan string containing a colon.
        private static bool TryParseDuration(string s, out TimeSpan value) => TryParseDurationCore(s, allowNegative: true, out value);

        // One duration grammar, copied verbatim in ConfigBinder and EnvironmentVariables (the same value often reaches
        // both, and "1.5h" or "5 s" worked in one but not the other, "1m 30s" the reverse): a colon form ("00:05:00",
        // "1.02:00:00"), or one or more terms of a decimal number and a unit (d, h, m, s, ms, any case), as in "1h 30m",
        // "1.5h", "5 s" or "250ms". A bare number has no unit and fails. Ticks are truncated toward zero, from the exact
        // sum of the terms.
        private static bool TryParseDurationCore(string s, bool allowNegative, out TimeSpan value)
        {
            value = TimeSpan.Zero;
            s = s.Trim();
            if (s.Length == 0) return false;
            if (s.IndexOf(':') >= 0)
            {
                // The sign as in the unit form ("+5s", "- 5s"): TimeSpan has no plus sign and no space after a minus, so
                // "+00:00:05" and "- 00:00:05" failed. One sign only.
                if (s[0] == '+' || s[0] == '-')
                {
                    string rest = s.Substring(1).TrimStart();
                    if (rest[0] == '-' || rest[0] == '+') return false;
                    s = (s[0] == '-' ? "-" : "") + rest;
                }
                // Past 7 fractional digits the runtimes disagreed: .NET read "00:00:00.00000005" as 1 tick and refused
                // ".12345678", .NET Framework read the first as 5 ticks (an 8-digit fraction under 10^7 was a tick count)
                // and refused others. The fraction is cut to whole ticks first, truncated as the unit form is.
                int dot = s.IndexOf('.', s.LastIndexOf(':'));
                if (dot >= 0)
                {
                    int end = dot + 1;
                    while (end < s.Length && s[end] >= '0' && s[end] <= '9') end++;
                    if (end - dot - 1 > 7 && end == s.Length) s = s.Substring(0, dot + 8);
                }
                // An hour field past 23 made TimeSpan read "hh:mm:ss" as "d:hh:mm": "24:00:00" bound as 24 days, the trap a
                // bare number is refused for. It is refused, as "24:00" is.
                int sign = s[0] == '-' || s[0] == '+' ? 1 : 0, colon = s.IndexOf(':');
                string first = s.Substring(sign, colon - sign).Trim();
                if (s.IndexOf(':', colon + 1) >= 0 && s.IndexOf(':', s.IndexOf(':', colon + 1) + 1) < 0 && first.IndexOf('.') < 0
                    && long.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out long hours) && hours > 23) return false;
                return TimeSpan.TryParse(s, CultureInfo.InvariantCulture, out value) && (allowNegative || value >= TimeSpan.Zero);
            }
            int i = 0;
            bool negative = s[0] == '-';
            if (negative || s[0] == '+') i++;
            BigInteger ticks = 0;                                               // the sum so far is ticks / 10^scale
            int scale = 0;
            // TimeSpan.MinValue's magnitude is one past long.MaxValue: "-922337203685.4775808s" was refused.
            BigInteger limit = negative ? (BigInteger)long.MaxValue + 1 : long.MaxValue;
            bool sawTerm = false;
            while (i < s.Length)
            {
                if (char.IsWhiteSpace(s[i])) { i++; continue; }
                int start = i;
                while (i < s.Length && (s[i] >= '0' && s[i] <= '9' || s[i] == '.')) i++;
                // An exponent ("1e3s"): an 'e' followed by a digit, or a sign and a digit.
                if (i > start && i < s.Length && (s[i] == 'e' || s[i] == 'E'))
                {
                    int j = i + 1;
                    if (j < s.Length && (s[j] == '+' || s[j] == '-')) j++;
                    if (j < s.Length && s[j] >= '0' && s[j] <= '9')
                    {
                        i = j;
                        while (i < s.Length && s[i] >= '0' && s[i] <= '9') i++;
                    }
                }
                string token = s.Substring(start, i - start);
                if (!double.TryParse(token, NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
                        CultureInfo.InvariantCulture, out double number) || double.IsInfinity(number)) return false;
                while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
                int unitStart = i;
                while (i < s.Length && char.IsLetter(s[i])) i++;
                long perUnit = s.Substring(unitStart, i - unitStart).ToLowerInvariant() switch
                {
                    "d" => TimeSpan.TicksPerDay,
                    "h" => TimeSpan.TicksPerHour,
                    "m" => TimeSpan.TicksPerMinute,
                    "s" => TimeSpan.TicksPerSecond,
                    "ms" => TimeSpan.TicksPerMillisecond,
                    _ => -1,                                                    // includes a bare number (no unit)
                };
                if (perUnit < 0) return false;
                // In double first, so a term far past TimeSpan's range stops before the exact sum grows; loosely, since the
                // double rounds "922337203685.4775807s" (the largest TimeSpan) to 2^63. The sum itself is exact: through a
                // double, "99999999.99999999s" kept 15 digits and rounded up to 10^15 ticks.
                double t = number * perUnit;
                if (!(t < 1e19)) return false;
                AddExact(token, perUnit, ref ticks, ref scale);
                // Against the truncated sum, as the result is: "922337203685.47758079s" truncates to the largest TimeSpan.
                if (ticks >= (limit + 1) * BigInteger.Pow(10, scale)) return false;
                sawTerm = true;
            }
            if (!sawTerm) return false;
            BigInteger whole = ticks / BigInteger.Pow(10, scale);
            // A refused negative is one below zero, as in the colon form: "-0s" failed where "-00:00:00" gave zero.
            if (negative && !whole.IsZero && !allowNegative) return false;
            value = TimeSpan.FromTicks((long)(negative ? -whole : whole));
            return true;

            // Adds the term's number ("12.5", "1e3", "0.5E-2") times perUnit to sum / 10^scale. Digits more than 400 places
            // below a unit are cut (worth under 10^-388 of a tick), so a long run of digits costs nothing.
            static void AddExact(string token, long perUnit, ref BigInteger sum, ref int scale)
            {
                int e = token.IndexOfAny(new[] { 'e', 'E' });
                string mantissa = e < 0 ? token : token.Substring(0, e);
                long exp = 0;
                // An exponent too big for a long is negative here (a positive one failed the double check): the term vanishes.
                if (e >= 0 && !long.TryParse(token.Substring(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exp)) return;
                int dot = mantissa.IndexOf('.');
                string digits = (dot < 0 ? mantissa : mantissa.Remove(dot, 1)).TrimStart('0');
                if (digits.Length == 0) return;
                int fraction = dot < 0 ? 0 : mantissa.Length - dot - 1;
                // fraction − exp overflowed for an exponent near long.MinValue: "1e-9223372036854775808s" read 1 s. Such a term is
                // under 10^-(9.2e18 − 2^31) of a unit, so it vanishes.
                if (exp < 0 && fraction > long.MaxValue + exp) return;
                long termScale = fraction - exp;      // the number is digits / 10^termScale
                const int MaxScale = 400;
                if (termScale > MaxScale)
                {
                    long cut = termScale - MaxScale;
                    if (cut >= digits.Length) return;
                    digits = digits.Substring(0, digits.Length - (int)cut);
                    termScale = MaxScale;
                }
                BigInteger m = BigInteger.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture) * perUnit;
                // The double check bounds the term, so a negative scale is at most about 19 places.
                if (termScale < 0) { m *= BigInteger.Pow(10, (int)-termScale); termScale = 0; }
                int ts = (int)termScale;
                if (ts > scale) { sum *= BigInteger.Pow(10, ts - scale); scale = ts; }
                else m *= BigInteger.Pow(10, scale - ts);
                sum += m;
            }
        }

        private static bool TryGetElementType(Type type, out Type elementType)
        {
            if (type.IsArray)
            {
                elementType = type.GetElementType()!;
                return type.GetArrayRank() == 1 && IsScalar(elementType);
            }
            if (type.IsGenericType)
            {
                Type def = type.GetGenericTypeDefinition();
                if (def == typeof(List<>) || def == typeof(IList<>) || def == typeof(ICollection<>) || def == typeof(IEnumerable<>)
                    || def == typeof(IReadOnlyList<>) || def == typeof(IReadOnlyCollection<>))
                {
                    elementType = type.GetGenericArguments()[0];
                    return IsScalar(elementType);
                }
            }
            elementType = typeof(object);
            return false;
        }

        private static string FriendlyName(Type type)
        {
            Type? inner = Nullable.GetUnderlyingType(type);
            return inner != null ? FriendlyName(inner) + "?" : type.Name;
        }

        // Case-insensitive by a fixed rule (a copy of ConfigLayers', and of EnvironmentVariables' SameIgnoringCase). A character folds to its uppercase only inside the ranges
        // below, and only when that uppercase lowers back to it; there .NET Framework 4.8 and .NET 8 agree on every pair.
        // Outside them (IPA, Georgian, Cherokee, newer additions) and for one-way mappings (µ, ς, ſ, Dž, the Kelvin sign) the
        // runtimes' tables differ, so a character matches only itself.
        private sealed class KeyComparer : IEqualityComparer<string>
        {
            public static readonly KeyComparer Instance = new KeyComparer();

            private static char Fold(char c)
            {
                if (c < 0x80) return c >= 'a' && c <= 'z' ? (char)(c - 32) : c;
                bool inScope = c <= 0x023E || (c >= 0x0241 && c <= 0x024F) || (c >= 0x0370 && c <= 0x03F2)
                    || (c >= 0x03F4 && c <= 0x0523) || (c >= 0x0531 && c <= 0x0587) || (c >= 0xFF21 && c <= 0xFF5A);
                if (!inScope) return c;
                char u = char.ToUpperInvariant(c);
                return u != c && char.ToLowerInvariant(u) == c ? u : c;
            }

            public static bool StartsWith(string s, string prefix)
            {
                if (s.Length < prefix.Length) return false;
                for (int i = 0; i < prefix.Length; i++)
                    if (s[i] != prefix[i] && Fold(s[i]) != Fold(prefix[i])) return false;
                return true;
            }

            public bool Equals(string? x, string? y)
            {
                if (ReferenceEquals(x, y)) return true;
                if (x is null || y is null || x.Length != y.Length) return false;
                return StartsWith(x, y);
            }

            public int GetHashCode(string s)
            {
                if (s is null) throw new ArgumentNullException(nameof(s));
                unchecked
                {
                    int h = (int)2166136261;
                    foreach (char c in s) h = (h ^ Fold(c)) * 16777619;
                    return h;
                }
            }
        }
    }
}
