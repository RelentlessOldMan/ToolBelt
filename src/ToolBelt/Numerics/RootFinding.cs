// ToolBelt drop-in — fully self-contained (BCL only).
using System;

namespace ToolBelt.Numerics
{
    /// <summary>The outcome of a root search: whether it converged, the estimate, and diagnostics.</summary>
    public sealed class RootResult
    {
        internal RootResult(bool converged, double root, int iterations, double residual, string message)
        {
            Converged = converged;
            Root = root;
            Iterations = iterations;
            Residual = residual;
            Message = message;
        }

        public bool Converged { get; }
        public double Root { get; }
        public int Iterations { get; }
        public double Residual { get; }
        public string Message { get; }
    }

    /// <summary>
    /// One-dimensional root finding. Bisection and Brent's method require a bracket where the function
    /// changes sign (either order); Brent is the robust default. Newton and secant iterate from a starting guess.
    /// The tolerance on x is absolute plus a few ulps of the root, so a root of any magnitude can converge. Every
    /// method reports non-convergence explicitly (including f returning NaN) rather than silently returning a
    /// meaningless value.
    /// </summary>
    public static class RootFinding
    {
        /// <summary>Bisection on a sign-changing bracket [a, b]. Converges if bracketed and f is continuous. A sign change
        /// where |f| ends larger than at both ends (a pole, as of 1/x at 0) is reported as not converged.</summary>
        public static RootResult Bisection(Func<double, double> f, double a, double b, double tolerance = 1e-12, int maxIterations = 200)
        {
            if (maxIterations < 1) throw new ArgumentOutOfRangeException(nameof(maxIterations), maxIterations, "Need at least one iteration.");
            if (f is null) throw new ArgumentNullException(nameof(f));
            RequireTolerance(tolerance);
            if (a > b) (a, b) = (b, a); // a reversed bracket made (b − a)/2 negative, so it "converged" at once
            // An infinite end made the midpoint equal it, which passed for an adjacent-doubles bracket: Bisection(x => x, −∞, 1)
            // reported the root −∞, and Brent the root 1 with residual 1.
            if (!IsFinite(a) || !IsFinite(b)) return Failure(double.NaN, 0, BracketMessage);
            double fa = f(a), fb = f(b);
            if (double.IsNaN(fa) || double.IsNaN(fb)) return Failure(double.NaN, 0, NaNMessage);
            if (fa == 0) return Success(a, 0, 0);
            if (fb == 0) return Success(b, 0, 0);
            if ((fa < 0) == (fb < 0))
                return Failure(double.NaN, 0, "f(a) and f(b) must have opposite signs to bracket a root.");
            double scale = Math.Max(Math.Abs(fa), Math.Abs(fb));

            for (int i = 1; i <= maxIterations; i++)
            {
                double m = 0.5 * a + 0.5 * b;
                double fm = f(m);
                if (double.IsNaN(fm)) return Failure(m, i, NaNMessage);
                // m == a or b: the bracket is two adjacent doubles, as tight as it can get.
                if (fm == 0 || 0.5 * (b - a) < Tol(tolerance, m) || m == a || m == b)
                    return Closed(m, i, fm, scale);
                if ((fm < 0) == (fa < 0)) { a = m; fa = fm; }
                else { b = m; fb = fm; }
            }
            return Failure(0.5 * a + 0.5 * b, maxIterations, "Maximum iterations reached without meeting the tolerance.");
        }

