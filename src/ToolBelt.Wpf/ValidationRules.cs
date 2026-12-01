// ToolBelt.Wpf drop-in — Windows-only (net8.0-windows); RuleValidatedObject also needs ValidationObservableObject.cs.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using System.Windows.Controls;

namespace ToolBelt.Wpf
{
    /// <summary>
    /// Declarative per-property validation rules for a view-model:
    /// <code>
    /// Rules.For(nameof(Name), () => Name).Required().MaxLength(40);
    /// Rules.For(nameof(Port), () => Port).Range(1, 65535);
    /// Rules.For(nameof(End), () => End).Must(e => e > Start, "End must be after Start").DependsOn(nameof(Start));
    /// </code>
    /// <see cref="Validate"/> returns a property's error messages (rules run in declaration order; a failed
    /// <c>Required</c> stops that property's later rules). <see cref="Dependents"/> lists properties to re-check when one
    /// changes. Used by <see cref="RuleValidatedObject"/>, or standalone.
    /// </summary>
    public sealed class ValidationRuleSet
    {
        private readonly Dictionary<string, List<Func<string?>>> _rules = new Dictionary<string, List<Func<string?>>>(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> _dependents = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        private readonly HashSet<string> _stopping = new HashSet<string>();

        /// <summary>Starts (or continues) the rules for <paramref name="propertyName"/>, reading its value through <paramref name="getter"/>.</summary>
        public RuleBuilder<T> For<T>(string propertyName, Func<T> getter)
        {
            if (string.IsNullOrEmpty(propertyName)) throw new ArgumentException("Property name is required.", nameof(propertyName));
            if (getter is null) throw new ArgumentNullException(nameof(getter));
            if (!_rules.ContainsKey(propertyName)) _rules[propertyName] = new List<Func<string?>>();
            return new RuleBuilder<T>(this, propertyName, getter);
        }

        /// <summary>The properties that have rules.</summary>
        public IEnumerable<string> Properties => _rules.Keys;

        /// <summary>Error messages for one property (empty when valid or when it has no rules).</summary>
        public IReadOnlyList<string> Validate(string propertyName)
        {
            if (!_rules.TryGetValue(propertyName ?? throw new ArgumentNullException(nameof(propertyName)), out var rules)) return Array.Empty<string>();
            var errors = new List<string>();
            for (int i = 0; i < rules.Count; i++)
            {
                string? error = rules[i]();
                if (error == null) continue;
                errors.Add(error);
                if (_stopping.Contains(propertyName + "#" + i.ToString(CultureInfo.InvariantCulture))) break;
            }
            return errors;
        }

        /// <summary>Every property's errors (only properties that have some).</summary>
        public IReadOnlyDictionary<string, IReadOnlyList<string>> ValidateAll()
        {
            var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            foreach (string p in _rules.Keys)
            {
                var e = Validate(p);
                if (e.Count > 0) result[p] = e;
            }
            return result;
        }

        /// <summary>Properties whose rules read <paramref name="propertyName"/> (declared with <c>DependsOn</c>).</summary>
        public IEnumerable<string> Dependents(string propertyName)
            => _dependents.TryGetValue(propertyName ?? throw new ArgumentNullException(nameof(propertyName)), out var set)   // named "key"
                ? set : Enumerable.Empty<string>();

        internal void Add(string property, Func<string?> rule, bool stopOnFailure)
        {
            var list = _rules[property];
            if (stopOnFailure) _stopping.Add(property + "#" + list.Count.ToString(CultureInfo.InvariantCulture));
            list.Add(rule);
        }

        internal void AddDependency(string property, string dependsOn)
        {
            if (!_dependents.TryGetValue(dependsOn, out var set)) _dependents[dependsOn] = set = new HashSet<string>(StringComparer.Ordinal);
            set.Add(property);
        }
    }

    /// <summary>Fluent rule builder returned by <see cref="ValidationRuleSet.For{T}"/>.</summary>
    public sealed class RuleBuilder<T>
    {
        private readonly ValidationRuleSet _set;
        private readonly string _property;
        private readonly Func<T> _get;

        internal RuleBuilder(ValidationRuleSet set, string property, Func<T> get)
        {
            _set = set;
            _property = property;
            _get = get;
        }

        /// <summary>Not null, and not empty/whitespace for strings. Later rules for the property are skipped when this fails.</summary>
        public RuleBuilder<T> Required(string? message = null)
        {
            _set.Add(_property, () =>
            {
                object? v = _get();
                bool missing = v is null || (v is string s && s.Trim().Length == 0);
                return missing ? message ?? $"{_property} is required." : null;
            }, stopOnFailure: true);
            return this;
        }

