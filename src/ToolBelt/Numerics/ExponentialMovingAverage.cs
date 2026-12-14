// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Numerics;

namespace ToolBelt.Numerics
{
    /// <summary>
    /// An exponential moving average: each new sample is blended as
    /// <c>value = alpha·sample + (1 - alpha)·value</c>. A higher <c>alpha</c> tracks recent samples more
    /// closely; a lower one smooths more. The first sample seeds the average. Only finite samples are accepted
    /// (a NaN or infinity poisoned the average for good). Not thread-safe.
    /// </summary>
    public sealed class ExponentialMovingAverage
    {
        private readonly double _alpha;
        private double _value;

        /// <param name="alpha">Smoothing factor in (0, 1].</param>
        public ExponentialMovingAverage(double alpha)
        {
            if (double.IsNaN(alpha) || alpha <= 0 || alpha > 1)
                throw new ArgumentOutOfRangeException(nameof(alpha), alpha, "Alpha must be in (0, 1].");
            _alpha = alpha;
        }

        public double Alpha => _alpha;

        public long Count { get; private set; }

        public bool HasValue => Count > 0;

        /// <summary>The current average, or NaN before any sample is added.</summary>
        public double Value => Count > 0 ? _value : double.NaN;

        /// <summary>Adds a sample and returns the updated average.</summary>
        public double Add(double sample)
        {
            if (double.IsNaN(sample) || double.IsInfinity(sample))
                throw new ArgumentException("Only finite samples can be averaged.", nameof(sample));
            if (Count == 0 || _alpha == 1)
                _value = sample;
            else
            {
                // As a step toward the sample: α·s + (1 − α)·v drifted on constant input (0.1 at α = 0.3 became
                // 0.10000000000000002), where s − v is 0. The step, its product with α and the sum are each carried with
                // their rounding errors: rounded, a step that brings the average near 0 lost it (1 then −(1 − 2^-53) at
                // α = 0.5 gave 0, not 2^-54). Values past 2^995, where the error split could overflow (and a step from
                // 1e308 to −1e308 does), are worked at 2^-64, exactly.
                double scale = Math.Max(Math.Abs(sample), Math.Abs(_value)) > 3.3484643974570854E+299 ? 5.4210108624275222E-20 : 1;
                double v = _value * scale;
                var (d, dErr) = TwoSum(sample * scale, -v);
                var (p, pErr) = TwoProduct(_alpha, d);
                var (h, hErr) = TwoSum(v, p);
                var (sum, sumErr) = TwoSum(h, hErr + (pErr + _alpha * dErr));
                double next = sum / scale;
                // Below 2^-968 a product's error can fall below 2^-1074 and be lost, so a result there was an ulp off (about
                // 3 in 10 below the normal range, and still about 1 in 1,000 at 2^-1019, where the same digits at normal scale
                // were exact): where the result or a product is that small, the step is rounded once, exactly. So is a sum
                // that lands next to a midpoint, where the terms summed after rounding can tip it the wrong way (1 + 2^-52
                // then −1e-300 at α = 0.25 gave 0.7500000000000002, not 0.7500000000000001).
                const double Lossy = 4.0083367200179456E-292;   // 2^-968
                if (Math.Abs(next) < Lossy || (p != 0 && Math.Abs(p) < Lossy) || (dErr != 0 && Math.Abs(_alpha * dErr) < Lossy)
                    || NearTie(sum, sumErr, (Math.Abs(h) + 2 * Math.Abs(p) + Math.Abs(v)) * 7.8886090522101181E-31))
                    next = Exact(_alpha, sample, _value);
                // Never past the sample or behind the old average.
                _value = Math.Max(Math.Min(sample, _value), Math.Min(Math.Max(sample, _value), next));
            }
            Count++;
            return _value;
        }

        // v + α·(s − v) rounded once, to nearest with ties to even. Over 2^1074·2^shift it is an integer, num.
        private static double Exact(double alpha, double s, double v)
        {
            long ab = BitConverter.DoubleToInt64Bits(alpha);
            int ae = (int)((ab >> 52) & 0x7FF);
            long am = ab & 0xFFFFFFFFFFFFFL;
            if (ae == 0) ae = 1; else am |= 1L << 52;
            int shift = 1075 - ae;                                     // α = am·2^-shift, shift ≥ 52 as α ≤ 1
            BigInteger sq = Quanta(s), vq = Quanta(v);
            BigInteger num = (vq << shift) + am * (sq - vq);
            if (num.IsZero) return 0;
            BigInteger mag = BigInteger.Abs(num);
            // The result's ulp is 2^u: 53 bits below its leading one, but never below 2^-1074.
            byte[] bytes = mag.ToByteArray();
            int bits = (bytes.Length - 1) * 8;
            for (int top = bytes[bytes.Length - 1]; top != 0; top >>= 1) bits++;
            int u = Math.Max(bits - 53 - shift - 1074, -1074);
            int k = u + shift + 1074;                                  // bits of num below the ulp, ≥ shift ≥ 52
            BigInteger n = mag >> k, rem = mag - (n << k);
            int half = (2 * rem).CompareTo(BigInteger.One << k);
            if (half > 0 || (half == 0 && !n.IsEven)) n++;
            // n·2^u in [2^52, 2^53] (or below 2^52 at u = -1074): its exponent field is u + 1075, and n = 2^53 carries.
            double r = BitConverter.Int64BitsToDouble(((long)(u + 1075) << 52) + ((long)n - (1L << 52)));
            return num.Sign < 0 ? -r : r;
        }

        // x·2^1074, an integer for every double.
        private static BigInteger Quanta(double x)
        {
            long b = BitConverter.DoubleToInt64Bits(x);
            int e = (int)((b >> 52) & 0x7FF);
            long m = b & 0xFFFFFFFFFFFFFL;
            BigInteger q = e == 0 ? m : (BigInteger)(m | (1L << 52)) << (e - 1);
            return b < 0 ? -q : q;
        }

        // Whether x + e, a sum rounded to x with error e, may be on the other side of the midpoint beside x, given that x + e
        // is itself within slack of the exact step (its error terms are summed after rounding: about 2^-104 of |h| + 2|p|).
        // With e = 0 the nearer midpoint is the one toward 0, and the slack still counts: where the step cancels, it can
        // pass half an ulp of the result (α = 0.3, 173.0896033687003 then −403.87574119363404 was 32 ulps off), and a sum
        // of 0 may be a step that is not.
        private static bool NearTie(double x, double e, double slack)
        {
            if (double.IsNaN(x) || double.IsInfinity(x)) return false;
            if (x == 0) return slack > 0;
            double next = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(x) + (e != 0 && (e > 0) == (x > 0) ? 1 : -1));
            return !(Math.Abs(next - x) - 2 * Math.Abs(e) > 2 * slack);
        }

        private static (double Sum, double Error) TwoSum(double a, double b)
        {
            double s = a + b, bv = s - a;
            return (s, (a - (s - bv)) + (b - bv));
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
            double c = 134217729.0 * x; // 2^27 + 1
            double hi = c - (c - x);
            return (hi, x - hi);
        }

        public void Clear()
        {
            _value = 0;
            Count = 0;
        }
    }
}