        /// <summary>Brent's method on a sign-changing bracket [a, b] — combines bisection, secant and inverse quadratic. A
        /// sign change where |f| ends larger than at both ends (a pole, as of 1/x at 0) is reported as not converged.</summary>
        public static RootResult Brent(Func<double, double> f, double a, double b, double tolerance = 1e-12, int maxIterations = 200)
        {
            if (maxIterations < 1) throw new ArgumentOutOfRangeException(nameof(maxIterations), maxIterations, "Need at least one iteration.");
            if (f is null) throw new ArgumentNullException(nameof(f));
            RequireTolerance(tolerance);
            // An infinite end made the midpoint equal it, which passed for an adjacent-doubles bracket: Bisection(x => x, −∞, 1)
            // reported the root −∞, and Brent the root 1 with residual 1.
            if (!IsFinite(a) || !IsFinite(b)) return Failure(double.NaN, 0, BracketMessage);
            double fa = f(a), fb = f(b);
            if (double.IsNaN(fa) || double.IsNaN(fb)) return Failure(double.NaN, 0, NaNMessage);
            if (fa == 0) return Success(a, 0, 0);
            if (fb == 0) return Success(b, 0, 0);
            if ((fa < 0) == (fb < 0))
                return Failure(double.NaN, 0, "f(a) and f(b) must have opposite signs to bracket a root.");

            double scale = Math.Max(Math.Abs(fa), Math.Abs(fb));
            if (Math.Abs(fa) < Math.Abs(fb)) { (a, b) = (b, a); (fa, fb) = (fb, fa); }

            double c = a, fc = fa, d = c;
            bool mflag = true;

            for (int i = 1; i <= maxIterations; i++)
            {
                double tol = Tol(tolerance, b);
                // As Bisection: a bracket of two adjacent doubles is as tight as it gets (a tolerance of 0 never ended).
                double mid = 0.5 * a + 0.5 * b;
                if (fb == 0 || Math.Abs(b - a) < tol || mid == a || mid == b)
                    return Closed(b, i, fb, scale);

                double s;
                if (fa != fc && fb != fc)
                {
                    // Inverse quadratic interpolation.
                    s = a * fb * fc / ((fa - fb) * (fa - fc))
                      + b * fa * fc / ((fb - fa) * (fb - fc))
                      + c * fa * fb / ((fc - fa) * (fc - fb));
                }
                else
                {
                    s = b - fb * (b - a) / (fb - fa); // secant
                }

                double lo = 0.75 * a + 0.25 * b;
                bool useBisection =
                    !Between(s, lo, b) ||
                    (mflag && Math.Abs(s - b) >= Math.Abs(b - c) / 2) ||
                    (!mflag && Math.Abs(s - b) >= Math.Abs(c - d) / 2) ||
                    (mflag && Math.Abs(b - c) < tol) ||
                    (!mflag && Math.Abs(c - d) < tol);

                if (useBisection) { s = 0.5 * a + 0.5 * b; mflag = true; }
                else mflag = false;

                double fs = f(s);
                if (double.IsNaN(fs)) return Failure(s, i, NaNMessage);
                d = c;
                c = b; fc = fb;
                if ((fa < 0) != (fs < 0)) { b = s; fb = fs; }
                else { a = s; fa = fs; }
                if (Math.Abs(fa) < Math.Abs(fb)) { (a, b) = (b, a); (fa, fb) = (fb, fa); }
            }
            return Failure(b, maxIterations, "Maximum iterations reached without meeting the tolerance.");
        }

