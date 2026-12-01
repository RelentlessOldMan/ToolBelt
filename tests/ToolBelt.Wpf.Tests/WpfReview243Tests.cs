using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using ToolBelt.Tests.Framework;
using ToolBelt.Wpf;

namespace ToolBelt.Wpf.Tests
{
    /// <summary>Regressions from review round 243 (WPF satellite, fifteenth pass): each test failed before its fix.</summary>
    public sealed class WpfReview243Tests
    {
        // ---------- NumericInputBehavior.StepValue ----------

        // The step was added in binary: 40072.1 + 0.45 gave 40072.549999…, shown as 40072.5, where typing 40072.55 gives
        // 40072.6. Graded against the decimal sum coerced as typed text.
        public void StepValue_DecimalTies_RoundAsTheTypedSum()
        {
            var rules = new NumericInputRules { Minimum = -1e9, Maximum = 1e9, DecimalPlaces = 1, Culture = CultureInfo.InvariantCulture };
            Check.Equal("40072.6", NumericInputBehavior.StepValue("40072.1", +1, 0.45, rules));
            var rng = new Random(243);
            int wrong = 0;
            string first = "";
            for (int i = 0; i < 20_000; i++)
            {
                decimal start = rng.Next(-10_000_000, 10_000_000) / 10m;
                decimal step = rng.Next(1, 400) * 0.05m;   // at least half a unit, so the sum is what is shown
                int direction = rng.Next(2) == 0 ? -1 : 1;
                string text = start.ToString(CultureInfo.InvariantCulture);
                string expected = NumericInputBehavior.Coerce((start + direction * step).ToString(CultureInfo.InvariantCulture), rules)!;
                // A half-unit step that rounds back to the start moves one unit instead (documented).
                if (expected == NumericInputBehavior.Coerce(text, rules)) expected = NumericInputBehavior.Coerce((start + direction * 0.1m).ToString(CultureInfo.InvariantCulture), rules)!;
                string got = NumericInputBehavior.StepValue(text, direction, (double)step, rules);
                if (got != expected && wrong++ == 0) first = $"{text} {direction:+0;-0} {step}: {got}, expected {expected}";
            }
            Check.Equal(0, wrong, first);
            // Guards: extremes still clamp, and an exponent-form start still steps.
            Check.Equal("1000000000.0", NumericInputBehavior.StepValue("999999999.9", +1, 0.5, rules));
            Check.Equal("0.1", NumericInputBehavior.StepValue("1E-05", +1, 0.1, rules));
            var wide = new NumericInputRules { Minimum = double.MinValue, Maximum = double.MaxValue, DecimalPlaces = 0, Culture = CultureInfo.InvariantCulture };
            Check.Equal(double.MaxValue, double.Parse(NumericInputBehavior.StepValue(double.MaxValue.ToString("R", CultureInfo.InvariantCulture), +1, 1e308, wide), CultureInfo.InvariantCulture));
        }

        // ---------- ThemeManager ----------

        private static ResourceDictionary Dict(object value) => new ResourceDictionary { ["Background"] = value };

        // After Dispose, FollowSystem still read true though the manager had stopped listening, and turning it off threw.
        public void ThemeManager_Disposed_DoesNotFollowSystem()
        {
            FileDropBehaviorTests.RunSta(() =>
            {
                var tm = new ThemeManager(new ResourceDictionary());
                tm.FollowSystem = true;
                tm.Dispose();
                Check.False(tm.FollowSystem);
                tm.FollowSystem = false;   // no ObjectDisposedException
                Check.Throws<ObjectDisposedException>(() => tm.FollowSystem = true);
            });
        }

        // A dictionary registered anew for the theme in effect raised ThemeChanged Light → Light on the next Apply.
        public void ThemeManager_NewDictionaryForTheSameTheme_RaisesNoThemeChanged()
        {
            FileDropBehaviorTests.RunSta(() =>
            {
                var target = new ResourceDictionary();
                var events = new List<AppTheme>();
                var light2 = Dict(Brushes.Ivory);
                var tm = new ThemeManager(target).Register(AppTheme.Light, Dict(Brushes.White)).Register(AppTheme.Dark, Dict(Brushes.Black));
                tm.ThemeChanged += (_, t) => events.Add(t);
                tm.Apply(AppTheme.Light);
                tm.Register(AppTheme.Light, light2).Apply(AppTheme.Light);
                Check.Equal(1, events.Count);
                Check.True(ReferenceEquals(light2, target.MergedDictionaries[0]), "the new dictionary is in effect");
                Check.Equal(1, target.MergedDictionaries.Count);
                // Guard: a real change still raises it.
                tm.Apply(AppTheme.Dark);
                Check.Equal(2, events.Count);
                Check.Equal(AppTheme.Dark, events[1]);
            });
        }

