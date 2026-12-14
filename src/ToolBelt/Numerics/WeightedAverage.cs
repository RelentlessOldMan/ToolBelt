// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.Numerics;

namespace ToolBelt.Numerics
{
    /// <summary>
    /// Computes a weighted arithmetic mean: <c>sum(value·weight) / sum(weight)</c>. Weights must be
    /// non-negative, finite, and sum to a positive value, and align 1:1 with the values. A value with weight 0 is
    /// left out entirely (so it may be NaN or infinite). Weights and values of any finite magnitude are handled
    /// without overflow (1e308-sized weights, or values near <see cref="double.MaxValue"/>).
    /// </summary>
    public static class WeightedAverage
    {
        public static double Compute(IReadOnlyList<double> values, IReadOnlyList<double> weights)
        {
            if (values is null) throw new ArgumentNullException(nameof(values));
            if (weights is null) throw new ArgumentNullException(nameof(weights));
            if (values.Count != weights.Count)
                throw new ArgumentException("Values and weights must have the same length.", nameof(weights));
            if (values.Count == 0)
                throw new ArgumentException("At least one value is required.", nameof(values));

            double maxWeight = 0, maxValue = 0, r = double.NaN;
            bool allFinite = true;
            for (int i = 0; i < values.Count; i++)
            {
                double w = weights[i];
                if (!(w >= 0) || double.IsInfinity(w)) // ∞ weight gave ∞/∞ = NaN
                    throw new ArgumentException($"Weight at index {i} is invalid ({w.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}).", nameof(weights));
                if (w == 0) continue; // 0·∞ was NaN
                maxWeight = Math.Max(maxWeight, w);
                if (double.IsNaN(values[i]) || double.IsInfinity(values[i])) allFinite = false;
                else
                {
                    if (!(Math.Abs(values[i]) >= Math.Abs(r))) r = values[i]; // the value nearest 0
                    maxValue = Math.Max(maxValue, Math.Abs(values[i]));
                }
            }
            if (maxWeight == 0)
                throw new ArgumentException("Weights must sum to a positive value.", nameof(weights));

            // Weights are scaled by a power of two (exact) so the largest is in [0.5, 1): 1e308-sized weights no longer
            // overflow the weight sum, and no product exceeds its value. The mean is unchanged by a common weight scale.
            int weightShift = -1 - Exponent(maxWeight);
            if (allFinite)
            {
                // About the value nearest 0: r + Σ w(v − r) / Σ w is exact for equal values ({0.1, 0.1, 0.1} averaged to
                // 0.10000000000000002) and stays within the values' range; deviations that overflow fall through. About the
                // first value, a mean far below it cancelled ({1e308, 0} weighted {1e-300, 1e300} gave 0, not 1e-292).
                // The deviations, their products and both sums are carried with their rounding errors, and so is the
                // quotient: rounded, a mean small beside the values lost hundreds of ulps when r was added back
                // ([-97.75, 79.625, 122, 30.875, -97.375, 47.625, -24.5] weighted [2, 1, 3, 3, 3, 1, 4] gave
                // 0.014705882352942012 for 1/68).
                // Values below 1 are scaled up (exactly) so the largest is in [0.5, 1): near the bottom of the range the
                // products went subnormal and lost their rounding errors ({4.4447436475308053E-308, −9.9218603666966E-311}
                // weighted {1, 1e-300} was an ulp below the first value).
                int valueShift = maxValue != 0 && maxValue < 1 ? -1 - Exponent(maxValue) : 0;
                double rs = ScaleB(r, valueShift);
                double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
                double dev = 0, devErr = 0, total = 0, totalErr = 0, magnitude = 0;
                for (int i = 0; i < values.Count; i++)
                {
                    if (weights[i] == 0) continue;
                    double v = values[i];
                    if (v < lo) lo = v;
                    if (v > hi) hi = v;
                    var (d, dErr) = TwoSum(ScaleB(v, valueShift), -rs);
                    var (p, pErr) = ProductWithError(d, weights[i], weightShift);
                    Accumulate(ref dev, ref devErr, p);
                    magnitude += Math.Abs(p);
                    devErr += pErr + Product(dErr, weights[i], weightShift);
                    Accumulate(ref total, ref totalErr, ScaleB(weights[i], weightShift));
                }
                double qHi = dev / total, qLo = 0;
                // Also when the deviations' sum cancels to 0: their rounding errors are then the whole of it, and skipping
                // the correction returned the value nearest 0 ({1e308, 1e308, −7e307, −1.3e308, 1} gave 1, not −2e291).
                if (!double.IsNaN(qHi) && !double.IsInfinity(qHi))
                {
                    // A quotient near the top of the range is corrected at 2^-64 (exact), where the split cannot overflow:
                    // skipping the correction there dropped devErr and totalErr too ({6.72e307, -8.86e307} weighted
                    // {1, 1.0000000000000016} was 13 ulps off, and right once scaled down).
                    int s = Math.Abs(qHi) < 1e290 ? 0 : -64;
                    double qs = ScaleB(qHi, s);
                    var (qt, qtErr) = TwoProduct(qs, total);
                    qLo = ScaleB((((ScaleB(dev, s) - qt) - qtErr) + ScaleB(devErr, s) - qs * totalErr) / total, -s);
                }
                var (m, mErr) = TwoSum(rs, qHi);
                var (scaled, scaledErr) = TwoSum(m, mErr + qLo);
                double mean = ScaleB(scaled, -valueShift);
                // A product or weight that went subnormal lost at most 2^-1074 each (scaled), which only shows in a mean
                // near the subnormal range: such a mean (2 ulps off) is worked exactly, as are deviations that overflow (the
                // plain sum carried no rounding errors: [-1.14e308, 1.59e308] with tiny weights was 5 ulps off).
                // So is a mean whose deviations cancel to within 2^-48·n of Σ|w(v − r)|, or whose Σ overflows: their
                // rounding errors, summed plainly, can then be most of it. The quotient of the rounded sum gave {−3e16,
                // 3e16, −1} weighted {1, 1, 3e-16} −2.2e-16, not −1.5e-16, and near-cancelling pairs beside a far smaller
                // value were up to 1.8 ulps off ({9.74e66, 8.62e66, −9.74e66, −8.62e66, −3.84e36}).
                // And so is a mean next to a midpoint, where the error terms summed after rounding can tip it the wrong way
                // ({-88.41, -1.8972347602539596E+183} weighted {1, 9} was an ulp off).
                if (!double.IsNaN(mean) && !double.IsInfinity(mean) && Math.Abs(mean) >= 1e-290
                    && Math.Abs(scaled) * total >= values.Count * 3.5527136788005009E-15 * magnitude
                    && !NearTie(scaled, scaledErr, (values.Count * magnitude / total + Math.Abs(scaled)) * 7.8886090522101181E-31))
                    return Math.Max(lo, Math.Min(hi, mean));
                return ExactMean(values, weights);
            }
            double average = Sum(values, weights, weightShift, 0);
            // Values near double.MaxValue can still overflow the sum (1e308 + 1e308): retry with values scaled by 2⁻³².
            if (double.IsInfinity(average) && allFinite)
                average = Sum(values, weights, weightShift, -32) * 4294967296.0;
            return average;
        }

