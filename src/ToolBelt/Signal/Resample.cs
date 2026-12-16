// ToolBelt drop-in — fully self-contained (BCL only).
using System;

namespace ToolBelt.Signal
{
    /// <summary>
    /// Sample-rate conversion by linear interpolation, plus integer decimation with an anti-alias
    /// pre-average. Linear resampling is cheap and phase-linear — the right default when the signal is
    /// already comfortably oversampled; for aggressive downsampling, pre-filter first.
    /// </summary>
    public static class Resample
    {
#if NETSTANDARD2_0
        // .NET Framework caps an array of elements wider than a byte at 0x7FEFFFFF; Array.MaxLength (0x7FFFFFC7) is .NET's.
        // A length between passed the check there and threw OutOfMemoryException.
        private static readonly int ArrayMaxLength = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription
            .StartsWith(".NET Framework", StringComparison.Ordinal) ? 0x7FEFFFFF : 0x7FFFFFC7;
#else
        private const int ArrayMaxLength = 0x7FFFFFC7;   // Array.MaxLength
#endif

        /// <summary>
        /// Resamples <paramref name="samples"/> to exactly <paramref name="newLength"/> points by linear
        /// interpolation, holding the endpoints fixed.
        /// </summary>
        public static double[] Linear(double[] samples, int newLength)
        {
            if (samples is null) throw new ArgumentNullException(nameof(samples));
            // Past Array.MaxLength the result threw OutOfMemoryException ("array dimensions exceeded").
            if (newLength < 1 || newLength > ArrayMaxLength) throw new ArgumentOutOfRangeException(nameof(newLength), newLength, "New length must be 1 to Array.MaxLength (0x7FFFFFC7; 0x7FEFFFFF on .NET Framework).");
            if (samples.Length == 0) throw new ArgumentException("Input must be non-empty.", nameof(samples));

            var result = new double[newLength];
            if (samples.Length == 1 || newLength == 1)
            {
                for (int i = 0; i < newLength; i++) result[i] = samples[0];
                return result;
            }

            // The position i·(L − 1)/(N − 1) in integers, whole part and remainder: i times a rounded scale missed input
            // points (3 to 99 points put output 49 a few ulps before input 1, interpolated, and NaN from a NaN input 0).
            for (int i = 0; i < newLength; i++)
            {
                long num = (long)i * (samples.Length - 1);
                int lo = (int)(num / (newLength - 1));
                // The last point is the last input: i·scale can round just below it ([0, 1] to 50 points ended at
                // 0.9999999999999999, and [NaN, 1] at NaN).
                if (lo >= samples.Length - 1 || i == newLength - 1) { result[i] = samples[samples.Length - 1]; continue; }
                double frac = (double)(num % (newLength - 1)) / (newLength - 1);
                // On an input point, take it as is: 0 × a NaN or ∞ neighbour is NaN.
                result[i] = frac == 0 ? samples[lo] : Lerp(samples[lo], samples[lo + 1], frac);
            }
            return result;
        }

