using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Numerics;
using ToolBelt.Numerics;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Numerics
{
    // Regressions from review round 337 (numerics core, thirty-first pass): each test failed before its fix.
    public sealed class NumericsCoreReview337Tests
    {
        // ---------- Means.Arithmetic: near a rounding tie ----------

        // The compensated sum's error accumulator rounds by up to n²ε²/2 of Σ|x|, but the quotient's doubt allowed only
        // 4ε²: a mean within that of a tie came out an ulp off, and depended on the order of the values.
        public void Arithmetic_NearTies_AreCorrectlyRounded()
        {
            var tie = new[] { 9007199254740992, 0.9999999999999745, 0.9999999999998417, 0.9999999999999429, 0.9999999999999105, 0.9999999999997418,
                0.9999999999996849, 0.999999999999942, 0.9999999999999003, 0.9999999999997444, 0.9999999999996143, 0.9999999999996574,
                0.9999999999998821, 0.9999999999997076, 0.9999999999996831, 0.9999999999997151, 0.9999999999999851, 0.9999999999998741,
                0.9999999999997178, 0.9999999999996894, 0.9999999999997893, 0.9999999999998266, 0.9999999999999776, 0.9999999999999629,
                0.9999999999995584, 0.9999999999998892, 0.9999999999996898, 667199944795632.4, 0.031250000005097256 };
            Check.Equal(333599972397815.5, Means.Arithmetic(tie));
            Check.Equal(333599972397815.5, Means.Arithmetic(Enumerable.Reverse(tie).ToArray()));
            var rng = new Random(5);
            const int n = 100000;
            for (int trial = 0; trial < 20; trial++)
            {
                var v = new double[n];
                v[0] = Math.Pow(2, 40);
                v[n - 1] = -v[0];
                for (int i = 1; i < n - 1; i++) v[i] = 0.0625 + 0.375 * Math.Pow(2, -12) + rng.NextDouble() * Math.Pow(2, -40);
                BigInteger sum = BigInteger.Zero;
                foreach (double x in v) sum += Exact(x);
                double got = Means.Arithmetic(v);
                CheckRounded(sum, n, 0, got, $"trial {trial}: {got:R}");
                Array.Sort(v);
                Check.Equal(got, Means.Arithmetic(v), $"trial {trial} sorted");
            }
        }

        // ---------- LinearAlgebra.Multiply: an overflowing product ----------

        // Each overflowed entry was summed again as BigIntegers: a 600 × 600 product of 1e300s took 25 s, against 0.4 s
        // for ones (60 times; 120 with an exponent spread). A sum past the range for certain is now ±∞ at once, and the
        // rest are summed in a fixed-point accumulator; sums of 1e308s that overflow and cancel back to 5e307 take that, and
        // the certain overflows must take well under half as long.
        public void Multiply_Overflowing_IsNotSlow()
        {
            const int n = 200;
            var ones = new double[n, n];
            var big = new double[n, n];
            var spreadA = new double[n, n];
            var spreadB = new double[n, n];
            var alternating = new double[n, n];
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                {
                    ones[i, j] = 1;
                    big[i, j] = 1e300;
                    spreadA[i, j] = j % 2 == 0 ? 1e300 : 5e-324;
                    spreadB[i, j] = i % 2 == 0 ? 1e300 : 5e-324;
                    alternating[i, j] = i < n / 2 ? 1e8 : i < n - 1 ? -1e8 : -0.5e8;
                }
            double plain = Fastest(() => LinearAlgebra.Multiply(ones, ones));
            double overflowing = Fastest(() => Check.Equal(double.PositiveInfinity, LinearAlgebra.Multiply(big, big)[3, 7]));
            double spread = Fastest(() => Check.Equal(double.PositiveInfinity, LinearAlgebra.Multiply(spreadA, spreadB)[5, 2]));
            double cancelling = Fastest(() => Check.Equal(5e307, LinearAlgebra.Multiply(big, alternating)[3, 7]));
            Check.True(overflowing < 20 * plain + 50 && spread < 20 * plain + 50, $"plain {plain} ms, overflowing {overflowing} ms, spread {spread} ms");
            Check.True(overflowing < cancelling / 2, $"overflowing {overflowing} ms, cancelling {cancelling} ms");
            // Sums that overflow on the way but cancel to finite, terms from 2^-2148 to past MaxValue, against the exact sum.
            var rng = new Random(3371);
            int checkedSums = 0;
            for (int trial = 0; trial < 3000; trial++)
            {
                int k = rng.Next(3, 40);
                var row = new double[1, k];
                var column = new double[k];
                double sign = rng.Next(2) == 0 ? -1 : 1;
                row[0, 0] = sign * double.MaxValue * (0.55 + 0.45 * rng.NextDouble());
                row[0, 1] = sign * double.MaxValue * (0.55 + 0.45 * rng.NextDouble());
                row[0, 2] = -sign * double.MaxValue * (0.3 + 0.7 * rng.NextDouble());
                column[0] = column[1] = column[2] = 1;
                for (int j = 3; j < k; j++)
                {
                    int e = rng.Next(-1074, 1000);
                    row[0, j] = (rng.Next(2) == 0 ? -1 : 1) * Math.Pow(2, e) * (1 + rng.NextDouble());
                    column[j] = (rng.Next(2) == 0 ? -1 : 1) * Math.Pow(2, rng.Next(-1074, Math.Min(1000, 1020 - e))) * (1 + rng.NextDouble());
                }
                BigInteger exact = BigInteger.Zero;
                for (int j = 0; j < k; j++) exact += Exact(row[0, j]) * Exact(column[j]); // units of 2^-2148
                if (BigInteger.Abs(exact) >= Exact(double.MaxValue) << 1074) continue;
                double got = LinearAlgebra.Multiply(row, column)[0];
                checkedSums++;
                CheckRounded(exact, 1, 1074, got, $"trial {trial}: [{Join(Enumerable.Range(0, k).Select(j => row[0, j]))}]·[{Join(column)}]: {got:R}");
                var matrix = new double[k, 1];
                for (int j = 0; j < k; j++) matrix[j, 0] = column[j];
                Check.Equal(got, LinearAlgebra.Multiply(row, matrix)[0, 0], $"trial {trial} matrix");
            }
            Check.True(checkedSums > 1500, $"checked {checkedSums}");
        }

        private static double Fastest(Action run)
        {
            double best = double.MaxValue;
            for (int i = 0; i < 3; i++)
            {
                var watch = Stopwatch.StartNew();
                run();
                best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
            }
            return best;
        }

        // ---------- Polynomial.Evaluate: Horner overflowing partway ----------

        // 0.6M − 0.4M·x at 3 (M = double.MaxValue) is −1.08e308, but Horner's −0.4M·3 overflowed first and gave −∞; so
        // Fit refused the least-squares line through {M, −M, M, −M}, saying its coefficients cancel.
        public void Evaluate_OverflowingPartway_IsInRange()
        {
            double m = double.MaxValue;
            Check.Equal(2 * ((-0.4 * m / 2) * 3 + 0.6 * m / 2), new Polynomial(0.6 * m, -0.4 * m).Evaluate(3));
            var fit = Polynomial.Fit(new double[] { 0, 1, 2, 3 }, new[] { m, -m, m, -m }, 1).Coefficients;
            Check.True(Math.Abs(fit[0] / m - 0.6) < 1e-12 && Math.Abs(fit[1] / m + 0.4) < 1e-12, Join(fit));
            // Against Horner on the coefficients scaled down by 2^64 (exact for these) and scaled back. The constant term is
            // chosen to bring a last step past MaxValue back into range.
            var rng = new Random(3372);
            double down = Math.Pow(2, -64), top = m * down;
            int rescued = 0;
            for (int trial = 0; trial < 4000; trial++)
            {
                int degree = rng.Next(1, 5);
                var c = new double[degree + 1];
                for (int j = 1; j <= degree; j++) c[j] = (rng.Next(2) == 0 ? -1 : 1) * Math.Pow(2, rng.Next(1000, 1023)) * (1 + rng.NextDouble());
                double x = (rng.Next(2) == 0 ? -1 : 1) * (1 + 3 * rng.NextDouble());
                double scaled = c[degree] * down;
                for (int j = degree - 1; j >= 1; j--) scaled = scaled * x + c[j] * down;
                scaled *= x;
                double over = Math.Abs(scaled) / top;
                if (!(over > 1 && over < 1.99)) continue;
                c[0] = (Math.Sign(scaled) * top * (over - 0.99 + (1.98 - over) * rng.NextDouble()) - scaled) / down;
                scaled += c[0] * down;
                double want = scaled / down;
                double got = new Polynomial(c).Evaluate(x);
                Check.True(want.Equals(got), $"trial {trial}: [{Join(c)}] at {x:R}: {got:R}, want {want:R}");
                double plain = c[degree];
                for (int j = degree - 1; j >= 0; j--) plain = plain * x + c[j];
                if (!plain.Equals(want)) rescued++;
            }
            Check.True(rescued > 100, $"rescued {rescued}");
            Check.Equal(double.PositiveInfinity, new Polynomial(m, m).Evaluate(1));
            Check.Equal(double.PositiveInfinity, new Polynomial(0, 1, 1).Evaluate(double.NegativeInfinity));
        }

        // ---------- Differentiation.RichardsonDerivative: only the wide step overflowing ----------

        // f overflowing at x ± h but not at x ± h/2 made the wide slope ∞, and the extrapolation from it −∞, the wrong
        // sign (4x at 0 with h = 6e307); the narrow slope stands.
        public void Richardson_WideStepOverflowing_KeepsTheSign()
        {
            Check.Equal(4.0, Differentiation.RichardsonDerivative(x => 4 * x, 0, 6e307));
            Check.Equal(-4.0, Differentiation.RichardsonDerivative(x => -4 * x, 0, 6e307));
            Check.Equal(2.0, Differentiation.RichardsonDerivative(x => 2 * x, 1e300, 1.6e308));
            var rng = new Random(3373);
            for (int trial = 0; trial < 2000; trial++)
            {
                double slope = (rng.Next(2) == 0 ? -1 : 1) * (2 + 6 * rng.NextDouble());
                double h = double.MaxValue / Math.Abs(slope) * (1.01 + 0.98 * rng.NextDouble()); // slope·h overflows, slope·h/2 does not
                double got = Differentiation.RichardsonDerivative(t => slope * t, 0, h);
                Check.True(Math.Abs(got - slope) <= 1e-14 * Math.Abs(slope), $"trial {trial}: {slope:R}x with h = {h:R}: {got:R}");
            }
        }

        // ---------- RootFinding.Newton: f overflowing ----------

        // x² − 2 at 1e200 overflows f, not the step (f′ = 2e200 is finite): the failure blamed the step.
        public void Newton_OverflowingF_IsNamed()
        {
            var r = RootFinding.Newton(x => x * x - 2, 1e200, x => 2 * x);
            Check.False(r.Converged);
            Check.True(r.Message.Contains("f overflowed"), r.Message);
            Check.Equal(1e200, r.Root);
            Check.True(RootFinding.Newton(x => x * x - 2, 3).Converged);
        }

        // ---------- LinearAlgebra.Determinant: a 1 × 1 −0 ----------

        // A zero row made the determinant +0, but a 1 × 1 matrix's determinant is its entry.
        public void Determinant_OneByOneNegativeZero_IsNegativeZero()
        {
            Check.Equal(double.NegativeInfinity, 1 / LinearAlgebra.Determinant(new double[,] { { -0.0 } }));
            Check.Equal(double.PositiveInfinity, 1 / LinearAlgebra.Determinant(new double[,] { { 0.0 } }));
            Check.Equal(-5e-324, LinearAlgebra.Determinant(new double[,] { { -5e-324 } }));
        }

        // x·2^1074, exactly.
        private static BigInteger Exact(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int be = (int)((bits >> 52) & 0x7FF);
            long m = bits & 0xFFFFFFFFFFFFFL;
            if (be != 0) m |= 1L << 52; else be = 1;
            BigInteger r = (BigInteger)m << (be - 1);
            return bits < 0 ? -r : r;
        }

        // Whether got is exact / den · 2^(−1074 − shift) rounded to nearest, ties to even: it must lie within half an ulp
        // on each side (the ulp below a power of two is half the one above).
        private static void CheckRounded(BigInteger exact, BigInteger den, int shift, double got, string what)
        {
            Check.True(!double.IsNaN(got) && !double.IsInfinity(got), what);
            BigInteger target = exact; // compared in units of 2^(−1074 − shift) / den, times 2
            BigInteger g = Exact(got), below = Exact(Step(got, -1)), above = Exact(Step(got, 1));
            BigInteger scale = BigInteger.One << Math.Max(shift, 0);
            if (shift < 0) target <<= -shift;
            BigInteger lo = (g + below) * scale * den, hi = (g + above) * scale * den, t2 = 2 * target;
            bool even = (BitConverter.DoubleToInt64Bits(got) & 1) == 0;
            bool ok = (t2 > lo || (t2 == lo && even)) && (t2 < hi || (t2 == hi && even));
            Check.True(ok, what);
        }

        private static double Step(double x, int direction)
        {
            if (x == 0) return direction * double.Epsilon;
            long bits = BitConverter.DoubleToInt64Bits(x);
            return BitConverter.Int64BitsToDouble(bits + ((x > 0) == (direction > 0) ? 1 : -1));
        }

        private static string Join(IEnumerable<double> v) => string.Join(", ", v.Select(x => x.ToString("R", CultureInfo.InvariantCulture)));
    }
}
