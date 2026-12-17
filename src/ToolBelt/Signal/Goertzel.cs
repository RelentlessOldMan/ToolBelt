// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;

namespace ToolBelt.Signal
{
    /// <summary>
    /// The Goertzel algorithm: magnitude and phase of a single frequency, far cheaper than a full transform
    /// when only one or a few bins are wanted. The right tool for tracking one known carrier in a live feed.
    /// </summary>
    public static class Goertzel
    {
        /// <summary>
        /// Estimates the complex response at <paramref name="targetFrequency"/> (Hz). For a pure cosine of
        /// amplitude A at a frequency landing on an exact DFT bin, the returned magnitude is A·N/2 (A·N at DC
        /// and Nyquist). The phase is referenced to the end of the analysis window (a linear offset versus an
        /// n=0 reference), so use phase <i>differences</i> between signals rather than the absolute value.
        /// The recursion's rounding error grows with N and as the frequency nears 0 or Nyquist (about 1e-6
        /// relative at bin 1 of 2²⁰ samples); use the FFT for very long, low-frequency records. A frequency at or above the
        /// sample rate is the same tone as its alias <c>targetFrequency % sampleRate</c> at these samples, and is measured as that.
        /// </summary>
        public static (double Magnitude, double Phase) Estimate(
            IReadOnlyList<double> samples, double targetFrequency, double sampleRate)
        {
            if (samples is null) throw new ArgumentNullException(nameof(samples));
            if (samples.Count == 0) throw new ArgumentException("At least one sample is required.", nameof(samples));
            if (!(sampleRate > 0) || double.IsInfinity(sampleRate)) throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, "Sample rate must be positive and finite.");

            if (double.IsNaN(targetFrequency) || double.IsInfinity(targetFrequency))
                throw new ArgumentOutOfRangeException(nameof(targetFrequency), targetFrequency, "Target frequency must be finite.");
            // The frequency is an alias of f mod fs (exact), the same tone at these samples. Reduced only once 2π·f/fs overflowed,
            // a large finite ratio kept an omega whose rounding error passed 2π: 1e17 Hz at 1 Hz, a multiple of the rate, gave
            // 1.14 for the 8 of DC, and 1e300 Hz the same.
            if (Math.Abs(targetFrequency) >= sampleRate) targetFrequency %= sampleRate;
            double omega = 2.0 * Math.PI * (targetFrequency / sampleRate);
            double cosine = Math.Cos(omega);
            double coeff = 2.0 * cosine;

            // The state grows to about N²·A near DC and Nyquist, so large samples overflowed (1000 of 1e303 at 0 Hz gave NaN
            // for 1e306): they are scaled to a peak of at most 1 by a power of two, which is exact, and the magnitude is
            // scaled back. A non-finite peak is left unscaled.
            double peak = 0;
            for (int n = 0; n < samples.Count; n++) peak = Math.Max(peak, Math.Abs(samples[n]));
            int exponent = Exponent(peak);
            double downHalf = Math.Pow(2, -(exponent / 2)), downRest = Math.Pow(2, -(exponent - exponent / 2));
            // Scaled up, a subnormal sample is its mantissa times 2^(-1074 - exponent), the same value: times the powers of
            // two each was a microcode assist, and a subnormal signal took 4.7 times as long as one near 1e-300 (round 373).
            double unit = exponent < 0 ? Math.Pow(2, -1074 - exponent) : 0;

            double s0, s1 = 0, s2 = 0;
            for (int n = 0; n < samples.Count; n++)
            {
                double x = samples[n];
                x = unit != 0 && Math.Abs(x) < 2.2250738585072014E-308 ? Mantissa(x) * unit : x * downHalf * downRest;   // 2^-1022
                s0 = x + coeff * s1 - s2;
                s2 = s1;
                s1 = s0;
            }

            double real = s1 - s2 * cosine;
            double imag = s2 * Math.Sin(omega);
            double magnitude = Math.Sqrt(real * real + imag * imag);
            if (double.IsInfinity(magnitude) || (magnitude < 1e-150 && (real != 0 || imag != 0))) magnitude = Hypot(real, imag);
            magnitude = magnitude * Math.Pow(2, exponent / 2) * Math.Pow(2, exponent - exponent / 2);
            return (magnitude, Math.Atan2(imag, real));
        }

        // The power of two that brings a peak to at most 1 (or, below 2^-500, up near 1, where subnormals lose bits); 0 for a
        // peak that is 0, in range, or not finite.
        private static int Exponent(double peak)
            => !double.IsInfinity(peak) && !double.IsNaN(peak) && (peak > 1 || (peak > 0 && peak < 3.054936363499605e-151))
                ? (int)Math.Ceiling(Math.Log(peak, 2)) : 0;

        // A subnormal x as its signed mantissa, x·2^1074 (−0 gives +0: a zero's sign reaches the state only when every
        // sample is zero, and then nothing is scaled).
        private static double Mantissa(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x), mantissa = bits & 0xFFFFFFFFFFFFFL;
            return bits < 0 ? -mantissa : mantissa;
        }

        // √(a² + b²) without squaring the larger: four samples of 1e200 gave a magnitude of ∞, four of 1e-170 one of 0.
        private static double Hypot(double a, double b)
        {
            a = Math.Abs(a); b = Math.Abs(b);
            double big = Math.Max(a, b), small = Math.Min(a, b);
            if (big == 0 || double.IsInfinity(big) || double.IsNaN(big)) return big + small;
            double r = small / big;
            return big * Math.Sqrt(1 + r * r);
        }
    }
}
