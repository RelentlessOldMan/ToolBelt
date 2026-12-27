using System;
using System.Diagnostics;
using System.Numerics;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 390 (Signal analysis, fifty-second pass). Each test failed before its fix, or guards a new
    // path against an exact reference. Timing tests time the slow and the plain input in turns, so a burst of load slows
    // both.
    public sealed class SignalReview390Tests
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

        // sum_l delayed[l + k]·reference[l] exactly, in units of 2^-2148.
        private static BigInteger ExactCorrelation(double[] reference, double[] delayed, int k)
        {
            BigInteger sum = BigInteger.Zero;
            for (int l = Math.Max(0, -k); l < Math.Min(reference.Length, delayed.Length - k); l++)
            {
                var (ma, ea) = Decompose(reference[l]);
                var (mb, eb) = Decompose(delayed[l + k]);
                if (ma != 0 && mb != 0) sum += new BigInteger(ma) * mb << (ea + eb + 2148);
            }
            return sum;
        }

        // m·2^-2148 rounded once to the nearest double, ties to even.
        private static double Nearest(BigInteger m)
        {
            if (m.IsZero) return 0;
            bool negative = m.Sign < 0;
            if (negative) m = -m;
            int bits = (int)Math.Ceiling(BigInteger.Log(m + 1, 2));
            while (BigInteger.One << bits <= m) bits++;
            while (bits > 0 && BigInteger.One << (bits - 1) > m) bits--;
            int top = bits - 1 - 2148;
            if (top > 1023) return negative ? double.NegativeInfinity : double.PositiveInfinity;
            int ulp = Math.Max(top - 52, -1074), shift = ulp + 2148;
            BigInteger q = m >> shift, rem = m - (q << shift), half = BigInteger.One << (shift - 1);
            if (rem > half || (rem == half && !q.IsEven)) q++;
            double r = (double)q * Math.Pow(2, ulp);
            return negative ? -r : r;
        }

        // The documented answer by brute force: the lag of the largest exact correlation, ties to the lag nearest zero and
        // −k before +k, with its value rounded once.
        private static (int, double) Peak(double[] reference, double[] delayed)
        {
            int best = 0;
            BigInteger bestSum = BigInteger.Zero;
            bool any = false;
            for (int k = -(reference.Length - 1); k <= delayed.Length - 1; k++)
            {
                BigInteger s = ExactCorrelation(reference, delayed, k);
                if (!any || s > bestSum || (s == bestSum && Math.Abs(k) < Math.Abs(best))) { best = k; bestSum = s; any = true; }
            }
            return (best, Nearest(bestSum));
        }

        // A decaying tail (halving each sample, then held at 1e-320) against itself delayed by 7, and the same records with
        // the samples under 2^-900 cut to 0.
        private static (double[] Tail, double[] Delayed, double[] Cut, double[] DelayedCut) Tails(int n)
        {
            var rng = new Random(390);
            var tail = new double[n];
            var cut = new double[n];
            double env = 1;
            for (int i = 0; i < n; i++)
            {
                tail[i] = env * (rng.NextDouble() - 0.5);
                env = Math.Max(env * 0.5, 1e-320);
                cut[i] = Math.Abs(tail[i]) < 1.1830521861667747E-271 ? 0 : tail[i];
            }
            var delayed = new double[n];
            var delayedCut = new double[n];
            for (int i = 7; i < n; i++) { delayed[i] = tail[i - 7]; delayedCut[i] = cut[i - 7]; }
            return (tail, delayed, cut, delayedCut);
        }

        // ---------- TimeDelayEstimate.CrossCorrelationPeak: decaying tails (R374-1 part (3)) ----------

        // The tail ran 2.5 to 4.3 times as long as with it cut to 0: subnormal samples through the FFT's passes, the
        // tolerance's sum of squares, every candidate's direct sum and the grid check, and the exact sum in BigInteger. It
        // now runs 1.1 to 1.45 times as long (the exact sum still takes every nonzero sample).
        public void CrossCorrelationPeak_DecayingTail_IsNotSlow()
        {
            // n = 4000 was 4.3 times as long, n = 16000 2.5 times; the short record's bound leaves room for load
            foreach (var (n, bound) in new[] { (4000, 2.5), (16000, 1.7) })
            {
                var (tail, delayed, cut, delayedCut) = Tails(n);
                if (TimeDelayEstimate.CrossCorrelationPeak(tail, delayed) != TimeDelayEstimate.CrossCorrelationPeak(cut, delayedCut))
                    throw new CheckFailedException("n = " + n + ": the tail moved the peak");
                CheckFast(() => TimeDelayEstimate.CrossCorrelationPeak(tail, delayed), () => TimeDelayEstimate.CrossCorrelationPeak(cut, delayedCut), bound, 0.5, "n = " + n);
            }
        }

        // Each of the four parts moves the whole call by only 1.2 to 1.45 times on these tails, too close to the fix's 1.1 to
        // 1.2 for the test above to tell one apart, so each is held here through its private helper: the FFT's input and
        // the direct sums' samples by value, the sum of squares by time on the tail (30 times as long when it squared the
        // subnormals), and the grid check by time on a record of subnormal integers (multiples of 2^-1074, so on the grid)
        // against the same integers, where it divided each by the scale and multiplied back. On the tail the grid check now
        // stops once the bits span more than 51 places, where it read every sample (13 times as long).
        public void CrossCorrelationPeak_DecayingTail_EachPartSkipsTheTinySamples()
        {
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
            Type type = typeof(TimeDelayEstimate);
            System.Reflection.MethodInfo Find(string name) => type.GetMethod(name, flags) ?? throw new CheckFailedException(name + " not found");
            var pad = Find("Pad");
            var flushed = Find("Flushed");
            var sumSquares = Find("SumSquares");
            var onGrid = Find("OnGrid");
            var (tail, delayed, cut, delayedCut) = Tails(64000);
            double tiny = 0.5 * 2.409919865102884E-181;                     // 2^-600 of the scale, 0.5
            var padded = (double[])pad.Invoke(null, new object[] { tail, 65536, 0.5, true })!;
            var kept = (double[])pad.Invoke(null, new object[] { tail, 65536, 0.5, false })!;
            var thin = (double[])flushed.Invoke(null, new object[] { tail, tiny })!;
            for (int i = 0; i < tail.Length; i++)
            {
                bool small = Math.Abs(tail[i]) < tiny;
                if (padded[i] != (small ? 0 : tail[i] / 0.5)) throw new CheckFailedException("Pad flushed [" + i + "] = " + tail[i] + " to " + padded[i]);
                if (kept[i] != tail[i] / 0.5) throw new CheckFailedException("Pad without flush [" + i + "] = " + tail[i] + " to " + kept[i]);
                if (thin[i] != (small ? 0 : tail[i])) throw new CheckFailedException("Flushed [" + i + "] = " + tail[i] + " to " + thin[i]);
            }
            if (!ReferenceEquals(flushed.Invoke(null, new object[] { cut, 1e-300 }), cut)) throw new CheckFailedException("Flushed copied a record with nothing to flush");
            CheckFast(() => sumSquares.Invoke(null, new object[] { tail, 0.5 }), () => sumSquares.Invoke(null, new object[] { cut, 0.5 }), 3, 0.1, "SumSquares");
            CheckFast(() => onGrid.Invoke(null, new object[] { tail, delayed, 0.5, 0.5 }), () => onGrid.Invoke(null, new object[] { cut, delayedCut, 0.5, 0.5 }), 3, 0.1, "OnGrid on the tail");
            var rng = new Random(3902);
            var units = new double[64000];
            var whole = new double[units.Length];
            for (int i = 0; i < units.Length; i++)
            {
                whole[i] = rng.Next(1, 256);
                units[i] = whole[i] * double.Epsilon;                       // exact: a multiple of 2^-1074
            }
            double unitScale = Math.Pow(2, -1066), wholeScale = 256;   // powers of two at or above the peaks
            if (!(bool)onGrid.Invoke(null, new object[] { units, units, unitScale, unitScale })! || !(bool)onGrid.Invoke(null, new object[] { whole, whole, wholeScale, wholeScale })!)
                throw new CheckFailedException("OnGrid: 8-bit integers are on the grid");
            CheckFast(() => onGrid.Invoke(null, new object[] { units, units, unitScale, unitScale }), () => onGrid.Invoke(null, new object[] { whole, whole, wholeScale, wholeScale }), 1.8, 0.1, "OnGrid on subnormal integers");
        }

        // ---------- TimeDelayEstimate.CrossCorrelationPeak: samples near the new cut-offs, against the exact peak ----------

        // A sample of 2^e·(1 + u), random sign, or 0.
        private static double Sample(Random rng, int e)
        {
            if (rng.Next(8) == 0) return 0;
            double v = Math.Pow(2, Math.Max(e, -1074)) * (e < -1022 ? 1 : 1 + rng.Next(1 << 20) / (double)(1 << 20));
            return rng.Next(2) == 0 ? v : -v;
        }

        // The direct sums now leave out samples under 2^-600 of their signal's peak, the FFT those under 2^-600 of the scale,
        // and the tolerance's sum of squares those under 2^-500; the grid check reads the samples' bits. Against the exact
        // peak by brute force, on records whose small samples sit around those cut-offs (and among subnormals) at peaks
        // from 2^-1000 to 2^1000, raw and scaled, and on ties of small integers that only such a sample breaks.
        public void CrossCorrelationPeak_SamplesNearTheCutOffs_MatchTheExactPeak()
        {
            var rng = new Random(3901);
            int[] peaks = { 0, 3, -20, 460, -460, 520, -520, 1000, -1000 };
            int[] offsets = { -499, -500, -501, -599, -600, -601, -602, -700, -900, -1100 };
            for (int trial = 0; trial < 3000; trial++)
            {
                int p = peaks[rng.Next(peaks.Length)];
                int na = 1 + rng.Next(24), nb = 1 + rng.Next(24);
                var a = new double[na];
                var b = new double[nb];
                if (trial % 3 == 0)
                {
                    // small integers (ties among lags) scaled to the peak, then one sample per signal near a cut-off
                    for (int i = 0; i < na; i++) a[i] = rng.Next(-2, 3) * Math.Pow(2, p);
                    for (int i = 0; i < nb; i++) b[i] = rng.Next(-2, 3) * Math.Pow(2, p);
                    a[rng.Next(na)] = Sample(rng, p + offsets[rng.Next(offsets.Length)]);
                    b[rng.Next(nb)] = Sample(rng, p + offsets[rng.Next(offsets.Length)]);
                }
                else
                {
                    for (int i = 0; i < na; i++) a[i] = Sample(rng, p + (rng.Next(3) == 0 ? -rng.Next(4) : offsets[rng.Next(offsets.Length)] + rng.Next(-3, 4)));
                    for (int i = 0; i < nb; i++) b[i] = Sample(rng, p + (rng.Next(3) == 0 ? -rng.Next(4) : offsets[rng.Next(offsets.Length)] + rng.Next(-3, 4)));
                }
                var (wantLag, wantValue) = Peak(a, b);
                var (gotLag, gotValue) = TimeDelayEstimate.CrossCorrelationPeak(a, b);
                if (gotLag != wantLag || BitConverter.DoubleToInt64Bits(gotValue) != BitConverter.DoubleToInt64Bits(wantValue))
                    throw new CheckFailedException("trial " + trial + " (peak 2^" + p + "): (" + gotLag + ", " + gotValue.ToString("R") + ") for (" + wantLag + ", " + wantValue.ToString("R") + ")");
            }
        }
    }
}
