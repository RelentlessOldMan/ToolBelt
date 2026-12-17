// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;

namespace ToolBelt.Signal
{
    /// <summary>
    /// Savitzky-Golay smoothing: fits a low-order polynomial over a sliding window and takes its value at
    /// the point. Unlike a moving average it preserves peak height and width instead of flattening them, so
    /// it is what you want for a noisy measurement trace. Polynomials up to the chosen order pass through
    /// unchanged up to rounding, which grows with the window: the weights are not exact, so a constant 0.1 comes back as
    /// 0.09999999999999999 at a window of 5 and 0.10000000000000012 (8 ulps) at a window of 201 and order 4, and other
    /// constants up to about 50 ulps off there. A sample whose exact weight is 0 still moves the result by about 2^-55 of
    /// its size (smoothing [0, 0, 0, 1, 0] at window 5 and order 1 gives −2.8e-17, not 0, at the first point). A window of −0 alone gives −0, as the identity order does. Windows near the ends shift to stay in range (SciPy's <c>savgol_filter(mode='interp')</c>).
    /// Building the fit takes O(w·m²) time and w·m doubles for a window of w points and m = order + 1 (order w − 1 is the
    /// identity and costs nothing), then smoothing takes O(n·w).
    /// </summary>
    public static class SavitzkyGolay
    {
#if NETSTANDARD2_0
        // .NET Framework caps an array of elements wider than a byte at 0x7FEFFFFF; Array.MaxLength (0x7FFFFFC7) is .NET's.
        // A length between passed the check there and threw OutOfMemoryException.
        private static readonly int ArrayMaxLength = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription
            .StartsWith(".NET Framework", StringComparison.Ordinal) ? 0x7FEFFFFF : 0x7FFFFFC7;
#else
        private const int ArrayMaxLength = 0x7FFFFFC7;   // Array.MaxLength
#endif

