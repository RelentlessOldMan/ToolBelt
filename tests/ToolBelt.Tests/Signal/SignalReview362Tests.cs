using System;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 362 (Signal analysis, twenty-fourth pass). Each test failed before its fix. The timing
    // tests time the slow and the plain input in turns, so a burst of load slows both.
    public sealed class SignalReview362Tests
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

        // ---------- Window gains ----------

        // CoherentGain rounded the compensated sum and then divided, two roundings: Hann of 5 sums to 2 − 2^-53 and gave 0.4
        // for 0.39999999999999997, and about one window in eight was an ulp off. Graded against the exact mean rounded once,
        // for windows near 1 and scaled near the subnormals and near overflow.
        public void CoherentGain_IsTheMeanRoundedOnce()
        {
            Check.True(Same(0.39999999999999997, Window.CoherentGain(Window.Create(WindowType.Hann, 5))), "Hann of 5");
            var rng = new Random(3621);
            int off = 0;
            for (int trial = 0; trial < 20000; trial++)
            {
                int n = 1 + rng.Next(trial % 4 == 0 ? 200 : 12);
                var w = new double[n];
                double scale = trial % 5 == 0 ? Math.Pow(2, rng.Next(-1074, -900)) : trial % 5 == 1 ? Math.Pow(2, rng.Next(900, 1010)) : 1;
                for (int i = 0; i < n; i++)
                {
                    double v = trial % 3 == 0 ? rng.NextDouble() : rng.Next(0, 1 << 20) / 1048576.0 + rng.NextDouble() * 1e-12;
                    w[i] = v * scale;
                }
                BigInteger sum = BigInteger.Zero;
                foreach (double v in w) sum += Scaled(v);
                double want = Nearest(sum, -Offset, n), got = Window.CoherentGain(w);
                double plain = 0;
                foreach (double v in w) plain += v;
                if (!Same(plain / n, want)) off++;
                if (!Same(got, want)) throw new CheckFailedException($"trial {trial}: CoherentGain {got:R} for {want:R}");
            }
            Check.True(off > 500, "only " + off + " windows where a plain mean is off");
        }

        // A window whose sum cancelled to under 2^-600 of its terms was summed exactly and the sum made a double scaled by
        // 2^-600, where it underflowed to 0: [2^500, −2^500, 2^-500] was refused as summing to zero (its bandwidth is ∞).
        public void EquivalentNoiseBandwidth_TinyExactSum_IsNotZero()
        {
            Check.Equal(double.PositiveInfinity, Window.EquivalentNoiseBandwidth(new[] { Math.Pow(2, 500), -Math.Pow(2, 500), Math.Pow(2, -500) }));
            var rng = new Random(3622);
            for (int trial = 0; trial < 3000; trial++)
            {
                double big = (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(-400, 500));
                double small = (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(-1074, 0)) * big * Math.Pow(2, -rng.Next(0, 40));
                if (!(small > 0)) continue;
                var w = new[] { big, -big, small };
                // 3·(2·big² + small²) / small² = 6·(big/small)² + 3
                double ratio = big / small, want = 6 * ratio * ratio + 3;
                double got = Window.EquivalentNoiseBandwidth(w);
                if (double.IsInfinity(want) ? !double.IsInfinity(got) : !(Math.Abs(got - want) <= 1e-13 * want))
                    throw new CheckFailedException($"[{big:R}, −, {small:R}]: {got:R} for {want:R}");
            }
        }

        // ---------- Hilbert.InstantaneousFrequency at tiny rates ----------

        // sampleRate / 2π was rounded to the subnormal grid first: at 3ε every frequency came out 0. Graded against the same
        // signal at the rate times 2^600 (normal there), scaled back by 2^-600, rounded once.
        public void InstantaneousFrequency_TinyRates_MatchScaled()
        {
            var rng = new Random(3623);
            var x = new double[64];
            for (int i = 0; i < x.Length; i++) x[i] = Math.Cos(0.37 * i) + 0.1 * Math.Sin(1.3 * i);
            for (int trial = 0; trial < 200; trial++)
            {
                double rate = trial % 2 == 0 ? rng.Next(1, 1000) * double.Epsilon : (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(-1022, -900));
                var got = Hilbert.InstantaneousFrequency(x, rate);
                var reference = Hilbert.InstantaneousFrequency(x, rate * Math.Pow(2, 600));
                for (int i = 0; i < got.Length; i++)
                {
                    double want = reference[i] * Math.Pow(2, -600);
                    // scaled back onto the subnormal grid the reference is rounded a second time, so it may be a step (ε) off
                    // the frequency rounded once (round 364; SignalReview364Tests grades these against the exact value)
                    bool step = Math.Abs(want) < 2.2250738585072014e-308 && Math.Abs(got[i] - want) == double.Epsilon;
                    if (!Same(got[i], want) && !step) throw new CheckFailedException($"rate {rate:R} [{i}]: {got[i]:R} for {want:R}");
                }
            }
            Check.True(Hilbert.InstantaneousFrequency(x, 1000 * double.Epsilon)[5] != 0, "1000ε");
        }

        // ---------- FrequencyGrid.NearestBin and PeakInterpolation.SpectralPeak outside 2^±900 ----------

        // Outside 2^±900 every midpoint went to BigIntegers, 16 times as long at 1e271 Hz as at 48 kHz.
        public void NearestBin_ExtremeRates_AreFast()
        {
            var rng = new Random(3624);
            var unit = new double[400000];
            for (int i = 0; i < unit.Length; i++) unit[i] = rng.NextDouble() / 2;
            foreach (double rate in new[] { 1e271, 1e-275, 1e300 })
            {
                var f = new double[unit.Length];
                for (int i = 0; i < f.Length; i++) f[i] = unit[i] * rate;
                long sink = 0;
                CheckFast(() => { foreach (double v in f) sink += FrequencyGrid.NearestBin(v, 4100, rate); },
                          () => { foreach (double v in unit) sink += FrequencyGrid.NearestBin(v, 4100, 1); }, ExtremeBound, 10, "NearestBin at " + rate);
            }
        }

        // SpectralPeak's x·y/n compared every estimate with BigIntegers, 18 times as long as BinFrequency.
        public void SpectralPeak_IsFast()
        {
            var rng = new Random(3625);
            var spectra = new double[100000][];
            for (int i = 0; i < spectra.Length; i++) spectra[i] = new[] { 0.5 + rng.NextDouble() * 0.4, 1.0, 0.5 + rng.NextDouble() * 0.4 };
            double sink = 0;
            CheckFast(() => { foreach (var s in spectra) sink += PeakInterpolation.SpectralPeak(s, 48000, 4096, PeakMethod.Parabolic).Frequency; },
                      () => { foreach (var s in spectra) sink += PeakInterpolation.Parabolic(s[0], s[1], s[2]).Offset + FrequencyGrid.BinFrequency(1, 4096, 48000); },
                      PeakBound, 10, "SpectralPeak");
        }

        // SpectralPeak's frequency against (bin + offset)·fs/N rounded once, at rates from the subnormals to near overflow.
        public void SpectralPeak_MatchesExact()
        {
            var rng = new Random(3626);
            for (int trial = 0; trial < 30000; trial++)
            {
                int n = trial % 3 == 0 ? 1 << rng.Next(2, 31) : rng.Next(4, int.MaxValue);
                double rate = trial % 4 == 0 ? rng.Next(1, 1 << 30) * double.Epsilon
                    : (1 + rng.NextDouble()) * Math.Pow(2, trial % 4 == 1 ? rng.Next(-1022, -880) : trial % 4 == 2 ? rng.Next(880, 1023) : rng.Next(-40, 40));
                if (double.IsInfinity(rate)) continue;
                var s = new[] { 0.2 + rng.NextDouble(), 1.5, 0.2 + rng.NextDouble() };
                var (frequency, _, bin) = PeakInterpolation.SpectralPeak(s, rate, n, trial % 2 == 0 ? PeakMethod.Parabolic : PeakMethod.Gaussian);
                double want = Nearest(Scaled(bin) * Scaled(rate), -2 * Offset, n);
                if (!Same(frequency, want)) throw new CheckFailedException($"bin {bin:R}, rate {rate:R}, N {n}: {frequency:R} for {want:R}");
            }
        }

        // ---------- Resample.Decimate: midpoints ----------

        // A mean exactly on a midpoint between doubles never cleared TryMean's bound, so it went exact: by 2 about a third of
        // random blocks did, and took several times as long as samples on a 2^-20 grid (whose means are all exact).
        public void Decimate_ByTwo_IsFast()
        {
            var rng = new Random(3627);
            var x = new double[1200000];
            var grid = new double[x.Length];
            for (int i = 0; i < x.Length; i++) { x[i] = rng.NextDouble() - 0.3; grid[i] = Math.Round(x[i] * 1048576) / 1048576; }
            CheckFast(() => Resample.Decimate(x, 2), () => Resample.Decimate(grid, 2), TieBound, 3, "Decimate by 2");
        }

        // Blocks whose mean is on, or an ulp or two beside, a midpoint, against the exact mean rounded once (ties to even).
        public void Decimate_Midpoints_MatchExact()
        {
            var rng = new Random(3628);
            int ties = 0;
            for (int trial = 0; trial < 60000; trial++)
            {
                int factor = trial % 3 == 0 ? 2 : trial % 3 == 1 ? 4 : 2 + rng.Next(7);
                var block = new double[factor];
                int e = trial % 5 == 0 ? rng.Next(-1000, 1000) : rng.Next(-8, 8);
                for (int i = 0; i < factor; i++)
                {
                    double v = (rng.Next(4) == 0 ? -1 : 1) * (1 + rng.NextDouble()) * Math.Pow(2, e + rng.Next(-3, 4));
                    // a member an ulp or two off a power of two, or one ulp of another member's size
                    if (trial % 4 == 1 && i == 1) v = Math.Pow(2, e - 52 + rng.Next(-1, 2)) * rng.Next(1, 4);
                    if (trial % 4 == 2 && i == 1) v = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(-block[0]) + rng.Next(-3, 4));
                    block[i] = v;
                }
                BigInteger sum = BigInteger.Zero;
                foreach (double v in block) sum += Scaled(v);
                double want = Nearest(sum, -Offset, factor);
                if (IsTie(sum, factor)) ties++;
                double got = Resample.Decimate(block, factor)[0];
                if (!Same(got, want)) throw new CheckFailedException($"trial {trial} [{string.Join(", ", Array.ConvertAll(block, v => v.ToString("R")))}]: {got:R} for {want:R}");
            }
            Check.True(ties > 5000, "only " + ties + " midpoints");
        }

        // Whether sum·2^-Offset / count lies exactly halfway between two doubles (normal ones).
        private static bool IsTie(BigInteger sum, int count)
        {
            if (sum.IsZero) return false;
            BigInteger a = BigInteger.Abs(sum);
            if (!(a % count).IsZero) return false;
            BigInteger q = a / count;
            int len = BitLength(q);
            if (len < 55) return false;
            BigInteger low = q & ((BigInteger.One << (len - 53)) - 1);
            return low == BigInteger.One << (len - 54);
        }

        // ---------- Quantizer: a tiny end ----------

        // A range with one end too small for the exact splits (under 2^-400 of the other, as [−1e-130, 1]) turned the checks
        // in doubles off: every Quantize took the exact centre, 12 to 19 times as long as over [−1, 1].
        public void Quantizer_TinyEnd_IsFast()
        {
            var rng = new Random(3629);
            var unit = new double[200000];
            for (int i = 0; i < unit.Length; i++) unit[i] = rng.Next(-32768, 32768) / 32768.0 + (i % 2 == 0 ? 0 : rng.NextDouble() / 32768);
            var q = new Quantizer(16);
            foreach (var (min, max) in new[] { (-1e-130, 1.0), (-1.0, 1e-200), (5e-324, 1e300), (-1e250, -1e-300) })
            {
                var t = new Quantizer(16, min, max);
                double scale = Math.Max(Math.Abs(min), Math.Abs(max));
                var scaled = new double[unit.Length];
                for (int i = 0; i < unit.Length; i++) scaled[i] = (unit[i] + 1) / 2 * (max - min) + min;
                CheckFast(() => t.Quantize(scaled), () => q.Quantize(unit), RangeBound, 10, $"Quantize over [{min:R}, {max:R}]");
                long sink = 0;
                CheckFast(() => { foreach (double x in scaled) sink += t.Code(x); }, () => { foreach (double x in unit) sink += q.Code(x); }, RangeBound, 10, $"Code over [{min:R}, {max:R}]");
            }
        }

        // Code against the exact bin and Quantize against the exact centre rounded once, over ranges with one end tiny
        // beside the other (0 to 2^-400 of it, either side, subnormal included), at values on and beside the edges.
        public void Quantizer_TinyEnd_MatchesExact()
        {
            var rng = new Random(3630);
            int doubtful = 0;
            for (int trial = 0; trial < 3000; trial++)
            {
                int bits = 1 + rng.Next(trial % 3 == 0 ? 30 : 16);
                double top = (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(-600, 1023));
                double other = (rng.Next(2) == 0 ? 1 : -1) * top * (1 + rng.NextDouble()) * Math.Pow(2, -rng.Next(400, 1200));
                if (trial % 5 == 0) other = (rng.Next(2) == 0 ? 1 : -1) * rng.Next(1, 1 << 20) * double.Epsilon;
                if (trial % 5 == 1) other = (rng.Next(2) == 0 ? 1 : -1) * top * Math.Pow(2, -400 - rng.Next(0, 3)) * (1 + rng.Next(0, 4) * 2.220446049250313e-16);
                if (double.IsInfinity(top) || other == 0) continue;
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
                    if (t % 7 == 0) v = rng.Next(2) == 0 ? min : max;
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

        // ---------- Convolution: tiny products ----------

        // Products under 2^-900 were all left to the exact sum: inputs near 1e-160 took 12 times as long as inputs near 1.
        public void Convolve_TinyProducts_AreFast()
        {
            var rng = new Random(3631);
            var a = new double[20000];
            var b = new double[64];
            for (int i = 0; i < a.Length; i++) a[i] = rng.NextDouble() - 0.4;
            for (int i = 0; i < b.Length; i++) b[i] = rng.NextDouble() - 0.4;
            var ta = Array.ConvertAll(a, v => v * 1e-160);
            var tb = Array.ConvertAll(b, v => v * 1e-160);
            CheckFast(() => Convolution.Convolve(ta, tb), () => Convolution.Convolve(a, b), TinyBound, 10, "Convolve near 1e-160");
        }

        // Elements of tiny products (some subnormal, some cancelling) against the exact sum rounded once.
        public void Convolve_TinyProducts_MatchExact()
        {
            var rng = new Random(3632);
            int tiny = 0;
            for (int trial = 0; trial < 2000; trial++)
            {
                int na = 1 + rng.Next(20), nb = 1 + rng.Next(20);
                int centre = rng.Next(-1074, -100), spread = rng.Next(0, 300);
                var a = new double[na];
                var b = new double[nb];
                for (int i = 0; i < na; i++)
                    a[i] = (rng.Next(2) == 0 ? 1 : -1) * (1 + rng.NextDouble()) * Math.Pow(2, Math.Max(-1074, Math.Min(500, centre + rng.Next(-spread, spread + 1))));
                for (int j = 0; j < nb; j++)
                    b[j] = (rng.Next(2) == 0 ? 1 : -1) * (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(-400, 100));
                if (trial % 3 == 0 && na > 2) a[2] = -a[0] * b[0] / b[Math.Min(nb - 1, 2)];
                var got = Convolution.Convolve(a, b);
                for (int k = 0; k < got.Length; k++)
                {
                    BigInteger sum = BigInteger.Zero;
                    for (int i = Math.Max(0, k - (nb - 1)); i <= Math.Min(na - 1, k); i++) sum += Scaled(a[i]) * Scaled(b[k - i]);
                    double want = Nearest(sum, -2 * Offset, BigInteger.One);
                    // elements below 2^-971 are rounded once; from 2^-970 a plain sum is kept (a few ulps)
                    if (!(Math.Abs(want) < 5.010420900022432E-293)) continue;
                    tiny++;
                    if (!Same(got[k], want)) throw new CheckFailedException($"trial {trial} element {k}: {got[k]:R} for {want:R}");
                }
            }
            Check.True(tiny > 2000, "only " + tiny + " tiny elements");
        }

        // The bounds: the fixed code measured about 1 for each (Decimate by 2 measured 2.7 before, the others 8 to 19). On
        // .NET Framework 4.8 SpectralPeak measures 4.6 to 5.4 and Decimate by 2 1.9 under load, past 4 and 1.8 in every
        // attempt (R390-2, round 392), so there they are 8 and 2.3 (the old SpectralPeak took 18 times).
        private static bool OnFramework => RuntimeInformation.FrameworkDescription.StartsWith(".NET Framework", StringComparison.Ordinal);
        private static readonly double ExtremeBound = 4, PeakBound = OnFramework ? 8 : 4, TieBound = OnFramework ? 2.3 : 1.8, RangeBound = 3, TinyBound = 4;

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
            int top = BitLength(num) - BitLength(den) + e;
            if ((num << Math.Max(0, -(top - e))) < (den << Math.Max(0, top - e))) top--;
            if (top > 1023) return negative ? double.NegativeInfinity : double.PositiveInfinity;
            int ulp = Math.Max(top - 52, -1074), shift = e - ulp;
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
