using System;
using System.Numerics;
using ToolBelt.Numerics;
using Vector2 = ToolBelt.Numerics.Vector2;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Numerics
{
    /// <summary>
    /// Review round 236 (Numerics core, sixteenth pass): WeightedAverage's compensation dropped near the top of the range,
    /// LookupTable's subnormal spans and halved y values, and Vector2's ∞ − ∞.
    /// </summary>
    public sealed class NumericsCoreReview236Tests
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

        // num/den·2^e for a positive den, to within an ulp, for a normal result.
        private static double Ratio(BigInteger num, BigInteger den, int e)
        {
            if (num.IsZero) return 0;
            int k = 0;
            while (BigInteger.Abs((num << k) / den) < (BigInteger.One << 80)) k += 16;
            double q = (double)((num << k) / den);
            int shift = e - k;
            for (; shift > 1000; shift -= 1000) q *= Math.Pow(2, 1000);
            for (; shift < -1000; shift += 1000) q *= Math.Pow(2, -1000);
            return q * Math.Pow(2, shift);
        }

        // Σ w·v / Σ w, exactly and then rounded (to within an ulp).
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
            return Ratio(num, den, minV);
        }

        // Near the top of the range the quotient's correction was skipped (its split overflows), and with it the errors
        // carried for the deviations and the weight sum: 13 ulps off here, and right once the data was scaled down.
        public void WeightedAverage_NearOverflow_KeepsItsCompensation()
        {
            double got = WeightedAverage.Compute(new[] { 6.7210408242983E+307, -8.859695075945785E+307 }, new[] { 1, 1.0000000000000016 });
            Check.Equal(-1.0693271258237489E+307, got);   // was -1.0693271258237472E+307

            var rng = new Random(2361);
            long worst = 0;
            for (int t = 0; t < 20000; t++)
            {
                int n = 2 + rng.Next(5);
                var v = new double[n];
                var w = new double[n];
                for (int i = 0; i < n; i++)
                {
                    v[i] = (rng.Next(2) == 0 ? -1 : 1) * (1 + rng.NextDouble()) * Math.Pow(2, 1018 + rng.Next(5));
                    w[i] = 1 + rng.Next(1 << 20) * Math.Pow(2, -52);
                }
                double mean = WeightedAverage.Compute(v, w);
                if (double.IsInfinity(mean) || Math.Abs(mean) < 1e300) continue;
                worst = Math.Max(worst, Ulps(mean, ExactWeightedMean(v, w)));
            }
            Check.True(worst <= 2, $"worst {worst} ulps");   // was up to hundreds
        }

        // An x span that overflowed halved the y values too, rounding odd subnormals: {3ε, 7ε} over ±1e308 gave 7ε at
        // three quarters of the way, for 6ε.
        public void LookupTable_OverflowingXSpan_KeepsSubnormalY()
        {
            Check.Equal(6 * Eps, new LookupTable(new[] { -1e308, 1e308 }, new[] { 3 * Eps, 7 * Eps }).Interpolate(5e307));
            var rng = new Random(2362);
            for (int t = 0; t < 2000; t++)
            {
                int a = 2 * rng.Next(1000) + 1, m = 1 + rng.Next(1000);
                double x1 = (1 + rng.NextDouble()) * 8e307, x0 = -x1;   // halfway to x1 is three quarters of the way
                var table = new LookupTable(new[] { x0, x1 }, new[] { a * Eps, (a + 4 * m) * Eps });
                Check.Equal((a + 3 * m) * Eps, table.Interpolate(0.5 * x1));
            }
        }

        // Dividing first overflowed dv/dx over a subnormal span: the line y = x through 0 and 5e-324, extrapolated to 1,
        // gave ∞.
        public void LookupTable_SubnormalSpan_ExtrapolatesFinitely()
        {
            Check.Equal(1.0, new LookupTable(new[] { 0, Eps }, new[] { 0, Eps }, Extrapolation.Linear).Interpolate(1));
            Check.Equal(-1.0, new LookupTable(new[] { 1e9 * Eps, 2e9 * Eps }, new[] { 2e9 * Eps, 4e9 * Eps }, Extrapolation.Linear).Interpolate(-0.5));   // was −∞
            var rng = new Random(2363);
            double worst = 0;
            for (int t = 0; t < 5000; t++)
            {
                double span = (1 + rng.Next(1 << 20)) * Eps, slope = Math.Pow(2, rng.Next(0, 21));   // exact rises
                var table = new LookupTable(new[] { 0, span }, new[] { 0, span * slope }, Extrapolation.Linear);
                double x = (1 + rng.NextDouble()) * Math.Pow(10, rng.Next(-300, 280));
                double got = table.Interpolate(x), want = x * slope;
                worst = Math.Max(worst, Math.Abs(got - want) / want);
            }
            Check.True(worst <= 1e-15, $"worst relative error {worst:R}");   // was ∞
        }

        // Products that overflow to opposite infinities gave ∞ − ∞ = NaN where the exact result is finite.
        public void Vector2_OverflowingProducts_DoNotGiveNaN()
        {
            Check.Equal(0.0, new Vector2(1e200, 1e200).Dot(new Vector2(1e200, -1e200)));   // was NaN
            Check.Equal(0.0, new Vector2(1e200, 1e200).Cross(new Vector2(1e200, 1e200)));   // was NaN
            var rng = new Random(2364);
            for (int t = 0; t < 5000; t++)
            {
                double a = (1 + rng.NextDouble()) * Math.Pow(2, 600 + rng.Next(400)), b = (1 + rng.NextDouble()) * Math.Pow(2, 600 + rng.Next(400));
                double c = a * (1 + rng.Next(-8, 9) * Math.Pow(2, -52)), d = b;
                var u = new Vector2(a, b);
                CheckDot(a, -d, b, c, u.Dot(new Vector2(-d, c)));
                CheckDot(a, a, -b, c, u.Cross(new Vector2(c, a)));
            }
            Check.True(double.IsNaN(new Vector2(double.NaN, 1).Dot(new Vector2(1, 1))), "NaN stays NaN");
        }

        // x·y + z·w, exactly and rounded, against a result.
        private static void CheckDot(double x, double y, double z, double w, double got)
        {
            Decompose(x, out BigInteger xm, out int xe);
            Decompose(y, out BigInteger ym, out int ye);
            Decompose(z, out BigInteger zm, out int ze);
            Decompose(w, out BigInteger wm, out int we);
            int min = Math.Min(xe + ye, ze + we);
            BigInteger exact = ((xm * ym) << (xe + ye - min)) + ((zm * wm) << (ze + we - min));
            double want = Ratio(exact, 1, min);
            if (double.IsInfinity(want) || Math.Abs(want) > double.MaxValue) { Check.True(double.IsInfinity(got), $"want ∞, got {got:R} for {x:R}·{y:R} + {z:R}·{w:R}"); return; }
            Check.True(!double.IsNaN(got), "NaN");
            Check.True(want == 0 ? got == 0 : Ulps(got, want) <= 2, $"got {got:R}, want {want:R}");
        }
    }
}
