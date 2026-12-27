using System;
using System.Diagnostics;
using System.Numerics;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 381 (Signal analysis, forty-third pass). Each test failed before its fix, or guards a new
    // path against an exact reference. Timing tests time the slow and the plain input in turns, so a burst of load slows
    // both.
    public sealed class SignalReview381Tests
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

        // A double of either sign whose size is spread over all of the doubles' exponents, now and then 0, a subnormal or
        // a few units of 2^-1074.
        private static double Spread(Random random)
        {
            double size;
            switch (random.Next(6))
            {
                case 0: size = BitConverter.Int64BitsToDouble(random.Next(0, 64)); break;
                case 1: size = BitConverter.Int64BitsToDouble((long)(random.NextDouble() * (1L << 52))); break;
                default: size = (1 + random.NextDouble()) * Math.Pow(2, random.Next(-1022, 20)); break;
            }
            return random.Next(2) == 0 ? -size : size;
        }

        // R380-1: where an operand, the difference or the product can be subnormal, Next is worked 2^600 up even with the level
        // or the envelope at or over 2^-900; graded bit for bit against the old arithmetic over weights from 1 down to 0
        // (τ·fs up to 1e308 and past it), with levels near where the product or the difference turns subnormal, a few ulps
        // from the envelope (a held level), 0, and anywhere.
        public void EnvelopeFollower_SubnormalProduct_IsBitForBitTheOldArithmetic()
        {
            var random = new Random(381);
            for (int trial = 0; trial < 800; trial++)
            {
                double rate = Math.Pow(10, random.Next(0, 10)), attack = random.Next(6) == 0 ? 0 : Math.Pow(10, random.Next(-6, 309)) / rate;
                double release = random.Next(6) == 0 ? 0 : Math.Pow(10, random.Next(-6, 309)) / rate;
                if (random.Next(10) == 0) { rate = 1e308; attack = release = 1e308; }               // weights of 0
                var follower = new EnvelopeFollower(rate, attack, release);
                double ga = Weight(follower, "_attack"), gr = Weight(follower, "_release");
                // sizes near where a weight's product turns subnormal, 2^-1021/g, or the path's bound, 2^-968/g
                double g = random.Next(2) == 0 ? ga : gr;
                double centre = (g > 0 ? Math.Log(4.4501477170144028E-308 / g, 2) : -1021) + (random.Next(2) == 0 ? 53 : 0);
                double expected = random.Next(3) == 0 ? Spread(random) : Near(random, centre);
                follower.Reset(expected);
                for (int i = 0; i < 400; i++)
                {
                    int kind = random.Next(8);
                    double sample = kind == 0 ? Spread(random) : kind == 1 ? 0
                        : kind <= 3 ? Held(random, expected) : Near(random, centre);
                    if (random.Next(100) == 0)
                    {
                        // now and then a huge envelope (past 2^400, where 2^600 up would overflow) or −0
                        int reset = random.Next(6);
                        expected = reset == 0 ? (random.Next(2) == 0 ? -1 : 1) * (1 + random.NextDouble()) * Math.Pow(2, random.Next(380, 1024))
                            : reset == 1 ? -0.0 : Near(random, centre);
                        follower.Reset(expected);
                    }
                    double level = Math.Abs(sample);
                    expected = OldStep(expected, level, level > expected ? ga : gr);
                    double got = follower.Next(sample);
                    if (BitConverter.DoubleToInt64Bits(got) != BitConverter.DoubleToInt64Bits(expected))
                        throw new CheckFailedException("trial " + trial + " step " + i + ": " + got.ToString("R") + " for " + expected.ToString("R"));
                }
            }
        }

        // A level a few ulps from the envelope, of either sign.
        private static double Held(Random random, double value)
        {
            long bits = BitConverter.DoubleToInt64Bits(Math.Abs(value)) + random.Next(-4, 5);
            double x = bits < 0 ? 0 : BitConverter.Int64BitsToDouble(bits);
            return random.Next(2) == 0 ? -x : x;
        }

        // A double of either sign within about 2^60 of 2^centre (kept in range).
        private static double Near(Random random, double centre)
        {
            double e = Math.Max(-1074, Math.Min(1000, centre + random.Next(-60, 4)));
            double x = (1 + random.NextDouble()) * Math.Pow(2, e);
            return random.Next(2) == 0 ? -x : x;
        }

        // R380-1: subnormal levels after Reset(1e-200) with τ = 1e107 at 1 kHz were 9.1 times as long as the record 2^600 up,
        // levels near 1e-270 from 0 with τ = 1e37 8.7 times.
        public void EnvelopeFollower_SubnormalProduct_IsNotSlow()
        {
            var random = new Random(3811);
            var subnormal = new double[1000000];
            for (int i = 0; i < subnormal.Length; i++) subnormal[i] = BitConverter.Int64BitsToDouble((long)(random.NextDouble() * (1L << 52)));
            // 4.5, not 2.9: the fixed code measures 2.3 to 2.9 on these two, and missed 2.9 in a full run (R390-2, round 392).
            Timed(1e107, 1e-200, subnormal, "subnormal levels after Reset(1e-200)", bound: 4.5);
            var near = new double[1000000];
            for (int i = 0; i < near.Length; i++) near[i] = (1 + random.NextDouble()) * 1e-270;
            Timed(1e37, 0, near, "levels near 1e-270", bound: 4.5);
        }

        // Round 381's first try at R380-1 tested the size: a held level near 1e-300, its steps a few subnormal ulps, was 11
        // times as long as before (and 16 times the record 2^600 up), and subnormal noise under a long time constant, whose
        // products round to 0, 4 to 8 times.
        public void EnvelopeFollower_HeldTinyLevel_IsNotSlow()
        {
            var random = new Random(3812);
            var held = new double[1000000];
            for (int i = 0; i < held.Length; i++) held[i] = 1e-300 * (1 + random.Next(-4, 5) * 1.1102230246251565E-16);   // 2^-53
            Timed(0.001, 0, held, "a held level near 1e-300", 48000);
            var noise = new double[1000000];
            for (int i = 0; i < noise.Length; i++) noise[i] = random.Next(0, 40001) * double.Epsilon;
            Timed(2, 0, noise, "subnormal noise, τ = 2 s", 48000);
        }

        // With a weight of 0 (τ·fs past double.MaxValue) round 381's first try tested every ordinary sample out of line, 1.3
        // times as long; timed against the same record with an ordinary weight.
        public void EnvelopeFollower_ZeroWeight_OrdinaryRecord_IsNotSlow()
        {
            var random = new Random(3813);
            var levels = new double[200000];
            for (int i = 0; i < levels.Length; i++) levels[i] = Math.Pow(10, -3 * random.NextDouble());
            var a = new EnvelopeFollower(1e308, 1e308, 1e308);
            var b = new EnvelopeFollower(48000, 1, 1);
            Check.Equal(0.0, Weight(a, "_attack"));
            double sink = 0;
            CheckFast(() => { a.Reset(0.5); foreach (double x in levels) a.Next(x); sink += a.Value; },
                      () => { b.Reset(0.5); foreach (double x in levels) b.Next(x); sink += b.Value; }, 1.25, 0.1, "EnvelopeFollower, a weight of 0");
            Check.True(!double.IsNaN(sink));
        }

        // R381-3: with a weight of 0 round 381 worked a subnormal record 2^600 up, 1.8 times as long as the plain step, which
        // is as fast as on a record of zeros, which never takes the scaled path (a reference with a weight above 0 is no
        // good: a random record's rises and falls mispredict, as slow as the scaled path).
        public void EnvelopeFollower_ZeroWeight_SubnormalRecord_IsNotSlow()
        {
            var random = new Random(3815);
            var tiny = new double[200000];
            for (int i = 0; i < tiny.Length; i++) tiny[i] = BitConverter.Int64BitsToDouble((long)(random.NextDouble() * (1L << 52)));
            var plain = new double[tiny.Length];
            var a = new EnvelopeFollower(1e308, 1e308, 1e308);
            var b = new EnvelopeFollower(1e308, 1e308, 1e308);
            Check.Equal(0.0, Weight(a, "_attack"));
            double sink = 0;
            CheckFast(() => { a.Reset(); foreach (double x in tiny) a.Next(x); sink += a.Value; },
                      () => { b.Reset(); foreach (double x in plain) b.Next(x); sink += b.Value; }, 1.3, 0.2, "EnvelopeFollower, a weight of 0 on a subnormal record");
            Check.True(!double.IsNaN(sink));
        }

        // R381-3: round 381 worked a step 2^600 up wherever the level or the envelope was under the bound, so subnormal levels
        // under a normal envelope, where the difference, the product and the sum are all normal, were 2.7 and 2.3 times as
        // long as the same record with zeros for the subnormals (which never takes the scaled path), and a level held at a
        // small envelope steps by 0 and needs no scaling either.
        public void EnvelopeFollower_SubnormalLevelsUnderANormalEnvelope_AreNotSlow()
        {
            var random = new Random(3816);
            var tiny = new double[200000];
            var mixed = new double[tiny.Length];
            for (int i = 0; i < tiny.Length; i++)
            {
                tiny[i] = BitConverter.Int64BitsToDouble((long)(random.NextDouble() * (1L << 52)));
                mixed[i] = random.Next(4) == 0 ? random.NextDouble() : tiny[i];
            }
            var zeros = new double[tiny.Length];
            var mixedZeros = new double[tiny.Length];
            for (int i = 0; i < tiny.Length; i++) mixedZeros[i] = mixed[i] < 2.2250738585072014E-308 ? 0 : mixed[i];
            double sink = 0;
            var a = new EnvelopeFollower(1000, 1e100, 1e100);
            var b = new EnvelopeFollower(1000, 1e100, 1e100);
            CheckFast(() => { a.Reset(1); foreach (double x in tiny) a.Next(x); sink += a.Value; },
                      () => { b.Reset(1); foreach (double x in zeros) b.Next(x); sink += b.Value; }, 1.3, 0.2, "EnvelopeFollower, subnormal levels under an envelope of 1");
            var c = new EnvelopeFollower(48000, 0.001, 0.1);
            var d = new EnvelopeFollower(48000, 0.001, 0.1);
            CheckFast(() => { c.Reset(); foreach (double x in mixed) c.Next(x); sink += c.Value; },
                      () => { d.Reset(); foreach (double x in mixedZeros) d.Next(x); sink += d.Value; }, 1.3, 0.2, "EnvelopeFollower, subnormal levels between normal ones");
            // a level held at the envelope, 1e-290, over 2^-968 but under near: no step at all
            var held = new double[1000000];
            var ones = new double[held.Length];
            for (int i = 0; i < held.Length; i++) { held[i] = 1e-290; ones[i] = 1; }
            var e = new EnvelopeFollower(48000, 0.001, 0.001);
            var f = new EnvelopeFollower(48000, 0.001, 0.001);
            Check.True(1e-290 < Weight(e, "_near"));
            CheckFast(() => { e.Reset(1e-290); foreach (double x in held) e.Next(x); sink += e.Value; },
                      () => { f.Reset(1); foreach (double x in ones) f.Next(x); sink += f.Value; }, 1.3, 0.2, "EnvelopeFollower, a level held at the envelope");
            Check.True(!double.IsNaN(sink));
        }

        // A million samples (about 4 ms 2^600 up) with 0.5 ms of slack: with 200,000 the slack of 1 ms was a whole plain run,
        // which took the bound of 2 to about 3, and further on a faster machine (R385-2, round 389). The path is 2.0 to 2.7
        // times the record 2^600 up.
        private static void Timed(double tau, double start, double[] tiny, string what, double rate = 1000, double bound = 2.9)
        {
            var plain = new double[tiny.Length];
            for (int i = 0; i < tiny.Length; i++) plain[i] = tiny[i] * 4.149515568880993E+180;    // 2^600
            var a = new EnvelopeFollower(rate, tau, tau);
            var b = new EnvelopeFollower(rate, tau, tau);
            double sink = 0;
            CheckFast(() => { a.Reset(start); foreach (double x in tiny) a.Next(x); sink += a.Value; },
                      () => { b.Reset(start * 4.149515568880993E+180); foreach (double x in plain) b.Next(x); sink += b.Value; }, bound, 0.5, "EnvelopeFollower, " + what);
            Check.True(!double.IsNaN(sink));
        }
    }
}
