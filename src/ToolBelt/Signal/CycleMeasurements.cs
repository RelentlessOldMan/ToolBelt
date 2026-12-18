// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;

namespace ToolBelt.Signal
{
    /// <summary>One cycle of a periodic capture, from one rising crossing to the next.</summary>
    public sealed class Cycle
    {
        internal Cycle(double start, double period, double highTime, double maximum, double minimum, double periodSamples, double highSamples, double sampleRate)
        {
            _sampleRate = sampleRate;
            HighSamples = highSamples;
            Start = start;
            Period = period;
            PeriodSamples = periodSamples;
            HighTime = highTime;
            Maximum = maximum;
            Minimum = minimum;
        }

        /// <summary>Time of the rising crossing that starts the cycle (seconds from the first sample).</summary>
        public double Start { get; }

        /// <summary>Seconds to the next rising crossing.</summary>
        public double Period { get; }

        // The period in samples, which the statistics work in.
        internal double PeriodSamples { get; }

        // In samples too: 1/Period was 0 where the period in seconds overflowed (10 samples at 1e-308 Hz), and ∞ where it
        // underflowed, though the frequency is representable.
        public double Frequency => _sampleRate / PeriodSamples;

        private readonly double _sampleRate;

        /// <summary>Seconds above the level (rising to falling crossing).</summary>
        public double HighTime { get; }

        // In samples: in seconds, both overflowed at 1e-306 Hz and the duty cycle was ∞/∞ = NaN.
        public double DutyCycle => HighSamples / PeriodSamples;

        private double HighSamples { get; }

        public double Maximum { get; }
        public double Minimum { get; }
    }

    /// <summary>Cycle-by-cycle results and their summary statistics.</summary>
    public sealed class CycleStatistics
    {
        internal CycleStatistics(IReadOnlyList<Cycle> cycles, double level, double sampleRate)
        {
            Cycles = cycles;
            Level = level;
            int n = cycles.Count;
            if (n == 0)
            {
                MeanPeriod = PeriodStandardDeviation = PeakToPeakJitter = CycleToCycleJitter = MeanDutyCycle = MeanFrequency = double.NaN;
                return;
            }
            // In samples, divided by the rate last: squared periods in seconds underflowed or overflowed at extreme rates
            // (periods of 4 and 6 samples at 1e200 Hz had a standard deviation of 0, at 1e-306 Hz one of ∞).
            double sum = 0, duty = 0, min = double.PositiveInfinity, max = double.NegativeInfinity;
            foreach (var c in cycles) { sum += c.PeriodSamples; duty += c.DutyCycle; min = Math.Min(min, c.PeriodSamples); max = Math.Max(max, c.PeriodSamples); }
            double mean = sum / n;
            MeanPeriod = mean / sampleRate;
            MeanFrequency = sampleRate / mean;   // not 1/MeanPeriod, which lost it at extreme rates as Cycle.Frequency did
            MeanDutyCycle = duty / n;
            PeakToPeakJitter = (max - min) / sampleRate;
            double ss = 0;
            foreach (var c in cycles) ss += (c.PeriodSamples - mean) * (c.PeriodSamples - mean);
            PeriodStandardDeviation = n > 1 ? Math.Sqrt(ss / (n - 1)) / sampleRate : 0;
            double c2c = 0;
            for (int i = 1; i < n; i++) { double d = cycles[i].PeriodSamples - cycles[i - 1].PeriodSamples; c2c += d * d; }
            CycleToCycleJitter = n > 1 ? Math.Sqrt(c2c / (n - 1)) / sampleRate : 0;
        }

        /// <summary>The individual cycles — a series to feed control charts or capability analysis.</summary>
        public IReadOnlyList<Cycle> Cycles { get; }

        /// <summary>The crossing level used.</summary>
        public double Level { get; }

        public double MeanPeriod { get; }
        public double MeanFrequency { get; }

        /// <summary>Standard deviation of the periods (RMS period jitter).</summary>
        public double PeriodStandardDeviation { get; }

        public double PeakToPeakJitter { get; }

        /// <summary>RMS of the differences between consecutive periods.</summary>
        public double CycleToCycleJitter { get; }

        public double MeanDutyCycle { get; }
    }

    /// <summary>
    /// Splits a periodic capture into cycles and measures each one — period, frequency, high time, duty cycle, extremes —
    /// so run-to-run variation (jitter, drift) can be analysed as a series rather than summarised away. Cycles are bounded
    /// by rising crossings of a level (by default the midpoint between the capture's extremes), located with linear
    /// interpolation between samples, and a hysteresis band rejects the extra crossings noise would otherwise add on a
    /// slow edge: an edge counts only once the signal has been beyond the band on one side and then clears it on the other,
    /// so a runt pulse that crosses the level without clearing the band is not an edge. Partial cycles at either end are
    /// dropped. Samples must be finite.
    /// </summary>
    public static class CycleMeasurements
    {
        // samples[i] · 2^600, read on demand.
        private sealed class ScaledUp : IReadOnlyList<double>
        {
            private readonly IReadOnlyList<double> _source;
            public ScaledUp(IReadOnlyList<double> source) { _source = source; }
            public int Count => _source.Count;
            public double this[int index] => ScaleUp(_source[index]);
            public IEnumerator<double> GetEnumerator() { for (int i = 0; i < _source.Count; i++) yield return this[i]; }
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        }

