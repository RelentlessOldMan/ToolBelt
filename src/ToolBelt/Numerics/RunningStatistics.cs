// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.Numerics;

namespace ToolBelt.Numerics
{
    /// <summary>
    /// Computes running summary statistics in a single pass using Welford's algorithm on the offsets from the first
    /// sample, which is numerically stable (no catastrophic cancellation from the naive sum-of-squares approach, and a
    /// spread far below the mean is kept: 1e16, 1e16 + 2, 1e16 + 4 has the population variance 8/3) and needs only O(1)
    /// memory. Tracks count, mean, variance, standard deviation, min, max, and sum.
    /// Statistics that are undefined for the current count return <see cref="double.NaN"/>. Only finite samples
    /// are accepted: one NaN or infinity used to turn the mean and variance into NaN for good. The mean is exact, rounded
    /// once, so it stays finite for any finite samples and keeps what cancelling samples leave (1e308, 61, −1e308 has the
    /// mean 61 / 3). The sum of squared deviations is kept as a mantissa and a power of two, so it neither
    /// underflows (1e-200 and 2e-200 had a deviation of 0) nor overflows: only a variance beyond the double range
    /// saturates (to +∞ for 1e400, whose standard deviation 1e200 is still returned).
    /// </summary>
    public sealed class RunningStatistics
    {
        private long _count;
        // Welford runs on the offsets from the first sample: stepped on the samples themselves, a spread below the running
        // mean's rounding error was lost or doubled (1 + 2^-52 then 1 had the variance 0, the other order 2^-105 for the
        // exact 2^-106, and 1e16, 1e16 + 2, 1e16 + 4 had 4 for 8/3). An offset rounds only as much as the spread itself.
        private double _first;
        private double _mean;  // the offsets' running mean: scaled by 2^64 while _meanScaled, halved while _halved
        private bool _meanScaled = true;
        private bool _halved;  // set for good once an offset or a step overflowed (the samples span more than the range)
        private double _m2;   // sum of squared deviations from the running mean, as _m2 · 2^_m2Exp
        private int _m2Exp;
        // m2's rounding error, at the same scale, carried so the products' and sums' rounding does not build up.
        private double _m2Lo;
        // While every sample is below 2^-400, Σq and Σq² of the samples in quanta (q = x·2^1074), exactly. Only then can
        // the variance be below 2^-1021 and not 0: once a sample is at or above 2^-400, two samples that differ do so by
        // at least 2^-452, and the variance is at least 2^-968 for any count. There Welford's m2 is not exact even with its
        // error carried, as the offsets and the running mean round ({-1.383816549267035E-309, 4.052869743504693E-308,
        // -2.893222493636343E-309} had a population deviation an ulp off), so the subnormal results are worked from these.
        private bool _tiny = true;
        private BigInteger _q1, _q2;
        private const double TinyBelow = 3.8725919148493183E-121; // 2^-400
        private double _min = double.PositiveInfinity;
        private double _max = double.NegativeInfinity;
        // The exact sum, as non-overlapping partials (Shewchuk) in two tiers: values of at least 2⁻⁹⁵⁸ scaled by 2⁻⁶⁴
        // (exact, and no count can overflow them) and smaller values unscaled, where 2⁻⁶⁴ would round them. A double-double
        // copy read only after the plain sum overflowed still lost small values: 1.7e308, 3e307, 61, −1.7e308, −3e307
        // summed to 0, and so did 1e308, 61, −1e308, which never overflowed.
        private double[] _big = new double[4], _small = new double[4];
        private int _nBig, _nSmall;
        private const double BigFrom = 4.1045368012983762e-289; // 2⁻⁹⁵⁸: scaled by 2⁻⁶⁴ it is still normal

