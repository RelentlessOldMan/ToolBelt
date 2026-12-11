// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.Numerics;

namespace ToolBelt.Numerics
{
    /// <summary>
    /// The classical Pythagorean means plus root-mean-square. Geometric and harmonic means require all
    /// values to be strictly positive (NaN is rejected); arithmetic mean and RMS accept any values. Each is
    /// computed so that it does not overflow or underflow when the mean itself is representable (1e308 values,
    /// subnormals). For positive data the ordering HM ≤ GM ≤ AM ≤ RMS holds up to rounding (equal values can come
    /// out an ulp apart), and each mean lies between the smallest and largest value.
    /// </summary>
    public static class Means
    {
        /// <summary>Arithmetic mean (sum / n).</summary>
        public static double Arithmetic(IReadOnlyList<double> values)
        {
            Require(values);
            double sum = 0, error = 0, magnitude = 0, min = double.PositiveInfinity, max = double.NegativeInfinity;
            bool nan = false, posInf = false, negInf = false;
            for (int i = 0; i < values.Count; i++)
            {
                double v = values[i];
                if (double.IsNaN(v)) nan = true;
                else if (double.IsPositiveInfinity(v)) posInf = true;
                else if (double.IsNegativeInfinity(v)) negInf = true;
                else
                {
                    // Compensated (Neumaier): summed plainly, values that cancel lost the mean ({1e300, 1, −1e300} gave 0,
                    // not 1/3), and it depended on their order.
                    double t = sum + v;
                    error += Math.Abs(sum) >= Math.Abs(v) ? (sum - t) + v : (v - t) + sum;
                    sum = t;
                    magnitude += Math.Abs(v);
                    min = Math.Min(min, v);
                    max = Math.Max(max, v);
                }
            }
            // Infinities decide the mean by themselves: summed in, an overflowed finite part (1e308 + 1e308) met −∞ as NaN.
            if (nan || (posInf && negInf)) return double.NaN;
            if (posInf) return double.PositiveInfinity;
            if (negInf) return double.NegativeInfinity;
            // The sum of finite values can overflow (two 1e308s). Σ(x/n) could not, but rounded every term, which values
            // that nearly cancel are left with ({1e308, 1e308, −7e307, −1.3e308} gave 0, not −2.49e291): summed exactly,
            // as integers at the least exponent, and rounded once. So is a sum that cancels to within 2^-48·n of Σ|x|,
            // where the compensated sum's error (2ε of itself plus up to n²ε²/2 of Σ|x|) could pass an ulp ({1e308, −1e308,
            // 1, 1e308, −1e308} gave 0, not 0.2), and one whose Σ|x| overflows.
            double compensated = sum + error;
            if (double.IsInfinity(sum) || !(Math.Abs(compensated) >= values.Count * 3.5527136788005009E-15 * magnitude))
                return Math.Min(Math.Max(ExactMean(values), min), max);
            // Held in [min, max] as the other means are: sum / n rounds twice, so {0.1, 0.1, 0.1} gave 0.10000000000000002.
            // The quotient of the compensated sum rounded twice too, and was an ulp off in about 1 in 40 random sets
            // ({1.1e-5, 6.1e-296, −7.8e-307, −13983.4765625, 41082208} gave 8213644.904689702, not ..703): it is corrected
            // by the remainder, worked exactly, and a mean within its error bound of a rounding tie is worked exactly.
            double mean = RoundedQuotient(sum, error, values.Count, magnitude);
            if (double.IsNaN(mean)) mean = ExactMean(values);
            return Math.Min(Math.Max(mean, min), max);
        }