        /// <summary>
        /// Resamples from <paramref name="sourceRate"/> to <paramref name="targetRate"/> (Hz) by linear interpolation. Output
        /// sample k is at time k/<paramref name="targetRate"/>, the same start as the input; the output covers the input's
        /// duration (length round(N·target/source), a half rounded up, and at least 1), and points past the last input sample
        /// hold its value.
        /// </summary>
        public static double[] ToRate(double[] samples, double sourceRate, double targetRate)
        {
            if (samples is null) throw new ArgumentNullException(nameof(samples));
            if (!(sourceRate > 0) || double.IsInfinity(sourceRate)) throw new ArgumentOutOfRangeException(nameof(sourceRate), sourceRate, "Source rate must be positive and finite.");
            if (!(targetRate > 0) || double.IsInfinity(targetRate)) throw new ArgumentOutOfRangeException(nameof(targetRate), targetRate, "Target rate must be positive and finite.");
            if (samples.Length == 0) throw new ArgumentException("Input must be non-empty.", nameof(samples));
            // Halves went to even: 5 samples halved gave 2 and 7 gave 4.
            double length = Math.Round(samples.Length * (targetRate / sourceRate), MidpointRounding.AwayFromZero);
            // N·(t/s) rounded the ratio first, so a length near a half went the wrong way (1269 samples from 7.8 to 11.7 gave
            // 1904, though the binary rates put N·t/s just under 1903.5): the estimate is corrected against the exact halves
            // 2N·t = (2L ± 1)·s.
            if (length < 4294967296.0)
            {
                long l = (long)length, twoN = 2L * samples.Length;
                while (l > 0 && CompareProducts(targetRate, twoN, sourceRate, 2 * l - 1) < 0) l--;
                while (CompareProducts(targetRate, twoN, sourceRate, 2 * l + 1) >= 0) l++;
                length = l;
            }
            // Past Array.MaxLength (not int.MaxValue) the result threw OutOfMemoryException.
            if (!(length <= ArrayMaxLength)) throw new ArgumentOutOfRangeException(nameof(targetRate), targetRate, "The resampled signal would be longer than Array.MaxLength (0x7FFFFFC7; 0x7FEFFFFF on .NET Framework).");
            int newLength = Math.Max(1, (int)length);

            // Not Linear(samples, newLength): that pins both endpoints, which stretches the spacing away from the target rate.
            double step = sourceRate / targetRate;
            var result = new double[newLength];
            int last = samples.Length - 1;
            for (int i = 0; i < newLength; i++)
            {
                // i·source / target, rounded once: i times the rounded step put output 294 of 1 Hz to 49 Hz 6 ulps off input 6
                // (and NaN from a NaN input 5), though both are at 6 s. Where i·source overflows, the step is used.
                double scaled = i * sourceRate;
                double pos = double.IsInfinity(scaled) ? i * step : scaled / targetRate; // step = ∞ made 0·∞ = NaN, then an index out of range
                // That is two roundings, the product's and the quotient's: output 1122 of s to 2s Hz came out 560.9999999999999,
                // so input 561 (or a NaN there) was missed though the output sits on it. Near an input point the exact
                // products decide whether it is on it.
                double near = Math.Round(pos);
                if (near <= last && Math.Abs(pos - near) <= near * 1e-15 && CompareProducts(targetRate, (long)near, sourceRate, i) == 0)
                {
                    result[i] = samples[(int)near];                         // k·t = i·s
                    continue;
                }
                if (!(pos < last)) { result[i] = i == 0 ? samples[0] : samples[last]; continue; }
                int lo = (int)pos;
                double frac = pos - lo;
                result[i] = frac == 0 ? samples[lo] : Lerp(samples[lo], samples[lo + 1], frac);
            }
            return result;
        }

        private const double Down32 = 1.0 / 4294967296.0, Up32 = 4294967296.0;

