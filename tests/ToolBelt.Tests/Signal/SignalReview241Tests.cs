using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    /// <summary>Regressions from review round 241 (signal analysis, fifteenth pass): each test failed before its fix.</summary>
    public sealed class SignalReview241Tests
    {
        private static (BigInteger Mantissa, int Exponent) Decompose(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int be = (int)((bits >> 52) & 0x7FF);
            long f = bits & 0xFFFFFFFFFFFFFL;
            if (be == 0) be = 1; else f |= 1L << 52;
            return (f, be - 1075);
        }

        // Whether got is x·y / n correctly rounded (x, y ≥ 0): |got − exact| ≤ half an ulp, a tie only at an even got.
        private static bool CorrectlyRounded(double x, double y, long n, double got)
        {
            double lo = got == 0 ? 0 : BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(got) - 1);
            double hi = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(got) + 1);
            var (mx, ex) = Decompose(x);
            var (my, ey) = Decompose(y);
            var (mg, eg) = Decompose(got);
            var (ml, el) = Decompose(lo);
            var (mh, eh) = Decompose(hi);
            int e = Math.Min(Math.Min(ex + ey, eg), Math.Min(el, eh)) - 1;
            BigInteger v = (mx * my << (ex + ey - e)), g = (mg << (eg - e)) * n, l = (ml << (el - e)) * n, h = (mh << (eh - e)) * n;
            // 2v against n·(got + neighbour)
            BigInteger up = g + h, down = g + l;
            bool even = (BitConverter.DoubleToInt64Bits(got) & 1) == 0;
            int cu = (2 * v).CompareTo(up), cd = (2 * v).CompareTo(down);
            if (got == 0) return cu < 0 || (cu == 0 && even);
            return (cu < 0 || (cu == 0 && even)) && (cd > 0 || (cd == 0 && even));
        }

        // k·fs / N rounded twice: the Nyquist bin of N = 6 at 0.1 Hz was 0.05000000000000001, not fs/2, and about one bin
        // in five was an ulp off.
        public void BinFrequencies_AreRoundedOnce()
        {
            Check.Equal(0.05, FrequencyGrid.BinFrequencies(6, 0.1)[3]);
            Check.Equal(0.05, FrequencyGrid.BinFrequency(3, 6, 0.1));
            var rng = new Random(2411);
            for (int t = 0; t < 20000; t++)
            {
                int n = 1 + rng.Next(t % 4 == 0 ? 1 << 30 : 5000);
                double fs = (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(-1074, 1024));
                if (double.IsInfinity(fs) || !(fs > 0)) continue;
                int k = rng.Next(n / 2 + 1);
                double got = FrequencyGrid.BinFrequency(k, n, fs);
                Check.True(CorrectlyRounded(k, fs, n, got), $"k {k}, N {n}, fs {fs:R}: {got:R}");
                if (n % 2 == 0 && k == n / 2)
                    Check.Equal(fs / 2, FrequencyGrid.BinFrequency(k, n, fs));
            }
        }

        // The same formula gave the peak's frequency: an uninterpolated peak at the Nyquist bin was not fs/2.
        public void SpectralPeak_FrequencyIsRoundedOnce()
        {
            var (f, _, _) = PeakInterpolation.SpectralPeak(new[] { 0.0, 1, 2, 3 }, 0.1, 6);
            Check.Equal(0.05, f);
            // Exact ties (halfway between two subnormals) go to the even one: 3ε/2 and 5ε/2 both give 2ε.
            foreach (double fs in new[] { 3 * double.Epsilon, 5 * double.Epsilon })
                Check.Equal(2 * double.Epsilon, PeakInterpolation.SpectralPeak(new[] { 0.0, 1 }, fs, 2).Frequency, $"fs {fs:R}");
            var rng = new Random(2412);
            for (int t = 0; t < 5000; t++)
            {
                int n = 8 + rng.Next(2000);
                var mag = new double[n / 2 + 1];
                for (int i = 0; i < mag.Length; i++) mag[i] = rng.NextDouble();
                double fs = (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(-1000, 1024));
                if (double.IsInfinity(fs)) continue;
                var (freq, _, bin) = PeakInterpolation.SpectralPeak(mag, fs, n);
                Check.True(CorrectlyRounded(bin, fs, n, freq), $"bin {bin:R}, N {n}, fs {fs:R}: {freq:R}");
            }
        }

        // Guard for the correction's tie rule in each copy: exact ties whose first estimate x·y/n lands on the odd neighbour
        // (the product rounds first) end on the even one.
        public void ProductQuotient_TiesFromAnOddEstimate_GoToEven()
        {
            var cases = new[] { (4.501607420159814e-16, 2.3951459011910692e-294, 840964324915L, 260L), (3.522356017970907e-15, 3.7009431203600613e-295, 129944532031L, 2030L),
                (3.35755728775311e-15, 1.4160428360158401e-294, 497189547847L, 1936L), (5.605758912619052e-15, 1.1945204647778479e-294, 419410398239L, 3232L) };
            foreach (Type type in new[] { typeof(PeakInterpolation), typeof(FrequencyGrid) })
            {
                var method = type.GetMethod("ProductQuotient", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                Check.NotNull(method, type.Name);
                foreach (var (x, y, n, want) in cases)
                    Check.Equal(want * double.Epsilon, (double)method!.Invoke(null, new object[] { x, y, n })!, $"{type.Name} {x:R}·{y:R}/{n}");
            }
        }

        // ---------- PulseMeasurements, CycleMeasurements: the midpoint level ----------

        private static readonly double U = Math.Pow(2, -52);

        private static double NextUp(double x, int ulps) => BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(x) + ulps);

        // lo/2 + hi/2 rounded onto lo or hi when they are one ulp apart, so one edge was never seen: a pulse one ulp high
        // threw and a square wave of odd-mantissa levels read a duty cycle of 0.
        public void Pulse_OneUlpHigh_IsMeasured()
        {
            double a = 1 + U, b = 1 + 2 * U;
            Check.Equal(2.0, PulseMeasurements.PulseWidth(new[] { 1, 1, 1 + U, 1 + U, 1 }, 1));
            Check.Equal(2.0, PulseMeasurements.PulseWidth(new[] { a, a, b, b, a }, 1));
            Check.Equal(0.5, PulseMeasurements.DutyCycle(new[] { a, b, a, b }));
            Check.Equal(0.5, PulseMeasurements.DutyCycle(new[] { 1, 1 + U, 1, 1 + U }));
            // Near MaxValue, where lo + hi overflows and the halves are summed.
            double m = double.MaxValue, md = NextUp(m, -1);
            Check.Equal(0.5, PulseMeasurements.DutyCycle(new[] { md, m, md, m }));
            Check.Equal(2.0, PulseMeasurements.PulseWidth(new[] { md, md, m, m, md }, 1));
        }

        public void Cycles_SquareWaveOneUlpHigh_AreFound()
        {
            double a = 1 + U, b = 1 + 2 * U;
            foreach (var (lo, hi) in new[] { (1.0, 1 + U), (a, b) })
                foreach (double h in new[] { 0.1, 0.0 })
                {
                    var wave = new[] { lo, hi, lo, hi, lo, hi, lo, hi };
                    var stats = CycleMeasurements.Measure(wave, 1, null, h);
                    Check.Equal(3, stats.Cycles.Count, $"{lo:R}/{hi:R}, hysteresis {h}");
                    Check.Equal(2.0, stats.Cycles[0].Period);
                    Check.Equal(0.5, stats.Cycles[0].DutyCycle);
                }
        }

        // Guard: a band narrower than the level's ulp collapses onto it, and a sample exactly at the level clears neither side,
        // so a runt to the level is not an edge.
        public void Cycles_RuntsToTheLevel_UnderANarrowBand_AreNotEdges()
        {
            var high = new[] { 0, 1, 0.5, 1, 0, 1, 0.5, 1, 0, 1, 0.5, 1, 0 };
            var stats = CycleMeasurements.Measure(high, 1, 0.5, 1e-20);
            Check.Equal(2, stats.Cycles.Count);
            Check.Equal(0.75, stats.Cycles[0].DutyCycle);
            var low = new double[high.Length];
            for (int i = 0; i < high.Length; i++) low[i] = 1 - high[i];
            stats = CycleMeasurements.Measure(low, 1, 0.5, 1e-20);
            Check.Equal(2, stats.Cycles.Count);
            Check.Equal(0.25, stats.Cycles[0].DutyCycle);
        }

        // Guard: a sample whose double overflows still lies above a level summed without halving (lo + hi finite).
        public void Pulse_SamplesPastHalfMaxValue_AreOnTheirSide()
        {
            double m = double.MaxValue, h = m / 2;
            Check.Equal(2.0, PulseMeasurements.PulseWidth(new[] { -h, -h, 0.75 * m, 0.75 * m, -h }, 1));
            Check.Equal(0.5, PulseMeasurements.DutyCycle(new[] { -0.75 * m, h, -0.75 * m, h }));
        }

        // Guard: Hampel with a window mostly +∞ or −∞ has a MAD of 0, so a finite sample there is an outlier.
        public void Hampel_InfiniteMajority_ReplacesTheFiniteSample()
        {
            foreach (double inf in new[] { double.PositiveInfinity, double.NegativeInfinity })
            {
                double[] got = Hampel.Filter(new[] { inf, 1, inf, inf, 2, inf }, 1, 3);
                Check.Equal(inf, got[1]);
                Check.Equal(inf, got[4]);
                Check.Equal(2, Hampel.CountOutliers(new[] { inf, 1, inf, inf, 2, inf }, 1, 3));
            }
        }

        // Guard: spans whose length is a power of two (or one more) reach their top rank.
        public void MedianFilter_PowerOfTwoSpans_ReachTheTopRank()
        {
            for (int k = 1; k <= 11; k++)
                foreach (int n in new[] { 1 << k, (1 << k) + 1 })
                    foreach (int w in new[] { 1, 3 })
                    {
                        var x = new double[n];
                        for (int i = 0; i < n; i++) x[i] = i;
                        double[] got = MedianFilter.Apply(x, w);
                        for (int i = 0; i < n; i++)
                            Check.True(Same(MedianOf(SortedWindow(x, i, w / 2)), got[i]), $"n {n}, w {w}, i {i}: {got[i]:R}");
                    }
        }

        // Guard: the gain of a window whose sum overflows by more than its length is still found.
        public void CoherentGain_AllMaxValue_IsMaxValue()
        {
            double m = double.MaxValue;
            Check.Equal(m, Window.CoherentGain(new[] { m, m, m, m }));
            Check.Equal(-m, Window.CoherentGain(new[] { -m, -m, -m }));
        }

        // Guard: two-level waves a few ulps apart, at all scales and both signs, are measured as square waves.
        public void Levels_FewUlpsApart_AreSeen()
        {
            var rng = new Random(2413);
            for (int t = 0; t < 4000; t++)
            {
                double lo = (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(-1000, 1023)) * (rng.Next(2) == 0 ? 1 : -1);
                double hi = NextUp(lo, (lo > 0 ? 1 : -1) * (1 + rng.Next(4)));
                if (hi < lo) (lo, hi) = (hi, lo);
                if (double.IsInfinity(hi) || double.IsInfinity(lo)) continue;
                var wave = new[] { lo, hi, lo, hi, lo, hi, lo, hi };
                Check.Equal(0.5, PulseMeasurements.DutyCycle(wave), $"{lo:R} {hi:R}");
                Check.Equal(3, CycleMeasurements.Measure(wave, 1, null, 0).Cycles.Count, $"{lo:R} {hi:R}");
                Check.Equal(3, CycleMeasurements.Measure(wave, 1).Cycles.Count, $"{lo:R} {hi:R}");
            }
        }

        // ---------- Window ----------

        // Once the plain sum overflowed each entry was divided by n, and each rounded: [M, M, −M, −M⁻, 0] gave 4.99e291 for
        // the exact 2^971/5.
        public void CoherentGain_CancellingNearMaxValue_IsExact()
        {
            double m = double.MaxValue, md = NextUp(m, -1), ulp = Math.Pow(2, 971);
            Check.Equal(ulp / 5, Window.CoherentGain(new[] { m, m, -m, -md, 0 }));
            Check.Equal(2 * ulp / 6, Window.CoherentGain(new[] { m, m, -md, -md, 0, 0 }));
        }

        // A plain sum lost a cancelling window's result: [1, 1, −(1 − 2^-53) ×2, 0] summed to 2^-53 for 2^-52, so the gain
        // was half and the bandwidth 4× off; dividing by the largest entry rounded each entry too.
        public void CancellingWindows_AreSummedExactly()
        {
            double d = 1 - Math.Pow(2, -53);
            var w = new[] { 1, 1, -d, -d, 0 };
            Check.Equal(Math.Pow(2, -52) / 5, Window.CoherentGain(w));
            double enbw = Window.EquivalentNoiseBandwidth(w), want = 5 * (2 + 2 * d * d) / Math.Pow(2, -104);
            Check.True(Math.Abs(enbw / want - 1) < 1e-15, $"{enbw:R} for {want:R}");
            // The same window at MaxValue: [M, M, −M⁻, −M⁻, 0] is (2 − 2^-52)·2^1023 times [1, 1, −r, −r, 0], r = 1 − 2^-53.
            double m = double.MaxValue, md = NextUp(m, -1);
            enbw = Window.EquivalentNoiseBandwidth(new[] { m, m, -md, -md, 0 });
            Check.True(Math.Abs(enbw / want - 1) < 1e-15, $"{enbw:R} for {want:R}");
        }

        // ---------- MedianFilter, Hampel ----------

        private static long Key(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            return bits >= 0 ? bits : bits ^ long.MaxValue;
        }

        private static double Midpoint(double a, double b)
        {
            if (double.IsInfinity(a) || double.IsInfinity(b)) return 0.5 * (a + b);
            const double Half = 9007199254740992.0, Up = 18014398509481984.0, Big = 9.9792015476736e291;
            if (Math.Abs(a) < Big && Math.Abs(b) < Big) return (a * Half + b * Half) / Up;
            return 0.5 * a + 0.5 * b;
        }

        private static List<double> SortedWindow(double[] x, int i, int half)
        {
            var w = new List<double>();
            for (long j = Math.Max(0, (long)i - half); j <= Math.Min(x.Length - 1, (long)i + half); j++) if (!double.IsNaN(x[j])) w.Add(x[j]);
            w.Sort((p, q) => Key(p).CompareTo(Key(q)));
            return w;
        }

        private static double MedianOf(List<double> w) => w.Count == 0 ? double.NaN : w.Count % 2 != 0 ? w[w.Count / 2] : Midpoint(w[w.Count / 2 - 1], w[w.Count / 2]);

        private static double RandomSample(Random rng)
        {
            switch (rng.Next(12))
            {
                case 0: return double.NaN;
                case 1: return 0.0;
                case 2: return -0.0;
                case 3: return rng.Next(2) == 0 ? double.PositiveInfinity : double.NegativeInfinity;
                default: return rng.Next(-6, 7) / 4.0;
            }
        }

        private static bool Same(double a, double b) => BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b) || (double.IsNaN(a) && double.IsNaN(b));

        // Guard for the rank window: bit for bit the naive median (NaN left out, −0 before +0), across block boundaries.
        public void MedianFilter_MatchesTheNaiveMedian()
        {
            var rng = new Random(2414);
            for (int t = 0; t < 300; t++)
            {
                int n = rng.Next(t % 10 == 0 ? 2500 : 60);
                var x = new double[n];
                for (int i = 0; i < n; i++) x[i] = RandomSample(rng);
                int w = t % 7 == 0 ? int.MaxValue : 2 * rng.Next(t % 3 == 0 ? 1500 : 20) + 1;
                double[] got = MedianFilter.Apply(x, w);
                for (int i = 0; i < n; i++)
                {
                    double want = MedianOf(SortedWindow(x, i, w / 2));
                    Check.True(Same(want, got[i]), $"n {n}, w {w}, i {i}: {got[i]:R} for {want:R}");
                }
            }
        }

        private static bool NaiveOutlier(double x, double median, double mad, double nSigmas)
        {
            double deviation = Math.Abs(x - median);
            if (nSigmas == 0) return deviation > 0;
            double threshold = nSigmas * (1.4826 * mad);
            if (!double.IsInfinity(deviation) && !double.IsInfinity(threshold) && !double.IsNaN(threshold)) return deviation > threshold;
            if (double.IsInfinity(x) || double.IsInfinity(median) || double.IsInfinity(mad)) return deviation > threshold;
            return Math.Abs(x / 4 - median / 4) > nSigmas * (1.4826 * (mad / 4));
        }

        // Guard: Hampel against a naive median and MAD (each window sorted), infinite medians and NaN included.
        public void Hampel_MatchesTheNaiveFilter()
        {
            var rng = new Random(2415);
            for (int t = 0; t < 300; t++)
            {
                int n = rng.Next(t % 10 == 0 ? 2500 : 60);
                var x = new double[n];
                for (int i = 0; i < n; i++) x[i] = RandomSample(rng);
                int h = t % 7 == 0 ? int.MaxValue : 1 + rng.Next(t % 3 == 0 ? 1500 : 20);
                double ns = rng.Next(4) * 0.75;
                double[] got = Hampel.Filter(x, h, ns);
                int replaced = 0;
                for (int i = 0; i < n; i++)
                {
                    var w = SortedWindow(x, i, h);
                    double want = x[i];
                    if (w.Count > 0)
                    {
                        double median = MedianOf(w);
                        var dev = new List<double>();
                        foreach (double v in w) dev.Add(v == median ? 0 : Math.Abs(v - median));
                        dev.Sort();
                        double mad = MedianOf(dev);
                        if (double.IsNaN(x[i]) ? !double.IsNaN(median) : NaiveOutlier(x[i], median, mad, ns)) { want = median; replaced++; }
                    }
                    Check.True(Same(want, got[i]), $"n {n}, h {h}, nσ {ns}, i {i}: {got[i]:R} for {want:R}");
                }
                Check.Equal(replaced, Hampel.CountOutliers(x, h, ns));
            }
        }

        // A sorted array moved O(w) values per slide: 15 s for 400,000 samples with a window of 200,001, 16 s for Hampel with
        // a half-window of 100,000. Timed in processor time: on a busy machine the wall clock passed 6 s with the fix in place.
        public void WideWindows_AreNotQuadratic()
        {
            var rng = new Random(2416);
            var x = new double[400_000];
            for (int i = 0; i < x.Length; i++) x[i] = rng.NextDouble();
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            TimeSpan Cpu() { process.Refresh(); return process.TotalProcessorTime; }
            TimeSpan start = Cpu();
            MedianFilter.Apply(x, 200_001);
            double median = (Cpu() - start).TotalSeconds;
            start = Cpu();
            Hampel.Filter(x, 100_000);
            double hampel = (Cpu() - start).TotalSeconds;
            Check.True(median < 6 && hampel < 6, $"median {median:F2} s, Hampel {hampel:F2} s of processor time");
        }
    }
}