        /// <summary>A custom check: <paramref name="predicate"/> returns true when the value is valid.</summary>
        public RuleBuilder<T> Must(Func<T, bool> predicate, string message)
        {
            if (predicate is null) throw new ArgumentNullException(nameof(predicate));
            if (message is null) throw new ArgumentNullException(nameof(message));
            _set.Add(_property, () => predicate(_get()) ? null : message, stopOnFailure: false);
            return this;
        }

        /// <summary>
        /// Inclusive range for comparable values (null passes — combine with <see cref="Required"/>). Strings compare
        /// ordinally, so the result does not depend on the current culture, whether <typeparamref name="T"/> is
        /// <see cref="string"/> or a type a string is (object, IComparable).
        /// </summary>
        public RuleBuilder<T> Range(T min, T max, string? message = null)
        {
            // Comparer<string>.Default compares in the culture current at each check: "chyba" left ["a", "d"] under cs-CZ.
            // As object or IComparable, strings still went through the culture: only T == string was ordinal.
            IComparer<T> cmp = typeof(T) == typeof(string) ? (IComparer<T>)(object)StringComparer.Ordinal
                : typeof(T).IsAssignableFrom(typeof(string))
                    ? Comparer<T>.Create((a, b) => a is string sa && b is string sb ? string.CompareOrdinal(sa, sb) : Comparer<T>.Default.Compare(a, b))
                    : Comparer<T>.Default;
            // The default comparer orders NaN below everything: a NaN minimum was ignored and a NaN value then passed.
            if (IsNaN(min)) throw new ArgumentOutOfRangeException(nameof(min), "min must not be NaN.");
            if (IsNaN(max)) throw new ArgumentOutOfRangeException(nameof(max), "max must not be NaN.");
            // Bounds of two types (Range(1, 2.5) as object) threw the comparer's ArgumentException, naming no argument.
            int order;
            try { order = cmp.Compare(min, max); }
            catch (ArgumentException ex) { throw new ArgumentException("min and max must be comparable with each other.", nameof(max), ex); }
            if (order > 0) throw new ArgumentException("min must not exceed max.", nameof(max));
            _set.Add(_property, () =>
            {
                T v = _get();
                if (v is null) return null;
                // A value the bounds can't be compared with ("x" against Range(1, 5) as object) threw out of Validate, and
                // so out of the property setter; it is outside the range.
                bool outside;
                try { outside = cmp.Compare(v, min) < 0 || cmp.Compare(v, max) > 0; }
                catch (ArgumentException) { outside = true; }
                return outside ? message ?? string.Format(CultureInfo.CurrentCulture, "{0} must be between {1} and {2}.", _property, min, max) : null;
            }, stopOnFailure: false);
            return this;
        }

        /// <summary>
        /// Minimum string length (null passes). The length must not be negative. Lengths count UTF-16 code units
        /// (<see cref="string.Length"/>), as <see cref="TextBox.MaxLength"/> and a database's nvarchar(n) do: an emoji or a
        /// letter with a combining accent counts as two.
        /// </summary>
        public RuleBuilder<T> MinLength(int length, string? message = null)
        {
            NonNegative(length);
            return Must(v => v is not string s || s.Length >= length, message ?? $"{_property} must be at least {length} characters.");
        }

        /// <summary>
        /// Maximum string length (null passes). The length must not be negative. Lengths count UTF-16 code units, as
        /// <see cref="MinLength"/> says.
        /// </summary>
        public RuleBuilder<T> MaxLength(int length, string? message = null)
        {
            NonNegative(length);
            return Must(v => v is not string s || s.Length <= length, message ?? $"{_property} must be at most {length} characters.");
        }

        // Any INumberBase<T> (NFloat as well as double, float and Half): a NaN NFloat minimum was accepted and ignored.
        private static bool IsNaN(T value)
        {
            if (value is null) return false;
            Type t = value.GetType();
            foreach (Type i in t.GetInterfaces())
                if (i.IsGenericType && i.GetGenericTypeDefinition() == typeof(System.Numerics.INumberBase<>) && i.GetGenericArguments()[0] == t)
                    // Not wrapped: a throwing IsNaN came out as TargetInvocationException rather than its own exception.
                    return (bool)NaNMethod.MakeGenericMethod(t).Invoke(null, System.Reflection.BindingFlags.DoNotWrapExceptions, null, new object[] { value }, null)!;
            return false;
        }

