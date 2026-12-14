// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;

namespace ToolBelt.Numerics
{
    /// <summary>
    /// Numerical integration: the trapezoid rule over sampled data (uniform or uneven spacing), Simpson's over uniform,
    /// adaptive Simpson over a function, and a cumulative trapezoid for a running integral. Grade against
    /// closed-form integrals of polynomials and sinusoids.
    /// </summary>
    public static class Integration
    {
        /// <summary>Trapezoidal integral of uniformly spaced samples.</summary>
        public static double Trapezoid(IReadOnlyList<double> y, double dx)
        {
            RequireSamples(y);
            if (!(dx > 0) || double.IsInfinity(dx)) throw new ArgumentOutOfRangeException(nameof(dx), dx, "Spacing must be positive and finite.");
            double sum = 0;
            for (int i = 1; i < y.Count; i++)
                sum += Panel(y[i - 1], y[i], dx);
            if (IsFinite(sum) || !AllFinite(y)) return sum;
            double large = 0, small = 0;
            for (int i = 1; i < y.Count; i++)
                Add(Panel(y[i - 1], y[i], dx), 0.5 * y[i - 1] + 0.5 * y[i], dx * Tiny, ref large, ref small);
            return Total(large, small);
        }

        /// <summary>Trapezoidal integral of samples at arbitrary ascending x positions.</summary>
        public static double Trapezoid(IReadOnlyList<double> x, IReadOnlyList<double> y)
        {
            RequirePaired(x, y);
            double sum = 0;
            for (int i = 1; i < y.Count; i++)
            {
                // Equal x are a panel of width 0, infinite ones too (∞ − ∞ was NaN, refused as "not ascending").
                double h = x[i] == x[i - 1] ? 0 : x[i] - x[i - 1];
                if (!(h >= 0)) throw new ArgumentException("x values must be ascending.", nameof(x)); // NaN too
                // A panel of width 0, or of height 0 over an infinite width, adds nothing: (1 + ∞)·0 and 0·∞ were NaN.
                if (h == 0 || (y[i - 1] == 0 && y[i] == 0))
                {
                    if (double.IsNaN(y[i - 1]) || double.IsNaN(y[i])) sum = double.NaN;
                    continue;
                }
                // Finite ends 2e308 apart overflowed the width to ∞ (a panel of height 1e-10 integrated to ∞): halve it.
                if (double.IsInfinity(h) && IsFinite(x[i]) && IsFinite(x[i - 1]))
                    sum += 2 * Panel(y[i - 1], y[i], 0.5 * x[i] - 0.5 * x[i - 1]);
                else
                    sum += Panel(y[i - 1], y[i], h);
            }
            if (IsFinite(sum) || !AllFinite(x) || !AllFinite(y)) return sum;
            double large = 0, small = 0;
            for (int i = 1; i < y.Count; i++)
            {
                double h = x[i] - x[i - 1];
                double panel = IsFinite(h) ? Panel(y[i - 1], y[i], h) : 2 * Panel(y[i - 1], y[i], 0.5 * x[i] - 0.5 * x[i - 1]);
                double w = IsFinite(h) ? h * Tiny : (0.5 * x[i] - 0.5 * x[i - 1]) * (2 * Tiny);
                Add(panel, 0.5 * y[i - 1] + 0.5 * y[i], w, ref large, ref small);
            }
            return Total(large, small);
        }

        // Finite panels past double range (1e308 over a width of 10) were summed as ±∞: two opposite ones gave NaN, and a
        // larger finite remainder could not outweigh one. Then the panels are summed again in two parts: those of 2⁹⁷⁰ or
        // more scaled by 2⁻¹¹⁰⁰, where neither a panel nor a sum of 2³¹ of them overflows, and the rest as they are (2³¹ of
        // them stay under 2¹⁰⁰¹). Scaled back, that is a signed ∞ past double range, the value if it cancels. Every panel
        // scaled took those under about 6.7e7 to 0: 1e308, −1e308 and two panels of 1 over a width of 10 gave 0, not 15.
        private static void Add(double panel, double mean, double w, ref double large, ref double small)
        {
            if (Math.Abs(panel) < Threshold) small += panel;
            else large += mean * Tiny * w;
        }