        /// <summary>Newton-Raphson from <paramref name="x0"/>; uses a numerical derivative if none is supplied.</summary>
        public static RootResult Newton(Func<double, double> f, double x0, Func<double, double>? derivative = null,
            double tolerance = 1e-12, int maxIterations = 100)
        {
            if (maxIterations < 1) throw new ArgumentOutOfRangeException(nameof(maxIterations), maxIterations, "Need at least one iteration.");
            if (f is null) throw new ArgumentNullException(nameof(f));
            RequireTolerance(tolerance);
            // f(∞) = 0 (1/x, e^−x) "converged" at ∞, and f ≡ 0 at NaN, as Brent once did; a root must be a finite x.
            if (!IsFinite(x0)) return Failure(double.NaN, 0, "The starting guess x0 must be finite.");
            double x = x0;
            for (int i = 1; i <= maxIterations; i++)
            {
                double fx = f(x);
                if (double.IsNaN(fx)) return Failure(x, i, NaNMessage);
                if (fx == 0) return Success(x, i, fx);
                // f past the double range (x² − 2 at 1e200) has no step to take; it was blamed on the step.
                if (double.IsInfinity(fx)) return Failure(x, i, "f overflowed the double range; Newton's method cannot proceed.");
                // A small residual alone is not convergence (1e-15·(x − 5) is below 1e-12 at 0, e^−x at 28): the step
                // must vanish too, as the tolerance is on x.
                double dfx = derivative != null ? derivative(x) : NumericDerivative(f, x, fx);
                if (derivative == null && double.IsNaN(dfx))
                    return Failure(x, i, "f is not finite either side of x, so its derivative cannot be estimated; supply one.");
                if (dfx == 0 || double.IsNaN(dfx))
                {
                    if (Math.Abs(fx) < tolerance && ChangesSign(f, x, Tol(tolerance, x))) return Success(x, i, fx);
                    // A supplied derivative that returns NaN has not vanished; it was told it had.
                    return Failure(x, i, double.IsNaN(dfx)
                        ? "The derivative returned NaN; Newton's method cannot proceed."
                        : "Derivative vanished; Newton's method cannot proceed.");
                }
                double next = x - fx / dfx;
                // An overflowing step (x² − 2 from 1e308: f and f′ both ∞) went on as NaN and was reported as f returning
                // NaN, with a root of NaN; Secant names it.
                if (double.IsNaN(next) || double.IsInfinity(next)) return Failure(x, i, "Newton's step overflowed the double range.");
                double t = Tol(tolerance, next);
                if (Math.Abs(next - x) < t)
                {
                    // A tiny step only means |f / f'| is small, which a wrong or huge derivative also gives (x − 1 with
                    // f' = 1e300 "converged" at 5). Accept it when a root is really there: a small residual, or f
                    // changing sign within the tolerance either side.
                    double fn = f(next);
                    if (Math.Abs(fn) < tolerance || fn == 0 || ChangesSign(f, next, t))
                        return Success(next, i, fn);
                    return Failure(next, i, "Newton's step vanished but f has no root near it; check the derivative.");
                }
                x = next;
            }
            return Failure(x, maxIterations, "Maximum iterations reached without convergence.");
        }

        private static bool ChangesSign(Func<double, double> f, double x, double t)
        {
            double lo = f(x - t), hi = f(x + t);
            return (lo <= 0 && hi >= 0) || (lo >= 0 && hi <= 0);
        }

        /// <summary>Secant method from two starting guesses.</summary>
        public static RootResult Secant(Func<double, double> f, double x0, double x1,
            double tolerance = 1e-12, int maxIterations = 100)
        {
            if (maxIterations < 1) throw new ArgumentOutOfRangeException(nameof(maxIterations), maxIterations, "Need at least one iteration.");
            if (f is null) throw new ArgumentNullException(nameof(f));
            RequireTolerance(tolerance);
            // As Newton: 1/x "converged" at a guess of ∞.
            if (!IsFinite(x0) || !IsFinite(x1)) return Failure(double.NaN, 0, "The starting guesses x0 and x1 must be finite.");
            double f0 = f(x0), f1 = f(x1);
            for (int i = 1; i <= maxIterations; i++)
            {
                if (double.IsNaN(f0) || double.IsNaN(f1)) return Failure(x1, i, NaNMessage);
                if (f1 == 0) return Success(x1, i, f1);
                if (f1 == f0)
                {
                    if (Math.Abs(f1) < tolerance && ChangesSign(f, x1, Tol(tolerance, x1))) return Success(x1, i, f1);
                    return Failure(x1, i, "Secant step divided by zero (equal function values).");
                }
                // As Newton: a small residual is not enough (a flat e^−x, a triple root); the step must vanish.
                double next = x1 - f1 * (x1 - x0) / (f1 - f0);
                // Guesses or values far apart overflowed x1 − x0 or f1 − f0 (1e308 and −1e308 for x / 2 stepped to ∞,
                // and f(∞) failed as "f returned NaN"): the same step from halves.
                if (!IsFinite(next) && IsFinite(f0) && IsFinite(f1))
                    next = x1 - 2 * (0.5 * f1 / (0.5 * f1 - 0.5 * f0) * (0.5 * x1 - 0.5 * x0));
                if (!IsFinite(next)) return Failure(x1, i, "The secant step overflowed the double range.");
                double t = Tol(tolerance, next);
                if (Math.Abs(next - x1) < t)
                {
                    double fn = f(next);
                    if (Math.Abs(fn) < tolerance || fn == 0 || ChangesSign(f, next, t))
                        return Success(next, i, fn);
                    return Failure(next, i, "Secant step vanished but f has no root near it.");
                }
                x0 = x1; f0 = f1;
                x1 = next; f1 = f(x1);
            }
            return Failure(x1, maxIterations, "Maximum iterations reached without convergence.");
        }

