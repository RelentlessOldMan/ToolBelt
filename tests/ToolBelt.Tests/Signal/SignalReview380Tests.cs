using System;
using System.Diagnostics;
using System.Numerics;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 380 (Signal analysis, forty-second pass). Each test failed before its fix, or guards a new
    // path against an exact reference. Timing tests time the slow and the plain input in turns, so a burst of load slows
    // both.
    public sealed class SignalReview380Tests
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

        // Value + g·(level − Value) as Next worked it before round 380, with the subnormal arithmetic the hardware does.
        private static double OldStep(double value, double level, double g)
        {
            if (g == 1) return level;
            double step = level - value;
            return double.IsInfinity(step) ? (1 - g) * value + g * level : value + g * step;
        }

        private static double Weight(EnvelopeFollower follower, string name) =>
            (double)typeof(EnvelopeFollower).GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(follower)!;

        // A random double under 2^-900: a subnormal, a small normal or one just under the bound, and now and then a tie-maker
        // (a few units of 2^-1074) or zero.
        private static double TinySample(Random random)
        {
            switch (random.Next(5))
            {
                case 0: return BitConverter.Int64BitsToDouble(random.Next(1, 64));
                case 1: return BitConverter.Int64BitsToDouble((long)(random.NextDouble() * (1L << 52)));
                case 2: return random.NextDouble() * Math.Pow(2, -random.Next(900, 1022));
                case 3: return random.NextDouble() * 1.1830521861667747E-271;
                default: return random.Next(4) == 0 ? 0.0 : BitConverter.Int64BitsToDouble(random.Next(1, 1 << 20));
            }
        }

        public void EnvelopeFollower_TinyRecord_IsBitForBitTheOldArithmetic()
        {
            var random = new Random(380);
            double[] taus = { 0, 1e-6, 1e-3, 0.01, 0.5, 3, 1e6, 1e18, 1e170, 1e175, 1e180, 1e190, 1e250, 3.9e307 };
            for (int trial = 0; trial < 400; trial++)
            {
                var follower = new EnvelopeFollower(1000, taus[random.Next(taus.Length)], taus[random.Next(taus.Length)]);
                double attack = Weight(follower, "_attack"), release = Weight(follower, "_release");
                double start = random.Next(3) == 0 ? -TinySample(random) : TinySample(random);
                follower.Reset(start);
                double expected = start;
                for (int i = 0; i < 500; i++)
                {
                    double sample = TinySample(random) * (random.Next(2) == 0 ? -1 : 1);
                    if (random.Next(50) == 0) sample = random.NextDouble() * 1e-300;   // a normal level now and then
                    if (random.Next(60) == 0) sample = random.NextDouble() * Math.Pow(2, -random.Next(1, 900));   // off the tiny path
                    if (random.Next(80) == 0)                                           // a reset in the middle of a record
                    {
                        expected = random.Next(2) == 0 ? TinySample(random) : random.NextDouble() * 1e-200;
                        follower.Reset(expected);
                    }
                    double level = Math.Abs(sample);
                    expected = OldStep(expected, level, level > expected ? attack : release);
                    double got = follower.Next(sample);
                    if (BitConverter.DoubleToInt64Bits(got) != BitConverter.DoubleToInt64Bits(expected))
                        throw new CheckFailedException("trial " + trial + " step " + i + ": " + got.ToString("R") + " for " + expected.ToString("R"));
                }
            }
        }

        public void EnvelopeFollower_TinyRecord_IsNotSlow()
        {
            var random = new Random(3801);
            var tiny = new double[1000000];
            for (int i = 0; i < tiny.Length; i++) tiny[i] = BitConverter.Int64BitsToDouble((long)(random.NextDouble() * (1L << 52)));
            var plain = new double[tiny.Length];
            for (int i = 0; i < tiny.Length; i++) plain[i] = tiny[i] * 4.149515568880993E+180;    // 2^600
            var a = new EnvelopeFollower(1000, 0.01, 0.05);
            var b = new EnvelopeFollower(1000, 0.01, 0.05);
            double sink = 0;
            // the last value only: summing every subnormal output was an assist in the test itself
            // a million samples with 0.5 ms of slack, as 200,000 with 1 ms took the bound of 2 to about 3 (R385-2, round 389)
            CheckFast(() => { a.Reset(); foreach (double x in tiny) a.Next(x); sink += a.Value; },
                      () => { b.Reset(); foreach (double x in plain) b.Next(x); sink += b.Value; }, 2.9, 0.5, "EnvelopeFollower, subnormal record");
            Check.True(!double.IsNaN(sink));
        }

        // A weight near 1e-183: 2^600 up, its product with a step under 2^-422 was subnormal, 11 times as long as at HEAD,
        // where it went to 0 at once; such a weight is left to the old arithmetic. A weight near 1e-45 is not: with levels
        // near 2^-900 the old product was subnormal. Timed against the record 2^800 up, where every product is normal.
        public void EnvelopeFollower_TinyRecord_HugeTimeConstant_IsNotSlow()
        {
            var random = new Random(3802);
            var subnormal = new double[1000000];
            for (int i = 0; i < subnormal.Length; i++) subnormal[i] = BitConverter.Int64BitsToDouble((long)(random.NextDouble() * (1L << 52)));
            HugeTimeConstant(1e180, 1e185, subnormal);
            var near = new double[1000000];
            for (int i = 0; i < near.Length; i++) near[i] = (1 + random.NextDouble()) * 5.915260930833874E-272;   // 2^-901
            HugeTimeConstant(1e40, 1e42, near);
        }

        // A million samples with 0.5 ms of slack (R385-2, round 389), as in SignalReview381Tests.Timed.
        private static void HugeTimeConstant(double attack, double release, double[] tiny)
        {
            var plain = new double[tiny.Length];
            for (int i = 0; i < tiny.Length; i++) plain[i] = tiny[i] * 6.668014432879854E+240;    // 2^800
            var a = new EnvelopeFollower(1000, attack, release);
            var b = new EnvelopeFollower(1000, attack, release);
            double sink = 0;
            CheckFast(() => { a.Reset(); foreach (double x in tiny) a.Next(x); sink += a.Value; },
                      () => { b.Reset(); foreach (double x in plain) b.Next(x); sink += b.Value; }, 2.9, 0.5, "EnvelopeFollower, tiny record, release time " + release);
            Check.True(!double.IsNaN(sink));
        }
    }
}