        public static double[] Smooth(IReadOnlyList<double> data, int windowSize, int polynomialOrder)
        {
            if (data is null) throw new ArgumentNullException(nameof(data));
            if (windowSize < 3 || (windowSize & 1) == 0)
                throw new ArgumentException("Window size must be an odd number of at least 3.", nameof(windowSize));
            if (polynomialOrder < 0 || polynomialOrder >= windowSize)
                throw new ArgumentOutOfRangeException(nameof(polynomialOrder), polynomialOrder, "Order must be in [0, windowSize).");
            if (data.Count < windowSize)
                throw new ArgumentException("Data length must be at least the window size.", nameof(data));

            int n = data.Count;
            // Past Array.MaxLength the result threw OutOfMemoryException ("array dimensions exceeded").
            // The window too: a window that long needs an array of its own length.
            if (windowSize > ArrayMaxLength) throw new ArgumentOutOfRangeException(nameof(windowSize), windowSize, "Window size must be at most Array.MaxLength (0x7FFFFFC7; 0x7FEFFFFF on .NET Framework).");
            if (n > ArrayMaxLength) throw new ArgumentException($"The data has {n} samples, more than Array.MaxLength (0x7FFFFFC7; 0x7FEFFFFF on .NET Framework) holds.", nameof(data));
            // Order w − 1 fits every window exactly, so the output is the input. Building the w × w basis for it took 120 s
            // at w = 2001 (and w² doubles).
            if (polynomialOrder == windowSize - 1)
            {
                var copy = new double[n];
                for (int i = 0; i < n; i++) copy[i] = data[i];
                return copy;
            }
            int half = windowSize / 2;
            // Keeping all w rows (w² doubles) took 835 MB at w = 10001; each edge row is used once, so only the centre one is kept.
            var fit = new Fit(windowSize, polynomialOrder);
            double[] centre = fit.Row(half, new double[windowSize]), edge = new double[windowSize];
            var result = new double[n];

            // The window is centred on i, shifted inward at the ends so it always has windowSize points. Only a sample whose
            // weighted value can fall below 2^-1022 is rounded on the subnormal grid (sums landing there are exact), so the
            // window's samples under that bound are counted as it slides and the rest skip ScaledUp: silence and a constant
            // 1e-300 each went to it for the peak and a second sum, costing two or three times as much.
            double weight = double.MaxValue;
            foreach (double c in centre) if (c != 0) weight = Math.Min(weight, Math.Abs(c));
            // A window with such a sample and none at or above 2^-400 is summed 2^600 up alone, its subnormals taken from their
            // mantissas: summed plainly first, then again scaled up only when that sum was under 2^-969, subnormal input took
            // 32 times as long as normal (2.5 times a plain sum's own subnormal cost), and at 1e-305 12 times.
            double small = MinNormal / weight;
            int smallCount = 0, largeCount = 0;
            for (int k = 0; k < windowSize; k++)
            {
                if (IsSmall(data[k], small)) smallCount++;
                if (!(Math.Abs(data[k]) < Small)) largeCount++;
            }
            for (int i = half; i < n - half; i++)
            {
                int start = i - half;
                if (start > 0)
                {
                    double gone = data[start - 1], added = data[start + windowSize - 1];
                    if (IsSmall(gone, small)) smallCount--;
                    if (IsSmall(added, small)) smallCount++;
                    if (!(Math.Abs(gone) < Small)) largeCount--;
                    if (!(Math.Abs(added) < Small)) largeCount++;
                }
                double sum = 0;
                if (smallCount > 0 && largeCount == 0) sum = ScaledUp(centre, data, start);
                else if (smallCount > 0) sum = Mixed(centre, data, start, small);
                else
                {
                    for (int k = 0; k < windowSize; k++) sum += centre[k] * data[start + k];
                    if (double.IsInfinity(sum) || double.IsNaN(sum)) sum = Rescaled(centre, data, start, sum);
                }
                result[i] = sum;
            }
            Edges(fit, data, 0, 0, half, result, edge);
            Edges(fit, data, n - windowSize, half + 1, windowSize, result, edge);
            // A window of −0 alone gave +0 (w·−0 sums to +0 for a negative weight), though order w − 1 returns the −0. The
            // samples other than −0 are counted from the last zero output's window, slid or (a window or more on) recounted:
            // a scan of the whole window per zero output made silence cost twice as much.
            int at = -1, others = 0;
            for (int i = 0; i < n; i++)
            {
                if (result[i] != 0) continue;
                int start = Math.Min(Math.Max(i - half, 0), n - windowSize);
                if (at < 0 || start - at >= windowSize)
                {
                    others = 0;
                    for (int k = 0; k < windowSize; k++) if (!IsNegativeZero(data[start + k])) others++;
                }
                else
                    for (int k = at; k < start; k++)
                    {
                        if (!IsNegativeZero(data[k])) others--;
                        if (!IsNegativeZero(data[k + windowSize])) others++;
                    }
                at = start;
                if (others == 0) result[i] = -0.0;
            }
            return result;
        }

        // Window positions from..to−1 of the window at start. Their weight rows are rows of Q·Qᵀ, so the fitted values are
        // Q·(Qᵀ·window): the window is projected once and the projection evaluated at each position. A weight row built and
        // summed per position made the edges O(w²·m), 19.9 s at w = 40001. The window is scaled to a peak near 1 by a power of
        // two first (exact, but for what it flushes below 2^-1074 of the peak), so neither overflow nor subnormals touch the
        // sums, and scaled back. A window holding ∞ or NaN keeps the plain sums, which say where they fall.
        private static void Edges(Fit fit, IReadOnlyList<double> data, int start, int from, int to, double[] result, double[] row)
        {
            int w = row.Length;
            double peak = 0;
            for (int k = 0; k < w; k++) peak = Math.Max(peak, Math.Abs(data[start + k]));
            if (double.IsInfinity(peak) || double.IsNaN(peak))
            {
                for (int e = from; e < to; e++)
                {
                    double[] c = fit.Row(e, row);
                    double sum = 0;
                    for (int k = 0; k < w; k++) sum += c[k] * data[start + k];
                    result[start + e] = sum;
                }
                return;
            }
            int exponent = peak > 0 ? (int)Math.Ceiling(Math.Log(peak, 2)) : 0;
            double downHalf = Math.Pow(2, -(exponent / 2)), downRest = Math.Pow(2, -(exponent - exponent / 2));
            double upHalf = Math.Pow(2, exponent / 2), upRest = Math.Pow(2, exponent - exponent / 2);
            double[] p = fit.Project(data, start, downHalf, downRest);
            for (int e = from; e < to; e++) result[start + e] = Back(fit.Evaluate(e, p), upHalf, upRest);
        }

