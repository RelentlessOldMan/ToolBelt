// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Numerics;

namespace ToolBelt.Signal
{
    /// <summary>
    /// Bench measurements on a pulse or step waveform: rise/fall time, pulse width and duty cycle. State levels are the
    /// histogram modes of the lower and upper halves of the signal's range (IEEE 181, and a scope's automatic base/top),
    /// so overshoot and ringing don't move them; reference crossings are found with sub-sample linear interpolation.
    /// Samples must be finite.
    /// </summary>
    public static class PulseMeasurements
    {
        private const int Bins = 100;

        /// <summary>
        /// The low and high state levels: the mean of the samples in the most populated of 100 histogram bins in the lower and
        /// upper half of the range (ties go to the outermost bin, so a signal without flat states gets roughly its min and max).
        /// </summary>
        public static (double Low, double High) StateLevels(double[] samples)
        {
            var scaled = Scaled(samples);
            var (low, high) = Levels(scaled);
            return ReferenceEquals(scaled, samples) ? (low, high) : (low * Down, high * Down);
        }

        private const double Tiny = 9.332636185032189e-302;                                     // 2^-1000
        private static readonly double Up = Math.Pow(2, 600), Down = Math.Pow(2, -600);

        // A subnormal record lost bits in every halved difference and level (a rise time of 1 for 1.4667, a pulse width of
        // 3.5 for 3.25), so one whose peak is below 2^-1000 is measured scaled up by 2^600, which is exact. Times and
        // fractions don't depend on scale. So is one holding a sample under 2^-938 (not 0), with room under 2^1023 (peak
        // below 2^423): each subnormal operand was an assist, and a record with a subnormal tail took 14 times as long as
        // with the tail 2^80 up (round 375), its tail levels rounded besides. A mean's step (v − mean)/count, at least an ulp
        // of 2^-938 over 2^31 where every sample is larger, could be subnormal only below that.
        private static double[] Scaled(double[] samples)
        {
            if (samples is null) throw new ArgumentNullException(nameof(samples));
            double peak = 0;
            bool small = false;
            foreach (double v in samples)
            {
                peak = Math.Max(peak, Math.Abs(v));
                small |= Math.Abs(v) < 4.303918780958246E-283 && v != 0;   // 2^-938
            }
            if (peak == 0 || !(peak < Tiny || small && peak < 2.1661481985318866E+127)) return samples;   // 2^423; NaN and ∞ are refused by Levels
            var up = new double[samples.Length];
            for (int i = 0; i < up.Length; i++) up[i] = ScaleUp(samples[i]);
            return up;
        }

        // x·2^600, exactly: a subnormal x from its integer mantissa, as multiplying one cost a microcode assist (a record near
        // 2^-1040 took 5 times as long as one near 1e-300, round 374).
        private static double ScaleUp(double x)
        {
            if (!(Math.Abs(x) < 2.2250738585072014E-308) || x == 0) return x * Up;   // 2^-1022
            long bits = BitConverter.DoubleToInt64Bits(x), mantissa = bits & 0xFFFFFFFFFFFFFL;
            return (bits < 0 ? -mantissa : mantissa) * 2.0501330894674953E-143;        // 2^-474: 2^-1074 times 2^600
        }