        private static double Total(double large, double small)
        {
            if (large == 0) return small;
            double back = large * Big * Big;
            // Past double range the small part is far above 2⁻¹¹⁰⁰'s rounding of it, so it joins the scaled sum.
            return IsFinite(back) ? back + small : (large + small * Tiny * Tiny) * Big * Big;
        }

        private static readonly double Threshold = BitConverter.Int64BitsToDouble((long)(1023 + 970) << 52); // 2⁹⁷⁰
        private static readonly double Tiny = BitConverter.Int64BitsToDouble((long)(1023 - 550) << 52); // 2⁻⁵⁵⁰
        private static readonly double Big = BitConverter.Int64BitsToDouble((long)(1023 + 550) << 52);  // 2⁵⁵⁰

        private static bool AllFiniteValues(double[] v)
        {
            for (int i = 0; i < v.Length; i++)
                if (!IsFinite(v[i])) return false;
            return true;
        }

        private static bool AllFinite(IReadOnlyList<double> v)
        {
            for (int i = 0; i < v.Count; i++)
                if (!IsFinite(v[i])) return false;
            return true;
        }

        /// <summary>
        /// Composite Simpson's rule over uniformly spaced samples. If the number of intervals is odd, the
        /// final interval uses the third-order end correction SciPy's <c>simpson</c> uses (exact for quadratics),
        /// so accuracy stays O(h⁴); two samples fall back to the trapezoid rule.
        /// </summary>
        public static double Simpson(IReadOnlyList<double> y, double dx)
        {
            RequireSamples(y);
            if (!(dx > 0) || double.IsInfinity(dx)) throw new ArgumentOutOfRangeException(nameof(dx), dx, "Spacing must be positive and finite.");

            var one = new Scaled(y, 1);
            int intervals = y.Count - 1;
            int even = intervals - (intervals % 2); // largest even interval count
            double sum = 0;
            for (int i = 0; i < even; i += 2) sum += SimpsonPair(one, i, dx);
            if (even != intervals) sum += SimpsonTail(one, intervals, dx);
            if (IsFinite(sum) || !AllFinite(y)) return sum;
            // The pieces fit but their running sum overflowed ([6e307 × 5, −6e307 × 2] over 1 gave ∞ for 1.6e308): as in
            // Trapezoid, those of 2⁹⁷⁰ or more are summed again on samples scaled by 2⁻⁵⁵⁰ and the rest as they are. Every
            // piece on scaled samples lost those below about 2⁻⁴⁷⁴: [0, 1e308, 0, 1e308, 0, −1e308, 0, −1e308, 1e-200,
            // 1e-200, 1e-200] over 1 gave 0, not 2e-200. dx is scaled by 2⁻⁵⁵⁰ too, as Trapezoid's width is: with samples
            // scaled alone a piece still overflowed for a dx past about 3e165, and opposite ones gave NaN ([1e308 × 3,
            // −5e307 × 2] over 1e300).
            var down = new Scaled(y, Tiny);
            double large = 0, small = 0, dxDown = dx * Tiny;
            for (int i = 0; i < even; i += 2)
            {
                double piece = SimpsonPair(one, i, dx);
                if (Math.Abs(piece) < Threshold) small += piece;
                else large += SimpsonPair(down, i, dxDown);
            }
            if (even != intervals)
            {
                double piece = SimpsonTail(one, intervals, dx);
                if (Math.Abs(piece) < Threshold) small += piece;
                else large += SimpsonTail(down, intervals, dxDown);
            }
            return Total(large, small);
        }

