// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace ToolBelt.Numerics
{
    /// <summary>
    /// A polynomial with real coefficients in ascending order (index i is the coefficient of xⁱ).
    /// Supports Horner evaluation, exact derivative and integral, least-squares fitting (Householder QR on
    /// centred, scaled x), and real-root finding for degree ≤ 3. Immutable.
    /// </summary>
    public sealed class Polynomial
    {
#if NETSTANDARD2_0
        // .NET Framework caps an array of elements wider than a byte at 0x7FEFFFFF; Array.MaxLength (0x7FFFFFC7) is .NET's.
        // A length between passed the check there and threw OutOfMemoryException.
        private static readonly int ArrayMaxLength = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription
            .StartsWith(".NET Framework", StringComparison.Ordinal) ? 0x7FEFFFFF : 0x7FFFFFC7;
#else
        private const int ArrayMaxLength = 0x7FFFFFC7;   // Array.MaxLength
#endif

        private readonly double[] _coefficients;

        /// <param name="coefficients">Ascending order: c₀ + c₁x + c₂x² + … Trailing zeros are trimmed; an empty
        /// array is the zero polynomial.</param>
        public Polynomial(params double[] coefficients)
        {
            if (coefficients is null) throw new ArgumentNullException(nameof(coefficients));
            if (coefficients.Length == 0) coefficients = new[] { 0.0 };
            int last = coefficients.Length - 1;
            while (last > 0 && coefficients[last] == 0) last--;
            _coefficients = new double[last + 1];
            Array.Copy(coefficients, _coefficients, last + 1);
            Coefficients = Array.AsReadOnly(_coefficients); // the bare array could be cast back and written
        }

        public IReadOnlyList<double> Coefficients { get; }

        /// <summary>The degree (0 for a constant, including the zero polynomial).</summary>
        public int Degree => _coefficients.Length - 1;

        /// <summary>Evaluates the polynomial at <paramref name="x"/> using Horner's method.</summary>
        public double Evaluate(double x)
        {
            // From the leading coefficient, not 0: 0·∞ made every polynomial NaN at ±∞ (5 gave NaN, x² at −∞ NaN for +∞).
            if (double.IsNaN(x)) return double.NaN;
            int last = _coefficients.Length - 1;
            double result = _coefficients[last];
            for (int i = last - 1; i >= 0; i--)
                result = result * x + _coefficients[i];
            if (!double.IsInfinity(x) && (double.IsNaN(result) || double.IsInfinity(result)))
            {
                // Horner can overflow partway to a value in range ({0.6M, −0.4M} at 3, M = double.MaxValue, gave −∞, not
                // −1.08e308, and Fit refused that fit): worked again as m·2^e with |m| < 1/2 and e ≥ 0, and rounded once at
                // the end. m·x stays below M/2, and so does a coefficient scaled by 2^-e where e > 0; at e = 0 the sum can
                // pass M only where the value itself does, past any return. (Scaling every coefficient by one power of two
                // up to 2^-2048 underflowed them all: x³ at 1e300 came out 0, not ∞.) e is kept as low as it can go, and an
                // overflow needs |x| ≥ 2^-53, so what a scaled coefficient loses below the subnormals is ~2^-1019 of m·x.
                // e is a long: it grows by up to ~1,080 a term, and an int wrapped after ~2 million terms near 1e308 and
                // dropped the leading part (x^3000000 + 5 at 1e308 gave 5).
                double m = 0;
                long e = 0;
                for (int i = last; i >= 0; i--)
                {
                    Normalize(ref m, ref e);
                    m = m * x + ScaleB(_coefficients[i], -e);
                    if (double.IsNaN(m) || double.IsInfinity(m)) return result; // only from a coefficient that is not finite
                }
                return ScaleB(m, e);
            }
            return result;
        }

        public Polynomial Derivative()
        {
            if (_coefficients.Length == 1) return new Polynomial(0.0);
            var d = new double[_coefficients.Length - 1];
            for (int i = 1; i < _coefficients.Length; i++) d[i - 1] = _coefficients[i] * i;
            return new Polynomial(d);
        }

        public Polynomial Integral(double constant = 0)
        {
            var integral = new double[_coefficients.Length + 1];
            integral[0] = constant;
            for (int i = 0; i < _coefficients.Length; i++) integral[i + 1] = _coefficients[i] / (i + 1);
            return new Polynomial(integral);
        }

        /// <summary>
        /// Least-squares polynomial fit of the given degree through the sample points. Solved by Householder QR
        /// on x centred and scaled to [-1, 1] (not the normal equations, which square the condition number), then
        /// expanded back to ascending coefficients in x. Throws <see cref="InvalidOperationException"/> when the x
        /// values cannot determine the fit (fewer distinct x than degree + 1, counted after the scaling), or when they
        /// determine it too poorly for doubles (the triangular factor's smallest diagonal below 10⁻¹⁵ of its largest), or
        /// when x is so large that a coefficient in x falls below the double range and the fit would miss y by more than
        /// 10⁻⁹ of its largest magnitude (degree 2 at x near 1e170 needs an x² coefficient near 1e-338), or likewise
        /// when a coefficient in x is past the double range (a slope of 3e308). A coefficient past the range whose term
        /// is within that bound (rounding noise at tiny x) is returned as 0. Throws too when the coefficients in x, each
        /// rounded to a double, cancel so that the fit evaluated at the data misses its least-squares values by more than
        /// that bound (degree 3 at x = 1e8 + 0..10 misses by about 3e6 for y in [−1, 1]): centre x first.
        /// </summary>
        public static Polynomial Fit(IReadOnlyList<double> x, IReadOnlyList<double> y, int degree)
        {
            if (x is null) throw new ArgumentNullException(nameof(x));
            if (y is null) throw new ArgumentNullException(nameof(y));
            if (x.Count != y.Count) throw new ArgumentException("x and y must have the same length.", nameof(y));
            if (degree < 0) throw new ArgumentOutOfRangeException(nameof(degree), degree, "Degree must be non-negative.");
            if (x.Count - 1 < degree) // not x.Count < degree + 1, which wrapped for int.MaxValue
                throw new ArgumentException($"Need at least {(long)degree + 1} points to fit degree {degree}.", nameof(x));

            int n = x.Count, m = degree + 1;
            // The n-long work arrays: on .NET Framework 0x7FF00000 points passed the check below and threw OutOfMemoryException.
            if (n > ArrayMaxLength)
                throw new ArgumentException($"{n} points are more than Array.MaxLength (0x7FFFFFC7; 0x7FEFFFFF on .NET Framework) holds.", nameof(x));
            if ((long)n * m > 0x7FFFFFC7) // Array.MaxLength: the n × (degree + 1) design matrix threw OutOfMemoryException
                throw new ArgumentOutOfRangeException(nameof(degree), degree, $"{n} points at degree {degree} need more than Array.MaxLength (0x7FFFFFC7) cells.");
            double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
            for (int k = 0; k < n; k++)
            {
                if (double.IsNaN(x[k]) || double.IsInfinity(x[k])) throw new ArgumentException($"x[{k}] is not finite.", nameof(x));
                if (double.IsNaN(y[k]) || double.IsInfinity(y[k])) throw new ArgumentException($"y[{k}] is not finite.", nameof(y));
                if (x[k] < lo) lo = x[k];
                if (x[k] > hi) hi = x[k];
            }
            // u = (x − shift) / scale lies in [-1, 1]. Halves first, so a range near ±double.MaxValue cannot overflow.
            double shift = 0.5 * lo + 0.5 * hi, scale = 0.5 * hi - 0.5 * lo;
            // Distinct subnormal x can halve to the same value ({0, 4.9e-324} gave scale 0): their difference is exact.
            if (scale == 0 && hi > lo) scale = hi - lo;
            if (scale == 0) scale = 1; // all x equal: only degree 0 is determined, and the rank check reports the rest

            // y is scaled by a power of two (exactly) so its largest magnitude is in [1, 2): the reflections' dot products
            // overflowed for y near double.MaxValue (a constant 1e308 fitted as ∞).
            double yMax = 0;
            for (int k = 0; k < n; k++) yMax = Math.Max(yMax, Math.Abs(y[k]));
            int ey = yMax > 0 ? Exponent(yMax) : 0;

            var a = new double[n, m];
            var b = new double[n];
            var us = new double[n];
            for (int k = 0; k < n; k++)
            {
                double u = (x[k] - shift) / scale, up = 1;
                us[k] = u;
                for (int j = 0; j < m; j++) { a[k, j] = up; up *= u; }
                b[k] = ScaleB(y[k], -ey);
            }

            // Counted exactly: a rank test on the diagonals alone needed a tolerance that grew with n (rounding grows with
            // it), and at 1e5 evenly spaced points it refused degree 30, which those points determine to 3e-13.
            Array.Sort(us);
            int distinct = 1;
            for (int k = 1; k < n && distinct < m; k++)
                if (us[k] != us[k - 1]) distinct++;
            if (distinct < m)
                throw new InvalidOperationException($"The x values do not determine a degree-{degree} fit (too few distinct x).");

            // Householder QR: reduce a to upper-triangular R, applying the same reflections to b.
            var diag = new double[m];
            var vtvs = new double[m];
            for (int j = 0; j < m; j++)
            {
                double norm = 0;
                for (int k = j; k < n; k++) norm = Hypot(norm, a[k, j]);
                double alpha = a[j, j] > 0 ? -norm : norm;
                diag[j] = alpha;
                if (norm == 0) continue;
                a[j, j] -= alpha;                 // v = column − alpha·e_j, stored in place
                double vtv = -2 * alpha * a[j, j]; // vᵀv = 2·norm·(norm + |a_jj|)
                vtvs[j] = vtv;
                for (int c = j + 1; c < m; c++)
                {
                    double dot = 0;
                    for (int k = j; k < n; k++) dot += a[k, j] * a[k, c];
                    double f = 2 * dot / vtv;
                    for (int k = j; k < n; k++) a[k, c] -= f * a[k, j];
                }
                double db = 0;
                for (int k = j; k < n; k++) db += a[k, j] * b[k];
                double fb = 2 * db / vtv;
                for (int k = j; k < n; k++) b[k] -= fb * a[k, j];
            }

            // Distinct x always give full rank, so this catches only a fit doubles cannot resolve (degree 39 on 40 evenly
            // spaced points has a ratio near 2e-16); the columns (powers of u in [-1, 1]) are well scaled.
            double maxDiag = 0;
            for (int j = 0; j < m; j++) maxDiag = Math.Max(maxDiag, Math.Abs(diag[j]));
            for (int j = 0; j < m; j++)
                if (!(Math.Abs(diag[j]) > maxDiag * 1e-15))
                    throw new InvalidOperationException($"The x values determine a degree-{degree} fit too poorly to solve in doubles.");

            var cu = new double[m];
            BackSolve(a, diag, b, cu);
            // One step of refinement on the residual, worked in double-double: the solve alone rounded the coefficients of
            // exact data ({0, 1} to {1, 1} at degree 0 gave 0.9999999999999999, {0, 1, 2} to {1, 2, 3} a line
            // 0.9999999999999998 + 1.0000000000000002·x), and a constant near double.MaxValue landed past it and was refused.
            var residual = new double[n];
            for (int k = 0; k < n; k++)
            {
                double u = (x[k] - shift) / scale, top = cu[m - 1], low = 0;
                for (int j = m - 2; j >= 0; j--)
                {
                    var (product, productError) = TwoProduct(top, u);
                    double sum = product + cu[j], bv = sum - product;
                    low = low * u + (productError + ((product - (sum - bv)) + (cu[j] - bv)));
                    top = sum;
                }
                double target = ScaleB(y[k], -ey), d = target - top, dv = d - target; // b now holds Qᵀb
                residual[k] = d + (((target - (d - dv)) + (-top - dv)) - low);
            }
            double[] correction = Correction(a, diag, vtvs, residual);
            for (int j = 0; j < m; j++)
                if (!double.IsNaN(correction[j]) && !double.IsInfinity(correction[j])) cu[j] += correction[j];

            // Expand Σ cu_j·((x − shift)/scale)^j into powers of x: Horner with the linear factor p0 + p1·x, in units of
            // x of 2^ex, scale's own power of two (so p1 is in (1/2, 1]), taken out of each coefficient once at the end.
            // With p1 = 1/scale, a scale near 2^-1060 made p1 and its powers infinite (an exact y = 2^160·x came back
            // with a slope of ∞) and one near 2^1000 underflowed them.
            // A coefficient in x can be too small for a double though its term is not: x² for x near 1e170 needs about
            // 1e-338, which became 0, and the fit came back degree 1, missing y = 0..16 by 196 (subnormal near 1e162, it
            // missed by 41). Each product rounded below the normal range loses at most 2^-1075 (or all of itself), which
            // costs its term that much times |x|^k at the largest |x|; a fit the sum of those spoils is refused. A loss
            // carried to a later step needs no count of its own: p1 is at most 1 and the largest |x| at least 1 in these
            // units, so the same value times p1 underflows into the next power, at a larger cost.
            var coeffs = new double[m];
            int ex = Exponent(scale);
            double lost = 0, lx = Lb(Math.Max(Math.Max(Math.Abs(lo), Math.Abs(hi)), double.Epsilon)) - ex; // all x zero: not −∞
            double p0 = -shift / scale, p1 = 1 / ScaleB(scale, -ex);
            coeffs[0] = cu[m - 1];
            for (int j = m - 2, len = 1; j >= 0; j--, len++)
            {
                for (int k = len; k >= 1; k--) coeffs[k] = Times(coeffs[k], p0, k, lx, ref lost) + Times(coeffs[k - 1], p1, k, lx, ref lost);
                coeffs[0] = Times(coeffs[0], p0, 0, lx, ref lost) + cu[j];
            }
            // Expanded from the fit in u, each coefficient in x carried that fit's rounding times x's offset to the power j,
            // and every step of the expansion rounded: at x = 1e6 + 0.1k, degree 2, the constant of 0.5x² − 999998x +
            // 499998000001 came out an ulp off, and the fit, evaluated at the data, missed its bound and was refused (as
            // were about 6% of exact integer polynomials at integer offsets whose rounded coefficients clear it). Where
            // every value is well inside the range (so nothing was lost above), the coefficients in x are expanded in
            // double-double, refined once against the data, and rounded once.
            if (lost == 0 && ExpandDoubleDouble(cu, shift, scale, ex, out double[] xHi, out double[] xLo))
            {
                RefineInX(a, diag, vtvs, x, y, ey, shift, scale, ex, xHi, xLo);
                coeffs = xHi;
            }
            // In y's units and x's from here, where a coefficient may also land below the normal range in the final scaling;
            // up to one subnormal step of y is y's own rounding (a constant fit to subnormal y). That rounding is counted
            // exactly (a subnormal scaled back is exact): charged a whole step, the exact fit {0, 3ε} to 0, 3ε, .., 12ε at
            // x = 0..4 was refused.
            double total = lost * Math.Pow(2, ey);
            bool past = false;
            for (int j = 0; j < m; j++)
            {
                double c = coeffs[j];
                coeffs[j] = ScaleB(c, ey - j * ex);
                // A coefficient past the double range came back as ∞ ({0, 0.5} to {0, 1.5e308} gave a slope of ∞, and the
                // fit evaluated to NaN at 0). It is dropped at the cost of its whole term, as an underflow is: refused
                // outright, the rounding noise of a coefficient whose true value is 0 refused fits at small x ({0, 1, 2, 3}
                // at x = k·1e-200, degree 2, is exactly 1e200·x).
                if (!(Math.Abs(coeffs[j]) <= double.MaxValue))
                {
                    past = true;
                    coeffs[j] = 0;
                    total += Math.Pow(2, Lb(Math.Abs(c)) + ey + j * lx);
                    continue;
                }
                double error = Math.Abs(c - ScaleB(coeffs[j], j * ex - ey));
                if (Math.Abs(coeffs[j]) < MinNormal) total += Math.Pow(2, Lb(error) + ey + j * lx); // exact: 2^-∞ = 0
            }
            if (!(total <= 1e-9 * yMax + double.Epsilon))
                throw new InvalidOperationException(past
                    ? $"A degree-{degree} fit to this data needs coefficients in x too large for doubles."
                    : $"A degree-{degree} fit at x this large needs coefficients in x too small for doubles.");
            // Coefficients in x, each right to an ulp, can still cancel: at x = 1e8 + 0..10, degree 3, terms near 1e22 sum
            // to y in [−1, 1], and the fit evaluated at the data missed it by about 3e6. It is measured at each x against
            // the fit in u, and refused past the same bound.
            var fitted = new Polynomial(coeffs);
            double miss = 0;
            for (int k = 0; k < n; k++)
            {
                double u = (x[k] - shift) / scale, inU = cu[m - 1];
                for (int j = m - 2; j >= 0; j--) inU = inU * u + cu[j];
                double gap = Math.Abs(fitted.Evaluate(x[k]) - ScaleB(inU, ey));
                if (!(gap <= miss)) miss = gap; // NaN too
            }
            if (!(miss <= 1e-6 * yMax + total + 8 * double.Epsilon))
                throw new InvalidOperationException(
                    $"A degree-{degree} fit to this data cannot be held as coefficients in x: they cancel to within their rounding at these x (centre x first).");
            return fitted;
        }

        private const double MinNormal = 2.2250738585072014e-308;

        // Σ cu_j·((x − shift)/scale)^j in powers of x (units of 2^ex), as Fit's expansion does, in double-double; false when
        // a value leaves [2^-450, 2^450] (or 0), where the products' errors could overflow or underflow.
        private static bool ExpandDoubleDouble(double[] cu, double shift, double scale, int ex, out double[] hi, out double[] lo)
        {
            int m = cu.Length;
            hi = new double[m];
            lo = new double[m];
            double s = ScaleB(scale, -ex), p0h = -shift / scale, p1h = 1 / s;
            // p0 and p1 are taken rounded: the refinement against the data that follows removes their error with the rest.
            if (!Safe(shift) || !Safe(scale) || !Safe(p0h)) return false;
            hi[0] = cu[m - 1];
            for (int j = m - 2, len = 1; j >= 0; j--, len++)
            {
                for (int k = len; k >= 0; k--)
                {
                    if (!Safe(hi[k]) || (k > 0 && !Safe(hi[k - 1]))) return false;
                    var (ah, al) = TimesDD(hi[k], lo[k], p0h);
                    var (bh, bl) = k > 0 ? TimesDD(hi[k - 1], lo[k - 1], p1h) : (cu[j], 0.0);
                    (hi[k], lo[k]) = PlusDD(ah, al, bh, bl);
                }
            }
            foreach (double c in hi)
                if (!Safe(c)) return false;
            return true;
        }

        // One step of refinement of the coefficients in x themselves (units of 2^ex and of y's 2^ey), in double-double:
        // the residual of y against them at the data, fitted in u by the same reflections and expanded, is added on.
        // Left as they are where a value leaves the safe range.
        private static void RefineInX(double[,] a, double[] diag, double[] vtvs, IReadOnlyList<double> x, IReadOnlyList<double> y,
            int ey, double shift, double scale, int ex, double[] hi, double[] lo)
        {
            int m = hi.Length, n = x.Count;
            var residual = new double[n];
            for (int k = 0; k < n; k++)
            {
                double t = ScaleB(x[k], -ex), ph = hi[m - 1], pl = lo[m - 1];
                if (!Safe(t)) return;
                for (int j = m - 2; j >= 0; j--)
                {
                    if (!Safe(ph)) return;
                    (ph, pl) = TimesDD(ph, pl, t);
                    (ph, pl) = PlusDD(ph, pl, hi[j], lo[j]);
                }
                if (!Safe(ph)) return;
                residual[k] = PlusDD(ScaleB(y[k], -ey), 0, -ph, -pl).Hi;
            }
            double[] cu = Correction(a, diag, vtvs, residual);
            // The correction is small next to the coefficients: expanded in doubles, its own rounding is second order.
            double p0 = -shift / scale, p1 = 1 / ScaleB(scale, -ex);
            var dc = new double[m];
            dc[0] = cu[m - 1];
            for (int j = m - 2, len = 1; j >= 0; j--, len++)
            {
                for (int k = len; k >= 1; k--) dc[k] = dc[k] * p0 + dc[k - 1] * p1;
                dc[0] = dc[0] * p0 + cu[j];
            }
            foreach (double c in dc)
                if (double.IsNaN(c) || double.IsInfinity(c)) return;
            for (int j = 0; j < m; j++) (hi[j], lo[j]) = PlusDD(hi[j], lo[j], dc[j], 0);
        }

        // The least-squares correction in u for a residual at the data: the reflections applied to it, then R solved.
        private static double[] Correction(double[,] a, double[] diag, double[] vtvs, double[] residual)
        {
            int m = diag.Length, n = residual.Length;
            for (int j = 0; j < m; j++)
            {
                if (diag[j] == 0) continue;
                double db = 0;
                for (int k = j; k < n; k++) db += a[k, j] * residual[k];
                double fb = 2 * db / vtvs[j];
                for (int k = j; k < n; k++) residual[k] -= fb * a[k, j];
            }
            var correction = new double[m];
            BackSolve(a, diag, residual, correction);
            return correction;
        }

        private static bool Safe(double v) => v == 0 || (Math.Abs(v) >= 3.5e-136 && Math.Abs(v) <= 2.9e135); // 2^-450, 2^450

        private static (double Hi, double Lo) TimesDD(double ah, double al, double b)
        {
            var (p, e) = TwoProduct(ah, b);
            e += al * b;
            double h = p + e;
            return (h, e - (h - p));
        }

        private static (double Hi, double Lo) PlusDD(double ah, double al, double bh, double bl)
        {
            double sum = ah + bh, v = sum - ah, e = ((ah - (sum - v)) + (bh - v)) + al + bl, h = sum + e;
            return (h, e - (h - sum));
        }

        // Solves R·c = b for the upper triangle above diag (R's diagonal), as Householder QR leaves them in a.
        private static void BackSolve(double[,] a, double[] diag, double[] b, double[] c)
        {
            for (int j = c.Length - 1; j >= 0; j--)
            {
                double sum = b[j];
                for (int k = j + 1; k < c.Length; k++) sum -= a[j, k] * c[k];
                c[j] = sum / diag[j];
            }
        }

        private static double Lb(double v) => Math.Log(v) / 0.69314718055994530942;

        private static double Times(double a, double b) => a == 0 || b == 0 ? 0 : a * b;

        // a·b for the term of x^k, adding to lost what rounding below the normal range took from it at |x| = 2^lx.
        private static double Times(double a, double b, int k, double lx, ref double lost)
        {
            double r = Times(a, b);
            if (Math.Abs(r) < MinNormal && a != 0 && b != 0)
                lost += Math.Pow(2, Math.Min(-1075, Lb(Math.Abs(a)) + Lb(Math.Abs(b))) + k * lx);
            return r;
        }

        /// <summary>The real roots, for degree 1 to 3, ascending, each the double nearest a root. Degree 0 has none; degree ≥ 4
        /// is not supported. A root beyond the double range is ±∞. A cubic whose turning point it passes within round-off of
        /// the coefficients, without crossing, also reports that turning point: it is taken for a double root that rounding
        /// the coefficients pushed over ((x − 0.1)²(x − 2) built in doubles has one), so it may not be an exact root of the
        /// coefficients as given. Throws <see cref="InvalidOperationException"/> when a coefficient is NaN or
        /// infinite.</summary>
        public double[] RealRoots()
        {
            // A NaN leading coefficient threw ArithmeticException from Math.Sign, and an infinite one gave −∞ as a root.
            foreach (double c in _coefficients)
                if (double.IsNaN(c) || double.IsInfinity(c))
                    throw new InvalidOperationException("Real roots need finite coefficients.");
            double[] roots;
            switch (Degree)
            {
                case 0:
                    return Array.Empty<double>();
                case 1:
                    roots = new[] { -_coefficients[0] / _coefficients[1] };
                    break;
                case 2:
                    roots = QuadraticRoots();
                    break;
                case 3:
                    roots = CubicRoots();
                    break;
                default:
                    throw new NotSupportedException("Real-root finding is supported for degree 1 to 3 only.");
            }
            // A root at zero came back as -0 from some formulas (x, x^2 + x, x^2) and +0 from others: it is +0.
            for (int i = 0; i < roots.Length; i++) roots[i] += 0.0;
            return roots;
        }

        public override string ToString()
        {
            var sb = new StringBuilder();
            for (int i = _coefficients.Length - 1; i >= 0; i--)
            {
                double c = _coefficients[i];
                if (c == 0 && _coefficients.Length > 1) continue;
                if (sb.Length > 0) sb.Append(c < 0 ? " - " : " + ");
                else if (c < 0) sb.Append('-');
                sb.Append(Format(Math.Abs(c)));
                if (i >= 1) sb.Append('x');
                if (i >= 2) sb.Append('^').Append(i.ToString(CultureInfo.InvariantCulture));
            }
            return sb.Length == 0 ? "0" : sb.ToString();
        }

        private double[] QuadraticRoots()
        {
            double a = _coefficients[2], b = _coefficients[1], c = _coefficients[0];
            // In y = x / 2^k, with k balancing a against c, scaled by a power of two (exact, roots unchanged) so the largest
            // coefficient is in [1, 2): b² can then neither overflow (x² + 1e200x + 1 gave [−∞, −0]) nor underflow
            // (−1e-320x² + 1e-320 gave [−0]). Scaling the coefficients alone flushed a small one to 0 when they spanned more
            // than the double range (1e300x² − 1e-300 gave [−0], not ±1e-300).
            int ea = Exponent(Math.Abs(a));
            int ec = c == 0 ? 0 : Exponent(Math.Abs(c));
            int k = c == 0 ? 0 : FloorDiv(ec - ea, 2);
            int e = ea + 2 * k;
            if (b != 0) e = Math.Max(e, Exponent(Math.Abs(b)) + k);
            if (c != 0) e = Math.Max(e, ec);
            double sa = ScaleB(a, 2 * k - e), sb = ScaleB(b, k - e), sc = ScaleB(c, -e);
            // b² − 4ac from exact products: rounded, it cancelled for close roots (1 + 3·2^-27 and 1 + 2^-25, coefficients
            // exact, came back as one root). The products' difference is exact where they are close (Sterbenz), and their
            // rounding errors are added back.
            var (bb, bbErr) = TwoProduct(sb, sb);
            var (ac, acErr) = TwoProduct(4 * sa, sc);
            double disc = (bb - ac) + (bbErr - acErr);
            if (disc < 0) return Array.Empty<double>();
            // Back to x = 2^k·y through the mantissas of a and c, so no quotient overflows or underflows on the way.
            double ma = ScaleB(a, -ea);
            if (disc == 0) return new[] { ScaleB(-sb / (2 * ma), e - k - ea) };
            // Stable form: (−b ± √D)/2a loses the small root to cancellation when b² ≫ 4ac.
            double q = -0.5 * (sb + (sb >= 0 ? Math.Sqrt(disc) : -Math.Sqrt(disc)));
            double r1 = ScaleB(q / ma, e - k - ea);
            double r2 = c == 0 ? c / q : ScaleB(ScaleB(c, -ec) / q, ec + k - e);
            return r1 <= r2 ? new[] { r1, r2 } : new[] { r2, r1 };
        }

        private const double Epsilon = 2.220446049250313e-16;

        // x·y as a rounded product and its exact error (Dekker, Veltkamp's split), for |x|, |y| at most about 2^995 and a
        // product whose error does not underflow; the quadratic's scaled coefficients are at most 4.
        private static (double Product, double Error) TwoProduct(double x, double y)
        {
            double p = x * y;
            var (xh, xl) = Split(x);
            var (yh, yl) = Split(y);
            return (p, ((xh * yh - p) + xh * yl + xl * yh) + xl * yl);
        }

        private static (double Hi, double Lo) Split(double x)
        {
            double c = 134217729.0 * x;                                   // 2^27 + 1
            double hi = c - (c - x);
            return (hi, x - hi);
        }

        // The number of distinct roots is decided exactly, by the sign of the discriminant of the coefficients as they are
        // (exact integers times one power of two, which changes neither its sign nor the ratios below). In floating point
        // it rounded either side of its tolerance: a double root came back as two (48(x − 10)²(x − 31/3) gave 9.9999987,
        // 10.0000014, 10.333; (x − 641)²(x − 649) failed the same way), and close distinct roots as one
        // ((x + 50249)(x + 50248)(x + 50244) gave −50247).
        private double[] CubicRoots()
        {
            BigInteger[] m = IntegerCoefficients();
            BigInteger a = m[3], b = m[2], c = m[1], d = m[0];
            BigInteger disc = 18 * a * b * c * d - 4 * b * b * b * d + b * b * c * c - 4 * a * c * c * c - 27 * a * a * d * d;
            if (disc.IsZero)
            {
                // For a(x − r)²(x − s): b² − 3ac = a²(r − s)², 9ad − bc = 2a²r(r − s)² and 4abc − 9a²d − b³ = a³s(r − s)².
                BigInteger p = b * b - 3 * a * c;
                if (p.IsZero) return new[] { Quotient(-b, 3 * a) }; // a triple root
                double r = Quotient(9 * a * d - b * c, 2 * p), s = Quotient(4 * a * b * c - 9 * a * a * d - b * b * b, a * p);
                return r == s ? new[] { r } : r < s ? new[] { r, s } : new[] { s, r };
            }
            // Each estimate is refined to the double nearest a root near it: as many distinct finite ones as the discriminant
            // says are the roots. Otherwise they are found from scratch: the estimates were 1e-4 off for roots 1 apart near
            // 1e5, 1e-300x³ − 1e300x² + 1 gave 0 and ∞ for −1e-150, 1e-150 and 1e600, and 1e-306x³ − 6x² + 11x − 6, with one
            // real root, gave two. A complex pair whose turning point the cubic passes within round-off is a double root
            // that rounding the coefficients pushed over ((x − 0.1)²(x − 2) built in doubles has one), and stays reported as
            // one when the estimates found it.
            double[] roots = ApproximateCubicRoots();
            if (roots.Length == (disc.Sign > 0 ? 3 : 1))
            {
                var refined = new double[roots.Length];
                for (int i = 0; i < roots.Length; i++)
                    refined[i] = double.IsInfinity(roots[i]) ? double.NaN : Refined(m, roots[i]);
                Array.Sort(refined);
                bool distinct = !double.IsNaN(refined[0]);
                for (int i = 1; i < refined.Length; i++) distinct &= refined[i - 1] < refined[i];
                if (distinct) return refined;
            }
            var exact = new List<double>();
            List<BigInteger> keys = ExactRoots(m);
            foreach (BigInteger key in keys)
            {
                double x = FromExtendedKey(key);
                exact.Add(x);
            }
            if (disc.Sign < 0 && roots.Length > 1 && keys.Count == 1)
            {
                // Only the turning point farther from the real root can be that double root: both lie on one side of it,
                // where the cubic keeps one sign, and the nearer one is the larger in magnitude, so it was never a root
                // (one real root near 745060 also gave both turning points, where the cubic is about 213 and 203).
                List<BigInteger> turns = ExactRoots(new[] { m[1], 2 * m[2], 3 * m[3] });
                if (turns.Count == 2)
                {
                    BigInteger t = keys[0] < turns[0] ? turns[1] : turns[0];
                    double x = FromExtendedKey(t);
                    if (!double.IsInfinity(x) && NearlyZero(m, t)) exact.Add(x);
                }
            }
            exact.Sort();
            for (int i = exact.Count - 1; i > 0; i--)
                if (exact[i] == exact[i - 1]) exact.RemoveAt(i);
            return exact.ToArray();
        }

        // The coefficients as integers times one power of two, exactly.
        private BigInteger[] IntegerCoefficients()
        {
            var m = new BigInteger[_coefficients.Length];
            var e = new int[m.Length];
            int min = int.MaxValue;
            for (int i = 0; i < m.Length; i++)
            {
                Decompose(_coefficients[i], out m[i], out e[i]);
                if (!m[i].IsZero) min = Math.Min(min, e[i]);
            }
            for (int i = 0; i < m.Length; i++) m[i] <<= e[i] - min;
            return m;
        }

        // x = mantissa·2^exponent exactly, for a finite x.
        private static void Decompose(double x, out BigInteger mantissa, out int exponent)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int be = (int)((bits >> 52) & 0x7FF);
            long f = bits & 0xFFFFFFFFFFFFFL;
            if (be == 0) be = 1; else f |= 1L << 52;
            mantissa = bits < 0 ? -f : f;
            exponent = be - 1075;
        }

        // The roots of the polynomial c (ascending integer coefficients, the leading one nonzero) as keys on an extended
        // double grid: doubles' spacing, with exponents up to 2^3021, past every root (at most 2^2152 for coefficients
        // from doubles), so nothing overflows. The turning points (the derivative's roots, recursively, each the grid point
        // nearest one) and an ulp either side of each split the grid into runs. A longer run is monotone, so a sign change
        // across it is one root, bisected on the exact sign of c. A one-ulp run beside a turning point may not be: a root
        // in it rounds to the nearer end, so it is decided by the signs at the ends and the exact midpoint (a root at 1 and
        // one just below 1 + 2^-52 lost the second when the turning point between them rounded to 1). Distinct roots that
        // share a grid point come back as one; two that lie in the same half-ulp, between which c turns, are not seen.
        private static List<BigInteger> ExactRoots(BigInteger[] c)
        {
            var points = new List<BigInteger> { -ExtendedLimit, ExtendedLimit };
            if (c.Length > 2)
            {
                var derivative = new BigInteger[c.Length - 1];
                for (int i = 1; i < c.Length; i++) derivative[i - 1] = i * c[i];
                foreach (BigInteger t in ExactRoots(derivative))
                    for (int d = -1; d <= 1; d++)
                        if (BigInteger.Abs(t + d) < ExtendedLimit) points.Add(t + d);
                points.Sort();
            }
            var roots = new List<BigInteger>();
            int previous = 0;
            for (int i = 0; i < points.Count; i++)
            {
                if (i > 0 && points[i] == points[i - 1]) continue;
                BigInteger q = points[i];
                int sign = ExtendedSign(c, q);
                if (i > 0 && q - points[i - 1] == 1)
                {
                    BigInteger p = points[i - 1];
                    int middle = MidSign(c, p, q);
                    if (middle == 0) roots.Add(BigInteger.Abs(p).IsEven ? p : q);
                    else
                    {
                        if (previous == -middle) roots.Add(p);
                        if (sign == -middle) roots.Add(q);
                    }
                }
                else if (sign != 0 && sign == -previous) roots.Add(Crossing(c, points[i - 1], q));
                if (sign == 0) roots.Add(q);
                previous = sign;
            }
            roots.Sort();
            return roots;
        }

        // Whether the polynomial c is 0 at the key within 8ε of the sum of its terms' magnitudes, the round-off of
        // evaluating it there in doubles.
        private static bool NearlyZero(BigInteger[] c, BigInteger key)
        {
            FromExtended(key, out BigInteger mx, out int ex);
            int n = c.Length - 1;
            if (ex >= 0) { mx <<= ex; ex = 0; }
            int s = -ex;
            BigInteger ax = BigInteger.Abs(mx), v = c[n], w = BigInteger.Abs(c[n]);
            for (int i = n - 1; i >= 0; i--)
            {
                v = v * mx + (c[i] << (s * (n - i)));
                w = w * ax + (BigInteger.Abs(c[i]) << (s * (n - i)));
            }
            return BigInteger.Abs(v) << 49 <= w;
        }

        // The largest key on the extended grid: biased exponent 4095, all mantissa bits set.
        private static readonly BigInteger ExtendedLimit = (BigInteger.One << 64) - 1;

        // An extended key as mantissa·2^exponent: a double's key (ordered bit pattern) where it is one.
        private static void FromExtended(BigInteger key, out BigInteger mantissa, out int exponent)
        {
            BigInteger magnitude = BigInteger.Abs(key);
            int be = (int)(magnitude >> 52);
            mantissa = magnitude & ((BigInteger.One << 52) - 1);
            if (be == 0) be = 1; else mantissa |= BigInteger.One << 52;
            if (key.Sign < 0) mantissa = -mantissa;
            exponent = be - 1075;
        }

        // The double an extended key rounds to: past double.MaxValue the grid's next point is 2^1024 and the midpoint is
        // the overflow threshold, so rounding on the grid already decided double.MaxValue or ∞.
        private static double FromExtendedKey(BigInteger key)
        {
            if (BigInteger.Abs(key) > Key(double.MaxValue)) return key.Sign > 0 ? double.PositiveInfinity : double.NegativeInfinity;
            return FromKey((long)key);
        }

        private static int ExtendedSign(BigInteger[] c, BigInteger key)
        {
            FromExtended(key, out BigInteger mx, out int ex);
            return SignAt(c, mx, ex);
        }

        // The grid point nearest the root of the polynomial c between the keys x and y, where its signs are nonzero and
        // differ: bisected, then the nearer of the last two by the sign at their exact midpoint (a tie goes to the even one).
        private static BigInteger Crossing(BigInteger[] c, BigInteger x, BigInteger y)
        {
            int sx = ExtendedSign(c, x);
            while (y - x > 1)
            {
                BigInteger mid = (x + y) >> 1;
                int s = ExtendedSign(c, mid);
                if (s == 0) return mid;
                if (s == sx) x = mid; else y = mid;
            }
            int sm = MidSign(c, x, y);
            if (sm == 0) return BigInteger.Abs(x).IsEven ? x : y;
            return sm == sx ? y : x;
        }

        // The sign of the polynomial c at the exact midpoint of the adjacent keys x and y.
        private static int MidSign(BigInteger[] c, BigInteger x, BigInteger y)
        {
            FromExtended(x, out BigInteger mx, out int ex);
            FromExtended(y, out BigInteger my, out int ey);
            int e = Math.Min(ex, ey);
            return SignAt(c, (mx << (ex - e)) + (my << (ey - e)), e - 1);
        }

        // The double nearest a root of the polynomial c, from an estimate x: the bracket around x widens by factors of 4 ulps
        // until the sign changes across it. NaN if it does not within the double range.
        private static double Refined(BigInteger[] c, double x)
        {
            long k = Key(x), lo = k, hi = k, low = Key(-double.MaxValue), high = Key(double.MaxValue);
            for (long step = 1; Sign(c, FromKey(lo)) * Sign(c, FromKey(hi)) > 0; step = step < 1L << 60 ? step * 4 : long.MaxValue)
            {
                if (lo == low && hi == high) return double.NaN;
                lo = step == long.MaxValue || k <= low + step ? low : k - step;
                hi = step == long.MaxValue || k >= high - step ? high : k + step;
            }
            return Sign(c, FromKey(lo)) == 0 ? FromKey(lo) : Sign(c, FromKey(hi)) == 0 ? FromKey(hi) : FromKey((long)Crossing(c, lo, hi));
        }

        // Doubles in order as integers (−0 and +0 both 0), and back.
        private static long Key(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            return bits >= 0 ? bits : long.MinValue - bits;
        }

        private static double FromKey(long k) => BitConverter.Int64BitsToDouble(k >= 0 ? k : long.MinValue - k);

        private static int Sign(BigInteger[] c, double x)
        {
            Decompose(x, out BigInteger mx, out int ex);
            return SignAt(c, mx, ex);
        }

        // The sign of the polynomial c at mx·2^ex, exactly: Horner on integers, times 2^(−n·ex) when ex is negative.
        private static int SignAt(BigInteger[] c, BigInteger mx, int ex)
        {
            int n = c.Length - 1;
            if (ex >= 0) { mx <<= ex; ex = 0; }
            int s = -ex;
            BigInteger v = c[n];
            for (int i = n - 1; i >= 0; i--) v = v * mx + (c[i] << (s * (n - i)));
            return v.Sign;
        }

        private double[] ApproximateCubicRoots()
        {
            // Monic x³ + bx² + cx + d, in x / 2^ks: dividing by a tiny leading coefficient overflowed (1e-10x³ + 1e300
            // gave [−0], not −2.15e103), so x is first scaled down just enough to keep b, c and d finite. ks is 0 for
            // ordinary coefficients, which divide directly.
            int ks = MonicShift();
            double b, c, d;
            if (ks == 0)
            {
                b = _coefficients[2] / _coefficients[3];
                c = _coefficients[1] / _coefficients[3];
                d = _coefficients[0] / _coefficients[3];
            }
            else
            {
                int e3 = Exponent(Math.Abs(_coefficients[3]));
                double m3 = ScaleB(_coefficients[3], -e3);
                b = ScaleB(_coefficients[2], -e3 - ks) / m3;
                c = ScaleB(_coefficients[1], -e3 - 2 * ks) / m3;
                d = ScaleB(_coefficients[0], -e3 - 3 * ks) / m3;
            }

            // Substitute x = σy with σ a power of two above every root's natural size (|b|, √|c|, ∛|d|): the cubic in y
            // has coefficients of at most 1, so nothing below overflows (roots near 1e120 cubed did) and the tolerances
            // are relative to a unit-sized problem. Scaling by a power of two is exact.
            double size = Math.Max(Math.Abs(b), Math.Max(Math.Sqrt(Math.Abs(c)), Cbrt(Math.Abs(d))));
            if (size == 0) return new[] { 0.0 }; // x³
            int k = Exponent(size) + 1;
            double B = ScaleB(b, -k), C = ScaleB(c, -2 * k), D = ScaleB(d, -3 * k);

            // Depress to t³ + pt + q via y = t − B/3.
            double p = C - B * B / 3.0;
            double q = 2 * B * B * B / 27.0 - B * C / 3.0 + D;
            double shift = B / 3.0;

            // "Zero" is judged against the round-off of the discriminant: q and p carry errors of a few ε times the size
            // of the terms that formed them, which moves q²/4 + p³/27 by about |q|·δq/2 + p²·δp/9. (A looser bound merged
            // roots 1e-5 apart into one.)
            double pScale = Math.Abs(C) + B * B / 3.0;
            double qScale = 2 * Math.Abs(B * B * B) / 27.0 + Math.Abs(B * C) / 3.0 + Math.Abs(D);
            double discriminant = q * q / 4.0 + p * p * p / 27.0;
            double discTol = 32 * Epsilon * (Math.Abs(q) * qScale / 2.0 + p * p * pScale / 9.0);
            var roots = new List<double>();

            if (discriminant > discTol)
            {
                double sqrtD = Math.Sqrt(discriminant);
                double t = Cbrt(-q / 2 + sqrtD) + Cbrt(-q / 2 - sqrtD);
                roots.Add(Polish(ScaleB(t - shift, k), b, c, d));
                // Just past the tolerance the "complex pair" may be a double root that rounding pushed over (the double
                // root of (x + 8.078125)²(x + 8.09375) was lost). A double root is a turning point where the cubic is 0
                // within the round-off of evaluating it there.
                if (discriminant <= 1024 * discTol) AddDoubleRoot(roots, B, C, D, k);
            }
            else if (discriminant < -discTol)
            {
                // Three distinct real roots (trigonometric method). Only the largest is taken from it: a root much
                // smaller than σ is lost in y (1 and 2 next to 1e110), so the other two come from deflating the cubic.
                double m = 2 * Math.Sqrt(-p / 3.0);
                double theta = Math.Acos(Clamp(3 * q / (p * m), -1, 1)) / 3.0;
                double largest = 0;
                for (int i = 0; i < 3; i++)
                {
                    double y = m * Math.Cos(theta - 2 * Math.PI * i / 3.0) - shift;
                    if (Math.Abs(y) > Math.Abs(largest)) largest = y;
                }
                double x1 = Polish(ScaleB(largest, k), b, c, d);
                roots.Add(x1);
                AddDeflated(roots, x1, b, c, d, real: true);
            }
            else if (Math.Abs(p) <= 1e-8 * pScale)
            {
                // p ≈ 0 and discriminant ≈ 0 ⇒ triple root at t = 0.
                roots.Add(ScaleB(-shift, k));
            }
            else
            {
                // Discriminant ~0: a double root and a single root (as far as y can tell).
                double ySimple = 3 * q / p - shift;
                double yDouble = -3 * q / (2 * p) - shift;
                if (Math.Abs(ySimple) >= Math.Abs(yDouble))
                {
                    // The "double" root may be two roots too small for y to separate (1e-300x³ + x² − 1 has −1e300 and
                    // ±1): deflate and let the quadratic decide.
                    double x1 = Polish(ScaleB(ySimple, k), b, c, d);
                    roots.Add(x1);
                    AddDeflated(roots, x1, b, c, d, real: false);
                    // Next to the double root f' is small, so x1 is only good to about ε·|f| / f' (3e-10 for
                    // (x + 8.078125)²(x + 8.09375)), and that error tipped the deflated pair to "complex": then the
                    // double root is the turning point where the cubic is 0 within round-off.
                    if (roots.Count == 1) AddDoubleRoot(roots, B, C, D, k);
                }
                else
                {
                    // The repeated root dominates; the simple one is −d / r², which keeps it when it is tiny.
                    double r = ScaleB(yDouble, k);
                    roots.Add(r);
                    roots.Add(Polish(-d / r / r, b, c, d));
                }
            }

            if (ks != 0)
                for (int i = 0; i < roots.Count; i++) roots[i] = ScaleB(roots[i], ks); // a root beyond the range is ±∞
            roots.Sort();
            return roots.ToArray();
        }

        // num / den rounded once to the nearest double (ties to even), subnormals included; beyond the range it is ±∞.
        private static double Quotient(BigInteger num, BigInteger den)
        {
            if (num.IsZero) return 0;
            bool negative = (num.Sign < 0) != (den.Sign < 0);
            num = BigInteger.Abs(num);
            den = BigInteger.Abs(den);
            // A quotient of at least 2^60, with a sticky bit for the remainder, rounds as the exact ratio does.
            long shift = BitLength(den) - BitLength(num) + 61;
            BigInteger q = BigInteger.DivRem(shift >= 0 ? num << (int)shift : num, shift >= 0 ? den : den << (int)-shift, out BigInteger rem);
            q = (q << 1) + (rem.IsZero ? 0 : 1);
            long top = BitLength(q) - 1 - shift - 1;           // floor(log2 of the quotient)
            if (top > 1023) return negative ? double.NegativeInfinity : double.PositiveInfinity;
            long ulp = Math.Max(top - 52, -1074);
            int drop = (int)(ulp + shift + 1);                 // bits of q below the result's ulp, at least 8
            BigInteger kept = q >> drop, rest = q - (kept << drop), half = BigInteger.One << (drop - 1);
            if (rest > half || (rest == half && !kept.IsEven)) kept += 1;
            double result = ScaleB((long)kept, (int)ulp);     // kept is at most 2^53 and on the result's grid: exact
            return negative ? -result : result;
        }

        private static long BitLength(BigInteger x)
        {
            byte[] bytes = x.ToByteArray();
            int i = bytes.Length - 1;
            while (i > 0 && bytes[i] == 0) i--;
            long n = 8L * i;
            for (int t = bytes[i]; t != 0; t >>= 1) n++;
            return n;
        }

        // The turning point of y³ + By² + Cy + D (|B|, |C|, |D| ≤ 1) at which the cubic is 0 within its evaluation error,
        // if there is one, as x = y·2^k.
        private static void AddDoubleRoot(List<double> roots, double B, double C, double D, int k)
        {
            double disc = B * B - 3 * C; // of 3y² + 2By + C
            if (disc < 0) return;
            double qq = -(B + (B >= 0 ? Math.Sqrt(disc) : -Math.Sqrt(disc)));
            if (qq == 0) return;
            double best = double.NaN, bestRatio = 1;
            foreach (double y in new[] { qq / 3, C / qq })
            {
                double f = ((y + B) * y + C) * y + D;
                double bound = 8 * Epsilon * (Math.Abs(y * y * y) + Math.Abs(B * y * y) + Math.Abs(C * y) + Math.Abs(D));
                double ratio = bound > 0 ? Math.Abs(f) / bound : (f == 0 ? 0 : double.PositiveInfinity);
                if (ratio <= bestRatio) { bestRatio = ratio; best = y; }
            }
            if (!double.IsNaN(best)) roots.Add(ScaleB(best, k));
        }

        // The ks that keeps every |c_i / c_3| / 2^((3 − i)·ks) below 2^1023, so the monic coefficients are finite, and where
        // it can at least 2^-1022, so none is lost to underflow (1e300x³ − 1e-300 gave [0], not 1e-200): the least ks ≥ 0
        // for the first, else the greatest ks ≤ 0 for the second, else 0.
        private int MonicShift()
        {
            int e3 = Exponent(Math.Abs(_coefficients[3]));
            int lo = int.MinValue, hi = int.MaxValue;
            for (int i = 0; i < 3; i++)
            {
                if (_coefficients[i] == 0) continue;
                int rel = Exponent(Math.Abs(_coefficients[i])) - e3; // |c_i / c_3| in [2^(rel − 1), 2^(rel + 1))
                lo = Math.Max(lo, -FloorDiv(-(rel + 1 - 1023), 3 - i));
                hi = Math.Min(hi, FloorDiv(rel - 1 + 1022, 3 - i));
            }
            if (lo > 0) return lo;
            if (hi < 0) return Math.Max(lo, hi);
            return 0;
        }

        private static int FloorDiv(int a, int b) => a / b - (a % b != 0 && (a < 0) != (b < 0) ? 1 : 0);

        // The two roots left after dividing the monic cubic by (x − x1): their product is −d/x1 and their sum
        // (c − product)/x1, both free of cancellation when x1 is the largest root. When the roots are known to be
        // real the discriminant is clamped at 0; otherwise a discriminant within round-off of 0 is a double root and a
        // clearly negative one a complex pair.
        private static void AddDeflated(List<double> roots, double x1, double b, double c, double d, bool real)
        {
            double product = -d / x1;
            double half = -0.5 * ((c - product) / x1); // z² + 2·half·z + product = 0
            double size = Math.Max(Math.Abs(half), Math.Sqrt(Math.Abs(product)));
            if (size == 0) { roots.Add(0); return; }
            if (double.IsNaN(size) || double.IsInfinity(size)) return;
            int e = Exponent(size);
            double h = ScaleB(half, -e), pr = ScaleB(product, -2 * e);
            double disc = h * h - pr;
            double tol = 32 * Epsilon * (h * h + Math.Abs(pr));
            if (real) disc = Math.Max(disc, 0);
            else if (disc < -tol) return;
            else if (disc <= tol) { roots.Add(Polish(-half, b, c, d)); return; }
            double z1 = ScaleB(-(h + (h >= 0 ? Math.Sqrt(disc) : -Math.Sqrt(disc))), e);
            double z2 = z1 == 0 ? 0 : product / z1;
            roots.Add(Polish(z1, b, c, d));
            roots.Add(Polish(z2, b, c, d));
        }

        // Newton on the monic cubic, keeping a step only if it shrinks the residual and is small next to x; skipped where x³
        // overflows. The estimates are good to about 1e-8 of x, so a longer step is a jump to another root: at a double
        // root f' is about 0 and one step went from 15 to the simple root 19 of (x − 15)²(x − 19), losing 15.
        private static double Polish(double x, double b, double c, double d)
        {
            for (int it = 0; it < 3; it++)
            {
                double f = ((x + b) * x + c) * x + d;
                double df = (3 * x + 2 * b) * x + c;
                if (f == 0 || df == 0 || double.IsNaN(f) || double.IsInfinity(f) || double.IsNaN(df) || double.IsInfinity(df)) break;
                double step = f / df;
                if (!(Math.Abs(step) <= 1e-5 * Math.Abs(x))) break;
                double next = x - step;
                double fn = ((next + b) * next + c) * next + d;
                if (!(Math.Abs(fn) < Math.Abs(f))) break;
                x = next;
            }
            return x;
        }

        // floor(log2 x) for a positive finite x, subnormals included.
        private static int Exponent(double x)
        {
            int e = (int)((BitConverter.DoubleToInt64Bits(x) >> 52) & 0x7FF);
            return e == 0 ? Exponent(x * 18446744073709551616.0) - 64 : e - 1023;
        }

        // v·2^e unchanged, with |v| in [1/4, 1/2), or below it where e would go negative (e ≥ 0); exact, as a normal
        // v is scaled into the normal range or up.
        private static void Normalize(ref double v, ref long e)
        {
            if (v == 0) { e = 0; return; }
            long s = Math.Max(-e, Exponent(Math.Abs(v)) + 2);
            v = ScaleB(v, -s);
            e += s;
        }

        // x·2^k without overflowing the factor itself (2^k alone is out of range for |k| > 1023), rounded once. Steps of
        // 2^±1022 are exact while the result is normal; one that went subnormal and was scaled again rounded twice, so a
        // result below the normal range is reached from 2^-1022 in a single multiplication.
        private static double ScaleB(double x, long k)
        {
            if (x == 0 || double.IsNaN(x) || double.IsInfinity(x)) return x;
            long kk = k;
            if (Math.Abs(x) < 2.2250738585072014E-308) { x *= 18446744073709551616.0; kk -= 64; } // subnormal: made normal, exactly
            int e = Exponent(Math.Abs(x));
            long target = e + kk; // the result's exponent
            if (target > 1023) return x > 0 ? double.PositiveInfinity : double.NegativeInfinity;
            if (target >= -1022) return ScaleSteps(x, kk);
            x = ScaleSteps(x, -1022 - e); // exactly ±[1, 2)·2^-1022
            long rest = target + 1022;
            return rest < -1022 ? x * 0.0 : x * Pow2((int)rest);
        }

        // Exact: x and x·2^k are normal, and so is every step between them.
        private static double ScaleSteps(double x, long k)
        {
            while (k > 1023) { x *= Pow2(1023); k -= 1023; }
            while (k < -1022) { x *= Pow2(-1022); k += 1022; }
            return x * Pow2((int)k);
        }

        private static double Pow2(int k) => BitConverter.Int64BitsToDouble((long)(k + 1023) << 52);

        private static double Hypot(double a, double b)
        {
            a = Math.Abs(a); b = Math.Abs(b);
            if (a < b) { double t = a; a = b; b = t; }
            if (a == 0) return 0;
            double r = b / a;
            return a * Math.Sqrt(1 + r * r);
        }

        // The shortest round-trip form, written as .NET Core's double.ToString() writes it, on every framework: .NET
        // Framework wrote 15 digits, so 0.1 + 0.2 came out "0.3", which reads back as another number.
        private static string Format(double x)
        {
            if (double.IsNaN(x) || double.IsInfinity(x)) return x.ToString(CultureInfo.InvariantCulture);
            if (x == 0) return BitConverter.DoubleToInt64Bits(x) < 0 ? "-0" : "0";
            var (d, q) = Shortest(Math.Abs(x));
            string s = d.ToString(CultureInfo.InvariantCulture);
            int e = q + s.Length - 1;                                  // the decimal exponent of the first digit
            s = s.TrimEnd('0');
            string r;
            if (e >= 17 || e <= -5)                            // where .NET Core switches to exponent form
                r = s.Substring(0, 1) + (s.Length > 1 ? "." + s.Substring(1) : "") + (e < 0 ? "E-" : "E+")
                    + Math.Abs(e).ToString("00", CultureInfo.InvariantCulture);
            else if (e < 0) r = "0." + new string('0', -e - 1) + s;
            else if (s.Length <= e + 1) r = s + new string('0', e + 1 - s.Length);
            else r = s.Substring(0, e + 1) + "." + s.Substring(e + 1);
            return x < 0 ? "-" + r : r;
        }

        // The shortest decimal digits·10^exponent that reads back as x (positive and finite), found exactly with
        // BigInteger so every framework agrees (as EngineeringNotation does).
        private static (BigInteger Digits, int Exponent) Shortest(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int be = (int)((bits >> 52) & 0x7FF);
            long m = bits & 0xFFFFFFFFFFFFFL;
            if (be == 0) be = 1; else m |= 1L << 52;
            int k = be - 1075;                                         // x = m·2^k
            bool tight = m == 1L << 52 && be > 1;                      // the gap below a power of two is half the one above
            int top = (int)Math.Floor(Math.Log10(x));
            for (int n = 1; n <= 18; n++)
            {
                int q = top - n + 1;                                   // the place of the last digit
                // Everything times A = 10^max(−q, 0)·2^max(2 − k, 0), so all terms are integers.
                BigInteger ten = BigInteger.Pow(10, Math.Max(-q, 0)), tenUp = BigInteger.Pow(10, Math.Max(q, 0));
                BigInteger xs = (BigInteger)m * BigInteger.Pow(2, Math.Max(k, 2)) * ten;
                BigInteger num = (BigInteger)m * BigInteger.Pow(2, Math.Max(k, 0)) * ten;
                BigInteger den = BigInteger.Pow(2, Math.Max(-k, 0)) * tenUp;
                BigInteger digits = BigInteger.DivRem(num, den, out BigInteger rem);
                int half = (2 * rem).CompareTo(den);
                if (half > 0 || (half == 0 && !digits.IsEven)) digits++;  // ties to even, as .NET Core rounds
                BigInteger lhs = digits * tenUp * BigInteger.Pow(2, Math.Max(2 - k, 0));
                BigInteger gap = lhs >= xs ? BigInteger.Pow(2, Math.Max(k - 1, 1)) * ten
                    : BigInteger.Pow(2, tight ? Math.Max(k - 2, 0) : Math.Max(k - 1, 1)) * ten;
                BigInteger diff = BigInteger.Abs(lhs - xs);
                if (diff < gap || (diff == gap && (m & 1) == 0)) return (digits, q);
                // Just above a power of two the gap below is half the one above, so the nearest decimal can fall short
                // below while the next one up reads back (6.070840288205404e82 took 17 digits, not 16): try that one.
                if (tight && lhs < xs)
                {
                    BigInteger up = lhs + tenUp * BigInteger.Pow(2, Math.Max(2 - k, 0)) - xs;
                    if (up <= BigInteger.Pow(2, Math.Max(k - 1, 1)) * ten) return (digits + 1, q);   // m is even
                }
            }
            throw new InvalidOperationException("Unreachable: 18 digits always read back.");
        }

        private static double Cbrt(double x) => x < 0 ? -Math.Pow(-x, 1.0 / 3.0) : Math.Pow(x, 1.0 / 3.0); // netstandard2.0 lacks Math.Cbrt
        private static double Clamp(double v, double lo, double hi) => v < lo ? lo : (v > hi ? hi : v);
    }
}