        private static (double Low, double High) Levels(double[] samples)
        {
            if (samples is null) throw new ArgumentNullException(nameof(samples));
            if (samples.Length == 0) throw new ArgumentException("Signal must be non-empty.", nameof(samples));
            double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
            for (int i = 0; i < samples.Length; i++)
            {
                double v = samples[i];
                // A NaN first sample used to make the levels NaN, while a NaN anywhere else was ignored.
                if (double.IsNaN(v) || double.IsInfinity(v)) throw new ArgumentException($"samples[{i}] is {v}; samples must be finite.", nameof(samples));
                if (v < lo) lo = v;
                if (v > hi) hi = v;
            }
            if (lo == hi) return (lo, hi);

            // Min/max put the levels on the overshoot peaks, so a ringing step's settled top never reached the 90% reference.
            double halfRange = hi / 2 - lo / 2;
            if (!(halfRange > 0)) return (lo, hi);   // a denormal range halves to 0: the bin index was NaN and indexed out of range
            var counts = new int[Bins];
            var means = new double[Bins];
            // A sample under 2^-60 of the range above lo is in bin 0 (its fraction times 100 is under 1): the fraction and
            // its product could be subnormal, each an assist, and a record whose tail lay 2^-1022 of its range from lo took 5
            // times as long as one 2^80 further (round 376).
            double first = halfRange * 8.6736173798840355E-19;              // 2^-60
            // Only a record with a peak from 2^423 holds samples under 2^-938 here (Scaled moved any other up), so `first` is
            // at least 2^361: such a sample is in bin 0 beside a low end under `first`, and beside any other (at least 2^361)
            // where 0 is, its half being under half an ulp of the low end's, all without the arithmetic. Their mean is kept
            // apart, 2^600 up and exact from the bits: each subnormal operand and each step under 2^-1022 was an assist, and a
            // record with a subnormal tail took 4 times as long as with the tail 2^80 up, its low level rounded to the 2^-1074
            // grid at every step besides (round 379).
            var smallCounts = new int[Bins];
            var smallMeans = new double[Bins];
            bool anySmall = false;
            double fromZero = -(lo / 2);
            bool belowFirst = Math.Abs(lo) < first;
            foreach (double v in samples)
            {
                int b;
                if (Math.Abs(v) < 4.303918780958246E-283 && v != 0)   // 2^-938
                {
                    b = belowFirst ? 0 : (int)Math.Min(Bins - 1, Math.Floor(fromZero / halfRange * Bins));
                    anySmall = true;
                    counts[b]++;
                    smallCounts[b]++;
                    smallMeans[b] += (ScaleUp(v) - smallMeans[b]) / smallCounts[b];
                    continue;
                }
                double d = v / 2 - lo / 2;
                b = d < first ? 0 : (int)Math.Min(Bins - 1, Math.Floor(d / halfRange * Bins));
                counts[b]++;
                means[b] += (v - means[b]) / (counts[b] - smallCounts[b]);
            }
            if (anySmall)
                for (int b = 0; b < Bins; b++)
                {
                    if (smallCounts[b] == 0) continue;
                    double small = smallMeans[b] * Down;
                    means[b] = smallCounts[b] == counts[b] ? small : means[b] + (small - means[b]) * ((double)smallCounts[b] / counts[b]);
                }
            int low = 0, high = Bins - 1;
            for (int b = 1; b < Bins / 2; b++) if (counts[b] > counts[low]) low = b;
            for (int b = Bins - 2; b >= Bins / 2; b--) if (counts[b] > counts[high]) high = b;
            return (counts[low] > 0 ? means[low] : lo, counts[high] > 0 ? means[high] : hi);
        }

        /// <summary>
        /// Rise time from <paramref name="lowPct"/> to <paramref name="highPct"/> of the amplitude (10%–90% by default), in
        /// seconds, on the first rising edge that crosses both references: from the last low-reference crossing before its
        /// high-reference crossing. A record that starts partway up an edge is measured on the next full one. The time between
        /// the two interpolated crossings is exact, rounded once.
        /// </summary>
        public static double RiseTime(double[] samples, double sampleRate, double lowPct = 0.1, double highPct = 0.9)
        {
            ValidateRate(sampleRate);
            ValidateReferences(lowPct, highPct);
            return EdgeTime(Scaled(samples), sampleRate, lowPct, highPct, rising: true);
        }

        /// <summary>
        /// Fall time from <paramref name="highPct"/> down to <paramref name="lowPct"/>, in seconds, on the first falling edge
        /// that crosses both: from the last high-reference crossing before its low-reference crossing.
        /// </summary>
        public static double FallTime(double[] samples, double sampleRate, double lowPct = 0.1, double highPct = 0.9)
        {
            ValidateRate(sampleRate);
            ValidateReferences(lowPct, highPct);
            return EdgeTime(Scaled(samples), sampleRate, lowPct, highPct, rising: false);
        }

        // The first high (rising) or low (falling) reference crossing whose edge also crossed the other reference before it.
        // Only the first one was tried, so a record starting partway up an edge threw although a full edge followed. A later
        // candidate can't pair with a crossing before an earlier one: that earlier candidate would have taken it.
        private static double EdgeTime(double[] samples, double sampleRate, double lowPct, double highPct, bool rising)
        {
            var (lo, hi) = Levels(samples);
            Level lowRef = new Level(lo, hi, lowPct), highRef = new Level(lo, hi, highPct);
            Level endRef = rising ? highRef : lowRef, startRef = rising ? lowRef : highRef;
            string edge = rising ? "rising" : "falling";
            int j2 = FindCrossing(samples, endRef, rising, reach: true);
            if (j2 < 0) throw new InvalidOperationException($"No {edge} edge crosses the {(rising ? "high" : "low")} reference.");
            int searched = 0;
            while (j2 >= 0)
            {
                // The first start-reference crossing in the record paired a glitch long before the edge with the edge's end.
                // Each search stops where the last one began: back to index 0 every time, many partial edges took O(n²).
                // By segment index, not the floor of the crossing time: 999 + (1 − 2e-14) rounds to 1000.
                int j1 = FindLastCrossing(samples, startRef, j2, rising, searched);
                if (j1 >= 0) return Between(samples, j1, startRef, j2, endRef, sampleRate);
                searched = j2 + 1;
                j2 = FindCrossing(samples, endRef, rising, reach: true, searched);
            }
            throw new InvalidOperationException($"No {edge} edge crosses the {(rising ? "low" : "high")} reference.");
        }

