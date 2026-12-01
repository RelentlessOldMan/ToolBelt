using System;
using System.Numerics;
using ToolBelt.Numerics;
using Vector2 = ToolBelt.Numerics.Vector2;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Numerics
{
    /// <summary>
    /// Review round 238 (Numerics core, seventeenth pass): LookupTable halved x for a y span that overflowed and let an
    /// extrapolated step overflow, MinMaxScaler likewise, Vector2 gave ∞ for one overflowing product, and WeightedAverage
    /// lost its compensation near the bottom of the range.
    /// </summary>
    public sealed class NumericsCoreReview238Tests
    {
        private const double Eps = double.Epsilon;

        // x = m·2^e exactly.
        private static void Decompose(double x, out BigInteger m, out int e)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int be = (int)((bits >> 52) & 0x7FF);
            long f = bits & 0xFFFFFFFFFFFFFL;
            if (be == 0) be = 1; else f |= 1L << 52;
            m = bits < 0 ? -f : f;
            e = be - 1075;
        }

        private static long Ulps(double a, double b)
        {
            long x = BitConverter.DoubleToInt64Bits(a), y = BitConverter.DoubleToInt64Bits(b);
            if (x < 0) x = long.MinValue - x;
            if (y < 0) y = long.MinValue - y;
            return Math.Abs(x - y);
        }

        // num/den·2^e for a positive den, correctly rounded (ties to even), subnormal and overflowing results included.
        private static double Exact(BigInteger num, BigInteger den, int e)
        {
            if (num.IsZero) return 0;
            int sign = num.Sign;
            num = BigInteger.Abs(num);
            int g = Math.Max(8 * (num.ToByteArray().Length - den.ToByteArray().Length) + e - 53, -1074);
            while (true)
            {
                int sh = e - g;
                BigInteger n = sh >= 0 ? num << sh : num, d = sh >= 0 ? den : den << -sh;
                BigInteger q = BigInteger.DivRem(n, d, out BigInteger rem), twice = rem * 2;
                if (twice > d || (twice == d && !q.IsEven)) q += 1;
                if (q >= (BigInteger.One << 53)) { g++; continue; }
                if (q < (BigInteger.One << 52) && g > -1074) { g--; continue; }
                if (g > 971) return sign * double.PositiveInfinity;
                double r = (double)q;
                for (; g < -1000; g += 1000) r *= Math.Pow(2, -1000);   // exact while r stays normal
                return sign * r * Math.Pow(2, g);
            }
        }

        // a + (b − a)·t, exactly and rounded, for a dyadic t.
        private static double ExactLine(double a, double b, double t)
        {
            Decompose(a, out BigInteger am, out int ae);
            Decompose(b, out BigInteger bm, out int be);
            Decompose(t, out BigInteger tm, out int te);
            int min = Math.Min(ae, be);
            BigInteger A = am << (ae - min), B = bm << (be - min);
            // (A + (B − A)·tm·2^te)·2^min
            if (te >= 0) return Exact((A + ((B - A) * tm << te)), 1, min);
            return Exact((A << -te) + (B - A) * tm, 1, min + te);
        }

        // |got − want| within k ulps of scale (the larger end), for results near the top of the range.
        private static void Near(double got, double want, double scale, int k, string what)
        {
            Check.True(!double.IsInfinity(got) && !double.IsNaN(got), $"{what}: got {got:R}, want {want:R}");
            Decompose(Math.Abs(scale), out _, out int e);
            double ulp = Math.Pow(2, Math.Max(e, -1074));
            Check.True(Math.Abs(0.5 * got - 0.5 * want) <= 0.5 * k * ulp, $"{what}: got {got:R}, want {want:R}");
        }

        // ---------------- LookupTable ----------------

        // Only the y span overflowed, but x was halved too, rounding odd subnormal x values: {0, 3ε} → {−1e308, 1e308} gave
        // −1e308 at ε, for −1e308/3. InverseLookup, which reads the table the other way, did the same.
        public void LookupTable_OverflowingYSpan_KeepsSubnormalX()
        {
            Near(new LookupTable(new[] { 0, 3 * Eps }, new[] { -1e308, 1e308 }).Interpolate(Eps), -1e308 / 3, 1e308, 2, "Interpolate");
            Near(new LookupTable(new[] { -1e308, 1e308 }, new[] { 0, 3 * Eps }).InverseLookup(Eps), -1e308 / 3, 1e308, 2, "InverseLookup");
            var rng = new Random(2381);
            for (int t = 0; t < 3000; t++)
            {
                int a = 2 * rng.Next(1, 1000) + 1, k = 1 + rng.Next(a - 1);
                double y = (1 + rng.NextDouble()) * Math.Pow(2, 1022);
                Decompose(y, out BigInteger ym, out int ye);
                double want = Exact(ym * (2 * k - a), a, ye);   // −y + 2y·k/a
                Near(new LookupTable(new[] { 0, a * Eps }, new[] { -y, y }).Interpolate(k * Eps), want, y, 4, $"a {a}, k {k}");
                Near(new LookupTable(new[] { -y, y }, new[] { 0, a * Eps }).InverseLookup(k * Eps), want, y, 4, $"inverse a {a}, k {k}");
            }
        }

        // y0 + step, extrapolating: the step overflowed where the sum does not. {0, 0.5} → {−1.5e308, −0.5e308} gave ∞ at
        // 0.95 (for 4e307), and {0, 1} → {−1e308, −5e307} gave ∞ at 4 (for 1e308).
        public void LookupTable_LinearExtrapolation_DoesNotOverflowTheStep()
        {
            Near(new LookupTable(new[] { 0, 0.5 }, new[] { -1.5e308, -0.5e308 }, Extrapolation.Linear).Interpolate(0.95), 4e307, 1.5e308, 4, "0.95");
            Near(new LookupTable(new[] { 0, 1.0 }, new[] { -1e308, -5e307 }, Extrapolation.Linear).Interpolate(4), 1e308, 1e308, 4, "4");
            int overflowing = 0;
            foreach (var (y0, y1, t, want) in LineCases(2382))
            {
                if (double.IsInfinity((y1 - y0) * t)) overflowing++;
                Near(new LookupTable(new[] { 0, 1.0 }, new[] { y0, y1 }, Extrapolation.Linear).Interpolate(t), want,
                    Math.Max(Math.Max(Math.Abs(y0), Math.Abs(y1)), Math.Abs(want)), 4, $"{y0:R} → {y1:R} at {t:R}");
            }
            Check.True(overflowing > 50, $"overflowing steps {overflowing}");
        }

        // Lines through two large y values, sorted, read outside [0, 1] where the result is in range.
        private static System.Collections.Generic.IEnumerable<(double, double, double, double)> LineCases(int seed)
        {
            var rng = new Random(seed);
            for (int n = 0; n < 4000; n++)
            {
                double y0 = (rng.Next(2) == 0 ? -1 : 1) * (1 + 0.99 * rng.NextDouble()) * Math.Pow(2, 1018 + rng.Next(5));
                double y1 = (rng.Next(2) == 0 ? -1 : 1) * (1 + 0.99 * rng.NextDouble()) * Math.Pow(2, 1018 + rng.Next(5));
                if (y0 == y1) continue;
                if (y0 > y1) (y0, y1) = (y1, y0);
                double t = rng.Next(2) == 0 ? 1 + rng.Next(1, 145) / 16.0 : -rng.Next(1, 145) / 16.0;
                double want = ExactLine(y0, y1, t);
                if (!double.IsInfinity(want)) yield return (y0, y1, t, want);
            }
        }

        // ---------------- MinMaxScaler ----------------

        // newMin + t·span overflowed outside the data range: 4 of [0, 1] onto [−1e308, −5e307] gave ∞, for 1e308.
        public void MinMaxScaler_OutsideTheDataRange_DoesNotOverflow()
        {
            Near(MinMaxScaler.Scale(4, 0, 1, -1e308, -5e307), 1e308, 1e308, 4, "4");
            int overflowing = 0;
            foreach (var (y0, y1, t, want) in LineCases(2383))
            {
                if (double.IsInfinity((y1 - y0) * t)) overflowing++;
                Near(MinMaxScaler.Scale(t, 0, 1, y0, y1), want, Math.Max(Math.Max(Math.Abs(y0), Math.Abs(y1)), Math.Abs(want)), 4,
                    $"{y0:R} → {y1:R} at {t:R}");
            }
            Check.True(overflowing > 50, $"overflowing steps {overflowing}");
        }

        // ---------------- Vector2 ----------------

        // One product overflowed and the other, of opposite sign, brought the sum back in range: ∞, not NaN, so the
        // rescaled path never ran. (1e200, −1e200)·(1.8e108, 1e107) gave ∞ for 1.7e308.
        public void Vector2_OneOverflowingProduct_GivesTheFiniteSum()
        {
            CheckDot(1e200, 1.8e108, -1e200, 1e107, new Vector2(1e200, -1e200).Dot(new Vector2(1.8e108, 1e107)));   // was ∞
            CheckDot(1e200, 1.8e108, -1e200, 1e107, new Vector2(1e200, 1e200).Cross(new Vector2(1e107, 1.8e108)));   // was ∞
            var rng = new Random(2384);
            int finite = 0;
            for (int t = 0; t < 5000; t++)
            {
                double a = (1 + rng.NextDouble()) * Math.Pow(2, 1000), b = (1 + rng.NextDouble()) * Math.Pow(2, 23 + rng.Next(2));
                double c = -(1 + rng.NextDouble()) * Math.Pow(2, 1000 - rng.Next(60)), d = (1 + rng.NextDouble()) * Math.Pow(2, 23 + rng.Next(2));
                var u = new Vector2(a, c);
                double dot = u.Dot(new Vector2(b, d)), cross = u.Cross(new Vector2(-d, b));
                if (!double.IsInfinity(a * b)) continue;   // the plain sum, which promises no ulp bound
                if (!double.IsInfinity(dot)) finite++;
                CheckDot(a, b, c, d, dot);
                CheckDot(a, b, c, d, cross);   // a·b − c·(−d)
            }
            Check.True(finite > 60, $"finite {finite}");
            // An infinite component's ∞ stands, and so does a sum that really overflows.
            Check.Equal(double.PositiveInfinity, new Vector2(double.PositiveInfinity, 0).Dot(new Vector2(1, 0)));
            Check.Equal(double.PositiveInfinity, new Vector2(1e200, 1e200).Dot(new Vector2(1e200, 1e200)));
            Check.Equal(double.NegativeInfinity, new Vector2(1e200, 1e200).Cross(new Vector2(1e200, -1e200)));
        }

        // x·y + z·w, exactly and rounded, against a result.
        private static void CheckDot(double x, double y, double z, double w, double got)
        {
            Decompose(x, out BigInteger xm, out int xe);
            Decompose(y, out BigInteger ym, out int ye);
            Decompose(z, out BigInteger zm, out int ze);
            Decompose(w, out BigInteger wm, out int we);
            int min = Math.Min(xe + ye, ze + we);
            double want = Exact(((xm * ym) << (xe + ye - min)) + ((zm * wm) << (ze + we - min)), 1, min);
            if (double.IsInfinity(want)) { Check.True(double.IsInfinity(got), $"want ∞, got {got:R} for {x:R}·{y:R} + {z:R}·{w:R}"); return; }
            Check.True(Ulps(got, want) <= 2, $"got {got:R}, want {want:R} for {x:R}·{y:R} + {z:R}·{w:R}");
        }

        // ---------------- WeightedAverage ----------------

        // Near the bottom of the range the products went subnormal and their rounding errors were lost: 2 to 3 ulps off.
        public void WeightedAverage_NearTheBottomOfTheRange_StaysWithinAnUlp()
        {
            Check.Equal(4.4447436475308053E-308, WeightedAverage.Compute(new[] { 4.4447436475308053E-308, -9.9218603666966E-311 }, new[] { 1, 1e-300 }));
            var rng = new Random(2385);
            long worst = 0;
            for (int t = 0; t < 30000; t++)
            {
                int n = 2 + rng.Next(4), top = -1060 + rng.Next(110);
                var v = new double[n];
                var w = new double[n];
                for (int i = 0; i < n; i++)
                {
                    v[i] = (rng.NextDouble() * 2 - 1) * Math.Pow(2, Math.Max(-1074, top - rng.Next(40)));
                    w[i] = (1 + rng.NextDouble()) * Math.Pow(2, -rng.Next(rng.Next(1, 200)));
                }
                worst = Math.Max(worst, Ulps(WeightedAverage.Compute(v, w), ExactWeightedMean(v, w)));
            }
            Check.True(worst <= 1, $"worst {worst} ulps");   // was 3
        }

        // Σ w·v / Σ w, exactly and then correctly rounded.
        private static double ExactWeightedMean(double[] v, double[] w)
        {
            var vm = new BigInteger[v.Length]; var ve = new int[v.Length];
            var wm = new BigInteger[v.Length]; var we = new int[v.Length];
            int minV = int.MaxValue, minW = int.MaxValue;
            for (int i = 0; i < v.Length; i++)
            {
                Decompose(v[i], out vm[i], out ve[i]);
                Decompose(w[i], out wm[i], out we[i]);
                minV = Math.Min(minV, ve[i]);
                minW = Math.Min(minW, we[i]);
            }
            BigInteger num = 0, den = 0;
            for (int i = 0; i < v.Length; i++)
            {
                BigInteger wi = wm[i] << (we[i] - minW);
                num += (vm[i] << (ve[i] - minV)) * wi;
                den += wi;
            }
            return Exact(num, den, minV);
        }
    }
}
