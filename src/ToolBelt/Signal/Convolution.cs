// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.Numerics;

namespace ToolBelt.Signal
{
    /// <summary>
    /// Direct (time-domain) convolution and cross-correlation. These are the O(n·m) reference
    /// implementations — correct and simple; an FFT-based fast path would be graded against exactly these. An element whose
    /// terms cancel (its magnitude under 2^-10 of the sum of their magnitudes), or that lands near the subnormal range, is
    /// summed exactly and rounded once; any other carries only a plain sum's rounding, within about n·2^-42 of it relatively
    /// for an overlap of n terms.
    /// </summary>
    public static class Convolution
    {
#if NETSTANDARD2_0
        // .NET Framework caps an array of elements wider than a byte at 0x7FEFFFFF; Array.MaxLength (0x7FFFFFC7) is .NET's.
        // A length between passed the check there and threw OutOfMemoryException.
        private static readonly int ArrayMaxLength = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription
            .StartsWith(".NET Framework", StringComparison.Ordinal) ? 0x7FEFFFFF : 0x7FFFFFC7;
#else
        private const int ArrayMaxLength = 0x7FFFFFC7;   // Array.MaxLength
#endif

        /// <summary>Full linear convolution of <paramref name="a"/> and <paramref name="b"/> (length a+b-1).</summary>
        public static double[] Convolve(IReadOnlyList<double> a, IReadOnlyList<double> b)
        {
            if (a is null) throw new ArgumentNullException(nameof(a));
            if (b is null) throw new ArgumentNullException(nameof(b));
            if (a.Count == 0 || b.Count == 0) return Array.Empty<double>();

            var result = new double[ResultLength(a, b)];
            var magnitude = new double[result.Length];                     // the sum of each element's |terms|
            for (int i = 0; i < a.Count; i++)
            {
                double ai = a[i];
                for (int j = 0; j < b.Count; j++)
                {
                    double p = ai * b[j];
                    result[i + j] += p;
                    magnitude[i + j] += Math.Abs(p);
                }
            }

            // Products or partial sums overflowed where the true element is representable ([1e200, 1e200] ∗ [1e200, −1e200]
            // gave [∞, NaN, −∞] for [∞, 0, −∞]), or subnormal products were each rounded ([2^-537 ×3] ∗ [2^-538 ×3] gave zeros
            // for [0, ε, 2ε, ε, 0]): such an element is summed again from inputs scaled to a peak near 1 by a power of two
            // (exact) and scaled back, one rounding. An element whose overlap holds a non-finite input is left alone: its ∞ or
            // NaN is the answer (one such input anywhere turned the rescue off for every element). The scale is the overlap's
            // own peaks: with the whole inputs' peaks, [1, x, x, x] ∗ [y, y, y] (products of 0.4ε) was not rescued, because 1·y
            // is normal, and its third element came out 0 for ε.
            bool anyProduct = true;
            bool checkedPeaks = false;
            long[]? digits = null;                                          // ExactSum's accumulator, made once
            for (int k = 0; k < result.Length; k++)
            {
                double r = result[k];
                bool nonFinite = double.IsInfinity(r) || double.IsNaN(r);
                if (!nonFinite && Math.Abs(r) >= TinyResult)
                {
                    // Terms that cancel leave their rounding as the answer: [2^60, 1, −2^60] ∗ [1, 200, 1] gave 256 for 200.
                    // r is finite, so every term is (a non-finite one makes it ∞ or NaN), and only the sum of their magnitudes
                    // can have overflowed, which is cancellation too.
                    if (magnitude[k] > 1024 * Math.Abs(r))
                        result[k] = ExactSum(a, b, k, Math.Max(0, k - (b.Count - 1)), Math.Min(a.Count - 1, k), ref digits);
                    continue;
                }
                if (!checkedPeaks)
                {
                    anyProduct = FinitePeak(a) != 0 && FinitePeak(b) != 0;
                    checkedPeaks = true;
                }
                if (!anyProduct) continue;                                  // every product is 0 or non-finite
                int from = Math.Max(0, k - (b.Count - 1)), to = Math.Min(a.Count - 1, k);
                double pa = 0, pb = 0;
                bool skip = false;
                for (int i = from; i <= to; i++)
                {
                    double x = a[i], y = b[k - i];
                    if (double.IsInfinity(x) || double.IsNaN(x) || double.IsInfinity(y) || double.IsNaN(y)) { skip = true; break; }
                    pa = Math.Max(pa, Math.Abs(x));
                    pb = Math.Max(pb, Math.Abs(y));
                }
                if (skip || pa == 0 || pb == 0) continue;
                int ea = Exponent(pa), eb = Exponent(pb);
                double sum = 0, peak = 0;
                bool lost = false, inexact = false;
                for (int i = from; i <= to; i++)
                {
                    double x = ScaleB(a[i], -ea), y = ScaleB(b[k - i], -eb), p = x * y;
                    if (Math.Abs(p) < 2.2250738585072014E-308 && a[i] != 0 && b[k - i] != 0) lost = true;
                    if (!inexact) inexact = p != 0 && (Math.Abs(p) < TinyProduct || ProductError(x, y, p) != 0);
                    double s = sum + p;
                    if (!inexact) inexact = SumError(sum, p, s) != 0;
                    sum = s;
                    peak = Math.Max(peak, Math.Abs(p));
                }
                // A product far below the overlap's peaks flushed to 0 against them, and when the big ones cancelled it was the
                // answer: [2^1000, 2^1000, 3·2^-1000] ∗ [2^1000, −2^1000, 2^1000] gave 0 for 3. A product or partial sum that
                // rounded is lost the same way when the rest cancel: [2^500, 1, −2^500] ∗ [2^500, 1, 2^500] gave 0 for 1. Either
                // way the element is summed exactly. So is a sum that rounded and lands below 2^-1022, where scaling it back
                // rounds it again ([2.4215097428303153e-255] ∗ [6.184037203339179e-54] gave 1.497470633791096e-308 for
                // 1.4974706337910956e-308). A sum that rounded but did not cancel and stays normal keeps its few ulps.
                double back = ScaleB(sum, ea + eb);
                result[k] = lost || inexact && (Math.Abs(sum) < 0.5 * peak || Math.Abs(back) < 2.2250738585072014E-308)
                    ? ExactSum(a, b, k, from, to, ref digits) : back;
            }
            return result;
        }

