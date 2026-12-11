// ToolBelt drop-in — fully self-contained (BCL only).
using System;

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
                double next = (h + (hErr + (pErr + _alpha * dErr))) / scale;
                // Never past the sample or behind the old average.
                _value = Math.Max(Math.Min(sample, _value), Math.Min(Math.Max(sample, _value), next));
            }
            Count++;
            return _value;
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
