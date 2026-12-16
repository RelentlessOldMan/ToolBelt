// ToolBelt drop-in — also copy Signal/Fft.cs and Signal/FrequencyGrid.cs.
using System;

namespace ToolBelt.Signal
{
    /// <summary>
    /// Multitaper power spectral density with the sine tapers of Riedel &amp; Sidorenko (1995): the whole record is
    /// tapered by K mutually orthogonal sine windows, v_k(n) = √(2/(N+1))·sin(πk(n+1)/(N+1)), and the K periodograms are
    /// averaged. Like Welch it trades resolution for variance (the estimate's variance falls roughly as 1/K and its
    /// bandwidth widens to about (K+1)/(2N)·fs), but it uses every sample in every taper instead of chopping the record
    /// into segments — the better choice for short records. Same units and one-sided normalisation as
    /// <see cref="WelchPsd"/> (power per Hz; integrating over frequency gives the signal's mean square). For the classic
    /// averaged (Bartlett) periodogram use <see cref="WelchPsd"/> with no overlap and a rectangular window.
    /// </summary>
    public static class Multitaper
    {
        public static (double[] Frequencies, double[] Psd) Estimate(double[] samples, double sampleRate, int tapers = 5)
        {
            if (samples is null) throw new ArgumentNullException(nameof(samples));
            if (!(sampleRate > 0) || double.IsInfinity(sampleRate)) throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, "Sample rate must be positive and finite.");
            int n = samples.Length;
            if (n < 2) throw new ArgumentException("Need at least two samples.", nameof(samples));
            if (tapers < 1 || tapers > n / 2) throw new ArgumentOutOfRangeException(nameof(tapers), tapers, "Use between 1 and N/2 tapers.");
            // Fft refused it only after the arrays below, and named its own parameter ("real").
            if ((n & (n - 1)) != 0 && 2L * n - 1 > 1 << 30)
                throw new ArgumentException($"A length-{n} signal that is not a power of two is too long for the FFT (2n − 1 ≤ 2^30); pad it to a power of two.", nameof(samples));

            int bins = n / 2 + 1;
            bool even = n % 2 == 0;
            var psd = new double[bins];
            var psdExponent = new int[bins];
            var tapered = new double[n];
            double amplitude = Math.Sqrt(2.0 / (n + 1));
            // Scaled to a peak near 1 by a power of two (exact), as in WelchPsd: |X|² overflowed or underflowed for
            // representable densities. The square of the scale is applied last, with the sample rate's exponent.
            double peak = 0;
            foreach (double v in samples) peak = Math.Max(peak, Math.Abs(v));
            int exponent = Exponent(peak);
            double downHalf = Math.Pow(2, -(exponent / 2)), downRest = Math.Pow(2, -(exponent - exponent / 2));
            for (int k = 1; k <= tapers; k++)
            {
                for (int i = 0; i < n; i++) tapered[i] = samples[i] * downHalf * downRest * amplitude * Math.Sin(Math.PI * k * (i + 1) / (n + 1));
                var fft = Fft.Forward(tapered);
                for (int b = 0; b < bins; b++)
                {
                    // Squared at the bin's own exponent, each bin keeping the exponent of its sum: squared at the record's,
                    // a quiet bin beside a loud one underflowed to 0.
                    double mag = Fraction(Magnitude(fft[b]), out int magExponent);
                    double scale = (b == 0 || (even && b == n / 2)) ? 1.0 : 2.0;
                    double term = scale * mag * mag;
                    int e = 2 * magExponent;
                    if (psd[b] == 0) { psd[b] = term; psdExponent[b] = e; }
                    else if (term == 0) { }
                    else if (e > psdExponent[b]) { psd[b] = ScaleB(psd[b], psdExponent[b] - e) + term; psdExponent[b] = e; }
                    else psd[b] += ScaleB(term, e - psdExponent[b]);
                }
            }
            // Each taper has unit energy (Σv² = 1), so the density normalisation is 1/fs per taper, averaged over K.
            // Divided in turn: fs·K overflowed to ∞ at a huge rate, making every density 0.
            int rateExponent = (int)Math.Floor(Math.Log(sampleRate, 2));
            double rateMantissa = ScaleB(sampleRate, -rateExponent);
            for (int b = 0; b < bins; b++) psd[b] = ScaleB(psd[b] / tapers / rateMantissa, psdExponent[b] + 2 * exponent - rateExponent);
            return (FrequencyGrid.BinFrequencies(n, sampleRate), psd);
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
