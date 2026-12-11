using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using ToolBelt.Numerics;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Numerics
{
    // Regressions from review round 336 (numerics core, thirtieth pass): each test failed before its fix.
    public sealed class NumericsCoreReview336Tests
    {
        // ---------- UnitConvert: the same temperature unit below absolute zero ----------

        // The same-unit shortcut ran before the absolute-zero check, so −500 °C to °C came back as −500.
        public void Convert_SameTemperatureUnit_ChecksAbsoluteZero()
        {
            foreach (var (unit, below) in new[] { ("C", -500.0), ("F", -460.0), ("K", -1e-300), ("C", -273.15000000000003) })
            {
                var e = Check.Throws<ArgumentOutOfRangeException>(() => UnitConvert.Convert(below, unit, unit));
                Check.Equal("value", e.ParamName);
            }
            foreach (var (unit, ok) in new[] { ("C", -273.15), ("F", -459.67), ("K", 0.0), ("C", 21.7), ("K", 1e308), ("F", 98.6) })
                Check.Equal(ok, UnitConvert.Convert(ok, unit, unit));
        }

        // ---------- LinearAlgebra.Determinant: rounded once ----------

        // The LU product rounded at every step: an exactly singular integer matrix gave −7.1e-15, another integer matrix
        // −4.000000000000059, and {{3, 1}, {1, fl(1/3)}} 0 (an exactly zero pivot), not 3·fl(1/3) − 1. Graded against the
        // exact determinant (Bareiss, in BigInteger) over random integer, singular and full-precision matrices.
        public void Determinant_IsCorrectlyRounded()
        {
            Check.Equal(0.0, LinearAlgebra.Determinant(new double[,] { { -4, 4, 2, 2 }, { -3, 5, 0, 3 }, { -5, 3, 4, 1 }, { 1, 5, -4, 4 } }));
            Check.Equal(-4.0, LinearAlgebra.Determinant(new double[,] { { -3, 5, 4, -1 }, { -2, 3, -4, -5 }, { -3, -4, 2, 4 }, { 4, -3, -2, 1 } }));
            double third = 1.0 / 3;
            Check.Equal(-Math.Pow(2, -54), LinearAlgebra.Determinant(new double[,] { { 3, 1 }, { 1, third } })); // 3·fl(1/3) = 1 − 2^-54
            // 2^53 + 3 is a tie between 2^53 + 2 and 2^53 + 4: to even.
            Check.Equal(9007199254740996.0, LinearAlgebra.Determinant(new double[,] { { 134217728, 1 }, { -3, 67108864 } }));
            var rng = new Random(3361);
            int singular = 0;
            for (int trial = 0; trial < 3000; trial++)
            {
                int n = rng.Next(1, 7);
                var a = new double[n, n];
                int kind = trial % 3;
                for (int i = 0; i < n; i++)
                    for (int j = 0; j < n; j++)
                        a[i, j] = kind == 2
                            ? (rng.NextDouble() - 0.5) * Math.Pow(2, rng.Next(-60, 60))
                            : rng.Next(-9, 10) * (kind == 1 ? Math.Pow(2, rng.Next(-3, 4)) : 1);
                if (kind == 1 && n >= 2)
                {
                    // One row a sum of two others (or a copy): exactly singular, with exact entries.
                    int r = rng.Next(n), s = (r + 1 + rng.Next(n - 1)) % n, t = rng.Next(n);
                    for (int j = 0; j < n; j++) a[r, j] = a[s, j] + (t != r && t != s ? a[t, j] : 0);
                }
                BigInteger exact = ExactDeterminant(a, out int unit);
                if (exact.IsZero) singular++;
                double got = LinearAlgebra.Determinant(a);
                CheckRounded(exact, unit, got, $"trial {trial}: {Show(a)}: {got:R}");
            }
            Check.True(singular > 300, $"singular {singular}");
        }

        // ---------- Means.Arithmetic: the quotient rounded once ----------

        // The compensated sum divided by n rounded twice: about 1 set in 40 was an ulp off ({1.1e-5, 6.1e-296, −7.8e-307,
        // −13983.4765625, 41082208} gave 8213644.904689702, not ..703). Graded against the exact mean.
        public void Arithmetic_IsCorrectlyRounded()
        {
            Check.Equal(8213644.904689703, Means.Arithmetic(new[] { 1.101564456169572e-05, 6.086948063739782e-296, -7.838346884431817e-307, -13983.4765625, 41082208.0 }));
            var rng = new Random(3362);
            for (int trial = 0; trial < 6000; trial++)
            {
                int n = rng.Next(2, 12);
                var v = new double[n];
                for (int i = 0; i < n; i++)
                {
                    int e = trial % 2 == 0 ? rng.Next(-40, 40) : rng.Next(-1070, 1000);
                    v[i] = (rng.Next(3) == 0 ? -1 : 1) * Math.Pow(2, e) * (1 + rng.NextDouble());
                    if (rng.Next(4) == 0) v[i] = Math.Round(v[i] * 64) / 64; // short values, nearer ties
                }
                BigInteger sum = BigInteger.Zero;
                foreach (double x in v) sum += Exact(x);
                double got = Means.Arithmetic(v);
                CheckRounded(sum, n, 0, got, $"trial {trial}: [{Join(v)}]: {got:R}");
            }
        }

        // ---------- Uncertainty.Round: a subnormal carry ----------

        // The carry into a new leading digit was read from Log10 of the rounded uncertainty, which for a subnormal one
        // missed it: 9.96e-321 at two digits rounds to 1.0e-320 but kept 322 decimals, and was shown as (0.00 ± 1.00)e-320.
        public void Round_SubnormalCarry_KeepsTheDigits()
        {
            var r = Uncertainty.Round(0, 9.96e-321, UncertaintyRule.TwoSignificantDigits);
            Check.Equal(321, r.Decimals);
            Check.Equal("(0.0 ± 1.0)e-320", Uncertainty.Format(0, 9.96e-321, rule: UncertaintyRule.TwoSignificantDigits));
            for (int k = -320; k <= 300; k++)
                foreach (string lead in new[] { "9.96", "9.97", "9.98", "9.99" })
                {
                    double u = double.Parse(lead + "e" + k.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
                    // 9.96..9.99·10^k carries to 1·10^(k+1): two digits keep 10^-k, one digit 10^-(k+1), PDG two digits.
                    Check.Equal(-k, Uncertainty.Round(0, u, UncertaintyRule.TwoSignificantDigits).Decimals, $"{lead}e{k} two");
                    Check.Equal(-k - 1, Uncertainty.Round(0, u, UncertaintyRule.OneSignificantDigit).Decimals, $"{lead}e{k} one");
                    Check.Equal(-k, Uncertainty.Round(0, u, UncertaintyRule.ParticleDataGroup).Decimals, $"{lead}e{k} pdg");
                }
        }

        // ---------- Differentiation: a step whose width passes the range ----------

        // Only the width x + h − (x − h) overflowed, with x ± h finite: Derivative(0.5x, 0, 9e307) threw StepOverflows, and
        // so did RichardsonDerivative at 1e308 (where its first width is 2h).
        public void Derivative_WideStep_IsTaken()
        {
            Check.Equal(0.5, Differentiation.Derivative(x => 0.5 * x, 0, 9e307));
            Check.Equal(0.5, Differentiation.RichardsonDerivative(x => 0.5 * x, 0, 1e308));
            // f(x + h) − f(x − h) overflowing too, and a curve whose extrapolation needs the ratio of the steps (2):
            // 0.25x³/MaxValue² has slope 0 at 0, and its central differences at h and h/2 are 0.25h²/M² and a quarter of it.
            Check.Equal(1.0, Differentiation.Derivative(x => x, 0, 1e308));
            Check.Equal(1.0, Differentiation.RichardsonDerivative(x => x, 0, 1e308));
            Check.Equal(0.0, Differentiation.RichardsonDerivative(t => { double s = t / double.MaxValue; return 0.25 * t * s * s; }, 0, 1e308));
            var rng = new Random(3363);
            for (int trial = 0; trial < 2000; trial++)
            {
                double h = double.MaxValue * (0.5 + 0.49 * rng.NextDouble());
                double x = (rng.NextDouble() - 0.5) * (double.MaxValue - h);
                double c = (rng.NextDouble() - 0.5) * Math.Pow(2, rng.Next(-20, 1));
                Func<double, double> f = t => c * t;
                string what = $"trial {trial}: c {c:R}, x {x:R}, h {h:R}";
                double d = Differentiation.Derivative(f, x, h);
                Check.True(Math.Abs(d - c) <= 1e-14 * Math.Abs(c), what + $": {d:R}");
                double r = Differentiation.RichardsonDerivative(f, x, h);
                Check.True(Math.Abs(r - c) <= 1e-14 * Math.Abs(c), what + $": Richardson {r:R}");
            }
        }

        // ---------- LinearAlgebra.Multiply: a running sum that overflows ----------

        // {1e308, 1e308, −1e308}·{1, 1, 1} gave ∞, not 1e308 (both overloads), and opposite overflows met as NaN. Graded
        // against the exact sum of products, for entries whose running sums pass the range.
        public void Multiply_OverflowingRunningSum_IsRight()
        {
            var row = new double[,] { { 1e308, 1e308, -1e308 } };
            Check.Equal(1e308, LinearAlgebra.Multiply(row, new double[] { 1, 1, 1 })[0]);
            Check.Equal(1e308, LinearAlgebra.Multiply(row, new double[,] { { 1 }, { 1 }, { 1 } })[0, 0]);
            Check.Equal(5.0, LinearAlgebra.Multiply(new double[,] { { 1e308, 1e308, -1e308, -1e308, 5 } }, new double[] { 1, 1, 1, 1, 1 })[0]);
            // A product past the range with nothing to cancel it stays ∞; a NaN entry stays NaN.
            Check.Equal(double.PositiveInfinity, LinearAlgebra.Multiply(new double[,] { { 1e308, 1 } }, new double[] { 10, 1 })[0]);
            Check.True(double.IsNaN(LinearAlgebra.Multiply(new double[,] { { double.NaN, 1e308, 1e308 } }, new double[] { 1, 1, 1 })[0]));
            var rng = new Random(3364);
            int finite = 0;
            for (int trial = 0; trial < 3000; trial++)
            {
                int k = rng.Next(3, 8), cols = rng.Next(1, 3);
                var a = new double[2, k];
                var b = new double[k, cols];
                for (int i = 0; i < 2; i++)
                {
                    // Two large terms of one sign that overflow together, then one of the other sign, then smaller ones.
                    double sign = rng.Next(2) == 0 ? -1 : 1;
                    a[i, 0] = sign * double.MaxValue * (0.55 + 0.45 * rng.NextDouble());
                    a[i, 1] = sign * double.MaxValue * (0.55 + 0.45 * rng.NextDouble());
                    a[i, 2] = -sign * double.MaxValue * (0.3 + 0.7 * rng.NextDouble());
                    for (int j = 3; j < k; j++) a[i, j] = (rng.Next(2) == 0 ? -1 : 1) * Math.Pow(2, rng.Next(900, 1022)) * (1 + rng.NextDouble());
                }
                for (int j = 0; j < k; j++)
                    for (int c = 0; c < cols; c++) b[j, c] = j < 3 ? Math.Pow(2, -rng.Next(0, 2)) * (rng.Next(2) == 0 ? 1 : 1 + rng.NextDouble()) : rng.NextDouble() * 2 - 1;
                var product = LinearAlgebra.Multiply(a, b);
                var vector = new double[k];
                for (int j = 0; j < k; j++) vector[j] = b[j, 0];
                var mv = LinearAlgebra.Multiply(a, vector);
                for (int i = 0; i < 2; i++)
                    for (int c = 0; c < cols; c++)
                    {
                        BigInteger exact = BigInteger.Zero;
                        double plain = 0;
                        for (int j = 0; j < k; j++) { exact += Exact(a[i, j]) * Exact(b[j, c]); plain += a[i, j] * b[j, c]; } // units of 2^-2148
                        // A finite running sum is summed plainly, as it was; only one that overflowed is worked exactly.
                        if (!double.IsNaN(plain) && !double.IsInfinity(plain)) { Check.Equal(plain, product[i, c]); continue; }
                        string what = $"trial {trial} [{i}, {c}]: {Show(a)} · {Show(b)}: {product[i, c]:R}";
                        if (BigInteger.Abs(exact) >= Exact(double.MaxValue) << 1074) { Check.True(double.IsInfinity(product[i, c]), what); continue; }
                        finite++;
                        CheckRounded(exact, 1, 1074, product[i, c], what);
                        if (c == 0) CheckRounded(exact, 1, 1074, mv[i], what + $" (vector {mv[i]:R})");
                    }
            }
            Check.True(finite > 1500, $"finite {finite}");
        }

        // ---------- Polynomial.Fit: exact data ----------

        // The solve rounded the coefficients of exact data: {0, 1} to {1, 1} at degree 0 gave 0.9999999999999999, {0, 1, 2}
        // to {1, 2, 3} a line 0.9999999999999998 + 1.0000000000000002·x, and a constant double.MaxValue was refused.
        public void Fit_ExactData_IsExact()
        {
            CheckCoefficients(new[] { 1.0 }, Polynomial.Fit(new double[] { 0, 1 }, new double[] { 1, 1 }, 0), "constant 1");
            CheckCoefficients(new[] { 1.0, 1.0 }, Polynomial.Fit(new double[] { 0, 1, 2 }, new double[] { 1, 2, 3 }, 1), "line");
            CheckCoefficients(new[] { double.MaxValue }, Polynomial.Fit(new double[] { 0, 1, 2 }, new[] { double.MaxValue, double.MaxValue, double.MaxValue }, 0), "MaxValue");
            var rng = new Random(3365);
            for (int trial = 0; trial < 2000; trial++)
            {
                int n = rng.Next(1, 30);
                double c = (rng.NextDouble() - 0.5) * Math.Pow(2, rng.Next(-1000, 1024));
                var xs = Enumerable.Range(0, n).Select(_ => (rng.NextDouble() - 0.5) * 100).ToArray();
                CheckCoefficients(new[] { c }, Polynomial.Fit(xs, Enumerable.Repeat(c, n).ToArray(), 0), $"trial {trial}: {n} × {c:R}");
            }
        }

        // Exact integer polynomials at evenly spaced x: the refinement's residual is compensated (Horner in double-double),
        // and most fits come back exact. With the residual rounded, 864 of these 3,000 did; with it compensated, 2,298.
        public void Fit_ExactPolynomials_AreMostlyExact()
        {
            var rng = new Random(3366);
            int exact = 0;
            for (int trial = 0; trial < 3000; trial++)
            {
                int degree = rng.Next(1, 4), n = degree + 1 + rng.Next(0, 8);
                var c = Enumerable.Range(0, degree + 1).Select(_ => (double)rng.Next(-9, 10)).ToArray();
                if (c[degree] == 0) c[degree] = 1;
                double x0 = rng.Next(-5, 5), step = rng.Next(2) == 0 ? 1 : 0.5;
                var xs = Enumerable.Range(0, n).Select(k => x0 + k * step).ToArray();
                var ys = xs.Select(x => { double y = 0; for (int j = degree; j >= 0; j--) y = y * x + c[j]; return y; }).ToArray();
                var got = Polynomial.Fit(xs, ys, degree).Coefficients.ToArray();
                string what = $"trial {trial}: [{Join(c)}] at [{Join(xs)}]: [{Join(got)}]";
                Check.True(got.Length <= c.Length, what);
                for (int j = 0; j < c.Length; j++)
                    Check.True(Math.Abs((j < got.Length ? got[j] : 0) - c[j]) <= 1e-12 * 9, what);
                if (got.SequenceEqual(c)) exact++;
            }
            Check.True(exact >= 2000, $"exact {exact}");
        }

        // At an offset x the coefficients in x carried the fit in u's rounding times the offset to the power j, and each
        // step of their expansion rounded: at x = 1e6 + 0.1k, degree 2, the constant of 0.5x² − 999998x + 499998000001 came
        // out an ulp off and the fit, evaluated at the data, missed its bound (10^-6 of y's scale) and was refused. Graded
        // against the exact coefficients in x rounded once: where those clear half the bound at the data, Fit must fit,
        // and within the bound. Before, 339 of 14,979 such fits were refused (874 before this round).
        public void Fit_OffsetX_FitsWhereRoundedCoefficientsWould()
        {
            var x6 = Enumerable.Range(0, 101).Select(i => 1e6 + i * 0.1).ToArray();
            var y6 = x6.Select(v => 1 + 2 * (v - 1e6) + 0.5 * (v - 1e6) * (v - 1e6)).ToArray();
            var p6 = Polynomial.Fit(x6, y6, 2);
            Check.True(Enumerable.Range(0, 101).Max(k => Math.Abs(p6.Evaluate(x6[k]) - y6[k])) <= 7.1e-5, Join(p6.Coefficients));
            var rng = new Random(3364);
            int eligible = 0;
            for (int trial = 0; trial < 4000; trial++)
            {
                int degree = rng.Next(1, 4), n = 20 + rng.Next(0, 80);
                long x0 = (long)Math.Round(Math.Pow(10, 2 + 6 * rng.NextDouble()));
                double step = rng.Next(2) == 0 ? 0.125 : 0.25;
                var xs = Enumerable.Range(0, n).Select(k => x0 + k * step).ToArray();
                var a = Enumerable.Range(0, degree + 1).Select(j => (long)rng.Next(1, 10) * (rng.Next(2) == 0 ? 1 : -1)).ToArray();
                // Exact: u = x − x0 is a multiple of 2^-3 below 25, and the terms are small integers times its powers.
                var ys = xs.Select(v => { double u = v - x0, sum = 0; for (int j = degree; j >= 0; j--) sum = sum * u + a[j]; return sum; }).ToArray();
                var exact = new BigInteger[degree + 1]; // Σ a_j·(x − x0)^j in powers of x
                for (int j = 0; j <= degree; j++)
                {
                    BigInteger binomial = 1;
                    for (int i = 0; i <= j; i++)
                    {
                        if (i > 0) binomial = binomial * (j - i + 1) / i;
                        exact[i] += a[j] * binomial * BigInteger.Pow(-x0, j - i);
                    }
                }
                var rounded = new Polynomial(exact.Select(v => (double)v).ToArray());
                double yMax = ys.Max(Math.Abs), bound = 1e-6 * yMax;
                if (!(Enumerable.Range(0, n).Max(k => Math.Abs(rounded.Evaluate(xs[k]) - ys[k])) <= bound / 2)) continue;
                eligible++;
                string what = $"trial {trial}: [{string.Join(", ", a)}] at {x0} + {step}k, n {n}";
                Polynomial fit;
                try { fit = Polynomial.Fit(xs, ys, degree); }
                catch (InvalidOperationException e) { throw new CheckFailedException(what + ": " + e.Message); }
                double miss = Enumerable.Range(0, n).Max(k => Math.Abs(fit.Evaluate(xs[k]) - ys[k]));
                Check.True(miss <= bound, what + $": missed by {miss:R}");
            }
            Check.True(eligible > 2500, $"eligible {eligible}");
        }

        // ---------- RootFinding.Newton: a step that overflows ----------

        // x² − 2 from 1e308 has f and f′ both ∞, so the step was NaN: it went on and was reported as f returning NaN, with
        // a root of NaN.
        public void Newton_OverflowingStep_IsNamed()
        {
            var r = RootFinding.Newton(x => x * x - 2, 1e308, x => 2 * x);
            Check.False(r.Converged);
            Check.Equal(1e308, r.Root);
            Check.True(r.Message.Contains("overflowed"), r.Message);
            var ok = RootFinding.Newton(x => x * x - 2, 3, x => 2 * x);
            Check.True(ok.Converged, ok.Message);
            Check.True(Math.Abs(ok.Root - Math.Sqrt(2)) <= 4e-16, $"{ok.Root:R}");
        }

        // ---------- helpers ----------

        private static void CheckCoefficients(double[] want, Polynomial fit, string what)
        {
            var got = fit.Coefficients.ToArray();
            Check.True(got.SequenceEqual(want), $"{what}: [{Join(got)}], want [{Join(want)}]");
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

        // det A in units of 2^(−1074·n), by Bareiss on the exact entries.
        private static BigInteger ExactDeterminant(double[,] a, out int unit)
        {
            int n = a.GetLength(0);
            unit = 1074 * n;
            var m = new BigInteger[n, n];
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++) m[i, j] = Exact(a[i, j]);
            int sign = 1;
            BigInteger previous = BigInteger.One;
            for (int k = 0; k < n - 1; k++)
            {
                if (m[k, k].IsZero)
                {
                    int r = k + 1;
                    while (r < n && m[r, k].IsZero) r++;
                    if (r == n) return BigInteger.Zero;
                    for (int j = 0; j < n; j++) (m[k, j], m[r, j]) = (m[r, j], m[k, j]);
                    sign = -sign;
                }
                for (int i = k + 1; i < n; i++)
                    for (int j = k + 1; j < n; j++)
                        m[i, j] = (m[i, j] * m[k, k] - m[i, k] * m[k, j]) / previous;
                previous = m[k, k];
            }
            return sign * m[n - 1, n - 1];
        }

        private static void CheckRounded(BigInteger exact, int unit, double got, string what) => CheckRounded(exact, 1, unit - 1074, got, what);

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

        private static string Show(double[,] a)
        {
            var rows = new List<string>();
            for (int i = 0; i < a.GetLength(0); i++)
                rows.Add("{" + Join(Enumerable.Range(0, a.GetLength(1)).Select(j => a[i, j])) + "}");
            return "{" + string.Join(", ", rows) + "}";
        }
    }
}