        // (sum + error) / n rounded once, or NaN where that is not certain: the remainder of the quotient q is worked
        // exactly (Dekker's product), and the correction it gives settles the rounding unless it lies within the sum's
        // error (about 2ε² of Σ|x| over n, as compensated) of half an ulp of q.
        private static double RoundedQuotient(double sum, double error, int n, double magnitude)
        {
            double s = sum + error, bv = s - sum, e = (sum - (s - bv)) + (error - bv);
            if (s == 0) return e / n;
            // The split holds below 2^995, and its error terms stay normal above 2^-900.
            if (!(Math.Abs(s) < 1e299 && Math.Abs(s) > 1e-270)) return double.NaN;
            double q = s / n, p = q * n;
            double qh = Split(q, out double ql), nh = Split(n, out double nl);
            double pl = ((qh * nh - p) + qh * nl + ql * nh) + ql * nl;
            double t = (((s - p) - pl) + e) / n;
            if (t == 0) return q;
            long bits = BitConverter.DoubleToInt64Bits(q);
            double next = BitConverter.Int64BitsToDouble(bits + ((t > 0) == (q > 0) ? 1 : -1));
            double half = Math.Abs(next - q) / 2;
            // The error accumulator is a plain sum of terms up to kε·Σ|x| each, so it rounds by up to n²ε²/2 of Σ|x|: n/2 of
            // it in the mean. Bounded by 4ε² alone, means within that of a tie came out an ulp off and order-dependent
            // (2^40, 99,998 values near 0.0625, −2^40). A doubt of half an ulp or more always falls back (|t| is at most
            // about half an ulp).
            double doubt = 4 * 1.1102230246251565E-16 * Math.Abs(t) + (4.0 + n) * 1.2325951644078309E-32 * magnitude;
            if (Math.Abs(Math.Abs(t) - half) <= doubt) return double.NaN;
            return q + t;
        }

        // x = hi + lo exactly, each with at most 26 significant bits (Veltkamp), for |x| below about 2^995.
        private static double Split(double x, out double lo)
        {
            double c = 134217729.0 * x; // 2^27 + 1
            double hi = c - (c - x);
            lo = x - hi;
            return hi;
        }

        /// <summary>Geometric mean (n-th root of the product), computed in log space. Requires positive values.</summary>
        public static double Geometric(IReadOnlyList<double> values)
        {
            Require(values);
            // Each value split into a power of two and a mantissa in [1, 2): only the mantissas' logs are summed
            // (compensated), and the exponents exactly. exp(Σ ln x / n) lost hundreds of ulps at large exponents (three
            // equal 1e300s gave 9.999999999999763e299) and fell below the harmonic mean.
            long exponents = 0;
            double sum = 0, compensation = 0, min = double.PositiveInfinity, max = 0;
            bool infinite = false;
            for (int i = 0; i < values.Count; i++)
            {
                double v = values[i];
                if (!(v > 0))
                    throw new ArgumentException("Geometric mean requires strictly positive values.", nameof(values));
                if (double.IsPositiveInfinity(v)) { infinite = true; continue; }
                if (v < min) min = v;
                if (v > max) max = v;
                int e = Exponent(v);
                exponents += e;
                double term = Math.Log(ScaleB(v, -e)), t = sum + term;
                compensation += Math.Abs(sum) >= Math.Abs(term) ? (sum - t) + term : (term - t) + sum;
                sum = t;
            }
            if (infinite) return double.PositiveInfinity;
            int n = values.Count;
            long q = exponents / n, r = exponents % n;
            double g = ScaleB(Math.Exp((sum + compensation) / n + (double)r / n * 0.69314718055994531), (int)q);
            return Math.Max(min, Math.Min(max, g));
        }

        /// <summary>Harmonic mean (n / sum of reciprocals). Requires positive values.</summary>
        public static double Harmonic(IReadOnlyList<double> values)
        {
            Require(values);
            double min = double.PositiveInfinity, max = 0;
            for (int i = 0; i < values.Count; i++)
            {
                if (!(values[i] > 0))
                    throw new ArgumentException("Harmonic mean requires strictly positive values.", nameof(values));
                if (values[i] < min) min = values[i];
                if (values[i] > max) max = values[i];
            }
            if (double.IsPositiveInfinity(min)) return min;
            // Reciprocals scaled by the smallest value lie in (0, 1]: 1/x overflowed for a subnormal x.
            double sumScaled = 0;
            for (int i = 0; i < values.Count; i++) sumScaled += min / values[i];
            // Held in [min, max] as the other means are: near-equal values landed an ulp above the largest, and near
            // double.MaxValue overflowed to ∞.
            return Math.Min(Math.Max(min * (values.Count / sumScaled), min), max);
        }

