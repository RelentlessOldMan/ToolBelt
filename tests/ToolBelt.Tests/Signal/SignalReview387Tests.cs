using System;
using System.Diagnostics;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 387 (Signal analysis, forty-ninth pass): EnvelopeFollower's route into its scaled
    // path with a zero level or envelope (R385-1). Each record is timed against the same record 2^600 up, in turns, so a
    // burst of load slows both, and is a million samples so the 0.5 ms of slack is small beside it.
    public sealed class SignalReview387Tests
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

        // Three attempts, each side's best taken over all three: load only slows code, so each side's best is near its
        // speed. Passing on any one attempt let HEAD pass once, a burst having slowed only that attempt's plain runs
        // (1.16 against 1.7 to 2.0).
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

        private const double Up = 4.149515568880993E+180;                                          // 2^600

        // Rises from a zero envelope with a fast attack and a slow release: a level between 3e-306 and 1e-303 after each
        // Reset(0) is under the slow release's product bound, the larger, and past the attack's, so it entered the scaled
        // path only for TinyNext to send it back, 1.6 to 1.8 times as long as 2^600 up; tested by the attack's bound, 1.0
        // to 1.4 times (R385-1).
        public void EnvelopeFollower_RisesFromAZeroEnvelope_FastAttack_AreNotSlow()
        {
            var random = new Random(3871);
            var tiny = new double[1000000];
            for (int i = 0; i < tiny.Length; i++) tiny[i] = Math.Pow(10, -305.5 + 2.5 * random.NextDouble());
            var plain = new double[tiny.Length];
            for (int i = 0; i < tiny.Length; i++) plain[i] = tiny[i] * Up;
            var a = new EnvelopeFollower(48000, 0.001, 2);
            var b = new EnvelopeFollower(48000, 0.001, 2);
            double sink = 0;
            CheckFast(() => { foreach (double x in tiny) { a.Reset(0); a.Next(x); } sink += a.Value; },
                      () => { foreach (double x in plain) { b.Reset(0); b.Next(x); } sink += b.Value; }, 1.45, 0.5,
                      "EnvelopeFollower, rises from a zero envelope, fast attack");
            Check.True(!double.IsNaN(sink));
        }

        // Rises from a zero envelope with an instant release: the silence between them is under a weight of 1, whose
        // product bound is 0, so it is not worked 2^600 up; under the attack's it entered for TinyNext to send it back, and
        // the record was 1.7 to 1.9 times as long as 2^600 up, against 1.3 to 1.5 (R385-1).
        public void EnvelopeFollower_RisesFromAZeroEnvelope_InstantRelease_AreNotSlow()
        {
            var random = new Random(3872);
            var tiny = new double[1000000];
            for (int i = 0; i < tiny.Length; i += 2) tiny[i] = Math.Pow(10, -302 + 10 * random.NextDouble());
            var plain = new double[tiny.Length];
            for (int i = 0; i < tiny.Length; i++) plain[i] = tiny[i] * Up;
            var a = new EnvelopeFollower(48000, 2, 0);
            var b = new EnvelopeFollower(48000, 2, 0);
            double sink = 0;
            CheckFast(() => { a.Reset(0); foreach (double x in tiny) a.Next(x); sink += a.Value; },
                      () => { b.Reset(0); foreach (double x in plain) b.Next(x); sink += b.Value; }, 1.6, 0.5,
                      "EnvelopeFollower, rises from a zero envelope, instant release");
            Check.True(!double.IsNaN(sink));
        }

        // The new test is on the both-tiny route only, where a level and envelope both nonzero and under 2^-968 are still
        // worked whatever the bounds: held near 1e-300 with a fast attack (past the attack's product) the differences'
        // products are subnormal, worked 2^600 up 1.8 to 2.0 times as long as the record 2^600 up; sent to the plain step
        // by the attack's bound, 12.6 times.
        public void EnvelopeFollower_HeldTinyLevel_FastAttack_IsNotSlow()
        {
            var random = new Random(3873);
            var held = new double[1000000];
            for (int i = 0; i < held.Length; i++) held[i] = 1e-300 * (1 + random.Next(-4, 5) * 1.1102230246251565E-16);   // 2^-53
            var plain = new double[held.Length];
            for (int i = 0; i < held.Length; i++) plain[i] = held[i] * Up;
            var a = new EnvelopeFollower(48000, 0.001, 0);
            var b = new EnvelopeFollower(48000, 0.001, 0);
            double sink = 0;
            CheckFast(() => { a.Reset(1e-300); foreach (double x in held) a.Next(x); sink += a.Value; },
                      () => { b.Reset(1e-300 * Up); foreach (double x in plain) b.Next(x); sink += b.Value; }, 3, 0.5,
                      "EnvelopeFollower, a held level near 1e-300, fast attack");
            Check.True(!double.IsNaN(sink));
        }

        // Silence under a negative envelope rises onto it with the attack's weight: with a slow attack and a fast release
        // an envelope of -1e-304 is under the attack's product and not the release's, so the bound must be the attack's
        // (by the release's, the plain step's subnormal products were 4.6 to 6.6 times as long as 2^600 up; worked 2^600 up,
        // 2.5 to 2.7 times). The bound was 3.5, and a full run under other jobs' load read 3.7 in every attempt (R390-2,
        // round 392): 4.1 is between that and the old 4.6.
        public void EnvelopeFollower_SilenceUnderANegativeEnvelope_IsNotSlow()
        {
            var a = new EnvelopeFollower(48000, 2, 0.001);
            var b = new EnvelopeFollower(48000, 2, 0.001);
            var silence = new double[1000000];
            double sink = 0;
            CheckFast(() => { a.Reset(-1e-304); foreach (double x in silence) a.Next(x); sink += a.Value; },
                      () => { b.Reset(-1e-304 * Up); foreach (double x in silence) b.Next(x); sink += b.Value; }, 4.1, 0.5,
                      "EnvelopeFollower, silence under a negative envelope");
            Check.True(!double.IsNaN(sink));
        }
    }
}