        // The scaled value times 2^e. A value a rounding error over the largest double overflowed: the weights sum to a
        // hair over 1, so a constant double.MaxValue came out ∞. Within 2^-40 of it, the value is taken as the largest
        // double; a fit that truly overshoots it is still ∞.
        private static double Back(double s, double upHalf, double upRest)
        {
            double r = s * upHalf * upRest;
            if (!double.IsInfinity(r) || double.IsInfinity(s) || double.IsNaN(s)) return r;
            double limit = double.MaxValue / upRest / upHalf;                // exact: powers of two
            return Math.Abs(s) <= limit * (1 + 9.094947017729282E-13) ? Math.Sign(s) * double.MaxValue : r;
        }

        // Row(e)[k]: the weight of window sample k in the fitted polynomial's value at window position e. The fit is linear in
        // the data, so one least-squares solve per position replaces a fit per sample. The fitted values are the projection of
        // the window onto the polynomials of degree ≤ order sampled at the window's points, so with an orthonormal basis Q of
        // that space (w × m) the weights are row e of Q·Qᵀ. Q is built by Arnoldi (each column is t times the previous one,
        // orthogonalised twice against all before it): a monomial basis, even under QR on an abscissa scaled to [−1, 1], is so
        // ill-conditioned that order 40 on 41 points was off by 0.24 and order 60 on 101 points was wrong at the centre.
        // Q is kept a column to an array: walking a w × m array down its columns made the build cache-bound (order 1999 on
        // 2001 points took minutes).
        private sealed class Fit
        {
            private readonly int _w, _m;
            private readonly double[][] _q;                                  // _q[j][k]: column j at window position k

            public Fit(int w, int order)
            {
                int m = order + 1, half = w / 2;
                _w = w; _m = m;
                var q = new double[m][];
                var t = new double[w];
                for (int k = 0; k < w; k++) t[k] = (k - half) / (double)half;
                double c0 = 1 / Math.Sqrt(w);
                q[0] = new double[w];
                for (int k = 0; k < w; k++) q[0][k] = c0;
                for (int j = 1; j < m; j++)
                {
                    var v = new double[w];
                    double[] previous = q[j - 1];
                    for (int k = 0; k < w; k++) v[k] = t[k] * previous[k];
                    for (int pass = 0; pass < 2; pass++)
                        for (int i = 0; i < j; i++)
                        {
                            double[] qi = q[i];
                            double dot = 0;
                            for (int k = 0; k < w; k++) dot += qi[k] * v[k];
                            for (int k = 0; k < w; k++) v[k] -= dot * qi[k];
                        }
                    double norm = 0;
                    for (int k = 0; k < w; k++) norm = Hypot(norm, v[k]);
                    for (int k = 0; k < w; k++) v[k] /= norm;
                    q[j] = v;
                }
                _q = q;
            }

            // Qᵀ·window, the window's samples each multiplied by down1 then down2.
            public double[] Project(IReadOnlyList<double> data, int start, double down1, double down2)
            {
                var x = new double[_w];
                for (int k = 0; k < _w; k++) x[k] = data[start + k] * down1 * down2;
                var p = new double[_m];
                for (int j = 0; j < _m; j++)
                {
                    double[] qj = _q[j];
                    double sum = 0;
                    for (int k = 0; k < _w; k++) sum += qj[k] * x[k];
                    p[j] = sum;
                }
                return p;
            }

            // The fitted value at window position e from the projection.
            public double Evaluate(int e, double[] p)
            {
                double sum = 0;
                for (int j = 0; j < _m; j++) sum += _q[j][e] * p[j];
                return sum;
            }