        /// <summary>Adds one sample.</summary>
        public void Push(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                throw new ArgumentException("Only finite values can be added to running statistics.", nameof(value));
            _count++;
            if (_count == 1) _first = value;
            if (_tiny)
            {
                if (Math.Abs(value) < TinyBelow) { BigInteger q = Quanta(value); _q1 += q; _q2 += q * q; }
                else { _tiny = false; _q1 = _q2 = BigInteger.Zero; }
            }
            // Small samples are stepped scaled by 2^64: a mean rounded to the subnormal grid (0 and 15·2^-1074 have the mean
            // 7.5·2^-1074, which rounded to 8) put a whole quantum's error into the deviations, and the standard deviation
            // 5e-323 came out for 5.4e-323. The scale is dropped, rounding the mean once, at the first larger sample.
            if (_meanScaled && Math.Abs(value) >= BigFrom) { _mean = ScaleB(_mean, -64); _meanScaled = false; }
            if (_meanScaled)
            {
                // Both scalings are exact and far from overflow, so the offset rounds once, in the normal range.
                double scaled = value * 18446744073709551616.0 - _first * 18446744073709551616.0;
                double delta = scaled - _mean;
                _mean += delta / _count;
                AddSquare(delta, scaled - _mean, -128);
            }
            else
            {
                double offset = value - _first, delta = offset - _mean;
                if (!_halved && (double.IsInfinity(offset) || double.IsInfinity(delta)))
                {
                    // The samples span more than the double range (e.g. 1e308 then -1e308): from here on the offsets
                    // are halved, which cannot overflow (their range is at most the double range), and the halving is
                    // counted in the exponent.
                    _halved = true;
                    _mean *= 0.5;
                }
                if (_halved)
                {
                    offset = 0.5 * value - 0.5 * _first;
                    delta = offset - _mean;
                    _mean += delta / _count;
                    AddSquare(delta, offset - _mean, 2);
                }
                else
                {
                    _mean += delta / _count;
                    AddSquare(delta, offset - _mean, 0);
                }
            }

            // −0 below +0, as Math.Min and Math.Max order them: 0 then −0 had the minimum +0, −0 then 0 the maximum −0.
            if (value < _min || (value == 0 && _min == 0 && BitConverter.DoubleToInt64Bits(value) < 0)) _min = value;
            if (value > _max || (value == 0 && _max == 0 && BitConverter.DoubleToInt64Bits(value) >= 0)) _max = value;
            if (Math.Abs(value) >= BigFrom) Accumulate(ref _big, ref _nBig, value * (1.0 / 18446744073709551616.0));
            else Accumulate(ref _small, ref _nSmall, value);
        }

        /// <summary>Adds a batch of samples.</summary>
        public void PushRange(IEnumerable<double> values)
        {
            if (values is null) throw new ArgumentNullException(nameof(values));
            foreach (double v in values)
                Push(v);
        }

        public long Count => _count;

        /// <summary>
        /// The sum of the samples, exact and rounded once: 1e308, 61, −1e308 sums to 61, and 1e308 + 1e308 − 1e308 to
        /// 1e308. A sum truly beyond the double range is ±∞.
        /// </summary>
        // The mean was the old fallback, but its rounding error (ε·max|x|) swamped a small sum left after huge values
        // cancelled: 1.7e308, 3e307, −1.7e308, −3e307, 61 summed to −6.5e292.
        public double Sum
            => _nSmall == 0 ? Total(_big, _nBig) * 18446744073709551616.0 // exact: the scaled total is a multiple of 2⁻¹⁰⁷⁴
             : _nBig == 0 ? Total(_small, _nSmall)
             : ExactSum(_big, _nBig, 64, _small, _nSmall);

        // The running mean is only Welford's: it lost what cancelling samples left (1e308, 61, −1e308 had the mean 0), so it
        // steps the deviations and the mean is the exact sum over the count, rounded once.
        public double Mean => _count > 0 ? ExactMean() : double.NaN;

        // With 128 guard bits and a sticky bit the quotient rounds as the exact ratio does (the count is below 2^63).
        private double ExactMean()
        {
            BigInteger sum = ExactTotal(_big, _nBig, 64, _small, _nSmall, out int min);
            if (sum.IsZero) return Sum;   // ±0 as the sum is: −0 alone had the mean +0 and the sum −0
            bool neg = sum.Sign < 0;
            BigInteger q = BigInteger.DivRem(BigInteger.Abs(sum) << 128, _count, out BigInteger rem);
            q = (q << 1) + (rem.IsZero ? 0 : 1);
            return RoundToDouble(neg ? -q : q, (long)min - 129);
        }

        public double Min => _count > 0 ? _min : double.NaN;

        public double Max => _count > 0 ? _max : double.NaN;

        /// <summary>Population variance (divides by N). NaN when empty.</summary>
        public double PopulationVariance => _count > 0 ? Variance(_count) : double.NaN;

        /// <summary>Sample variance (divides by N-1, Bessel's correction). NaN with fewer than two samples.</summary>
        public double SampleVariance => _count > 1 ? Variance(_count - 1) : double.NaN;

