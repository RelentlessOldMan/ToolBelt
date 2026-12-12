// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;

namespace ToolBelt.Numerics
{
    /// <summary>
    /// Akima spline interpolation (Akima 1970): a smooth (C¹) piecewise cubic whose slope at each point is a weighted
    /// average of the neighbouring segment slopes, weighted so that a sudden change in the data only affects the curve
    /// nearby. It wiggles far less than a natural cubic spline around steps and outliers, while still passing through
    /// every point and reproducing straight lines exactly. The <c>modified</c> variant ("makima") adds weights that
    /// stop overshoot where several consecutive points are equal. Unlike <see cref="MonotoneCubic"/> it does not
    /// guarantee monotonicity. x must be strictly increasing; inputs outside the range clamp to the end values, as in
    /// <see cref="MonotoneCubic"/>. Immutable.
    /// </summary>
    public sealed class AkimaSpline
    {
        private readonly double[] _x, _y, _t; // x as given: segments are found and s is formed on these
        private readonly double[] _h;          // the segment widths times _sx (0 where that underflows; see Width)
        private readonly double _sx, _sy; // the stored x and y are the inputs times these (see RangeScale)
        private readonly double[] _yIn;   // the y given, returned exactly at the knots (scaling can flush a tiny y to 0)
        private readonly int _slopeExp;   // a stored slope is the true one times 2^−_slopeExp (_sx/_sy, as an exponent)
        private readonly double[]? _tIn;  // the slopes worked unscaled where they are used (see below), NaN elsewhere

        public AkimaSpline(IReadOnlyList<double> x, IReadOnlyList<double> y, bool modified = false)
        {
            if (x is null) throw new ArgumentNullException(nameof(x));
            if (y is null) throw new ArgumentNullException(nameof(y));
            if (x.Count != y.Count) throw new ArgumentException("x and y must have the same length.", nameof(y));
            int n = x.Count;
            if (n < 2) throw new ArgumentException("Need at least two points.", nameof(x));
            _x = new double[n];
            _y = new double[n];
            for (int i = 0; i < n; i++)
            {
                _x[i] = x[i];
                _y[i] = y[i];
                if (double.IsNaN(_x[i]) || double.IsNaN(_y[i]) || double.IsInfinity(_x[i]) || double.IsInfinity(_y[i]))
                    throw new ArgumentException($"Point {i} is not finite.", double.IsNaN(_x[i]) || double.IsInfinity(_x[i]) ? nameof(x) : nameof(y));
                if (i > 0 && !(_x[i] > _x[i - 1])) throw new ArgumentException("x must be strictly increasing.", nameof(x));
            }

            _yIn = (double[])_y.Clone();
            _sx = RangeScale(_x);
            _sy = RangeScale(_y);
            _slopeExp = Exponent(_sx) - Exponent(_sy);
            for (int i = 0; i < n; i++) _y[i] *= _sy;
            // x is not scaled itself: a width as wide as ±double.MaxValue next to one of 1e-310 is beyond any one scale,
            // and scaled x collapsed ({0, 1e-310, 1e308, 1.5e308} lost the second knot and gave a NaN curve).
            _h = new double[n - 1];
            for (int i = 0; i < n - 1; i++) _h[i] = Width(_x[i], _x[i + 1], _sx);

            // Segment slopes m[0..n−2], stored with two extrapolated slopes on each side (offset 2).
            var m = new double[n + 3];
            // A rise over a tiny step ({0, 1e-300, 1, 2}) overflowed to ∞ and the curve became NaN: a slope beyond 2¹⁰¹⁶ is
            // held there (small enough that the extrapolated slopes and weights below cannot overflow). The curve still
            // passes through every point; it is just flatter at the knots of such a step.
            bool held = false;
            for (int i = 0; i < n - 1; i++)
            {
                m[i + 2] = Slope(_y[i + 1] - _y[i], _h[i]);
                held |= Math.Abs(m[i + 2]) == MaxSlope;
            }
            _t = PointSlopes(m, n, modified);

            // y scaled down flushes the small values beside the largest ({1e-300 .. 5e-300, 1e308} gave 0 at 0.5 and a
            // slope of 0, not 1.5e-300 and 1e-300). The slopes are also worked unscaled, and used wherever every step of
            // them is finite; scaling by a power of two is otherwise exact, so elsewhere the two agree.
            // A slope is held at 2¹⁰¹⁶ in scaled units, which is far less in the caller's once x is scaled down or y up
            // ({0, 1e-160, 1, 1e301}: x by 2^-501, so a slope of 1.5e160 was held at 3.2e155, and that knot three segments
            // away changed the curve). The unscaled slopes are used there too, at the points whose slope a held one
            // reaches and their neighbours (so both ends of each segment they touch); elsewhere the scaled ones are exact,
            // and the unscaled can lose bits below the normal range.
            if (_sy < 1 || held)
            {
                var near = held && _sy >= 1 ? HeldNear(m, n) : null;
                for (int i = 0; i < n - 1; i++) m[i + 2] = PlainSlope(_x[i], _x[i + 1], _yIn[i], _yIn[i + 1]);
                _tIn = PointSlopes(m, n, modified);
                if (near != null)
                    for (int i = 0; i < n; i++)
                        if (!near[i]) _tIn[i] = double.NaN;
            }
        }

