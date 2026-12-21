// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.Numerics;

namespace ToolBelt.Signal
{
    /// <summary>How <see cref="PeakInterpolation.SpectralPeak"/> refines a peak between bins.</summary>
    public enum PeakMethod
    {
        /// <summary>A parabola through the three linear magnitudes around the peak.</summary>
        Parabolic,

        /// <summary>
        /// A parabola through the log magnitudes (equivalently, "parabolic on dB") — exact for a Gaussian-shaped peak and
        /// markedly better than <see cref="Parabolic"/> with Hann or Gaussian windows. Needs positive magnitudes.
        /// </summary>
        Gaussian,
    }

    /// <summary>
    /// Sub-sample peak location: fits a parabola (or a Gaussian, via a parabola on logarithms) through a sample and its two
    /// neighbours and returns the fractional offset of the true maximum and its height. Applied to a magnitude spectrum it
    /// turns a frequency readout quantised to the bin spacing into one accurate to a small fraction of a bin — a cheap fix
    /// that improves every spectral frequency/amplitude reading.
    /// </summary>
    public static class PeakInterpolation
    {
        /// <summary>
        /// The vertex of the parabola through (−1, <paramref name="left"/>), (0, <paramref name="center"/>), (+1, <paramref name="right"/>):
        /// offset in [−½, ½] relative to the centre sample when the centre is the local maximum, and the peak height.
        /// </summary>
        /// <remarks>
        /// The offset is the vertex formula worked in doubles, not the exact vertex rounded once: with random neighbours of a
        /// centre of 1 about one offset in seven is an ulp off. An offset that underflows can lose its last unit the same
        /// way: (2^-1073, 1, 0) gives −0 where the exact vertex, just past −2^-1075, rounds to −2^-1074.
        /// </remarks>
        public static (double Offset, double Peak) Parabolic(double left, double center, double right)
        {
            // Values near ±double.MaxValue overflowed 2·centre or left − right (the offset came out −0 or NaN): the same in
            // quarters, which is exact there.
            if (IsFinite(left) && IsFinite(center) && IsFinite(right)
                && (double.IsInfinity(2 * center) || double.IsInfinity(left - right)
                    || double.IsInfinity(left - center) || double.IsInfinity(right - center)
                    || double.IsInfinity((left - center) + (right - center))))   // (−0.9e308, 0.8e308, −0.85e308): offset 0
            {
                var (o, p) = Vertex(left / 4, center / 4, right / 4);
                return (o, p * 4);
            }
            // Subnormal values: 0.5·(left − right) lost its bit and the differences rounded, so (ε, 2ε, 0) had offset −0 for
            // −1/6. Scaled up by 2^600 (exact) the vertex is found as for normal values, and its height scaled back.
            double peak = Math.Max(Math.Abs(left), Math.Max(Math.Abs(center), Math.Abs(right)));
            if (peak > 0 && peak < Small)
            {
                var (o, p) = Vertex(left * Up, center * Up, right * Up);
                return (o, p * Down);
            }
            var vertex = Vertex(left, center, right);
            // Past the three points the height's correction, ¼·(left − right)·offset, can overflow though the height does
            // not: (1.87e307, 3.97e307, 6.18e307) gave −∞ for −1.69e308. The same in quarters, which is exact there.
            if (double.IsInfinity(vertex.Peak) && IsFinite(left) && IsFinite(center) && IsFinite(right))
            {
                var (o, p) = Vertex(left / 4, center / 4, right / 4);
                return (o, p * 4);
            }
            return vertex;
        }

        private static readonly double Up = Math.Pow(2, 600), Down = Math.Pow(2, -600), Small = Math.Pow(2, -400);

        private static (double Offset, double Peak) Vertex(double left, double center, double right)
        {
            // (left − c) + (right − c): left − 2c + right cancelled on a near-flat peak, 55,921 ulps off the exact vertex at
            // (6.2434219313738834e144, 6.243479082300001e144, 6.243452974771369e144). Close values subtract exactly.
            double denom = (left - center) + (right - center);
            if (denom == 0) return (0, center);
            // A subnormal left − right lost its last bit to the halving: (3·2^-1074, 2^-400, 0) gave an offset 33% off, and
            // (2^-1074, 1e-100, 0) gave −0 for −1.2e-224 (round 379; only peaks under 2^-400 are scaled up). Halved after
            // the division instead, where the quotient is normal (it is under 2^53, so the halving cannot overflow) and the
            // halving exact.
            double difference = left - right;
            double delta = Math.Abs(difference) < 4.4501477170144028E-308       // 2^-1021
                ? difference / denom * 0.5
                : 0.5 * difference / denom;
            return (delta, center - 0.25 * (left - right) * delta);
        }

