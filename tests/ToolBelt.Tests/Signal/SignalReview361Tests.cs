using System;
using System.Diagnostics;
using System.Numerics;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 361 (Signal analysis, twenty-third pass). Each test failed before its fix. The timing
    // tests time the slow and the plain input in turns, so a burst of load slows both.
    public sealed class SignalReview361Tests
    {
        // The best of three runs of each, in turns, after two of each to warm up: (slow, plain) in ms.
        private static (double, double) TimePair(Action slow, Action plain)
        {
            for (int i = 0; i < 2; i++) { slow(); plain(); }
            double a = double.MaxValue, b = double.MaxValue;
            for (int i = 0; i < 3; i++)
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

        // Three attempts, each side's best over all of them compared once: load only slows code, and passing on
        // any one attempt let a burst that slowed only the plain runs pass slow code (R387-1, round 389).
        private static void CheckFast(Action slow, Action plain, double bound, double slack, string what)
        {
            string seen = "";
            double a = double.MaxValue, b = double.MaxValue;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                var (x, y) = TimePair(slow, plain);
                a = Math.Min(a, x);
                b = Math.Min(b, y);
                seen += " " + x + "/" + y + " ms";
            }
            if (!(a < bound * b + slack)) throw new CheckFailedException(what + ", slow/plain:" + seen);
        }

        // ---------- Resample.Decimate: every block's mean rounded once ----------

        // Only blocks that cancelled below 2^-20 of their magnitude (or overflowed) were averaged exactly; the rest took a
        // plain sum and one correction pass. Blocks that cancelled to just above the threshold were up to 2^20 ulps off
        // ([−0.1, 0, −0.1, −524288, 0, 0, 524288, 3] by 8 gave 0.3500000000167347 for 0.35, while the same block times
        // 2^1004 overflowed, went exact and gave 0.35·2^1004), and ordinary blocks a few ulps ([1, 0.1, 0, 0, −1] by 5 gave
        // 0.020000000000000018).
        public void Decimate_EveryFiniteBlock_IsTheExactMeanRoundedOnce()
        {
            Check.Equal(0.35, Resample.Decimate(new[] { -0.1, 0, -0.1, -524288, 0, 0, 524288, 3 }, 8)[0]);
            Check.Equal(0.02, Resample.Decimate(new[] { 1, 0.1, 0, 0, -1 }, 5)[0]);
            var rng = new Random(3611);
            for (int trial = 0; trial < 6000; trial++)
            {
                int factor = 2 + rng.Next(trial % 5 == 0 ? 300 : 10);
                var block = new double[factor];
                switch (trial % 3)
                {
                    case 0:                                                 // ordinary samples
                        for (int j = 0; j < factor; j++) block[j] = rng.NextDouble() * 2 - 0.6;
                        break;
                    case 1:                                                 // a cancelling pair over small members, the sum 2^-30 to 2^-5 of the pair
                        for (int j = 0; j < factor; j++) block[j] = rng.NextDouble() - 0.3;
                        if (factor > 2)
                        {
                            double big = Math.Pow(2, rng.Next(5, 30)) * (1 + rng.NextDouble());
                            block[0] = big;
                            block[factor - 1] = -big;
                        }
                        break;
                    default:                                                // members spread over many octaves
                        for (int j = 0; j < factor; j++) block[j] = (rng.Next(2) == 0 ? 1 : -1) * (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(-60, 60));
                        break;
                }
                // the same block at a random scale (exact, short of overflow and the subnormals), the mean scaled with it
                int k = rng.Next(-900, 900);
                for (int j = 0; j < factor; j++) block[j] *= Math.Pow(2, k);
                if (Array.Exists(block, x => double.IsInfinity(x) || (x != 0 && Math.Abs(x) < 1e-290))) continue;
                double got = Resample.Decimate(block, factor)[0];
                BigInteger sum = BigInteger.Zero;
                foreach (double x in block) sum += Scaled(x);
                double want = Nearest(sum, -Offset, factor);
                if (!Same(got, want)) throw new CheckFailedException($"trial {trial} (factor {factor}, scale 2^{k}): {got:R} for {want:R}");
            }
            // Subnormal means (k + 1/3)ε and (k + 2/3)ε with k from 2^51: settled at 2^600 they round to (k + 1/2)ε, a tie
            // when scaled back, so they must go exact (a mean scaled back below 2^-422 is never kept).
            for (int trial = 0; trial < 400; trial++)
            {
                long k = (1L << 51) + (long)(rng.NextDouble() * ((1L << 52) - 2 - (1L << 51)));
                double a = k * double.Epsilon, b = (k + 1) * double.Epsilon, sign = trial % 2 == 0 ? 1 : -1;
                double[] block = trial % 4 < 2 ? new[] { sign * a, sign * a, sign * b } : new[] { sign * a, sign * b, sign * b };
                BigInteger sum = BigInteger.Zero;
                foreach (double x in block) sum += Scaled(x);
                double want = Nearest(sum, -Offset, 3), got = Resample.Decimate(block, 3)[0];
                if (!Same(got, want)) throw new CheckFailedException($"subnormal mean of {k}ε ×{block.Length}: {got:R} for {want:R}");
            }
        }

        // Blocks whose mean was under 2^-900 were all left to the exact mean, 3 to 14 times as long as the same signal at 1;
        // they are settled at 2^600 times the samples. (A guard for the round's fix: before it such blocks took the plain sum.)
        public void Decimate_TinyBlocks_AreFast()
        {
            var rng = new Random(3612);
            var plain = new double[2_000_000];
            var tiny = new double[plain.Length];
            for (int i = 0; i < plain.Length; i++) { plain[i] = rng.NextDouble() - 0.3; tiny[i] = plain[i] * 1e-280; }
            foreach (int factor in new[] { 2, 8 })
                CheckFast(() => Resample.Decimate(tiny, factor), () => Resample.Decimate(plain, factor), TinyMeanBound, 10, "factor " + factor);
        }

        // ---------- Quantizer: the checks in doubles for every range ----------

        // The checks in doubles needed min and max themselves within 2^±400, so a range of ±1e125 or ±1e-125 sent every
        // value to BigIntegers: Quantize took 12 to 33 times as long as over [−1, 1], Code on the edges 9 times. They now
        // work in a frame scaled by a power of two.
        public void Quantizer_RangesOutside2To400_AreFast()
        {
            var rng = new Random(3613);
            var unit = new double[200000];
            for (int i = 0; i < unit.Length; i++) unit[i] = rng.Next(-32768, 32768) / 32768.0 + (i % 2 == 0 ? 0 : rng.NextDouble() / 32768);
            var q = new Quantizer(16);
            foreach (double scale in new[] { 1e125, 1e-125, 1e300, 1e-150 })
            {
                var wide = new Quantizer(16, -scale, scale);
                var scaled = new double[unit.Length];
                for (int i = 0; i < unit.Length; i++) scaled[i] = unit[i] * scale;
                CheckFast(() => wide.Quantize(scaled), () => q.Quantize(unit), RangeBound, 10, "Quantize over ±" + scale);
                long sink = 0;
                CheckFast(() => { foreach (double x in scaled) sink += wide.Code(x); }, () => { foreach (double x in unit) sink += q.Code(x); }, RangeBound, 10, "Code over ±" + scale);
            }
        }

        // Code against the exact bin and Quantize against the exact centre rounded once, over ranges whose ends lie
        // outside 2^±400 (as far as the subnormals and double.MaxValue), with ends of very different sizes (the frame
        // works only when both fit), and values that do not scale exactly into the frame (tiny beside the range).
        public void Quantizer_ScaledFrame_MatchesExact()
        {
            var rng = new Random(3614);
            int doubtful = 0;
            for (int trial = 0; trial < 3000; trial++)
            {
                int bits = 1 + rng.Next(trial % 3 == 0 ? 30 : 16);
                int e = trial % 4 == 0 ? rng.Next(-1074, 1023) : (rng.Next(2) == 0 ? rng.Next(400, 1020) : rng.Next(-1070, -400));
                double top = (1 + rng.NextDouble()) * Math.Pow(2, e);
                // the smaller end 2^-430 to 1 times the larger, or 0, either side; or a few ε, which the frame takes to 0
                double other = trial % 6 == 0 ? 0 : (rng.Next(2) == 0 ? 1 : -1) * top * (rng.NextDouble() + 0.5) * Math.Pow(2, -rng.Next(0, 430));
                if (trial % 6 == 1) other = (rng.Next(2) == 0 ? 1 : -1) * rng.Next(1, 1000) * double.Epsilon;
                if (double.IsInfinity(top) || double.IsInfinity(other)) continue;
                double min = Math.Min(-top, other), max = Math.Max(-top, other);
                if (rng.Next(2) == 0) { min = Math.Min(top, other); max = Math.Max(top, other); }
                if (!(max > min)) continue;
                Quantizer q;
                try { q = new Quantizer(bits, min, max); }
                catch (ArgumentException) { continue; }
                BigInteger lo = Scaled(min), range = Scaled(max) - lo, levels = BigInteger.One << bits;
                for (int t = 0; t < 30; t++)
                {
                    long c = (long)(rng.NextDouble() * (double)levels);
                    double v = Nearest(lo * levels + c * range, -Offset, levels);
                    if (t % 5 == 0) v = (rng.Next(2) == 0 ? 1 : -1) * (t % 10 == 0 ? rng.Next(1, 5) * double.Epsilon : Math.Pow(2, rng.Next(-1074, -900)));
                    else v = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(v) + rng.Next(-2, 3));
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    BigInteger offset = (Scaled(v) - lo) * levels;
                    BigInteger want = offset.Sign < 0 ? 0 : BigInteger.Min(levels - 1, offset / range);
                    if (BigInteger.Abs(offset - c * range) < range) doubtful++;
                    int got = q.Code(v);
                    if (got != want) throw new CheckFailedException($"[{min:R}, {max:R}] at {bits} bits: Code({v:R}) {got} for {want}");
                    double centre = Nearest(2 * levels * lo + (2 * want + 1) * range, -Offset, 2 * levels);
                    if (!Same(q.Quantize(v), centre)) throw new CheckFailedException($"[{min:R}, {max:R}] at {bits} bits: Quantize({v:R}) for {centre:R}");
                }
            }
            Check.True(doubtful > 30000, "only " + doubtful + " values beside an edge");
        }

        // ---------- FrequencyGrid ----------

        // Every bin at a subnormal rate (and any bin whose frequency is subnormal, as a third are at 6e-308) went to
        // BigInteger comparisons: BinFrequencies took 8 to 20 times as long as at 48 kHz. Such a bin is now one 128-bit
        // integer quotient.
        public void BinFrequencies_SubnormalBins_AreFast()
        {
            foreach (double rate in new[] { 1e-310, 3e-320, 3e-308, 6e-308 })
                CheckFast(() => FrequencyGrid.BinFrequencies(1 << 20, rate), () => FrequencyGrid.BinFrequencies(1 << 20, 48000), SubnormalBinBound, 10, "BinFrequencies at " + rate);
        }

        // NearestBin decided every bin with two BigInteger comparisons of f·2N against (2b ± 1)·fs, 12 to 15 times as long
        // as a BinFrequency call. Most are now decided in doubles.
        public void NearestBin_IsFast()
        {
            var rng = new Random(3616);
            var f = new double[1000000];
            for (int i = 0; i < f.Length; i++) f[i] = rng.NextDouble() * 24000;
            long sink = 0;
            CheckFast(() => { foreach (double x in f) sink += FrequencyGrid.NearestBin(x, 4100, 48000); },
                      () => { for (int i = 0; i < f.Length; i++) sink += (long)FrequencyGrid.BinFrequency(i % 2051, 4100, 48000); }, NearestBinBound, 10, "NearestBin");
        }

        // BinFrequency against k·fs/N rounded once, at rates from the subnormals to 2^-900 (where bins are subnormal or
        // near it) and around 2^±900 (the ends of the range the doubles decide).
        public void BinFrequency_TinyRates_MatchExact()
        {
            var rng = new Random(3617);
            for (int trial = 0; trial < 20000; trial++)
            {
                int n = trial % 3 == 0 ? 1 << rng.Next(1, 31) : rng.Next(1, int.MaxValue);
                double rate = trial % 4 == 0 ? rng.Next(1, 1 << 30) * double.Epsilon
                    : (1 + rng.NextDouble()) * Math.Pow(2, trial % 4 == 1 ? rng.Next(-1074, -990) : trial % 4 == 2 ? rng.Next(-990, -890) : rng.Next(890, 1023));
                if (!(rate > 0) || double.IsInfinity(rate)) continue;
                int k = trial % 5 == 0 ? n / 2 : rng.Next(0, n / 2 + 1);
                double want = Nearest(k * Scaled(rate), -Offset, n);
                double got = FrequencyGrid.BinFrequency(k, n, rate);
                if (!Same(got, want)) throw new CheckFailedException($"BinFrequency({k}, {n}, {rate:R}) {got:R} for {want:R}");
            }
        }

        // NearestBin against the exact nearest centre, for frequencies on, beside and between the midpoints f·2N = (2b ± 1)·fs,
        // at rates and frequencies inside, at the ends of, and outside the range the doubles decide, negative included.
        public void NearestBin_MatchesExact()
        {
            var rng = new Random(3618);
            int beside = 0;
            for (int trial = 0; trial < 60000; trial++)
            {
                int n = trial % 3 == 0 ? 1 << rng.Next(1, 31) : rng.Next(1, int.MaxValue);
                int e = trial % 4 == 0 ? rng.Next(-1074, 1000) : trial % 4 == 1 ? rng.Next(-930, -870) : trial % 4 == 2 ? rng.Next(870, 930) : rng.Next(-30, 30);
                double rate = (1 + rng.NextDouble()) * Math.Pow(2, e);
                if (!(rate > 0) || double.IsInfinity(rate)) continue;
                int max = n / 2;
                long b = trial % 7 == 0 ? max : rng.Next(0, max + 1);
                double f = Nearest((2 * b + 1) * Scaled(rate), -Offset, 2L * n);
                if (trial % 9 == 0) f = -f;
                else if (trial % 9 == 1) f = rng.NextDouble() * rate;
                else f = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(f) + rng.Next(-2, 3));
                if (double.IsNaN(f) || double.IsInfinity(f)) continue;
                BigInteger twice = Scaled(f) * 2 * n, r = Scaled(rate);
                // the nearest b: the count of midpoints (2j + 1)·fs at or below f·2N, clamped to 0..N/2
                BigInteger want = twice.Sign < 0 ? 0 : BigInteger.Min(max, (twice + r) / (2 * r));
                if (BigInteger.Abs(twice - (2 * b + 1) * r) < r) beside++;
                int got = FrequencyGrid.NearestBin(f, n, rate);
                if (got != want) throw new CheckFailedException($"NearestBin({f:R}, {n}, {rate:R}) {got} for {want}");
            }
            Check.True(beside > 30000, "only " + beside + " frequencies beside a midpoint");
        }

        // ---------- Hampel: huge values beside tiny ones ----------

        // A window holding values near the subnormal range was scaled up by 2^k with k kept below 999 − log2(largest), so
        // one value from 2^399 up left the tiny ones on (or near) the subnormal grid, where 1.4826·2ε rounds to 3ε: in
        // [2^1000, −2ε, −2ε, 0, 3ε, 0, 0, 2ε, −2^1000] the 3ε was kept. Graded against the same record with the tiny values
        // scaled by 2^600 and each huge one replaced by a normal stand-in of the same sign (never half of any window, so
        // the median and MAD come from the tiny values and the decisions cannot tell the difference).
        public void Hampel_HugeBesideTiny_MatchesScaledRecord()
        {
            var rng = new Random(3619);
            double up = Math.Pow(2, 600);
            int flagged = 0;
            for (int trial = 0; trial < 4000; trial++)
            {
                int h = rng.Next(2, 6), n = rng.Next(5, 40);
                double nSigmas = trial % 5 == 0 ? 0 : new[] { 0.5, 1, 2, 3, 1e3 }[rng.Next(5)];
                var a = new double[n];
                var b = new double[n];
                for (int j = 0; j < n; j++)
                {
                    a[j] = trial % 3 == 0 ? rng.Next(-8, 9) * double.Epsilon
                         : (rng.Next(-8, 9) + (trial % 3 == 1 ? 0 : rng.NextDouble())) * Math.Pow(2, rng.Next(-1074, -950));
                    b[j] = a[j] * up;
                }
                // at most one spike in any 2h + 1 consecutive samples
                for (int j = rng.Next(0, 2 * h + 1); j < n; j += 2 * h + 1 + rng.Next(0, 3))
                {
                    double sign = rng.Next(2) == 0 ? 1 : -1;
                    a[j] = sign * (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(399, 1023));
                    b[j] = sign * Math.Pow(2, 700);
                }
                // a replacement is the scaled one divided back (which may round onto the sample itself, so the decisions are
                // compared by the counts)
                double[] fa = Hampel.Filter(a, h, nSigmas), fb = Hampel.Filter(b, h, nSigmas);
                for (int j = 0; j < n; j++)
                {
                    bool spike = Math.Abs(b[j]) == Math.Pow(2, 700), cb = !Same(fb[j], b[j]);
                    double want = cb ? fb[j] / up : a[j];
                    if (spike ? !cb || !Same(fa[j], fb[j] / up) : !Same(fa[j], want))
                        throw new CheckFailedException($"trial {trial} (h {h}, nσ {nSigmas}): sample {j} ({a[j]:R}) became {fa[j]:R} for {want:R}");
                    if (cb) flagged++;
                }
                int count = Hampel.CountOutliers(a, h, nSigmas), scaled = Hampel.CountOutliers(b, h, nSigmas);
                if (count != scaled) throw new CheckFailedException($"trial {trial} (h {h}, nσ {nSigmas}): {count} outliers for {scaled}");
            }
            Check.True(flagged > 20000, "only " + flagged + " replaced");
        }

        // Windows the 2^600 scale cannot serve: one mostly 2^1000 (its median overflows, so it is worked at scale 1 and the
        // ε is replaced by 2^1000, not ∞), one whose spike 2^424 overflows (worked at scale 1, the spike 7·2^421 from the
        // median is kept under a threshold of 7.5·2^421 and replaced under 6.5·2^421), and one whose MAD overflows.
        public void Hampel_ScaledWindowLimits()
        {
            double h = Math.Pow(2, 1000), e = double.Epsilon;
            double[] mostlyHuge = Hampel.Filter(new[] { h, h, h, e, h, h, h }, 3, 3);
            Check.Equal(h, mostlyHuge[3]);
            double m = Math.Pow(2, 421), d = Math.Pow(2, 400), spike = Math.Pow(2, 424);
            double nSigmas = 7.5 * Math.Pow(2, 21) / 1.4826;
            double[] kept = Hampel.Filter(new[] { e, m - d, m, spike, m, m + d, m + d }, 3, nSigmas);
            Check.Equal(spike, kept[3]);
            // a MAD that overflows at 2^600 (half the window beyond 2^424) while the sample tested stays finite: 2^423 is
            // 2^-7 of the MAD 2^430 from the median ε, past a threshold of 0.001 σ
            double big = Math.Pow(2, 430);
            double[] madOver = Hampel.Filter(new[] { -big, -big, e, Math.Pow(2, 423), 0, big, big }, 3, 0.001);
            Check.Equal(e, madOver[3]);
            // just past the threshold, it is replaced
            double[] replaced = Hampel.Filter(new[] { e, m - d, m, spike, m, m + d, m + d }, 3, 6.5 * Math.Pow(2, 21) / 1.4826);
            Check.Equal(m, replaced[3]);
        }

        // ---------- Window gains: sums that cancel ----------

        // The compensated sum dropped what its correction term's own sum rounded away: [2^200, 2^100, 1, −2^100, −2^200]
        // summed to 0, so CoherentGain was 0 for 0.2 and EquivalentNoiseBandwidth threw "sums to zero". Graded against the
        // exact sums over windows of terms spread over hundreds of octaves that cancel in pairs around a small rest.
        public void WindowGains_CancellingSums_MatchExact()
        {
            Check.Equal(0.2, Window.CoherentGain(new[] { Math.Pow(2, 200), Math.Pow(2, 100), 1, -Math.Pow(2, 100), -Math.Pow(2, 200) }));
            Check.Equal(5 * (2 * Math.Pow(2, 400) + 2 * Math.Pow(2, 200) + 1),
                Window.EquivalentNoiseBandwidth(new[] { Math.Pow(2, 200), Math.Pow(2, 100), 1, -Math.Pow(2, 100), -Math.Pow(2, 200) }));
            var rng = new Random(3620);
            for (int trial = 0; trial < 20000; trial++)
            {
                int pairs = rng.Next(1, 6), n = 2 * pairs + rng.Next(1, 4);
                int top = trial % 3 == 0 ? rng.Next(-1000, 1000) : rng.Next(-300, 300);
                var w = new double[n];
                for (int j = 0; j < pairs; j++)
                {
                    double v = (1 + rng.NextDouble()) * Math.Pow(2, top - rng.Next(0, 120));
                    w[2 * j] = v;
                    w[2 * j + 1] = trial % 2 == 0 ? -v : -BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(v) + rng.Next(-3, 4));
                }
                for (int j = 2 * pairs; j < n; j++) w[j] = (rng.NextDouble() - 0.3) * Math.Pow(2, top - rng.Next(0, 200));
                for (int j = n - 1; j > 0; j--) { int k = rng.Next(j + 1); double t = w[j]; w[j] = w[k]; w[k] = t; }
                if (Array.Exists(w, v => double.IsNaN(v) || double.IsInfinity(v))) continue;   // an underflowed v stepped down
                BigInteger sum = 0, squares = 0;
                foreach (double v in w) { sum += Scaled(v); squares += Scaled(v) * Scaled(v); }
                double mean = Nearest(sum, -Offset, n);
                // the plain sum's quotient: within an ulp of the mean (the sum and the division each rounded once)
                double gain = Window.CoherentGain(w);
                if (!(Math.Abs(gain - mean) <= UlpOf(mean))) throw new CheckFailedException($"trial {trial}: gain {gain:R} for {mean:R}");
                if (sum.IsZero) continue;
                double want = Nearest(n * squares, 0, sum * sum);
                double got = Window.EquivalentNoiseBandwidth(w);
                if (!(Math.Abs(got - want) <= 4 * UlpOf(want))) throw new CheckFailedException($"trial {trial}: bandwidth {got:R} for {want:R}");
            }
        }

        private static double UlpOf(double x) => Math.Abs(BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(Math.Abs(x)) + 1) - Math.Abs(x));

        // ---------- PhaseUnwrap.Wrap past 2^40 ----------

        // Angles past 2^40 skipped the reduction in doubles and went to a BigInteger remainder of up to 2,200 bits: 1e15
        // rad took 13 times as long as 2e6 rad, angles up to 2^1023 60 times. They are now reduced against a window of
        // 1/(2π)'s bits.
        public void Wrap_HugeAngles_AreFast()
        {
            var rng = new Random(3621);
            var mid = new double[1000000];
            var huge = new double[mid.Length];
            for (int i = 0; i < mid.Length; i++)
            {
                mid[i] = (rng.NextDouble() - 0.5) * 2e6;
                huge[i] = (rng.NextDouble() - 0.5) * Math.Pow(2, rng.Next(41, 1023));
            }
            double sink = 0;
            CheckFast(() => { foreach (double x in huge) sink += PhaseUnwrap.Wrap(x); }, () => { foreach (double x in mid) sink += PhaseUnwrap.Wrap(x); }, HugeWrapBound, 10, "Wrap past 2^40");
        }

        // Wrap against the exact remainder modulo 2π (Machin's π to 1,400 bits) rounded once, for angles from 2^40 to
        // double.MaxValue: random ones, every mantissa pattern's ends, and the neighbours of 6381956970095103·2^797, the
        // double nearest a multiple of π/2.
        public void Wrap_HugeAngles_MatchExactRemainder()
        {
            var rng = new Random(3622);
            BigInteger twoPi = TwoPi(1400);
            var angles = new System.Collections.Generic.List<double> { double.MaxValue, -double.MaxValue, Math.Pow(2, 40), Math.Pow(2, 53) - 1 };
            double worst = 6381956970095103 * Math.Pow(2, 797);
            for (int d = -20; d <= 20; d++) angles.Add(BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(worst) + d));
            for (int trial = 0; trial < 60000; trial++)
            {
                double a = (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(40, 1023));
                if (trial % 7 == 0) a = BitConverter.Int64BitsToDouble((BitConverter.DoubleToInt64Bits(a) & ~0xFFFFFFFFFFFFFL) | (trial % 14 == 0 ? 0 : 0xFFFFFFFFFFFFFL));
                angles.Add(rng.Next(2) == 0 ? a : -a);
            }
            foreach (double angle in angles)
            {
                if (double.IsInfinity(angle)) continue;
                BigInteger r = BigInteger.Remainder(Scaled(angle) << (1400 - Offset), twoPi);
                if (r > twoPi / 2) r -= twoPi;
                else if (r < -(twoPi / 2)) r += twoPi;
                double want = Nearest(r, -1400, BigInteger.One);
                if (want <= -Math.PI || want > Math.PI) want = Math.PI;
                double got = PhaseUnwrap.Wrap(angle);
                if (!Same(got, want)) throw new CheckFailedException($"Wrap({angle:R}): {got:R} for {want:R}");
            }
        }

        // Angles within about 2^-50 of a multiple of 2π (relatively), where the reduction cancels some 50 bits and the low
        // bits of the window of 1/(2π) count: for each exponent, the convergents q of 2^e/(2π)'s fraction with q in
        // [2^52, 2^53) give the angle q·2^e, nearer a multiple of 2π than any other mantissa there.
        public void Wrap_NearMultiplesOfTwoPi_MatchExactRemainder()
        {
            BigInteger twoPi = TwoPi(1400);
            int found = 0;
            for (int e = -12; e <= 971; e++)
            {
                // the fraction of 2^e/(2π) to 2^-300
                BigInteger num = (BigInteger.One << (e + 1400 + 300)) / twoPi, den = BigInteger.One << 300;
                num %= den;
                BigInteger q0 = 0, q1 = 1, a = den, b = num;                  // the continued fraction of num/den
                while (!b.IsZero && q1 < (BigInteger.One << 53))
                {
                    BigInteger t = a / b, r = a % b, q2 = t * q1 + q0;
                    BigInteger q = q1;
                    if (q >= (BigInteger.One << 52))
                    {
                        foreach (long d in new long[] { -1, 0, 1 })
                        {
                            long mantissa = (long)q + d;
                            if (mantissa >= 1L << 53) continue;
                            double angle = mantissa * Math.Pow(2, e);
                            foreach (double x in new[] { angle, -angle })
                            {
                                BigInteger rem = BigInteger.Remainder(Scaled(x) << (1400 - Offset), twoPi);
                                if (rem > twoPi / 2) rem -= twoPi;
                                else if (rem < -(twoPi / 2)) rem += twoPi;
                                double want = Nearest(rem, -1400, BigInteger.One);
                                if (want <= -Math.PI || want > Math.PI) want = Math.PI;
                                double got = PhaseUnwrap.Wrap(x);
                                if (!Same(got, want)) throw new CheckFailedException($"Wrap({x:R}): {got:R} for {want:R}");
                            }
                        }
                        found++;
                    }
                    a = b; b = r; q0 = q1; q1 = q2;
                }
            }
            Check.True(found > 600, "only " + found + " convergents");
        }

        // 2π·2^bits rounded, from π = 16·atan(1/5) − 4·atan(1/239) with 64 guard bits.
        private static BigInteger TwoPi(int bits)
        {
            BigInteger one = BigInteger.One << (bits + 64);
            BigInteger pi = 16 * Atan(5, one) - 4 * Atan(239, one);
            return (2 * pi + (BigInteger.One << 63)) >> 64;
        }

        private static BigInteger Atan(int x, BigInteger one)
        {
            BigInteger power = one / x, sum = power;
            for (int n = 1; !power.IsZero; n++)
            {
                power /= x * x;
                sum += (n % 2 == 0 ? 1 : -1) * (power / (2 * n + 1));
            }
            return sum;
        }

        // Measured ratios, slow input to plain: tiny means 1.4 to 1.6 (2.9 to 3.3 with every one exact); ranges outside
        // 2^±400 about 1 (9 to 33 before); bins at a subnormal rate 1.5 (5.5 without the early integer
        // quotient, 19 before); NearestBin 2.8 BinFrequency calls (12
        // to 15 before); Wrap past 2^40 about 1 (60 before).
        private const double TinyMeanBound = 2.3, RangeBound = 3, SubnormalBinBound = 3, NearestBinBound = 5, HugeWrapBound = 3;

        private static bool Same(double x, double y) => BitConverter.DoubleToInt64Bits(x) == BitConverter.DoubleToInt64Bits(y) || (x == 0 && y == 0);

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

        // num·2^e / den (den > 0) rounded once to the nearest double, ties to even, subnormals and overflow included.
        private static double Nearest(BigInteger num, int e, BigInteger den)
        {
            if (num.IsZero) return 0;
            bool negative = num.Sign < 0;
            num = BigInteger.Abs(num);
            // top: the exponent of the value's leading bit
            int top = BitLength(num) - BitLength(den) + e;
            if ((num << Math.Max(0, -(top - e))) < (den << Math.Max(0, top - e))) top--;
            if (top > 1023) return negative ? double.NegativeInfinity : double.PositiveInfinity;
            int ulp = Math.Max(top - 52, -1074), shift = e - ulp;               // value / 2^ulp = num·2^shift / den
            BigInteger q = BigInteger.DivRem(shift >= 0 ? num << shift : num, shift >= 0 ? den : den << -shift, out BigInteger rem);
            BigInteger twice = 2 * rem, d = shift >= 0 ? den : den << -shift;
            int c = twice.CompareTo(d);
            if (c > 0 || (c == 0 && !q.IsEven)) q += 1;
            double r = (double)q * Math.Pow(2, ulp / 2) * Math.Pow(2, ulp - ulp / 2);
            return negative ? -r : r;
        }

        private static int BitLength(BigInteger x)
        {
            int n = 0;
            for (; x > ulong.MaxValue; x >>= 64) n += 64;
            for (ulong v = (ulong)x; v != 0; v >>= 1) n++;
            return n;
        }
    }
}
