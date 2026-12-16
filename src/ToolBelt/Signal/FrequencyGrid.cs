// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Numerics;

namespace ToolBelt.Signal
{
    /// <summary>
    /// The frequency axis of an FFT: which physical frequency each bin represents, and the inverse
    /// lookup. Pairs with <see cref="Spectrum"/>, whose one-sided arrays share this <c>N/2 + 1</c> layout.
    /// </summary>
    public static class FrequencyGrid
    {
        /// <summary>
        /// Bin spacing in Hz: <c>sampleRate / fftLength</c>. This is the resolution bandwidth — the
        /// smallest frequency separation two tones can have and still land in distinct bins.
        /// </summary>
        public static double Resolution(int fftLength, double sampleRate)
        {
            ValidateArgs(fftLength, sampleRate);
            return sampleRate / fftLength;
        }

        /// <summary>The frequency (Hz) of a single one-sided bin.</summary>
        public static double BinFrequency(int bin, int fftLength, double sampleRate)
        {
            ValidateArgs(fftLength, sampleRate);
            if (bin < 0 || bin > fftLength / 2)
                throw new ArgumentOutOfRangeException(nameof(bin), bin, "Bin is outside the one-sided range [0, N/2].");
            return Bin(bin, fftLength, sampleRate);
        }

        /// <summary>
        /// The one-sided frequency axis, length <c>N/2 + 1</c>: 0 Hz up to the Nyquist frequency,
        /// aligned bin-for-bin with <see cref="Spectrum.Amplitude"/>.
        /// </summary>
        public static double[] BinFrequencies(int fftLength, double sampleRate)
        {
            ValidateArgs(fftLength, sampleRate);
            int bins = fftLength / 2 + 1;
            var f = new double[bins];
            for (int k = 0; k < bins; k++) f[k] = Bin(k, fftLength, sampleRate);
            return f;
        }

        // k·fs / N (k·fs overflowed for a huge rate although the result, ≤ fs/2, is representable).
        private static double Bin(int k, int fftLength, double sampleRate) => ProductQuotient(k, sampleRate, fftLength);

        // x·y / n rounded once (x, y finite and ≥ 0, n > 0): the product and the quotient each rounded, so the Nyquist bin of
        // N = 6 at 0.1 Hz was 0.05000000000000001, not fs/2 (and about one bin in five was an ulp off). The double estimate
        // (within a few ulps) is moved to the nearest double by comparing x·y·2 with n·(q + neighbour) exactly; a tie goes
        // to the even one.
        private static double ProductQuotient(double x, double y, long n)
        {
            double q = x * y / n;
            if (double.IsInfinity(q)) q = x * (y / n);
            if (double.IsInfinity(q) || double.IsNaN(q) || !(x > 0) || !(y > 0)) return q;
            if (TryNearest(x, y, n, out double near)) return near;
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

        // x·y/n rounded to the nearest double, decided in doubles when that is certain. x and y are scaled by powers of two
        // into [1, 2) (exact), and the scaled quotient's estimate and up to three of its neighbours are tried in turn: x·y
        // and n·q are each split exactly into a double and its error (Dekker), so their difference is known to a few parts
        // in 2^52 of an ulp, and q is kept when that is under half the gap to its nearer neighbour. Scaled back, it is the
        // nearest to x·y/n when it stays normal. Only a quotient near a midpoint goes on to the exact comparison (done every
        // time, the bin axis took more than twice as long as the FFT it labels; tried only on the estimate, a quarter of the
        // bins of a length not a power of two, and every bin at a rate outside 2^±500, still took it).
        private static bool TryNearest(double x, double y, long n, out double result)
        {
            result = 0;
            const double MinNormal = 2.2250738585072014E-308;
            if (!(x >= MinNormal && y >= MinNormal && n < (1L << 53))) return false;
            int ex = Exponent(x), ey = Exponent(y);
            x *= PowerOfTwo(-ex);
            y *= PowerOfTwo(-ey);
            double m = n;
            TwoProduct(x, y, out double p, out double pe);
            double q = p / m;
            for (int i = 0; i < 4; i++)
            {
                TwoProduct(m, q, out double s, out double se);
                double residual = (p - s) + (pe - se);                      // p − s is exact: q is within a few ulps of x·y/n
                double gap = Math.Min(Next(q, 1) - q, q - Next(q, -1));
                if (Math.Abs(residual) < 0.5 * m * gap * (1 - 1.0 / (1L << 40)))
                {
                    int e = ex + ey, half = e / 2;
                    result = q * PowerOfTwo(half) * PowerOfTwo(e - half);   // exact while it stays normal
                    return result >= MinNormal && !double.IsInfinity(result);
                }
                q = Next(q, residual > 0 ? 1 : -1);
            }
            return false;
        }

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

        private static double Next(double q, int step) => BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(q) + step);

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

