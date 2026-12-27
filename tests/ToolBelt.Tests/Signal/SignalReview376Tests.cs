using System;
using System.Diagnostics;
using System.Numerics;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 376 (Signal analysis, thirty-eighth pass). Each test failed before its fix, or guards a new
    // path against an exact reference. Timing tests time the slow and the plain input in turns, so a burst of load slows
    // both.
    public sealed class SignalReview376Tests
    {
        // The best of five runs of each, in turns, after at least ten of each and 500 ms to warm up: (slow, plain) in ms.
        private static (double, double) TimePair(Action slow, Action plain)
        {
            var warm = Stopwatch.StartNew();
            for (int i = 0; i < 10 || warm.ElapsedMilliseconds < 500; i++) { slow(); plain(); }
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

        // x as an integer mantissa times a power of two.
        private static (long Mantissa, int Exponent) Decompose(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int exp = (int)((bits >> 52) & 0x7FF);
            long man = bits & 0xFFFFFFFFFFFFFL;
            if (exp == 0) exp = 1; else man |= 1L << 52;
            return (bits < 0 ? -man : man, exp - 1075);
        }

        // x in units of 2^-2148.
        private static BigInteger Units(double x)
        {
            var (m, e) = Decompose(x);
            return new BigInteger(m) << (e + 2148);
        }

        // m·2^e rounded once to the nearest double (ties to even), subnormals included.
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

        // x·2^600 exactly (|x| under 2^423), a subnormal from its mantissa.
        private static double[] Up600(double[] x)
        {
            var r = new double[x.Length];
            for (int i = 0; i < x.Length; i++)
            {
                var (m, e) = Decompose(x[i]);
                r[i] = x[i] == 0 ? x[i] : m * Math.Pow(2, e + 600);
            }
            return r;
        }

        // A normal head (an eighth, a sine near 0.6) and a tail m·2^e, m under 4e15 (so subnormal for e = −1074).
        private static double[] Tail(int n, int e, int seed)
        {
            var rng = new Random(seed);
            var x = new double[n];
            for (int i = 0; i < n; i++)
                x[i] = i < n / 8 ? 0.5 * Math.Sin(i * 0.1) + 0.6 : (rng.NextDouble() - 0.5) * 8e15 * Math.Pow(2, e);
            return x;
        }

        private static double[] Head(double[] x, int n)
        {
            var r = new double[n];
            Array.Copy(x, r, n);
            return r;
        }

        // ---------- Convolution.Convolve: subnormal inputs beside normal ones ----------

        // Every product of a subnormal tail sample and a normal tap was a microcode assist, and its magnitude term another:
        // through a 64-tap kernel the tail took 44 times as long as 2^80 up, and 9 times as long as a tail of normal samples
        // whose results also lie under 2^-970 (so are summed exactly too).
        public void Convolve_SubnormalTail_IsNotSlow()
        {
            double[] tail = Tail(2048, -1074, 3761), normal = Tail(2048, -1030, 3761), kernel = Head(tail, 64);
            double sink = 0;
            CheckFast(() => sink += Convolution.Convolve(tail, kernel)[1000], () => sink += Convolution.Convolve(normal, kernel)[1000],
                3, 0.5, "subnormal tail");
            CheckFast(() => sink += Convolution.Convolve(tail, Head(tail, 3))[1000], () => sink += Convolution.Convolve(normal, Head(tail, 3))[1000],
                3, 0.2, "subnormal tail, 3 taps");
            GC.KeepAlive(sink);
        }

        // The plain pass now runs on copies scaled up: against an exact sum, an element under 2^-970 is that sum rounded once
        // (sign included), and any other is within n·2^-42 of it relatively. Records mix normal and subnormal samples, some
        // with a subnormal kernel too, at heads from 2^-200 to 2^400.
        public void Convolve_SubnormalInputs_MatchExact()
        {
            var rng = new Random(3762);
            int checkedTiny = 0;
            for (int trial = 0; trial < 1500; trial++)
            {
                double[] a = Mixed(rng, 1 + rng.Next(40)), b = Mixed(rng, 1 + rng.Next(rng.Next(2) == 0 ? 4 : 30));
                double[] got = Convolution.Convolve(a, b);
                for (int k = 0; k < got.Length; k++)
                {
                    BigInteger exact = BigInteger.Zero;
                    int n = 0;
                    for (int i = Math.Max(0, k - (b.Length - 1)); i <= Math.Min(a.Length - 1, k); i++, n++)
                    {
                        var (ma, ea) = Decompose(a[i]);
                        var (mb, eb) = Decompose(b[k - i]);
                        exact += new BigInteger(ma) * mb << (ea + eb + 2148);
                    }
                    string where = "trial " + trial + ", element " + k;
                    double r = got[k];
                    if (Math.Abs(r) < 1.0020841800044864E-292)              // 2^-970
                    {
                        double want = Nearest(exact, -2148);
                        if (want == 0) Check.True(r == 0 && (exact.IsZero || (r < 0 || 1 / r < 0) == (exact.Sign < 0)), where + ": " + r + " for " + want);
                        else Check.True(r == want, where + ": " + r + " for " + want);
                        checkedTiny++;
                    }
                    else
                        Check.True(BigInteger.Abs(Units(r) - exact) * (BigInteger.One << 42) <= BigInteger.Abs(exact) * n,
                            where + ": " + r + " for " + Nearest(exact, -2148));
                }
            }
            Check.True(checkedTiny > 1000, "tiny elements checked: " + checkedTiny);
        }

        // Peaks whose product is near 2^920 or more left no room to scale up, so the subnormal tail's products were assists
        // again: 10 times as long as the tail 2^80 up at heads of 2^460. The tail now goes up and the kernel down instead.
        public void Convolve_HugePeaks_SubnormalTail_IsNotSlow()
        {
            double big = Math.Pow(2, 460);
            double[] tail = Tail(2048, -1074, 3768), up = Tail(2048, -994, 3768), kernel = Head(tail, 64);
            for (int i = 0; i < 256; i++) { tail[i] *= big; up[i] *= big; }
            for (int i = 0; i < kernel.Length; i++) kernel[i] *= big;
            double sink = 0;
            CheckFast(() => sink += Convolution.Convolve(tail, kernel)[1000], () => sink += Convolution.Convolve(up, kernel)[1000],
                3, 0.5, "huge peaks, subnormal tail");
            CheckFast(() => sink += Convolution.Convolve(kernel, tail)[1000], () => sink += Convolution.Convolve(kernel, up)[1000],
                3, 0.5, "huge peaks, subnormal tail second");
            GC.KeepAlive(sink);
        }

        // Two subnormal inputs share the room: the first took it all, so the kernel's subnormal taps were assists, 3.6 times
        // as long as 2^80 up at peaks of 2^300.
        public void Convolve_TwoSubnormalInputs_AreNotSlow()
        {
            double big = Math.Pow(2, 300);
            double[] tail = Tail(2048, -1074, 3775), up = Tail(2048, -994, 3775), kernel = Tail(64, -1074, 3776), kernelUp = Tail(64, -994, 3776);
            for (int i = 0; i < 256; i++) { tail[i] *= big; up[i] *= big; }
            for (int i = 0; i < 8; i++) { kernel[i] *= big; kernelUp[i] *= big; }
            double sink = 0;
            CheckFast(() => sink += Convolution.Convolve(tail, kernel)[1000], () => sink += Convolution.Convolve(up, kernelUp)[1000],
                2, 0.1, "two subnormal inputs");
            GC.KeepAlive(sink);
        }

        // Scaled up by all the room a long overlap leaves (2^376 for 1024 products near 2^602 each), but no more: a sum past
        // 2^1023 would send every element to the exact sum.
        public void Convolve_LongOverlapNearTheLimit_IsNotSlow()
        {
            double big = Math.Pow(2, 300);
            double[] tail = Tail(2048, -1074, 3769), up = Tail(2048, -994, 3769), kernel = new double[1024];
            for (int i = 0; i < 256; i++) { tail[i] *= big; up[i] *= big; }
            for (int i = 0; i < kernel.Length; i++) kernel[i] = (1.5 + Math.Cos(i)) * big;
            double sink = 0;
            CheckFast(() => sink += Convolution.Convolve(tail, kernel)[1000], () => sink += Convolution.Convolve(up, kernel)[1000],
                3, 1, "long overlap");
            GC.KeepAlive(sink);
        }

        // Against the exact sum, as above, with peaks from 2^400 to 2^520 (no room up), one input with subnormal samples and
        // the other without, its smallest entries from 2^-1000 up (so how far it can go down varies).
        public void Convolve_HugePeaks_MatchExact()
        {
            var rng = new Random(3770);
            for (int trial = 0; trial < 600; trial++)
            {
                double headA = Math.Pow(2, 400 + rng.Next(121)), headB = Math.Pow(2, 400 + rng.Next(121));
                var a = new double[1 + rng.Next(40)];
                for (int i = 0; i < a.Length; i++)
                    a[i] = rng.Next(3) == 0 ? (rng.Next(2) == 0 ? 1 : -1) * headA * (0.5 + rng.NextDouble())
                         : (rng.Next(2) == 0 ? 1 : -1) * rng.Next(1, int.MaxValue) * (double)rng.Next(1, 1 << 21) * double.Epsilon;
                a[rng.Next(a.Length)] = headA;
                var b = new double[1 + rng.Next(rng.Next(2) == 0 ? 4 : 30)];
                double low = Math.Pow(2, -1000 + rng.Next(1400));
                for (int i = 0; i < b.Length; i++)
                    b[i] = (rng.Next(2) == 0 ? 1 : -1) * (rng.Next(3) == 0 ? low : headB) * (0.5 + rng.NextDouble());
                b[rng.Next(b.Length)] = headB;
                bool swap = rng.Next(2) == 0;
                double[] x = swap ? b : a, y = swap ? a : b;
                double[] got = Convolution.Convolve(x, y);
                for (int k = 0; k < got.Length; k++)
                {
                    BigInteger exact = BigInteger.Zero;
                    int n = 0;
                    for (int i = Math.Max(0, k - (y.Length - 1)); i <= Math.Min(x.Length - 1, k); i++, n++)
                    {
                        var (mx, ex) = Decompose(x[i]);
                        var (my, ey) = Decompose(y[k - i]);
                        exact += new BigInteger(mx) * my << (ex + ey + 2148);
                    }
                    double r = got[k];
                    string where = "trial " + trial + ", element " + k;
                    if (double.IsInfinity(r)) Check.True(double.IsInfinity(Nearest(exact, -2148)), where + ": " + r);
                    else if (Math.Abs(r) < 1.0020841800044864E-292)         // 2^-970: rounded once, sign included
                    {
                        double want = Nearest(exact, -2148);
                        Check.True(want == 0 ? r == 0 && (exact.IsZero || (r < 0 || 1 / r < 0) == (exact.Sign < 0)) : r == want, where + ": " + r + " for " + want);
                    }
                    else
                        Check.True(BigInteger.Abs(Units(r) - exact) * (BigInteger.One << 42) <= BigInteger.Abs(exact) * n,
                            where + ": " + r + " for " + Nearest(exact, -2148));
                }
            }
        }

        // Samples near 2^head, a few subnormal (or 0), signs mixed.
        private static double[] Mixed(Random rng, int n)
        {
            double head = Math.Pow(2, rng.Next(2) == 0 ? -rng.Next(200) : rng.Next(400) - 200);
            var x = new double[n];
            for (int i = 0; i < n; i++)
            {
                int kind = rng.Next(4);
                double sign = rng.Next(2) == 0 ? 1 : -1;
                x[i] = kind == 0 ? sign * head * (0.5 + rng.NextDouble())
                     : kind == 3 && rng.Next(4) == 0 ? 0
                     : sign * rng.Next(1, int.MaxValue) * (double)rng.Next(1, 1 << 21) * double.Epsilon;
            }
            return x;
        }

        // ---------- Window.EquivalentNoiseBandwidth: subnormal entries ----------

        // At scale 1 every subnormal entry was multiplied by 1 and squared to 0, each an assist: a window with a subnormal
        // tail took 12 times as long as with the tail 2^80 up. The skipped squares round to 0, so the result is unchanged.
        public void EquivalentNoiseBandwidth_SubnormalTail_IsNotSlow()
        {
            double[] tail = Tail(65536, -1074, 3763), up = Tail(65536, -994, 3763);
            double sink = 0;
            CheckFast(() => sink += Window.EquivalentNoiseBandwidth(tail), () => sink += Window.EquivalentNoiseBandwidth(up), 3, 0.2, "subnormal tail");
            GC.KeepAlive(sink);
        }

        // Against the formula summed exactly: n·Σw²/(Σw)², rounded within a few ulps, for windows with subnormal entries
        // (whose squares are skipped) beside entries 2^-530 to 2^-545 below the rest, where the squares straddle the skip,
        // the rest from 1 down to 2^-470 (all summed at scale 1).
        public void EquivalentNoiseBandwidth_SubnormalEntries_MatchExact()
        {
            var rng = new Random(3764);
            for (int trial = 0; trial < 2000; trial++)
            {
                int n = 1 + rng.Next(60);
                double top = Math.Pow(2, -rng.Next(471));
                var w = new double[n];
                for (int i = 0; i < n; i++)
                {
                    int kind = rng.Next(3);
                    w[i] = kind == 0 ? (0.25 + rng.NextDouble()) * top
                         : kind == 1 ? (0.5 + rng.NextDouble()) * Math.Pow(2, -530 - rng.Next(16)) * (rng.Next(2) == 0 ? 1 : top)
                         : rng.Next(1, int.MaxValue) * double.Epsilon;
                }
                w[rng.Next(n)] = top;
                BigInteger sum = BigInteger.Zero, sumSq = BigInteger.Zero;
                foreach (double v in w)
                {
                    var (m, e) = Decompose(v);
                    sum += new BigInteger(m) << (e + 1074);
                    sumSq += new BigInteger(m) * m << (2 * e + 2148);
                }
                double want = (double)(n * sumSq * (BigInteger.One << 200) / (sum * sum)) * Math.Pow(2, -200);
                double got = Window.EquivalentNoiseBandwidth(w);
                Check.True(Math.Abs(got - want) <= 1E-13 * want, "trial " + trial + ": " + got + " for " + want);
            }
        }

        // Normal entries whose squares are subnormal were assists too: a tail near 2^-530 beside a peak of 1 took 7 times as
        // long as 2^80 up, and under the 2^-600 scale a tail near 1 beside a peak of 2^500 likewise.
        public void EquivalentNoiseBandwidth_TinySquares_AreNotSlow()
        {
            double[] tail = Tail(65536, -530 - 52, 3771), up = Tail(65536, -450 - 52, 3771);
            double sink = 0;
            CheckFast(() => sink += Window.EquivalentNoiseBandwidth(tail), () => sink += Window.EquivalentNoiseBandwidth(up), 3, 0.2, "tail near 2^-530");
            double[] bigTail = Tail(65536, -52, 3772), bigUp = Tail(65536, 150 - 52, 3772);
            for (int i = 0; i < 65536 / 8; i++) { bigTail[i] *= Math.Pow(2, 500); bigUp[i] *= Math.Pow(2, 500); }
            CheckFast(() => sink += Window.EquivalentNoiseBandwidth(bigTail), () => sink += Window.EquivalentNoiseBandwidth(bigUp), 3, 0.2, "tail near 1, peak 2^500");
            GC.KeepAlive(sink);
        }

        // Against the formula summed exactly, within 1e-13: peaks from 2^-480 to 2^900 (all three scales), tails 0 to 700
        // binades below them, subnormal entries too.
        public void EquivalentNoiseBandwidth_TinySquares_MatchExact()
        {
            var rng = new Random(3773);
            for (int trial = 0; trial < 3000; trial++)
            {
                int n = 1 + rng.Next(60);
                double top = Math.Pow(2, rng.Next(1381) - 480);
                var w = new double[n];
                for (int i = 0; i < n; i++)
                {
                    int kind = rng.Next(3), drop = rng.Next(701);
                    w[i] = kind == 0 ? (0.25 + rng.NextDouble()) * top
                         : kind == 1 ? (0.5 + rng.NextDouble()) * top * Math.Pow(2, -drop)
                         : rng.Next(1, int.MaxValue) * double.Epsilon;
                }
                w[rng.Next(n)] = top;
                BigInteger sum = BigInteger.Zero, sumSq = BigInteger.Zero;
                foreach (double v in w)
                {
                    var (m, e) = Decompose(v);
                    sum += new BigInteger(m) << (e + 1074);
                    sumSq += new BigInteger(m) * m << (2 * e + 2148);
                }
                double want = (double)(n * sumSq * (BigInteger.One << 200) / (sum * sum)) * Math.Pow(2, -200);
                double got = Window.EquivalentNoiseBandwidth(w);
                Check.True(Math.Abs(got - want) <= 1E-13 * want, "trial " + trial + " (top " + top + "): " + got + " for " + want);
            }
        }

        // Squares under 2^-1022 are skipped only where the largest is at least 2^-400 (windows peaking under 2^-200 are summed
        // 2^600 up): 2^20 entries near 2^-512 beside a peak of 2^-480 add about 2^-43 of the sum of squares, more than the
        // bound allows. Against the exact value: n·(p² + m·t²)/(p + m·t)².
        public void EquivalentNoiseBandwidth_ManyTinySquares_AreCounted()
        {
            foreach (int e in new[] { -480, -400, -300, -201, -200, -199 })
            {
                int m = 1 << 20;
                double peak = Math.Pow(2, e), t = 1.5 * Math.Pow(2, e - 32);
                var w = new double[m + 1];
                for (int i = 1; i <= m; i++) w[i] = t;
                w[0] = peak;
                BigInteger p = Units(peak) >> 1074, u = Units(t) >> 1074;       // in units of 2^-1074
                BigInteger sum = p + m * u, sumSq = p * p + m * u * u;
                double want = (double)((m + 1) * sumSq * (BigInteger.One << 200) / (sum * sum)) * Math.Pow(2, -200);
                double got = Window.EquivalentNoiseBandwidth(w);
                Check.True(Math.Abs(got - want) <= 1E-13 * want, "peak 2^" + e + ": " + got + " for " + want);
            }
        }

        // ---------- PulseMeasurements: subnormal samples ----------

        // Each subnormal operand in the histogram was an assist, and a sample whose place in the range (its distance above
        // the low end over the range) was subnormal cost two more: a record with a subnormal tail took 14 times as long as
        // with the tail 2^80 up, DutyCycle and RiseTime through it.
        public void StateLevels_SubnormalTail_IsNotSlow()
        {
            double[] tail = Tail(65536, -1074, 3765), up = Tail(65536, -994, 3765);
            double sink = 0;
            CheckFast(() => sink += PulseMeasurements.StateLevels(tail).Low, () => sink += PulseMeasurements.StateLevels(up).Low, 3, 0.3, "StateLevels");
            CheckFast(() => sink += PulseMeasurements.DutyCycle(tail), () => sink += PulseMeasurements.DutyCycle(up), 3, 0.3, "DutyCycle");
            GC.KeepAlive(sink);
        }

        // Normal samples 2^-1030 of the range above the low end: the place in the range was subnormal, its division and
        // product each an assist (bin 0 is now taken without them), and the mean's steps near 2^-1026 were too (a record with
        // a sample under 2^-938 is now measured 2^600 up).
        public void StateLevels_SamplesNearTheLowEnd_AreNotSlow()
        {
            double[] near = new double[65536], far = new double[65536];
            var rng = new Random(3766);
            for (int i = 0; i < near.Length; i++)
            {
                double v = i < near.Length / 8 ? (0.5 * Math.Sin(i * 0.1) + 0.6) * Math.Pow(2, 20)
                         : (rng.Next(2) == 0 ? 1 : -1) * (1 + rng.NextDouble()) * Math.Pow(2, -1010);
                near[i] = v;
                far[i] = i < near.Length / 8 ? v : v * Math.Pow(2, 80);
            }
            double sink = 0;
            CheckFast(() => sink += PulseMeasurements.StateLevels(near).Low, () => sink += PulseMeasurements.StateLevels(far).Low, 3, 0.3, "near the low end");
            GC.KeepAlive(sink);
        }

        // A record holding a subnormal sample is measured 2^600 up, as an all-subnormal one already was: its levels are now
        // those of the record scaled up exactly, scaled back (before, the halved differences and the tail's mean lost bits
        // at scale 1), and its duty cycle is the scaled record's. One whose peak is 2^423 or more is not scaled (it would
        // overflow): its levels stay finite and inside the record's range.
        public void PulseMeasurements_SubnormalSamples_MatchTheRecordScaledUp()
        {
            var rng = new Random(3767);
            for (int trial = 0; trial < 3000; trial++)
            {
                int n = 4 + rng.Next(60);
                double head = Math.Pow(2, rng.Next(2) == 0 ? -rng.Next(200) : rng.Next(rng.Next(4) == 0 ? 1024 : 420));
                var x = new double[n];
                for (int i = 0; i < n; i++)
                {
                    int kind = rng.Next(3);
                    x[i] = kind == 0 ? head * rng.NextDouble()
                         : kind == 1 ? -head * rng.NextDouble() * 0.01
                         : (rng.Next(2) == 0 ? 1 : -1) * rng.Next(1, int.MaxValue) * (double)rng.Next(1, 1 << 21) * double.Epsilon;
                }
                x[rng.Next(n)] = rng.Next(1, int.MaxValue) * double.Epsilon;
                x[rng.Next(n)] = head;
                string where = "trial " + trial;
                if (head >= Math.Pow(2, 423))
                {
                    var (l, h) = PulseMeasurements.StateLevels(x);
                    double min = double.MaxValue;
                    foreach (double v in x) min = Math.Min(min, v);
                    Check.True(l >= min && h <= head && l <= h, where + ": (" + l + ", " + h + ") for a record from " + min + " to " + head);
                    continue;
                }
                double[] up = Up600(x);
                var (low, high) = PulseMeasurements.StateLevels(x);
                var (upLow, upHigh) = PulseMeasurements.StateLevels(up);
                double wantLow = upLow * Math.Pow(2, -600), wantHigh = upHigh * Math.Pow(2, -600);
                Check.True(low.Equals(wantLow) && high.Equals(wantHigh), where + ": (" + low + ", " + high + ") for (" + wantLow + ", " + wantHigh + ")");
                Check.True(PulseMeasurements.DutyCycle(x) == PulseMeasurements.DutyCycle(up), where + ": duty cycle");
            }
        }

        // Bin 0 is taken directly only under 2^-60 of the range above the low end: a low state in the next bins up (one
        // outlier below it) is still that bin's mean. Graded against a naive histogram (100 bins of the range, the mode in
        // each half, its running mean), on records 2^-300 to 2^300 with every sample away from a bin edge.
        public void StateLevels_LowStateAboveTheFirstBin_IsItsMean()
        {
            var rng = new Random(3774);
            for (int trial = 0; trial < 2000; trial++)
            {
                double scale = Math.Pow(2, rng.Next(601) - 300);
                int lowBin = rng.Next(5), highBin = 95 + rng.Next(5), n = 20 + rng.Next(100);
                var x = new double[n];
                for (int i = 0; i < n; i++)
                {
                    int bin = rng.Next(3) == 0 ? rng.Next(100) : rng.Next(2) == 0 ? lowBin : highBin;
                    x[i] = (bin + 0.2 + 0.6 * rng.NextDouble()) * 0.01 * scale;
                }
                x[0] = 0;
                x[1] = scale;
                var counts = new int[100];
                var means = new double[100];
                foreach (double v in x)
                {
                    int b = Math.Min(99, (int)Math.Floor(v / scale * 100));
                    counts[b]++;
                    means[b] += (v - means[b]) / counts[b];
                }
                int low = 0, high = 99;
                for (int b = 1; b < 50; b++) if (counts[b] > counts[low]) low = b;
                for (int b = 98; b >= 50; b--) if (counts[b] > counts[high]) high = b;
                var (gotLow, gotHigh) = PulseMeasurements.StateLevels(x);
                Check.True(gotLow.Equals(means[low]) && gotHigh.Equals(means[high]),
                    "trial " + trial + ": (" + gotLow + ", " + gotHigh + ") for (" + means[low] + ", " + means[high] + ")");
            }
        }
    }
}
