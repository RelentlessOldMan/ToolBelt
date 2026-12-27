using System;
using System.Diagnostics;
using System.Numerics;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 379 (Signal analysis, forty-first pass). Each test failed before its fix, or guards a new
    // path against an exact reference. Timing tests time the slow and the plain input in turns, so a burst of load slows
    // both.
    public sealed class SignalReview379Tests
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

        // A head of n/4 samples near 2^head and a tail m·2^e, m under 4e15 (so subnormal for e = −1074).
        private static double[] Record(int n, int head, int e, int seed)
        {
            var rng = new Random(seed);
            var x = new double[n];
            for (int i = 0; i < n; i++)
                x[i] = i < n / 4 ? (1 + rng.NextDouble()) * Math.Pow(2, head) : (rng.NextDouble() - 0.5) * 8e15 * Math.Pow(2, e);
            return x;
        }

        // ---------- Convolution.Convolve: subnormal inputs with no room to go up ----------

        // Two subnormal inputs whose peaks multiply to about 2^860 or more left one or both as they were, so every product
        // with a subnormal was a microcode assist: 7 to 7.7 times as long as the subnormals 2^80 up. So did one subnormal input
        // beside one that could not go down (its smallest entry near 2^-1000).
        public void Convolve_SubnormalInputs_NoRoom_AreNotSlow()
        {
            double sink = 0;
            foreach (var (ha, hb, la, lb) in new[] { (460, 460, 512, 64), (500, 430, 512, 64), (440, 430, 512, 64), (460, 460, 4096, 16), (1000, -200, 512, 64) })
            {
                double[] a = Record(la, ha, -1074, 1), b = Record(lb, hb, -1074, 2), a2 = Record(la, ha, -994, 1), b2 = Record(lb, hb, -994, 2);
                CheckFast(() => sink += Convolution.Convolve(a, b)[5], () => sink += Convolution.Convolve(a2, b2)[5], 2, 0.05,
                    "peaks 2^" + ha + " and 2^" + hb + ", lengths " + la + " and " + lb);
            }
            {
                double[] a = Record(512, 500, -1074, 3), a2 = Record(512, 500, -994, 3), b = Record(64, 500, 400, 4);
                b[63] = Math.Pow(2, -1000);                                 // so the other input cannot go down
                CheckFast(() => sink += Convolution.Convolve(a, b)[5], () => sink += Convolution.Convolve(a2, b)[5], 2, 0.05,
                    "one subnormal input, the other down to 2^-1000");
            }
            GC.KeepAlive(sink);
        }

        // Terms with a subnormal factor that cancel: their magnitudes are summed 2^600 up beside the plain ones, and an element
        // whose terms cancel is summed exactly, so rounded once (a0·b1 + a1·b0, the products near 2^-574 and their sum ulps).
        public void Convolve_SubnormalInputs_NoRoom_CancellingTermsAreRoundedOnce()
        {
            var rng = new Random(3791);
            int inexact = 0;
            for (int trial = 0; trial < 2000; trial++)
            {
                double a0 = Math.Pow(2, 500) * (1 + rng.NextDouble()), a1 = Math.Pow(2, 500) * (1 + rng.NextDouble());
                double b0 = rng.Next(1 << 20, int.MaxValue) * (double)rng.Next(1, 1 << 21) * double.Epsilon;
                double b1 = -Math.Round(a1 * (b0 / double.Epsilon) / a0) * double.Epsilon;
                var a = new[] { a0, a1, double.Epsilon };
                var b = new[] { b0, b1, Math.Pow(2, 450) };                 // peaks 2^950: no room up
                var (m0, e0) = Decompose(a0); var (m1, e1) = Decompose(a1); var (n0, f0) = Decompose(b0); var (n1, f1) = Decompose(b1);
                BigInteger exact = (new BigInteger(m0) * n1 << (e0 + f1 + 2148)) + (new BigInteger(m1) * n0 << (e1 + f0 + 2148));
                double want = Nearest(exact, -2148), got = Convolution.Convolve(a, b)[1];
                if (!(a0 * b1 + a1 * b0).Equals(want)) inexact++;
                Check.True(got.Equals(want), "trial " + trial + ": " + got.ToString("R") + " for " + want.ToString("R"));
            }
            Check.True(inexact > 500, "only " + inexact + " trials where a plain sum is wrong");
        }

        // Against the exact sum: both inputs with subnormal samples (or one, beside entries from 2^-1000 up), peaks from 2^400
        // to 2^560 and some normal entries anywhere. An element under 2^-970 is rounded once, sign included; any other is
        // within n·2^-42 of the exact sum.
        public void Convolve_SubnormalInputs_NoRoom_MatchExact()
        {
            var rng = new Random(3790);
            double Entry(double head)
            {
                int kind = rng.Next(6);
                double v = kind < 2 ? head * (0.5 + rng.NextDouble())
                    : kind < 4 ? rng.Next(1, int.MaxValue) * (double)rng.Next(1, 1 << 21) * double.Epsilon
                    : kind == 4 ? rng.Next(1, 1 << 20) * double.Epsilon
                    : Math.Pow(2, -1021 + rng.Next(1500)) * (1 + rng.NextDouble());
                return rng.Next(2) == 0 ? v : -v;
            }
            int split = 0;
            for (int trial = 0; trial < 800; trial++)
            {
                double headA = Math.Pow(2, 400 + rng.Next(161)), headB = Math.Pow(2, 400 + rng.Next(161));
                var a = new double[1 + rng.Next(40)];
                var b = new double[1 + rng.Next(rng.Next(2) == 0 ? 4 : 30)];
                for (int i = 0; i < a.Length; i++) a[i] = Entry(headA);
                for (int i = 0; i < b.Length; i++) b[i] = Entry(headB);
                if (rng.Next(4) == 0)                                       // b without subnormals, down to 2^-1000
                    for (int i = 0; i < b.Length; i++) if (Math.Abs(b[i]) < 2.2250738585072014E-308) b[i] = Math.Pow(2, -1000 + rng.Next(30));
                a[rng.Next(a.Length)] = headA;
                b[rng.Next(b.Length)] = headB;
                if (Math.Log(headA, 2) + Math.Log(headB, 2) >= 860) split++;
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
            Check.True(split > 300, "only " + split + " trials with peaks multiplying to 2^860 or more");
        }

        // ---------- Convolution.Convolve: tails under 2^-970 through a kernel with a tail ----------

        // A record whose tail is under 2^-970 through a kernel with a tail of its own: each element of the tail held a product
        // of two tail samples, under 2^-900 even scaled up, so the scaled sum refused and the element was summed exactly; and
        // with subnormal tails, both inputs 2^490 up, those products were still subnormal in the plain pass (an assist each).
        // Against the same record through a kernel of head samples only: 4.3 to 9.4 times as long for subnormal tails, 3 to
        // 3.5 for tails near 2^-988.
        public void Convolve_TinyTails_ThroughKernelTails_AreNotSlow()
        {
            double sink = 0;
            foreach (int e in new[] { -1074, -1040 })
                foreach (var (lb, hb) in new[] { (64, 16), (64, 1), (16, 1) })
                {
                    double[] a = Tail(512, 128, e, 1), b = Tail(lb, hb, e, 2), full = Tail(lb, lb, e, 2);
                    CheckFast(() => sink += Convolution.Convolve(a, b)[5], () => sink += Convolution.Convolve(a, full)[5], 2, 0.05,
                        "tails m·2^" + e + ", kernel " + lb + " with a head of " + hb);
                }
            GC.KeepAlive(sink);
        }

        // A head of h samples in [1, 2), then a tail m·2^e, m under 4e15.
        private static double[] Tail(int n, int h, int e, int seed)
        {
            var rng = new Random(seed);
            var x = new double[n];
            for (int i = 0; i < n; i++) x[i] = i < h ? 1 + rng.NextDouble() : (rng.NextDouble() - 0.5) * 8e15 * Math.Pow(2, e);
            return x;
        }

        // A product on a midpoint between doubles near 2^-1000 and one far under 2^-1500, whose sign settles the rounding: the
        // scaled sum drops the second into its bound, so it must refuse the element, not round the midpoint to even.
        public void Convolve_MidpointAndTinyTerm_IsRoundedOnce()
        {
            var rng = new Random(3792);
            for (int trial = 0; trial < 2000; trial++)
            {
                double a0 = (4503599627370496L + 2 * rng.Next(1 << 30) + 1) * Math.Pow(2, -552);   // odd, 2^52 to 2^52 + 2^31
                double b1 = 3 * Math.Pow(2, -501 + rng.Next(3));               // a0·b1: 3 times an odd 53-bit integer, a midpoint
                double tinyA = rng.Next(3) switch
                {
                    0 => rng.Next(1, int.MaxValue) * double.Epsilon,                      // subnormal
                    1 => Math.Pow(2, -1020 + rng.Next(400)) * (1 + rng.NextDouble()),    // normal
                    _ => rng.Next(1, 100) * double.Epsilon,
                };
                double b0 = rng.Next(2) == 0 ? Math.Pow(2, -500 - rng.Next(500)) * (1 + rng.NextDouble()) : rng.Next(1, int.MaxValue) * double.Epsilon;
                if (Math.Log(tinyA, 2) + Math.Log(b0, 2) > -1500) b0 = rng.Next(1, int.MaxValue) * double.Epsilon;
                if (rng.Next(2) == 0) tinyA = -tinyA;
                var a = new[] { a0, tinyA };
                var b = new[] { b0, b1 };
                var (m0, e0) = Decompose(a0); var (m1, e1) = Decompose(tinyA); var (n0, f0) = Decompose(b0); var (n1, f1) = Decompose(b1);
                BigInteger exact = (new BigInteger(m0) * n1 << (e0 + f1 + 2148)) + (new BigInteger(m1) * n0 << (e1 + f0 + 2148));
                double want = Nearest(exact, -2148), got = Convolution.Convolve(a, b)[1];
                Check.True(got.Equals(want), "trial " + trial + ": " + got.ToString("R") + " for " + want.ToString("R"));
            }
        }

        // Against the exact sum: heads near 1, tails of subnormal samples and of normal ones from 2^-1022 to 2^-400 (so the
        // plain pass, scaled up, skips the products of two under 2^-511), mixed signs.
        public void Convolve_TinyTails_MatchExact()
        {
            var rng = new Random(3793);
            double Entry(int kind)
            {
                double v = kind == 0 ? 1 + rng.NextDouble()
                    : kind == 1 ? rng.Next(1, int.MaxValue) * (double)rng.Next(1, 1 << 21) * double.Epsilon
                    : kind == 2 ? rng.Next(1, 1 << 20) * double.Epsilon
                    : Math.Pow(2, -1022 + rng.Next(622)) * (1 + rng.NextDouble());
                return rng.Next(2) == 0 ? v : -v;
            }
            for (int trial = 0; trial < 800; trial++)
            {
                var a = new double[1 + rng.Next(60)];
                var b = new double[1 + rng.Next(rng.Next(2) == 0 ? 4 : 30)];
                int headA = rng.Next(a.Length + 1), headB = rng.Next(b.Length + 1);
                for (int i = 0; i < a.Length; i++) a[i] = Entry(i < headA ? 0 : 1 + rng.Next(3));
                for (int i = 0; i < b.Length; i++) b[i] = Entry(i < headB ? 0 : 1 + rng.Next(3));
                if (rng.Next(3) == 0) a[rng.Next(a.Length)] = -a[rng.Next(a.Length)];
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
                    double r = got[k];
                    string where = "trial " + trial + ", element " + k;
                    if (Math.Abs(r) < 1.0020841800044864E-292)                  // 2^-970: rounded once, sign included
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

        // One subnormal input beside peaks whose product is near 2^900 goes only about 2^80 up, so an element the plain pass
        // settles can be as small as 2^-890 there: the products of two entries near 2^-410 make one alone, and the pass may
        // skip only products of entries under 2^-511 (under 2^-1022, so moving such an element by under 2^-130 of itself).
        public void Convolve_SmallEntriesBesideLargePeaks_AreKept()
        {
            var rng = new Random(3794);
            for (int trial = 0; trial < 400; trial++)
            {
                int la = 2 + rng.Next(12), lb = 2 + rng.Next(12);
                var a = new double[la];
                var b = new double[lb];
                a[0] = Math.Pow(2, 430 + rng.Next(30)) * (1 + rng.NextDouble());
                b[0] = Math.Pow(2, 430 + rng.Next(30)) * (1 + rng.NextDouble());
                a[1] = rng.Next(1, int.MaxValue) * double.Epsilon;
                for (int i = 2; i < la; i++) a[i] = (rng.Next(2) == 0 ? 1 : -1) * Math.Pow(2, -520 + rng.Next(130)) * (1 + rng.NextDouble());
                for (int i = 1; i < lb; i++) b[i] = (rng.Next(2) == 0 ? 1 : -1) * Math.Pow(2, -520 + rng.Next(130)) * (1 + rng.NextDouble());
                double[] got = Convolution.Convolve(a, b);
                // the elements past both peaks' reach: every term a product of two small entries (or of the subnormal one)
                for (int k = Math.Max(la, lb); k < got.Length; k++)
                {
                    BigInteger exact = BigInteger.Zero;
                    int n = 0;
                    for (int i = Math.Max(0, k - (lb - 1)); i <= Math.Min(la - 1, k); i++, n++)
                    {
                        var (ma, ea) = Decompose(a[i]);
                        var (mb, eb) = Decompose(b[k - i]);
                        exact += new BigInteger(ma) * mb << (ea + eb + 2148);
                    }
                    double r = got[k];
                    string where = "trial " + trial + ", element " + k;
                    if (Math.Abs(r) < 1.0020841800044864E-292) Check.True(r == Nearest(exact, -2148) || (r == 0 && Nearest(exact, -2148) == 0), where + ": " + r);
                    else
                        Check.True(BigInteger.Abs(Units(r) - exact) * (BigInteger.One << 42) <= BigInteger.Abs(exact) * n,
                            where + ": " + r + " for " + Nearest(exact, -2148));
                }
            }
        }

        // n entries near 2^e, every `every`-th one (from index 1, when every > 0) a subnormal m·2^-1074, or that 2^80 up.
        private static double[] Sprinkled(int n, int e, int every, bool up, int seed)
        {
            var rng = new Random(seed);
            var x = new double[n];
            for (int i = 0; i < n; i++)
                x[i] = every > 0 && i % every == 1 ? (1 + rng.Next(1 << 20)) * double.Epsilon * (up ? Math.Pow(2, 80) : 1)
                     : (0.5 + rng.NextDouble()) * Math.Pow(2, e);
            return x;
        }

        // Subnormals sprinkled through both inputs: the scaled and split passes first took b in runs of each kind, and
        // short runs (b alternating) made them 2.3 to 3.5 times as long as the subnormals 2^80 up (the split pass was 13
        // times as long before this round). Both now run over b in one loop.
        public void Convolve_SprinkledSubnormals_AreNotSlow()
        {
            double sink = 0;
            foreach (int e in new[] { 0, 400, 430 })
                foreach (int every in new[] { 2, 4 })
                {
                    double[] a = Sprinkled(8000, e, 4, false, 3799), b = Sprinkled(64, e, every, false, 37990);
                    double[] au = Sprinkled(8000, e, 4, true, 3799), bu = Sprinkled(64, e, every, true, 37990);
                    CheckFast(() => sink += Convolution.Convolve(a, b)[777], () => sink += Convolution.Convolve(au, bu)[777], 1.75, 0.05,
                        "peaks near 2^" + e + ", every " + every + "th tap subnormal");
                }
            GC.KeepAlive(sink);
        }

        // ---------- PulseMeasurements: small samples beside a peak too large to scale ----------

        // A pulse train: a state near 2^head·sign for 46 of each 100 samples (with edges of 4), the rest a noise m·2^e.
        private static double[] Pulses(int n, int head, double sign, int e, int seed)
        {
            var rng = new Random(seed);
            var x = new double[n];
            for (int i = 0; i < n; i++)
            {
                int ph = i % 100;
                double f = ph < 50 ? 0 : ph < 54 ? (ph - 49) / 5.0 : ph < 96 ? 1 : (100 - ph) / 5.0;
                x[i] = f == 0 ? (rng.NextDouble() - 0.5) * 8e15 * Math.Pow(2, e + 100) * Math.Pow(2, -100)
                     : sign * f * Math.Pow(2, head) * (1 + 0.001 * rng.NextDouble());
            }
            return x;
        }

        // A record with a peak from 2^423 is not scaled up, so each subnormal sample in the histogram was an assist, and each
        // step of its bin's mean under 2^-1022 too: a subnormal noise state took 3 to 4.7 times as long as the same 2^80 up,
        // through StateLevels, RiseTime, FallTime, PulseWidth and DutyCycle. Normal noise near 2^-1014 is kept apart too:
        // its mean's steps were subnormal (2.3 to 2.6 times as long).
        public void PulseMeasurements_SubnormalStateBesideAHugePeak_IsNotSlow()
        {
            double sink = 0;
            foreach (var (head, e) in new[] { (423, -1074), (600, -1074), (1000, -1074), (500, -1066) })
            {
                double[] slow = Pulses(20000, head, 1, e, 3795), plain = Pulses(20000, head, 1, e + 80, 3795);
                string at = " at a peak of 2^" + head + ", noise near 2^" + (e + 52);
                CheckFast(() => sink += PulseMeasurements.StateLevels(slow).Low, () => sink += PulseMeasurements.StateLevels(plain).Low, 2, 0.05, "StateLevels" + at);
                CheckFast(() => sink += PulseMeasurements.RiseTime(slow, 1), () => sink += PulseMeasurements.RiseTime(plain, 1), 2, 0.05, "RiseTime" + at);
                CheckFast(() => sink += PulseMeasurements.DutyCycle(slow), () => sink += PulseMeasurements.DutyCycle(plain), 2, 0.05, "DutyCycle" + at);
            }
            GC.KeepAlive(sink);
        }

        // The noise state's level is the mean of its samples: it was a running mean on the 2^-1074 grid, each step rounded
        // there (relative errors past 1e-3 for a state of a few hundred units of 2^-1074), and is now kept 2^600 up. Graded
        // against the exact mean of the state's samples, beside a positive peak (noise in bin 0) and a negative one (noise
        // at the top of the range, where 0 is), with noise from a few units of 2^-1074 to near 2^-940, and in every other
        // trial some samples from 2^-930 to 2^270 in the same bin, so the two means are combined.
        public void PulseMeasurements_SmallStateBesideAHugePeak_IsItsMean()
        {
            var rng = new Random(3796);
            for (int trial = 0; trial < 300; trial++)
            {
                int head = 423 + rng.Next(600);
                double sign = rng.Next(2) == 0 ? 1 : -1;
                double[] x = Pulses(200 + rng.Next(400), head, sign, -1114 + rng.Next(120), 37960 + trial);
                if (trial % 2 == 1)
                    for (int i = 0; i < x.Length; i += 1 + rng.Next(30))
                        if (Math.Abs(x[i]) < Math.Pow(2, -900)) x[i] = (rng.NextDouble() - 0.5) * Math.Pow(2, -930 + rng.Next(rng.Next(2) == 0 ? 40 : 1200));
                BigInteger sum = BigInteger.Zero;
                int count = 0;
                foreach (double v in x) if (Math.Abs(v) < Math.Pow(2, 300)) { sum += Units(v); count++; }
                double got = sign > 0 ? PulseMeasurements.StateLevels(x).Low : PulseMeasurements.StateLevels(x).High;
                double exact = Nearest(sum * (BigInteger.One << 64) / count, -2148 - 64);
                Check.True(Math.Abs(got - exact) <= Math.Abs(exact) * Math.Pow(2, -40) + double.Epsilon,
                    "trial " + trial + " (peak " + sign + "·2^" + head + "): " + got + " for " + exact);
            }
        }

        // ---------- Window.CoherentGain: a subnormal tail ----------

        // A head of 1024 entries near 2^head (positive, or of either sign) and a tail m·2^e, m under 4e15.
        private static double[] Taper(int n, int head, int e, bool positive, int seed)
        {
            var rng = new Random(seed);
            var x = new double[n];
            for (int i = 0; i < n; i++)
            {
                double t = rng.NextDouble();
                x[i] = i < 1024 ? (0.5 + t) * Math.Pow(2, head) : (positive ? t : t - 0.5) * 4e15 * Math.Pow(2, e + 100) * Math.Pow(2, -100);
            }
            return x;
        }

        // Each subnormal entry was a microcode assist in every sum of the compensated mean it entered: a window with a head
        // from 2^-290 to 2^290 and a subnormal tail took 4.8 to 8.5 times as long as with the tail 2^80 up.
        public void CoherentGain_SubnormalTail_IsNotSlow()
        {
            double sink = 0;
            foreach (bool positive in new[] { true, false })
                foreach (int head in new[] { -290, 0, 290 })
                {
                    double[] slow = Taper(16384, head, -1074, positive, 3797), plain = Taper(16384, head, -994, positive, 3797);
                    CheckFast(() => sink += Window.CoherentGain(slow), () => sink += Window.CoherentGain(plain), 2, 0.05,
                        (positive ? "positive" : "mixed") + " head 2^" + head);
                }
            GC.KeepAlive(sink);
        }

        // The subnormal entries are left out of the sum and their sizes put in the bound: the mean is still the exact one
        // rounded once. Graded bitwise against the exact mean, on heads near 1 with subnormal tails, heads that cancel to
        // exactly 0 (the mean is then the tail's, subnormal), and heads whose mean is a midpoint that the tail decides.
        public void CoherentGain_SubnormalTail_IsTheMeanRoundedOnce()
        {
            var rng = new Random(3798);
            for (int trial = 0; trial < 3000; trial++)
            {
                int kind = trial % 3, n = kind == 2 ? 1 << rng.Next(1, 7) : 2 + rng.Next(60);
                var x = new double[n];
                for (int i = 0; i < n; i++)
                    x[i] = rng.Next(3) == 0 ? (rng.Next(2) == 0 ? 1 : -1) * rng.Next(0, 1 << rng.Next(1, 31)) * (double)rng.Next(1, 1 << 22) * double.Epsilon
                         : kind == 0 ? (rng.Next(4) == 0 ? -1 : 1) * (0.5 + rng.NextDouble()) : 0;
                if (kind == 1) { double h = 1 + rng.NextDouble(); x[0] = h; x[1] = -h; }
                if (kind == 2)
                {
                    double h = 1 + rng.NextDouble(), half = (BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(h) + 1) - h) / 2;
                    x[0] = h * n;
                    x[1] = half * n;                                        // the normal entries sum to a midpoint times n
                    for (int i = 2; i < n; i++) x[i] = Math.Abs(x[i]) < 2.2250738585072014E-308 ? x[i] : 0;
                }
                if (n > 2) x[2 + rng.Next(n - 2)] = (rng.Next(2) == 0 ? 1 : -1) * rng.Next(1, 1000) * double.Epsilon;
                BigInteger sum = BigInteger.Zero;
                foreach (double v in x) sum += Units(v);
                BigInteger q = BigInteger.DivRem(BigInteger.Abs(sum) << 100, n, out BigInteger rem);
                if (!rem.IsZero) q |= BigInteger.One;
                double want = Nearest(sum.Sign < 0 ? -q : q, -2148 - 100), got = Window.CoherentGain(x);
                Check.True(got.Equals(want), "trial " + trial + " [" + string.Join(", ", Array.ConvertAll(x, v => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture))) + "]: " + got.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + " for " + want.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
            }
        }
    
        // ---------- PeakInterpolation.Parabolic: subnormal neighbours beside a centre from 2^-400 ----------

        // Only peaks under 2^-400 are scaled up, so a subnormal left − right was halved on the subnormal grid before the
        // division: (3·2^-1074, 2^-400, 0) gave an offset 33% off, and (2^-1074, 1e-100, 0) −0 for −1.2e-224. Graded against
        // the exact vertex (left − right) / (2·(left − 2·centre + right)) wherever that is normal.
        public void Parabolic_SubnormalNeighbours_AreNotHalvedOnTheSubnormalGrid()
        {
            var rng = new Random(3797);
            var cases = new System.Collections.Generic.List<(double, double, double)>
            {
                (3 * double.Epsilon, Math.Pow(2, -400), 0), (3 * double.Epsilon, Math.Pow(2, -399), 0), (double.Epsilon, 1e-100, 0),
            };
            for (int t = 0; t < 3000; t++)
            {
                double centre = (1 + rng.NextDouble()) * Math.Pow(2, -400 + rng.Next(402));
                double Side() => rng.Next(8) == 0 ? 0 : (rng.Next(2) == 0 ? 1 : -1) * (double)(1L + (long)(rng.NextDouble() * Math.Pow(2, 1 + rng.Next(52)))) * double.Epsilon;
                cases.Add((Side(), centre, Side()));
            }
            int checkedCount = 0;
            foreach (var (left, centre, right) in cases)
            {
                BigInteger num = Units(left) - Units(right), den = 2 * (Units(left) - 2 * Units(centre) + Units(right));
                if (num.IsZero) continue;
                double want = Nearest((num << 1400) / den, -1400);
                if (Math.Abs(want) < 2.2250738585072014E-308) continue;                         // an offset that underflows: documented
                double got = PeakInterpolation.Parabolic(left, centre, right).Offset;
                Check.True(Math.Abs(got - want) <= Math.Abs(want) * Math.Pow(2, -48),
                    "(" + left.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + ", " + centre.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + ", " + right.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "): "
                    + got.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + " for " + want.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
                checkedCount++;
            }
            Check.True(checkedCount > 2500, "checked " + checkedCount);
            // A normal difference under 2^-1021 with its last bit set lost that bit when halved first, which the tolerance
            // above does not see: here the offset is a power of two times the difference, exactly.
            double odd = (Math.Pow(2, 52) + 1) * double.Epsilon;                                // 2^-1022·(1 + 2^-52)
            Check.Equal(-odd * Math.Pow(2, 398), PeakInterpolation.Parabolic(odd, Math.Pow(2, -400), 0).Offset);
            Check.Equal(odd * Math.Pow(2, 398), PeakInterpolation.Parabolic(0, Math.Pow(2, -400), odd).Offset);
        }

        // ---------- PhaseUnwrap.Unwrap: a jump of exactly ±π ----------

        // The summary said jumps were brought into (−π, π], but a jump of exactly −π keeps its sign, as NumPy's does (the
        // correctness reviewer, round 379): the summary now says [−π, π], and this pins both ends, a turn away too.
        public void Unwrap_JumpOfExactlyPi_KeepsItsSign()
        {
            foreach (var (first, second) in new[] { (0.0, -Math.PI), (0.0, Math.PI), (2 * Math.PI, Math.PI), (-2 * Math.PI, -Math.PI) })
            {
                double[] got = PhaseUnwrap.Unwrap(new[] { first, second });
                Check.Equal(first, got[0]);
                Check.Equal(second, got[1], "[" + first + ", " + second + "]");
            }
        }
}
}