        private const string BracketMessage = "The bracket ends a and b must be finite.";
        private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
        private const string NaNMessage = "f returned NaN; the function is not defined there.";

        // Absolute tolerance plus four ulps of the estimate (Brent's zeroin): an absolute 1e-12 alone is
        // unreachable for a root near 1e10, whose spacing between doubles is 2e-6.
        // NaN made every convergence test false (Bisection) or true (Brent "converged" at once).
        private static void RequireTolerance(double tolerance)
        {
            if (!(tolerance >= 0) || double.IsInfinity(tolerance))
                throw new ArgumentOutOfRangeException(nameof(tolerance), tolerance, "Tolerance must be non-negative and finite.");
        }

        private static double Tol(double tolerance, double x) => tolerance + 4 * 2.220446049250313e-16 * Math.Abs(x);

        // Central difference with a step relative to |x|, so x ± h differs from x at any magnitude. A difference of two
        // finite values that overflows is taken from halves, which are exact there: the slope can fit though the difference
        // does not (Newton on 1e307·(x − 1e8) from 1e8 + 5 got ∞, a zero step, and stopped short of the root).
        private static double NumericDerivative(Func<double, double> f, double x, double fx)
        {
            double h = 1e-7 * Math.Max(1, Math.Abs(x));
            double xp = x + h, xm = x - h;
            // One-sided where a step leaves the doubles: Newton on x − 1.7e308 from MaxValue took f(∞) and "vanished".
            if (double.IsInfinity(xp)) xp = x;
            else if (double.IsInfinity(xm)) xm = x;
            double fp = f(xp), fm = f(xm);
            // One-sided against f(x) where f is not finite on one side (x² − 2 at 1.34e154 overflows at x + h): the
            // central difference was ∞, the step 0, and Newton said the step vanished. NaN when neither side is finite.
            bool goodP = !double.IsNaN(fp) && !double.IsInfinity(fp), goodM = !double.IsNaN(fm) && !double.IsInfinity(fm);
            if (!goodP && !goodM) return double.NaN;
            if (!goodP) { fp = fx; xp = x; }
            else if (!goodM) { fm = fx; xm = x; }
            double d = fp - fm;
            if (double.IsInfinity(d)) return 2 * ((0.5 * fp - 0.5 * fm) / (xp - xm)); // an infinite f stays infinite in halves
            return d / (xp - xm);
        }

        private static bool Between(double s, double a, double b)
            => (s >= Math.Min(a, b)) && (s <= Math.Max(a, b));

        // A bracket that closed where |f| grew past both of its ends' is a pole, not a root: Bisection(x => 1/x, −1, 2)
        // "converged" at −2.3e-13 with a residual of −4.4e12.
        private static RootResult Closed(double root, int iterations, double residual, double scale)
            => Math.Abs(residual) <= scale ? Success(root, iterations, residual)
             : new RootResult(false, root, iterations, residual, "The bracket closed on a sign change where |f| grew past its ends: a pole, not a root.");

        private static RootResult Success(double root, int iterations, double residual)
            => new RootResult(true, root, iterations, residual, "Converged.");

        private static RootResult Failure(double root, int iterations, string message)
            => new RootResult(false, root, iterations, double.NaN, message);
    }
}