        // The Simpson piece over samples i, i + 1, i + 2.
        private static double SimpsonPair(Scaled y, int i, double dx)
        {
            // A subnormal dx / 3 rounds (ε / 3 is 0, so [1, 1, 1] over ε integrated to 0): there the samples are scaled
            // first and divided after. Elsewhere dx / 3 is kept, so ordinary results are unchanged.
            bool tiny = dx < 1e-290;
            double s = y[i] + 4 * y[i + 1] + y[i + 2];
            // Samples near double.MaxValue overflow the weighted sum: use eighths of it instead.
            if (double.IsInfinity(s) && IsFinite(y[i]) && IsFinite(y[i + 1]) && IsFinite(y[i + 2]))
            {
                double eighths = 0.125 * y[i] + 0.5 * y[i + 1] + 0.125 * y[i + 2];
                return tiny ? eighths * dx / 3.0 * 8 : eighths * (dx / 3.0) * 8;
            }
            return tiny ? s * dx / 3.0 : s * (dx / 3.0);
        }

        // The trailing odd interval ending at sample n.
        private static double SimpsonTail(Scaled y, int n, double dx)
        {
            if (n < 2) return Panel(y[n - 1], y[n], dx);
            double t = 5.0 / 12 * y[n] + 8.0 / 12 * y[n - 1] - 1.0 / 12 * y[n - 2];
            // As above: near double.MaxValue the combination overflows, so use halves of it.
            if (double.IsInfinity(t) && IsFinite(y[n]) && IsFinite(y[n - 1]) && IsFinite(y[n - 2]))
                return dx * (5.0 / 24 * y[n] + 8.0 / 24 * y[n - 1] - 1.0 / 24 * y[n - 2]) * 2;
            return dx * t;
        }

        // The samples times a power of two (exact unless it underflows), read on demand.
        private readonly struct Scaled
        {
            private readonly IReadOnlyList<double> _y;
            private readonly double _scale;
            public Scaled(IReadOnlyList<double> y, double scale) { _y = y; _scale = scale; }
            public int Count => _y.Count;
            public double this[int i] => _y[i] * _scale;
        }