        private static readonly System.Reflection.MethodInfo NaNMethod =
            typeof(RuleBuilder<T>).GetMethod(nameof(NaN), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;

        private static bool NaN<U>(U v) where U : System.Numerics.INumberBase<U> => U.IsNaN(v);

        // A negative length was accepted: MaxLength(-1) failed every string, even "", and MinLength(-5) did nothing.
        private static void NonNegative(int length)
        {
            if (length < 0) throw new ArgumentOutOfRangeException(nameof(length), length, "Must not be negative.");
        }

        /// <summary>
        /// The string matches <paramref name="pattern"/> (whole value; null/empty passes). A match that runs past the
        /// one-second timeout counts as a failure.
        /// </summary>
        public RuleBuilder<T> Matches(string pattern, string? message = null)
        {
            if (pattern is null) throw new ArgumentNullException(nameof(pattern));
            Regex regex;
            // The parser's own exception named no argument.
            try { regex = RegexValidationRule.Build(pattern); }
            catch (ArgumentException ex) { throw new ArgumentException("Invalid regular expression: " + ex.Message, nameof(pattern), ex); }
            return Must(v => v is not string s || s.Length == 0 || RegexValidationRule.SafeIsMatch(regex, s), message ?? $"{_property} has an invalid format.");
        }

        /// <summary>Re-validate this property whenever <paramref name="otherProperties"/> change (cross-field rules).</summary>
        public RuleBuilder<T> DependsOn(params string[] otherProperties)
        {
            if (otherProperties is null) throw new ArgumentNullException(nameof(otherProperties));
            // Checked before any is added: a null item threw naming "key" after the ones before it were registered.
            foreach (string other in otherProperties)
                if (other is null) throw new ArgumentException("A property name is null.", nameof(otherProperties));
            foreach (string other in otherProperties)
                _set.AddDependency(_property, other);
            return this;
        }
    }

    /// <summary>
    /// A <see cref="ValidationObservableObject"/> whose errors come from a <see cref="ValidationRuleSet"/>: declare rules
    /// in the constructor through <see cref="Rules"/>, write setters with <see cref="SetAndValidate"/>, and the property
    /// (plus any properties that depend on it) is re-validated on every change. <see cref="ValidateAll"/> checks
    /// everything — call it before saving so untouched fields show their errors too. A rule that throws does not stop the
    /// other properties being validated: the exception is rethrown after them all (several together as an
    /// <see cref="AggregateException"/>), and the property whose rule threw keeps the errors it had.
    /// </summary>
    public abstract class RuleValidatedObject : ValidationObservableObject
    {
        protected ValidationRuleSet Rules { get; } = new ValidationRuleSet();

        /// <summary>
        /// Sets the field, raises PropertyChanged, and re-validates this property and its dependents (and theirs). A PropertyChanged
        /// handler that throws does not stop the validation: its exception is rethrown after it.
        /// </summary>
        protected bool SetAndValidate<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (propertyName is null) throw new ArgumentNullException(nameof(propertyName));
            // One throwing rule left every property after it in the loop with stale errors; a throwing PropertyChanged
            // handler left the value stored but never validated (an out-of-range value with HasErrors false).
            var failures = new List<Exception>();
            bool changed = false;
            try { changed = SetProperty(ref field, value, propertyName); }
            catch (Exception ex) { failures.Add(ex); }
            Validate(failures, propertyName);
            // Dependents of dependents too: with Total DependsOn Price and Warning DependsOn Total, a change to Price left
            // Warning's errors stale. Each property is checked once, so a cycle ends.
            var seen = new HashSet<string>(StringComparer.Ordinal) { propertyName };
            var todo = new Queue<string>(Rules.Dependents(propertyName));
            while (todo.Count > 0)
            {
                string dependent = todo.Dequeue();
                if (!seen.Add(dependent)) continue;
                Validate(failures, dependent);
                foreach (string next in Rules.Dependents(dependent)) todo.Enqueue(next);
            }
            ThrowIfAny(failures);
            return changed;
        }

        /// <summary>Validates every property with rules; returns true when there are no errors.</summary>
        public bool ValidateAll()
        {
            var failures = new List<Exception>();
            foreach (string p in Rules.Properties.ToList()) Validate(failures, p);
            ThrowIfAny(failures);
            return !HasErrors;
        }

        private void Validate(List<Exception> failures, string propertyName)
        {
            try { ValidateProperty(propertyName); }
            catch (Exception ex) { failures.Add(ex); }
        }

        // One failure is rethrown as itself; several together.
        private static void ThrowIfAny(List<Exception> failures)
        {
            if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
            if (failures.Count > 1) throw new AggregateException(failures);
        }

        protected void ValidateProperty(string propertyName) => SetErrors(propertyName, Rules.Validate(propertyName));
    }

    // ---------- XAML ValidationRules (for bindings without a validating view-model) ----------