        // x·2^600, exactly: a subnormal x from its integer mantissa, as multiplying one cost a microcode assist (a capture near
        // 2^-1040 took 5 times as long as one near 1e-300, round 374).
        private static double ScaleUp(double x)
        {
            if (!(Math.Abs(x) < 2.2250738585072014E-308) || x == 0) return x * Up;   // 2^-1022
            long bits = BitConverter.DoubleToInt64Bits(x), mantissa = bits & 0xFFFFFFFFFFFFFL;
            return (bits < 0 ? -mantissa : mantissa) * 2.0501330894674953E-143;        // 2^-474: 2^-1074 times 2^600
        }

        /// <param name="samples">The capture.</param>
        /// <param name="sampleRate">Samples per second.</param>
        /// <param name="level">Crossing level (default: midpoint of the minimum and maximum).</param>
        /// <param name="hysteresis">Half-width of the band around <paramref name="level"/>, as a fraction of the capture's range (default 10%). The band is clipped to the capture's minimum and maximum.</param>
        public static CycleStatistics Measure(IReadOnlyList<double> samples, double sampleRate, double? level = null, double hysteresis = 0.1)
        {
            if (samples is null) throw new ArgumentNullException(nameof(samples));
            if (!(sampleRate > 0) || double.IsInfinity(sampleRate)) throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, "Sample rate must be positive and finite.");
            if (level is double given && (double.IsNaN(given) || double.IsInfinity(given))) throw new ArgumentOutOfRangeException(nameof(level), given, "Level must be finite.");
            if (!(hysteresis >= 0 && hysteresis < 0.5)) throw new ArgumentOutOfRangeException(nameof(hysteresis), hysteresis, "Hysteresis must be in [0, 0.5).");
            double min = double.PositiveInfinity, max = double.NegativeInfinity;
            for (int i = 0; i < samples.Count; i++)
            {
                double x = samples[i];
                if (double.IsNaN(x) || double.IsInfinity(x)) throw new ArgumentException($"samples[{i}] is {x}; samples must be finite.", nameof(samples));
                min = Math.Min(min, x);
                max = Math.Max(max, x);
            }
            // After the finiteness check: [NaN, NaN] was measured as no cycles.
            if (samples.Count < 3) return new CycleStatistics(Array.Empty<Cycle>(), level ?? double.NaN, sampleRate);
            // A subnormal capture lost bits in every halved level and difference (the default level 2ε for 3ε, and a ±ε
            // square wave gave 0/0 for its crossings, so no cycles): it is measured scaled up by 2^600, which is exact.
            // Crossing times don't depend on scale; the level and the extremes are scaled back.
            double unscale = 1;
            if (Math.Max(-min, max) < Tiny && !(level is double l && !(Math.Abs(l) < Tiny)))
            {
                // A view, not a copy: a copy needed an array as long as the capture, and a longer one threw
                // OutOfMemoryException though nothing else needs an array.
                samples = new ScaledUp(samples);
                min *= Up;
                max *= Up;
                if (level is double l2) level = l2 * Up;
                unscale = Down;
            }
            double lvl = level ?? min / 2 + max / 2;                         // (min + max) / 2 and max − min overflowed
            // Compared exactly: the default level rounds, onto min or max when they are one ulp apart, so a square wave one
            // ulp high gave no cycles.
            Level exact = level is double given2 ? Level.At(given2) : new Level(min, max);
            double band = 2 * hysteresis * (max / 2 - min / 2);