        public double PopulationStandardDeviation => _count > 0 ? Root(_count) : double.NaN;

        public double SampleStandardDeviation => _count > 1 ? Root(_count - 1) : double.NaN;

        // m2 / divisor. In the subnormal range the division and then the scale rounded twice (2d²/3 for −d, 0, d with
        // d = 1.3922289437057274e-154 came out an ulp low), so below 2^-1021 it is rounded once, in quanta of 2^-1074,
        // from the exact sums.
        private double Variance(long divisor)
        {
            double r = ScaleB(_m2 / divisor, _m2Exp);
            if (!_tiny || r >= 4.450147717014403E-308) return r;
            // Σ(x − mean)² = (n·Σq² − (Σq)²) / n · 2^-2148, over the divisor and in quanta of 2^-1074.
            BigInteger num = _count * _q2 - _q1 * _q1, den = ((BigInteger)_count * divisor) << 1074;
            BigInteger n = BigInteger.DivRem(num, den, out BigInteger rem);
            int half = (2 * rem).CompareTo(den);
            if (half > 0 || (half == 0 && !n.IsEven)) n++;
            return BitConverter.Int64BitsToDouble((long)n);
        }

        // √(m2 / divisor) with the exponent halved separately, so a deviation of 1e200 (variance 1e400) stays finite.
        private double Root(long divisor)
        {
            double v = _m2 / divisor;
            int e = _m2Exp;
            if ((e & 1) != 0) { v *= 2; e--; }
            double r = ScaleB(Math.Sqrt(v), e / 2);
            if (!_tiny || r >= 4.450147717014403E-308) return r;
            // In the subnormal range the root and then the scale rounded twice. Exactly, in quanta of 2^-1074: the nearest
            // integer to √((n·Σq² − (Σq)²) / (n·divisor)).
            BigInteger num = _count * _q2 - _q1 * _q1, den = (BigInteger)_count * divisor;
            BigInteger y = num / den, n = new BigInteger(Math.Sqrt((double)y));
            while (n * n > y) n--;
            while ((n + 1) * (n + 1) <= y) n++;
            // Rounds up when √(num/den) ≥ n + ½, that is 4·num ≥ (2n + 1)²·den (equal: ties to even).
            BigInteger lhs = 4 * num, rhs = (2 * n + 1) * (2 * n + 1) * den;
            if (lhs > rhs || (lhs == rhs && !n.IsEven)) n++;
            return BitConverter.Int64BitsToDouble((long)n);
        }

        // Adds d1·d2·2^extra to the sum of squares, keeping both as a mantissa in [1, 2) and an exponent.
        private void AddSquare(double d1, double d2, int extra)
        {
            if (d1 == 0 || d2 == 0) return;
            int e1 = Exponent(Math.Abs(d1)), e2 = Exponent(Math.Abs(d2));
            var (t, tErr) = TwoProduct(ScaleB(d1, -e1), ScaleB(d2, -e2));
            int te = e1 + e2 + extra;
            double sum, sumErr;
            if (_m2 == 0 && _m2Lo == 0) { sum = t; sumErr = tErr; _m2Exp = te; }
            else if (te > _m2Exp)
            {
                int k = _m2Exp - te;
                (sum, sumErr) = TwoSum(ScaleB(_m2, k), t);
                sumErr += ScaleB(_m2Lo, k) + tErr;
                _m2Exp = te;
            }
            else
            {
                int k = te - _m2Exp;
                (sum, sumErr) = TwoSum(_m2, ScaleB(t, k));
                sumErr += _m2Lo + ScaleB(tErr, k);
            }
            (_m2, _m2Lo) = TwoSum(sum, sumErr);
            if (_m2 == 0) { _m2Lo = 0; _m2Exp = 0; return; }
            int e = Exponent(Math.Abs(_m2));
            _m2 = ScaleB(_m2, -e);
            _m2Lo = ScaleB(_m2Lo, -e);
            _m2Exp += e;
        }

        private static (double Sum, double Error) TwoSum(double a, double b)
        {
            double s = a + b, bb = s - a;
            return (s, (a - (s - bb)) + (b - bb));
        }

        private static (double Product, double Error) TwoProduct(double x, double y)
        {
            double p = x * y;
            var (xh, xl) = Halves(x);
            var (yh, yl) = Halves(y);
            return (p, ((xh * yh - p) + xh * yl + xl * yh) + xl * yl);
        }