        /// <summary>Root mean square (quadratic mean).</summary>
        public static double RootMeanSquare(IReadOnlyList<double> values)
        {
            Require(values);
            // Scale by the largest magnitude, so the squares neither overflow (1e200) nor underflow (1e-200).
            double max = 0;
            for (int i = 0; i < values.Count; i++)
            {
                double a = Math.Abs(values[i]);
                if (double.IsNaN(a)) return double.NaN;
                if (a > max) max = a;
            }
            if (max == 0 || double.IsInfinity(max)) return max;
            double sumSquares = 0;
            for (int i = 0; i < values.Count; i++)
            {
                double r = values[i] / max;
                sumSquares += r * r;
            }
            return max * Math.Sqrt(sumSquares / values.Count);
        }

        // floor(log2 x) for a positive finite x, subnormals included.
        private static int Exponent(double x)
        {
            int e = (int)((BitConverter.DoubleToInt64Bits(x) >> 52) & 0x7FF);
            return e == 0 ? Exponent(x * 18446744073709551616.0) - 64 : e - 1023;
        }

        // x·2^k without overflowing the factor itself (2^k alone is out of range for |k| > 1023).
        private static double ScaleB(double x, int k)
        {
            while (k > 1000) { x *= Pow2(1000); k -= 1000; }
            while (k < -1000) { x *= Pow2(-1000); k += 1000; }
            return x * Pow2(k);
        }

        // Σ values / n rounded once, for finite values.
        private static double ExactMean(IReadOnlyList<double> values)
        {
            int minE = int.MaxValue;
            for (int i = 0; i < values.Count; i++)
            {
                SplitBits(values[i], out long mv, out int ev);
                if (mv != 0) minE = Math.Min(minE, ev);
            }
            if (minE == int.MaxValue) return 0;
            BigInteger num = BigInteger.Zero, den = values.Count;
            for (int i = 0; i < values.Count; i++)
            {
                SplitBits(values[i], out long mv, out int ev);
                if (mv != 0) num += (BigInteger)mv << (ev - minE);
            }
            if (num.IsZero) return 0;
            // At least 66 bits of quotient, and a sticky bit for the remainder, so the one rounding is to nearest.
            int k = (int)Math.Max(0, 66 - BitLength(BigInteger.Abs(num)) + BitLength(den));
            BigInteger q = BigInteger.DivRem(num << k, den, out BigInteger rem);
            q = (q << 1) + (rem.IsZero ? 0 : rem.Sign);
            return RoundToDouble(q, (long)minE - k - 1);
        }

        // x = mantissa·2^exponent exactly, for a finite x.
        private static void SplitBits(double x, out long mantissa, out int exponent)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int be = (int)((bits >> 52) & 0x7FF);
            long m = bits & 0xFFFFFFFFFFFFFL;
            if (be == 0) be = 1; else m |= 1L << 52;
            exponent = be - 1075;
            mantissa = bits < 0 ? -m : m;
        }

        // m·2^e rounded once to the nearest double (ties to even), subnormals and overflow included.
        private static double RoundToDouble(BigInteger m, long e)
        {
            if (m.IsZero) return 0;
            bool neg = m.Sign < 0;
            if (neg) m = -m;
            long top = BitLength(m) - 1 + e;               // floor(log2 |m·2^e|)
            if (top > 1023) return neg ? double.NegativeInfinity : double.PositiveInfinity;
            long q = Math.Max(top - 52, -1074);            // the result's ulp
            long shift = q - e;
            BigInteger kept;
            if (shift <= 0) kept = m << (int)-shift;
            else
            {
                kept = m >> (int)shift;
                BigInteger rest = m - (kept << (int)shift), half = BigInteger.One << (int)(shift - 1);
                if (rest > half || (rest == half && !kept.IsEven)) kept += 1;
            }
            double r = (long)kept;                         // at most 2^53, so exact; 2^53·2^971 overflows to ∞
            r = q >= -1022 ? r * Pow2((int)q) : r * Pow2(-1022) * Pow2((int)(q + 1022));
            return neg ? -r : r;
        }

        private static long BitLength(BigInteger m)
        {
            byte[] b = m.ToByteArray();
            int i = b.Length - 1;
            while (i > 0 && b[i] == 0) i--;
            long n = 8L * i;
            for (int t = b[i]; t != 0; t >>= 1) n++;
            return n;
        }

        private static double Pow2(int k) => BitConverter.Int64BitsToDouble((long)(k + 1023) << 52);

        private static void Require(IReadOnlyList<double> values)
        {
            if (values is null) throw new ArgumentNullException(nameof(values));
            if (values.Count == 0) throw new ArgumentException("At least one value is required.", nameof(values));
        }
    }
}