        /// <summary>
        /// The one-sided bin whose center is closest to <paramref name="frequency"/> (Hz); frequencies beyond either end
        /// (±∞ included) give bin 0 or N/2. A frequency exactly between two centres goes to the higher bin.
        /// </summary>
        public static int NearestBin(double frequency, int fftLength, double sampleRate)
        {
            ValidateArgs(fftLength, sampleRate);
            if (double.IsNaN(frequency)) throw new ArgumentOutOfRangeException(nameof(frequency), frequency, "Frequency must not be NaN.");
            double ratio = frequency * fftLength / sampleRate;
            // f·N overflowed for a huge in-range frequency, giving N/2.
            if (double.IsInfinity(ratio) && !double.IsInfinity(frequency)) ratio = frequency / sampleRate * fftLength;
            // Clamped as a double: the int cast overflows. Ties went to the even bin (2.5 to 2, 3.5 to 4).
            double bin = Math.Round(ratio, MidpointRounding.AwayFromZero);
            int max = fftLength / 2;
            int b = !(bin > 0) ? 0 : bin >= max ? max : (int)bin;
            if (double.IsInfinity(frequency)) return b;
            // f·N/fs rounded twice (the product, then the quotient), so a frequency just off a midpoint went to the far bin
            // (3099.659649122807 Hz, N 2850, 8020 Hz gave 1102 for 1101): the bin is corrected against the exact midpoints
            // f·2N = (2b ± 1)·fs.
            while (b < max && CompareProducts(frequency, 2L * fftLength, sampleRate, 2L * b + 1) >= 0) b++;
            while (b > 0 && CompareProducts(frequency, 2L * fftLength, sampleRate, 2L * b - 1) < 0) b--;
            return b;
        }

        private static void ValidateArgs(int fftLength, double sampleRate)
        {
            if (fftLength <= 0) throw new ArgumentOutOfRangeException(nameof(fftLength), fftLength, "FFT length must be positive.");
            if (!(sampleRate > 0) || double.IsInfinity(sampleRate)) throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, "Sample rate must be positive and finite.");
        }
        // The sign of x·a − y·b, exactly (x, y finite; a, b ≥ 0).
        private static int CompareProducts(double x, long a, double y, long b)
        {
            var (mx, ex) = Decompose(x);
            var (my, ey) = Decompose(y);
            int e = Math.Min(ex, ey);
            return (new BigInteger(mx) * a << (ex - e)).CompareTo(new BigInteger(my) * b << (ey - e));
        }

        // x as an integer mantissa times a power of two (zero has mantissa 0).
        private static (long Mantissa, int Exponent) Decompose(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int exp = (int)((bits >> 52) & 0x7FF);
            long man = bits & 0xFFFFFFFFFFFFFL;
            if (exp == 0) exp = 1; else man |= 1L << 52;
            return (bits < 0 ? -man : man, exp - 1075);
        }
    }
}