        // ---------- NumericInputBehavior.IsAcceptablePartial ----------

        // Part of a sign longer than one character was refused, so typed one character at a time the real sign could never
        // start a negative number in ps-AF, fa-IR or ar-SA.
        public void IsAcceptablePartial_PrefixesOfALongSign_AreAccepted()
        {
            foreach (string name in new[] { "ps-AF", "fa-IR", "ar-SA" })
            {
                var culture = CultureInfo.GetCultureInfo(name);
                string neg = culture.NumberFormat.NegativeSign;
                Check.True(neg.Length > 1, name);
                var rules = new NumericInputRules { Minimum = -100, Maximum = 100, DecimalPlaces = 2, Culture = culture };
                var positive = new NumericInputRules { Minimum = 0, Maximum = 100, DecimalPlaces = 2, Culture = culture };
                for (int k = 1; k <= neg.Length; k++)
                {
                    Check.True(NumericInputBehavior.IsAcceptablePartial(neg.Substring(0, k), rules), name + " " + k);
                    Check.False(NumericInputBehavior.IsAcceptablePartial(neg.Substring(0, k), positive), name + " " + k + " without negatives");
                }
                Check.True(NumericInputBehavior.IsAcceptablePartial(neg + "5", rules), name);
                // Guard: a fragment followed by a digit is not a number.
                Check.False(NumericInputBehavior.IsAcceptablePartial(neg.Substring(0, 1) + "5", rules), name);
            }
        }

        // ---------- CountToVisibilityConverter ----------

        // An IEnumerable that, like a LINQ to SQL or EF6 query, can be enumerated once.
        private sealed class OneShot : System.Collections.IEnumerable
        {
            private bool _used;
            public System.Collections.IEnumerator GetEnumerator()
            {
                if (_used) throw new InvalidOperationException("The query results cannot be enumerated more than once.");
                _used = true;
                return new[] { 1, 2, 3 }.GetEnumerator();
            }
        }

        // On a dispatcher the converter enumerated the source itself before asking WPF's default view, so the view (and
        // every ItemsControl bound to it) threw.
        public void CountToVisibility_OneShotSource_IsEnumeratedOnceByTheView()
        {
            FileDropBehaviorTests.RunSta(() =>
            {
                _ = System.Windows.Threading.Dispatcher.CurrentDispatcher;   // off a dispatcher the converter enumerates (documented)
                var source = new OneShot();
                var c = new CountToVisibilityConverter();
                Check.Equal(Visibility.Visible, c.Convert(source, typeof(Visibility), null, CultureInfo.InvariantCulture));
                Check.Equal(Visibility.Visible, c.Convert(source, typeof(Visibility), null, CultureInfo.InvariantCulture));
                var items = new System.Windows.Controls.ItemsControl { ItemsSource = source };
                Check.Equal(3, items.Items.Count);
                // Guard: a GetEnumerator that returns null is still empty on a dispatcher.
                Check.Equal(Visibility.Collapsed, c.Convert(new NullEnumerable(), typeof(Visibility), null, CultureInfo.InvariantCulture));
            });
        }

        private sealed class NullEnumerable : System.Collections.IEnumerable
        {
            public System.Collections.IEnumerator GetEnumerator() => null!;
        }

        private sealed class BadCount : IReadOnlyCollection<int>
        {
            public int Count => throw new NotSupportedException("no count");
            public IEnumerator<int> GetEnumerator() { yield return 1; }
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        }

        // A throwing Count came out wrapped in TargetInvocationException.
        public void CountToVisibility_ThrowingCount_IsNotWrapped()
        {
            var c = new CountToVisibilityConverter();
            Check.Throws<NotSupportedException>(() => c.Convert(new BadCount(), typeof(Visibility), null, CultureInfo.InvariantCulture));
        }

        // ---------- ThemeManager.Register ----------

        // An invalid theme with a dictionary that merges the target was reported against the dictionary.
        public void ThemeManager_Register_InvalidThemeFirst()
        {
            FileDropBehaviorTests.RunSta(() =>
            {
                var target = new ResourceDictionary();
                var looping = new ResourceDictionary();
                looping.MergedDictionaries.Add(target);
                var tm = new ThemeManager(target);
                Check.Equal("theme", Check.Throws<ArgumentException>(() => tm.Register(AppTheme.System, looping)).ParamName);
                Check.Equal("dictionary", Check.Throws<ArgumentException>(() => tm.Register(AppTheme.Light, looping)).ParamName);
            });
        }
    }
}