        /// <summary>
        /// Downsamples by an integer <paramref name="factor"/>, averaging each block of
        /// <paramref name="factor"/> samples first to suppress aliasing. The result has
        /// <c>samples.Length / factor</c> samples: a trailing partial block (the last <c>Length % factor</c> samples) is
        /// dropped, not averaged short (SciPy's <c>decimate</c> keeps ⌈n/q⌉ samples).
        /// </summary>
        public static double[] Decimate(double[] samples, int factor)
        {
            if (samples is null) throw new ArgumentNullException(nameof(samples));
            if (factor < 1) throw new ArgumentOutOfRangeException(nameof(factor), factor, "Factor must be at least 1.");
            if (factor == 1) return (double[])samples.Clone();

            int outLen = samples.Length / factor;
            var result = new double[outLen];
            for (int i = 0; i < outLen; i++)
            {
                double sum = 0, magnitude = 0;
                bool finite = true;
                for (int j = 0; j < factor; j++)
                {
                    double x = samples[i * factor + j];
                    sum += x;
                    magnitude += Math.Abs(x);
                    finite &= !double.IsInfinity(x) && !double.IsNaN(x);
                }
                // The sum overflowed for representable samples; ∞ then plus a −∞ sample is NaN, so NaN is retried too. Finite
                // samples are averaged exactly, rounded once: the retry scaled by 2^-32 lost the low bits of a small member
                // ([M, M, −M, −M, 1e-310] by 5 was 5e-4 off). Summing x/factor had rounded every term, so three
                // double.MaxValue samples gave ∞. With an infinite sample, the scaled sum gives its ∞ or NaN.
                if (double.IsInfinity(sum) || double.IsNaN(sum))
                {
                    if (finite) { result[i] = Mean(samples, i * factor, factor); continue; }
                    sum = 0;
                    for (int j = 0; j < factor; j++) sum += samples[i * factor + j] * Down32;
                    result[i] = sum / factor * Up32;
                }
                // Members that cancel left the small ones' sum to rounding ([1e16, 1e16, 1, −1e16, −1e16] by 5 gave 0 for
                // 0.2, though the same block near the top of the range took the exact path and gave 0.2): a block whose sum
                // is below 2^-20 of its magnitude is averaged exactly too.
                else if (Math.Abs(sum) < magnitude * 9.5367431640625e-07) result[i] = Mean(samples, i * factor, factor);
                else
                {
                    // The sum and the division each rounded, so constant blocks drifted by an ulp ([0.1 ×3] by 3 gave
                    // 0.10000000000000002, half of random constant blocks did). The second pass adds back what the mean
                    // missed: for a constant block every difference is the same few ulps, summed exactly, so it is exact.
                    // Near the range's ends a difference can overflow; it is then taken scaled by 2^-32, which rounds as the
                    // unscaled one does, so the block's mean does not change with its scale.
                    double mean = sum / factor, rest = 0;
                    for (int j = 0; j < factor; j++) rest += samples[i * factor + j] - mean;
                    double corrected = mean + rest / factor;
                    if (double.IsInfinity(corrected) || double.IsNaN(corrected))
                    {
                        rest = 0;
                        for (int j = 0; j < factor; j++) rest += samples[i * factor + j] * Down32 - mean * Down32;
                        corrected = mean + rest / factor * Up32;
                    }
                    result[i] = double.IsInfinity(corrected) || double.IsNaN(corrected) ? mean : corrected;
                }
            }
            return result;
        }

        // The difference form returns a constant signal exactly (a·(1 − t) + b·t rippled by an ulp); the weighted form is
        // the fallback where b − a overflows. Equal ends are returned as they are (two +∞ samples gave ∞ − ∞ = NaN between
        // them). Subnormal ends rounded d·t and then the sum (Linear([ε, 2ε], 3) had ε for 1.5ε, so 2ε): they are
        // interpolated scaled up by 2^600 (exact) and scaled back, one rounding.
        private static double Lerp(double a, double b, double t)
        {
            if (a == b) return a;
            if (Math.Abs(a) < Small && Math.Abs(b) < Small) return Lerp(a * Up, b * Up, t) * Down;
            double d = b - a;
            return double.IsInfinity(d) ? a * (1 - t) + b * t : a + d * t;
        }

