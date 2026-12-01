// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text;

namespace ToolBelt.Cli
{
    /// <summary>
    /// Renders a numeric series as a one-line block-character mini chart (▁▂▃▄▅▆▇█), auto-scaling to the
    /// data's range unless explicit bounds are given. Tiny and disproportionately useful for console
    /// diagnostics where opening an image would be overkill. NaN draws as a space, +∞ as the top block and −∞ as
    /// the bottom one; auto-scaling uses the finite values only, and a bound you supply is kept even if the other is
    /// computed. Bounds must be finite, with min no more than max.
    /// </summary>
    public static class Sparkline
    {
        private const string Blocks = "▁▂▃▄▅▆▇█"; // 8 levels, lowest to highest

        public static string Render(IReadOnlyList<double> values, double? min = null, double? max = null)
        {
            if (values is null) throw new ArgumentNullException(nameof(values));
            // A NaN or infinite bound, or min above max, drew everything as the lowest block without complaint.
            if (min is double mn && (double.IsNaN(mn) || double.IsInfinity(mn)))
                throw new ArgumentOutOfRangeException(nameof(min), mn, "Bounds must be finite.");
            if (max is double mx && (double.IsNaN(mx) || double.IsInfinity(mx)))
                throw new ArgumentOutOfRangeException(nameof(max), mx, "Bounds must be finite.");
            if (min is double a && max is double b && a > b)
                throw new ArgumentOutOfRangeException(nameof(max), b, "max must not be below min.");
            if (values.Count == 0) return string.Empty;

            double lo = min ?? double.PositiveInfinity;
            double hi = max ?? double.NegativeInfinity;
            if (min is null || max is null)
            {
                foreach (double v in values)
                {
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    if (min is null && v < lo) lo = v;
                    if (max is null && v > hi) hi = v;
                }
            }

            // One explicit bound past all the data: the computed one is pulled to it. A max below every value made the
            // range negative and drew them all as the lowest block; they clamp to the max and draw at the top.
            if (min is null && max is not null && lo > hi) lo = hi;
            if (max is null && min is not null && hi < lo) hi = lo;

            var sb = new StringBuilder(values.Count);
            double range = hi - lo;
            bool halve = double.IsInfinity(range) && !double.IsInfinity(lo) && !double.IsInfinity(hi);
            if (halve) range = hi / 2 - lo / 2; // the full range overflows a double; scale both halves instead
            foreach (double v in values)
            {
                if (double.IsNaN(v)) { sb.Append(' '); continue; }
                int level;
                if (double.IsPositiveInfinity(v))
                    level = Blocks.Length - 1;
                else if (double.IsNegativeInfinity(v))
                    level = 0;
                else if (!(range > 0) || double.IsInfinity(range))
                    level = range == 0 && v > hi ? Blocks.Length - 1 : 0; // flat (or no finite) series -> lowest block, unless above the max
                else
                {
                    double t = halve ? (v / 2 - lo / 2) / range : (v - lo) / range;
                    if (t < 0) t = 0;
                    if (t > 1) t = 1;
                    double x = t * (Blocks.Length - 1);
                    level = (int)Math.Round(x, MidpointRounding.AwayFromZero);
                    // Near a half the rounding of t decides: [−Max, −3.2e-189, Max] put the middle value, exactly a hair
                    // below half way, at 3.5 and drew it a level up. Such a value is settled exactly.
                    double k = Math.Floor(x);
                    if (Math.Abs(x - k - 0.5) < 1e-9)
                        level = (int)k + (AtOrPastHalf(v, lo, hi, (int)k) ? 1 : 0);
                }
                sb.Append(Blocks[level]);
            }
            return sb.ToString();
        }

        // Whether (v − lo) / (hi − lo) · 7 ≥ k + ½, exactly: 14(v − lo) against (2k + 1)(hi − lo) in units of 2⁻¹⁰⁷⁴.
        private static bool AtOrPastHalf(double v, double lo, double hi, int k)
        {
            BigInteger l = Units(lo);
            return 2 * (Blocks.Length - 1) * (Units(v) - l) >= (2 * k + 1) * (Units(hi) - l);
        }

        // A finite double as a whole number of 2⁻¹⁰⁷⁴ (the smallest subnormal): exact for every finite double.
        private static BigInteger Units(double d)
        {
            long bits = BitConverter.DoubleToInt64Bits(d);
            int exponent = (int)((bits >> 52) & 0x7FF);
            long mantissa = bits & 0xFFFFFFFFFFFFFL;
            BigInteger u = exponent == 0 ? mantissa : (BigInteger)(mantissa | 1L << 52) << (exponent - 1);
            return bits < 0 ? -u : u;
        }
    }
}
