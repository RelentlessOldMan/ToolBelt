using System;
using System.Diagnostics;
using System.Numerics;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 370 (Signal analysis, thirty-second pass). Each test failed before its fix, or guards a new
    // path against an exact reference. Timing tests time the slow and the plain input in turns, so a burst of load slows
    // both.
    public sealed class SignalReview370Tests
    {
        // The best of five runs of each, in turns, after at least three of each and 300 ms to warm up (so the JIT has moved
        // both to their final tier): (slow, plain) in ms.
        private static (double, double) TimePair(Action slow, Action plain)
        {
            var warm = Stopwatch.StartNew();
            for (int i = 0; i < 3 || warm.ElapsedMilliseconds < 300; i++) { slow(); plain(); }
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

        // ±(1 + u)·2^exponent, u uniform in [0, 1).
        private static double At(Random rng, int exponent)
            => (rng.Next(2) == 0 ? -1 : 1) * (1 + rng.NextDouble()) * Math.Pow(2, exponent);

        // x as an integer mantissa times a power of two.
        private static (long Mantissa, int Exponent) Decompose(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int exp = (int)((bits >> 52) & 0x7FF);
            long man = bits & 0xFFFFFFFFFFFFFL;
            if (exp == 0) exp = 1; else man |= 1L << 52;
            return (bits < 0 ? -man : man, exp - 1075);
        }

        // x in units of 2^-1074.
        private static BigInteger Units(double x)
        {
            var (m, e) = Decompose(x);
            return new BigInteger(m) << (e + 1074);
        }

        // m·2^e rounded once to the nearest double, ties to even.
        private static double Nearest(BigInteger m, int e)
        {
            if (m.IsZero) return 0;
            bool negative = m.Sign < 0;
            if (negative) m = -m;
            int bits = (int)Math.Ceiling(BigInteger.Log(m + 1, 2));
            while (BigInteger.One << bits <= m) bits++;
            while (bits > 0 && BigInteger.One << (bits - 1) > m) bits--;
            int top = bits - 1 + e;
            if (top > 1023) return negative ? double.NegativeInfinity : double.PositiveInfinity;
            int ulp = Math.Max(top - 52, -1074), shift = ulp - e;
            BigInteger q;
            if (shift <= 0) q = m << -shift;
            else
            {
                q = m >> shift;
                BigInteger rem = m - (q << shift), half = BigInteger.One << (shift - 1);
                if (rem > half || (rem == half && !q.IsEven)) q++;
            }
            double r = (double)q * Math.Pow(2, ulp);
            return negative ? -r : r;
        }

        // x moved by k ulps along the doubles (through 0 as well).
        private static double Ulps(double x, int k)
        {
            long b = BitConverter.DoubleToInt64Bits(x);
            long ordered = b < 0 ? long.MinValue - b : b;                  // monotonic in x, −0 and +0 both 0
            ordered += k;
            return BitConverter.Int64BitsToDouble(ordered < 0 ? long.MinValue - ordered : ordered);
        }

        // num/den·2^e rounded once (ties to even): the quotient taken to 120 more bits, the rest kept as a sticky bit.
        private static double NearestRatio(BigInteger num, BigInteger den, int e)
        {
            if (num.IsZero) return 0;
            bool negative = num.Sign < 0;
            BigInteger q = BigInteger.DivRem(BigInteger.Abs(num) << 120, den, out BigInteger rem);
            double r = Nearest((q << 1) | (rem.IsZero ? BigInteger.Zero : BigInteger.One), e - 121);
            return negative ? -r : r;
        }

        // ---------- Resample.Decimate: huge blocks with small samples ----------

        // The mean of a block by brute force, rounded once.
        private static double ExactMean(double[] samples, int start, int count)
        {
            BigInteger sum = BigInteger.Zero;
            for (int j = 0; j < count; j++) sum += Units(samples[start + j]);
            return NearestRatio(sum, count, -1074);
        }

        // Blocks past 2^300, up to near double.MaxValue, with small samples across the whole range (normal at the block's
        // scale or not, subnormal, 0), entries that cancel and means on midpoints: against brute force.
        public void Decimate_HugeWithSmallSamples_MatchExact()
        {
            var rng = new Random(3801);
            for (int trial = 0; trial < 4000; trial++)
            {
                int factor = 2 + rng.Next(trial % 4 == 0 ? 300 : 16), blocks = 1 + rng.Next(4);
                int e = 300 + rng.Next(723), low = -1074 + rng.Next(1100);
                var samples = new double[factor * blocks];
                for (int i = 0; i < samples.Length; i++)
                {
                    int kind = rng.Next(10);
                    samples[i] = kind < 4 ? At(rng, e - rng.Next(6))
                        : kind < 6 ? At(rng, low + rng.Next(4))
                        : kind == 6 ? (rng.Next(2) == 0 ? -1 : 1) * Math.Pow(2, low)
                        : kind == 7 && i > 0 ? -samples[i - 1]
                        : kind == 8 ? (rng.Next(2) == 0 ? -1 : 1) * (double)rng.Next(1 << 20) * Math.Pow(2, e - 20)
                        : 0;
                }
                double[] got = Resample.Decimate(samples, factor);
                for (int b = 0; b < blocks; b++)
                {
                    double want = ExactMean(samples, b * factor, factor);
                    if (BitConverter.DoubleToInt64Bits(got[b]) != BitConverter.DoubleToInt64Bits(want) && !(got[b] == 0 && want == 0))
                        throw new CheckFailedException("trial " + trial + ", block " + b + " by " + factor + ": " + got[b].ToString("R") + " for " + want.ToString("R"));
                }
            }
            // [B, −B, s]: B cancels, and the mean is s/3, which an s scaled to a subnormal (and rounded) would change.
            for (int trial = 0; trial < 2000; trial++)
            {
                double big = At(rng, 990 + rng.Next(33)), small = At(rng, -1022 + rng.Next(60));
                var samples = new[] { big, -big, small };
                double got = Resample.Decimate(samples, 3)[0], want = ExactMean(samples, 0, 3);
                if (BitConverter.DoubleToInt64Bits(got) != BitConverter.DoubleToInt64Bits(want))
                    throw new CheckFailedException("[" + big.ToString("R") + ", −that, " + small.ToString("R") + "]: " + got.ToString("R") + " for " + want.ToString("R"));
            }
            // [B(1 + 2^-52), B, s, s]: the big pair's sum is a midpoint, so the tiny s (a few ε) takes the mean up or down; a
            // scaling that rounded s·scale to 0 would round it to even.
            for (int trial = 0; trial < 2000; trial++)
            {
                double big = Math.Pow(2, 950 + rng.Next(73)) * (1 + rng.Next(1 << 20) * Math.Pow(2, -20));
                double small = (rng.Next(2) == 0 ? -1 : 1) * double.Epsilon * (1 + rng.Next(1 << rng.Next(1, 30)));
                var samples = new[] { Ulps(big, 1), big, small, small };
                double got = Resample.Decimate(samples, 4)[0], want = ExactMean(samples, 0, 4);
                if (BitConverter.DoubleToInt64Bits(got) != BitConverter.DoubleToInt64Bits(want))
                    throw new CheckFailedException("[" + samples[0].ToString("R") + ", " + big.ToString("R") + ", s, s], s " + small.ToString("R") + ": " + got.ToString("R") + " for " + want.ToString("R"));
            }
        }

        // Samples near 1e300 with 30% of them near 1e-290 went exact (under 2^-958, so the fixed 2^-64 try was skipped): by
        // 2 8 to 9 times as long as with them near 1e-280, by 3 13 times, by 16 7 times. Now about the same.
        public void Decimate_HugeWithSmallSamples_AreFast()
        {
            foreach (int factor in new[] { 2, 3, 16 })
            {
                double[] slow = SmallMix(1e-290, 1e300, 3802), plain = SmallMix(1e-290, 1e290, 3802);
                double sink = 0;
                CheckFast(() => sink += Resample.Decimate(slow, factor)[0], () => sink += Resample.Decimate(plain, factor)[0], BoundDecimate, 0.3,
                    "decimating by " + factor + " samples near 1e300 with some near 1e-290 against blocks near 1e290");
            }
        }

        private static double[] SmallMix(double small, double big, int seed)
        {
            var rng = new Random(seed);
            var values = new double[1 << 18];
            for (int i = 0; i < values.Length; i++)
            {
                double x = (rng.Next(2) == 0 ? -1 : 1) * (0.5 + rng.NextDouble());
                values[i] = rng.NextDouble() < 0.3 ? x * small : x * big;
            }
            return values;
        }

        // This file's bounds were 1.6, and the fixed code measures 1.3 to 1.6 (1.85 once, values near Code's edges): under
        // other jobs' load they missed in full runs (R390-2, round 392). 2.4 is under every old ratio here (3.4 to 21).
        private const double BoundDecimate = 2.4;

        // ---------- FrequencyGrid.NearestBin: rates just above 2^-899 ----------

        // The bin by brute force: ⌊f·N/fs + ½⌋, clamped to 0 .. N/2.
        private static int ExactBin(double f, int n, double fs)
        {
            BigInteger num = Units(f) * 2 * n + Units(fs), den = 2 * Units(fs);
            if (num.Sign < 0) return 0;
            BigInteger q = num / den;
            return q >= n / 2 ? n / 2 : (int)q;
        }

        // Rates in the split range near its ends (2^-900 to 2^-860, 2^860 to 2^900) with frequencies outside it, inside it,
        // on midpoints, subnormal and near double.MaxValue, both signs: against brute force.
        public void NearestBin_RatesNearTheSplitEnds_MatchExact()
        {
            var rng = new Random(3803);
            for (int trial = 0; trial < 20000; trial++)
            {
                int n = 1 + rng.Next(1 << rng.Next(1, 31));
                int re = rng.Next(2) == 0 ? -900 + rng.Next(40) : 860 + rng.Next(40);
                double fs = Math.Abs(At(rng, re));
                double f;
                switch (rng.Next(5))
                {
                    case 0: f = At(rng, rng.Next(-1074, 1024)); break;
                    case 1: f = (rng.Next(n + 2) + 0.5) * (fs / n); break;
                    case 2: f = At(rng, re - rng.Next(200)); break;
                    case 3: f = rng.NextDouble() * fs / 2; break;
                    default: f = rng.Next(n) * (fs / n); break;
                }
                if (double.IsInfinity(f) || double.IsNaN(f)) continue;
                int got = FrequencyGrid.NearestBin(f, n, fs), want = ExactBin(f, n, fs);
                if (got != want) throw new CheckFailedException("trial " + trial + ": NearestBin(" + f.ToString("R") + ", " + n + ", " + fs.ToString("R") + ") = " + got + " for " + want);
            }
        }

        // At a rate of 1.5·2^-899 frequencies across the band (under 2^-900, the rate in the split range) went to BigIntegers:
        // 11 times as long as at 48 kHz. Now about the same.
        public void NearestBin_RatesJustAbove2ToMinus899_AreFast()
        {
            foreach (double scale in new[] { 1.5, 1.9 })
            {
                double fs = scale * Math.Pow(2, -899);
                var rng = new Random(3804);
                var low = new double[200000];
                var plain = new double[low.Length];
                for (int i = 0; i < low.Length; i++)
                {
                    double u = rng.NextDouble() * 0.5;
                    low[i] = u * fs;
                    plain[i] = u * 48000;
                }
                int sink = 0;
                CheckFast(() => { foreach (double f in low) sink += FrequencyGrid.NearestBin(f, 1024, fs); }, () => { foreach (double f in plain) sink += FrequencyGrid.NearestBin(f, 1024, 48000); }, BoundBin, 0.3,
                    "frequencies at a rate of " + scale + "·2^-899 against 48 kHz");
            }
        }

        // Rates at the ends of the double range (2^1022 to double.MaxValue, 2^-1000 to 2^-1022, subnormal down to 2^-1074)
        // with frequencies anywhere, on midpoints, subnormal, ulps from 0 and near the rate, both signs: against brute force;
        // ±∞ give the end bins.
        public void NearestBin_ExtremeRates_MatchExact()
        {
            var rng = new Random(3817);
            for (int trial = 0; trial < 20000; trial++)
            {
                int n = 1 + rng.Next(1 << rng.Next(1, 31));
                int kind = trial % 4;
                double fs = kind == 0 ? Math.Abs(At(rng, 1022 + rng.Next(2))) : kind == 1 ? Math.Abs(At(rng, -1022 + rng.Next(23)))
                    : kind == 2 ? double.Epsilon * Math.Floor(1 + rng.NextDouble() * Math.Pow(2, rng.Next(1, 52))) : Math.Abs(At(rng, -1000));
                if (double.IsInfinity(fs)) fs = double.MaxValue;
                double f;
                switch (rng.Next(6))
                {
                    case 0: f = At(rng, rng.Next(-1074, 1024)); break;
                    case 1: f = (rng.Next(n + 2) + 0.5) * (fs / n); break;
                    case 2: f = At(rng, Math.Max(-1074, (int)Math.Floor(Math.Log(fs, 2)) - rng.Next(80))); break;
                    case 3: f = rng.NextDouble() * fs / 2; break;
                    case 4: f = (rng.Next(2) == 0 ? -1 : 1) * double.Epsilon * rng.Next(1, 1000); break;
                    default: f = Ulps(rng.Next(n) * (fs / n), rng.Next(-2, 3)); break;
                }
                if (double.IsInfinity(f) || double.IsNaN(f)) continue;
                int got = FrequencyGrid.NearestBin(f, n, fs), want = ExactBin(f, n, fs);
                if (got != want) throw new CheckFailedException("trial " + trial + ": NearestBin(" + f.ToString("R") + ", " + n + ", " + fs.ToString("R") + ") = " + got + " for " + want);
            }
            // Frequencies 2^-36 to 2^-28 of the rate at lengths near 2^30 and 2^31 (f·N/fs up to 2^3): the bin-0 cut by
            // exponents must stay under half a bin.
            for (int trial = 0; trial < 20000; trial++)
            {
                int n = int.MaxValue - rng.Next(1 << rng.Next(1, 31));
                double fs = Math.Abs(At(rng, rng.Next(-1074, 1024)));
                if (double.IsInfinity(fs)) continue;
                double f = (rng.Next(2) == 0 ? -1 : 1) * fs * Math.Pow(2, -rng.Next(28, 37)) * (1 + rng.NextDouble());
                if (rng.Next(4) == 0) f = Ulps(fs / n * 0.5, rng.Next(-2, 3));
                int got = FrequencyGrid.NearestBin(f, n, fs), want = ExactBin(f, n, fs);
                if (got != want) throw new CheckFailedException("cut trial " + trial + ": NearestBin(" + f.ToString("R") + ", " + n + ", " + fs.ToString("R") + ") = " + got + " for " + want);
            }
            foreach (double fs in new[] { double.MaxValue, 1.5 * Math.Pow(2, 1023), Math.Pow(2, -1030), double.Epsilon })
            {
                Check.Equal(512, FrequencyGrid.NearestBin(double.PositiveInfinity, 1024, fs));
                Check.Equal(0, FrequencyGrid.NearestBin(double.NegativeInfinity, 1024, fs));
            }
        }

        // A rate of 1.5·2^1023 took 3.4 times as long as 48 kHz (scaled by 2^-1023, a subnormal); a rate of 2^-1000 with
        // frequencies under 2^-1040 8 times; a subnormal rate (2^-1030) 5 to 7 times. Now about the same; and a rate of 2^1000
        // with frequencies under 2^-40, which a scaling to subnormals would slow.
        public void NearestBin_ExtremeRates_AreFast()
        {
            foreach (var (fs, top) in new[] { (1.5 * Math.Pow(2, 1023), 0.5), (Math.Pow(2, -1000), Math.Pow(2, -40)), (Math.Pow(2, -1030), 0.5), (Math.Pow(2, 1000), Math.Pow(2, -1040)) })
            {
                var rng = new Random(3818);
                var slow = new double[200000];
                var plain = new double[slow.Length];
                for (int i = 0; i < slow.Length; i++)
                {
                    double u = rng.NextDouble();
                    slow[i] = u * top * fs;
                    plain[i] = u * 0.5 * 48000;
                }
                int sink = 0;
                CheckFast(() => { foreach (double f in slow) sink += FrequencyGrid.NearestBin(f, 1024, fs); }, () => { foreach (double f in plain) sink += FrequencyGrid.NearestBin(f, 1024, 48000); }, BoundBin, 0.3,
                    "frequencies up to " + top + " of a rate of " + fs + " against up to half of 48 kHz");
            }
        }

        private const double BoundBin = 2.4;

        // ---------- Quantizer.Code: ranges with a tiny end ----------

        // The code by brute force: ⌊(v − min)·2ᴺ / (max − min)⌋, clamped.
        private static int ExactCode(double v, int bits, double min, double max)
        {
            BigInteger num = (Units(v) - Units(min)) << bits, den = Units(max) - Units(min);
            if (num.Sign < 0) return 0;
            BigInteger q = num / den;
            return q >= (1 << bits) - 1 ? (1 << bits) - 1 : (int)q;
        }

        // Edge c of [min, max] at the given bits, rounded once.
        private static double EdgeOf(long c, int bits, double min, double max)
            => Nearest((Units(min) << bits) + c * (Units(max) - Units(min)), -1074 - bits);

        // Ranges whose smaller end is 2^-380 to 2^-1100 of the larger (a tiny end, or one just splittable), either sign,
        // the larger up to double.MaxValue; and ranges whose edges are doubles apart from the tiny end's part (the large end
        // a short integer times 2ᴺ), where only the tiny term decides values on them. On edges, ulps from them, at the ends,
        // near 0 and inside: against brute force.
        public void Code_TinyEnds_MatchExact()
        {
            var rng = new Random(3805);
            for (int trial = 0; trial < 6000; trial++)
            {
                int bits = 1 + rng.Next(30), e = trial % 8 == 0 ? 1023 - rng.Next(4) : rng.Next(-400, 1024);
                double big = trial % 3 == 0
                    ? (1 + 2 * rng.Next(1 << Math.Max(0, Math.Min(20, 52 - bits)))) * Math.Pow(2, Math.Min(e, 1003))
                    : (1 + rng.NextDouble()) * Math.Pow(2, e);
                int below = 380 + rng.Next(720);
                double small = rng.Next(5) == 0 ? 0 : (rng.Next(2) == 0 ? -1 : 1) * (1 + rng.NextDouble()) * Math.Pow(2, Math.Max(e - below, -1074));
                double min = small, max = big;
                if (rng.Next(2) == 0) { min = -big; max = -small; }
                if (min > max) { double t = min; min = max; max = t; }
                if (double.IsInfinity(max) || double.IsInfinity(min)) continue;
                Quantizer q;
                try { q = new Quantizer(bits, min, max); }
                catch (ArgumentException) { continue; }
                long levels = 1L << bits;
                for (int j = 0; j < 24; j++)
                {
                    double v;
                    int kind = j % 6;
                    long c = (long)(rng.NextDouble() * (levels + 1));
                    if (kind < 3) v = Ulps(EdgeOf(c, bits, min, max), kind == 0 ? 0 : rng.Next(-3, 4));
                    else if (kind == 3) v = rng.Next(2) == 0 ? Ulps(min, rng.Next(-2, 3)) : Ulps(max, rng.Next(-2, 3));
                    else if (kind == 4) v = (rng.Next(2) == 0 ? -1 : 1) * Math.Pow(2, -1074 + rng.Next(1100)) * (1 + rng.NextDouble());
                    else v = min + rng.NextDouble() * (max / 2 - min / 2) * 2;
                    if (double.IsInfinity(v) || double.IsNaN(v)) continue;
                    int got = q.Code(v), want = ExactCode(v, bits, min, max);
                    if (got != want)
                        throw new CheckFailedException("trial " + trial + ", " + bits + " bits over [" + min.ToString("R") + ", " + max.ToString("R") + "], " + v.ToString("R") + ": " + got + " for " + want);
                }
            }
        }

        // With a tiny end every value near a code edge went to EdgeSign: over [1e-130, 1] at 16 bits edges took about twice
        // as long as edges over [0.001, 1] (no tiny end), over [1e-300, 2^1022] (a subnormal error bound) about 5 times as
        // long as over [0.001·2^1022, 2^1022]. Now about the same.
        public void Code_TinyEnds_AreFast()
        {
            CheckTinyEnd(1e-130, 1, 0.001, 3806);
            CheckTinyEnd(1e-300, Math.Pow(2, 1022), 0.001 * Math.Pow(2, 1022), 3807);
            CheckTinyEnd(-1, -1e-200, -1, 3808, -0.001);
        }

        private static void CheckTinyEnd(double min, double max, double plainMin, int seed, double plainMax = double.NaN)
        {
            if (double.IsNaN(plainMax)) plainMax = max;
            double[] slow = EdgeValues(16, min, max, seed), plain = EdgeValues(16, plainMin, plainMax, seed);
            var qs = new Quantizer(16, min, max);
            var qp = new Quantizer(16, plainMin, plainMax);
            int sink = 0;
            CheckFast(() => { foreach (double v in slow) sink += qs.Code(v); }, () => { foreach (double v in plain) sink += qp.Code(v); }, BoundTiny, 0.3,
                "values on and near code edges over [" + min + ", " + max + "] against [" + plainMin + ", " + plainMax + "]");
        }

        // Values on code edges (rounded once) and 1 to 3 ulps either side.
        private static double[] EdgeValues(int bits, double min, double max, int seed)
        {
            var rng = new Random(seed);
            double step = max / (1 << bits) - min / (1 << bits);
            var values = new double[100000];
            for (int i = 0; i < values.Length; i++)
            {
                double edge = min + rng.Next(1, 1 << bits) * step;
                values[i] = i % 2 == 0 ? edge : Ulps(edge, rng.Next(2) == 0 ? 1 + rng.Next(3) : -1 - rng.Next(3));
            }
            return values;
        }

        private const double BoundTiny = 2.4;

        // ---------- Spectrum.Power: a tiny part beside a midpoint ----------

        // |X|²/d² by brute force, d = n at DC and Nyquist and n/2 inside, rounded once.
        private static double ExactPower(Complex z, int n, bool edge)
        {
            BigInteger re = Units(z.Real), im = Units(z.Imaginary);
            return NearestRatio((re * re + im * im) << (edge ? 0 : 2), (BigInteger)n * n, -2148);
        }

        // Bins whose larger part squares to a midpoint between doubles (an odd integer from 94906267 up, times a power of
        // two) and whose smaller part is far below it, down to 2^-1074 (its square then lost, or not split exactly), as the
        // real part or the imaginary: (1e-200 + 94906267i) was rounded to even, down, its power being just past the
        // midpoint. Results normal and subnormal (the larger part near 2^-537). Against brute force.
        public void Power_TinyPartBesideAMidpoint_MatchExact()
        {
            var rng = new Random(3809);
            for (int trial = 0; trial < 4000; trial++)
            {
                int n = 1 + rng.Next(8);
                var fft = new Complex[n];
                for (int k = 0; k < n; k++)
                {
                    double scale = trial % 4 == 0 ? Math.Pow(2, -537 - 26 - rng.Next(3)) : Math.Pow(2, rng.Next(-500, 480));
                    double big = (rng.Next(2) == 0 ? -1 : 1) * (94906267 + 2 * rng.Next(19655730)) * scale;
                    int which = rng.Next(4);
                    double small = which == 0 ? double.Epsilon : which == 1 ? 1e-200
                        : Math.Abs(big) * Math.Pow(2, -rng.Next(27, 1100)) * (1 + rng.NextDouble());
                    if (rng.Next(2) == 0) small = -small;
                    fft[k] = rng.Next(2) == 0 ? new Complex(small, big) : new Complex(big, small);
                }
                int len = n;
                double[] got = Spectrum.Power(fft);
                for (int k = 0; k < got.Length; k++)
                {
                    bool edge = k == 0 || (len % 2 == 0 && k == len / 2);
                    double want = ExactPower(fft[k], len, edge);
                    if (BitConverter.DoubleToInt64Bits(got[k]) != BitConverter.DoubleToInt64Bits(want))
                        throw new CheckFailedException("trial " + trial + ", n = " + len + ", bin " + k + " " + fft[k].Real.ToString("R") + " + " + fft[k].Imaginary.ToString("R") + "i: " + got[k].ToString("R") + " for " + want.ToString("R"));
                }
            }
            double one = Spectrum.Power(new[] { new Complex(1e-200, 94906267) })[0];
            Check.Equal(9007199515875290.0, one);
        }

        private static void CheckPower(Complex[] fft, string what)
        {
            int n = fft.Length;
            double[] got = Spectrum.Power(fft);
            for (int k = 0; k < got.Length; k++)
            {
                bool edge = k == 0 || (n % 2 == 0 && k == n / 2);
                double want = ExactPower(fft[k], n, edge);
                if (BitConverter.DoubleToInt64Bits(got[k]) != BitConverter.DoubleToInt64Bits(want))
                    throw new CheckFailedException(what + ", n = " + n + ", bin " + k + " " + fft[k].Real.ToString("R") + " + " + fft[k].Imaginary.ToString("R") + "i: " + got[k].ToString("R") + " for " + want.ToString("R"));
            }
        }

        // Bins whose power is from 2^1021 to past double.MaxValue: random parts, parts whose power is on or beside
        // MaxValue's midpoint 2^1024 − 2^970 (re² alone, re near 2^512, and a small imaginary part), and midpoint
        // integers scaled there. Against brute force.
        public void Power_HugeResults_MatchExact()
        {
            var rng = new Random(3810);
            double mid = Math.Sqrt(double.MaxValue);
            for (int trial = 0; trial < 4000; trial++)
            {
                int n = 1 + rng.Next(8);
                var fft = new Complex[n];
                double d = 0.5 * n;
                for (int k = 0; k < n; k++)
                {
                    double re, im;
                    int kind = trial % 3;
                    if (kind == 0)
                    {
                        double size = Math.Pow(2, 510.5 + rng.NextDouble() * 2) * d;
                        double a = rng.NextDouble() * 2 * Math.PI;
                        re = size * Math.Cos(a);
                        im = size * Math.Sin(a);
                    }
                    else if (kind == 1)
                    {
                        re = Ulps(mid * (k == 0 || (n % 2 == 0 && k == n / 2) ? n : d), rng.Next(-3, 4));
                        im = rng.Next(3) == 0 ? 0 : (rng.Next(2) == 0 ? -1 : 1) * Math.Pow(2, rng.Next(400, 512)) * (1 + rng.NextDouble());
                    }
                    else
                    {
                        re = (94906267 + 2 * rng.Next(19655730)) * Math.Pow(2, 485 + rng.Next(3)) * (n == 1 ? 1 : d);
                        im = rng.Next(2) == 0 ? 0 : Math.Abs(re) * Math.Pow(2, -rng.Next(27, 1100));
                    }
                    if (rng.Next(2) == 0) re = -re;
                    fft[k] = rng.Next(2) == 0 ? new Complex(re, im) : new Complex(im, re);
                }
                CheckPower(fft, "trial " + trial);
            }
        }

        // Results from 2^1023 up went exact: bins of about 0.8·2^512·n/2 took 21 times as long as bins of 0.55·2^512·n/2.
        public void Power_HugeResults_AreFast()
        {
            var rng = new Random(3811);
            var huge = new Complex[4096];
            var plain = new Complex[huge.Length];
            double unit = Math.Pow(2, 512) * huge.Length / 2;
            foreach (double low in new[] { 0.5, 0.7 })                      // powers in [2^1023, 1.44·2^1023), and mostly past 2^1024
            {
                for (int i = 0; i < huge.Length; i++)
                {
                    huge[i] = new Complex((low + 0.1 * rng.NextDouble()) * unit, (low + 0.1 * rng.NextDouble()) * unit);
                    plain[i] = new Complex((0.45 + 0.05 * rng.NextDouble()) * unit, (0.45 + 0.05 * rng.NextDouble()) * unit);
                }
                double sink = 0;
                CheckFast(() => sink += Spectrum.Power(huge)[1], () => sink += Spectrum.Power(plain)[1], BoundPower, 0.3, "bins with parts from " + low + "·2^512·d against powers under 2^1023");
            }
        }

        private const double BoundPower = 2.4;

        // ---------- SavitzkyGolay: windows mixing normal and subnormal samples ----------

        // Windows of w samples (one inside output, at w/2) with one pair of samples ±2^-300·2^j placed symmetrically about
        // the centre (their products exact, and their sum too: opposite signs cancel to (c − c')·2^-300·2^j, exactly), the
        // rest subnormal (each weighted value subnormal, summed apart). Checked against the exact weighted sum (the
        // centre weights read back by smoothing a unit impulse, which gives each exactly) within (w + 2)·ε of the pair's
        // sum and the tiny terms' sizes, plus 2^-1073: summed with the pair, the tiny terms were lost below its ulp.
        public void SavitzkyGolay_MixedWindows_StayClose()
        {
            var rng = new Random(3812);
            for (int trial = 0; trial < 3000; trial++)
            {
                int w = 5 + 2 * rng.Next(19), order = rng.Next(Math.Min(7, w - 1)), half = w / 2;
                var impulse = new double[3 * w];
                impulse[w + half] = 1;
                double[] row = SavitzkyGolay.Smooth(impulse, w, order);
                var c = new double[w];
                for (int k = 0; k < w; k++) c[k] = row[w + half - k + half];        // output w + half − k + half weighs sample w + half by c[k]
                var x = new double[w];
                for (int k = 0; k < w; k++)
                    x[k] = (rng.Next(2) == 0 ? -1 : 1) * (1 + rng.NextDouble()) * Math.Pow(2, -1074 + rng.Next(51));     // subnormal
                int at = rng.Next(half);
                double big = (rng.Next(2) == 0 ? -1 : 1) * Math.Pow(2, -300 + rng.Next(4));
                x[at] = big;
                x[w - 1 - at] = trial % 5 == 0 ? big : -big;
                double got = SavitzkyGolay.Smooth(x, w, order)[half];
                BigInteger exact = 0, size = 0, pair = 0;
                for (int k = 0; k < w; k++)
                {
                    BigInteger t = Units(c[k]) * Units(x[k]);
                    exact += t;
                    if (k == at || k == w - 1 - at) pair += t;
                    else size += BigInteger.Abs(t);
                }
                size += BigInteger.Abs(pair);
                BigInteger diff = BigInteger.Abs((Units(got) << 1074) - exact), bound = ((size * (w + 2)) >> 52) + (BigInteger.One << 1074) * 2;
                if (diff > bound)
                    throw new CheckFailedException("trial " + trial + ", w = " + w + ", order " + order + ": " + got.ToString("R") + " for " + Nearest(exact, -2148).ToString("R"));
            }
        }

        // Alternating samples near 0.5 and near 0.5·1e-310 at w = 31, order 3, took 5.4 times as long as samples near 0.5
        // and 0.5·1e-300: each subnormal product a microcode assist. Now about twice (the small ones are scaled up apart).
        public void SavitzkyGolay_MixedWindows_AreFast()
        {
            var rng = new Random(3813);
            int n = 100000;
            var mixed = new double[n];
            var plain = new double[n];
            for (int i = 0; i < n; i++)
            {
                double v = rng.NextDouble() - 0.5;
                mixed[i] = i % 2 == 0 ? v : v * 1e-310;
                plain[i] = i % 2 == 0 ? v : v * 1e-300;
            }
            CheckFast(() => SavitzkyGolay.Smooth(mixed, 31, 3), () => SavitzkyGolay.Smooth(plain, 31, 3), BoundSmooth, 0.3, "windows of normal and subnormal samples against normal and 1e-300");
        }

        private const double BoundSmooth = 3;

        // ---------- Quantizer: subnormal centres and values ----------

        // The centre of code c by brute force: (min·2^(N+1) + (2c + 1)·range) / 2^(N+1), rounded once.
        private static double ExactCenter(int c, int bits, double min, double max)
            => Nearest((Units(min) << (bits + 1)) + (2 * (BigInteger)c + 1) * (Units(max) - Units(min)), -1074 - bits - 1);

        // Ranges whose centres are subnormal or near it (the larger end 2^-1035 to 2^-990, some under 2^-500 wide so taken
        // 2^600 up, among them [0, 1e-310] and [0, 4e-308]), the smaller end 0, tiny, or of either sign. Codes and centres
        // (bitwise, −0 included) of values at centres, on edges, ulps from them and inside, against brute force.
        public void Quantize_SubnormalCentres_MatchExact()
        {
            var rng = new Random(3814);
            for (int trial = 0; trial < 4000; trial++)
            {
                int bits = 1 + rng.Next(trial % 3 == 0 ? 16 : 30);
                double max, min;
                if (trial < 2) { max = trial == 0 ? 1e-310 : 4e-308; min = 0; bits = 16; }
                else
                {
                    max = Math.Abs(At(rng, -1035 + rng.Next(46)));
                    int kind = rng.Next(4);
                    min = kind == 0 ? 0 : kind == 1 ? (rng.Next(2) == 0 ? -1 : 1) * double.Epsilon * rng.Next(1, 100)
                        : kind == 2 ? -max * rng.NextDouble() * 2 : max * rng.NextDouble();
                    if (rng.Next(2) == 0) { double t = -max; max = -min; min = t; }
                }
                Quantizer q;
                try { q = new Quantizer(bits, min, max); }
                catch (ArgumentException) { continue; }
                long levels = 1L << bits;
                int count = trial < 2 ? 65536 * 3 : 30;
                for (int j = 0; j < count; j++)
                {
                    long c = trial < 2 ? j / 3 : (long)(rng.NextDouble() * levels);
                    int kind = trial < 2 ? j % 3 : rng.Next(4);
                    double v = kind == 0 ? ExactCenter((int)c, bits, min, max) : kind == 1 ? Ulps(EdgeOf(c, bits, min, max), rng.Next(-2, 3))
                        : kind == 2 ? Ulps(ExactCenter((int)c, bits, min, max), rng.Next(-2, 3)) : min + rng.NextDouble() * (max - min);
                    int got = q.Code(v), want = ExactCode(v, bits, min, max);
                    double centre = q.Quantize(v), wantCentre = ExactCenter(want, bits, min, max);
                    if (got != want || BitConverter.DoubleToInt64Bits(centre) != BitConverter.DoubleToInt64Bits(wantCentre))
                        throw new CheckFailedException("trial " + trial + ", " + bits + " bits over [" + min.ToString("R") + ", " + max.ToString("R") + "], " + v.ToString("R") + ": " + got + ", " + centre.ToString("R") + " for " + want + ", " + wantCentre.ToString("R"));
                }
            }
        }

        // Over [0, 4e-308] at 16 bits, values under 2^-1022 (subnormal centres) took 12 times as long as values over the
        // rest: a centre on a half quantum was rounded to even, away from the error term, and refused. Over [0, 1e-310]
        // (taken 2^600 up) Code took 7.8 times as long as over [0, 1e-200], Quantize 3.4: the scaling and the centre's
        // scaling back were microcode assists.
        public void Quantize_SubnormalCentres_AreFast()
        {
            var rng = new Random(3815);
            var low = new double[65536];
            var high = new double[low.Length];
            var narrow = new double[low.Length];
            var plain = new double[low.Length];
            for (int i = 0; i < low.Length; i++)
            {
                double u = rng.NextDouble();
                low[i] = u * 2.2250738585072014E-308;
                high[i] = 2.2250738585072014E-308 + u * (4e-308 - 2.2250738585072014E-308);
                narrow[i] = u * 1e-310;
                plain[i] = u * 1e-200;
            }
            var wide = new Quantizer(16, 0, 4e-308);
            var qn = new Quantizer(16, 0, 1e-310);
            var qp = new Quantizer(16, 0, 1e-200);
            double sink = 0;
            CheckFast(() => { foreach (double v in low) sink += wide.Quantize(v); }, () => { foreach (double v in high) sink += wide.Quantize(v); }, BoundCentre, 0.3, "subnormal centres over [0, 4e-308] against normal ones");
            CheckFast(() => { foreach (double v in narrow) sink += qn.Code(v); }, () => { foreach (double v in plain) sink += qp.Code(v); }, BoundCentre, 0.3, "Code over [0, 1e-310] against [0, 1e-200]");
            CheckFast(() => { foreach (double v in narrow) sink += qn.Quantize(v); }, () => { foreach (double v in plain) sink += qp.Quantize(v); }, BoundCentre, 0.3, "Quantize over [0, 1e-310] against [0, 1e-200]");
        }

        private const double BoundCentre = 2.4;

        // ---------- Convolution: cancelling elements under 2^-900 ----------

        // Difference kernels (2 to 8 taps, summing to 0 or nearly) over sines and random data of amplitude 2^-975 to
        // 2^-880, so elements cancel at every scale around 2^-900, subnormal results among them. An element whose terms
        // cancel (their sizes past 4096 times the sum) or under 2^-971 is rounded once: against the exact sum, bitwise.
        // The rest keep the plain sum: within (taps + 1)·ε of the terms' sizes.
        public void Convolve_CancellingTinyElements_MatchExact()
        {
            var rng = new Random(3816);
            for (int trial = 0; trial < 1500; trial++)
            {
                int taps = 2 + rng.Next(7), n = 1 + rng.Next(60);
                var kernel = new double[taps];
                double total = 0;
                for (int k = 0; k < taps - 1; k++) { kernel[k] = rng.Next(-8, 9) * (rng.Next(3) == 0 ? 1 + rng.NextDouble() : 1); total += kernel[k]; }
                kernel[taps - 1] = rng.Next(2) == 0 ? -total : -total * (1 + Math.Pow(2, -40 - rng.Next(13)));
                double scale = Math.Pow(2, -975 + rng.Next(96));
                var x = new double[n];
                for (int i = 0; i < n; i++) x[i] = scale * (trial % 2 == 0 ? Math.Sin(0.05 * i + trial) : rng.NextDouble() - 0.5);
                double[] got = Convolution.Convolve(x, kernel);
                for (int k = 0; k < got.Length; k++)
                {
                    BigInteger sum = 0, size = 0;
                    for (int i = Math.Max(0, k - (taps - 1)); i <= Math.Min(n - 1, k); i++)
                    {
                        BigInteger t = Units(x[i]) * Units(kernel[k - i]);
                        sum += t;
                        size += BigInteger.Abs(t);
                    }
                    double want = Nearest(sum, -2148);
                    bool once = size >= 4096 * BigInteger.Abs(sum) || Math.Abs(want) < Math.Pow(2, -971);
                    if (once ? got[k] != want : BigInteger.Abs((Units(got[k]) << 1074) - sum) > (size * (taps + 1)) >> 52)
                        throw new CheckFailedException("trial " + trial + ", element " + k + ": " + got[k].ToString("R") + " for " + want.ToString("R"));
                }
            }
        }

        // [1, −1] over a sine of amplitude 2^-900 took 4 times as long as of 2^-890: a cancelling element tried the
        // subnormal sum first, which cannot settle a normal one.
        public void Convolve_CancellingTinyElements_AreFast()
        {
            int n = 100000;
            var low = new double[n];
            var plain = new double[n];
            for (int i = 0; i < n; i++)
            {
                double s = Math.Sin(0.001 * i);
                low[i] = s * Math.Pow(2, -900);
                plain[i] = s * Math.Pow(2, -890);
            }
            var kernel = new[] { 1.0, -1.0 };
            CheckFast(() => Convolution.Convolve(low, kernel), () => Convolution.Convolve(plain, kernel), BoundConvolve, 0.3, "[1, −1] over a sine of 2^-900 against 2^-890");
        }

        private const double BoundConvolve = 2.4;
    }
}