        // Σ v·w / Σ w over the nonzero weights, exactly, rounded once. The quotient is kept to 66 bits or more with a sticky
        // bit for any remainder, so rounding it to 53 bits rounds the exact mean.
        private static double ExactMean(IReadOnlyList<double> values, IReadOnlyList<double> weights)
        {
            int minV = int.MaxValue, minW = int.MaxValue;
            for (int i = 0; i < values.Count; i++)
            {
                if (weights[i] == 0) continue;
                SplitBits(weights[i], out _, out int ew);
                minW = Math.Min(minW, ew);
                SplitBits(values[i], out long mv, out int ev);
                if (mv != 0) minV = Math.Min(minV, ev);
            }
            if (minV == int.MaxValue)
            {
                // Every weighted value is a zero: −0 when all are −0, as Σ v·w / Σ w gives (and Means.Arithmetic); +0 was
                // returned for {−0} weighted {1}.
                for (int i = 0; i < values.Count; i++)
                    if (weights[i] != 0 && BitConverter.DoubleToInt64Bits(values[i]) >= 0) return 0;
                return -0.0;
            }
            BigInteger num = BigInteger.Zero, den = BigInteger.Zero;
            for (int i = 0; i < values.Count; i++)
            {
                if (weights[i] == 0) continue;
                SplitBits(weights[i], out long mw, out int ew);
                SplitBits(values[i], out long mv, out int ev);
                BigInteger w = (BigInteger)mw << (ew - minW);
                den += w;
                if (mv != 0) num += mv * w << (ev - minV);
            }
            if (num.IsZero) return 0;
            int k = (int)Math.Max(0, 66 - BitLength(BigInteger.Abs(num)) + BitLength(den));
            BigInteger q = BigInteger.DivRem(num << k, den, out BigInteger rem);
            q = (q << 1) + (rem.IsZero ? 0 : rem.Sign);
            return RoundToDouble(q, (long)minV - k - 1);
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

        private static double Sum(IReadOnlyList<double> values, IReadOnlyList<double> weights, int weightShift, int valueShift)
        {
            double weightedSum = 0, totalWeight = 0;
            for (int i = 0; i < values.Count; i++)
            {
                if (weights[i] == 0) continue;
                weightedSum += Product(values[i], weights[i], weightShift + valueShift);
                totalWeight += ScaleB(weights[i], weightShift);
            }
            return weightedSum / totalWeight;
        }

        // a·w·2^k for a weight w > 0: scaling w alone first flushed a weight far below the largest to 0, losing a product
        // with a huge value that can still dominate the sum (1e-300 × 1e308).
        private static double Product(double a, double w, int k)
        {
            if (a == 0 || double.IsNaN(a) || double.IsInfinity(a)) return a * w;
            int ea = Exponent(Math.Abs(a)), ew = Exponent(w);
            return ScaleB(ScaleB(a, -ea) * ScaleB(w, -ew), ea + ew + k);
        }

        // a·w·2^k and its rounding error: the mantissas' product is split exactly, and both are scaled by the same power.
        private static (double Product, double Error) ProductWithError(double a, double w, int k)
        {
            if (a == 0 || double.IsNaN(a) || double.IsInfinity(a)) return (a * w, 0);
            int ea = Exponent(Math.Abs(a)), ew = Exponent(w);
            var (p, err) = TwoProduct(ScaleB(a, -ea), ScaleB(w, -ew));
            return (ScaleB(p, ea + ew + k), ScaleB(err, ea + ew + k));
        }

        // Whether x + e, a sum rounded to x with error e, may be on the other side of the midpoint beside x, given that x + e
        // is itself within slack of the exact mean (2^-100 of Σ|w(v − r)|·n / Σw and of the mean bounds it with room).
        private static bool NearTie(double x, double e, double slack)
        {
            if (e == 0 || x == 0 || double.IsNaN(x) || double.IsInfinity(x)) return false;
            double next = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(x) + ((e > 0) == (x > 0) ? 1 : -1));
            return !(Math.Abs(next - x) - 2 * Math.Abs(e) > 2 * slack);
        }

