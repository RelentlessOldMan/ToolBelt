// ToolBelt drop-in — fully self-contained (BCL only).
using System;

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
        // fractions don't depend on scale.
        private static double[] Scaled(double[] samples)
        {
            if (samples is null) throw new ArgumentNullException(nameof(samples));
            double peak = 0;
            foreach (double v in samples) peak = Math.Max(peak, Math.Abs(v));
            if (!(peak < Tiny) || peak == 0) return samples;                // NaN and ∞ are refused by Levels
            var up = new double[samples.Length];
            for (int i = 0; i < up.Length; i++) up[i] = samples[i] * Up;
            return up;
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
            foreach (double v in samples)
            {
                int b = (int)Math.Min(Bins - 1, Math.Floor((v / 2 - lo / 2) / halfRange * Bins));
                counts[b]++;
                means[b] += (v - means[b]) / counts[b];
            }
            int low = 0, high = Bins - 1;
            for (int b = 1; b < Bins / 2; b++) if (counts[b] > counts[low]) low = b;
            for (int b = Bins - 2; b >= Bins / 2; b--) if (counts[b] > counts[high]) high = b;
            return (counts[low] > 0 ? means[low] : lo, counts[high] > 0 ? means[high] : hi);
        }

        /// <summary>
        /// Rise time from <paramref name="lowPct"/> to <paramref name="highPct"/> of the amplitude (10%–90% by default), in
        /// seconds, on the first rising edge that crosses both references: from the last low-reference crossing before its
        /// high-reference crossing. A record that starts partway up an edge is measured on the next full one.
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
            Level lowRef = Level.At(Lerp(lo, hi, lowPct)), highRef = Level.At(Lerp(lo, hi, highPct));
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
                if (j1 >= 0) return Between(samples, j1, startRef, j2, endRef) / sampleRate;
                searched = j2 + 1;
                j2 = FindCrossing(samples, endRef, rising, reach: true, searched);
            }
            throw new InvalidOperationException($"No {edge} edge crosses the {(rising ? "low" : "high")} reference.");
        }

        /// <summary>
        /// Positive pulse width in seconds: the time from the first 50%-rising crossing to the next
        /// 50%-falling crossing.
        /// </summary>
        public static double PulseWidth(double[] samples, double sampleRate)
        {
            ValidateRate(sampleRate);
            samples = Scaled(samples);
            var (lo, hi) = Levels(samples);
            var mid = new Level(lo, hi);
            int j1 = FindCrossing(samples, mid, rising: true, reach: false);
            if (j1 < 0) throw new InvalidOperationException("No rising mid-level crossing.");
            // From the segment after the rising one: the floor of its time skipped a segment when the time rounded up to the
            // next integer (999 + (1 − 2e-14) is 1000), so a runt there measured 599.5 samples for 4e-14.
            int j2 = FindCrossing(samples, mid, rising: false, reach: false, j1 + 1);
            if (j2 < 0) throw new InvalidOperationException("No falling mid-level crossing after the pulse.");
            return Between(samples, j1, mid, j2, mid) / sampleRate;
        }

        /// <summary>The fraction of the record spent above the mid state level, in [0, 1].</summary>
        public static double DutyCycle(double[] samples)
        {
            samples = Scaled(samples);
            var (lo, hi) = Levels(samples);
            var mid = new Level(lo, hi);
            int above = 0;
            foreach (var v in samples) if (mid.Side(v) > 0) above++;
            return (double)above / samples.Length;
        }

        private static double Lerp(double lo, double hi, double p) => p == 1 ? hi : (1 - p) * lo + p * hi;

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

        // Samples from segment i's crossing of `from` to segment j's crossing of `to`: the whole segments and the fractions
        // apart, so the fractions are not rounded to the precision of a large index first.
        private static double Between(double[] s, int i, Level from, int j, Level to)
            => (j - i) + (Fraction(s[j], s[j + 1], to) - Fraction(s[i], s[i + 1], from));

        private static bool Crosses(double a, double b, Level level, bool rising, bool reach)
        {
            int sa = level.Side(a), sb = level.Side(b);
            return rising ? (reach ? sa < 0 && sb >= 0 : sa <= 0 && sb > 0)
                          : (reach ? sa > 0 && sb <= 0 : sa >= 0 && sb < 0);
        }

        // Halved so that neither difference overflows for samples near ±double.MaxValue.
        private static double Fraction(double a, double b, Level level)
        {
            double denom = b / 2 - a / 2;
            return denom == 0 ? 0 : Math.Min(1, Math.Max(0, level.HalfMinusHalf(a) / denom));
        }

        // A crossing level kept exactly. The midpoint lo/2 + hi/2 ((lo + hi) / 2 overflowed) rounds, onto lo or hi when they
        // are one ulp apart, and then one edge could never be seen: a pulse one ulp high threw ("no falling mid-level
        // crossing") and a square wave of levels whose last bit is odd had a duty cycle of 0. The sum is kept with its
        // rounding error (S + E is exactly lo + hi, or lo/2 + hi/2 where that overflows), and a sample equal to the rounded
        // sum is placed by the error's sign. CycleMeasurements has the same.
        private readonly struct Level
        {
            private readonly double _s, _e;
            private readonly bool _doubled;

            public Level(double lo, double hi)
            {
                _doubled = !double.IsInfinity(lo + hi);
                double a = _doubled ? lo : lo / 2, b = _doubled ? hi : hi / 2;
                _s = a + b;
                double bv = _s - a;
                _e = (a - (_s - bv)) + (b - bv);
            }

            public static Level At(double value) => new Level(value, value);

            // The sign of x − level, exactly: x (or 2x) and S differ only if they differ from S + E the same way, since S is
            // the sum correctly rounded and E smaller than half its ulp. 2x past ∞ is beyond any finite lo + hi.
            public int Side(double x)
            {
                double y = _doubled ? x + x : x;
                if (double.IsInfinity(y)) return Math.Sign(x);
                return y > _s ? 1 : y < _s ? -1 : -Math.Sign(_e);
            }

            // level/2 − a/2, for the crossing's fraction.
            public double HalfMinusHalf(double a)
            {
                double q = _doubled ? 0.25 : 0.5;
                return (_s * q - a / 2) + _e * q;
            }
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
