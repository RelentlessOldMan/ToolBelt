// ToolBelt drop-in — fully self-contained (BCL only).
using System;

namespace ToolBelt.Control
{
    /// <summary>
    /// A scalar (one-dimensional) Kalman filter over a random-walk model, for smoothing a noisy live reading
    /// or fusing estimates. Each <see cref="Update"/> performs a predict step (inflating the error covariance
    /// by the process noise) then a measurement update. Unusually verifiable for a filter: the gain
    /// converges to a closed-form steady-state value. Not thread-safe.
    /// </summary>
    public sealed class KalmanFilter1D
    {
        private readonly double _processNoise;      // Q
        private readonly double _measurementNoise;  // R

        public KalmanFilter1D(double processNoise, double measurementNoise,
            double initialEstimate = 0, double initialErrorCovariance = 1)
        {
            if (!(processNoise >= 0) || double.IsInfinity(processNoise)) throw new ArgumentOutOfRangeException(nameof(processNoise), processNoise, "Process noise must be non-negative and finite.");
            if (!(measurementNoise > 0) || double.IsInfinity(measurementNoise)) throw new ArgumentOutOfRangeException(nameof(measurementNoise), measurementNoise, "Measurement noise must be positive and finite.");
            // Checked here so the exception names this constructor's parameters, not Reset's.
            if (double.IsNaN(initialEstimate) || double.IsInfinity(initialEstimate)) throw new ArgumentOutOfRangeException(nameof(initialEstimate), initialEstimate, "Initial estimate must be finite.");
            if (!(initialErrorCovariance >= 0) || double.IsInfinity(initialErrorCovariance)) throw new ArgumentOutOfRangeException(nameof(initialErrorCovariance), initialErrorCovariance, "Initial error covariance must be non-negative and finite.");
            _processNoise = processNoise;
            _measurementNoise = measurementNoise;
            Reset(initialEstimate, initialErrorCovariance);
        }

        /// <summary>The current best estimate of the state.</summary>
        public double Estimate { get; private set; }

        /// <summary>The current estimate error covariance (P).</summary>
        public double ErrorCovariance { get; private set; }

        /// <summary>The Kalman gain applied by the most recent <see cref="Update"/> (0 before the first one and after <see cref="Reset"/>).</summary>
        public double LastGain { get; private set; }

        /// <summary>Incorporates a new measurement and returns the updated estimate. A non-finite measurement is rejected
        /// (state untouched) rather than poisoning the estimate for good.</summary>
        public double Update(double measurement)
        {
            if (double.IsNaN(measurement) || double.IsInfinity(measurement)) throw new ArgumentOutOfRangeException(nameof(measurement), measurement, "Measurement must be finite.");
            // Predict: covariance grows by the process noise. P + Q past double.MaxValue (P 1.5e308, Q 1e308) is carried
            // halved, with R halved to match: it overflowed, and the gain came out exactly 1 where it is 0.75. The halves
            // are exact wherever they matter, and only the ratio of P + Q to R is used below.
            double predictedCovariance = ErrorCovariance + _processNoise, r = _measurementNoise;
            bool halved = double.IsInfinity(predictedCovariance);
            if (halved)
            {
                predictedCovariance = ErrorCovariance * 0.5 + _processNoise * 0.5;
                r = _measurementNoise * 0.5;
            }

            // Update: blend the prediction with the measurement by the Kalman gain.
            // Written so nothing overflows for finite inputs: P + Q, P + R and measurement − estimate each could, and an
            // infinite or NaN value then stayed in the state for good.
            double gain = predictedCovariance >= r
                ? 1 / (1 + r / predictedCovariance)
                : predictedCovariance / r / (1 + predictedCovariance / r);
            // 1 − K = R/(P + R), formed directly: 1 − gain rounded to 0 once R/P fell below about 1e-16, dropping the
            // prior (estimate 1e8 with P 1e16 and R 1 updated to 0 for a measurement of 0, not 1e-8).
            double keep = predictedCovariance >= r
                ? r / predictedCovariance / (1 + r / predictedCovariance)
                : 1 / (1 + predictedCovariance / r);
            // The weighted terms are formed as x·R/P (or x·P/R) in a safe order: the weight alone underflowed to 0 where
            // the term did not (estimate 1e150 kept with weight 1e-400 is 1e-250, not 0). Halved, R/2 is inexact only
            // when subnormal, and then the estimate is halved instead (inexact only where the term is 0 anyway).
            double kept = !halved ? MulDiv(Estimate, r, predictedCovariance)
                : _measurementNoise >= 4.4501477170144028e-308 ? MulDiv(Estimate, r, predictedCovariance)
                : MulDiv(Estimate * 0.5, _measurementNoise, predictedCovariance);
            double estimate = predictedCovariance >= r
                ? kept / (1 + r / predictedCovariance) + gain * measurement
                : keep * Estimate + MulDiv(measurement, predictedCovariance, r) / (1 + predictedCovariance / r);
            Estimate = Math.Max(Math.Min(Estimate, measurement), Math.Min(Math.Max(Estimate, measurement), estimate));
            // = (1 − K)·P = PR/(P + R), without 0·∞. For P < R it is formed from P: K·R lost P when P/R underflowed (P
            // 1e-30, R 1e300 came out 0, so a filter with no process noise ignored every later measurement). Halved, P + Q
            // is at least R, so only the first form is used, and it is in R's own units.
            ErrorCovariance = predictedCovariance >= r
                ? gain * _measurementNoise
                : predictedCovariance / (1 + predictedCovariance / r);
            LastGain = gain;
            return Estimate;
        }

        // a·b / c with the order chosen so no intermediate overflows or goes subnormal where the result is normal.
        private static double MulDiv(double a, double b, double c)
        {
            const double MinNormal = 2.2250738585072014e-308;
            double p = a * b;
            if (!double.IsInfinity(p) && (Math.Abs(p) >= MinNormal || a == 0 || b == 0)) return p / c;
            double q = b / c;
            if (!double.IsInfinity(q) && Math.Abs(q) >= MinNormal) return a * q;
            return a / c * b;
        }

        /// <summary>Restarts from <paramref name="estimate"/> with error covariance <paramref name="errorCovariance"/>.</summary>
        public void Reset(double estimate, double errorCovariance)
        {
            if (double.IsNaN(estimate) || double.IsInfinity(estimate)) throw new ArgumentOutOfRangeException(nameof(estimate), estimate, "Estimate must be finite.");
            if (!(errorCovariance >= 0) || double.IsInfinity(errorCovariance)) throw new ArgumentOutOfRangeException(nameof(errorCovariance), errorCovariance, "Error covariance must be non-negative and finite.");
            Estimate = estimate;
            ErrorCovariance = errorCovariance;
            LastGain = 0;                       // was the previous run's gain, as if an update had happened
        }
    }
}