        // The points whose slope reads a held segment slope (m, offset 2, before extrapolation), and their neighbours. The
        // extrapolated slopes need no marks: the points that read them read the first two and last two directly.
        private static bool[] HeldNear(double[] m, int n)
        {
            var heldAt = new bool[n + 3];
            for (int k = 2; k <= n; k++) heldAt[k] = Math.Abs(m[k]) == MaxSlope;
            var reads = new bool[n];
            for (int i = 0; i < n; i++)
                reads[i] = heldAt[i] || heldAt[i + 1] || heldAt[i + 2] || heldAt[i + 3];
            var near = new bool[n];
            for (int i = 0; i < n; i++)
                near[i] = reads[i] || (i > 0 && reads[i - 1]) || (i < n - 1 && reads[i + 1]);
            return near;
        }

        // (y1 − y0)/(x1 − x0) in the caller's units; over halves where the width overflows (y/∞ made a slope of 1e300
        // over 2e308 0, not 5e-9). Halving is exact for a normal y, and a subnormal one's lost bit is far below the last
        // bit of any slope over such a width that is not 0.
        private static double PlainSlope(double x0, double x1, double y0, double y1)
        {
            double dx = x1 - x0;
            return double.IsInfinity(dx) ? (0.5 * y1 - 0.5 * y0) / (0.5 * x1 - 0.5 * x0) : (y1 - y0) / dx;
        }

        // The slope at each point from the segment slopes m (offset 2); NaN where a step is not finite.
        private static double[] PointSlopes(double[] m, int n, bool modified)
        {
            if (n == 2)
            {
                m[0] = m[1] = m[3] = m[4] = m[2];
            }
            else
            {
                m[1] = 2 * m[2] - m[3];
                m[0] = 2 * m[1] - m[2];
                m[n + 1] = 2 * m[n] - m[n - 1];
                m[n + 2] = 2 * m[n + 1] - m[n];
            }

            var t = new double[n];
            for (int i = 0; i < n; i++)
            {
                // Point i sits between segment slopes m[i+1] (left) and m[i+2] (right).
                double mL2 = m[i], mL1 = m[i + 1], mR1 = m[i + 2], mR2 = m[i + 3];
                double w1 = Math.Abs(mR2 - mR1), w2 = Math.Abs(mL1 - mL2);
                if (modified)
                {
                    w1 += Math.Abs(mR2 + mR1) / 2;
                    w2 += Math.Abs(mL1 + mL2) / 2;
                }
                if (!IsFinite(mL2) || !IsFinite(mL1) || !IsFinite(mR1) || !IsFinite(mR2) || !IsFinite(w1 + w2))
                {
                    t[i] = double.NaN;
                    continue;
                }
                if (w1 + w2 == 0) { t[i] = mL1 / 2 + mR1 / 2; continue; }
                // The weighted mean with normalised weights: w·m overflowed for steep slopes (a 1e-150 step beside 1e160).
                double r = w1 >= w2 ? w2 / w1 : w1 / w2, big = 1 / (1 + r), small = r / (1 + r);
                t[i] = w1 >= w2 ? big * mL1 + small * mR1 : small * mL1 + big * mR1;
            }
            return t;
        }