        // sum a[i]·b[k − i] over i = from..to, exactly, rounded once. Summed in a fixed-point accumulator of 32-bit digits
        // spanning every product's bits (2^-2148 to 2^2048), each product added as three pieces: summed as BigIntegers, a
        // high-pass kernel over a signal with a DC offset (nearly every element cancelling) took 5.2 s for 20,000 × 1,000,
        // against 0.23 s without the offset.
        private static double ExactSum(IReadOnlyList<double> a, IReadOnlyList<double> b, int k, int from, int to, ref long[]? digits)
        {
            if (digits is null) digits = new long[AccumulatorDigits];
            else Array.Clear(digits, 0, AccumulatorDigits);
            int pending = 0;
            for (int i = from; i <= to; i++)
            {
                var (ma, xa) = Decompose(a[i]);
                var (mb, xb) = Decompose(b[k - i]);
                if (ma == 0 || mb == 0) continue;
                bool negative = (ma < 0) != (mb < 0);
                long ua = Math.Abs(ma), ub = Math.Abs(mb);
                long ah = ua >> 26, al = ua & 0x3FFFFFF, bh = ub >> 26, bl = ub & 0x3FFFFFF; // each under 2^27
                int bit = xa + xb + 2148;
                AddAt(digits, ah * bh, bit + 52, negative);
                AddAt(digits, ah * bl + al * bh, bit + 26, negative);
                AddAt(digits, al * bl, bit, negative);
                // A digit takes under 2^34 a product; carried before it could pass 2^63.
                if (++pending == 1 << 24) { Carry(digits); pending = 0; }
            }
            Carry(digits);
            bool negativeSum = digits[AccumulatorDigits - 1] < 0;
            if (negativeSum)
            {
                for (int i = 0; i < AccumulatorDigits; i++) digits[i] = -digits[i];
                Carry(digits);
            }
            int low = 0, high = AccumulatorDigits - 1;
            while (low < AccumulatorDigits && digits[low] == 0) low++;
            if (low == AccumulatorDigits) return 0;
            while (digits[high] == 0) high--;
            var bytes = new byte[4 * (high - low + 1) + 1];
            for (int i = low; i <= high; i++)
                for (int j = 0; j < 4; j++) bytes[4 * (i - low) + j] = (byte)((digits[i] >> (8 * j)) & 0xFF);
            var value = new BigInteger(bytes);
            return ToDouble(negativeSum ? -value : value, -2148 + 32 * low);
        }

        private const int AccumulatorDigits = 136;                          // 4352 bits: products reach 2^4196 above 2^-2148

        // Adds (or takes away) v < 2^55 at the given bit of the accumulator.
        private static void AddAt(long[] digits, long v, int bit, bool negative)
        {
            int i = bit >> 5, shift = bit & 31;
            long low = (v & (0xFFFFFFFFL >> shift)) << shift, rest = v >> (32 - shift);
            long mid = rest & 0xFFFFFFFFL, top = rest >> 32;
            if (negative) { digits[i] -= low; digits[i + 1] -= mid; digits[i + 2] -= top; }
            else { digits[i] += low; digits[i + 1] += mid; digits[i + 2] += top; }
        }

