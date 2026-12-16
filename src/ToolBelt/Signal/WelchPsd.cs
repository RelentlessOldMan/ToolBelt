// ToolBelt drop-in — self-contained; depends on ToolBelt.Signal.Fft, Window, FrequencyGrid.
using System;

namespace ToolBelt.Signal
{
    /// <summary>
    /// Welch's method for power spectral density: average the windowed periodograms of overlapping
    /// segments. Trades frequency resolution for a lower-variance estimate — the standard way to see the
    /// spectrum of a noisy signal without a single noisy periodogram fooling you.
    /// </summary>
    public static class WelchPsd
    {
        /// <summary>
        /// One-sided PSD (units of power per Hz) and its frequency axis. The signal is split into segments
        /// of <paramref name="segmentLength"/> samples overlapping by <paramref name="overlap"/> (0–1; rounded down to whole
        /// samples: n − step is the largest k with k / n ≤ overlap),
        /// each tapered by <paramref name="window"/>, and the periodograms are averaged. Segments are not detrended and the
        /// window is the symmetric one from <see cref="Window.Create"/>: this equals SciPy's
        /// <c>welch(x, fs, window=get_window(w, n, fftbins=False), nperseg=n, noverlap=n − step, detrend=False)</c>,
        /// not its defaults (a periodic window and constant detrending). Subtract the mean first if DC is not of interest.
        /// </summary>
        public static (double[] Frequencies, double[] Psd) Estimate(
            double[] samples, double sampleRate, int segmentLength,
            double overlap = 0.5, WindowType window = WindowType.Hann)
        {
            if (samples is null) throw new ArgumentNullException(nameof(samples));
            if (!(sampleRate > 0) || double.IsInfinity(sampleRate)) throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, "Sample rate must be positive and finite.");
            if (segmentLength < 2) throw new ArgumentOutOfRangeException(nameof(segmentLength), segmentLength, "Segment length must be at least 2.");
            if (segmentLength > samples.Length) throw new ArgumentException("Segment longer than the signal.", nameof(segmentLength));
            if (!(overlap >= 0 && overlap < 1)) throw new ArgumentOutOfRangeException(nameof(overlap), overlap, "Overlap must be in [0, 1).");
            // Fft refused it only after the window was built, and named its own parameter ("real").
            if ((segmentLength & (segmentLength - 1)) != 0 && 2L * segmentLength - 1 > 1 << 30)
                throw new ArgumentException($"A length-{segmentLength} segment that is not a power of two is too long for the FFT (2n − 1 ≤ 2^30); use a power of two.", nameof(segmentLength));

            if (!Enum.IsDefined(typeof(WindowType), window)) throw new ArgumentOutOfRangeException(nameof(window), window, "Unknown window type.");
            var w = Window.Create(window, segmentLength);
            double windowPower = 0;
            foreach (var v in w) windowPower += v * v;
            if (windowPower == 0)
                throw new ArgumentException($"A {window} window of {segmentLength} samples is all zeros; use a longer segment or another window.", nameof(segmentLength));

            // The overlap is rounded down to whole samples (SciPy's noverlap = n // 2 at one half). Rounding the step to the
            // nearest, ties to even, moved the real overlap either way: 0.75 was 0.8 at 10 samples and 0.714 at 14, and 0.5
            // at 5 samples was 0.6. It is the largest k with k / n ≤ overlap, so 0.29 at 100 is 29 (0.29 · 100 is 28.999999999999996)
            // and 4.0 / 9 at 9 is 4.
            int noverlap = (int)Math.Min(segmentLength - 1, Math.Floor(overlap * segmentLength));
            while (noverlap + 1 < segmentLength && (double)(noverlap + 1) / segmentLength <= overlap) noverlap++;
            while (noverlap > 0 && (double)noverlap / segmentLength > overlap) noverlap--;
            int step = Math.Max(1, segmentLength - noverlap);
            int bins = segmentLength / 2 + 1;
            bool even = segmentLength % 2 == 0;
            var psd = new double[bins];
            int segments = 0;