        private static (double Sum, double Error) TwoSum(double a, double b)
        {
            double s = a + b, bv = s - a;
            return (s, (a - (s - bv)) + (b - bv));
        }

        // s += x, with the rounding error added to err (Neumaier).
        private static void Accumulate(ref double s, ref double err, double x)
        {
            double t = s + x;
            err += Math.Abs(s) >= Math.Abs(x) ? (s - t) + x : (x - t) + s;
            s = t;
        }

        // x·y and its exact error (Dekker, Veltkamp's split), for |x|, |y| below about 2^995.
        private static (double Product, double Error) TwoProduct(double x, double y)
        {
            double p = x * y;
            var (xh, xl) = Split(x);
            var (yh, yl) = Split(y);
            return (p, ((xh * yh - p) + xh * yl + xl * yh) + xl * yl);
        }

        private static (double Hi, double Lo) Split(double x)
        {
            double c = 134217729.0 * x;                                   // 2^27 + 1
            double hi = c - (c - x);
            return (hi, x - hi);
        }

        // floor(log2 x) for a positive finite x, subnormals included.
        private static int Exponent(double x)
        {
            int e = (int)((BitConverter.DoubleToInt64Bits(x) >> 52) & 0x7FF);
            return e == 0 ? Exponent(x * 18446744073709551616.0) - 64 : e - 1023;
        }

        // x·2^k without overflowing the factor itself (2^k alone is out of range for |k| > 1023), rounded once. Steps of
        // 2^±1022 are exact while the result is normal; one that went subnormal and was scaled again rounded twice, so a
        // result below the normal range is reached from 2^-1022 in a single multiplication.
        private static double ScaleB(double x, int k)
        {
            if (x == 0 || double.IsNaN(x) || double.IsInfinity(x)) return x;
            long kk = k;
            if (Math.Abs(x) < 2.2250738585072014E-308) { x *= 18446744073709551616.0; kk -= 64; } // subnormal: made normal, exactly
            int e = Exponent(Math.Abs(x));
            long target = e + kk; // the result's exponent
            if (target > 1023) return x > 0 ? double.PositiveInfinity : double.NegativeInfinity;
            if (target >= -1022) return ScaleSteps(x, kk);
            x = ScaleSteps(x, -1022 - e); // exactly ±[1, 2)·2^-1022
            long rest = target + 1022;
            return rest < -1022 ? x * 0.0 : x * Pow2((int)rest);
        }

        // Exact: x and x·2^k are normal, and so is every step between them.
        private static double ScaleSteps(double x, long k)
        {
            while (k > 1023) { x *= Pow2(1023); k -= 1023; }
            while (k < -1022) { x *= Pow2(-1022); k += 1022; }
            return x * Pow2((int)k);
        }

        private static double Pow2(int k) => BitConverter.Int64BitsToDouble((long)(k + 1023) << 52);
    }
}
