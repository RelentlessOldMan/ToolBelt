using System;
using System.Diagnostics;
using System.Numerics;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 363 (Signal analysis, twenty-fifth pass). Each test failed before its fix. The timing
    // tests time the slow and the plain input in turns, so a burst of load slows both.
    public sealed class SignalReview363Tests
    {
        // The best of five runs of each, in turns, after three of each to warm up: (slow, plain) in ms.
        private static (double, double) TimePair(Action slow, Action plain)
        {
            for (int i = 0; i < 3; i++) { slow(); plain(); }
            double a = double.MaxValue, b = double.MaxValue;
            for (int i = 0; i < 5; i++)
            {
                var watch = Stopwatch.StartNew();
                slow();
                a = Math.Min(a, watch.Elapsed.TotalMilliseconds);
                watch.Restart();
                plain();
                b = Math.Min(b, watch.Elapsed.TotalMilliseconds);
            }
            return (a, b);
        }

        // Five attempts, each side's best over all of them compared once: load only slows code, and passing on any one
        // attempt let a burst that slowed only the plain runs pass slow code (R387-1, round 389). With three of the best of
        // three, Quantize_SubnormalCentres_AreFast failed once in a full verify on a machine short of memory (round 365).
        private static void CheckFast(Action slow, Action plain, double bound, double slack, string what)
        {
            string seen = "";
            double a = double.MaxValue, b = double.MaxValue;
            for (int attempt = 0; attempt < 5; attempt++)
            {
                var (x, y) = TimePair(slow, plain);
                a = Math.Min(a, x);
                b = Math.Min(b, y);
                seen += " " + x + "/" + y + " ms";
            }
            if (!(a < bound * b + slack)) throw new CheckFailedException(what + ", slow/plain:" + seen);
        }

        // ---------- Spectrum.Amplitude: subnormal amplitudes ----------

        // A tiny bin's magnitude was rounded to 53 bits and then divided, two roundings: ((2^27 + 1)ε, ε) at N = 4 gave
        // 67108864ε for 67108865ε (the magnitude rounded to 2^27 + 1 exactly, a tie that went to even).
        public void Amplitude_SubnormalBin_RoundsOnce()
        {
            var fft = new Complex[4];
            fft[1] = new Complex(134217729 * double.Epsilon, double.Epsilon);
            Check.Equal(67108865 * double.Epsilon, Spectrum.Amplitude(fft)[1]);
            // exact midpoints go to even: |(3ε, 4ε)|/2 = 2.5ε and |(9ε, 12ε)|/2 = 7.5ε
            fft[1] = new Complex(3 * double.Epsilon, 4 * double.Epsilon);
            Check.Equal(2 * double.Epsilon, Spectrum.Amplitude(fft)[1]);
            fft[1] = new Complex(9 * double.Epsilon, -12 * double.Epsilon);
            Check.Equal(8 * double.Epsilon, Spectrum.Amplitude(fft)[1]);
        }

        // Subnormal amplitudes of bins with parts from 1 to 2^52 units of ε, many on or beside a midpoint, at even and odd
        // lengths (interior and edge bins), against |X|/divisor rounded once to the multiples of ε.
        public void Amplitude_SubnormalBins_MatchExact()
        {
            var rng = new Random(363);
            int checkedBins = 0;
            for (int trial = 0; trial < 400; trial++)
            {
                int n = 1 + rng.Next(12);
                var fft = new Complex[n];
                for (int k = 0; k < n; k++)
                {
                    long a = (long)(Math.Pow(2, rng.NextDouble() * 52)), b;
                    switch (rng.Next(3))
                    {
                        case 0: b = rng.Next(1 << 20); break;                // a near-tie when a is odd and b small
                        case 1: b = (long)(Math.Pow(2, rng.NextDouble() * 52)); break;
                        default: b = rng.Next(3); break;
                    }
                    if (rng.Next(2) == 0) a = -a;
                    fft[k] = new Complex(a * double.Epsilon, b * double.Epsilon);
                }
                double[] got = Spectrum.Amplitude(fft);
                for (int k = 0; k < got.Length; k++)
                {
                    bool edge = k == 0 || (n % 2 == 0 && k == n / 2);
                    BigInteger d2 = edge ? 2 * n : n;                          // twice the divisor
                    double want = Rounded(Units(fft[k].Real), Units(fft[k].Imaginary), d2);
                    if (want >= 2.2250738585072014E-308) continue;          // a normal amplitude rounds twice, as at any size
                    checkedBins++;
                    if (got[k] != want) throw new CheckFailedException($"trial {trial} bin {k} of {n}: {got[k]:R} for {want:R}");
                }
            }
            Check.True(checkedBins > 1000, "only " + checkedBins + " bins");
        }

        // A spectrum of subnormal amplitudes costs about what the old single division did on the same bins (subnormal
        // arithmetic is slow in itself): the exact midpoint test is only for bins near a midpoint, not every bin.
        public void Amplitude_SubnormalBins_AreFast()
        {
            var rng = new Random(3631);
            int n = 1 << 20;
            var tiny = new Complex[n];
            for (int k = 0; k < n; k++)
                tiny[k] = new Complex((rng.NextDouble() - 0.5) * 1e-310, (rng.NextDouble() - 0.5) * 1e-310);
            double up = Math.Pow(2, 600), sink = 0;
            var old = new double[n / 2 + 1];
            CheckFast(() => Spectrum.Amplitude(tiny), () =>
            {
                for (int k = 0; k < old.Length; k++)
                    old[k] = new Complex(tiny[k].Real * up, tiny[k].Imaginary * up).Magnitude / (n * 0.5 * up);
                sink += old[1];
            }, TinyBound, 3, "Amplitude of subnormal bins");
            Check.True(!double.IsNaN(sink), "sink");
        }

        // ---------- Quantizer: subnormal centres ----------

        // A subnormal centre was refused by the double path: every Quantize over [0, 1e-310] went exact, 20 to 30 times as
        // long as over [−1, 1].
        public void Quantize_SubnormalCentres_AreFast()
        {
            var rng = new Random(363);
            var unit = new double[200000];
            for (int i = 0; i < unit.Length; i++) unit[i] = rng.NextDouble();
            foreach (var (min, max) in new[] { (0.0, 1e-310), (-1e-310, 1e-310), (0.0, 4e-308) })
            {
                var tiny = new Quantizer(16, min, max);
                var plain = new Quantizer(16, -1, 1);
                var inTiny = new double[unit.Length];
                var inPlain = new double[unit.Length];
                for (int i = 0; i < unit.Length; i++) { inTiny[i] = min + unit[i] * (max - min); inPlain[i] = 2 * unit[i] - 1; }
                CheckFast(() => tiny.Quantize(inTiny), () => plain.Quantize(inPlain), 4, 5, "[" + min + ", " + max + "]");
            }
        }

        // The centres against min + (code + ½)·(max − min)/2ᴺ worked exactly in units of ε and rounded once.
        public void Quantize_SubnormalCentres_MatchExact()
        {
            var rng = new Random(3631);
            int subnormal = 0;
            for (int trial = 0; trial < 300; trial++)
            {
                int bits = rng.Next(1, 13);
                double scale = new[] { 1e-310, 1e-315, 4e-308, 3e-320 }[trial % 4];
                double min = trial % 3 == 0 ? 0 : -rng.NextDouble() * scale, max = rng.NextDouble() * scale + double.Epsilon * (1 << 14);
                if (!(max > min)) continue;
                Quantizer q;
                try { q = new Quantizer(bits, min, max); }
                catch (ArgumentOutOfRangeException) { continue; }
                BigInteger a = SignedUnits(min), b = SignedUnits(max);
                for (int i = 0; i < 40; i++)
                {
                    double v = min + rng.NextDouble() * (max - min);
                    int code = q.Code(v);
                    BigInteger num = (a << (bits + 1)) + (2 * (BigInteger)code + 1) * (b - a);
                    double want = RoundUnits(num, bits + 1), got = q.Quantize(v);
                    if (Math.Abs(want) < 2.2250738585072014e-308) subnormal++;
                    if (BitConverter.DoubleToInt64Bits(got) != BitConverter.DoubleToInt64Bits(want))
                        throw new CheckFailedException("bits " + bits + " [" + min.ToString("R") + ", " + max.ToString("R") + "] code " + code + ": " + got.ToString("R") + " for " + want.ToString("R"));
                }
            }
            Check.True(subnormal > 3000, "only " + subnormal + " subnormal centres");
        }

        private static BigInteger SignedUnits(double x) => x < 0 ? -Units(x) : Units(x);

        // num·2^-shift·ε rounded once to the nearest double, half to even.
        private static double RoundUnits(BigInteger num, int shift)
        {
            if (num.IsZero) return 0;
            BigInteger n = BigInteger.Abs(num);
            int length = 0;
            for (BigInteger t = n; !t.IsZero; t >>= 1) length++;
            int drop = Math.Max(shift, length - 53);
            BigInteger q = n >> drop, rem = n - (q << drop), half = BigInteger.One << (drop - 1);
            if (rem > half || (rem == half && !q.IsEven)) q++;
            double r = (double)q * double.Epsilon * Math.Pow(2, drop - shift);
            return num.Sign < 0 ? -r : r;
        }

        // ---------- CycleMeasurements: subnormal samples beside normal ones ----------

        // Halved as they were, subnormal neighbours rounded: [−1, −3ε, 5ε, 1, 1] crossed 0 at 1.5 for 1.375 (−3ε/2 and
        // 5ε/2 each rounded to even), and the high time was 3 for 3.125.
        public void Measure_SubnormalNeighbours_CrossExactly()
        {
            double e = double.Epsilon;
            var cycle = new[] { -1, -3 * e, 5 * e, 1, 1 };
            var samples = new double[15];
            for (int i = 0; i < 15; i++) samples[i] = cycle[i % 5];
            var stats = CycleMeasurements.Measure(samples, 1, 0);
            Check.Equal(1.375, stats.Cycles[0].Start);
            Check.Equal(6.375, stats.Cycles[1].Start);
            Check.Equal(3.125, stats.Cycles[0].HighTime);
            // at a subnormal level, (2ε + 3ε)/8ε of the way
            stats = CycleMeasurements.Measure(samples, 1, 2 * e);
            Check.Equal(1.625, stats.Cycles[0].Start);
            Check.Equal(6.625, stats.Cycles[1].Start);
        }

        // ---------- PeakInterpolation.SpectralPeak: a frequency at double.MaxValue ----------

        // x·(y/n) rounded y/n first: the last bin of fftLength 6 at a rate of MaxValue (3·MaxValue/6) gave ∞ for
        // MaxValue/2.
        public void SpectralPeak_MaxValueFrequency_IsFinite()
        {
            var (frequency, _, bin) = PeakInterpolation.SpectralPeak(new double[] { 0, 1, 2, 3 }, double.MaxValue, 6);
            Check.Equal(3.0, bin);
            Check.Equal(double.MaxValue / 2, frequency);
            (frequency, _, _) = PeakInterpolation.SpectralPeak(new double[] { 0, 1, 2, 3, 4, 5, 6 }, double.MaxValue, 12);
            Check.Equal(double.MaxValue / 2, frequency);
            // 6·MaxValue/6 and 2·MaxValue/2 are MaxValue; 3·MaxValue/2 is ∞
            (frequency, _, _) = PeakInterpolation.SpectralPeak(new double[] { 0, 1, 2, 3, 4, 5, 6 }, double.MaxValue, 6, bin: 6);
            Check.Equal(double.MaxValue, frequency);
            (frequency, _, _) = PeakInterpolation.SpectralPeak(new double[] { 0, 1, 2 }, double.MaxValue, 2, bin: 2);
            Check.Equal(double.MaxValue, frequency);
            (frequency, _, _) = PeakInterpolation.SpectralPeak(new double[] { 0, 1, 2, 3 }, double.MaxValue, 2, bin: 3);
            Check.Equal(double.PositiveInfinity, frequency);
        }

        // ---------- Signed zero ----------

        // A −0 or a negative sum that rounds to 0 came back +0.
        public void Convolve_NegativeZero_KeepsSign()
        {
            CheckNegativeZero(Convolution.Convolve(new[] { -1e-300 }, new[] { 1e-300 })[0], "−1e-300 ∗ 1e-300");
            CheckNegativeZero(Convolution.Convolve(new[] { -0.0 }, new[] { 1.0 })[0], "−0 ∗ 1");
            var both = Convolution.Convolve(new[] { -0.0, -0.0 }, new[] { 1.0 });
            CheckNegativeZero(both[0], "[−0, −0] ∗ 1 [0]");
            CheckNegativeZero(both[1], "[−0, −0] ∗ 1 [1]");
            // 2^-500·2^-580 − 2^-500·2^-580·(1 + 2^-52) = −2^-1132
            double x = Math.Pow(2, -500), y = Math.Pow(2, -580), y1 = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(y) + 1);
            CheckNegativeZero(Convolution.Convolve(new[] { x, -x }, new[] { y1, y })[1], "a cancelling tiny sum");
            CheckNegativeZero(Convolution.Convolve(new[] { x, -x, 1 }, new[] { y1, y })[1], "a cancelling tiny sum beside 1");
            CheckNegativeZero(Convolution.Convolve(new[] { -0.0, 1 }, new[] { 1.0 })[0], "[−0, 1] ∗ 1");
            // 2^-1027 − 2^-1081 − 2^-1027 = −2^-1081, whose plain sum 2^600 up loses the middle term and cancels to +0
            double p500 = Math.Pow(2, -500), p527 = Math.Pow(2, -527);
            CheckNegativeZero(Convolution.Convolve(new[] { p500, -Math.Pow(2, -540), -p500 }, new[] { p527, Math.Pow(2, -541), p527 })[2], "a lost negative term");
            Check.True(BitConverter.DoubleToInt64Bits(Convolution.Convolve(new[] { 1.0, -1.0 }, new[] { 1.0, 1.0 })[1]) == 0, "1 − 1 is +0");
            Check.True(BitConverter.DoubleToInt64Bits(Convolution.Convolve(new[] { -0.0, 0.0 }, new[] { 1.0, 1.0 })[1]) == 0, "−0 + 0 is +0");
        }

        public void Mean_NegativeZero_KeepsSign()
        {
            CheckNegativeZero(Resample.Decimate(new[] { -0.0, -0.0 }, 2)[0], "Decimate [−0, −0]");
            CheckNegativeZero(Window.CoherentGain(new[] { -0.0 }), "CoherentGain [−0]");
            CheckNegativeZero(Window.CoherentGain(new[] { -0.0, -0.0, -0.0 }), "CoherentGain [−0 ×3]");
            Check.True(BitConverter.DoubleToInt64Bits(Window.CoherentGain(new[] { -0.0, 0.0 })) == 0, "−0 + 0 is +0");
            Check.True(BitConverter.DoubleToInt64Bits(Resample.Decimate(new[] { 0.0, -0.0 }, 2)[0]) == 0, "0 + −0 is +0");
        }

        private static void CheckNegativeZero(double x, string what) =>
            Check.True(BitConverter.DoubleToInt64Bits(x) == long.MinValue, what + ": " + x.ToString("R") + (x == 0 ? " (+0)" : ""));

        // ---------- Window.CoherentGain and Resample.Decimate: the mean's bound ----------

        // The errors' plain sum had a bound that grew as the square of the length: [2^60, 1, …, 1, −2^60] (every 1 lost
        // to the sum and kept as an error) went exact at any length, 30 times as long.
        public void Mean_LostOnes_AreFast()
        {
            int n = 1 << 16;
            var lost = new double[n];
            var ones = new double[n];
            for (int i = 0; i < n; i++) { lost[i] = 1; ones[i] = 1; }
            lost[0] = Math.Pow(2, 60);
            lost[n - 1] = -Math.Pow(2, 60);
            Check.Equal((n - 2) / (double)n, Window.CoherentGain(lost));
            Check.Equal((n - 2) / (double)n, Resample.Decimate(lost, n)[0]);
            CheckFast(() => Window.CoherentGain(lost), () => Window.CoherentGain(ones), 4, 1, "CoherentGain");
            // lost values that don't sum exactly (whole ones Decimate settled as an exact midpoint)
            var rng = new Random(3632);
            for (int i = 1; i < n - 1; i++) lost[i] = 0.5 + 0.5 * rng.NextDouble();
            CheckFast(() => Window.CoherentGain(lost), () => Window.CoherentGain(ones), 4, 1, "CoherentGain, random");
            // Decimate's exact mean is a fast accumulator, about twice the plain time at 2^20 (the fixed code about 1)
            int big = 1 << 20;
            var lostBig = new double[big];
            var onesBig = new double[big];
            for (int i = 0; i < big; i++) { lostBig[i] = 0.5 + 0.5 * rng.NextDouble(); onesBig[i] = 1; }
            lostBig[0] = Math.Pow(2, 60);
            lostBig[big - 1] = -Math.Pow(2, 60);
            CheckFast(() => Resample.Decimate(lostBig, big), () => Resample.Decimate(onesBig, big), 1.6, 0.5, "Decimate, random");
        }


        // The bound: the fixed code measured about 1 (every bin through the midpoint test measured 2.3).
        private const double TinyBound = 1.6;

        private static BigInteger Units(double x) => new BigInteger(Math.Abs(x) / double.Epsilon);

        // √(a² + b²)·2/d2 rounded to a whole number, half to even, times ε: the integer square root sets the floor.
        private static double Rounded(BigInteger a, BigInteger b, BigInteger d2)
        {
            BigInteger x = 4 * (a * a + b * b);                             // (2|X|)², |X| in units of ε
            BigInteger f = Isqrt(x / (d2 * d2));                            // ⌊2|X|/d2⌋
            BigInteger mid = (2 * f + 1) * d2;
            int c = (4 * x).CompareTo(mid * mid);
            BigInteger g = c < 0 || (c == 0 && f.IsEven) ? f : f + 1;
            return (double)g * double.Epsilon;
        }

        private static BigInteger Isqrt(BigInteger x)
        {
            if (x.IsZero) return 0;
            BigInteger r = new BigInteger(Math.Sqrt((double)x)) + 2;
            while (r * r > x) r = (r + x / r) / 2;
            while ((r + 1) * (r + 1) <= x) r++;
            return r;
        }
    }
}
