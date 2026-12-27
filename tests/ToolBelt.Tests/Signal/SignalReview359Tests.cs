using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 359 (Signal analysis, twenty-first pass). Each test failed before its fix. The timing
    // tests compare against the same method on an input that never took the slow path, so a loaded machine slows both.
    public sealed class SignalReview359Tests
    {
        private static bool OnFramework => RuntimeInformation.FrameworkDescription.StartsWith(".NET Framework", StringComparison.Ordinal);

        // The slow input against the plain one, timed in turns (the best of three runs each, after one of each to warm up), so a
        // burst of load slows both; three attempts, each side's best over all of them compared once (R387-1, round 389:
        // passing on any one attempt let a burst that slowed only the plain runs pass slow code). Until round 378 each side
        // was timed once, apart.
        private static void CheckFast(Action slow, Action plain, double bound, double slack, string what)
        {
            for (int i = 0; i < 1; i++) { slow(); plain(); }
            string seen = "";
            double a = double.MaxValue, b = double.MaxValue;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                for (int i = 0; i < 3; i++)
                {
                    var watch = Stopwatch.StartNew();
                    slow();
                    a = Math.Min(a, watch.Elapsed.TotalMilliseconds);
                    watch.Restart();
                    plain();
                    b = Math.Min(b, watch.Elapsed.TotalMilliseconds);
                }
                seen += " " + a + "/" + b + " ms";
            }
            if (!(a < bound * b + slack)) throw new CheckFailedException(what + ", slow/plain:" + seen);
        }

        // A list that claims a length without holding it: nothing past the limit is allocated.
        private sealed class Virtual : IReadOnlyList<double>
        {
            public Virtual(int count) { Count = count; }
            public int Count { get; }
            public double this[int index] => 0;
            public IEnumerator<double> GetEnumerator() { for (int i = 0; i < Count; i++) yield return 0; }
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        // ---------- CycleMeasurements.Measure: the subnormal copy ----------

        // A subnormal (here all-zero) capture was copied, scaled by 2^600, into an array as long as the capture: past the
        // runtime's array limit that threw OutOfMemoryException, though nothing else needs an array.
        public void Measure_LongSubnormalCapture_NeedsNoArray()
        {
            int count = OnFramework ? 0x7FF00000 : 0x7FFFFFC8;
            var stats = CycleMeasurements.Measure(new Virtual(count), 1);
            Check.Equal(0, stats.Cycles.Count);
        }

        // The view gives the same cycles as the copy did: a subnormal square wave, against the same wave scaled up by 2^600.
        public void Measure_SubnormalSquareWave_MatchesScaled()
        {
            double eps = double.Epsilon, up = Math.Pow(2, 600);
            var tiny = new double[64];
            var big = new double[64];
            for (int i = 0; i < tiny.Length; i++) { tiny[i] = (i / 4) % 2 == 0 ? -3 * eps : 5 * eps; big[i] = tiny[i] * up; }
            var a = CycleMeasurements.Measure(tiny, 10);
            var b = CycleMeasurements.Measure(big, 10);
            Check.Equal(b.Cycles.Count, a.Cycles.Count);
            Check.True(a.Cycles.Count > 0, "no cycles");
            for (int i = 0; i < a.Cycles.Count; i++)
            {
                Check.Equal(b.Cycles[i].Start, a.Cycles[i].Start);
                Check.Equal(b.Cycles[i].Period, a.Cycles[i].Period);
                Check.Equal(b.Cycles[i].Maximum / up, a.Cycles[i].Maximum);
            }
        }

        // ---------- Convolution: the exact re-sum ----------

        // Each cancelling element was summed again as BigIntegers: a zero-gain kernel over a signal with a DC offset took 20
        // times as long as over the signal without it.
        public void Convolve_CancellingOutputs_AreFast()
        {
            var rng = new Random(359);
            var noise = new double[1000];
            double mean = 0;
            for (int i = 0; i < noise.Length; i++) { noise[i] = rng.NextDouble(); mean += noise[i]; }
            mean /= noise.Length;
            var kernel = new double[noise.Length];
            for (int i = 0; i < kernel.Length; i++) kernel[i] = noise[i] - mean;   // sums to about 0: cancels on DC
            var dc = new double[20000];
            var random = new double[dc.Length];
            for (int i = 0; i < dc.Length; i++) { dc[i] = 1; random[i] = rng.NextDouble() - 0.5; }
            CheckFast(() => Convolution.Convolve(dc, kernel), () => Convolution.Convolve(random, kernel), 6, 100, "cancelling");
        }

        // Convolutions built to cancel (DC against zero-sum kernels, wide exponents, opposite huge terms), against the exact
        // sum: an element whose terms cancel to under 1/2048 of their magnitudes is re-summed exactly, so it is the exact sum
        // rounded once; the rest are within the plain sum's error bound.
        public void Convolve_MatchesExactSum()
        {
            var rng = new Random(3591);
            int cancelled = 0;
            for (int trial = 0; trial < 1500; trial++)
            {
                int na = 1 + rng.Next(40), nb = 1 + rng.Next(40);
                var a = new double[na];
                var b = new double[nb];
                int mode = trial % 3;
                for (int i = 0; i < na; i++)
                    a[i] = mode == 0 ? 1000 + Math.Round(rng.NextDouble() * 64) / 64
                         : mode == 1 ? (rng.NextDouble() - 0.5) * Math.Pow(2, rng.Next(-300, 300))
                         : (rng.Next(2) == 0 ? 1 : -1) * Math.Pow(2, rng.Next(-60, 60)) * (1 + rng.Next(1 << 20));
                double total = 0;
                for (int j = 0; j < nb; j++)
                {
                    b[j] = mode == 1 ? (rng.NextDouble() - 0.5) * Math.Pow(2, rng.Next(-300, 300)) : rng.Next(-1000, 1000) / 8.0;
                    total += b[j];
                }
                if (mode != 1 && nb > 1) b[nb - 1] -= total;                         // whole eighths: exactly zero gain
                var got = Convolution.Convolve(a, b);
                for (int k = 0; k < got.Length; k++)
                {
                    BigInteger sum = BigInteger.Zero, size = BigInteger.Zero;
                    int terms = 0;
                    for (int i = Math.Max(0, k - (nb - 1)); i <= Math.Min(na - 1, k); i++)
                    {
                        BigInteger p = Scaled(a[i]) * Scaled(b[k - i]);
                        sum += p;
                        size += BigInteger.Abs(p);
                        terms++;
                    }
                    double want = RoundExact(sum, -2 * Offset, BigInteger.One);
                    if (size > 2048 * BigInteger.Abs(sum))
                    {
                        cancelled++;
                        if (got[k] != want) throw new CheckFailedException($"trial {trial} element {k} cancels: {got[k]:R} for {want:R}");
                    }
                    else if (Math.Abs(got[k] - want) > 2 * (terms + 1) * 1.1102230246251565E-16 * RoundExact(size, -2 * Offset, BigInteger.One))
                        throw new CheckFailedException($"trial {trial} element {k}: {got[k]:R} for {want:R}");
                }
            }
            Check.True(cancelled > 2000, "only " + cancelled + " cancelling elements");
        }

        // x·2^Offset as an integer, exact for every finite double.
        private const int Offset = 1100;
        private static BigInteger Scaled(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int exp = (int)((bits >> 52) & 0x7FF);
            long man = bits & 0xFFFFFFFFFFFFFL;
            if (exp == 0) exp = 1; else man |= 1L << 52;
            BigInteger m = bits < 0 ? -man : man;
            return m << (exp - 1075 + Offset);
        }

        // num·2^e / den rounded once to the nearest double, ties to even (results in the normal range).
        private static double RoundExact(BigInteger num, int e, BigInteger den)
        {
            if (num.IsZero) return 0;
            bool negative = num.Sign < 0;
            num = BigInteger.Abs(num);
            int shift = 64 - (BitLength(num) - BitLength(den));
            BigInteger q = BigInteger.DivRem(shift >= 0 ? num << shift : num, shift >= 0 ? den : den << -shift, out BigInteger rem);
            int drop = BitLength(q) - 53;
            BigInteger kept = q >> drop, rest = q - (kept << drop), half = BigInteger.One << (drop - 1);
            int c = rest.CompareTo(half);
            if (c == 0 && !rem.IsZero) c = 1;
            if (c > 0 || (c == 0 && !kept.IsEven)) kept += 1;
            int exponent = e - shift + drop;
            double r = (double)kept * Math.Pow(2, exponent / 2) * Math.Pow(2, exponent - exponent / 2);
            return negative ? -r : r;
        }

        private static int BitLength(BigInteger x)
        {
            int n = 0;
            for (; x > ulong.MaxValue; x >>= 64) n += 64;
            for (ulong v = (ulong)x; v != 0; v >>= 1) n++;
            return n;
        }

        // ---------- Resample.ToRate: outputs on input points ----------

        // Each output on an input point was confirmed with BigIntegers: at an equal rate (every output on one) ToRate took
        // 20 times as long as at a rate a hair off.
        public void ToRate_OnGridRates_AreFast()
        {
            var samples = new double[4000000];
            var rng = new Random(3592);
            for (int i = 0; i < samples.Length; i++) samples[i] = rng.NextDouble();
            CheckFast(() => { Resample.ToRate(samples, 1, 1); Resample.ToRate(samples, 2, 1); }, () => Resample.ToRate(samples, 1, 1.0000001),
                12, 50, "on the grid");
            var same = Resample.ToRate(samples, 1, 1);
            var half = Resample.ToRate(samples, 2, 1);
            Check.Equal(samples.Length, same.Length);
            for (int i = 0; i < same.Length; i++) if (same[i] != samples[i]) throw new CheckFailedException("1 → 1 at " + i);
            for (int i = 0; i < half.Length; i++) if (half[i] != samples[2 * i]) throw new CheckFailedException("2 → 1 at " + i);
        }

        // Rates with long mantissas, near the ends of the range and subnormal: the length is round(N·t/s) with a half rounded
        // up, exactly, and each output that lands on an input point is that sample (the samples alternate 0 and 2^40, so a
        // position an ulp off reads far from either).
        public void ToRate_LengthAndOnPointOutputs_MatchExact()
        {
            var rng = new Random(3593);
            int checkedOn = 0;
            for (int trial = 0; trial < 3000; trial++)
            {
                int n = 2 + rng.Next(60);
                var samples = new double[n];
                for (int i = 0; i < n; i++) samples[i] = i % 2 == 0 ? 0 : 1099511627776.0;
                double scale = Math.Pow(2, rng.Next(-1070, 1000));
                double s = (1 + rng.Next(1, 9)) * scale, t = s * (rng.Next(1, 9) / (double)rng.Next(1, 9));
                if (trial % 4 == 0) t = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(t) + rng.Next(-2, 3));
                if (!(s > 0) || !(t > 0) || double.IsInfinity(s) || double.IsInfinity(t)) continue;
                var got = Resample.ToRate(samples, s, t);
                BigInteger ms = Scaled(s), mt = Scaled(t);
                BigInteger length = BigInteger.Max(1, (2 * n * mt + ms) / (2 * ms));
                Check.Equal((int)length, got.Length);
                for (int k = 0; k < got.Length; k++)
                {
                    // output k is at input k·s/t: on input j exactly when k·s = j·t
                    BigInteger j = BigInteger.DivRem(k * ms, mt, out BigInteger rem);
                    if (!rem.IsZero || j >= n) continue;
                    checkedOn++;
                    if (got[k] != samples[(int)j]) throw new CheckFailedException($"trial {trial}: output {k} is on input {j} but gave {got[k]:R}");
                }
            }
            Check.True(checkedOn > 10000, "only " + checkedOn + " outputs on input points");
        }

        // ---------- FrequencyGrid.BinFrequencies: the exact rounding ----------

        // Every bin was rounded through BigInteger comparisons, so the axis took more than twice as long as the FFT it labels.
        public void BinFrequencies_CostLessThanTheFft()
        {
            int n = 1 << 21;
            var signal = new Complex[n];
            for (int i = 0; i < n; i++) signal[i] = new Complex(i % 7, 0);
            CheckFast(() => FrequencyGrid.BinFrequencies(2 * n, 0.1), () => Fft.Forward(signal), 0.6, 100, "bins against the FFT");
        }

        // Every bin k·fs/N, against the exact quotient rounded once, for rates with long mantissas and at the ends of the
        // fast path's range (2^±500) and beyond it.
        public void BinFrequencies_MatchExact()
        {
            var rng = new Random(3594);
            for (int trial = 0; trial < 400; trial++)
            {
                int n = 1 + rng.Next(trial < 200 ? 64 : 5000);
                int e = trial % 5 == 0 ? rng.Next(-1000, 1000) : trial % 5 == 1 ? (rng.Next(2) == 0 ? -500 : 499) + rng.Next(-3, 4) : rng.Next(-40, 40);
                double fs = (1 + rng.NextDouble()) * Math.Pow(2, e);
                if (fs * (n / 2) > 1e300 || fs < 1e-290) continue;
                var got = FrequencyGrid.BinFrequencies(n, fs);
                BigInteger mfs = Scaled(fs);
                for (int k = 0; k < got.Length; k++)
                {
                    double want = RoundExact(k * mfs, -Offset, n);
                    if (got[k] != want) throw new CheckFailedException($"N {n}, fs {fs:R}, bin {k}: {got[k]:R} for {want:R}");
                }
            }
        }

        // ---------- Documented rules, checked ----------

        // A tie between −k and +k goes to −k (the docs said only "nearest zero", which both are).
        public void CrossCorrelationPeak_SymmetricTie_GoesToNegative()
        {
            for (int k = 1; k <= 5; k++)
            {
                var reference = new double[2 * k + 1];
                reference[0] = reference[2 * k] = 1;
                var delayed = new double[2 * k + 1];
                delayed[k] = 1;
                Check.Equal(-k, TimeDelayEstimate.CrossCorrelationPeak(reference, delayed).Lag);
                Check.Equal(-k, TimeDelayEstimate.CrossCorrelationLag(reference, delayed));
            }
        }

        // A record of zeros alone has no crossing, whatever its length.
        public void ZeroCrossing_AllZeros_HasNone()
        {
            for (int n = 1; n <= 9; n++) Check.Equal(0, ZeroCrossing.Find(new double[n]).Count);
        }
    }
}
