// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;

namespace ToolBelt.Numerics
{
    /// <summary>How a <see cref="LookupTable"/> behaves for inputs outside its known range.</summary>
    public enum Extrapolation
    {
        /// <summary>Return the nearest endpoint value.</summary>
        Clamp,
        /// <summary>Continue the slope of the nearest end segment.</summary>
        Linear,
        /// <summary>Throw an exception.</summary>
        Throw,
    }

    /// <summary>
    /// A 1-D calibration table: piecewise-linear interpolation between known (x, y) points with an explicit
    /// extrapolation policy, plus inverse lookup on a monotone table. Every calibration path needs this and
    /// hand-rolls it with an off-by-one at the last segment. The x values must be strictly increasing.
    /// </summary>
    public sealed class LookupTable
    {
        private readonly double[] _x;
        private readonly double[] _y;
        private readonly Extrapolation _policy;
        private readonly bool _monotone, _increasing;

        public LookupTable(IReadOnlyList<double> x, IReadOnlyList<double> y, Extrapolation policy = Extrapolation.Clamp)
        {
            if (x is null) throw new ArgumentNullException(nameof(x));
            if (y is null) throw new ArgumentNullException(nameof(y));
            if (x.Count != y.Count) throw new ArgumentException("x and y must have the same length.", nameof(y));
            if (x.Count < 2) throw new ArgumentException("At least two points are required.", nameof(x));
            // An undefined policy ((Extrapolation)42) behaved as Linear.
            if (policy != Extrapolation.Clamp && policy != Extrapolation.Linear && policy != Extrapolation.Throw)
                throw new ArgumentOutOfRangeException(nameof(policy), policy, "Unknown extrapolation policy.");

            _x = new double[x.Count];
            _y = new double[y.Count];
            for (int i = 0; i < x.Count; i++)
            {
                if (double.IsNaN(x[i]) || double.IsInfinity(x[i])) throw new ArgumentException($"x[{i}] is not finite.", nameof(x));
                if (double.IsNaN(y[i]) || double.IsInfinity(y[i])) throw new ArgumentException($"y[{i}] is not finite.", nameof(y));
                if (i > 0 && x[i] <= x[i - 1])
                    throw new ArgumentException("x values must be strictly increasing.", nameof(x));
                _x[i] = x[i];
                _y[i] = y[i];
            }
            _policy = policy;
            // Worked out once: InverseLookup checked every y and scanned for its segment on each call (2 ms a call at 2
            // million points, against a binary search for Interpolate).
            _increasing = _y[_y.Length - 1] > _y[0];
            _monotone = true;
            for (int i = 1; i < _y.Length && _monotone; i++)
                _monotone = _increasing ? _y[i] >= _y[i - 1] : _y[i] <= _y[i - 1];
        }

        /// <summary>
        /// Interpolates the y value at <paramref name="x"/>, applying the extrapolation policy at the ends. NaN is outside
        /// every table: it throws under <see cref="Extrapolation.Throw"/> and returns NaN otherwise.
        /// </summary>
        public double Interpolate(double x)
        {
            if (double.IsNaN(x))
            {
                if (_policy == Extrapolation.Throw)
                    throw new ArgumentOutOfRangeException(nameof(x), x, "Value is NaN, which is outside the table range.");
                return double.NaN;
            }
            int n = _x.Length;
            if (x < _x[0]) return Extrapolate(x, 0, 1, "below");
            if (x > _x[n - 1]) return Extrapolate(x, n - 2, n - 1, "above");

            int hi = UpperSegment(_x, x);
            return Lerp(_x[hi - 1], _y[hi - 1], _x[hi], _y[hi], x);
        }

        /// <summary>Finds the x that maps to <paramref name="y"/>; requires the y values to be monotone. On a flat
        /// run (equal y values) the first x of the run is returned.</summary>
        public double InverseLookup(double y)
        {
            if (!_monotone) throw new InvalidOperationException("Inverse lookup requires monotone y values.");

            double first = _y[0], last = _y[_y.Length - 1];
            double lo = Math.Min(first, last), hiv = Math.Max(first, last);
            if (!(y >= lo && y <= hiv)) // also rejects NaN, which fell through to the last x
                throw new ArgumentOutOfRangeException(nameof(y), y, "Value is outside the table's y range.");

            // The first segment that reaches y, as the scan this replaced found it: on a flat run its first x.
            int k = 1, top = _y.Length - 1;
            while (k < top)
            {
                int mid = k + (top - k) / 2;
                if (_increasing ? _y[mid] >= y : _y[mid] <= y) top = mid;
                else k = mid + 1;
            }
            return Lerp(_y[k - 1], _x[k - 1], _y[k], _x[k], y); // on a flat run y is the first knot, which Lerp returns as is
        }