    /// <summary>Binding rule: the text must not be empty or whitespace. <c>&lt;tb:RequiredValidationRule Message="Name is required"/&gt;</c></summary>
    public sealed class RequiredValidationRule : ValidationRule
    {
        public string Message { get; set; } = "A value is required.";

        public override ValidationResult Validate(object? value, CultureInfo cultureInfo)
            => value is null || (value is string s && s.Trim().Length == 0) ? new ValidationResult(false, Message) : ValidationResult.ValidResult;
    }

    /// <summary>
    /// Binding rule: the text parses as a number (in the binding culture) within [Minimum, Maximum]. A NaN bound is
    /// rejected when set (it compared false, so that bound silently stopped applying); a Minimum above the Maximum is an
    /// empty range, which no value passes. A number too large for a double ("1e400") is outside every range: it parses
    /// as an infinity, which an infinite bound would otherwise let through; the culture's infinity symbol is not a number
    /// that overflowed and passes such a bound.
    /// </summary>
    public sealed class NumericRangeValidationRule : ValidationRule
    {
        private double _minimum = double.MinValue, _maximum = double.MaxValue;

        public double Minimum
        {
            get => _minimum;
            set => _minimum = double.IsNaN(value) ? throw new ArgumentOutOfRangeException(nameof(value), value, "The minimum must not be NaN.") : value;
        }

        public double Maximum
        {
            get => _maximum;
            set => _maximum = double.IsNaN(value) ? throw new ArgumentOutOfRangeException(nameof(value), value, "The maximum must not be NaN.") : value;
        }

        public bool AllowEmpty { get; set; }
        public string? Message { get; set; }

        public override ValidationResult Validate(object? value, CultureInfo cultureInfo)
        {
            string text = Convert.ToString(value, cultureInfo)?.Trim() ?? "";
            if (text.Length == 0) return AllowEmpty ? ValidationResult.ValidResult : new ValidationResult(false, Message ?? "A number is required.");
            // As WPF's DoubleConverter parses: with AllowThousands, "1,5" passed as 15 under en-US and the binding then
            // failed to convert it.
            if (!double.TryParse(text, NumberStyles.Float, cultureInfo, out double v) || double.IsNaN(v))
                return new ValidationResult(false, Message ?? "Not a number.");
            // An infinity spelled with digits is an overflowed literal (no culture's infinity symbol holds a digit).
            if (v < Minimum || v > Maximum || (double.IsInfinity(v) && text.Any(char.IsDigit)))
                return new ValidationResult(false, Message ?? string.Format(cultureInfo, "Must be between {0} and {1}.", Minimum, Maximum));
            return ValidationResult.ValidResult;
        }
    }

    /// <summary>
    /// Binding rule: the text matches a regular expression (whole value). An invalid <see cref="Pattern"/> is rejected
    /// when set; a match that runs past the one-second timeout counts as invalid.
    /// </summary>
    public sealed class RegexValidationRule : ValidationRule
    {
        private Regex? _regex;
        private string _pattern = "(?s).*";   // ".*" rejected any text with a line break

        public string Pattern
        {
            get => _pattern;
            set
            {
                if (value is null) throw new ArgumentNullException(nameof(value));
                Regex regex;
                try { regex = Build(value); }
                catch (ArgumentException ex) { throw new ArgumentException("Invalid regular expression: " + ex.Message, nameof(value), ex); }
                _pattern = value;
                _regex = regex;
            }
        }

        public string Message { get; set; } = "Invalid format.";
        public bool AllowEmpty { get; set; } = true;

        public override ValidationResult Validate(object? value, CultureInfo cultureInfo)
        {
            string text = Convert.ToString(value, cultureInfo) ?? "";
            if (text.Length == 0 && AllowEmpty) return ValidationResult.ValidResult;
            _regex ??= Build(_pattern);
            return SafeIsMatch(_regex, text) ? ValidationResult.ValidResult : new ValidationResult(false, Message);
        }

        // The pattern is parsed on its own first: wrapped unchecked, "a)|(b" closed the group early and matched "abc" with
        // no anchors. A valid pattern ending in a (?x) "#" comment swallowed the closing ")\z"; a line break ends the
        // comment (and is ignored whitespace in that mode).
        internal static Regex Build(string pattern)
        {
            _ = new Regex(pattern, RegexOptions.CultureInvariant);
            try { return new Regex("^(?:" + pattern + @")\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)); }
            catch (ArgumentException) { return new Regex("^(?:" + pattern + "\n)\\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)); }
        }

        // A runaway pattern must not throw out of validation (a binding would surface it as a crash): treat it as no match.
        internal static bool SafeIsMatch(Regex regex, string text)
        {
            try { return regex.IsMatch(text); }
            catch (RegexMatchTimeoutException) { return false; }
        }
    }
}