            // |X|² overflowed or underflowed for representable densities (amplitude 1e155 at 1e10 Hz gave ∞, 1e-170 at
            // 1e-100 Hz gave 0): the samples are scaled to a peak near 1 by a power of two (exact), and the square of that
            // scale is applied last, together with the sample rate's exponent.
            // Each segment is scaled by its own peak, and each bin keeps the exponent of its sum: one scale from the whole
            // signal's peak underflowed a quiet segment beside a loud one ([1, 1, 1e-200, -1e-200] in segments of 2 at
            // 1e-100 Hz gave 0 for 1e-300 at Nyquist, and 1e140 beside 1e300 came back 2e-4 off).
            var psdExponent = new int[bins];
            var seg = new double[segmentLength];
            // start + segmentLength wrapped past int.MaxValue for a signal near the longest array, and read past the end.
            for (int start = 0; start <= samples.Length - segmentLength; start = step > samples.Length - segmentLength - start ? samples.Length : start + step)
            {
                // Scaled by the peak of the samples with a weight: a loud sample at a weight of 0 set the scale, and the rest
                // underflowed (Hann on [1e200, 1e-150, 1e-150, 0] gave 0 for 2e-300 at DC).
                double peak = 0;
                for (int i = 0; i < segmentLength; i++) if (w[i] != 0) peak = Math.Max(peak, Math.Abs(samples[start + i]));
                int exponent = Exponent(peak);
                double downHalf = Math.Pow(2, -(exponent / 2)), downRest = Math.Pow(2, -(exponent - exponent / 2));
                for (int i = 0; i < segmentLength; i++)
                {
                    double x = samples[start + i] * downHalf * downRest;
                    // a loud sample at a weight of 0 can pass double.MaxValue at the quiet ones' scale: its term is 0
                    seg[i] = double.IsInfinity(x) && !double.IsInfinity(samples[start + i]) ? samples[start + i] * w[i] * downHalf * downRest : x * w[i];
                }
                var fft = Fft.Forward(seg);
                for (int k = 0; k < bins; k++)
                {
                    // Squared at the bin's own exponent: squared at the segment's, a quiet bin beside a loud one underflowed
                    // ([1e150, 1e-140, −1e150, 1e-140] gave 0 for 1e-280 at DC and Nyquist).
                    double mag = Fraction(Magnitude(fft[k]), out int magExponent);
                    double scale = (k == 0 || (even && k == segmentLength / 2)) ? 1.0 : 2.0;
                    double term = scale * mag * mag;
                    int e = 2 * exponent + 2 * magExponent;
                    if (psd[k] == 0) { psd[k] = term; psdExponent[k] = e; }
                    else if (term == 0) { }
                    else if (e > psdExponent[k]) { psd[k] = ScaleB(psd[k], psdExponent[k] - e) + term; psdExponent[k] = e; }
                    else psd[k] += ScaleB(term, e - psdExponent[k]);
                }
                segments++;
            }

            // Density normalization: divide by fs·Σw² (per segment) and by the segment count.
            // Divided in turn: 1 / (fs·Σw²·segments) underflowed to 0 for a huge rate although the PSD is representable.
            int rateExponent = (int)Math.Floor(Math.Log(sampleRate, 2));
            double rateMantissa = ScaleB(sampleRate, -rateExponent);
            for (int k = 0; k < bins; k++) psd[k] = ScaleB(psd[k] / (windowPower * segments) / rateMantissa, psdExponent[k] - rateExponent);

            return (FrequencyGrid.BinFrequencies(segmentLength, sampleRate), psd);
        }

        // x·2^e in exact power-of-two steps: 2^e alone overflows or underflows past ±1023.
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

        // x = f·2^e with f in [0.5, 1), for finite nonzero x; otherwise x itself and e = 0.
        private static double Fraction(double x, out int e)
        {
            e = 0;
            if (x == 0 || double.IsInfinity(x) || double.IsNaN(x)) return x;
            if (Math.Abs(x) < 2.2250738585072014e-308) { x *= 18446744073709551616.0; e = -64; }   // 2^64: subnormals
            long bits = BitConverter.DoubleToInt64Bits(x);
            e += (int)((bits >> 52) & 0x7FF) - 1022;
            return BitConverter.Int64BitsToDouble((bits & ~(0x7FFL << 52)) | (1022L << 52));
        }

        // The power of two that brings a peak near 1; 0 for a peak that is 0 or not finite. Every finite peak is scaled: only
        // those below 2^-500 were, so at 1e-150 a quiet bin's |X|² underflowed in the sum though its density was normal.
        // Math.Log is used, not bit tricks, so it works on netstandard2.0 too.
        private static int Exponent(double peak)
            => !double.IsInfinity(peak) && !double.IsNaN(peak) && peak > 0
                ? (int)Math.Ceiling(Math.Log(peak, 2)) : 0;

        // |z| with an infinite part is ∞: Complex.Magnitude of (∞, NaN) is NaN on .NET Core and ∞ on .NET Framework, so
        // the same spectrum read differently on the two.
        private static double Magnitude(System.Numerics.Complex z) => double.IsInfinity(z.Real) || double.IsInfinity(z.Imaginary) ? double.PositiveInfinity : z.Magnitude;
    }
}
