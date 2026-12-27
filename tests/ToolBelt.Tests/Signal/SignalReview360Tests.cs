using System;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 360 (Signal analysis, twenty-second pass). Each test failed before its fix. The timing
    // tests compare against the same method on an input that never took the slow path, so a loaded machine slows both.
    public sealed class SignalReview360Tests
    {
        // The slow input against the plain one, timed in turns (the best of three runs each, after three of each to warm up:
        // helpers called per element reach optimized code), so a burst of load slows both; three attempts, each side's best over
        // all of them compared once (R387-1, round 389: passing on any one attempt let a burst that slowed only the plain
        // runs pass slow code). Until round 378 each side was timed apart (one verify timed 18 ms against 2).
        private static void CheckFast(Action slow, Action plain, double bound, double slack, string what)
        {
            for (int i = 0; i < 3; i++) { slow(); plain(); }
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

        // ---------- Convolution: the exact path ----------

        // A difference kernel over a smooth signal cancels on every element, and each was summed exactly through a
        // BigInteger built from the whole accumulator: 13 times as long as a sum kernel over the same signal.
        public void Convolve_CancellingEverywhere_IsFast()
        {
            var smooth = new double[400000];
            for (int i = 0; i < smooth.Length; i++) smooth[i] = Math.Sin(i * 0.001);
            CheckFast(() => Convolution.Convolve(smooth, new double[] { 1, -1 }), () => Convolution.Convolve(smooth, new double[] { 1, 1 }),
                CancelBound, 30, "cancelling");
        }

        // A zero-sum kernel over a constant cancels on every element to a sum the doubles' first-order error bound cannot
        // settle; with the errors' own errors kept it settles them, at 2.4 to 2.7 times a kernel over noise against 4.1
        // for the accumulator alone (and 6.3 to 6.5 when every element tried the looser bound first and then the accumulator).
        // Round 364 put the method on arrays, which made the kernel over noise 5 times as fast, so the yardstick is now a
        // plain direct convolution written here: the zero-sum kernel took 15 to 16 times it before round 364 and 6.3 after.
        public void Convolve_ZeroSumKernelOverConstant_IsFast()
        {
            var rng = new Random(3608);
            var noise = new double[1000];
            double mean = 0;
            for (int i = 0; i < noise.Length; i++) { noise[i] = rng.NextDouble(); mean += noise[i]; }
            mean /= noise.Length;
            var kernel = new double[noise.Length];
            for (int i = 0; i < kernel.Length; i++) kernel[i] = noise[i] - mean;
            var random = new double[20000];
            for (int i = 0; i < random.Length; i++) random[i] = rng.NextDouble() - 0.5;
            // 1 leaves every product exact; 0.1 makes them inexact, so the errors' errors are not all 0. The margin over the
            // old code is narrow, so the two are timed in turns (a burst of load then slows both) and a level gets three
            // attempts: load only slows code, so one pass shows the speed is there.
            foreach (double level in new[] { 1, 0.1 })
            {
                var dc = new double[random.Length];
                for (int i = 0; i < dc.Length; i++) dc[i] = level;
                for (int i = 0; i < 2; i++) { DirectConvolve(dc, kernel); Convolution.Convolve(dc, kernel); }
                string seen = "";
                bool fast = false;
                for (int attempt = 0; attempt < 3 && !fast; attempt++)
                {
                    double plain = double.MaxValue, cancelling = double.MaxValue;
                    for (int i = 0; i < 3; i++)
                    {
                        var watch = Stopwatch.StartNew();
                        DirectConvolve(dc, kernel);
                        plain = Math.Min(plain, watch.Elapsed.TotalMilliseconds);
                        watch.Restart();
                        Convolution.Convolve(dc, kernel);
                        cancelling = Math.Min(cancelling, watch.Elapsed.TotalMilliseconds);
                    }
                    fast = cancelling < ZeroSumBound * plain + 10;
                    seen += " " + cancelling + "/" + plain + " ms";
                }
                Check.True(fast, "level " + level + ", cancelling/plain:" + seen);
            }
        }

        // The direct convolution with no rescue.
        private static double[] DirectConvolve(double[] a, double[] b)
        {
            var r = new double[a.Length + b.Length - 1];
            for (int i = 0; i < a.Length; i++)
                for (int j = 0; j < b.Length; j++) r[i + j] += a[i] * b[j];
            return r;
        }

        // Elements exactly 0, or of tiny products, went through a re-sum of scaled inputs (two Math.Pow calls a term): [1, −1]
        // over a constant 5 times as long as [1, 1], 1e-200 products 38 times as long as 1e-200 times 1.
        public void Convolve_ZeroAndTinyElements_AreFast()
        {
            var ones = new double[200000];
            var tiny = new double[ones.Length];
            for (int i = 0; i < ones.Length; i++) { ones[i] = 1; tiny[i] = 1e-200 * (1 + (i % 5)); }
            CheckFast(() => Convolution.Convolve(ones, new double[] { 1, -1, 1, -1 }), () => Convolution.Convolve(ones, new double[] { 1, 1, 1, 1 }),
                ZeroBound, 5, "zero elements");
            CheckFast(() => Convolution.Convolve(tiny, new double[] { 1e-200, 2e-200, 3e-200, 4e-200 }), () => Convolution.Convolve(tiny, new double[] { 1, 2, 3, 4 }),
                TinyBound, 30, "tiny products");
        }

        // Every element whose plain sum lands below 2^-970 is the exact sum rounded once, as the docs say: one that stayed
        // normal kept its plain rounding (1,686 of 6,000 such elements were an ulp off).
        public void Convolve_NearSubnormal_IsExact()
        {
            var a0 = new[] { 1.1392378155556871E-305, 1.45058306E-316, 2.121995791E-314, 6.379731767111848E-304, -2.213E-321 };
            var b0 = new[] { 7.52316384526264E-36, -1073741824, -6.359363792853577E-168, -6.661338147750939E-16 };
            Check.Equal(BitConverter.Int64BitsToDouble(unchecked((long)0x80B0000000000001UL)), Convolution.Convolve(a0, b0)[3]);
            var rng = new Random(3601);
            int checkedTiny = 0;
            for (int trial = 0; trial < 3000; trial++)
            {
                int na = 1 + rng.Next(8), nb = 1 + rng.Next(8);
                var a = new double[na];
                var b = new double[nb];
                int ea = rng.Next(-1074, -200), eb = -1000 - ea + rng.Next(-60, 30);
                for (int i = 0; i < na; i++) a[i] = (rng.NextDouble() - 0.5) * Math.Pow(2, ea + rng.Next(-20, 20));
                for (int j = 0; j < nb; j++) b[j] = (rng.NextDouble() - 0.5) * Math.Pow(2, Math.Max(-1074, eb + rng.Next(-20, 20)));
                var got = Convolution.Convolve(a, b);
                for (int k = 0; k < got.Length; k++)
                {
                    BigInteger sum = BigInteger.Zero;
                    for (int i = Math.Max(0, k - (nb - 1)); i <= Math.Min(na - 1, k); i++) sum += Scaled(a[i]) * Scaled(b[k - i]);
                    double want = Nearest(sum, -2 * Offset, BigInteger.One);
                    if (Math.Abs(want) >= 5.010420900022432E-293) continue;                // 2^-971: plainly below 2^-970
                    checkedTiny++;
                    if (BitConverter.DoubleToInt64Bits(got[k]) != BitConverter.DoubleToInt64Bits(want) && !(got[k] == 0 && want == 0))
                        throw new CheckFailedException($"trial {trial} element {k}: {got[k]:R} for {want:R}");
                }
            }
            Check.True(checkedTiny > 3000, "only " + checkedTiny + " tiny elements");
        }

        // The touched-digit accumulator against the exact sum, rounded once, on elements built to cancel at every scale:
        // whole periods, exact zeros, terms from 2^-1074 to near the top of the range, and sums that overflow.
        public void Convolve_ExactElements_MatchReference()
        {
            var rng = new Random(3602);
            int cancelled = 0;
            for (int trial = 0; trial < 2000; trial++)
            {
                int na = 1 + rng.Next(30), nb = 1 + rng.Next(30);
                var a = new double[na];
                var b = new double[nb];
                int centre = rng.Next(-560, 1010), spread = rng.Next(0, 500);
                for (int i = 0; i < na; i++)
                    a[i] = (rng.Next(2) == 0 ? 1 : -1) * (1 + rng.NextDouble()) * Math.Pow(2, Math.Max(-1074, Math.Min(1010, centre + rng.Next(-spread, spread + 1))));
                for (int j = 0; j < nb; j++) b[j] = rng.Next(-8, 9) * Math.Pow(2, rng.Next(-12, 12));
                if (trial % 2 == 0)
                {
                    // a constant against a kernel that sums to 0: every element where they overlap fully is exactly 0
                    for (int i = 0; i < na; i++) a[i] = a[0];
                    double total = 0;
                    for (int j = 0; j < nb - 1; j++) total += b[j];
                    b[nb - 1] = -total;
                }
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
                    double want = Nearest(sum, -2 * Offset, BigInteger.One);
                    if (size > 2048 * BigInteger.Abs(sum) || Math.Abs(want) < 5.010420900022432E-293 || double.IsInfinity(want))
                    {
                        cancelled++;
                        if (!Same(got[k], want)) throw new CheckFailedException($"trial {trial} element {k}: {got[k]:R} for {want:R}");
                    }
                }
            }
            Check.True(cancelled > 5000, "only " + cancelled + " exact elements");

            // A large pair that cancels around d plus half its ulp plus a term far smaller: the small term decides the tie, so
            // the sum in doubles is in doubt and only the exact sum rounds it right.
            for (int trial = 0; trial < 4000; trial++)
            {
                double d = (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(-300, 300));
                double ulp = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(d) + 1) - d;
                double big = d * Math.Pow(2, rng.Next(20, 60));
                double tiny = (rng.Next(2) == 0 ? 1 : -1) * ulp * Math.Pow(2, -rng.Next(5, 60));
                var a = new[] { big, d, -big, ulp / 2, tiny };
                double got = Convolution.Convolve(a, new double[] { 1, 1, 1, 1, 1 })[4];
                double want = tiny > 0 ? d + ulp : d;
                if (!Same(got, want)) throw new CheckFailedException($"trial {trial}: {got:R} for {want:R}");
                // the same with the small term and the half ulp each hidden behind a pair of their own: each is lost from
                // the running sum into its error, and the small one then from the errors' sum into theirs
                double big2 = d * Math.Pow(2, rng.Next(70, 90));
                a = new[] { big, d, -big, tiny, big2, ulp / 2, -big2 };
                got = Convolution.Convolve(a, new double[] { 1, 1, 1, 1, 1, 1, 1 })[6];
                if (!Same(got, want)) throw new CheckFailedException($"trial {trial} (hidden): {got:R} for {want:R}");
            }
        }

        // ---------- Resample.Decimate: the exact mean ----------

        // A block whose sum cancelled took the exact mean through BigIntegers: a sine decimated by its period 88 times as long
        // as the same sine offset by 2.
        public void Decimate_ZeroMeanBlocks_AreFast()
        {
            var sine = new double[2000000];
            var offset = new double[sine.Length];
            for (int i = 0; i < sine.Length; i++) { sine[i] = Math.Sin(2 * Math.PI * i / 16); offset[i] = sine[i] + 2; }
            CheckFast(() => Resample.Decimate(sine, 16), () => Resample.Decimate(offset, 16), DecimateBound, 30, "zero-mean against offset");
        }

        // The fixed-point mean against the exact mean rounded once: blocks that cancel to near 0, with subnormal and huge
        // members, and blocks whose sum overflows.
        public void Decimate_ExactMeans_MatchReference()
        {
            var rng = new Random(3603);
            int exact = 0;
            for (int trial = 0; trial < 4000; trial++)
            {
                int factor = 2 + rng.Next(trial % 4 == 0 ? 2000 : 12);
                var block = new double[factor];
                int centre = rng.Next(-1074, 1023), spread = rng.Next(0, 300);
                for (int j = 0; j < factor; j++)
                {
                    int e = Math.Max(-1074, Math.Min(1023, centre + rng.Next(-spread, spread + 1)));
                    block[j] = (rng.Next(2) == 0 ? 1 : -1) * (1 + rng.NextDouble()) * Math.Pow(2, e);
                    if (double.IsInfinity(block[j])) block[j] = double.MaxValue;
                }
                if (trial % 3 == 0) for (int j = 0; j < factor / 2; j++) block[factor - 1 - j] = -block[j];
                if (trial % 3 == 1 && factor > 2) block[factor - 1] = -block[0] - block[1];
                if (Array.Exists(block, x => double.IsInfinity(x))) continue;
                double got = Resample.Decimate(block, factor)[0];
                BigInteger sum = BigInteger.Zero, size = BigInteger.Zero;
                foreach (double x in block) { sum += Scaled(x); size += BigInteger.Abs(Scaled(x)); }
                double want = Nearest(sum, -Offset, factor);
                // the blocks Decimate sums exactly: an overflowed sum, or one under 2^-20 of the members' magnitudes
                double plainSum = 0, magnitude = 0;
                foreach (double x in block) { plainSum += x; magnitude += Math.Abs(x); }
                if (!double.IsInfinity(plainSum) && !double.IsNaN(plainSum) && !(Math.Abs(plainSum) < magnitude * 9.5367431640625e-07)) continue;
                exact++;
                if (!Same(got, want)) throw new CheckFailedException($"trial {trial} (factor {factor}): {got:R} for {want:R}");
            }
            Check.True(exact > 1200, "only " + exact + " exact blocks");

            // Blocks whose mean is a midpoint between doubles plus a term over 100 bits below it, behind a cancelling pair:
            // only the remainder the division drops says the mean is past the midpoint.
            for (int trial = 0; trial < 4000; trial++)
            {
                double d = (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(-800, 300));
                double ulp = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(d) + 1) - d;
                double f = 4 * d, x = f + d, v = x - f;
                double h = ((f - (x - v)) + (d - v)) + 2.5 * ulp;                   // x + h = 5·(d + ulp/2), both exact
                // half the time 1 to 4 times 2^-1074: a fifth of it is below every bit an exact sum can hold, so the quotient
                // is exactly the midpoint and only the remainder is not
                double tiny = (rng.Next(2) == 0 ? 1 : -1) * (trial % 2 == 0 ? (1 + rng.Next(4)) * double.Epsilon : ulp * Math.Pow(2, -rng.Next(100, 200)));
                double big = d * Math.Pow(2, rng.Next(30, 60));
                double got = Resample.Decimate(new[] { big, x, h, tiny, -big }, 5)[0];
                double want = tiny > 0 ? d + ulp : d;
                if (!Same(got, want)) throw new CheckFailedException($"trial {trial}: {got:R} for {want:R}");
            }
        }

        // ---------- PhaseUnwrap.Wrap ----------

        // Every angle past π was reduced exactly through BigIntegers, 50 to 85 times as long as an angle within (−π, π].
        public void Wrap_LargeAngles_AreFast()
        {
            var rng = new Random(3604);
            var small = new double[1000000];
            var large = new double[small.Length];
            for (int i = 0; i < small.Length; i++) { small[i] = (rng.NextDouble() - 0.5) * 6; large[i] = (rng.NextDouble() - 0.5) * 2e6; }
            double sink = 0;
            CheckFast(() => { foreach (double x in large) sink += PhaseUnwrap.Wrap(x) + Math.Sin(x); },
                () => { foreach (double x in small) sink += PhaseUnwrap.Wrap(x) + Math.Sin(x); }, WrapBound, 30, "past π against within");
            GC.KeepAlive(sink);
        }

        // Wrap against the exact remainder modulo 2π (Machin's π to 1,400 bits) rounded once: angles at every scale, and
        // angles nearest a multiple of 2π, where the remainder is far below the angle's ulp.
        public void Wrap_MatchesExactRemainder()
        {
            var rng = new Random(3605);
            BigInteger twoPi = TwoPi(1400);
            for (int trial = 0; trial < 60000; trial++)
            {
                double angle;
                int mode = trial % 4;
                if (mode == 0) angle = (rng.NextDouble() - 0.5) * Math.Pow(2, rng.Next(2, 48));
                else if (mode == 1)
                {
                    double turns = Math.Floor(rng.NextDouble() * Math.Pow(2, rng.Next(1, 40)));
                    angle = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(turns * 2 * Math.PI) + rng.Next(-3, 4));
                }
                else if (mode == 2) angle = (rng.Next(2) == 0 ? 1 : -1) * (Math.PI + rng.NextDouble() * Math.Pow(2, rng.Next(-50, 3)));
                else angle = (rng.Next(2) == 0 ? 1 : -1) * (2 * rng.Next(1, 1 << 20) + 1) * Math.PI * (1 + (rng.NextDouble() - 0.5) * 1e-12);
                if (!(Math.Abs(angle) > Math.PI)) continue;
                // angle·2^Offset modulo 2π·2^1400, in units of 2^-1400
                BigInteger scaled = Scaled(angle) << (1400 - Offset);
                BigInteger r = BigInteger.Remainder(scaled, twoPi);
                if (r > twoPi / 2) r -= twoPi;
                else if (r < -(twoPi / 2)) r += twoPi;
                double want = Nearest(r, -1400, BigInteger.One);
                if (want <= -Math.PI || want > Math.PI) want = Math.PI;
                double got = PhaseUnwrap.Wrap(angle);
                if (!Same(got, want)) throw new CheckFailedException($"Wrap({angle:R}): {got:R} for {want:R}");
            }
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

        // ---------- Quantizer ----------

        // A value on a bin edge (every 16-bit PCM sample on a 16-bit [−1, 1] quantizer, and 0) was placed through
        // BigIntegers: 54 times as long as a value off the grid. Quantize built BigIntegers for every value: 90 times as long
        // as Code.
        public void Quantizer_EdgesAndCentres_AreFast()
        {
            var q = new Quantizer(16);
            var rng = new Random(3606);
            var pcm = new double[1000000];
            var off = new double[pcm.Length];
            for (int i = 0; i < pcm.Length; i++) { pcm[i] = rng.Next(-32768, 32768) / 32768.0; off[i] = (rng.NextDouble() - 0.5) * 1.9; }
            long sink = 0;
            CheckFast(() => { foreach (double x in pcm) sink += q.Code(x); }, () => { foreach (double x in off) sink += q.Code(x); },
                EdgeBound, 30, "on the grid against off");
            CheckFast(() => q.Quantize(off), () => { foreach (double x in off) sink += q.Code(x); }, CentreBound, 30, "Quantize against Code");
            GC.KeepAlive(sink);
        }

        // Code against the exact bin (the largest c with (v − min)·2ᴺ ≥ c·(max − min)) and Quantize against the exact centre
        // rounded once, for ranges with long mantissas, narrow (scaled) and wide ranges, and values on, beside and between
        // the edges.
        public void Quantizer_MatchesExact()
        {
            var rng = new Random(3607);
            int onEdge = 0;
            for (int trial = 0; trial < 3000; trial++)
            {
                int bits = 1 + rng.Next(trial % 3 == 0 ? 30 : 12);
                int e = trial % 5 == 0 ? rng.Next(-1070, 1000) : rng.Next(-40, 40);
                double min = (rng.NextDouble() - 0.7) * Math.Pow(2, e), max = min + (0.1 + rng.NextDouble()) * Math.Pow(2, e + rng.Next(-3, 3));
                if (trial % 7 == 0) { min = -Math.Pow(2, e); max = Math.Pow(2, e); }
                Quantizer q;
                try { q = new Quantizer(bits, min, max); }
                catch (ArgumentException) { continue; }
                BigInteger lo = Scaled(min), range = Scaled(max) - lo, levels = BigInteger.One << bits;
                for (int t = 0; t < 30; t++)
                {
                    double v;
                    long c0 = (long)(rng.NextDouble() * (double)levels);
                    double edge = min + c0 * ((max - min) / (double)levels);
                    if (double.IsInfinity(edge) || double.IsNaN(edge)) edge = min / 2 + c0 * (max / 2 - min / 2) / (double)levels * 2;
                    v = t % 3 == 0 ? edge : t % 3 == 1 ? BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(edge) + rng.Next(-2, 3))
                      : min + rng.NextDouble() * (max - min);
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    BigInteger offset = (Scaled(v) - lo) * levels;
                    BigInteger want = offset.Sign < 0 ? 0 : BigInteger.Min(levels - 1, offset / range);
                    if (offset.Sign >= 0 && (offset % range).IsZero) onEdge++;
                    int got = q.Code(v);
                    if (got != want) throw new CheckFailedException($"[{min:R}, {max:R}] at {bits} bits: Code({v:R}) {got} for {want}");
                    double centre = Nearest(2 * levels * lo + (2 * want + 1) * range, -Offset, 2 * levels);
                    double qv = q.Quantize(v);
                    if (!Same(qv, centre)) throw new CheckFailedException($"[{min:R}, {max:R}] at {bits} bits: Quantize({v:R}) {qv:R} for {centre:R}");
                }
            }
            Check.True(onEdge > 3000, "only " + onEdge + " values on an edge");

            // A range whose c-th edge lands within an ulp of max of 0: values at and beside that edge, far below min and max,
            // where the doubles' rounding is larger than the distance to the edge.
            int doubtful = 0;
            for (int trial = 0; trial < 40000; trial++)
            {
                int bits = 1 + rng.Next(30);
                long c = 1 + (long)(rng.NextDouble() * ((1L << bits) - 1));
                double min = -(1 + rng.NextDouble()) * Math.Pow(2, rng.Next(-20, 20));
                double max = -min * ((double)((1L << bits) - c) / c);
                var q = new Quantizer(bits, min, max);
                BigInteger lo = Scaled(min), range = Scaled(max) - lo, levels = BigInteger.One << bits;
                double v = Nearest(lo * levels + c * range, -Offset, levels);
                v = trial % 4 == 0 ? 0 : BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(v) + rng.Next(-2, 3));
                if (double.IsNaN(v)) continue;
                BigInteger offset = (Scaled(v) - lo) * levels;
                BigInteger want = offset.Sign < 0 ? 0 : BigInteger.Min(levels - 1, offset / range);
                if (BigInteger.Abs(offset - c * range) < range) doubtful++;
                int got = q.Code(v);
                if (got != want) throw new CheckFailedException($"[{min:R}, {max:R}] at {bits} bits: Code({v:R}) {got} for {want}");
                double centre = Nearest(2 * levels * lo + (2 * want + 1) * range, -Offset, 2 * levels);
                if (!Same(q.Quantize(v), centre)) throw new CheckFailedException($"[{min:R}, {max:R}] at {bits} bits: Quantize({v:R}) for {centre:R}");
            }
            Check.True(doubtful > 20000, "only " + doubtful + " values beside the edge");
        }

        // ---------- FrequencyGrid.BinFrequencies ----------

        // The fast path tried only the double estimate, which is an ulp off for about a quarter of the bins of a length not a
        // power of two, and skipped rates outside 2^±500 altogether: those bins went to BigInteger comparisons.
        public void BinFrequencies_OddLengthsAndExtremeRates_AreFast()
        {
            int n = (1 << 21) + 1;
            Action plain = () =>
            {
                var f = new double[n / 2 + 1];
                for (int k = 0; k < f.Length; k++) f[k] = k * 0.1 / n;
            };
            CheckFast(() => FrequencyGrid.BinFrequencies(n, 0.1), plain, BinBound, 30, "odd length against naive");
            CheckFast(() => FrequencyGrid.BinFrequencies(n - 1, 1e-160), plain, BinBound, 30, "rate 1e-160 against naive");
        }

        // Every bin against the exact quotient rounded once, for lengths not a power of two and rates at every scale.
        public void BinFrequencies_MatchExactAtAnyRate()
        {
            var rng = new Random(3608);
            for (int trial = 0; trial < 300; trial++)
            {
                int n = 1 + rng.Next(trial < 150 ? 64 : 5000);
                double fs = (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(-1070, 1020));
                if (double.IsInfinity(fs * (n / 2)) || fs * (n / 2) > 1e307) continue;
                var got = FrequencyGrid.BinFrequencies(n, fs);
                BigInteger mfs = Scaled(fs);
                for (int k = 0; k < got.Length; k++)
                {
                    double want = Nearest(k * mfs, -Offset, n);
                    if (!Same(got[k], want)) throw new CheckFailedException($"N {n}, fs {fs:R}, bin {k}: {got[k]:R} for {want:R}");
                }
            }
        }

        // ---------- helpers ----------

        // Each between the new code's ratio and the old one's (measured: cancelling 1.2 against 18, zero elements 2.1 against
        // 4.7, tiny products 4.3 against 38, zero-mean blocks 2.2 against 27, Wrap 1.8 against 34, Code on the grid 4.2
        // against 25, Quantize 6.5 against 28, odd-length bins 14 against 167, extreme rates 12 against 369).
        // Without fused multiply-add (the netstandard2.0 build) the exact pass splits every product by hand: on .NET
        // Framework 4.8 a zero-sum kernel took 13 times the direct convolution after round 364 (24 to 32 before), and
        // round 364's arrays made [1, 1, 1, 1] four times as fast there, so [1, −1, 1, −1] reads 6 times it (2.5 before, at
        // 23 ms against 15 now).
        private static readonly double ZeroSumBound = OnFramework ? 18 : 10, ZeroBound = OnFramework ? 8 : 3.3;

        private static bool OnFramework => RuntimeInformation.FrameworkDescription.StartsWith(".NET Framework", StringComparison.Ordinal);

        private const double CancelBound = 5, TinyBound = 12, DecimateBound = 8, WrapBound = 8, EdgeBound = 10, CentreBound = 13, BinBound = 50;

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