            // Crossing events at fractional sample positions. An edge is armed by the signal going beyond the band on the
            // far side, takes its time from the first level crossing after that, and is committed only when the signal
            // clears the band on the near side; dropping back beyond the far side first discards it (a runt).
            // Kept as a sample index and a fraction, so a period is (j − i) + (fj − fi): positions i + f were rounded to a
            // large index's precision first, and a perfect clock read 8.7e-11 samples of jitter at a million samples.
            var rising = new List<(int I, double F)>();
            var falling = new List<(int I, double F)>();
            // Reaching the band edge counts as clearing it (with a band): strictly, a level whose band edge is the capture's
            // minimum or maximum (level 0.9 on a 0/1 square wave) could never arm or commit, and gave no cycles. With no band,
            // touching the level is still not a crossing.
            // Clipped to the capture: a level within the band of an extreme (0.05 on a 0/1 square wave) could never arm, and
            // a clean square wave gave no cycles.
            double below = Math.Max(lvl - band, min), above = Math.Min(lvl + band, max);
            // Strictly past the level too: rounded, a band narrower than an ulp collapsed onto it, so every sample was Above.
            bool Below(double x) => band > 0 ? x <= below && exact.Side(x) < 0 : exact.Side(x) < 0;
            bool Above(double x) => band > 0 ? x >= above && exact.Side(x) > 0 : exact.Side(x) > 0;
            bool armedRise = Below(samples[0]), armedFall = Above(samples[0]);
            (int I, double F) pendingRise = (0, double.NaN), pendingFall = (0, double.NaN);
            for (int i = 1; i < samples.Count; i++)
            {
                double x = samples[i], prev = samples[i - 1];
                if (armedRise && double.IsNaN(pendingRise.F) && exact.Side(prev) < 0 && exact.Side(x) >= 0) pendingRise = Cross(samples, i, exact);
                if (armedFall && double.IsNaN(pendingFall.F) && exact.Side(prev) > 0 && exact.Side(x) <= 0) pendingFall = Cross(samples, i, exact);
                if (!double.IsNaN(pendingRise.F) && Above(x))
                {
                    rising.Add(pendingRise);
                    pendingRise = (0, double.NaN);
                    armedRise = false;
                }
                if (!double.IsNaN(pendingFall.F) && Below(x))
                {
                    falling.Add(pendingFall);
                    pendingFall = (0, double.NaN);
                    armedFall = false;
                }
                if (Below(x)) { armedRise = true; pendingRise = (0, double.NaN); }
                if (Above(x)) { armedFall = true; pendingFall = (0, double.NaN); }
            }

            var cycles = new List<Cycle>();
            int f = 0;
            for (int r = 0; r + 1 < rising.Count; r++)
            {
                var start = rising[r];
                var end = rising[r + 1];
                while (f < falling.Count && Diff(falling[f], start) <= 0) f++;
                double high = f < falling.Count && Diff(falling[f], end) < 0 ? Diff(falling[f], start) : double.NaN;
                double period = Diff(end, start);
                double cmax = double.NegativeInfinity, cmin = double.PositiveInfinity;
                int first = start.F > 0 ? start.I + 1 : start.I, last = end.F >= 1 ? end.I + 1 : end.I;
                for (int i = first; i <= last && i < samples.Count; i++)
                {
                    cmax = Math.Max(cmax, samples[i]);
                    cmin = Math.Min(cmin, samples[i]);
                }
                cycles.Add(new Cycle((start.I + start.F) / sampleRate, period / sampleRate, high / sampleRate, cmax * unscale, cmin * unscale, period, high, sampleRate));
            }
            return new CycleStatistics(cycles, lvl * unscale, sampleRate);
        }

        private const double Tiny = 9.332636185032189e-302;                                     // 2^-1000
        private static readonly double Up = Math.Pow(2, 600), Down = Math.Pow(2, -600);

        // Fractional index where the segment (i−1, i) crosses `level`, halved so b − a can't overflow. Halves that round to
        // equal (only possible below the subnormal scaling above) count as a crossing at i, not 0/0 = NaN, which dropped it.
        // A segment of samples both below 2^-1000 is taken 2^600 up (exact; the level lies between them): halved as they
        // were, subnormal samples rounded, and [−1, −3ε, 5ε, 1, 1] crossed at 1.5 for 1.375.
        private static (int I, double F) Cross(IReadOnlyList<double> s, int i, Level level)
        {
            double a = s[i - 1], b = s[i];
            double scale = Math.Max(Math.Abs(a), Math.Abs(b)) < Tiny ? Up : 1;
            a *= scale;
            b *= scale;
            double denom = b / 2 - a / 2;
            return denom == 0 ? (i - 1, 1.0) : (i - 1, Math.Min(1, Math.Max(0, level.HalfMinusHalf(a, scale) / denom)));
        }

        // A crossing level kept exactly (PulseMeasurements has the same): S + E is exactly lo + hi, or lo/2 + hi/2 where
        // that overflows, and a sample equal to the rounded sum S is placed by the sign of its rounding error E.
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

            // level·scale/2 − a/2 (a already scaled), for the crossing's fraction.
            public double HalfMinusHalf(double a, double scale)
            {
                double q = _doubled ? 0.25 : 0.5;
                return (_s * scale * q - a / 2) + _e * scale * q;
            }
        }

        // Position x − y in samples: the whole samples and the fractions apart, so neither is rounded to an index first.
        private static double Diff((int I, double F) x, (int I, double F) y) => (x.I - y.I) + (x.F - y.F);
    }
}