        private double Extrapolate(double x, int i0, int i1, string side)
        {
            if (_policy == Extrapolation.Throw)
                throw new ArgumentOutOfRangeException(nameof(x), x, $"Value is {side} the table range and extrapolation is disabled.");
            if (_policy == Extrapolation.Clamp)
                return side == "below" ? _y[0] : _y[_x.Length - 1];
            if (_y[i0] == _y[i1]) return _y[i0]; // a flat end stays flat out to ±∞ (Lerp made 0·∞ = NaN)
            return Lerp(_x[i0], _y[i0], _x[i1], _y[i1], x); // Linear
        }

        private static int UpperSegment(double[] arr, double value)
        {
            int lo = 1, hi = arr.Length - 1;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (arr[mid] < value) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        // Exact at the knots, and never outside [y0, y1] between them: y0 + (y1 − y0) rounds, so a knot returned
        // 1.39e-17 for 1e-17 (a jump against Clamp's value just past it) and InverseLookup could land outside the table.
        private static double Lerp(double x0, double y0, double x1, double y1, double x)
        {
            if (x == x0) return y0;
            if (x == x1) return y1;
            // Stepped from the nearer knot: from x0, the step cancelled against y0 near x1 and left an error of about
            // eps·|y0| (+2.7e95 for -4.4e-93 a hair from x1).
            double v = Math.Abs(x - x1) < Math.Abs(x - x0) ? LerpCore(x1, y1, x0, y0, x) : LerpCore(x0, y0, x1, y1, x);
            if ((x > x0) == (x < x1)) // between the knots (either order)
                v = Math.Max(Math.Min(y0, y1), Math.Min(Math.Max(y0, y1), v));
            return v;
        }

        private static double LerpCore(double x0, double y0, double x1, double y1, double x)
        {
            double dx = x1 - x0, dv = x - x0, dy = y1 - y0;
            if (!double.IsInfinity(dx) && !double.IsInfinity(dv) && !double.IsInfinity(dy))
            {
                double p = dy * dv;
                // dy·dv can overflow when the result does not (a 1e300 rise over 1e10), or underflow (1e-200 over 2e-200):
                // keep the exponents apart. Dividing first overflowed dv/dx over a subnormal span (y = x through 0 and
                // 5e-324 gave ∞ at 1).
                double v = double.IsInfinity(p) || (Math.Abs(p) < 2.2250738585072014E-308 && dy != 0 && dv != 0)
                    ? y0 + MulDiv(dy, dv, dx) : y0 + p / dx;
                // The step can overflow where y0 plus it does not, extrapolating ({0, 1} → {−1e308, −5e307} gave ∞ at 4,
                // for 1e308): add half the step to half of y0 then, which overflows only where the result does.
                if (double.IsInfinity(v)) v = 2 * (0.5 * y0 + MulDiv(dy, dv, dx, -1));
                return v;
            }
            // A span overflowed (points at ±1e308): interpolate the halves, which cannot. Each pair is halved only when
            // its own span overflows: halving an odd subnormal rounded it ({3ε, 7ε} over ±1e308 gave 7ε for 6ε, and
            // ±1e308 over {0, 3ε} gave −1e308 at ε, for −1e308/3).
            double t = double.IsInfinity(dx) || double.IsInfinity(dv) ? (0.5 * x - 0.5 * x0) / (0.5 * x1 - 0.5 * x0) : dv / dx;
            if (!double.IsInfinity(dy))
            {
                // Out to x = ±∞ (t infinite) the rise is the answer: the halves below rounded an odd subnormal rise to 0
                // ({0, −ε} gave 0·∞ = NaN at ±∞).
                double rise = dy * t;
                if (!double.IsInfinity(rise) || double.IsInfinity(t)) return y0 + rise;
            }
            return 2 * (0.5 * y0 + (0.5 * y1 - 0.5 * y0) * t);
        }

        // x·y/z·2^k with the binary exponents kept apart: no step over- or underflows unless the result does (as Interpolation).
        private static double MulDiv(double x, double y, double z, int k = 0)
        {
            if (x == 0 || y == 0) return x * y / z;
            int ex = Exponent(x), ey = Exponent(y), ez = Exponent(z);
            return ScaleB(ScaleB(x, -ex) * ScaleB(y, -ey) / ScaleB(z, -ez), ex + ey - ez + k);
        }

        // floor(log2 |x|) for a finite x other than 0, subnormals included.
        private static int Exponent(double x)
        {
            int e = (int)((BitConverter.DoubleToInt64Bits(x) >> 52) & 0x7FF);
            return e == 0 ? Exponent(x * 18446744073709551616.0) - 64 : e - 1023;
        }

        // x·2^k, rounded at most once: every step but the last stays in the normal range.
        private static double ScaleB(double x, int k)
        {
            for (; k > 1023; k -= 1023) x *= Pow2(1023);
            for (; k < -1022; k += 960) x *= Pow2(-960);
            return x * Pow2(k);
        }

        private static double Pow2(int k) => BitConverter.Int64BitsToDouble((long)(k + 1023) << 52);
    }
}