        /// <summary>
        /// Positive pulse width in seconds: the time from the first 50%-rising crossing to the next
        /// 50%-falling crossing, between the interpolated crossings exactly and rounded once.
        /// </summary>
        public static double PulseWidth(double[] samples, double sampleRate)
        {
            ValidateRate(sampleRate);
            samples = Scaled(samples);
            var (lo, hi) = Levels(samples);
            var mid = new Level(lo, hi, 0.5);
            int j1 = FindCrossing(samples, mid, rising: true, reach: false);
            if (j1 < 0) throw new InvalidOperationException("No rising mid-level crossing.");
            // From the segment after the rising one: the floor of its time skipped a segment when the time rounded up to the
            // next integer (999 + (1 − 2e-14) is 1000), so a runt there measured 599.5 samples for 4e-14.
            int j2 = FindCrossing(samples, mid, rising: false, reach: false, j1 + 1);
            if (j2 < 0) throw new InvalidOperationException("No falling mid-level crossing after the pulse.");
            return Between(samples, j1, mid, j2, mid, sampleRate);
        }

        /// <summary>The fraction of the record spent above the mid state level, in [0, 1].</summary>
        public static double DutyCycle(double[] samples)
        {
            samples = Scaled(samples);
            var (lo, hi) = Levels(samples);
            var mid = new Level(lo, hi, 0.5);
            int above = 0;
            foreach (var v in samples) if (mid.Side(v) > 0) above++;
            return (double)above / samples.Length;
        }

        // The segment (start sample index) of the first crossing of `level` at/after `start`, or -1. `rising` selects an
        // upward or downward crossing; `reach` counts arriving exactly at the level (a 100% reference is reached by a flat top).
        private static int FindCrossing(double[] s, Level level, bool rising, bool reach, int start = 0)
        {
            for (int i = Math.Max(0, start); i < s.Length - 1; i++)
                if (Crosses(s[i], s[i + 1], level, rising, reach)) return i;
            return -1;
        }

        // The segment of the last crossing (leaving the level) starting at or before `end` and at or after `begin`, or -1.
        private static int FindLastCrossing(double[] s, Level level, int end, bool rising, int begin)
        {
            for (int i = Math.Min(end, s.Length - 2); i >= begin; i--)
                if (Crosses(s[i], s[i + 1], level, rising, reach: false)) return i;
            return -1;
        }

        // Seconds from segment i's crossing of `from` to segment j's crossing of `to`: (j − i + f_to − f_from)/rate worked out
        // exactly and rounded once. Each fraction rounded, then their difference, the sum with j − i and the quotient by the
        // rate, so a width was an ulp off one time in twenty.
        private static double Between(double[] s, int i, Level from, int j, Level to, double sampleRate)
        {
            var (nt, dt) = to.Fraction(s[j], s[j + 1]);
            var (nf, df) = from.Fraction(s[i], s[i + 1]);
            var (mr, er) = Decompose(sampleRate);
            BigInteger num = ((j - i) * dt + nt) * df - nf * dt;
            return Quotient(num, dt * df * mr, -er);
        }

        // num/den·2^e (den > 0) rounded once: the bits past 66 are folded into a sticky last bit.
        private static double Quotient(BigInteger num, BigInteger den, int e)
        {
            if (num.IsZero) return 0;
            BigInteger n = BigInteger.Abs(num);
            int k = Math.Max(0, BitLength(den) - BitLength(n)) + 66;
            BigInteger q = BigInteger.DivRem(n << k, den, out BigInteger rem);
            if (!rem.IsZero) q |= BigInteger.One;
            double r = ToDouble(q, e - k);
            return num.Sign < 0 ? -r : r;
        }