        // Leaves every digit but the last in [0, 2^32), the last holding the sign.
        private static void Carry(long[] digits)
        {
            for (int i = 0; i < digits.Length - 1; i++)
            {
                long c = digits[i] >> 32;
                digits[i] -= c << 32;
                digits[i + 1] += c;
            }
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

        // m·2^e rounded once to the nearest double (ties to even), subnormals included.
        private static double ToDouble(BigInteger m, int e)
        {
            if (m.IsZero) return 0;
            bool negative = m.Sign < 0;
            if (negative) m = -m;
            byte[] bytes = m.ToByteArray();
            int bits = (bytes.Length - 1) * 8;
            for (int t = bytes[bytes.Length - 1]; t != 0; t >>= 1) bits++;
            int top = bits + e - 1;                                         // the exponent of the leading bit
            if (top > 1023) return negative ? double.NegativeInfinity : double.PositiveInfinity;
            int ulp = Math.Max(top - 52, -1074), shift = ulp - e;
            BigInteger q;
            if (shift <= 0) q = m << -shift;
            else
            {
                q = m >> shift;
                BigInteger rem = m - (q << shift), half = BigInteger.One << (shift - 1);
                if (rem > half || (rem == half && !q.IsEven)) q++;
            }
            double r = (double)q * Math.Pow(2, ulp);                        // q ≤ 2^53: exact, or ∞ past the range
            return negative ? -r : r;
        }

        // x·y − p exactly, for a product p = x·y whose halves neither overflow nor underflow (Dekker).
        private static double ProductError(double x, double y, double p)
        {
            const double Split = 134217729.0;                               // 2^27 + 1
            double t = Split * x, xh = t - (t - x), xl = x - xh;
            t = Split * y;
            double yh = t - (t - y), yl = y - yh;
            return ((xh * yh - p) + xh * yl + xl * yh) + xl * yl;
        }

        // a + b − s exactly, for s = a + b (Knuth).
        private static double SumError(double a, double b, double s)
        {
            double bb = s - a;
            return (a - (s - bb)) + (b - bb);
        }

        // Below 2^-960 a product's error term can itself round, so the product is taken as inexact.
        private const double TinyProduct = 1.0261342003245941E-289;         // 2^-960

        // Below 2^-969 a sum of subnormal products may have lost bits to rounding each one.
        private const double TinyResult = 1.0020841800044864E-292;          // 2^-969
        private const double TwoTo64 = 18446744073709551616.0;

        // The exponent e of x's leading bit, so x·2^-e is in [1, 2).
        private static int Exponent(double x)
        {
            int e = 0;
            while (x >= TwoTo64) { x /= TwoTo64; e += 64; }
            while (x >= 2) { x *= 0.5; e++; }
            while (x < 1 / TwoTo64) { x *= TwoTo64; e -= 64; }
            while (x < 1) { x *= 2; e--; }
            return e;
        }

        // a + b − 1 overflowed int for two long virtual lists (OverflowException, not an argument error).
        private static int ResultLength(IReadOnlyList<double> a, IReadOnlyList<double> b)
        {
            long length = (long)a.Count + b.Count - 1;
            if (length > ArrayMaxLength) throw new ArgumentException($"The result would have {length} elements, more than Array.MaxLength (0x7FFFFFC7; 0x7FEFFFFF on .NET Framework) holds.", nameof(b));
            return (int)length;
        }

        private static double FinitePeak(IReadOnlyList<double> x)
        {
            double peak = 0;
            for (int i = 0; i < x.Count; i++)
            {
                double v = Math.Abs(x[i]);
                if (v > peak && !double.IsInfinity(v)) peak = v;           // NaN fails v > peak
            }
            return peak;
        }

        // x·2^e in exact power-of-two steps (2^e alone overflows past 1023 and underflows past −1074); only the last step
        // can round, when the result is subnormal.
        private static double ScaleB(double x, int e)
        {
            for (; e > 1000; e -= 1000) x *= Math.Pow(2, 1000);
            if (e < -1000)
            {
                // Down to the bottom of the normal range first, exactly, then the rest in one step: a first 2^-1000 that
                // landed subnormal rounded, and the last step rounded again (c·2^-1050 came out 2ε for 1ε).
                int biased = (int)((BitConverter.DoubleToInt64Bits(x) >> 52) & 0x7FF);
                int down = Math.Min(-e, Math.Max(0, biased - 1));          // x·2^-down stays at or above 2^-1022
                e += down;
                for (; down > 1000; down -= 1000) x *= Math.Pow(2, -1000);
                x *= Math.Pow(2, -down);
                return x * Math.Pow(2, Math.Max(e, -1075));                 // past 2^-1075 the result rounds to ±0 anyway
            }
            return x * Math.Pow(2, e);
        }

        /// <summary>
        /// Full cross-correlation of <paramref name="a"/> and <paramref name="b"/> (NumPy's <c>correlate(a, b, 'full')</c>).
        /// Element <c>k</c> is the overlap at lag <c>k - (b.Count - 1)</c>, so zero lag is element <c>b.Count - 1</c> (the
        /// center element only when the lengths are equal).
        /// </summary>
        public static double[] CrossCorrelate(IReadOnlyList<double> a, IReadOnlyList<double> b)
        {
            if (a is null) throw new ArgumentNullException(nameof(a));
            if (b is null) throw new ArgumentNullException(nameof(b));
            if (a.Count == 0 || b.Count == 0) return Array.Empty<double>();
            ResultLength(a, b);                                             // before the reversed copy is allocated
            // Cross-correlation is convolution with the second sequence reversed.
            var reversed = new double[b.Count];
            for (int i = 0; i < b.Count; i++) reversed[i] = b[b.Count - 1 - i];
            return Convolve(a, reversed);
        }
    }
}
