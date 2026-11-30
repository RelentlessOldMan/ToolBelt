// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;

namespace ToolBelt.Signal
{
    /// <summary>
    /// Decibel and level conversions — the arithmetic every audio/RF pipeline repeats. Amplitude ratios
    /// use the 20·log₁₀ convention, power ratios the 10·log₁₀ one; mixing them is the classic 3-dB bug.
    /// </summary>
    public static class LevelConversions
    {
        /// <summary>Amplitude (field) ratio to decibels: <c>20·log10(ratio)</c>.</summary>
        public static double AmplitudeToDb(double ratio)
        {
            if (!(ratio > 0)) throw new ArgumentOutOfRangeException(nameof(ratio), ratio, "Ratio must be positive.");   // NaN slipped past <= 0
            return 20.0 * Math.Log10(ratio);
        }

        /// <summary>Decibels to an amplitude ratio: <c>10^(dB/20)</c>.</summary>
        public static double DbToAmplitude(double db) => FromDb(db, 20);

        /// <summary>Power ratio to decibels: <c>10·log10(ratio)</c>.</summary>
        public static double PowerToDb(double ratio)
        {
            if (!(ratio > 0)) throw new ArgumentOutOfRangeException(nameof(ratio), ratio, "Ratio must be positive.");
            return 10.0 * Math.Log10(ratio);
        }

        /// <summary>Decibels to a power ratio: <c>10^(dB/10)</c>.</summary>
        public static double DbToPower(double db) => FromDb(db, 10);

        // 10^(db/per) as 10^q·10^(r/per), db = per·q + r: the rounding of db/per (300.05 for 6001 dB) was amplified by
        // ln 10·|db/per|, about 120 ulps there. r is exact (Sterbenz, |db| ≥ 2·per). 10^q is one Math.Pow where it is
        // normal: as two halves times 10^(r/per) it rounded three times, so −20 dB of power gave 0.010000000000000002 and
        // 247 decades were an ulp or two off (a whole decade, r = 0, is now 10^q times 10^0 = 1, exact). A subnormal 10^q is
        // taken in two halves so it rounds once, at the end.
        private static double FromDb(double db, double per)
        {
            if (!(Math.Abs(db) >= 2 * per && Math.Abs(db) <= 400 * per)) return Math.Pow(10.0, db / per); // small, huge or NaN
            double q = Math.Floor(db / per), r = db - per * q;
            if (q >= -307) return Math.Pow(10.0, r / per) * Math.Pow(10.0, q);
            double half = Math.Floor(q / 2);
            return Math.Pow(10.0, r / per) * Math.Pow(10.0, half) * Math.Pow(10.0, q - half);
        }

        /// <summary>Root-mean-square level of a signal.</summary>
        public static double Rms(IReadOnlyList<double> samples)
        {
            if (samples is null) throw new ArgumentNullException(nameof(samples));
            if (samples.Count == 0) throw new ArgumentException("At least one sample is required.", nameof(samples));
            // Scale by the largest magnitude so the squares neither overflow (1e200²) nor underflow (1e-200²).
            double scale = 0;
            for (int i = 0; i < samples.Count; i++)
            {
                double a = Math.Abs(samples[i]);
                if (double.IsNaN(a)) return double.NaN;
                if (a > scale) scale = a;
            }
            if (scale == 0 || double.IsInfinity(scale)) return scale;
            double sum = 0;
            for (int i = 0; i < samples.Count; i++) { double r = samples[i] / scale; sum += r * r; }
            return scale * Math.Sqrt(sum / samples.Count);
        }

        /// <summary>
        /// The RMS level relative to a full-scale amplitude, in dBFS (≤ 0 for signals within range).
        /// A full-scale sine reads about −3.01 dBFS; a full-scale square wave reads 0; digital silence reads −∞.
        /// </summary>
        public static double DbFs(IReadOnlyList<double> samples, double fullScale = 1.0)
        {
            if (!(fullScale > 0) || double.IsInfinity(fullScale)) throw new ArgumentOutOfRangeException(nameof(fullScale), fullScale, "Full scale must be positive and finite.");
            double rms = Rms(samples);
            if (rms == 0) return double.NegativeInfinity;
            double ratio = rms / fullScale;
            // The ratio under- or overflowed (1e-300 against 1e100 read −∞, which is reserved for silence), or went subnormal
            // and lost its digits (1e-300 against 1.4e23 read −6466.124 dB for −6462.923).
            if (!(ratio >= 2.2250738585072014E-308) || double.IsInfinity(ratio)) return 20.0 * (Math.Log10(rms) - Math.Log10(fullScale));
            return 20.0 * Math.Log10(ratio);
        }
    }
}