        private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);

        /// <summary>The peak of the Gaussian through the three (positive) values: a parabola fitted to their logarithms.</summary>
        public static (double Offset, double Peak) Gaussian(double left, double center, double right)
        {
            if (!(left > 0)) throw new ArgumentOutOfRangeException(nameof(left), left, "Gaussian interpolation needs positive values.");
            if (!(center > 0)) throw new ArgumentOutOfRangeException(nameof(center), center, "Gaussian interpolation needs positive values.");
            if (!(right > 0)) throw new ArgumentOutOfRangeException(nameof(right), right, "Gaussian interpolation needs positive values.");
            // Fitted to the logs relative to the centre: logs of size 700 cancelled, so the offset depended on the scale
            // (-0.000352 for values near 1.906, -0.002262 for the same times 2^1000), and the height, exp(ln c), lost up to 264
            // ulps (a flat 1e300 came back 9.999999999999763e299, double.Epsilon came back 0).
            var (delta, logGain) = Parabolic(LogRatio(left, center), 0, LogRatio(right, center));
            double peak = center * Math.Exp(logGain);
            if (double.IsInfinity(peak)) peak = Math.Exp(Math.Log(center) + logGain);
            return (delta, peak);
        }

        // ln(v / c), from the logs only when the ratio leaves the normal range.
        private static double LogRatio(double v, double c)
        {
            double q = v / c;
            return q >= 2.2250738585072014E-308 && !double.IsInfinity(q) ? Math.Log(q) : Math.Log(v) - Math.Log(c);
        }

        /// <summary>
        /// Refines the peak of a magnitude spectrum (bins 0 … fftLength/2): at <paramref name="bin"/>, or at the largest bin if
        /// none is given (NaN bins are skipped). Returns the interpolated frequency, magnitude and fractional bin. A peak in the
        /// first or last bin, or a <paramref name="bin"/> that is not a local maximum, is returned uninterpolated. Bins past
        /// fftLength/2 (a two-sided spectrum's) are taken too, bin k at k·sampleRate/fftLength, past the Nyquist frequency.
        /// </summary>
        public static (double Frequency, double Magnitude, double Bin) SpectralPeak(IReadOnlyList<double> magnitude, double sampleRate,
            int fftLength, PeakMethod method = PeakMethod.Gaussian, int? bin = null)
        {
            if (magnitude is null) throw new ArgumentNullException(nameof(magnitude));
            if (magnitude.Count == 0) throw new ArgumentException("Spectrum is empty.", nameof(magnitude));
            if (!(sampleRate > 0) || double.IsInfinity(sampleRate)) throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, "Sample rate must be positive and finite.");
            if (fftLength < 1) throw new ArgumentOutOfRangeException(nameof(fftLength), fftLength, "FFT length must be positive.");
            // An undefined method was taken as Parabolic; WelchPsd and Window refuse undefined enum values too.
            if (!Enum.IsDefined(typeof(PeakMethod), method)) throw new ArgumentOutOfRangeException(nameof(method), method, "Unknown peak method.");
            int k = bin ?? ArgMax(magnitude);
            if (k < 0 || k >= magnitude.Count) throw new ArgumentOutOfRangeException(nameof(bin), bin, "Bin outside the spectrum.");