        /// <summary>
        /// Adaptive Simpson integration of <paramref name="f"/> over [a, b] to the given absolute tolerance (or to
        /// round-off when that is coarser: round-off relative to the integral of |f|, not of f, since pieces that cancel
        /// keep their own rounding; x + 1 over ±1e10 is 2e10 to within about 2e3). Throws
        /// <see cref="InvalidOperationException"/> if f returns NaN or infinity (e.g. an endpoint singularity), if the
        /// tolerance is not met within <paramref name="maxEvaluations"/> function evaluations, or if pieces past the
        /// double range cancel to within 10⁻¹² of their own size, where what is left cannot be resolved (unless f is
        /// exactly odd about the middle of [a, b] at every sample, as x³ over ±1e100 is: then 0). The range is always split into at least 32 pieces
        /// (65 samples) before a piece may be accepted; a feature narrower than that grid that falls between its samples
        /// can still be missed.
        /// </summary>
        public static double AdaptiveSimpson(Func<double, double> f, double a, double b, double tolerance = 1e-10,
            int maxEvaluations = 10_000_000)
        {
            if (f is null) throw new ArgumentNullException(nameof(f));
            if (!(tolerance > 0)) throw new ArgumentOutOfRangeException(nameof(tolerance), tolerance, "Tolerance must be positive.");
            if (double.IsNaN(a) || double.IsInfinity(a)) throw new ArgumentOutOfRangeException(nameof(a), a, "Bound must be finite.");
            if (double.IsNaN(b) || double.IsInfinity(b)) throw new ArgumentOutOfRangeException(nameof(b), b, "Bound must be finite.");
            if (maxEvaluations < 3) throw new ArgumentOutOfRangeException(nameof(maxEvaluations), maxEvaluations, "Need at least 3 evaluations.");
            if (a == b) return 0;

            int budget = maxEvaluations - 3;
            double m = 0.5 * a + 0.5 * b;
            double fa = Eval(f, a), fb = Eval(f, b), fm = Eval(f, m);
            double whole = SimpsonPiece(a, b, fa, fb, fm);
            double mass = 0, excess = 0;
            double result = Recurse(f, a, b, fa, fb, fm, whole, tolerance, 50, tolerance / 2, ref budget, ref mass, ref excess);
            if (IsFinite(result)) return Met(result, excess, tolerance, mass);
            // A piece past double range: ∞ − ∞ was NaN (x over ±1e200, integral 0), and an infinite half could not be
            // outweighed by a finite one. As Trapezoid does, integrate again scaled by 2⁻¹¹⁰⁰, with what is left of the
            // budget, and scale back: a signed ∞ past double range, the value if it cancels into range. When what is
            // left is within rounding of the pieces it cancelled, though, its scaled-back value is noise far past the
            // double range (x over ±1e200 left about 1e384 of it), and neither a value nor an infinity would be right.
            // 2⁻⁵⁵⁰ first, and 2⁻¹¹⁰⁰ only if that still overflows: 2⁻¹¹⁰⁰ alone took every sample below 2²⁶ to 0, so 1
            // over ±1e308 integrated to 0, not ∞. A sample lost at either scale is 2⁻⁵²³ of the piece that overflowed.
            double scaled = 0, back = 0;
            // Each sample is also checked against its mirror, f(a + b − x), for the noise case below: unscaled, as a part
            // that is not odd could be below the scaling's reach (x³ + 1e-200 over ±1e100 passed as odd and gave 0). A
            // mirror call is an evaluation like any other, charged to the budget (x³ over ±1e100 with 100 called f 130
            // times); with none left, oddness is not shown. a + b can overflow ([2^1023, 1.5·2^1023] called f(∞)): then
            // the mirror is taken from a − x instead, and held in [a, b].
            double ends = a + b;
            Func<double, double> mirror = double.IsInfinity(ends)
                ? x => Math.Min(b, Math.Max(a, (a - x) + b))
                : x => Math.Min(b, Math.Max(a, ends - x));
            bool odd = fa + fb == 0 && budget > 0;
            if (odd)
            {
                budget--;
                odd = fm + f(mirror(m)) == 0; // a NaN there only fails the check
            }
            for (int pass = 1; pass <= 2; pass++)
            {
                int p = pass;
                double ga = Down(fa, pass), gb = Down(fb, pass), gm = Down(fm, pass);
                Func<double, double> g = x =>
                {
                    double raw = f(x);
                    if (odd && (budget-- <= 0 || raw + f(mirror(x)) != 0)) odd = false;
                    return Down(raw, p);
                };
                mass = 0;
                excess = 0;
                double down = Down(tolerance, pass);
                scaled = Recurse(g, a, b, ga, gb, gm, SimpsonPiece(a, b, ga, gb, gm), down, 50, down / 2, ref budget, ref mass, ref excess);
                back = pass == 1 ? scaled * Big : scaled * Big * Big;
                if (IsFinite(scaled)) { Met(scaled, excess, down, mass); break; }
            }
            // Checked whether or not it scales back into range: in range, that noise was returned as the integral
            // (5e305·x(64 − x²), exactly odd in doubles over ±8, gave 7.98e292, not 0), and samples lost to the scaling
            // went unnoticed (a tail of 1e-200·(x − 8) on [8, 24] after it gave 0, not 1.28e-198).
            if (Math.Abs(scaled) > 1e-12 * mass) return back;
            // Within that noise the integral is 0 only if f is exactly odd about the middle at every sample, as x³ over
            // ±1e100 is. An exact 0 alone was not enough: x·1e298 + 1e288 over ±1e10 cancels to 0, as does an odd f with
            // a tail lost to the scaling.
            if (odd) return 0;
            throw new InvalidOperationException(
                "The integral cancels between pieces beyond the double range, below the rounding of those pieces; it cannot be resolved in double precision.");
        }