            public double[] Row(int e, double[] c)
            {
                int w = _w;
                Array.Clear(c, 0, w);
                for (int j = 0; j < _m; j++)
                {
                    double[] qj = _q[j];
                    double qe = qj[e];
                    for (int k = 0; k < w; k++) c[k] += qe * qj[k];
                }
                return c;
            }
        }

        // Edge rows' partial sums pass 1, so large data overflowed (five samples of 1.7e308 gave ∞ at the ends, although a
        // constant passes through unchanged): the window is summed again scaled to a peak of at most 1 by a power of two
        // (exact), then scaled back. A window holding ∞ or NaN keeps the plain sum.
        private static double Rescaled(double[] c, IReadOnlyList<double> data, int start, double sum)
        {
            double peak = 0;
            for (int k = 0; k < c.Length; k++) peak = Math.Max(peak, Math.Abs(data[start + k]));
            if (double.IsInfinity(peak) || double.IsNaN(peak) || !(peak > 1)) return sum;
            int e = (int)Math.Ceiling(Math.Log(peak, 2));
            double down = Math.Pow(2, -e), s = 0;
            for (int k = 0; k < c.Length; k++) s += c[k] * (data[start + k] * down);
            return Back(s, Math.Pow(2, e / 2), Math.Pow(2, e - e / 2));
        }

        // Subnormal data: each weighted sample was rounded on the subnormal grid, so a constant ε came out 0 inside the
        // record and 3ε as 4ε at the edges. A window whose peak is below 2^-400 is summed scaled up by 2^600 (exact) and
        // scaled back, one rounding.
        private static readonly double Up = Math.Pow(2, 600), Down = Math.Pow(2, -600), Small = Math.Pow(2, -400);
        private static readonly double UpEpsilon = Up * double.Epsilon;     // 2^-474

        private static double ScaledUp(double[] c, IReadOnlyList<double> data, int start)
        {
            double s = 0;
            for (int k = 0; k < c.Length; k++) s += c[k] * ScaleUp(data[start + k]);
            return s * Down;
        }

        // A window with samples whose weighted values can be subnormal beside samples at or above 2^-400: summed plainly,
        // each such product was a microcode assist, and alternating samples near 0.5 and 1e-310 at w = 31 took 5.4 times
        // as long as near 0.5 and 1e-300 (3.4 times as long as all-subnormal windows, which are summed 2^600 up). The small
        // ones are summed 2^600 up apart and added once (about twice as long now); a sum that is not finite is redone as
        // before.
        private static double Mixed(double[] c, IReadOnlyList<double> data, int start, double small)
        {
            double sum = 0, tiny = 0;
            for (int k = 0; k < c.Length; k++)
            {
                double x = data[start + k];
                if (IsSmall(x, small)) tiny += c[k] * ScaleUp(x);
                else sum += c[k] * x;
            }
            if (double.IsInfinity(sum) || double.IsNaN(sum)) return Rescaled(c, data, start, sum);
            return tiny == 0 ? sum : sum + tiny * Down;
        }

        // x·2^600, exactly: a subnormal x is taken from its integer mantissa, as multiplying one cost a microcode assist,
        // 30 times a normal multiplication.
        private static double ScaleUp(double x)
        {
            if (!(Math.Abs(x) < MinNormal) || x == 0) return x * Up;
            long bits = BitConverter.DoubleToInt64Bits(x), mantissa = bits & 0xFFFFFFFFFFFFFL;
            return (bits < 0 ? -mantissa : mantissa) * UpEpsilon;
        }

        private const double MinNormal = 2.2250738585072014E-308;             // 2^-1022

        private static bool IsSmall(double x, double small) => x != 0 && Math.Abs(x) < small;

        private static bool IsNegativeZero(double x) => BitConverter.DoubleToInt64Bits(x) == long.MinValue;

        private static double Hypot(double x, double y)
        {
            x = Math.Abs(x); y = Math.Abs(y);
            if (x < y) { var t = x; x = y; y = t; }
            if (x == 0) return 0;
            double r = y / x;
            return x * Math.Sqrt(1 + r * r);
        }
    }
}