        private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);

        // Point i's slope in the caller's units: unscaled where that is finite, else the stored one.
        private double SlopeAt(int i) => _tIn != null && IsFinite(_tIn[i]) ? _tIn[i] : Unscale(_t[i]);

        /// <summary>The interpolated value (clamped to the end values outside the data range).</summary>
        public double Interpolate(double x)
        {
            if (double.IsNaN(x)) return double.NaN;
            if (x <= _x[0]) return _yIn[0];
            if (x >= _x[_x.Length - 1]) return _yIn[_yIn.Length - 1];
            int i = Segment(x);
            if (x == _x[i]) return _yIn[i];
            double h = _h[i], s = Fraction(x, _x[i], _x[i + 1]);
            double h10 = s * (1 - s) * (1 - s);
            double h01 = s * s * (3 - 2 * s), h11 = s * s * (s - 1);
            if (_tIn != null && IsFinite(_tIn[i]) && IsFinite(_tIn[i + 1]))
            {
                double plain = _yIn[i] + h01 * (_yIn[i + 1] - _yIn[i]) + (_x[i + 1] - _x[i]) * (h10 * _tIn[i] + h11 * _tIn[i + 1]);
                if (IsFinite(plain)) return plain;
            }
            // Difference form: h00·y0 + h01·y1 rounded off a flat segment (constant 0.1 came back 0.10000000000000003).
            double v = (_y[i] + h01 * (_y[i + 1] - _y[i]) + h * (h10 * _t[i] + h11 * _t[i + 1])) / _sy;
            if (!double.IsInfinity(v) || _sy <= 1) return v;
            // Tiny y scaled up, wide x scaled down: the slope terms can pass the double range in scaled units while the
            // curve itself does not ({0, 1e-150, 1e200} against {0, 1e-200, 0} gave ∞ for about 7e148). Unscaled first
            // (1/_sy is a power of two, so exact).
            double inv = 1 / _sy;
            return _yIn[i] + h01 * (_yIn[i + 1] - _yIn[i]) + h * h10 * (_t[i] * inv) + h * h11 * (_t[i + 1] * inv);
        }

        /// <summary>The first derivative (0 outside the data range, matching the clamped values).</summary>
        public double Derivative(double x)
        {
            if (double.IsNaN(x)) return double.NaN;
            if (x < _x[0] || x > _x[_x.Length - 1]) return 0;
            if (x == _x[_x.Length - 1]) return SlopeAt(_t.Length - 1);
            int i = Segment(x);
            double s = Fraction(x, _x[i], _x[i + 1]);
            double d01 = -6 * s * s + 6 * s, d10 = 3 * s * s - 4 * s + 1, d11 = 3 * s * s - 2 * s;
            if (_tIn != null && IsFinite(_tIn[i]) && IsFinite(_tIn[i + 1]))
            {
                double plain = d01 * PlainSlope(_x[i], _x[i + 1], _yIn[i], _yIn[i + 1]) + d10 * _tIn[i] + d11 * _tIn[i + 1];
                if (IsFinite(plain)) return plain;
            }
            // d00 = −d01, so the rise term is d01·(y1 − y0)/h, which is a capped slope times d01 (h can be 0, see Width).
            return Unscale(d01 * Slope(_y[i + 1] - _y[i], _h[i]) + d10 * _t[i] + d11 * _t[i + 1]);
        }