        private static double Down(double v, int pass) => pass == 1 ? v * Tiny : v * Tiny * Tiny;

        // The error left in pieces accepted unconverged must be within the tolerance (or the round-off of the pieces).
        private static double Met(double result, double excess, double tolerance, double mass)
        {
            if (excess > tolerance && excess > 1e-14 * mass)
                throw new InvalidOperationException(
                    $"Adaptive Simpson did not reach the tolerance: pieces at the limit of subdivision leave an estimated error of {excess.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}.");
            return result;
        }

        // Splits forced before the first acceptance: five samples alone could agree by aliasing (sin²(πx) is 0 at all of
        // them on [0, 4], so the integral came out 3e-31, not 2), and were accepted as converged.
        private const int MinimumSplits = 50 - 4;

        /// <summary>Running integral of uniformly spaced samples (length matches input; first element is 0).</summary>
        public static double[] CumulativeTrapezoid(IReadOnlyList<double> y, double dx)
        {
            RequireSamples(y);
            if (!(dx > 0) || double.IsInfinity(dx)) throw new ArgumentOutOfRangeException(nameof(dx), dx, "Spacing must be positive and finite.");
            var result = new double[y.Count];
            for (int i = 1; i < y.Count; i++)
                result[i] = result[i - 1] + Panel(y[i - 1], y[i], dx);
            // As in Trapezoid: past double range the running sum went to infinity, and opposite panels after it gave NaN
            // where Trapezoid gave the total. Those values come from the scaled sum, so the last one equals Trapezoid's.
            if (AllFiniteValues(result) || !AllFinite(y)) return result;
            double large = 0, small = 0;
            for (int i = 1; i < y.Count; i++)
            {
                Add(Panel(y[i - 1], y[i], dx), 0.5 * y[i - 1] + 0.5 * y[i], dx * Tiny, ref large, ref small);
                if (!IsFinite(result[i])) result[i] = Total(large, small);
            }
            return result;
        }

        // One trapezoid panel. Two samples near double.MaxValue overflow their sum: halve them first in that case only,
        // so ordinary results are unchanged.
        private static double Panel(double a, double b, double h)
        {
            double s = a + b;
            if (double.IsInfinity(s) && IsFinite(a) && IsFinite(b)) return (0.5 * a + 0.5 * b) * h;
            // Scaled before halving: a subnormal sum halved to 0 first ([ε, 0] over 2^100 integrated to 0, not 2^-975).
            double sh = s * h;
            return IsFinite(sh) ? sh * 0.5 : s * 0.5 * h;
        }

        private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);

        // Samples near double.MaxValue overflow the weighted sum (and a span over the whole range overflows b − a) though
        // the piece itself is in range: only then is it formed from quartered samples, exactly scaled back by 4.
        private static double SimpsonPiece(double a, double b, double fa, double fb, double fm)
        {
            double span = b - a;
            if (Math.Abs(span) < 1e-290)
            {
                // A subnormal span / 6 rounds (1 over [0, 3ε] integrated to 0): scale the samples first, divide after.
                double s = fa + 4 * fm + fb;
                return IsFinite(s) ? span * s / 6.0 : span * Mean6(fa, fb, fm);
            }
            double h6 = (b - a) / 6.0, piece = h6 * (fa + 4 * fm + fb);
            if (IsFinite(piece)) return piece;
            // The weighted mean of the samples, which is no larger than the largest: the quartered sum was 1.5 times the
            // sample of a constant, so 1.2e308 over [0, 1] integrated to ∞.
            double mean = Mean6(fa, fb, fm);
            return IsFinite(span) ? span * mean : 2 * ((0.5 * b - 0.5 * a) * mean);
        }

        private static double Mean6(double fa, double fb, double fm) => fa / 6.0 + fm * (2.0 / 3.0) + fb / 6.0;