        private static bool Crosses(double a, double b, Level level, bool rising, bool reach)
        {
            int sa = level.Side(a), sb = level.Side(b);
            return rising ? (reach ? sa < 0 && sb >= 0 : sa <= 0 && sb > 0)
                          : (reach ? sa > 0 && sb <= 0 : sa >= 0 && sb < 0);
        }

        // A crossing level kept exactly: lo + p·(hi − lo) as N·2^E. The mid level lo/2 + hi/2 rounded, onto lo or hi when
        // they are one ulp apart, so one edge could never be seen (a pulse one ulp high threw "no falling mid-level
        // crossing"); the 10% and 90% references were rounded too, so a step of a few ulps had a rise time of 1 for 0.8.
        // A sample is placed against the nearest double R when R is the level, else against the double just below it, and
        // the crossing's fraction is (level − a)/(b − a) worked out exactly and rounded once. CycleMeasurements has the mid.
        private readonly struct Level
        {
            private readonly BigInteger _n;
            private readonly int _e;
            private readonly double _r, _below;
            private readonly bool _exact;

            public Level(double lo, double hi, double p)
            {
                var (mp, ep) = Decompose(p);                                // p = mp·2^ep, ep ≤ −52 for p in [0, 1]
                BigInteger l = Exact(lo);
                _n = (l << -ep) + mp * (Exact(hi) - l);
                _e = ep - 1074;
                double r = ToDouble(BigInteger.Abs(_n), _e);
                _r = _n.Sign < 0 ? -r : r;
                BigInteger rn = Exact(_r) << -ep;
                _exact = rn == _n;
                _below = rn < _n ? _r : _r > 0 ? BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(_r) - 1)
                       : _r < 0 ? BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(_r) + 1) : -double.Epsilon;
            }

            // The sign of x − level, exactly: a level that is not a double lies strictly between _below and the next double.
            public int Side(double x) => _exact ? (x > _r ? 1 : x < _r ? -1 : 0) : x > _below ? 1 : -1;

            // (level − a)/(b − a), clamped to [0, 1], exactly as a numerator and a positive denominator.
            public (BigInteger Num, BigInteger Den) Fraction(double a, double b)
            {
                int shift = -1074 - _e;
                BigInteger ea = Exact(a) << shift, num = _n - ea, den = (Exact(b) << shift) - ea;
                if (den.IsZero) return (BigInteger.Zero, BigInteger.One);
                if (den.Sign < 0) { num = -num; den = -den; }
                if (num.Sign <= 0) return (BigInteger.Zero, BigInteger.One);
                if (num >= den) return (BigInteger.One, BigInteger.One);
                return (num, den);
            }
        }

        // x in units of 2^-1074, exactly.
        private static BigInteger Exact(double x)
        {
            var (m, e) = Decompose(x);
            return new BigInteger(m) << (e + 1074);
        }

        // x as an integer mantissa times a power of two (zero has mantissa 0).
        private static (long Mantissa, int Exponent) Decompose(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int exp = (int)((bits >> 52) & 0x7FF);
            long man = bits & 0xFFFFFFFFFFFFFL;
            if (exp == 0) exp = 1; else man |= 1L << 52;
            return (bits < 0 ? -man : man, exp - 1075);
        }

        private static int BitLength(BigInteger m)
        {
            byte[] bytes = m.ToByteArray();
            int bits = (bytes.Length - 1) * 8;
            for (int t = bytes[bytes.Length - 1]; t != 0; t >>= 1) bits++;
            return bits;
        }

        // m·2^e (m ≥ 0) rounded once to the nearest double (ties to even), subnormals included.
        private static double ToDouble(BigInteger m, int e)
        {
            if (m.IsZero) return 0;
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

        private static void ValidateRate(double sampleRate)
        {
            if (!(sampleRate > 0) || double.IsInfinity(sampleRate)) throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, "Sample rate must be positive and finite.");
        }

        // The reference levels are fractions of the amplitude (0.1, not 10), low below high.
        private static void ValidateReferences(double lowPct, double highPct)
        {
            if (!(lowPct >= 0 && lowPct <= 1)) throw new ArgumentOutOfRangeException(nameof(lowPct), lowPct, "Reference levels are fractions of the amplitude, in [0, 1].");
            if (!(highPct >= 0 && highPct <= 1)) throw new ArgumentOutOfRangeException(nameof(highPct), highPct, "Reference levels are fractions of the amplitude, in [0, 1].");
            if (!(lowPct < highPct)) throw new ArgumentException("The low reference must be below the high reference.", nameof(lowPct));
        }
    }
}
