using System;
using System.Globalization;
using System.Numerics;
using System.Windows;
using ToolBelt.Tests.Framework;
using ToolBelt.Wpf;

namespace ToolBelt.Wpf.Tests
{
    /// <summary>Regressions from review round 250 (WPF satellite, sixteenth pass): each test failed before its fix.</summary>
    public sealed class WpfReview250Tests
    {
        // A user number type whose every member throws NotSupportedException.
        private sealed class Bad : INumberBase<Bad>
        {
        static Exception X() => new NotSupportedException("boom");
        public static Bad One => throw X();
        public static int Radix => 10;
        public static Bad Zero => throw X();
        public static Bad AdditiveIdentity => throw X();
        public static Bad MultiplicativeIdentity => throw X();
        public static Bad Abs(Bad v) => throw X();
        public static bool IsCanonical(Bad v) => throw X();
        public static bool IsComplexNumber(Bad v) => throw X();
        public static bool IsEvenInteger(Bad v) => throw X();
        public static bool IsFinite(Bad v) => throw X();
        public static bool IsImaginaryNumber(Bad v) => throw X();
        public static bool IsInfinity(Bad v) => throw X();
        public static bool IsInteger(Bad v) => throw X();
        public static bool IsNaN(Bad v) => throw X();
        public static bool IsNegative(Bad v) => throw X();
        public static bool IsNegativeInfinity(Bad v) => throw X();
        public static bool IsNormal(Bad v) => throw X();
        public static bool IsOddInteger(Bad v) => throw X();
        public static bool IsPositive(Bad v) => throw X();
        public static bool IsPositiveInfinity(Bad v) => throw X();
        public static bool IsRealNumber(Bad v) => throw X();
        public static bool IsSubnormal(Bad v) => throw X();
        public static bool IsZero(Bad v) => throw X();
        public static Bad MaxMagnitude(Bad x, Bad y) => throw X();
        public static Bad MaxMagnitudeNumber(Bad x, Bad y) => throw X();
        public static Bad MinMagnitude(Bad x, Bad y) => throw X();
        public static Bad MinMagnitudeNumber(Bad x, Bad y) => throw X();
        public static Bad Parse(ReadOnlySpan<char> s, NumberStyles style, IFormatProvider? p) => throw X();
        public static Bad Parse(string? s, NumberStyles style, IFormatProvider? p) => throw X();
        public static Bad Parse(ReadOnlySpan<char> s, IFormatProvider? p) => throw X();
        public static Bad Parse(string? s, IFormatProvider? p) => throw X();
        public static bool TryParse(ReadOnlySpan<char> s, NumberStyles style, IFormatProvider? p, out Bad r) => throw X();
        public static bool TryParse(string? s, NumberStyles style, IFormatProvider? p, out Bad r) => throw X();
        public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? p, out Bad r) => throw X();
        public static bool TryParse(string? s, IFormatProvider? p, out Bad r) => throw X();
        static bool INumberBase<Bad>.TryConvertFromChecked<TOther>(TOther v, out Bad r) => throw X();
        static bool INumberBase<Bad>.TryConvertFromSaturating<TOther>(TOther v, out Bad r) => throw X();
        static bool INumberBase<Bad>.TryConvertFromTruncating<TOther>(TOther v, out Bad r) => throw X();
        static bool INumberBase<Bad>.TryConvertToChecked<TOther>(Bad v, out TOther r) => throw X();
        static bool INumberBase<Bad>.TryConvertToSaturating<TOther>(Bad v, out TOther r) => throw X();
        static bool INumberBase<Bad>.TryConvertToTruncating<TOther>(Bad v, out TOther r) => throw X();
        public static Bad operator +(Bad a, Bad b) => throw X();
        public static Bad operator -(Bad a, Bad b) => throw X();
        public static Bad operator *(Bad a, Bad b) => throw X();
        public static Bad operator /(Bad a, Bad b) => throw X();
        public static Bad operator ++(Bad a) => throw X();
        public static Bad operator --(Bad a) => throw X();
        public static Bad operator +(Bad a) => throw X();
        public static Bad operator -(Bad a) => throw X();
        public static bool operator ==(Bad? a, Bad? b) => ReferenceEquals(a, b);
        public static bool operator !=(Bad? a, Bad? b) => !ReferenceEquals(a, b);
        public bool Equals(Bad? o) => ReferenceEquals(this, o);
        public override bool Equals(object? o) => ReferenceEquals(this, o);
        public override int GetHashCode() => 1;
        public string ToString(string? f, IFormatProvider? p) => "Bad";
        public bool TryFormat(Span<char> d, out int w, ReadOnlySpan<char> f, IFormatProvider? p) => throw X();
        }