        private static double Recurse(Func<double, double> f, double a, double b,
            double fa, double fb, double fm, double whole, double tol, int depth, double spare, ref int budget, ref double mass,
            ref double excess)
        {
            if ((budget -= 2) < 0)
                throw new InvalidOperationException("Adaptive Simpson did not reach the tolerance within the evaluation budget.");
            double lm = 0.5 * a + 0.5 * b;
            double left = 0.5 * a + 0.5 * lm, right = 0.5 * lm + 0.5 * b;
            double fleft = Eval(f, left), fright = Eval(f, right);
            double leftArea = SimpsonPiece(a, lm, fa, fm, fleft);
            double rightArea = SimpsonPiece(lm, b, fm, fb, fright);
            double combined = leftArea + rightArea;

            // The absolute tolerance halves per split; once the difference is at round-off level relative to
            // the piece, splitting further cannot help (a large integrand took millions of evaluations).
            // A piece beyond the double range is the integral overflowing: splitting cannot bring it back (∞ − ∞ was NaN,
            // so it split until the budget ran out).
            if (double.IsInfinity(combined) || double.IsNaN(combined)) return combined;
            double diff = Math.Abs(combined - whole);
            bool converged = depth <= MinimumSplits && (diff <= 15 * tol || diff <= 1e-14 * Math.Abs(combined));
            // Past 50 levels a piece was accepted whatever its error (1/x on [1e-20, 1] came to 6944.95, not 46.05, with
            // no exception). Such a piece (a jump) is accepted while the errors of those accepted so far fit in half the
            // tolerance, or once its midpoints are no longer distinct doubles, and splits on otherwise; Met checks the sum.
            if (!converged && depth <= 0 && (excess + diff / 15 <= spare || !Distinct(a, left, lm, right, b)))
            {
                excess += diff / 15;
                converged = true;
            }
            if (converged)
            {
                double corrected = combined + (combined - whole) / 15.0; // Richardson correction
                if (!IsFinite(corrected)) corrected = combined + (combined / 15.0 - whole / 15.0);
                mass += Math.Abs(leftArea) + Math.Abs(rightArea); // what the sum's rounding is relative to
                return corrected;
            }

            return Recurse(f, a, lm, fa, fm, fleft, leftArea, tol / 2, depth - 1, spare, ref budget, ref mass, ref excess)
                 + Recurse(f, lm, b, fm, fb, fright, rightArea, tol / 2, depth - 1, spare, ref budget, ref mass, ref excess);
        }

        // The points are distinct doubles, in either direction: "a < left < … < b" alone was never true for reversed
        // bounds, so every piece at the depth limit was accepted whatever its error and (x => 1/x, 1, 1e-20) threw
        // where (x => 1/x, 1e-20, 1) gave 46.05.
        private static bool Distinct(double a, double left, double lm, double right, double b) =>
            (a < left && left < lm && lm < right && right < b) || (a > left && left > lm && lm > right && right > b);

        private static double Eval(Func<double, double> f, double x)
        {
            double v = f(x);
            if (double.IsNaN(v) || double.IsInfinity(v))
                throw new InvalidOperationException($"f({x.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}) is not finite; adaptive Simpson cannot integrate it.");
            return v;
        }

        private static void RequireSamples(IReadOnlyList<double> y)
        {
            if (y is null) throw new ArgumentNullException(nameof(y));
            if (y.Count < 2) throw new ArgumentException("At least two samples are required.", nameof(y));
        }

        private static void RequirePaired(IReadOnlyList<double> x, IReadOnlyList<double> y)
        {
            if (x is null) throw new ArgumentNullException(nameof(x));
            if (y is null) throw new ArgumentNullException(nameof(y));
            if (x.Count != y.Count) throw new ArgumentException("x and y must have the same length.", nameof(y));
            if (x.Count < 2) throw new ArgumentException("At least two samples are required.", nameof(y));
        }
    }
}
