// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.Numerics;

namespace ToolBelt.Signal
{
    /// <summary>
    /// Decibel and level conversions — the arithmetic every audio/RF pipeline repeats. Amplitude ratios
    /// use the 20·log₁₀ convention, power ratios the 10·log₁₀ one; mixing them is the classic 3-dB bug.
    /// </summary>
    public static class LevelConversions
    {
        /// <summary>Amplitude (field) ratio to decibels: <c>20·log10(ratio)</c>. A ratio that is not positive (NaN included) is refused.</summary>
        public static double AmplitudeToDb(double ratio)
        {
            if (!(ratio > 0)) throw new ArgumentOutOfRangeException(nameof(ratio), ratio, "Ratio must be positive.");   // NaN slipped past <= 0
            return 20.0 * Math.Log10(ratio);
        }

        /// <summary>Decibels to an amplitude ratio: <c>10^(dB/20)</c>. Any level is taken: NaN gives NaN, −∞ gives 0.</summary>
        public static double DbToAmplitude(double db) => FromDb(db, 20);

        /// <summary>Power ratio to decibels: <c>10·log10(ratio)</c>. A ratio that is not positive (NaN included) is refused.</summary>
        public static double PowerToDb(double ratio)
        {
            if (!(ratio > 0)) throw new ArgumentOutOfRangeException(nameof(ratio), ratio, "Ratio must be positive.");
            return 10.0 * Math.Log10(ratio);
        }

        /// <summary>Decibels to a power ratio: <c>10^(dB/10)</c>. Any level is taken: NaN gives NaN, −∞ gives 0.</summary>
        public static double DbToPower(double db) => FromDb(db, 10);

        // 10^(db/per) as 10^q·10^(r/per), db = per·q + r: the rounding of db/per (300.05 for 6001 dB) was amplified by
        // ln 10·|db/per|, about 120 ulps there. r is exact (Sterbenz, |db| ≥ 2·per). 10^q is one Math.Pow where it is
        // normal: as two halves times 10^(r/per) it rounded three times, so −20 dB of power gave 0.010000000000000002 and
        // 247 decades were an ulp or two off. Below 10^-307 it comes from a table kept times 2^600 so it stays normal, and
        // the product is scaled back by 2^-600 (exact, or the one rounding onto the subnormal grid): as three Math.Pow
        // results multiplied, 6% of results there were 1 to 3 ulps off (−3070.54283238507 dB of power gave
        // 8.825041604580939e-308, for …942e-308; round 371). A whole decade, r = 0, is 10^q from a table rounded exactly:
        // Math.Pow(10, q) is not correctly rounded on either runtime, so 230 dB of power gave 1.0000000000000001e23 (nine
        // decades on .NET Framework, four on .NET Core).
        private static double FromDb(double db, double per)
        {
            if (!(Math.Abs(db) >= 2 * per && Math.Abs(db) <= 400 * per)) return Math.Pow(10.0, db / per); // small, huge or NaN
            double q = Math.Floor(db / per), r = db - per * q;
            if (r == 0) return Decades[(int)q + 400];
            if (q >= -307) return Math.Pow(10.0, r / per) * Math.Pow(10.0, q);
            return Math.Pow(10.0, r / per) * TinyDecades[(int)q + 400] * 2.4099198651028841E-181;   // 2^-600
        }

        // 10^q for q = −400..400, each rounded once to the nearest double (subnormal, 0 and ∞ included).
        private static readonly double[] Decades = BuildDecades();

        // 10^q·2^600 for q = −400..−308, each rounded once (all normal).
        private static readonly double[] TinyDecades = BuildDecades(600, -308);

        // 10^q·2^scale for q = −400..last, at index q + 400.
        private static double[] BuildDecades(int scale = 0, int last = 400)
        {
            var table = new double[last + 401];
            for (int q = -400; q <= last; q++)
            {
                BigInteger p = BigInteger.Pow(10, Math.Abs(q));
                if (q >= 0) { table[q + 400] = ToDouble(p, scale); continue; }
                // 2^s / 10^-q to at least 64 bits, and a sticky bit for the remainder (never a tie: 10^q is not dyadic).
                int s = BitLength(p) + 64;
                BigInteger quotient = BigInteger.DivRem(BigInteger.One << s, p, out BigInteger remainder);
                table[q + 400] = ToDouble(quotient * 2 + (remainder.IsZero ? 0 : 1), scale - s - 1);
            }
            return table;
        }

        private static int BitLength(BigInteger m)
        {
            byte[] bytes = m.ToByteArray();
            int bits = (bytes.Length - 1) * 8;
            for (int t = bytes[bytes.Length - 1]; t != 0; t >>= 1) bits++;
            return bits;
        }

        // m·2^e (m > 0) rounded once to the nearest double, ties to even, subnormals included.
        private static double ToDouble(BigInteger m, int e)
        {
            int top = BitLength(m) + e - 1;                                 // the exponent of the leading bit
            if (top > 1023) return double.PositiveInfinity;
            int ulp = Math.Max(top - 52, -1074), shift = ulp - e;
            BigInteger q;
            if (shift <= 0) q = m << -shift;
            else
            {
                q = m >> shift;
                BigInteger rem = m - (q << shift), half = BigInteger.One << (shift - 1);
                if (rem > half || (rem == half && !q.IsEven)) q++;
            }
            return (double)q * Math.Pow(2, ulp);                            // q ≤ 2^53: exact, or ∞ past the range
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
            // Each subnormal sample over the peak was a microcode assist: a subnormal signal took 5 times as long as one near
            // 1e-300, and 0.5·sin with a subnormal tail 4.6 times as long as with zeros (round 374). Over a peak of at least
            // 2^-484 such a sample is at most 2^-538 and its square 0, so it is skipped; under it, both are taken 2^600 up
            // from their mantissas first, which leaves every quotient as it was.
            double sum = 0, up = scale < 2.002083095183101E-146 ? ScaleUp(scale) : 0;   // 2^-484
            for (int i = 0; i < samples.Count; i++)
            {
                double x = samples[i], r;
                if (x != 0 && Math.Abs(x) < 2.2250738585072014E-308)          // 2^-1022
                {
                    if (up == 0) continue;
                    r = ScaleUp(x) / up;
                }
                else r = x / scale;
                sum += r * r;
            }
            return scale * Math.Sqrt(sum / samples.Count);
        }

        // |x|·2^600, exactly: a subnormal x from its integer mantissa (the sign is dropped: only squares are taken).
        private static double ScaleUp(double x)
        {
            if (!(Math.Abs(x) < 2.2250738585072014E-308) || x == 0) return Math.Abs(x) * 4.149515568880993E+180;   // 2^600
            return (BitConverter.DoubleToInt64Bits(x) & 0xFFFFFFFFFFFFFL) * 2.0501330894674953E-143;   // 2^-474: 2^-1074 times 2^600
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