        private static readonly double Up = Math.Pow(2, 600), Down = Math.Pow(2, -600), Small = Math.Pow(2, -400);
        // The sign of x·a − y·b, exactly (x, y finite and ≥ 0; a, b ≥ 0). Each product is under 2^116, so it is compared as a
        // 128-bit integer: as BigIntegers, resampling at an equal or whole-ratio rate (every output on an input point) took
        // 20 times as long as at a rate a hair off.
        private static int CompareProducts(double x, long a, double y, long b)
        {
            var (mx, ex) = Decompose(x);
            var (my, ey) = Decompose(y);
            Multiply((ulong)mx, (ulong)a, out ulong ph, out ulong pl);
            Multiply((ulong)my, (ulong)b, out ulong qh, out ulong ql);
            bool pz = (ph | pl) == 0, qz = (qh | ql) == 0;
            if (pz || qz) return pz && qz ? 0 : pz ? -1 : 1;
            int tp = BitLength(ph, pl) + ex, tq = BitLength(qh, ql) + ey;   // one past each product's leading bit
            if (tp != tq) return tp < tq ? -1 : 1;
            // With the leading bits level, the one with the larger exponent shifts up to the other's, still under 2^128.
            if (ex > ey) ShiftLeft(ref ph, ref pl, ex - ey);
            else if (ey > ex) ShiftLeft(ref qh, ref ql, ey - ex);
            if (ph != qh) return ph < qh ? -1 : 1;
            return pl == ql ? 0 : pl < ql ? -1 : 1;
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

        private static int BitLength(ulong high, ulong low)
        {
            int n = 0;
            if (high != 0) { n = 64; low = high; }
            for (; low != 0; low >>= 1) n++;
            return n;
        }

        private static void ShiftLeft(ref ulong high, ref ulong low, int by)
        {
            if (by >= 64) { high = low << (by - 64); low = 0; }
            else { high = (high << by) | (low >> (64 - by)); low <<= by; }
        }

        // The mean of samples[start .. start + count) rounded once: settled in doubles when that is certain, otherwise exactly.
        private static double Mean(double[] samples, int start, int count) =>
            TryMean(samples, start, count, out double mean) ? mean : ExactMean(samples, start, count);

        // The sum is taken with every addition's error kept (TwoSum) and the errors summed with a bound on their rounding;
        // then q = sum / count is checked by splitting q·count exactly into a double and its error (Dekker): q is kept when
        // the sum minus q·count is further than the bounds from half of count's gap around q (q's neighbours are tried
        // next). Only a mean near a midpoint, or outside 2^-900 to 2^990, is left to the exact sum.
        private static bool TryMean(double[] samples, int start, int count, out double mean)
        {
            mean = 0;
            double s = 0, c = 0, size = 0;
            for (int j = 0; j < count; j++)
            {
                double x = samples[start + j], sum = s + x, v = sum - s, e = (s - (sum - v)) + (x - v);
                s = sum;
                c += e;
                size += Math.Abs(e);
            }
            if (double.IsInfinity(s) || double.IsNaN(s)) return false;
            double bound = size * count * 4.4408920985006262e-16;            // count roundings of c, each under 2^-53 of size
            double m = count, q = (s + c) / m;
            if (q == 0) { if (s == 0 && c == 0 && bound == 0) return true; return false; }   // exactly 0
            for (int step = 0; step < 4; step++)
            {
                double aq = Math.Abs(q);
                if (!(aq >= 1.1830521861667747E-271 && aq <= 1.0463951242053392E+298 / m)) return false; // 2^-900, 2^990
                const double Split = 134217729.0;                           // 2^27 + 1
                double p = q * m, t = Split * q, qh = t - (t - q), ql = q - qh;
                t = Split * m;
                double mh = t - (t - m), ml = m - mh;
                double pe = ((qh * mh - p) + qh * ml + ql * mh) + ql * ml;  // q·count = p + pe exactly
                double h = s - p, v = h - s, he = (s - (h - v)) + (-p - v); // s − p = h + he exactly
                double rest = (he - pe) + c, residual = h + rest;
                double error = bound + (Math.Abs(he) + Math.Abs(pe) + Math.Abs(c) + Math.Abs(h)) * 4.4408920985006262e-16;
                long bits = BitConverter.DoubleToInt64Bits(q);
                double gap = Math.Min(Math.Abs(BitConverter.Int64BitsToDouble(bits + 1) - q), Math.Abs(q - BitConverter.Int64BitsToDouble(bits - 1)));
                if (Math.Abs(residual) + error < 0.5 * m * gap * (1 - 1.0 / (1 << 20))) { mean = q; return true; }
                // the sum lies past q's midpoint towards the residual's side (or too near it to tell)
                q = BitConverter.Int64BitsToDouble(bits + ((residual > 0) == (q > 0) ? 1 : -1));
            }
            return false;
        }

        // The mean of samples[start .. start + count), exactly, rounded once. Summed in a fixed-point accumulator of 32-bit
        // digits whose bit 0 is 2^-1170 (96 bits below the smallest subnormal, room for the quotient), then divided by count
        // digit by digit, what the division drops folded into a sticky last bit; only the digits the block touches are
        // worked. As BigIntegers, every zero-mean block (a whole period of a sine, ±1 alternating) took 18 to 88 times as
        // long as a block that did not cancel.
        private static double ExactMean(double[] samples, int start, int count)
        {
            var digits = new long[MeanDigits];
            int lo = MeanDigits, hi = -1, pending = 0;
            for (int j = 0; j < count; j++)
            {
                var (m, e) = Decompose(samples[start + j]);
                if (m == 0) continue;
                int bit = e + 1170;                                         // at least 96
                lo = Math.Min(lo, bit >> 5);
                hi = Math.Max(hi, (bit >> 5) + 2);
                AddAt(digits, Math.Abs(m), bit, m < 0);
                if (++pending == 1 << 24) { Carry(digits, lo, hi); pending = 0; }
            }
            if (hi < 0) return 0;
            Carry(digits, lo, hi);                                          // the top digit keeps the sign
            bool negative = digits[hi] < 0;
            if (negative)
            {
                for (int i = lo; i <= hi; i++) digits[i] = -digits[i];
                Carry(digits, lo, hi);
            }
            for (; digits[hi] >> 32 != 0; hi++) { digits[hi + 1] += digits[hi] >> 32; digits[hi] &= 0xFFFFFFFFL; }
            while (hi >= lo && digits[hi] == 0) hi--;
            if (hi < lo) return 0;
            // Four digits below the top (the quotient's leading bit is at most 31 below the sum's, so 53 bits and a rounding
            // bit sit above them), or down to digit 2 (below 2^-1074's rounding bit) for a subnormal mean: the remainder is
            // then a sticky bit below the rounding bit.
            int low = Math.Min(lo, Math.Max(2, hi - 4));
            long rem = 0;
            for (int i = hi; i >= low; i--)
            {
                long current = (rem << 32) | digits[i];
                digits[i] = current / count;
                rem = current % count;
            }
            if (rem != 0) digits[low] |= 1;
            double r = Round(digits, low, hi);
            return negative ? -r : r;
        }

        private const int MeanDigits = 72;                                  // 2304 bits: samples and their carries reach 2^2130

        // Adds (or takes away) v < 2^55 at the given bit of the accumulator.
        private static void AddAt(long[] digits, long v, int bit, bool negative)
        {
            int i = bit >> 5, shift = bit & 31;
            long low = (v & (0xFFFFFFFFL >> shift)) << shift, rest = v >> (32 - shift);
            long mid = rest & 0xFFFFFFFFL, top = rest >> 32;
            if (negative) { digits[i] -= low; digits[i + 1] -= mid; digits[i + 2] -= top; }
            else { digits[i] += low; digits[i + 1] += mid; digits[i + 2] += top; }
        }

        // Leaves digits lo..hi − 1 in [0, 2^32), digit hi holding the rest and the sign.
        private static void Carry(long[] digits, int lo, int hi)
        {
            for (int i = lo; i < hi; i++)
            {
                long c = digits[i] >> 32;
                digits[i] -= c << 32;
                digits[i + 1] += c;
            }
        }

        // Digits lo..hi (each in [0, 2^32); the number they make times 2^-1170) rounded once to the nearest double, ties to
        // even, subnormals included.
        private static double Round(long[] digits, int lo, int hi)
        {
            while (hi >= lo && digits[hi] == 0) hi--;
            if (hi < lo) return 0;
            int top = 31;
            while ((digits[hi] >> top) == 0) top--;
            int lead = 32 * hi + top;                                       // the leading bit's position
            if (lead - 1170 > 1023) return double.PositiveInfinity;
            int ulp = Math.Max(lead - 52, 96);                              // 2^-1074 sits at bit 96
            int at = ulp >> 5, shift = ulp & 31;
            ulong m = ((ulong)Digit(digits, at) | (ulong)Digit(digits, at + 1) << 32) >> shift;
            if (shift > 0) m |= (ulong)Digit(digits, at + 2) << (64 - shift);
            m &= (1UL << 53) - 1;                                           // bits past the leading one are 0 already
            int half = ulp - 1, h = half >> 5;
            bool roundBit = ((digits[h] >> (half & 31)) & 1) != 0;
            bool sticky = (digits[h] & ((1L << (half & 31)) - 1)) != 0;
            for (int i = lo; i < h && !sticky; i++) sticky = digits[i] != 0;
            if (roundBit && (sticky || (m & 1) != 0)) m++;
            int e = ulp - 1170;                                             // −1074 to 971: m·2^e is exact, or ∞ past the range
            long scale = e >= -1022 ? (long)(e + 1023) << 52 : 1L << (e + 1074);
            return m * BitConverter.Int64BitsToDouble(scale);
        }

        private static long Digit(long[] digits, int i) => i < digits.Length ? digits[i] : 0;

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
