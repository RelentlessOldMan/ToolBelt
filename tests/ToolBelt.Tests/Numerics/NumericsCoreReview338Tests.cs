using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using ToolBelt.Numerics;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Numerics
{
    // Regressions from review round 338 (numerics core, thirty-second pass): each test failed before its fix.
    public sealed class NumericsCoreReview338Tests
    {
        // ---------- Polynomial.Evaluate: the scaled retry ----------

        // Where Horner overflowed, the retry scaled the coefficients down by up to 2^-2048, where they all underflowed:
        // x³ at 1e300 came out 0, not ∞, and one cubic a wrong-signed finite 1.01e302. Graded against the exact value.
        public void Evaluate_Overflowing_StaysInfinite()
        {
            Check.Equal(double.PositiveInfinity, new Polynomial(0, 0, 0, 1).Evaluate(1e300));
            Check.Equal(double.PositiveInfinity, new Polynomial(0, 0, 0, 0, 1).Evaluate(-1e250));
            Check.Equal(double.PositiveInfinity, new Polynomial(1, 0, 0, 2).Evaluate(1e300));
            Check.Equal(double.NegativeInfinity, new Polynomial(1.0112300434354082E+302, -1.038371473140768E+271, 0, -1.3131814008620819E+281).Evaluate(4.699921315857347E+119));
            // Horner overflows at 1.3125·2^1024, comes back to exactly 0 and adds 2^-1074: the value is 2^-1074, which a
            // coefficient scaled by 2^-1 loses.
            Check.Equal(double.Epsilon, new Polynomial(double.Epsilon, -1.3125 * Math.Pow(2, 1023), 1.75 * Math.Pow(2, 1023), 1.75 * Math.Pow(2, 1023)).Evaluate(0.5));
            Check.Equal(-double.Epsilon, new Polynomial(-double.Epsilon, 1.3125 * Math.Pow(2, 1023), -1.75 * Math.Pow(2, 1023), -1.75 * Math.Pow(2, 1023)).Evaluate(0.5));
            // Overflowing at 1.3125·2^1024, back to 2^971, then halved 2,043 times to 2^-1072: the running value is small
            // but not 0 when the last coefficient is added, so its exponent must have come back down (to 0) for 2^-1074
            // to count, and must not have gone below 0 for 1 to fit.
            var halved = new double[2046];
            halved[2045] = halved[2044] = 1.75 * Math.Pow(2, 1023);
            halved[2043] = -1.3125 * Math.Pow(2, 1023) + Math.Pow(2, 971);
            Check.Equal(1.3125 * Math.Pow(2, 1023) - Math.Pow(2, 971) - 1.3125 * Math.Pow(2, 1023), -Math.Pow(2, 971)); // exact
            halved[0] = double.Epsilon;
            Check.Equal(5 * double.Epsilon, new Polynomial(halved).Evaluate(0.5));
            halved[0] = 1;
            Check.Equal(1.0, new Polynomial(halved).Evaluate(0.5));
            halved[0] = -double.Epsilon;
            Check.Equal(3 * double.Epsilon, new Polynomial(halved).Evaluate(0.5));
            // x near M: 1.5·0.9M overflows, −0.9M brings it back.
            Check.True(Math.Abs(new Polynomial(-0.9 * double.MaxValue, 1.5).Evaluate(0.9 * double.MaxValue) - 0.45 * double.MaxValue) < 1e-15 * double.MaxValue);
            // A coefficient that is not finite still gives Horner's own result, past 2^31 / 1026 terms too.
            var longInfinite = new double[2200000];
            longInfinite[longInfinite.Length - 1] = 1e300;
            longInfinite[longInfinite.Length - 2] = double.PositiveInfinity;
            Check.Equal(double.PositiveInfinity, new Polynomial(longInfinite).Evaluate(2));
            longInfinite[longInfinite.Length - 2] = double.NaN;
            Check.True(double.IsNaN(new Polynomial(longInfinite).Evaluate(2)));
            Check.True(double.IsNaN(new Polynomial(double.NaN, 1e300, 1e300).Evaluate(1e300)));
            Check.Equal(double.PositiveInfinity, new Polynomial(double.PositiveInfinity, 1e300, 1e300).Evaluate(1e300));
            var rng = new Random(3381);
            int infinite = 0, rescued = 0;
            for (int trial = 0; trial < 20000; trial++)
            {
                int degree = rng.Next(1, 6);
                var c = new double[degree + 1];
                for (int j = 0; j <= degree; j++)
                    c[j] = rng.Next(4) == 0 ? 0 : (rng.Next(2) == 0 ? -1 : 1) * Math.Pow(2, rng.Next(-120, 1023)) * (1 + rng.NextDouble());
                if (c[degree] == 0) c[degree] = 1;
                double x = (rng.Next(2) == 0 ? -1 : 1) * Math.Pow(2, rng.Next(0, 1023 / degree + 2)) * (1 + rng.NextDouble());
                Grade(c, x, trial, ref infinite, ref rescued);
            }
            // Horner overflowing partway to a finite value, which the retry rescues: c_d·x^d just past the range, the rest
            // bringing it back.
            for (int trial = 0; trial < 4000; trial++)
            {
                int degree = rng.Next(1, 4);
                double x = (rng.Next(2) == 0 ? -1 : 1) * Math.Pow(2, rng.Next(0, 1023 / degree + 1)) * (1 + rng.NextDouble());
                var c = new double[degree + 1];
                c[degree] = double.MaxValue / Math.Pow(x, degree) * (1 + 0.5 * rng.NextDouble()); // c_d·x^d, past the range
                if (double.IsInfinity(c[degree]) || c[degree] == 0) continue;
                c[0] = -Math.Sign(c[degree] * Math.Pow(Math.Sign(x), degree)) * double.MaxValue * (0.55 + 0.45 * rng.NextDouble());
                if (rng.Next(2) == 0) { for (int j = 0; j <= degree; j++) c[j] = -c[j]; }
                Grade(c, x, 20000 + trial, ref infinite, ref rescued);
            }
            // Every coefficient large, x near 1: Horner overflows and comes back, or does not, in every pattern.
            for (int trial = 0; trial < 20000; trial++)
            {
                int degree = rng.Next(2, 6);
                var c = new double[degree + 1];
                for (int j = 0; j <= degree; j++) c[j] = (rng.Next(2) == 0 ? -1 : 1) * double.MaxValue * (0.1 + 0.9 * rng.NextDouble());
                double x = (rng.Next(2) == 0 ? -1 : 1) * (0.3 + 2.7 * rng.NextDouble());
                Grade(c, x, 40000 + trial, ref infinite, ref rescued);
            }
            // Overflowing partway at |x| < 1 and cancelling to near 0: c2·x + c1 is past the range, c2·x² + c1·x is not,
            // and c0 takes it back, plus or minus a little.
            for (int trial = 0; trial < 4000; trial++)
            {
                double x = 0.5 + 0.1 * rng.NextDouble();
                double c2 = double.MaxValue * (0.8 + 0.2 * rng.NextDouble()), c1 = double.MaxValue * (0.8 + 0.2 * rng.NextDouble());
                double c0 = -(c2 * x * x + c1 * x) + (rng.Next(2) == 0 ? 0 : Math.Pow(2, rng.Next(-1074, 1000)) * (rng.NextDouble() - 0.5));
                var c = rng.Next(2) == 0 ? new[] { c0, c1, c2 } : new[] { -c0, -c1, -c2 };
                Grade(c, rng.Next(2) == 0 ? x : -x, 30000 + trial, ref infinite, ref rescued);
            }
            Check.True(infinite > 2000 && rescued > 6000, $"infinite {infinite}, rescued {rescued}");
        }

        private static void Grade(double[] c, double x, int trial, ref int infinite, ref int rescued)
        {
            int degree = c.Length - 1;
            // In units of 2^(−1074·(degree + 1)).
            BigInteger v = BigInteger.Zero, size = BigInteger.Zero, ex = Exact(x), power = BigInteger.One;
            for (int j = 0; j <= degree; j++)
            {
                BigInteger term = Exact(c[j]) * power << (1074 * (degree - j));
                v += term;
                size += BigInteger.Abs(term);
                power *= ex;
            }
            BigInteger limit = Exact(double.MaxValue) << (1074 * degree);
            double got = new Polynomial(c).Evaluate(x);
            string what = $"trial {trial}: [{Join(c)}] at {x:R}: {got:R}";
            if (BigInteger.Abs(v) > limit + (limit >> 20))
            {
                Check.Equal(v.Sign > 0 ? double.PositiveInfinity : double.NegativeInfinity, got, what);
                infinite++;
            }
            else if (BigInteger.Abs(v) < limit - (limit >> 20))
            {
                Check.True(!double.IsNaN(got) && !double.IsInfinity(got), what);
                // Horner's bound, 2d ulps of Σ|c_j x^j|, and a subnormal step's rounding per coefficient.
                BigInteger miss = BigInteger.Abs((Exact(got) << (1074 * degree)) - v);
                BigInteger bound = size * (4 * degree + 4) / (BigInteger.One << 53) + ((BigInteger)(degree + 1) << (1074 * degree));
                Check.True(miss <= bound, what);
                double plain = c[degree];
                for (int j = degree - 1; j >= 0; j--) plain = plain * x + c[j];
                if (double.IsInfinity(plain) || double.IsNaN(plain)) rescued++;
            }
        }

        // ---------- Differentiation.RichardsonDerivative: both wide values overflowing alike ----------

        // 1e308·t² at 0 with h = 2: f(±2) are both ∞, so the wide slope was ∞ − ∞ = NaN and the result NaN; the narrow
        // slope (0) stands, as it does where only one side overflows.
        public void Richardson_WideValuesOverflowingAlike_UsesTheNarrowSlope()
        {
            Check.Equal(0.0, Differentiation.RichardsonDerivative(t => 1e308 * t * t, 0, 2));
            var rng = new Random(3382);
            for (int trial = 0; trial < 2000; trial++)
            {
                double h = Math.Pow(2, rng.Next(-20, 20)) * (1 + rng.NextDouble());
                double a = double.MaxValue / (h * h) * (1.01 + 2.9 * rng.NextDouble()); // a·h² overflows, a·h²/4 does not
                int power = rng.Next(2) == 0 ? 2 : 4;
                double scale = power == 2 ? a : a / (h * h) * (rng.NextDouble() + 1);
                Func<double, double> f = power == 2 ? (Func<double, double>)(t => scale * t * t) : t => scale * t * t * t * t;
                if (!double.IsInfinity(f(h)) || double.IsInfinity(f(h / 2))) continue;
                double got = Differentiation.RichardsonDerivative(f, 0, h);
                Check.Equal(0.0, got, $"trial {trial}: {scale:R}·t^{power} with h = {h:R}");
            }
        }

        // ---------- RootFinding.Newton: the numeric derivative beside an overflow ----------

        // x² − 2 from 1.3407807929942596e154 overflows f at x + h only: the central difference was ∞, the step 0, and
        // Newton said the step vanished and to check the derivative (none was given). The finite side is used now.
        public void Newton_NumericDerivativeBesideAnOverflow_IsOneSided()
        {
            // From there each step halves x: about 520 of them.
            var r = RootFinding.Newton(x => x * x - 2, 1.3407807929942596e154, maxIterations: 1000);
            Check.True(r.Converged, r.Message);
            Check.True(Math.Abs(r.Root - Math.Sqrt(2)) < 1e-12, r.Root.ToString("R", CultureInfo.InvariantCulture));
            var rng = new Random(3383);
            for (int trial = 0; trial < 300; trial++)
            {
                double target = 1 + 100 * rng.NextDouble();
                double x0 = Math.Sqrt(double.MaxValue) * (1 - 1e-8 * rng.NextDouble()); // x0² finite, (x0 + h)² not
                Func<double, double> f = x => x * x - target;
                if (double.IsInfinity(f(x0)) || !double.IsInfinity(f(x0 + 1e-7 * x0))) continue;
                var got = RootFinding.Newton(f, x0, maxIterations: 1000);
                Check.True(got.Converged && Math.Abs(got.Root - Math.Sqrt(target)) < 1e-10, $"trial {trial}: {target:R} from {x0:R}: {got.Root:R}, {got.Message}");
                // The same overflow on the other side, mirrored.
                var mirrored = RootFinding.Newton(x => x * x - target, -x0, maxIterations: 1000);
                Check.True(mirrored.Converged && Math.Abs(mirrored.Root + Math.Sqrt(target)) < 1e-10, $"trial {trial} mirrored: {mirrored.Root:R}, {mirrored.Message}");
            }
            // Not finite on either side: said so, not that the derivative vanished.
            var neither = RootFinding.Newton(x => x == 5 ? 1 : double.NaN, 5);
            Check.False(neither.Converged);
            Check.True(neither.Message.Contains("not finite either side"), neither.Message);
            var overflowingBoth = RootFinding.Newton(x => x == 5 ? 1 : double.PositiveInfinity, 5);
            Check.False(overflowingBoth.Converged);
            Check.True(overflowingBoth.Message.Contains("not finite either side"), overflowingBoth.Message);
        }

        // ---------- RootFinding.Newton and Secant: a starting guess that is not finite ----------

        // 1/x is 0 at ∞, so Newton and Secant from ∞ "converged" there with a residual of 0 (as Brent once did), and f ≡ 0
        // at NaN; a root must be finite, as Bisection and Brent already require of their ends.
        public void NewtonAndSecant_NonFiniteStart_Fail()
        {
            foreach (double bad in new[] { double.PositiveInfinity, double.NegativeInfinity, double.NaN })
            {
                string what = bad.ToString("R", CultureInfo.InvariantCulture);
                RootResult[] results =
                {
                    RootFinding.Newton(x => 1 / x, bad),
                    RootFinding.Newton(x => 1 / x, bad, x => -1 / (x * x)),
                    RootFinding.Newton(x => Math.Exp(-Math.Abs(x)), bad),
                    RootFinding.Newton(x => 0, bad),
                    RootFinding.Secant(x => 1 / x, 1, bad),
                    RootFinding.Secant(x => 1 / x, bad, 1),
                    RootFinding.Secant(x => 1 / x, bad, bad),
                    RootFinding.Secant(x => 0, bad, 1),
                };
                foreach (var res in results)
                {
                    Check.False(res.Converged, what);
                    Check.True(res.Message.Contains("must be finite"), res.Message);
                }
            }
            // A finite start still works.
            Check.True(RootFinding.Newton(x => x * x - 2, 1).Converged);
            Check.True(RootFinding.Secant(x => x * x - 2, 1, 2).Converged);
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
