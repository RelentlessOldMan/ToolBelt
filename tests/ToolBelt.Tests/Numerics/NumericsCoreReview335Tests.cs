using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using ToolBelt.Numerics;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Numerics
{
    // Regressions from review round 335 (numerics core, twenty-ninth pass): each test failed before its fix.
    public sealed class NumericsCoreReview335Tests
    {
        // ---------- WeightedAverage: deviations that cancel ----------

        // The quotient was taken from the rounded deviation sum, without its rounding errors: {−3e16, 3e16, −1} weighted
        // {1, 1, 3e-16} gave −2.2e-16, not −1.5e-16. And the rounding errors were summed plainly: beside a 1e291
        // cancellation the errors of r were lost, and the mean of {1.3e308, 1.26e308, −1.3e308, −1.26e308, 3.6e123} came
        // back as 3.6e123, five times too large.
        public void WeightedAverage_CancellingDeviations_AreRight()
        {
            Check.Equal(-1.4999999999999997E-16, WeightedAverage.Compute(new[] { -3e16, 3e16, -1 }, new[] { 1, 1, 3e-16 }));
            var five = new[] { 1.3053652968545886E+308, 1.2641973263082436E+308, -1.3053652968545798E+308, -1.2641973263082524E+308, 3.612831850381509E+123 };
            CheckWeighted(five, Ones(5), WeightedAverage.Compute(five, Ones(5)), 1, "five");
            var rng = new Random(3351);
            for (int trial = 0; trial < 4000; trial++)
            {
                double big = Math.Pow(2, rng.Next(0, 1020)) * (1 + rng.NextDouble());
                double[] v, w;
                if (trial % 2 == 0)
                {
                    // The C1 shape: two large values that cancel, and a small one with a tiny weight.
                    double small = (rng.NextDouble() - 0.5) * big * Math.Pow(2, -rng.Next(10, 60));
                    v = new[] { -big, big, small };
                    double t = Math.Pow(2, -rng.Next(20, 80)) * (1 + rng.NextDouble());
                    w = new[] { 1, 1, t };
                }
                else
                {
                    // Pairs that nearly cancel in equal weights, and a value far below them.
                    double a = big, b = big * (0.5 + rng.NextDouble()), wa = 0.5 + rng.NextDouble(), wb = 0.5 + rng.NextDouble();
                    double r = (rng.Next(2) == 0 ? 1 : -1) * big * Math.Pow(2, -rng.Next(20, 400));
                    v = new[] { a, b, -a * (1 + rng.Next(-60, 61) * Math.Pow(2, -52)), -b * (1 + rng.Next(-60, 61) * Math.Pow(2, -52)), r };
                    w = new[] { wa, wb, wa, wb, 0.25 + rng.NextDouble() };
                }
                string what = $"trial {trial}: [{Join(v)}] weighted [{Join(w)}]";
                CheckWeighted(v, w, WeightedAverage.Compute(v, w), 1, what);
            }
        }

        // ---------- Means.Arithmetic: a sum that cancels ----------

        // Summed plainly, values that cancel lost the mean: {1e300, 1, −1e300} gave 0, not 1/3, and the answer depended
        // on the order.
        public void Arithmetic_CancellingValues_AreRight()
        {
            Check.Equal(1.0 / 3, Means.Arithmetic(new[] { 1e300, 1, -1e300 }));
            Check.Equal(0.2, Means.Arithmetic(new[] { 1e308, -1e308, 1, 1e308, -1e308 }));
            var rng = new Random(3352);
            for (int trial = 0; trial < 4000; trial++)
            {
                int n = rng.Next(2, 9);
                var v = new List<double>();
                for (int i = 0; i < n; i++)
                {
                    double big = (rng.Next(2) == 0 ? 1 : -1) * Math.Pow(2, rng.Next(-1000, 1020)) * (1 + rng.NextDouble());
                    v.Add(big);
                    v.Add(-big * (1 + rng.Next(-8, 9) * Math.Pow(2, -52)));
                }
                for (int i = rng.Next(1, 4); i > 0; i--) v.Add((rng.NextDouble() - 0.5) * Math.Pow(2, rng.Next(-1070, 1020)));
                double[] arr = v.OrderBy(_ => rng.Next()).ToArray();
                // Two roundings (the compensated sum, then / n) can come to just over an ulp.
                CheckWeighted(arr, Ones(arr.Length), Means.Arithmetic(arr), 2, $"trial {trial}: [{Join(arr)}]");
            }
        }

        // ---------- Integration.Simpson: dx past the overflow fallback's reach ----------

        // The fallback multiplied dx by its tiny scale only at the end, so dx·(large samples) past 3e165 met 0·∞ and
        // {1e308, 1e308, 1e308, −5e307, −5e307} at dx = 1e300 gave NaN, not +∞. Graded against the exact composite rule.
        public void Simpson_HugeDx_IsRight()
        {
            Check.Equal(double.PositiveInfinity, Integration.Simpson(new[] { 1e308, 1e308, 1e308, -5e307, -5e307 }, 1e300));
            var rng = new Random(3353);
            int finite = 0;
            for (int trial = 0; trial < 3000; trial++)
            {
                int intervals = 2 * rng.Next(1, 6);
                var y = new double[intervals + 1];
                for (int i = 0; i <= intervals; i++)
                    y[i] = (rng.Next(4) == 0 ? -1 : 1) * Math.Pow(2, rng.Next(600, 1024)) * (1 + rng.NextDouble()) / 2;
                double dx = Math.Pow(2, rng.Next(-700, 1000)) * (1 + rng.NextDouble());
                // Exactly: dx/3 · (y0 + 4y1 + 2y2 + … + yn), in units of 2^-2148.
                BigInteger s = BigInteger.Zero;
                for (int i = 0; i <= intervals; i++) s += Exact(y[i]) * (i == 0 || i == intervals ? 1 : i % 2 == 1 ? 4 : 2);
                BigInteger exact3 = s * Exact(dx); // 3 × the integral
                double got = Integration.Simpson(y, dx);
                string what = $"trial {trial}: dx {dx:R}, [{Join(y)}]: {got:R}";
                BigInteger max3 = Exact(double.MaxValue) * 3 << 1074;
                if (BigInteger.Abs(exact3) > max3 + (max3 >> 40)) { Check.True(double.IsInfinity(got) && Math.Sign(got) == exact3.Sign, what); continue; }
                if (BigInteger.Abs(exact3) > max3 - (max3 >> 40)) continue; // at the edge of the range either is fair
                Check.True(!double.IsNaN(got) && !double.IsInfinity(got), what);
                finite++;
                BigInteger diff = BigInteger.Abs((Exact(got) * 3 << 1074) - exact3);
                Check.True(diff <= (BigInteger.Abs(exact3) >> 43) + (BigInteger.One << 1080), what);
            }
            Check.True(finite > 500, $"finite {finite}");
        }

        // ---------- Polynomial.Fit: coefficients in x that cancel ----------

        // Each coefficient in x was right to an ulp, but at x = 1e8 + 0..10, degree 3, terms near 1e22 cancel to y in
        // [−1, 1], and the fit missed its own least-squares values at the data by about 3e6 without a word. Graded
        // against the same fit to centred x, which is well conditioned: either refused, or within 1e-6 of y's scale.
        public void Fit_CancellingCoefficients_FitOrRefuse()
        {
            var xs = Enumerable.Range(0, 11).Select(k => 1e8 + k).ToArray();
            var ys = Enumerable.Range(0, 11).Select(k => Math.Sin(k)).ToArray();
            var e = Check.Throws<InvalidOperationException>(() => Polynomial.Fit(xs, ys, 3));
            Check.True(e.Message.Contains("centre x"), e.Message);
            // The bound is 10^-6 of y's scale: degree 2 at x = 221683.78 + 0..10 misses by about 1.5e-7, and fits.
            var x2 = Enumerable.Range(0, 11).Select(k => 221683.78200531006 + k).ToArray();
            var u2 = x2.Select(v => v - 221683.78200531006).ToArray();
            var fit2 = Polynomial.Fit(x2, ys, 2);
            var centred2 = Polynomial.Fit(u2, ys, 2);
            double miss2 = Enumerable.Range(0, 11).Max(k => Math.Abs(fit2.Evaluate(x2[k]) - centred2.Evaluate(u2[k])));
            Check.True(miss2 > 1e-8 && miss2 <= 1e-6, "missed by " + miss2.ToString("R", CultureInfo.InvariantCulture));
            var rng = new Random(3354);
            int fitted = 0, refused = 0;
            for (int trial = 0; trial < 1500; trial++)
            {
                int degree = rng.Next(1, 5), n = degree + 1 + rng.Next(0, 10);
                double x0 = (rng.Next(2) == 0 ? 1 : -1) * Math.Pow(10, rng.Next(0, 12) * rng.NextDouble());
                var x = Enumerable.Range(0, n).Select(k => x0 + k).ToArray();
                var u = x.Select(v => v - x0).ToArray(); // exact: x0 + k and back
                var y = Enumerable.Range(0, n).Select(k => Math.Sin(k + trial)).ToArray();
                var centred = Polynomial.Fit(u, y, degree);
                Polynomial p;
                try { p = Polynomial.Fit(x, y, degree); }
                catch (InvalidOperationException) { refused++; continue; }
                fitted++;
                double miss = Enumerable.Range(0, n).Max(k => Math.Abs(p.Evaluate(x[k]) - centred.Evaluate(u[k])));
                Check.True(miss <= 1.01e-6, $"trial {trial}: x0 {x0:R}, degree {degree}, n {n}: missed by {miss:R}");
            }
            Check.True(fitted > 500 && refused > 100, $"fitted {fitted}, refused {refused}");
        }

        // ---------- AkimaSpline: small values beside a huge one ----------

        // y was scaled down by the largest value, which flushed the small ones: {1e-300 .. 5e-300, 1e308} gave 0 at 0.5
        // and a slope of 0, not 1.5e-300 and 1e-300. Graded on a line s·x whose segments are far enough from the huge
        // last value that Akima's slopes see only the line.
        public void Akima_SmallBesideHuge_KeepsTheSmall()
        {
            var ak = new AkimaSpline(new double[] { 0, 1, 2, 3, 4, 5 }, new[] { 1e-300, 2e-300, 3e-300, 4e-300, 5e-300, 1e308 });
            Rel(1.5e-300, ak.Interpolate(0.5), 1e-14, "Interpolate(0.5)");
            Rel(1e-300, ak.Slopes[0], 1e-14, "Slopes[0]");
            Rel(1e-300, ak.Derivative(0.5), 1e-14, "Derivative(0.5)");
            var rng = new Random(3355);
            for (int trial = 0; trial < 2000; trial++)
            {
                int n = 8;
                // Exact data: s has a short mantissa and h is a power of two, so y = s·(k + 1) and the slope s/h are exact.
                double s = Math.Pow(2, rng.Next(-1000, -100)) * (1 + rng.Next(1024) / 1024.0), h = Math.Pow(2, rng.Next(-20, 20));
                double slope = s / h;
                var x = Enumerable.Range(0, n).Select(k => k * h).ToArray();
                var y = Enumerable.Range(0, n).Select(k => s * (k + 1)).ToArray();
                y[n - 1] = (rng.Next(2) == 0 ? 1 : -1) * Math.Pow(2, rng.Next(900, 1023)) * (1 + rng.NextDouble());
                var spline = new AkimaSpline(x, y, rng.Next(2) == 0);
                string what = $"trial {trial}: s {s:R}, h {h:R}, last {y[n - 1]:R}";
                for (int i = 0; i <= n - 4; i++) Rel(slope, spline.Slopes[i], 1e-12, what + $" Slopes[{i}]");
                for (int k = 0; k < 10; k++)
                {
                    double at = rng.NextDouble() * (n - 4) * h;
                    Rel(slope * at + s, spline.Interpolate(at), 1e-12, what + $" at {at:R}");
                    Rel(slope, spline.Derivative(at), 1e-12, what + $" slope at {at:R}");
                }
            }
        }

        // ---------- ExponentialMovingAverage: one step, rounded once ----------

        // v + α(s − v) rounded each operation: α = 0.5, 1 then −(1 − 2^-53) gave 0, not 2^-54. Each step is graded against
        // the exact step from the previous value, to an ulp.
        public void Ema_Step_IsRoundedOnce()
        {
            var ema = new ExponentialMovingAverage(0.5);
            ema.Add(1.0);
            Check.Equal(Math.Pow(2, -54), ema.Add(-(1 - Math.Pow(2, -53))));
            // At the edge of the unscaled step: from 2^996 to −2^996 the difference is 2^997, whose split overflows.
            var edge = new ExponentialMovingAverage(0.375);
            edge.Add(Math.Pow(2, 996));
            Check.Equal(Math.Pow(2, 994), edge.Add(-Math.Pow(2, 996)));
            var rng = new Random(3356);
            for (int trial = 0; trial < 300; trial++)
            {
                double alpha = rng.Next(3) == 0 ? Math.Pow(2, -rng.Next(1, 40)) : Math.Max(rng.NextDouble(), 1e-6);
                var e = new ExponentialMovingAverage(alpha);
                int scale = rng.Next(-1000, 1020);
                double v = e.Add(Sample(rng, scale));
                for (int step = 0; step < 40; step++)
                {
                    // Samples near the running value, so the step cancels, or near the top of the range.
                    double s = rng.Next(3) == 0 ? Sample(rng, scale) : v * (1 + rng.Next(-4, 5) * Math.Pow(2, -53)) + (rng.Next(2) == 0 ? 0 : Math.Pow(2, scale - 60));
                    if (double.IsInfinity(s)) s = double.MaxValue;
                    double got = e.Add(s);
                    BigInteger exact = (Exact(v) << 1074) + Exact(alpha) * (Exact(s) - Exact(v)); // units of 2^-2148
                    double a = Math.Abs(got);
                    double ulp = Math.Max(BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(a) + 1) - a, double.Epsilon);
                    Check.True(BigInteger.Abs((Exact(got) << 1074) - exact) <= Exact(ulp) << 1074,
                        $"alpha {alpha:R}, from {v:R} with {s:R}: {got:R}");
                    v = got;
                }
            }
        }

        private static double Sample(Random rng, int scale) => (rng.Next(2) == 0 ? 1 : -1) * Math.Pow(2, scale) * (1 + rng.NextDouble());

        // ---------- Integration.AdaptiveSimpson: the oddness check ----------

        // The fallback's oddness check ran on the scaled samples, so a part too small for the scaling passed as odd and
        // the integral came back 0 (5e305·x(64 − x²) + a 1e-200 step over ±8, and x³ + 1e-200 over ±1e100); the mirror
        // a + b − x overflowed for [2^1023, 1.5·2^1023] and called f(∞); and the mirror calls were not charged to
        // maxEvaluations (x³ over ±1e100 with 100 called f 130 times).
        public void AdaptiveSimpson_OddnessCheck_IsUnscaledAndCharged()
        {
            Check.Throws<InvalidOperationException>(() => Integration.AdaptiveSimpson(x => 5e305 * x * (64 - x * x) + (x > 7 ? 1e-200 : 0), -8, 8));
            Check.Throws<InvalidOperationException>(() => Integration.AdaptiveSimpson(x => x * x * x + 1e-200, -1e100, 1e100));
            Check.Equal(0.0, Integration.AdaptiveSimpson(x => 5e305 * x * (64 - x * x), -8, 8));
            // Odd at a, b and the middle, but not at x = 4, where only a 1e-300 step is left: checked scaled, that passed.
            Check.Throws<InvalidOperationException>(() => Integration.AdaptiveSimpson(
                x => (Math.Abs(x) > 2 && Math.Abs(x) < 6 ? 0 : 5e305 * x * (64 - x * x)) + (x > 3 && x < 5 ? 1e-300 : 0), -8, 8));
            double a = Math.Pow(2, 1023), b = 1.5 * Math.Pow(2, 1023), m = 1.25 * Math.Pow(2, 1023);
            Check.Equal(0.0, Integration.AdaptiveSimpson(x =>
            {
                Check.True(x >= a && x <= b, "sampled outside [a, b]: " + x.ToString("R", CultureInfo.InvariantCulture));
                return (x - m) * 1e-10;
            }, a, b));
            var fs = new Func<double, double>[] { x => x * x * x, x => x * 1e300, x => Math.Sin(x) * 1e308, x => x * x * x + 1e-200 };
            foreach (int budget in Enumerable.Range(3, 58).Concat(new[] { 100, 129, 1000, 5000 }))
                for (int i = 0; i < fs.Length; i++)
                {
                    int calls = 0;
                    var f = fs[i];
                    try { Integration.AdaptiveSimpson(x => { calls++; return f(x); }, -1e100, 1e100, 1e-10, budget); }
                    catch (InvalidOperationException) { }
                    Check.True(calls <= budget, $"f{i} with {budget}: {calls} calls");
                }
        }

        private static double[] Ones(int n) => Enumerable.Repeat(1.0, n).ToArray();

        private static string Join(double[] v) => string.Join(", ", v.Select(x => x.ToString("R", CultureInfo.InvariantCulture)));

        private static void Rel(double want, double got, double tol, string what)
            => Check.True(Math.Abs(got - want) <= tol * Math.Abs(want), $"{what}: {got.ToString("R", CultureInfo.InvariantCulture)}, want {want.ToString("R", CultureInfo.InvariantCulture)}");

        // |got − Σwv/Σw| ≤ ulps·ulp(got), worked exactly.
        private static void CheckWeighted(double[] v, double[] w, double got, double ulps, string what)
        {
            Check.True(!double.IsNaN(got) && !double.IsInfinity(got), what + ": " + got);
            BigInteger num = BigInteger.Zero, den = BigInteger.Zero;
            for (int i = 0; i < v.Length; i++) { num += Exact(v[i]) * Exact(w[i]); den += Exact(w[i]); }
            double a = Math.Abs(got);
            double ulp = Math.Max(BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(a) + 1) - a, double.Epsilon);
            BigInteger lhs = BigInteger.Abs(Exact(got) * den - num) * 2, rhs = Exact(ulp) * den * (int)(2 * ulps);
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