        private static (double Hi, double Lo) Halves(double x)
        {
            double c = 134217729.0 * x; // 2^27 + 1
            double hi = c - (c - x);
            return (hi, x - hi);
        }

        // x·2^1074, an integer for every double.
        private static BigInteger Quanta(double x)
        {
            Split(x, out long m, out int e);
            return (BigInteger)m << (e + 1074);
        }

        // floor(log2 x) for a positive finite x, subnormals included.
        private static int Exponent(double x)
        {
            int e = (int)((BitConverter.DoubleToInt64Bits(x) >> 52) & 0x7FF);
            return e == 0 ? Exponent(x * 18446744073709551616.0) - 64 : e - 1023;
        }

        // x·2^k without overflowing the factor itself (2^k alone is out of range for |k| > 1023).
        // x·2^k rounded once, as ZScore and WeightedAverage do: stepping by 2^-1022 rounded a result in the subnormal range
        // twice (once on the step that first went subnormal, again on the last), off by an ulp for a tiny variance.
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

        // Adds v to the exact sum held as non-overlapping partials, smallest first (Shewchuk; Python's math.fsum).
        private static void Accumulate(ref double[] partials, ref int count, double v)
        {
            int k = 0;
            for (int i = 0; i < count; i++)
            {
                double y = partials[i];
                if (Math.Abs(v) < Math.Abs(y)) { double s = v; v = y; y = s; }
                double hi = v + y;
                double lo = y - (hi - v);
                if (lo != 0) partials[k++] = lo;
                v = hi;
            }
            if (k == partials.Length) Array.Resize(ref partials, 2 * k);
            partials[k++] = v;
            count = k;
        }

        // The partials' sum rounded once (math.fsum's last step, with its half-way correction).
        private static double Total(double[] partials, int count)
        {
            int n = count;
            if (n == 0) return 0;
            double hi = partials[--n], lo = 0;
            while (n > 0)
            {
                double x = hi, y = partials[--n];
                hi = x + y;
                lo = y - (hi - x);
                if (lo != 0) break;
            }
            if (n > 0 && ((lo < 0 && partials[n - 1] < 0) || (lo > 0 && partials[n - 1] > 0)))
            {
                double y = lo * 2, x = hi + y;
                if (y == x - hi) hi = x;
            }
            return hi;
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

        // x = mantissa·2^exponent exactly.
        private static void Split(double x, out long mantissa, out int exponent)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int be = (int)((bits >> 52) & 0x7FF);
            long m = bits & 0xFFFFFFFFFFFFFL;
            if (be == 0) be = 1; else m |= 1L << 52;
            exponent = be - 1075;
            mantissa = bits < 0 ? -m : m;
        }

        // The exact sum of a·2^shiftA (each partial) and b, rounded once.
        private static double ExactSum(double[] a, int na, int shiftA, double[] b, int nb)
        {
            BigInteger sum = ExactTotal(a, na, shiftA, b, nb, out int min);
            return sum.IsZero ? 0 : RoundToDouble(sum, min);
        }

        // The exact sum of a·2^shiftA (each partial) and b, as sum·2^min.
        private static BigInteger ExactTotal(double[] a, int na, int shiftA, double[] b, int nb, out int min)
        {
            var mant = new long[na + nb];
            var exp = new int[na + nb];
            min = int.MaxValue;
            for (int i = 0; i < na + nb; i++)
            {
                Split(i < na ? a[i] : b[i - na], out mant[i], out exp[i]);
                if (i < na) exp[i] += shiftA;
                if (mant[i] != 0) min = Math.Min(min, exp[i]);
            }
            if (min == int.MaxValue) { min = 0; return BigInteger.Zero; }
            BigInteger sum = BigInteger.Zero;
            for (int i = 0; i < mant.Length; i++)
                if (mant[i] != 0) sum += (BigInteger)mant[i] << (exp[i] - min);
            return sum;
        }

        public void Clear()
        {
            _count = 0;
            _first = 0;
            _mean = 0;
            _meanScaled = true;
            _halved = false;
            _m2 = 0;
            _m2Lo = 0;
            _m2Exp = 0;
            _tiny = true;
            _q1 = _q2 = BigInteger.Zero;
            _min = double.PositiveInfinity;
            _max = double.NegativeInfinity;
            _nBig = _nSmall = 0;
        }
    }
}
