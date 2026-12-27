using System;
using System.Diagnostics;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 385 (Signal analysis, forty-seventh pass): timing tests for routes into
    // EnvelopeFollower's scaled path that no test covered (R381-2); each fails with the route's mutant. Each is timed
    // against the same record 2^600 up, in turns, so a burst of load slows both.
    public sealed class SignalReview385Tests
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

        // The record from start, against the record and start 2^600 up, every operation normal. The records are a million
        // samples (4 to 15 ms) so that the slack, for the timer and load, is small beside them: round 381's tests take
        // 200,000 (about 1 ms) with 1 ms of slack, which passed a bound of 2 at 2.7 (R385-2).
        private static void Timed(double attack, double release, double start, double[] tiny, string what, double bound)
        {
            var plain = new double[tiny.Length];
            for (int i = 0; i < tiny.Length; i++) plain[i] = tiny[i] * 4.149515568880993E+180;    // 2^600
            var a = new EnvelopeFollower(48000, attack, release);
            var b = new EnvelopeFollower(48000, attack, release);
            double sink = 0;
            CheckFast(() => { a.Reset(start); foreach (double x in tiny) a.Next(x); sink += a.Value; },
                      () => { b.Reset(start * 4.149515568880993E+180); foreach (double x in plain) b.Next(x); sink += b.Value; }, bound, 0.5, "EnvelopeFollower, " + what);
            Check.True(!double.IsNaN(sink));
        }

        // Silence decaying a subnormal envelope enters by the envelope alone (the level is 0) and is worked 2^600 up, 2.7
        // times as long as the record 2^600 up; entered by the level alone, the plain step's subnormal products were 8 to
        // 26 times as long (R381-2).
        public void EnvelopeFollower_SilenceUnderASubnormalEnvelope_IsNotSlow()
        {
            Timed(2, 2, 1e-310, new double[1000000], "silence under a subnormal envelope", 4);
        }

        // The path's bounds are the larger of the two weights' (the slower one's). With a fast attack and a slow release, or
        // the other way, a level held near 1e-288 is under the slow weight's bounds and not the fast one's, and its
        // differences' products by the slow weight are subnormal: 1.7 to 2.4 times as long as 2^600 up, but with the
        // fast weight's bounds 2.45 to 3.9 times. Every other test had equal weights (R381-2).
        public void EnvelopeFollower_HeldLevel_UnequalWeights_IsNotSlow()
        {
            var random = new Random(3852);
            var held = new double[1000000];
            for (int i = 0; i < held.Length; i++) held[i] = 1e-288 * (1 + random.Next(-4, 5) * 1.1102230246251565E-16);   // 2^-53
            Timed(0.001, 2, 1e-288, held, "a held level near 1e-288, fast attack", 2.8);
            Timed(2, 0.001, 1e-288, held, "a held level near 1e-288, fast release", 2.25);
        }
    }
}
