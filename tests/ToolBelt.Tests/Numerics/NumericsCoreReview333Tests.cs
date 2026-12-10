using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ToolBelt.Numerics;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Numerics
{
    // Regressions from review round 333 (numerics core, twenty-seventh pass): each test failed before its fix.
    public sealed class NumericsCoreReview333Tests
    {
        // ---------- Integration: the overflow fallback ----------

        // Past double range every panel was summed scaled by 2^-1100, which took any panel under about 6.7e7 to 0: 1e308,
        // −1e308 and then 1, 1 over a width of 10 integrated to 0, not 15, and with 1e9 to 15032385536. Graded against the
        // small panels alone, after huge ones that cancel exactly, in all three entry points.
        public void Trapezoid_OverflowFallback_KeepsSmallPanels()
        {
            double[] y = { 0, 1e308, 1e308, 0, -1e308, -1e308, 0, 1, 1 };
            Check.Equal(15.0, Integration.Trapezoid(y, 10));
            Check.Equal(15.0, Integration.CumulativeTrapezoid(y, 10).Last());
            Check.Equal(15.0, Integration.Trapezoid(Enumerable.Range(0, y.Length).Select(i => 10.0 * i).ToArray(), y));
            y[7] = y[8] = 1e9;
            Check.Equal(1.5e10, Integration.Trapezoid(y, 10));
            var rng = new Random(3331);
            for (int trial = 0; trial < 3000; trial++)
            {
                // Few significant bits, so the huge panels' scaled sum cancels exactly.
                double dx = Math.Pow(2, rng.Next(1, 40)), h = (8 + rng.Next(8)) * Math.Pow(2, 1020);
                var huge = new List<double> { 0, h, h, 0, -h, -h, 0 };
                var small = new List<double> { 0 };
                int count = rng.Next(1, 20);
                for (int i = 0; i < count; i++) small.Add((rng.NextDouble() - 0.5) * Math.Pow(2, rng.Next(-40, 40)));
                // The huge block first or last; it cancels exactly either way.
                bool first = rng.Next(2) == 0;
                var all = first ? huge.Concat(small.Skip(1)).ToList() : small.Concat(huge.Skip(1)).ToList();
                double want = 0;
                for (int i = 1; i < small.Count; i++) want += (small[i - 1] + small[i]) / 2 * dx;
                string what = $"trial {trial}";
                Close(want, Integration.Trapezoid(all, dx), what + " uniform");
                Close(want, Integration.CumulativeTrapezoid(all, dx).Last(), what + " cumulative");
                var xs = new double[all.Count];
                for (int i = 1; i < xs.Length; i++) xs[i] = xs[i - 1] + dx;
                Close(want, Integration.Trapezoid(xs, all), what + " uneven");
                // Every running value past the huge block is the small panels so far.
                if (first)
                {
                    double[] run = Integration.CumulativeTrapezoid(all, dx);
                    double part = 0;
                    for (int i = 1; i < small.Count; i++)
                    {
                        part += (small[i - 1] + small[i]) / 2 * dx;
                        Close(part, run[huge.Count - 1 + i], what + " running " + i);
                    }
                }
            }
            // Finite x ends 2^1024 apart: the width is halved in the fallback too. A panel of 2^1124 there cancels one of
            // −2^1124 (mean −2^103 over 2^1021), then a zero width, and the 2048 after them (2^-960 high, 2^971 wide) was lost.
            double t = Math.Pow(2, 1023), u = Math.Pow(2, 1021), v = Math.Pow(2, 971), f = Math.Pow(2, -960);
            Check.Equal(2048.0, Integration.Trapezoid(new[] { -t, t, t + u, t + u, t + u + v },
                new[] { Math.Pow(2, 100), Math.Pow(2, 100), -17 * Math.Pow(2, 100), f, f }));
            // What is left of the huge panels is added to the small ones, both when it is in range and when only the
            // two together are (2^1024 less 4.5·2^969).
            double m = Math.Pow(2, 1023), c = Math.Pow(2, 972), sm = Math.Pow(2, 968), a = Math.Pow(2, 969);
            Check.Equal(Math.Pow(2, 973) + 3 * Math.Pow(2, 967),
                Integration.Trapezoid(new[] { 0, m, m, m, 0, -m, -m, -m, 0, c, c, sm, sm }, 1));
            Close(m - 4.5 * a + m, Integration.Trapezoid(new[] { 0, m, m, 0, -a, -a, -a, -a, -a }, 1), "just in range");
            double[] uneven = { 0, m, m, m, 0, -m, -m, -m, 0, c, c, sm, sm };
            Check.Equal(Math.Pow(2, 973) + 3 * Math.Pow(2, 967), Integration.Trapezoid(Enumerable.Range(0, 13).Select(i => (double)i).ToArray(), uneven));
            // A panel 2^1024 wide but low enough to fit (2^-60 high: 2^964) is added at its full width.
            Check.Equal(Math.Pow(2, 964), Integration.Trapezoid(new[] { -t, t, t + u, t + 2 * u, t + 2 * u },
                new[] { Math.Pow(2, -60), Math.Pow(2, -60), Math.Pow(2, 104), -Math.Pow(2, 105), 0 }));
            // Past double range it is still a signed infinity.
            Check.Equal(double.PositiveInfinity, Integration.Trapezoid(new double[] { 1e308, 1e308, 1, 1 }, 10));
            Check.Equal(double.NegativeInfinity, Integration.Trapezoid(new double[] { -1e308, -1e308, 1, 1 }, 10));
        }

        private static void Close(double expected, double actual, string what) =>
            Check.True(Math.Abs(actual - expected) <= 1e-12 * Math.Abs(expected) + 1e-300,
                $"{what}: {actual.ToString("R", CultureInfo.InvariantCulture)}, want {expected.ToString("R", CultureInfo.InvariantCulture)}");

        // ---------- Polynomial.Fit: subnormal y at small x, and coefficients past the double range ----------

        // The final scaling charged a whole subnormal step to every subnormal coefficient, exact or not, so the exact fit
        // {0, 3ε} to 0, 3ε, 6ε, 9ε, 12ε at x = 0..4 was refused as "x this large".
        public void Fit_SubnormalY_SmallX_Fits()
        {
            double e = double.Epsilon;
            Polynomial p = Polynomial.Fit(new double[] { 0, 1, 2, 3, 4 }, new[] { 0, 3 * e, 6 * e, 9 * e, 12 * e }, 1);
            Check.Equal(0.0, p.Coefficients[0]);
            Check.Equal(3 * e, p.Coefficients[1]);
            var rng = new Random(3332);
            for (int trial = 0; trial < 3000; trial++)
            {
                int degree = rng.Next(0, 3), n = degree + 1 + rng.Next(0, 4);
                long b = rng.Next(-50, 51), a = rng.Next(-20, 21), c = degree == 2 ? rng.Next(-5, 6) : 0;
                if (degree == 0) a = 0;
                var x = new double[n];
                var y = new double[n];
                for (int i = 0; i < n; i++)
                {
                    x[i] = i;
                    y[i] = (b + a * i + c * i * i) * e;
                }
                p = Polynomial.Fit(x, y, degree);
                for (int i = 0; i < n; i++)
                    Check.True(Math.Abs(p.Evaluate(x[i]) - y[i]) <= e, $"trial {trial}: {p} at {i}");
            }
        }

        // A coefficient past the double range came back as ∞ ({0, 0.5} to {0, 1.5e308} gave {-2e292, ∞}, which evaluates
        // to NaN at 0); the reviewer found 1,338 in 20,000 exactly determined fits. Now refused, and every fit returned
        // has finite coefficients that fit the data.
        public void Fit_CoefficientPastRange_IsRefused()
        {
            Check.Throws<InvalidOperationException>(() => Polynomial.Fit(new double[] { 0, 0.5 }, new[] { 0, 1.5e308 }, 1));
            var rng = new Random(3333);
            int refused = 0, fitted = 0;
            for (int trial = 0; trial < 5000; trial++)
            {
                int degree = rng.Next(1, 4);
                double span = Math.Pow(2, -rng.Next(0, 6));
                var x = new double[degree + 1];
                var y = new double[degree + 1];
                for (int i = 0; i <= degree; i++)
                {
                    x[i] = span * i;
                    y[i] = (rng.NextDouble() - 0.5) * 2 * double.MaxValue;
                }
                Polynomial p;
                try { p = Polynomial.Fit(x, y, degree); }
                catch (InvalidOperationException) { refused++; continue; }
                fitted++;
                foreach (double c in p.Coefficients)
                    Check.False(double.IsNaN(c) || double.IsInfinity(c), $"trial {trial}: {p}");
                for (int i = 0; i <= degree; i++)
                    Check.False(double.IsNaN(p.Evaluate(x[i])), $"trial {trial}: NaN at {x[i]}");
            }
            Check.True(refused > 100 && fitted > 100, $"refused {refused}, fitted {fitted}");
        }

        // Expanded with p1 = 1/scale, a scale near 2^-1060 overflowed p1 and its powers though the coefficient fits: an
        // exact y = 2^160·x at x = k·2^-1060 came back {5e-287, ∞}, and y = x² at x = k·2^-520 {0, -3.9e-172, ∞}. Graded
        // over random monomials at x scales across the whole double range, each of which fits exactly.
        public void Fit_ExtremeXScale_FitsExactMonomials()
        {
            double[] x = Enumerable.Range(1, 5).Select(k => k * Math.Pow(2, -1060)).ToArray();
            Polynomial p = Polynomial.Fit(x, x.Select(v => Math.Pow(2, 160) * v).ToArray(), 1);
            Check.True(Math.Abs(p.Coefficients[1] / Math.Pow(2, 160) - 1) < 1e-12, p.ToString());
            x = Enumerable.Range(1, 5).Select(k => k * Math.Pow(2, -520)).ToArray();
            p = Polynomial.Fit(x, x.Select(v => v * v).ToArray(), 2);
            Check.True(Math.Abs(p.Coefficients[2] - 1) < 1e-9, p.ToString());
            var rng = new Random(3334);
            for (int trial = 0; trial < 4000; trial++)
            {
                int degree = rng.Next(1, 4), n = degree + 1 + rng.Next(0, 4), s = rng.Next(-1060, 1000);
                // The monomial 2^t·x^degree with every value well inside the normal range.
                int lo = Math.Max(-1000, -900 - s * degree), hi = Math.Min(1000, 900 - s * degree);
                if (lo > hi) continue;
                int t = rng.Next(lo, hi + 1);
                double c = Math.Pow(2, t);
                var xs = new double[n];
                var ys = new double[n];
                for (int i = 0; i < n; i++)
                {
                    xs[i] = (i + 1) * Math.Pow(2, s);
                    ys[i] = Math.Pow(2, t + s * degree) * Math.Pow(i + 1, degree); // exact; x^degree alone may leave the range
                }
                string what = $"trial {trial}: 2^{t}·x^{degree} at 2^{s}";
                try { p = Polynomial.Fit(xs, ys, degree); }
                catch (InvalidOperationException ex) { throw new CheckFailedException(what + ": " + ex.Message); }
                Check.True(Math.Abs(p.Coefficients[degree] / c - 1) < 1e-6, what + ": " + p);
                double yMax = ys.Max(Math.Abs);
                for (int i = 0; i < n; i++)
                    Check.True(Math.Abs(p.Evaluate(xs[i]) - ys[i]) <= 1e-9 * yMax, what + " at " + i + ": " + p);
            }
            // A line across ±a near the top of the range has a subnormal slope whose rounding costs about 2^-52 of y at x = a:
            // kept, where weighed in the wrong units of x it would be a refusal.
            for (int trial = 0; trial < 2000; trial++)
            {
                double end = Math.Min(double.MaxValue, (1 + rng.NextDouble()) * Math.Pow(2, 1022)), b = 0.5 + 1.5 * rng.NextDouble();
                double[] xs = { -end, 0, end }, ys = { -b, 0, b };
                try { p = Polynomial.Fit(xs, ys, 1); }
                catch (InvalidOperationException ex) { throw new CheckFailedException($"line {trial} across {end:R}: {ex.Message}"); }
                for (int i = 0; i < 3; i++) Check.True(Math.Abs(p.Evaluate(xs[i]) - ys[i]) <= 1e-9 * b, $"line {trial}: {p}");
            }
        }
    }
}
