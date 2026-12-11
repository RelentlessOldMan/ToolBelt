using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using ToolBelt.Numerics;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Numerics
{
    // Regressions from review round 334 (numerics core, twenty-eighth pass): each test failed before its fix.
    public sealed class NumericsCoreReview334Tests
    {
        // ---------- Polynomial.Fit: rounding noise past the double range ----------

        // Round 333 refused any coefficient in x past the double range, but at tiny x the rounding noise of a coefficient
        // whose true value is 0 lands there: {0, 1, 2, 3} at x = k·1e-200, degree 2, is exactly 1e200·x, and was refused.
        // Graded over integer polynomials at x = k·2^s whose higher coefficients in x would be past the range, so their
        // true values are 0.
        public void Fit_NoisePastRange_IsDropped()
        {
            var p = Polynomial.Fit(new[] { 0, 1e-200, 2e-200, 3e-200 }, new double[] { 0, 1, 2, 3 }, 2);
            Check.True(p.Coefficients.All(c => Math.Abs(c) <= double.MaxValue), "finite");
            Check.True(Math.Abs(p.Coefficients[1] / 1e200 - 1) < 1e-12, "slope " + p.Coefficients[1].ToString("R", CultureInfo.InvariantCulture));
            Check.True(p.Coefficients.Count < 3 || p.Coefficients[2] == 0, "noise past the range is returned as 0");
            var rng = new Random(3341);
            int graded = 0, dropped = 0;
            for (int trial = 0; trial < 4000; trial++)
            {
                int degree = rng.Next(1, 5), n = degree + 1 + rng.Next(0, 4), s = rng.Next(-1070, -300), t = rng.Next(-300, 300);
                var a = new double[degree + 1];
                bool any = false;
                for (int j = 0; j <= degree; j++)
                {
                    int e = t - j * s; // the coefficient of x^j is a_j·2^e
                    if (e > -1000 && e < 1000) { a[j] = rng.Next(-3, 4); any |= a[j] != 0; }
                    else dropped++;
                }
                if (!any) a[0] = 1;
                double[] xs = new double[n], ys = new double[n];
                for (int i = 0; i < n; i++)
                {
                    xs[i] = (i - (n - 1) / 2) * Math.Pow(2, s);
                    double k = i - (n - 1) / 2, sum = 0, kp = 1;
                    for (int j = 0; j <= degree; j++) { sum += a[j] * kp; kp *= k; }
                    ys[i] = sum * Math.Pow(2, t); // exact: small integers times a power of two
                }
                double yMax = ys.Max(Math.Abs);
                string what = $"trial {trial}: degree {degree}, x = k·2^{s}, y = 2^{t}·[{string.Join(", ", a)}]";
                Polynomial fit;
                try { fit = Polynomial.Fit(xs, ys, degree); }
                catch (InvalidOperationException ex) { throw new CheckFailedException(what + ": " + ex.Message); }
                Check.True(fit.Coefficients.All(c => Math.Abs(c) <= double.MaxValue), what + ": not finite");
                for (int i = 0; i < n; i++)
                    Check.True(Math.Abs(fit.Evaluate(xs[i]) - ys[i]) <= 1e-9 * yMax, $"{what}: at {i}, {fit}");
                graded++;
            }
            Check.True(graded == 4000 && dropped > 2000, $"graded {graded}, dropped {dropped}");
            // Past the range in earnest it is still refused, as a coefficient too large.
            var ex2 = Check.Throws<InvalidOperationException>(() => Polynomial.Fit(new double[] { 0, 0.5 }, new[] { 0, 1.5e308 }, 1));
            Check.True(ex2.Message.Contains("too large"), ex2.Message);
        }

        // ---------- Integration: Simpson's overflow fallback, AdaptiveSimpson's noise check ----------

        // Simpson's fallback scaled every sample by 2^-550 (round 333's Trapezoid flaw, in its own copy):
        // [0, 1e308, 0, 1e308, 0, −1e308, 0, −1e308, 1e-200, 1e-200, 1e-200] over 1 gave 0, not 2e-200. Graded over a
        // block of pieces that overflow and cancel exactly, before or after small samples, against the small part alone.
        public void Simpson_OverflowFallback_KeepsSmallPieces()
        {
            Check.Equal(2e-200, Integration.Simpson(new[] { 0, 1e308, 0, 1e308, 0, -1e308, 0, -1e308, 1e-200, 1e-200, 1e-200 }, 1));
            // Large pieces that do not cancel, with small ones added back (over 3, so each piece is its weighted sum):
            // 2^1024 − 1.5·2^1023 + 2·2^969 is 2^1022 + 2^970, and 2^1024 is past the range until the two small pieces of
            // −0.75·2^970 are added, then MaxValue.
            double p = Math.Pow(2, 1022);
            Check.Equal(p + Math.Pow(2, 970), Integration.Simpson(new[] { 0, p, 0, -0.75 * p, 0, Math.Pow(2, 967), 0, Math.Pow(2, 967), 0 }, 3));
            Check.Equal(double.MaxValue, Integration.Simpson(new[] { 0, p, 0, -0.75 * Math.Pow(2, 968), 0, -0.75 * Math.Pow(2, 968), 0 }, 3));
            var rng = new Random(3342);
            for (int trial = 0; trial < 3000; trial++)
            {
                double h = (1 + rng.Next(8) / 8.0) * Math.Pow(2, 1023), dx = Math.Pow(2, rng.Next(0, 4));
                double[] block = { 0, h, 0, h, 0, -h, 0, -h, 0 }; // its running sum passes 2^1024
                bool after = rng.Next(2) == 0;
                // After the block: 2 to 8 intervals, so a trailing odd one stays clear of it. Before it: an even count
                // ending at the block's first 0.
                int m = after ? rng.Next(2, 9) : 2 * rng.Next(1, 5);
                var small = new double[m + 1];
                for (int i = 0; i <= m; i++) small[i] = (rng.Next(2) == 0 ? 1 : -1) * rng.Next(1, 64) * Math.Pow(2, rng.Next(-1000, 900));
                if (after) small[0] = 0; else small[m] = 0;
                double[] ys = after ? block.Concat(small.Skip(1)).ToArray() : small.Concat(block.Skip(1)).ToArray();
                double want = Integration.Simpson(small, dx);
                Check.Equal(want, Integration.Simpson(ys, dx), $"trial {trial}: h {h:R}, dx {dx}, [{string.Join(", ", ys.Select(v => v.ToString("R", CultureInfo.InvariantCulture)))}]");
            }
        }

        // When pieces past the double range cancel to within their own rounding, the fallback promised an exception but
        // gave one only if the noise scaled back past the range: 5e305·x(64 − x²) over ±8, exactly odd in doubles, gave
        // 7.98e292, and with a tail t·(x − 8) on [8, 24] after it, −7.98e292 or (t = 1e-200, samples lost to the scaling)
        // 0, not 128·t; x·1e298 + 1e288 over ±1e10, its constant absorbed, gave 0. An f exactly odd about the middle at
        // every sample now gives its integral, 0; anything else within that noise is refused.
        public void AdaptiveSimpson_CancellingPastRange_IsRefused()
        {
            Func<double, double> odd = x => 5e305 * (x * (64 - x * x));
            Check.Equal(0.0, Integration.AdaptiveSimpson(odd, -8, 8));
            Check.Throws<InvalidOperationException>(() => Integration.AdaptiveSimpson(x => x * 1e298 + 1e288, -1e10, 1e10));
            foreach (double t in new[] { 1, 1e-150, 1e-200, 1e-300 })
                Check.Throws<InvalidOperationException>(() => Integration.AdaptiveSimpson(x => x <= 8 ? odd(x) : t * (x - 8), -8, 24), "tail " + t);
            foreach (double t in new[] { 1e-200, 1e-300 })
                Check.Throws<InvalidOperationException>(() => Integration.AdaptiveSimpson(
                    x => x <= 8 ? Math.Pow(2, 1018) * x * (8 - Math.Abs(x)) : t * (x - 8), -8, 24), "quadratic, tail " + t);
            // Past the range in earnest, or cancelling into it by far more than the rounding, it still integrates.
            Check.Equal(double.PositiveInfinity, Integration.AdaptiveSimpson(x => 1.5e308, 0, 2));
            double got = Integration.AdaptiveSimpson(x => x < 1 ? 1.5e308 : -1e308, 0, 2);
            Check.True(Math.Abs(got - 0.5e308) <= 1e-6 * 0.5e308, "into range: " + got.ToString("R", CultureInfo.InvariantCulture));
        }

        // ---------- Means.Arithmetic and WeightedAverage when large values nearly cancel ----------

        // Means.Arithmetic's overflow fallback summed x/n, rounding every term: {1e308, 1e308, −7e307, −1.3e308} gave 0,
        // not −2.49e291. WeightedAverage skipped its correction when the deviations' sum cancelled to 0, so {1e308,
        // 1e308, −7e307, −1.3e308, 1} weighted 1 gave 1, not −2e291. Graded against the exact mean over random values
        // whose sum overflows and then nearly cancels.
        public void Means_NearlyCancellingPastRange_AreExact()
        {
            double[] five = { 1e308, 1e308, -7e307, -1.3e308, 1 };
            double[] four = five.Take(4).ToArray();
            CheckMean(five, Means.Arithmetic(five), 0.5, "Arithmetic five");
            CheckMean(four, Means.Arithmetic(four), 0.5, "Arithmetic four");
            CheckMean(five, WeightedAverage.Compute(five, Ones(5)), 1, "Weighted five");
            CheckMean(four, WeightedAverage.Compute(four, Ones(4)), 1, "Weighted four");
            // Rounded once: this mean is 2^-15 of an ulp above the tie between 2^1009 and its successor, below the
            // quotient's 66 bits, so only the remainder tells it rounds up.
            var tie = new double[16385];
            tie[0] = tie[1] = Math.Pow(2, 1023);
            tie[2] = -Math.Pow(2, 1023);
            tie[3] = Math.Pow(2, 1009) + Math.Pow(2, 970) + Math.Pow(2, 957);
            Check.Equal(Math.Pow(2, 1009) * (1 + Math.Pow(2, -52)), Means.Arithmetic(tie));
            var rng = new Random(3343);
            for (int trial = 0; trial < 4000; trial++)
            {
                double a = (2 + rng.NextDouble()) * Math.Pow(2, 1022), b = (2 + rng.NextDouble()) * Math.Pow(2, 1022);
                var vs = new List<double> { a, b, -a * (1 + rng.Next(-40, 41) * Math.Pow(2, -52 + rng.Next(0, 30))), -b * (1 + rng.Next(-40, 41) * Math.Pow(2, -52)) };
                for (int k = rng.Next(0, 4); k > 0; k--) vs.Add((rng.NextDouble() - 0.5) * Math.Pow(2, rng.Next(-1074, 1000)));
                double[] arr = vs.ToArray();
                string what = $"trial {trial}: [{string.Join(", ", arr.Select(v => v.ToString("R", CultureInfo.InvariantCulture)))}]";
                CheckMean(arr, Means.Arithmetic(arr), 0.5, "Arithmetic " + what);
                CheckMean(arr, WeightedAverage.Compute(arr, Ones(arr.Length)), 1, "Weighted " + what);
            }
        }

        private static double[] Ones(int n) => Enumerable.Repeat(1.0, n).ToArray();

        // |got − Σv/n| ≤ ulps·ulp(got), worked exactly in units of 2^-1074.
        private static void CheckMean(double[] v, double got, double ulps, string what)
        {
            Check.True(!double.IsNaN(got) && !double.IsInfinity(got), what + ": " + got);
            BigInteger sum = BigInteger.Zero;
            foreach (double x in v) sum += Exact(x);
            double a = Math.Abs(got);
            double ulp = Math.Max(BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(a) + 1) - a, double.Epsilon);
            BigInteger lhs = BigInteger.Abs(Exact(got) * v.Length - sum) * 2, rhs = Exact(ulp) * v.Length * (int)(2 * ulps);
            Check.True(lhs <= rhs, $"{what}: {got.ToString("R", CultureInfo.InvariantCulture)}");
        }

        // x exactly, in units of 2^-1074.
        private static BigInteger Exact(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int be = (int)((bits >> 52) & 0x7FF);
            long m = bits & 0xFFFFFFFFFFFFFL;
            if (be == 0) be = 1; else m |= 1L << 52;
            BigInteger r = (BigInteger)m << (be - 1);
            return bits < 0 ? -r : r;
        }
    }
}
