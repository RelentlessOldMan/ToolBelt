using System;
using ToolBelt.Numerics;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Numerics
{
    // Regressions from review round 332 (numerics core, twenty-sixth pass): each test failed before its fix.
    public sealed class NumericsCoreReview332Tests
    {
        // Round 331 rescued an overflowing extrapolation in quarters, but two slopes that are the same infinity gave
        // ∞ − ∞ there: RichardsonDerivative(x => 1e308·(x·1e10), 0, h: 1e-20) was NaN for the slope 1e318, where
        // Derivative gives ∞.
        public void Richardson_BothSlopesInfinite_StaysInfinite()
        {
            Check.Equal(double.PositiveInfinity, Differentiation.Derivative(x => 1e308 * (x * 1e10), 0, h: 1e-20));
            Check.Equal(double.PositiveInfinity, Differentiation.RichardsonDerivative(x => 1e308 * (x * 1e10), 0, h: 1e-20));
            Check.Equal(double.NegativeInfinity, Differentiation.RichardsonDerivative(x => -1e308 * (x * 1e10), 0, h: 1e-20));
        }

        // Newton's own central difference overflowed though the slope fits: on 1e307·(x − 1e8) from 1e8 + 5 it got ∞,
        // stepped 0 and stopped "not converged" at 100000005. Graded over random lines whose differences overflow.
        public void Newton_NumericDerivativeOverflows_Converges()
        {
            var r = RootFinding.Newton(x => 1e307 * (x - 1e8), 1e8 + 5);
            Check.True(r.Converged, "1e307: " + r.Message);
            Check.Equal(1e8, r.Root);
            r = RootFinding.Newton(x => 1e305 * (x - 1e10 - 0.5), 1e10);
            Check.True(r.Converged, "1e305: " + r.Message);
            Check.Equal(1e10 + 0.5, r.Root);
            // A step past the doubles: x0 + h overflowed to ∞, and f(∞) made the derivative "vanish".
            foreach (double x0 in new[] { double.MaxValue, -double.MaxValue })
            {
                r = RootFinding.Newton(x => x - Math.Sign(x0) * 1.7e308, x0);
                Check.True(r.Converged, x0 + ": " + r.Message);
                Check.Equal(Math.Sign(x0) * 1.7e308, r.Root);
            }
            var rng = new Random(3321);
            for (int trial = 0; trial < 2000; trial++)
            {
                double root = (rng.NextDouble() - 0.5) * Math.Pow(10, rng.Next(0, 12));
                double h = 1e-7 * Math.Max(1, Math.Abs(root));
                // A slope whose f(x0 ± h) lands in (MaxValue/2, MaxValue) from x0 a few h from the root.
                double x0 = root + (rng.Next(2) == 0 ? 1 : -1) * h * (1 + rng.Next(4));
                double slope = (rng.Next(2) == 0 ? 1 : -1) * double.MaxValue * (0.55 + 0.4 * rng.NextDouble()) / (Math.Abs(x0 - root) + h);
                if (double.IsInfinity(slope)) continue;
                var t = RootFinding.Newton(x => slope * (x - root), x0);
                Check.True(t.Converged, $"trial {trial}: {t.Message}");
                Check.True(Math.Abs(t.Root - root) <= 1e-12 + 4 * 2.220446049250313e-16 * Math.Abs(root), $"trial {trial}: {t.Root} for {root}");
            }
        }

        // The expansion back to powers of x underflowed: a degree-2 fit of y = k² on x = x0·(1 + k/10) needs an x²
        // coefficient near 1e-338 at x0 = 1e170, which became 0, and the fit came back degree 1 missing y by 196 (at 1e162
        // it was subnormal and missed by 41). Such a fit is now refused; one it does return must fit the data.
        public void Fit_LargeX_FitsOrRefuses()
        {
            double[] y = { 0, 1, 4, 9, 16 };
            foreach (double x0 in new[] { 1e162, 1e170, 1e300 })
                Check.Throws<InvalidOperationException>(() => Polynomial.Fit(Xs(x0, x0 / 10, 5), y, 2));
            // Close x near 1e300 gave −2e-276·x + 9.998e23, and wide x gave about 0 for y = 1 at 1e300.
            double[] close = { 1e300, 1e300 * (1 + 1e-12), 1e300 * (1 + 2e-12), 1e300 * (1 + 3e-12) };
            Check.Throws<InvalidOperationException>(() => Polynomial.Fit(close, new double[] { 1, 2, 5, 10 }, 2));
            Check.Throws<InvalidOperationException>(() => Polynomial.Fit(new[] { -1e300, 0, 1e300, 1.5e300 }, new[] { 1, 0, 1, 2.25 }, 2));
            // Tiny y makes a normal x² coefficient subnormal, which loses precision the fit needs (near 1e-5 of y). Large
            // y keeps it normal: refused while the expansion's own units underflowed it, it fits since round 333.
            double[] bigX = Xs(1e162, 1e161, 5), bigY = { 0, 1e30, 4e30, 9e30, 16e30 };
            Check.True(MaxMiss(Polynomial.Fit(bigX, bigY, 2), bigX, bigY) < 1e-9 * 16e30, "large y");
            Check.Throws<InvalidOperationException>(() => Polynomial.Fit(Xs(1e60, 1e59, 5), new[] { 0, 1e-200, 4e-200, 9e-200, 16e-200 }, 2));
            // A loss too small to matter is kept: a slope across ±1.7e308 is subnormal (about 50 bits) and fits.
            double[] wide = { -1.7e308, 0, 1.7e308 }, line = { -1, 0, 1 };
            Check.True(MaxMiss(Polynomial.Fit(wide, line, 1), wide, line) < 1e-12, "slope across the range");
            Check.Equal(5e-324, Polynomial.Fit(new double[] { 0, 1 }, new[] { 5e-324, 5e-324 }, 0).Evaluate(0.5));
            Check.Equal(5e-324, Polynomial.Fit(new double[] { 0, 0 }, new[] { 5e-324, 5e-324 }, 0).Evaluate(0)); // all x zero
            // Degree 0 and 1 have nothing to lose: their coefficients in x stay in range.
            Check.Equal(3.0, Polynomial.Fit(close, new double[] { 3, 3, 3, 3 }, 0).Evaluate(1e300));
            Check.True(MaxMiss(Polynomial.Fit(Xs(1e300, 1e299, 5), new double[] { 0, 1, 2, 3, 4 }, 1), Xs(1e300, 1e299, 5), new double[] { 0, 1, 2, 3, 4 }) < 1e-9, "linear 1e300");
            Check.True(MaxMiss(Polynomial.Fit(Xs(1e150, 1e149, 5), y, 2), Xs(1e150, 1e149, 5), y) < 1e-9, "1e150");
            var rng = new Random(3322);
            int fitted = 0, refused = 0;
            for (int trial = 0; trial < 3000; trial++)
            {
                int degree = 1 + rng.Next(3), n = degree + 1 + rng.Next(6);
                double x0 = (rng.Next(2) == 0 ? 1 : -1) * Math.Pow(10, rng.Next(0, 308) * rng.NextDouble());
                double sp = Math.Abs(x0) * Math.Pow(10, -rng.Next(0, 4)) * (0.5 + rng.NextDouble());
                if (double.IsInfinity(x0 + n * sp)) continue;
                var x = Xs(x0, sp, n);
                var yy = new double[n];
                for (int k = 0; k < n; k++) yy[k] = Math.Pow(k, degree) - 3 * k + 2;
                Polynomial p;
                try { p = Polynomial.Fit(x, yy, degree); }
                catch (InvalidOperationException) { refused++; Check.True(Math.Abs(x0) > 1e100, $"refused at {x0}"); continue; }
                fitted++;
                Check.True(MaxMiss(p, x, yy) <= 1e-6 * Math.Pow(n, degree), $"trial {trial}: x0 {x0}, sp {sp}, degree {degree}");
            }
            Check.True(fitted > 1500 && refused > 100, $"fitted {fitted}, refused {refused}");
        }

        private static double[] Xs(double x0, double sp, int n)
        {
            var x = new double[n];
            for (int k = 0; k < n; k++) x[k] = x0 + k * sp;
            return x;
        }

        private static double MaxMiss(Polynomial p, double[] x, double[] y)
        {
            double worst = 0;
            for (int k = 0; k < x.Length; k++) worst = Math.Max(worst, Math.Abs(p.Evaluate(x[k]) - y[k]));
            return worst;
        }
    }
}