            double offset = 0, peak = magnitude[k];
            if (k > 0 && k < magnitude.Count - 1 && magnitude[k] >= magnitude[k - 1] && magnitude[k] >= magnitude[k + 1])
            {
                (offset, peak) = method == PeakMethod.Gaussian && magnitude[k - 1] > 0 && magnitude[k] > 0 && magnitude[k + 1] > 0
                    ? Gaussian(magnitude[k - 1], magnitude[k], magnitude[k + 1])
                    : Parabolic(magnitude[k - 1], magnitude[k], magnitude[k + 1]);
                // Not a local maximum (or a NaN vertex, from ∞ neighbours): don't extrapolate.
                if (!(Math.Abs(offset) <= 1)) { offset = 0; peak = magnitude[k]; }
            }
            double fractionalBin = k + offset;
            // k·fs overflowed for a huge rate; FrequencyGrid has the same rounding.
            return (ProductQuotient(fractionalBin, sampleRate, fftLength), peak, fractionalBin);
        }

        // x·y / n rounded once (x, y finite and ≥ 0, n > 0): the product and the quotient each rounded, so the Nyquist bin of
        // N = 6 at 0.1 Hz was 0.05000000000000001, not fs/2 (and about one bin in five was an ulp off). The double estimate
        // (within a few ulps) is moved to the nearest double by comparing x·y·2 with n·(q + neighbour) exactly; a tie goes
        // to the even one.
        private static double ProductQuotient(double x, double y, long n)
        {
            // Settled in doubles when that is certain: every call took at least two BigInteger comparisons, 18 times as long
            // as FrequencyGrid.BinFrequency, which had this fast path. Tried first: x·y/n of a subnormal rate was two microcode
            // assists, 1.4 times as long as the rate 2^80 up (round 378).
            if (x > 0 && y > 0 && TryNearest(x, y, n, out double near)) return near;
            double q = x * y / n;
            if (double.IsInfinity(q)) q = x * (y / n);
            if (double.IsNaN(q) || !(x > 0) || !(y > 0)) return q;
            if (double.IsInfinity(q))
            {
                // x·(y/n) rounds y/n first, so 6·MaxValue/6 gave ∞ for MaxValue: ∞ only from the midpoint above MaxValue,
                // (MaxValue + 2^1024)/2, compared exactly with both halved (the larger factor halves exactly).
                double hx = x >= y ? x / 2 : x, hy = x >= y ? y : y / 2;
                if (CompareMidpoint(hx, hy, n, double.MaxValue / 2, 8.98846567431158E+307) >= 0) return q;   // 2^1023; a tie goes to ∞, MaxValue is odd
                q = double.MaxValue;
            }
            for (int i = 0; i < 64; i++)
            {
                double up = Next(q, 1);
                int c = double.IsInfinity(up) ? -1 : CompareMidpoint(x, y, n, q, up);
                if (c > 0 || (c == 0 && (BitConverter.DoubleToInt64Bits(q) & 1) != 0)) { q = up; continue; }
                if (q == 0) break;
                double down = Next(q, -1);
                c = CompareMidpoint(x, y, n, down, q);
                if (c < 0 || (c == 0 && (BitConverter.DoubleToInt64Bits(q) & 1) != 0)) { q = down; continue; }
                break;
            }
            return q;
        }

        private static double Next(double q, int step) => BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(q) + step);

        // x·y/n rounded to the nearest double, decided in doubles when that is certain (FrequencyGrid's TryNearest). x and y
        // are scaled by powers of two into [1, 2) (exact), and the scaled quotient's estimate and up to three of its
        // neighbours are tried in turn: x·y and n·q are each split exactly into a double and its error (Dekker), so their
        // difference is known to a few parts in 2^52 of an ulp, and q is kept when that is under half the gap to its nearer
        // neighbour. Scaled back, it is the nearest to x·y/n when it stays normal. A subnormal factor is scaled up by 2^600
        // first (exact).
        private static bool TryNearest(double x, double y, long n, out double result)
        {
            result = 0;
            const double MinNormal = 2.2250738585072014E-308;
            if (!(x > 0 && y > 0 && n < (1L << 53))) return false;
            int ex = 0, ey = 0;
            if (x < MinNormal) { x = Up600(x); ex = -600; }
            if (y < MinNormal) { y = Up600(y); ey = -600; }
            int fx = Exponent(x), fy = Exponent(y);
            x *= PowerOfTwo(-fx);
            y *= PowerOfTwo(-fy);
            ex += fx;
            ey += fy;
            double m = n;
            TwoProduct(x, y, out double p, out double pe);
            double q = p / m;
            int e = ex + ey, grid = -1074 - e;
            // A subnormal result was always refused, so a subnormal sample rate went to the BigInteger comparisons on every
            // call, 2.1 times as long (round 378). It is the integer k nearest x·y/n·2^1074: k·2^grid is tried against the
            // scaled quotient the same way, with the gap 2^grid. k is kept only when x·y is within half a gap of n·k·2^grid, so
            // within a factor 2 of it (k ≥ 1), where p − s is exact; outside, |p − s| is at least that half gap, so it cannot
            // be taken for less. k = 0 (s = 0) leaves p itself. Until round 378 k had to be at least 2, so a frequency under
            // 1.5·2^-1074 took the BigInteger path, 3.4 times as long.
            if (grid >= -1022 && grid <= 971 && q < PowerOfTwo(grid + 52))
            {
                double g = PowerOfTwo(grid), k = Math.Floor(q * PowerOfTwo(-grid) + 0.5);   // q·2^-grid is under 2^52: exact
                for (int i = 0; i < 2 && k >= 0; i++)
                {
                    TwoProduct(m, k * g, out double s, out double se);
                    double residual = (p - s) + (pe - se);
                    if (Math.Abs(residual) < 0.5 * m * g * (1 - 1.0 / (1L << 40)))
                    {
                        result = BitConverter.Int64BitsToDouble((long)k);           // k·2^-1074; 2^52 is the smallest normal
                        return true;
                    }
                    k += residual > 0 ? 1 : -1;
                }
                return false;
            }
            for (int i = 0; i < 4; i++)
            {
                TwoProduct(m, q, out double s, out double se);
                double residual = (p - s) + (pe - se);                      // p − s is exact: q is within a few ulps of x·y/n
                double gap = Math.Min(Next(q, 1) - q, q - Next(q, -1));
                if (Math.Abs(residual) < 0.5 * m * gap * (1 - 1.0 / (1L << 40)))
                {
                    int half = e / 2;
                    result = q * PowerOfTwo(half) * PowerOfTwo(e - half);   // exact while it stays normal
                    return result >= MinNormal && !double.IsInfinity(result);
                }
                q = Next(q, residual > 0 ? 1 : -1);
            }
            return false;
        }

        // x·2^600 for a subnormal x > 0, from its mantissa (an integer times 2^-474): the product was a microcode assist.
        private static double Up600(double x) => (BitConverter.DoubleToInt64Bits(x) & 0xFFFFFFFFFFFFFL) * PowerOfTwo(-474);

        // The exponent of a normal x > 0 (x in [2^e, 2^(e+1))).
        private static int Exponent(double x) => (int)((BitConverter.DoubleToInt64Bits(x) >> 52) & 0x7FF) - 1023;

        // 2^e for e in −1074 .. 1023.
        private static double PowerOfTwo(int e) =>
            BitConverter.Int64BitsToDouble(e >= -1022 ? (long)(e + 1023) << 52 : 1L << (e + 1074));

        // x·y = p + e exactly, for x·y and its halves well inside the normal range.
        private static void TwoProduct(double x, double y, out double p, out double e)
        {
            const double Split = 134217729.0;                               // 2^27 + 1
            p = x * y;
            double t = Split * x, xh = t - (t - x), xl = x - xh;
            t = Split * y;
            double yh = t - (t - y), yl = y - yh;
            e = ((xh * yh - p) + xh * yl + xl * yh) + xl * yl;
        }

        // The sign of x·y·2 − n·(a + b), exactly (all finite and ≥ 0).
        private static int CompareMidpoint(double x, double y, long n, double a, double b)
        {
            var (mx, ex) = Split(x);
            var (my, ey) = Split(y);
            var (ma, ea) = Split(a);
            var (mb, eb) = Split(b);
            int e = Math.Min(ex + ey, Math.Min(ea, eb));
            BigInteger left = (new BigInteger(mx) * my) << (ex + ey - e + 1);
            BigInteger right = ((new BigInteger(ma) << (ea - e)) + (new BigInteger(mb) << (eb - e))) * n;
            return left.CompareTo(right);
        }

        // x ≥ 0 as an integer mantissa times a power of two.
        private static (long Mantissa, int Exponent) Split(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int exp = (int)((bits >> 52) & 0x7FF);
            long man = bits & 0xFFFFFFFFFFFFFL;
            if (exp == 0) exp = 1; else man |= 1L << 52;
            return (man, exp - 1075);
        }

        private static int ArgMax(IReadOnlyList<double> v)
        {
            int best = -1;
            for (int i = 0; i < v.Count; i++) if (!double.IsNaN(v[i]) && (best < 0 || v[i] > v[best])) best = i;
            if (best < 0) throw new ArgumentException("Spectrum is all NaN.", "magnitude");
            return best;
        }
    }
}
