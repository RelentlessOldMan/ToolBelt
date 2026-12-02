// ToolBelt drop-in — fully self-contained (BCL only).
using System;

namespace ToolBelt.Signal
{
    /// <summary>
    /// A peak-following envelope detector with separate attack and release time constants — the cheap, streaming
    /// alternative to the Hilbert envelope (which needs the whole record): it rises quickly toward a growing |x| and decays
    /// slowly when the signal falls, like an audio level meter or a compressor's detector. Each time constant is the time
    /// to cover 1 − 1/e (63%) of a step. Works sample by sample (<see cref="Next"/>) or over an array (<see cref="Process"/>).
    /// Not thread-safe.
    /// </summary>
    public sealed class EnvelopeFollower
    {
        // The weights of the new level (1 − a for the pole a), kept rather than a: once τ·fs passed about 2^53, a rounded to 1
        // and the envelope froze (τ·fs = 1e17 left it at 0 after a million samples).
        private readonly double _attack, _release;

        /// <param name="sampleRate">Samples per second.</param>
        /// <param name="attackSeconds">Rise time constant (0 = follow rises instantly).</param>
        /// <param name="releaseSeconds">Decay time constant (0 = follow falls instantly).</param>
        public EnvelopeFollower(double sampleRate, double attackSeconds, double releaseSeconds)
        {
            if (!(sampleRate > 0) || double.IsInfinity(sampleRate)) throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, "Sample rate must be positive.");
            if (!(attackSeconds >= 0) || double.IsInfinity(attackSeconds)) throw new ArgumentOutOfRangeException(nameof(attackSeconds), attackSeconds, "Must be non-negative and finite.");
            if (!(releaseSeconds >= 0) || double.IsInfinity(releaseSeconds)) throw new ArgumentOutOfRangeException(nameof(releaseSeconds), releaseSeconds, "Must be non-negative and finite.");
            _attack = Coefficient(attackSeconds, sampleRate);
            _release = Coefficient(releaseSeconds, sampleRate);
        }

        /// <summary>The current envelope value.</summary>
        public double Value { get; private set; }

        /// <summary>Feeds one sample and returns the updated envelope. The sample must be finite: one NaN or ∞ would stay in the state for good.</summary>
        public double Next(double sample)
        {
            if (double.IsNaN(sample) || double.IsInfinity(sample)) throw new ArgumentOutOfRangeException(nameof(sample), sample, "Samples must be finite.");
            double level = Math.Abs(sample);
            double g = level > Value ? _attack : _release;
            if (g == 1) Value = level;
            else
            {
                double step = level - Value;                             // can overflow only after Reset to a huge negative
                // The convex form can't overflow either (Value + (g·level − g·Value) did once g > 0.5: ∞ after Reset(−Max)).
                Value = double.IsInfinity(step) ? (1 - g) * Value + g * level : Value + g * step;
            }
            return Value;
        }

        /// <summary>Restarts from <paramref name="value"/>.</summary>
        public void Reset(double value = 0)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "The envelope must be finite.");
            Value = value;
        }

        /// <summary>The envelope of a whole array, starting from zero.</summary>
        public static double[] Process(double[] samples, double sampleRate, double attackSeconds, double releaseSeconds)
        {
            if (samples is null) throw new ArgumentNullException(nameof(samples));
            var f = new EnvelopeFollower(sampleRate, attackSeconds, releaseSeconds);
            var result = new double[samples.Length];
            // Checked here so the error names this method's argument and the bad element ("sample" named Next's).
            for (int i = 0; i < samples.Length; i++)
                if (double.IsNaN(samples[i]) || double.IsInfinity(samples[i]))
                    throw new ArgumentOutOfRangeException(nameof(samples), samples[i], $"samples[{i}] is {samples[i]}; samples must be finite.");
            for (int i = 0; i < samples.Length; i++) result[i] = f.Next(samples[i]);
            return result;
        }

        // 1 − a for the one-pole smoothing coefficient a = e^(−1/(τ·fs)), whose step response reaches 1 − 1/e after τ seconds;
        // −expm1(−x) where 1 − e^(−x) would cancel. Below 1 it is 2u/(1 + u) with u = tanh(x/2), which has no cancellation: the
        // series stopped at 1e-5, and just above it 1 − e^(−x) lost five digits (1.0000000000000001e-5 came out 2e-12 off).
        private static double Coefficient(double tau, double fs)
        {
            if (tau == 0) return 1;
            // τ·fs past double.MaxValue made x 0 and the envelope froze (τ = 1e300 at 1e10 Hz): x is then 1/τ/fs.
            double product = tau * fs;
            double x = double.IsInfinity(product) ? 1 / tau / fs : 1 / product;
            if (x >= 1) return 1 - Math.Exp(-x);
            // 1 − e^(−x) = x(1 − x/2 + …) rounds to x itself below 2^-60, and x/2 below 2^-1022 dropped x's last bit
            // (τ = 3.98e307 at 1 Hz gave 2.5126548745776643e-308 for 2.512654874577665e-308).
            if (x < 8.673617379884035E-19) return x;
            double u = Math.Tanh(x / 2);
            return 2 * u / (1 + u);
        }
    }
}