        /// <summary>The slope the spline uses at each data point.</summary>
        public IReadOnlyList<double> Slopes
        {
            get
            {
                if (_sx == _sy && _tIn == null) return Array.AsReadOnly(_t); // the bare array could be cast back and written
                var slopes = new double[_t.Length];
                for (int i = 0; i < slopes.Length; i++) slopes[i] = SlopeAt(i);
                return Array.AsReadOnly(slopes);
            }
        }

        // Coordinates beyond 2⁵⁰⁰ are stored scaled down by a power of two (so exactly) to just under 2⁵⁰⁰, and all-tiny ones
        // (below 2⁻⁵⁰⁰) scaled up: differences and slopes of points near ±double.MaxValue or 0 then cannot overflow.
        // Ordinary data keeps a scale of 1 and is untouched.
        private static double RangeScale(double[] v)
        {
            double max = 0;
            foreach (double d in v) max = Math.Max(max, Math.Abs(d));
            int e = (int)((BitConverter.DoubleToInt64Bits(max) >> 52) & 0x7FF) - 1023;
            // Just enough to bring the largest under 2⁵⁰⁰: a fixed 2⁻⁶⁰⁰ flushed small coordinates (1e-150 beside 1e160) to 0.
            if (max > Pow2(500)) return Pow2(499 - e);
            // All tiny: the largest up to [1, 2) (at most 2¹⁰²³ for subnormals), as a 1e9 rise over 1e-300 overflowed.
            if (max < Pow2(-500) && max > 0) return Pow2(-e);
            return 1.0;
        }

        // (b − a)·scale for a < b, without overflowing the difference (halves when it would). It can underflow to 0, for a
        // width far below the widest one; such a segment's slope is then held at MaxSlope.
        private static double Width(double a, double b, double scale)
        {
            double d = b - a;
            return double.IsInfinity(d) ? (0.5 * b - 0.5 * a) * (2 * scale) : d * scale;
        }

        // Where x lies in [a, b], from 0 to 1.
        private static double Fraction(double x, double a, double b)
        {
            double d = b - a;
            double t = double.IsInfinity(d) ? (0.5 * x - 0.5 * a) / (0.5 * b - 0.5 * a) : (x - a) / d;
            return Math.Min(Math.Max(t, 0), 1);
        }

        private static double Slope(double rise, double width)
            => rise == 0 ? 0 : width == 0 ? Math.Sign(rise) * MaxSlope : CapSlope(rise / width);

        private static double Pow2(int k) => BitConverter.Int64BitsToDouble((long)(k + 1023) << 52);

        private const double MaxSlope = 7.022238808055922e305; // 2¹⁰¹⁶

        private static double CapSlope(double s) => Math.Abs(s) > MaxSlope ? Math.Sign(s) * MaxSlope : s;

        private static int Exponent(double powerOfTwo) => (int)((BitConverter.DoubleToInt64Bits(powerOfTwo) >> 52) & 0x7FF) - 1023;

        // A stored slope back in the caller's units, by the exponent difference of the two scales (exact): the ratio
        // _sx/_sy itself overflowed for tiny x with huge y, and a flat segment's 0·∞ came out NaN.
        private double Unscale(double slope)
        {
            int k = _slopeExp;
            while (k > 1000) { slope *= Pow2(1000); k -= 1000; }
            while (k < -1000) { slope *= Pow2(-1000); k += 1000; }
            return slope * Pow2(k);
        }

        private int Segment(double x)
        {
            int lo = 0, hi = _x.Length - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) >> 1;
                if (_x[mid] <= x) lo = mid; else hi = mid;
            }
            return lo;
        }
    }
}
