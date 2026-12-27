using System;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 371 (Signal analysis, thirty-third pass). Each test failed before its fix, or guards a new
    // path against an exact reference. Timing tests time the slow and the plain input in turns, so a burst of load slows
    // both.
    public sealed class SignalReview371Tests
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

        // num/den·2^e rounded once (ties to even): the quotient taken to 120 bits past den's, the rest kept as a sticky bit.
        private static double NearestRatio(BigInteger num, BigInteger den, int e)
        {
            if (num.IsZero) return 0;
            bool negative = num.Sign < 0;
            // A quotient of 120 bits or more whatever den's size (10^315 took the old fixed 120 to 0), plus a sticky bit
            int shift = (int)Math.Ceiling(BigInteger.Log(den, 2)) + 120;
            BigInteger q = BigInteger.DivRem(BigInteger.Abs(num) << shift, den, out BigInteger rem);
            double r = Nearest((q << 1) | (rem.IsZero ? BigInteger.Zero : BigInteger.One), e - shift - 1);
            return negative ? -r : r;
        }

        // ---------- TimeDelayEstimate: compensated pairs compared unnormalised ----------

        // A reference of identical samples against a long signal of the same value with a few ulps of noise: the
        // correlation at lag k is the reference value times the sum of the overlapping samples, all of one binade, so the
        // exact peak is the largest window sum of their mantissas (ties to the lag nearest 0, then −k). Compared by Hi
        // first, unnormalised pairs whose Lo held many ulps of Hi picked lag 18504 over lag 30646, 429 sample ulps larger.
        public void CrossCorrelationPeak_UlpNoise_FindsExactPeak()
        {
            foreach (var (length, n, spread, seed) in new[] { (700, 32768, 8, 5), (1000, 65536, 8, 1), (500, 32768, 4, 6), (300, 16384, 16, 7), (700, 32768, 8, 9), (700, 32768, 8, 10) })
            {
                var rng = new Random(seed);
                var reference = new double[length];
                for (int i = 0; i < length; i++) reference[i] = 0.1;
                long baseBits = BitConverter.DoubleToInt64Bits(0.1);
                var delayed = new double[n];
                for (int i = 0; i < n; i++) delayed[i] = BitConverter.Int64BitsToDouble(baseBits + rng.Next(-spread, spread + 1));
                var prefix = new long[n + 1];
                for (int i = 0; i < n; i++) prefix[i + 1] = prefix[i] + Decompose(delayed[i]).Mantissa;
                long best = -1;
                int bestLag = 0;
                for (int k = -(length - 1); k <= n - 1; k++)
                {
                    long s = prefix[Math.Min(length + k, n)] - prefix[Math.Max(k, 0)];
                    if (s > best || (s == best && (Math.Abs(k) < Math.Abs(bestLag) || (Math.Abs(k) == Math.Abs(bestLag) && k < bestLag)))) { best = s; bestLag = k; }
                }
                var (lag, _) = TimeDelayEstimate.CrossCorrelationPeak(reference, delayed);
                if (lag != bestLag)
                {
                    long at = prefix[Math.Min(length + lag, n)] - prefix[Math.Max(lag, 0)];
                    throw new CheckFailedException("length " + length + ", n " + n + ", seed " + seed + ": lag " + lag + " for " + bestLag + ", " + (best - at) + " sample ulps short");
                }
            }
        }

        // ---------- LevelConversions.FromDb: results under 10^-307 ----------

        // 10^(db/per) as the library splits it, db = per·q + r: 10^(r/per) (one Math.Pow, taken as exact here) times 10^q,
        // rounded once.
        private static double ExactFromDb(double db, double per)
        {
            double q = Math.Floor(db / per), r = db - per * q;
            var (m, e) = Decompose(Math.Pow(10.0, r / per));
            return q >= 0 ? Nearest(m * BigInteger.Pow(10, (int)q), e) : NearestRatio(m, BigInteger.Pow(10, -(int)q), e);
        }

        // Levels near and below 10^-307, where 10^q was three Math.Pow results multiplied (6% were 1 to 3 ulps off:
        // −3070.54283238507 dB of power gave 8.825041604580939e-308 for …942e-308), and across ±400 decades: within an ulp
        // of 10^(r/per)·10^q, against brute force.
        public void DbToPower_Subnormal_WithinAnUlp()
        {
            var rng = new Random(3711);
            double repro = LevelConversions.DbToPower(-3070.54283238507);
            double near = 8.825041604580942e-308;
            if (repro != near && repro != Ulps(near, 1) && repro != Ulps(near, -1))
                throw new CheckFailedException("−3070.54283238507 dB: " + repro.ToString("R"));
            for (int trial = 0; trial < 40000; trial++)
            {
                bool power = trial % 2 == 0;
                double per = power ? 10 : 20;
                double db = trial % 4 < 3 ? -(3060 + rng.NextDouble() * 180) * per / 10 : (rng.NextDouble() * 2 - 1) * 400 * per;
                double got = power ? LevelConversions.DbToPower(db) : LevelConversions.DbToAmplitude(db), want = ExactFromDb(db, per);
                if (got != want && got != Ulps(want, 1) && got != Ulps(want, -1))
                    throw new CheckFailedException((power ? "power " : "amplitude ") + db.ToString("R") + " dB: " + got.ToString("R") + " for " + want.ToString("R"));
            }
        }

        // ---------- Quantizer: values under 1 over a huge symmetric range ----------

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

        // [−M, M] with M from 2^900 to double.MaxValue (no grid: the step is past 2^900; an edge exactly at 0), and the
        // same with the top end a few ulps off (an edge beside 0): values under 1 (normal, subnormal, ±0) and a few on or
        // near the edges about 0, against brute force.
        public void Code_HugeRangeSmallValues_MatchExact()
        {
            var rng = new Random(3712);
            for (int trial = 0; trial < 600; trial++)
            {
                int bits = 1 + rng.Next(30);
                double m = trial % 5 == 0 ? double.MaxValue : (1 + rng.NextDouble()) * Math.Pow(2, 900 + rng.Next(124));
                if (double.IsInfinity(m)) m = double.MaxValue;
                // Symmetric (a grid range), or the top end moved by a few ulps (off the grid, with an edge beside 0)
                double min = -m, max = trial % 3 == 0 ? Ulps(m, rng.Next(-40, 41)) : m;
                if (double.IsInfinity(max) || double.IsNaN(max)) max = m;
                var q = new Quantizer(bits, min, max);
                long levels = 1L << bits;
                for (int j = 0; j < 40; j++)
                {
                    double v = j % 8 == 7 ? Ulps(EdgeOf(Math.Max(0, Math.Min(levels, levels / 2 + rng.Next(-2, 3))), bits, min, max), rng.Next(-2, 3))
                        : j % 8 == 6 ? (rng.Next(2) == 0 ? 0.0 : -0.0)
                        : (rng.Next(2) == 0 ? -1 : 1) * rng.NextDouble() * Math.Pow(2, -rng.Next(1080));
                    if (double.IsInfinity(v) || double.IsNaN(v)) continue;
                    int got = q.Code(v), want = ExactCode(v, bits, min, max);
                    if (got != want)
                        throw new CheckFailedException("trial " + trial + ", " + bits + " bits over [" + min.ToString("R") + ", " + max.ToString("R") + "], " + v.ToString("R") + ": " + got + " for " + want);
                }
            }
        }

        // Over [−M, M] every value under 1 lies on the edge at 0 within the doubles' rounding. A step past 2^900 (M past
        // about 2^914 at 16 bits) has no grid, and such values go to NearSign, which sent those under 2^-1022 of the
        // scaling (all under 1 beside ±2^1022) to EdgeSign: over ±2^1022 and ±double.MaxValue 3.5 times as long as over
        // ±1e10 (a grid range), and over [−2^1022, 2^1022 + 2^970] 3.4 times as long as values beside the edge at 0 of
        // [−1, 1 + 2^-52].
        public void Code_HugeRangeSmallValues_AreFast()
        {
            var rng = new Random(3713);
            var values = new double[100000];
            var near = new double[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = rng.NextDouble() * 2 - 1;
                near[i] = values[i] * Math.Pow(2, -30);
            }
            var grid = new Quantizer(16, -1e10, 1e10);
            int sink = 0;
            foreach (double m in new[] { 1e300, Math.Pow(2, 1022), double.MaxValue })
            {
                var huge = new Quantizer(16, -m, m);
                CheckFast(() => { foreach (double v in values) sink += huge.Code(v); }, () => { foreach (double v in values) sink += grid.Code(v); }, BoundQuantizer, 0.3,
                    "values under 1 over ±" + m + " against ±1e10");
            }
            var off = new Quantizer(16, -Math.Pow(2, 1022), Math.Pow(2, 1022) + Math.Pow(2, 970));
            var plain = new Quantizer(16, -1, 1 + Math.Pow(2, -52));
            CheckFast(() => { foreach (double v in values) sink += off.Code(v); }, () => { foreach (double v in near) sink += plain.Code(v); }, BoundQuantizer, 0.3,
                "values under 1 over [−2^1022, 2^1022 + 2^970] against values under 2^-30 over [−1, 1 + 2^-52]");
        }

        private const double BoundQuantizer = 1.6;

        // ---------- Convolution: a subnormal result's grid pick ----------

        // Single products and short sums whose results are subnormal: rounded once, bitwise. Where the plain sum's nearest
        // grid point was a quantum off the one its error decides, the element went to the exact sum
        // ([2.6096180326350084e-307] ∗ [0.06501234349096774], whose result is 1.6965738391789065e-308, and 1561 of 10,201
        // such single products).
        public void Convolve_SubnormalResults_MatchExact()
        {
            var rng = new Random(3714);
            double[] repro = Convolution.Convolve(new[] { 2.6096180326350084e-307 }, new[] { 0.06501234349096774 });
            if (repro[0] != 1.6965738391789065e-308) throw new CheckFailedException("repro: " + repro[0].ToString("R"));
            for (int trial = 0; trial < 20000; trial++)
            {
                int n = 1 + rng.Next(trial % 2 == 0 ? 1 : 6), taps = 1 + rng.Next(trial % 2 == 0 ? 1 : 4);
                var x = new double[n];
                var kernel = new double[taps];
                for (int i = 0; i < n; i++) x[i] = At(rng, -1030 + rng.Next(30));
                for (int i = 0; i < taps; i++) kernel[i] = At(rng, -12 + rng.Next(12));
                double[] got = Convolution.Convolve(x, kernel);
                for (int k = 0; k < got.Length; k++)
                {
                    BigInteger sum = 0;
                    for (int i = Math.Max(0, k - (taps - 1)); i <= Math.Min(n - 1, k); i++) sum += Units(x[i]) * Units(kernel[k - i]);
                    double want = Nearest(sum, -2148);
                    if (Math.Abs(want) < 2.2250738585072014E-308 && got[k] != want)
                        throw new CheckFailedException("trial " + trial + ", element " + k + ": " + got[k].ToString("R") + " for " + want.ToString("R"));
                }
            }
        }

        // Kernels of 1 to 3 taps over samples near 1e-306 (results about the bottom of the normal range), 1e-300 and 1e-310
        // against 1e-290: elements whose sum rounded to the grid point beside the right one, or lay exactly on a midpoint,
        // went exact; the sum at scale 1 was tried where every product is under 2^-900; and scale·ε, n·ε and the scaling
        // back of a subnormal result were microcode assists. A gain of 0.0123 took 56 times as long near 1e-306 as near
        // 1e-290, [1, 1] 17 to 19 times, 3 taps 11 to 18 times.
        public void Convolve_TinyResults_AreFast()
        {
            var rng = new Random(3715);
            int n = 100000;
            var u = new double[n];
            for (int i = 0; i < n; i++) u[i] = 1 + rng.NextDouble();
            var plain = new double[n];
            for (int i = 0; i < n; i++) plain[i] = u[i] * 1e-290;
            var kernels = new[] { new[] { 0.0123 }, new[] { 1.0, 1.0 }, new[] { 0.3, 0.4, 0.3 } };
            var scales = new[] { 1e-306, 1e-300, 1e-310 };
            for (int s = 0; s < scales.Length; s++)
            {
                var low = new double[n];
                for (int i = 0; i < n; i++) low[i] = u[i] * scales[s];
                for (int j = 0; j < kernels.Length; j++)
                {
                    var kernel = kernels[j];
                    CheckFast(() => Convolution.Convolve(low, kernel), () => Convolution.Convolve(plain, kernel), BoundConvolve[s, j], 0.3,
                        kernel.Length + " taps over " + scales[s] + " against 1e-290");
                }
            }
        }

        // Each about 1.6 times this machine's ratio after the fix: an element below 2^-970 is summed twice, plainly and then
        // scaled up, so these stay well above 1 (the class doc says so). On .NET Framework, whose products are split
        // without a fused multiply-add, the fix measured 4.5 to 11 times and the old code 12 to 31, so its bounds sit
        // between (closest at 3 taps near 1e-306, 7.7 against 12.5).
        private static readonly double[,] BoundConvolve = OnFramework
            ? new double[,] { { 16, 10, 10.5 }, { 10, 10, 10.5 }, { 9, 8, 10 } }
            : new double[,] { { 9, 8, 8 }, { 8, 8, 8 }, { 5, 5, 6 } };

        private static bool OnFramework => RuntimeInformation.FrameworkDescription.StartsWith(".NET Framework", StringComparison.Ordinal);

        // (2k + 1)·2^-537 ∗ [2^-538, 2^-600]: each element is the midpoint (k + ½)·2^-1074 plus a term about 2^-62 of it,
        // and its plain sum 2^600 up rounds onto the midpoint. Rounded to even there, k + ½ went down half the time, a
        // quantum from the true side; and the check against half a quantum kept a margin of 2^-20 of it, which the true
        // distance (2^-40 short of a half) never cleared. Every element went exact: against the same signal 2^600 up
        // (normal products) 30 times as long (41 on .NET Framework, where the fix measured 13).
        public void Convolve_SubnormalMidpoints_AreFast()
        {
            var rng = new Random(3716);
            var a = new double[100000];
            for (int i = 0; i < a.Length; i++) a[i] = (2 * rng.Next(4, 1 << 20) + 1) * Math.Pow(2, -537);
            var kernel = new[] { Math.Pow(2, -538), Math.Pow(2, -600) };
            var got = Convolution.Convolve(a, kernel);
            for (int i = 1; i < a.Length; i++)
            {
                long k = (long)(a[i] / Math.Pow(2, -537)) / 2;
                if (BitConverter.DoubleToInt64Bits(got[i]) != k + 1)
                    throw new CheckFailedException("element " + i + ": " + got[i].ToString("R") + " for " + (k + 1) + " units");
            }
            var normal = new double[a.Length];
            for (int i = 0; i < a.Length; i++) normal[i] = a[i] * Math.Pow(2, 600);
            CheckFast(() => Convolution.Convolve(a, kernel), () => Convolution.Convolve(normal, kernel), BoundConvolveMidpoints, 0.3,
                "sums just past a subnormal midpoint against 2^600 up");
        }

        private static readonly double BoundConvolveMidpoints = OnFramework ? 22 : 10;

        // ---------- Spectrum.Power: subnormal results ----------

        // Bins whose parts are near 2^-515 (powers, over (n/2)², subnormal) against parts near 1: units·ε was a microcode
        // assist each, 2.4 times as long.
        public void Power_SubnormalResults_AreFast()
        {
            var rng = new Random(3716);
            int n = 1 << 16;
            var low = new Complex[n];
            var plain = new Complex[n];
            double scale = Math.Pow(2, -515);
            for (int i = 0; i < n; i++)
            {
                double re = rng.NextDouble() * 2 - 1, im = rng.NextDouble() * 2 - 1;
                low[i] = new Complex(re * scale, im * scale);
                plain[i] = new Complex(re, im);
            }
            CheckFast(() => Spectrum.Power(low), () => Spectrum.Power(plain), BoundPower, 0.3, "powers of parts near 2^-515 against near 1");
        }

        private const double BoundPower = 1.6;

        // ---------- Resample.Decimate: blocks of subnormal samples ----------

        // The mean of a block by brute force, rounded once; −0 for a negative mean that rounds to 0 or a block of −0 alone.
        private static double ExactMean(double[] samples, int start, int count)
        {
            BigInteger sum = BigInteger.Zero;
            bool negativeZeros = true;
            for (int j = 0; j < count; j++)
            {
                sum += Units(samples[start + j]);
                negativeZeros &= BitConverter.DoubleToInt64Bits(samples[start + j]) == long.MinValue;
            }
            double mean = NearestRatio(sum, count, -1074);
            return mean == 0 && (sum.Sign < 0 || negativeZeros) ? -0.0 : mean;
        }

        // Blocks of subnormal samples (either sign, zeros and −0 among them, some of −0 alone) by 2 to 3000 (past the
        // integer path's 2048): against brute force, bitwise.
        public void Decimate_SubnormalBlocks_MatchExact()
        {
            var rng = new Random(3717);
            for (int trial = 0; trial < 3000; trial++)
            {
                int factor = trial % 50 == 0 ? 2040 + rng.Next(960) : 2 + rng.Next(trial % 3 == 0 ? 2 : 40);
                var x = new double[factor * (1 + rng.Next(4))];
                int kind = trial % 4;
                for (int i = 0; i < x.Length; i++)
                {
                    int pick = rng.Next(10);
                    x[i] = kind == 3 && pick < 8 ? -0.0
                        : pick == 0 ? 0.0 : pick == 1 ? -0.0
                        : (rng.Next(2) == 0 ? -1 : 1) * BitConverter.Int64BitsToDouble(1 + (long)(rng.NextDouble() * (kind == 1 ? 8 : 0xFFFFFFFFFFFFE)));
                }
                double[] got = Resample.Decimate(x, factor);
                for (int b = 0; b < got.Length; b++)
                {
                    double want = ExactMean(x, b * factor, factor);
                    if (BitConverter.DoubleToInt64Bits(got[b]) != BitConverter.DoubleToInt64Bits(want))
                        throw new CheckFailedException("trial " + trial + ", by " + factor + ", block " + b + ": " + got[b].ToString("R") + " for " + want.ToString("R"));
                }
            }
        }

        // By 2, half of the means of samples near 1e-310 fall on a midpoint of the subnormal grid and went to the exact
        // midpoint check: 2.3 times as long as samples near 1.
        public void Decimate_SubnormalBlocks_AreFast()
        {
            var rng = new Random(3718);
            var low = new double[1 << 18];
            var plain = new double[low.Length];
            for (int i = 0; i < low.Length; i++)
            {
                double u = rng.NextDouble() * 2 - 1;
                low[i] = u * 1e-310;
                plain[i] = u;
            }
            CheckFast(() => Resample.Decimate(low, 2), () => Resample.Decimate(plain, 2), BoundDecimate, 0.3, "by 2 near 1e-310 against near 1");
        }

        private const double BoundDecimate = 1.6;
    }
}
