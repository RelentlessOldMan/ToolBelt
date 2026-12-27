using System;
using System.Diagnostics;
using System.Numerics;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 388 (Signal analysis, fiftieth pass). Each test failed before its fix, or guards a new
    // path against an exact reference. Timing tests time the slow and the plain input in turns, so a burst of load slows
    // both.
    public sealed class SignalReview388Tests
    {
        // The best of five runs of each, in turns, after at least ten of each and 500 ms to warm up (so the JIT has moved
        // both to their final tier): (slow, plain) in ms.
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

        // Three attempts, each side's best over all of them compared once: load only slows code, and a burst that slowed
        // only the plain side in one attempt let a slow path pass (R387-1).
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

        // x in units of 2^-1074.
        private static BigInteger Units(double x)
        {
            var (m, e) = Decompose(x);
            return new BigInteger(m) << (e + 1074);
        }

        // m·2^e (m > 0) rounded once to the nearest double, ties to even; m carries a sticky last bit when it was cut.
        private static double Nearest(BigInteger m, int e)
        {
            int bits = 0;
            while (BigInteger.One << bits <= m) bits++;
            int top = bits - 1 + e;
            if (top > 1023) return double.PositiveInfinity;
            int ulp = Math.Max(top - 52, -1074), shift = ulp - e;
            if (shift <= 0) return (double)(m << -shift) * Math.Pow(2, ulp);
            BigInteger q = m >> shift, rem = m - (q << shift), half = BigInteger.One << (shift - 1);
            if (rem > half || (rem == half && !q.IsEven)) q++;
            return (double)q * Math.Pow(2, ulp);
        }

        // The exact mean, rounded once; a zero sum is +0 unless every entry is −0.
        private static double ExactMean(double[] w)
        {
            BigInteger sum = 0;
            bool allNegativeZero = true;
            foreach (double v in w)
            {
                sum += Units(v);
                if (BitConverter.DoubleToInt64Bits(v) != long.MinValue) allNegativeZero = false;
            }
            if (sum.IsZero) return allNegativeZero ? -0.0 : 0.0;
            BigInteger q = BigInteger.DivRem(BigInteger.Abs(sum) << 200, w.Length, out BigInteger rem);
            if (!rem.IsZero) q |= 1;
            double r = Nearest(q, -1074 - 200);
            return sum.Sign < 0 ? -r : r;
        }

        // The exact mean's sign when it rounds to 0: the sum's.
        private static void Same(double got, double[] w, string what)
        {
            double want = ExactMean(w);
            BigInteger sum = 0;
            foreach (double v in w) sum += Units(v);
            if (want == 0 && !sum.IsZero) want = sum.Sign < 0 ? -0.0 : 0.0;
            if (BitConverter.DoubleToInt64Bits(got) != BitConverter.DoubleToInt64Bits(want))
                throw new CheckFailedException(what + ": " + got.ToString("R") + " for " + want.ToString("R"));
        }

        private static double Subnormal(Random rng, long most) => BitConverter.Int64BitsToDouble(1 + (long)(rng.NextDouble() * (most - 1)));

        // ---------- Window.CoherentGain: means under 2^-900 settled at scale 1 ----------

        // Normal entries whose pairs cancel to a few units of 2^-1074 or to normal means under 2^-900, with subnormal entries
        // of either sign whose sizes sum under or over 2^53 units, means on and next to the subnormal grid's midpoints, and
        // −0 entries: against the exact mean.
        public void CoherentGain_MeansUnder2ToMinus900_MatchExact()
        {
            var rng = new Random(3881);
            for (int trial = 0; trial < 6000; trial++)
            {
                int n = 2 + rng.Next(trial % 10 == 0 ? 3000 : 40);
                var w = new double[n];
                for (int i = 0; i + 1 < n; i += 2)
                {
                    // a normal a and −(a − u), exact, summing to u: a few units, or a normal number near a's own size
                    double a = (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(-1022, trial % 4 == 0 ? 1000 : -900));
                    long ulps = rng.Next(4) == 0 ? 0 : rng.Next(-5, 6);
                    double ulp = Math.Abs(BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(a) + 1) - a);
                    double b = -(a - ulps * ulp);
                    if (rng.Next(2) == 0) { a = -a; b = -b; }
                    w[i] = a;
                    w[i + 1] = b;
                }
                int kind = trial % 6;
                for (int j = rng.Next(0, 5); j > 0; j--)
                {
                    int at = rng.Next(n);
                    w[at] = kind == 0 ? Subnormal(rng, 1L << 52)                    // up to 2^52 units each: past 2^53 together
                        : kind == 1 ? Subnormal(rng, 1L << 20)
                        : kind == 2 ? -0.0
                        : Subnormal(rng, 1L << 40);
                    if (kind != 2 && rng.Next(2) == 0) w[at] = -w[at];
                }
                if (kind == 5 && n % 2 == 0)
                {
                    // a mean on a midpoint of the subnormal grid: the other entries' sum made (2k + 1)·n/2 units
                    BigInteger rest = 0;
                    for (int i = 1; i < n; i++) rest += Units(w[i]);
                    BigInteger target = (2 * rng.Next(1, 1000) + 1) * (BigInteger)n / 2 + rng.Next(-1, 2), first = target - rest;
                    if (BigInteger.Abs(first) < (BigInteger.One << 52)) w[0] = BitConverter.Int64BitsToDouble((long)BigInteger.Abs(first)) * first.Sign;
                }
                Same(Window.CoherentGain(w), w, "trial " + trial + ", n " + n);
            }
            // the left-out subnormal entries' sizes at and next to 2^53 units, the mean carried by them alone
            foreach (long size in new[] { (1L << 52) - 1, 1L << 52, (1L << 52) + 1 })
                foreach (int sign in new[] { 1, -1 })
                {
                    double half = BitConverter.Int64BitsToDouble(size / 2), rest = BitConverter.Int64BitsToDouble(size - size / 2);
                    var w = new[] { 1.0, half, -1.0, sign * rest, 0.25, -0.25 };
                    Same(Window.CoherentGain(w), w, "sizes " + size + ", sign " + sign);
                }
            // sizes past 2^53 units, where the sum of the left-out entries rounds: 2^53 + 1 units over 6 is a midpoint, and
            // rounded to 2^53 it is not
            foreach (int sign in new[] { 1, -1 })
            {
                double most = BitConverter.Int64BitsToDouble((1L << 52) - 1), three = BitConverter.Int64BitsToDouble(3);
                var w = new[] { 1.0, sign * most, sign * most, -1.0, sign * three, 0.0 };
                Same(Window.CoherentGain(w), w, "past 2^53, sign " + sign);
            }
            // a window past 2^300 with every entry at or above 2^-421, worked 2^600 down, whose mean is subnormal there: it
            // must not be settled on that grid
            for (int trial = 0; trial < 2000; trial++)
            {
                int n = 4 + rng.Next(40);
                var w = new double[n];
                double big = (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(301, 1000));
                w[0] = big;
                w[1] = -big;
                for (int i = 2; i + 1 < n; i += 2)
                {
                    double a = (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(-421, -380));
                    double ulp = Math.Abs(BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(a) + 1) - a);
                    w[i] = a;
                    w[i + 1] = -(a - rng.Next(-5, 6) * ulp);
                }
                if (n % 2 == 1) w[n - 1] = Math.Pow(2, -421);
                Same(Window.CoherentGain(w), w, "past 2^300, trial " + trial + ", n " + n);
            }
        }

        // Normal entries that cancel to a subnormal mean, with a subnormal entry, went past the plain sum to a BigInteger
        // one: the subnormal entry was in the bound, so its mean could never be settled. 2.2 times as long at 1, 2.8 near
        // 1e305, and 2.45 for entries of every size from 2^-1000 to 2^1000, as with a normal last entry (R374-1).
        public void CoherentGain_CancellingToSubnormal_IsNotSlow()
        {
            const int n = (1 << 20) + 1;                                    // odd: the pairs cancel, the last entry is the tail
            foreach ((double scale, double bound) in new[] { (1.0, 1.3), (1e305, 1.9) })
            {
                double[] slow = Cancelling(n, scale, 3 * double.Epsilon * n), plain = Cancelling(n, scale, 0.75 * scale);
                CheckFast(() => Window.CoherentGain(slow), () => Window.CoherentGain(plain), bound, 0.5, "scale " + scale);
            }
            var rng = new Random(3882);
            var mixed = new double[n];
            for (int i = 0; i + 1 < n; i += 2)
            {
                double a = Math.Pow(2, rng.Next(-1000, 1000)) * (1 + rng.NextDouble());
                mixed[i] = a;
                mixed[i + 1] = -a;
            }
            mixed[n - 1] = 5e-310;
            var normal = (double[])mixed.Clone();
            normal[n - 1] = 1;
            CheckFast(() => Window.CoherentGain(mixed), () => Window.CoherentGain(normal), 1.7, 0.5, "mixed sizes");
        }

        // A subnormal mean on a midpoint of its grid, which only the exact sum settles, was tried 2^600 up first, where it is
        // subnormal still and never settled: 2.2 times as long as with a normal mean, for 1.6 without the try.
        public void CoherentGain_SubnormalMidpoint_SkipsTheTryUp()
        {
            const int n = 1 << 20;                                          // even: the last two entries carry the mean
            double[] slow = Cancelling(n + 1, 1, 0), plain = Cancelling(n + 1, 1, 0.75);
            Array.Resize(ref slow, n);
            Array.Resize(ref plain, n);
            slow[n - 2] = BitConverter.Int64BitsToDouble(3L * n / 2);       // 1.5 units of 2^-1074 for the mean: a midpoint
            slow[n - 1] = 0;
            plain[n - 1] = 0.5;
            if (Window.CoherentGain(slow) != 2 * double.Epsilon) throw new CheckFailedException("midpoint: " + Window.CoherentGain(slow).ToString("R"));
            CheckFast(() => Window.CoherentGain(slow), () => Window.CoherentGain(plain), 1.85, 0.5, "midpoint");
        }

        // Alternating ±(0.5 + k/16) that sum to exactly 0, times scale, with the last entry replaced by tail.
        private static double[] Cancelling(int n, double scale, double tail)
        {
            var w = new double[n];
            for (int i = 0; i + 1 < n; i += 2)
            {
                double a = (0.5 + ((i / 2) % 7) * 0.0625) * scale;
                w[i] = a;
                w[i + 1] = -a;
            }
            w[n - 1] = tail;
            return w;
        }
    }
}