        // The INumberBase path called Positive<T> through reflection, so a throwing IsZero came out as
        // TargetInvocationException rather than its own exception (confirms R243-1).
        public void CountToVisibility_ThrowingNumber_ThrowsItsOwnException()
        {
            Check.Throws<NotSupportedException>(() => new CountToVisibilityConverter().Convert(new Bad(), typeof(Visibility), null, CultureInfo.InvariantCulture));
            Check.Equal(Visibility.Collapsed, new CountToVisibilityConverter().Convert((Half)0, typeof(Visibility), null, CultureInfo.InvariantCulture));
            Check.Equal(Visibility.Visible, new CountToVisibilityConverter().Convert((Int128)3, typeof(Visibility), null, CultureInfo.InvariantCulture));
        }

        // StepValue is documented to add direction × step, but took only the sign of direction: StepValue("5", 2, 1) gave 6.
        // Graded against the decimal sum coerced as typed text, as round 243's test does for ±1.
        public void StepValue_DirectionIsAMultipleOfTheStep()
        {
            var rules = new NumericInputRules { Minimum = -1e9, Maximum = 1e9, DecimalPlaces = 1, Culture = CultureInfo.InvariantCulture };
            Check.Equal("7.0", NumericInputBehavior.StepValue("5", 2, 1, rules));
            Check.Equal("2.0", NumericInputBehavior.StepValue("5", -3, 1, rules));
            var rng = new Random(250);
            int wrong = 0;
            string first = "";
            for (int i = 0; i < 20_000; i++)
            {
                decimal start = rng.Next(-10_000_000, 10_000_000) / 10m;
                decimal step = rng.Next(1, 400) * 0.05m;
                int direction = rng.Next(-6, 7);
                if (direction == 0) continue;
                string text = start.ToString(CultureInfo.InvariantCulture);
                string expected = NumericInputBehavior.Coerce((start + direction * step).ToString(CultureInfo.InvariantCulture), rules)!;
                // A total under half a unit that rounds back to the start moves one unit instead (documented).
                if (expected == NumericInputBehavior.Coerce(text, rules)) expected = NumericInputBehavior.Coerce((start + Math.Sign(direction) * 0.1m).ToString(CultureInfo.InvariantCulture), rules)!;
                string got = NumericInputBehavior.StepValue(text, direction, (double)step, rules);
                if (got != expected && wrong++ == 0) first = $"{text} {direction:+0;-0} × {step}: {got}, expected {expected}";
            }
            Check.Equal(0, wrong, first);
            // Past the range it still clamps, and a huge multiple does not overflow.
            Check.Equal("1000000000.0", NumericInputBehavior.StepValue("0", int.MaxValue, 1e300, rules));
            Check.Equal("-1000000000.0", NumericInputBehavior.StepValue("0", int.MinValue, 1e300, rules));
        }

        private sealed class Model<T> : RuleValidatedObject
        {
            public T? Value { get; set; }
            public RuleBuilder<T> Rule() => Rules.For("Value", () => Value!);
        }

        // Range checked its bounds for NaN through reflection, so a throwing IsNaN came out as TargetInvocationException.
        public void Range_ThrowingNumberBound_ThrowsItsOwnException()
        {
            Check.Throws<NotSupportedException>(() => new Model<Bad>().Rule().Range(new Bad(), new Bad()));
            Check.Throws<NotSupportedException>(() => new Model<object>().Rule().Range(new Bad(), new Bad()));
            Check.Equal("min", Check.Throws<ArgumentOutOfRangeException>(() => new Model<Half>().Rule().Range(Half.NaN, (Half)1)).ParamName);
        }
    }
}
