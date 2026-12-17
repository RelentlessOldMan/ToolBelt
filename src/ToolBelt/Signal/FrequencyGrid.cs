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
            // A y under 2^-1021 (with x ≤ n) gives a result on the 2^-1074 grid: worked in integers, never touching the slow
            // subnormal arithmetic (a rate of 3e-308 took 4.5 times as long as 48 kHz through the estimate).
            if (y > 0 && y < 4.4501477170144028E-308 && x >= 0 && x <= n && x == Math.Floor(x) && n < 2147483648L) return SubnormalQuotient((long)x, y, n);
            double q = x * y / n;
            if (double.IsInfinity(q)) q = x * (y / n);
            if (double.IsInfinity(q) || double.IsNaN(q) || !(x > 0) || !(y > 0)) return q;
            if (q < 4.4501477170144028E-308 && x == Math.Floor(x) && x < 2147483648.0 && n < 2147483648L) return SubnormalQuotient((long)x, y, n);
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
        // bins of a length not a power of two, and every bin at a rate outside 2^±500, still took it). A subnormal factor
        // is scaled up by 2^600 first (exact): refused, every bin at a subnormal rate took the exact comparison, 20 times
        // as long as at 48 kHz.
        private static bool TryNearest(double x, double y, long n, out double result)
        {
            result = 0;
            const double MinNormal = 2.2250738585072014E-308;
            if (!(x > 0 && y > 0 && n < (1L << 53))) return false;
            int ex = 0, ey = 0;
            if (x < MinNormal) { x *= PowerOfTwo(600); ex = -600; }
            if (y < MinNormal) { y *= PowerOfTwo(600); ey = -600; }
            int fx = Exponent(x), fy = Exponent(y);
            x *= PowerOfTwo(-fx);
            y *= PowerOfTwo(-fy);
            ex += fx;
            ey += fy;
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

        // k·y/n (k, n under 2^31, y > 0) rounded once, for a result under 2^-1021 (y under it and k ≤ n, or from an
        // estimate a few ulps off), so a whole number of 2^-1074 up to 2^53: with y = M·2^E, that number is k·M·2^(E + 1074)/n, under 2^84, divided
        // in 128-bit integers. TryNearest finds only normal results, so every bin at a subnormal rate went to the exact
        // comparison.
        private static double SubnormalQuotient(long k, double y, long n)
        {
            var (m, e) = Split(y);
            Multiply((ulong)k, (ulong)m, out ulong high, out ulong low);
            int shift = e + 1074;                                           // ≥ 0; the product stays under 2^84 shifted
            if (shift >= 64) { high = low << (shift - 64); low = 0; }
            else if (shift > 0) { high = (high << shift) | (low >> (64 - shift)); low <<= shift; }
            ulong d = (ulong)n, top = (high << 32) | (low >> 32);           // high < 2^20, so top < 2^52
            ulong current = ((top % d) << 32) | (low & 0xFFFFFFFF);         // top % d < n < 2^31
            ulong quotient = ((top / d) << 32) | (current / d), rem = current % d;
            if (2 * rem > d || (2 * rem == d && (quotient & 1) != 0)) quotient++;
            return BitConverter.Int64BitsToDouble((long)quotient);          // quotient·2^-1074 for quotient ≤ 2^53
        }

        // x·y as a 128-bit integer.
        private static void Multiply(ulong x, ulong y, out ulong high, out ulong low)
        {
            ulong x0 = x & 0xFFFFFFFF, x1 = x >> 32, y0 = y & 0xFFFFFFFF, y1 = y >> 32;
            ulong p00 = x0 * y0, p01 = x0 * y1, p10 = x1 * y0, p11 = x1 * y1;
            ulong middle = (p00 >> 32) + (p01 & 0xFFFFFFFF) + (p10 & 0xFFFFFFFF);
            low = (middle << 32) | (p00 & 0xFFFFFFFF);
            high = p11 + (p01 >> 32) + (p10 >> 32) + (middle >> 32);
        }

        // The exponent of a normal x > 0 (x in [2^e, 2^(e+1))); −1023 for a subnormal.
        private static int Exponent(double x) => (int)((BitConverter.DoubleToInt64Bits(x) >> 52) & 0x7FF) - 1023;

        // v·2^k (k in −1023 .. 1023, v at or above 2^-35 of 2^-k, so the result is normal or 0), and whether it is finite:
        // a normal v in two normal steps, a subnormal one (k then at least 989) from its mantissa, neither a subnormal
        // operand.
        private static bool ScaleBy(double v, int k, out double result)
        {
            long bits = BitConverter.DoubleToInt64Bits(v);
            if (((bits >> 52) & 0x7FF) == 0)
            {
                long mantissa = bits & 0xFFFFFFFFFFFFFL;
                result = (bits < 0 ? -mantissa : mantissa) * PowerOfTwo(k - 1074);   // under 2^52 times a normal 2^(k − 1074)
                return true;
            }
            result = v * PowerOfTwo(k / 2) * PowerOfTwo(k - k / 2);         // the first step is towards the result: no overflow early
            return !double.IsInfinity(result);
        }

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
            // Outside 2^±900 every midpoint went to BigIntegers (16 times as long at 1e271 Hz): both sides are scaled by the
            // same power of two, which leaves the comparison's sign alone, the rate into [1, 2) (a subnormal one to normal).
            // A frequency outside them at a rate inside (rates just above 2^-899, frequencies under 2^-900) is scaled the same
            // way: it went to BigIntegers, 9 to 11 times as long as at 48 kHz. Scaled in two normal halves, and a subnormal
            // from its mantissa, before f·N/fs is formed: a rate in [2^1023, 2^1024) was scaled by 2^-1023, a subnormal (3.4
            // times as long), and a subnormal rate or frequency was multiplied and divided as it stood, each a microcode
            // assist (8 times as long at a rate of 2^-1000 and frequencies near 2^-1040, 5 to 7 at 2^-1030). A frequency
            // under 2^-34 of the rate is bin 0 (f·N/fs < 2^-3), taken from the exponents first: f·N/fs was subnormal there
            // past 2^1000 (2^-40 Hz at 2^1000 Hz), and the scaling then never gives a subnormal, so it is exact.
            if (Exponent(frequency) < Exponent(sampleRate) - 34) return 0;    // a subnormal's −1023 is under its exponent
            double x = frequency, y = sampleRate;
            if (!InSplitRange(y) || !InSplitRange(x))
            {
                int k = -Exponent(y);                                       // −1023 to 1023 (a subnormal rate gives 1023)
                if (ScaleBy(x, k, out double sx) && ScaleBy(y, k, out double sy))
                {
                    x = sx;
                    y = sy;
                }
            }
            double ratio = x * fftLength / y;
            // f·N overflowed for a huge in-range frequency, giving N/2.
            if (double.IsInfinity(ratio) && !double.IsInfinity(x)) ratio = x / y * fftLength;
            // Clamped as a double: the int cast overflows. Ties went to the even bin (2.5 to 2, 3.5 to 4).
            double bin = Math.Round(ratio, MidpointRounding.AwayFromZero);
            int max = fftLength / 2;
            int b = !(bin > 0) ? 0 : bin >= max ? max : (int)bin;
            if (double.IsInfinity(frequency)) return b;
            // f·N/fs rounded twice (the product, then the quotient), so a frequency just off a midpoint went to the far bin
            // (3099.659649122807 Hz, N 2850, 8020 Hz gave 1102 for 1101): the bin is corrected against the exact midpoints
            // f·2N = (2b ± 1)·fs.
            while (b < max && CompareMidpoint(x, 2L * fftLength, y, 2L * b + 1) >= 0) b++;
            while (b > 0 && CompareMidpoint(x, 2L * fftLength, y, 2L * b - 1) < 0) b--;
            return b;
        }

        // The sign of x·a − y·b (a, b ≥ 0 and under 2^34), in doubles where both products split exactly into a double and
        // its error (Dekker): rounding is monotonic, so products that round apart are in that order, and products that round
        // alike are ordered by their errors. Taken exactly every time, two BigInteger comparisons made NearestBin 700 times
        // as long as rounding f·N/fs.
        private static int CompareMidpoint(double x, long a, double y, long b)
        {
            if (InSplitRange(x) && InSplitRange(y))
            {
                TwoProduct(x, a, out double p1, out double e1);
                TwoProduct(y, b, out double p2, out double e2);
                if (p1 != p2) return p1 > p2 ? 1 : -1;
                return e1 == e2 ? 0 : e1 > e2 ? 1 : -1;
            }
            // Signs that differ, or sizes more than 2^35 apart (a and b are under 2^34), settle it: a frequency near 1e-281
            // at a rate of 1 went to BigIntegers, 7.5 to 9 times as long as an ordinary one.
            int sx = a == 0 ? 0 : Math.Sign(x), sy = b == 0 ? 0 : Math.Sign(y);
            if (sx != sy || sx == 0) return sx.CompareTo(sy);
            int ex = Exponent(x), ey = Exponent(y);                         // |v| in [2^e, 2^(e + 1)), or under 2^-1022 at −1023
            if (ey > -1023 && ex + 35 < ey) return -sx;                     // |x|·a < 2^(ex + 35) ≤ |y| ≤ |y|·b
            if (ex > -1023 && ey + 35 < ex) return sx;
            return CompareProducts(x, a, y, b);
        }

        // 0, or a magnitude in [2^-900, 2^900]: its products with integers under 2^34 split exactly.
        private static bool InSplitRange(double x) => x == 0 || (Math.Abs(x) >= 1.1830521861667747E-271 && Math.Abs(x) <= 8.452712498170644E+270);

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
