using System;
using System.Diagnostics;
using System.Numerics;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 367 (Signal analysis, twenty-ninth pass). Each test failed before its fix. The timing
    // test times the slow and the plain input in turns, so a burst of load slows both.
    public sealed class SignalReview367Tests
    {
        // The best of five runs of each, in turns, after three of each to warm up: (slow, plain) in ms.
        private static (double, double) TimePair(Action slow, Action plain)
        {
            for (int i = 0; i < 3; i++) { slow(); plain(); }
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

        private static double[] Fill(int n, double v)
        {
            var x = new double[n];
            for (int i = 0; i < n; i++) x[i] = v;
            return x;
        }

        private static void CheckPeak(double[] reference, double[] delayed, int lag, string what)
        {
            var (gotLag, gotValue) = TimeDelayEstimate.CrossCorrelationPeak(reference, delayed);
            double want = Nearest(ExactCorrelation(reference, delayed, lag));
            if (gotLag != lag || BitConverter.DoubleToInt64Bits(gotValue) != BitConverter.DoubleToInt64Bits(want))
                throw new CheckFailedException(what + ": (" + gotLag + ", " + gotValue.ToString("R") + ") for (" + lag + ", " + want.ToString("R") + ")");
        }

        // ---------- TimeDelayEstimate.CrossCorrelationPeak: many near-ties ----------

        // Past a budget of near-ties the one nearest zero was taken: a quiet bump far from lag 0 was lost when the FFT's
        // tolerance, from the whole signals' norms, held every lag. ones(1000) against ones(100000) whose last 1000 samples
        // are 1 + 2^-40 gave (0, 1000); a loud negative stretch elsewhere widened the tolerance so a 1% bump was lost too.
        public void Peak_QuietBumpAmongManyNearTies_IsFound()
        {
            var reference = Fill(1000, 1);
            var delayed = Fill(100000, 1);
            for (int i = 99000; i < 100000; i++) delayed[i] = 1 + Math.Pow(2, -40);
            CheckPeak(reference, delayed, 99000, "bump at the end");
            delayed = Fill(100000, 1);
            for (int i = 50000; i < 51000; i++) delayed[i] = -1e9;
            for (int i = 80000; i < 81000; i++) delayed[i] = 1.01;
            CheckPeak(reference, delayed, 80000, "bump beside a loud stretch");
            delayed = Fill(4000, 1);
            delayed[3000] = 1 + Math.Pow(2, -30);
            CheckPeak(Fill(2000, 1), delayed, 1001, "one sample above");
        }

        // Exact ties past the exact comparison's budget stood as the direct sums' rounding picked them: 100 values repeated
        // 100 times against 100 ones (every full overlap ties) gave lag 5, not 0.
        public void Peak_ManyExactTies_GoToNearestZero()
        {
            var rng = new Random(3671);
            var period = new double[100];
            for (int i = 0; i < period.Length; i++) period[i] = 0.5 + rng.NextDouble();
            foreach (int repeats in new[] { 60, 100 })
            {
                var delayed = new double[100 * repeats];
                for (int i = 0; i < delayed.Length; i++) delayed[i] = period[i % 100];
                CheckPeak(Fill(100, 1), delayed, 0, repeats + " repeats");
            }
        }

        // Against brute force on inputs full of ties and near-ties: small integers, a period, one sample an ulp or 2^-30
        // off, scaled by a power of two.
        public void Peak_TieProneInputs_MatchExact()
        {
            var rng = new Random(3672);
            for (int trial = 0; trial < 600; trial++)
            {
                int n = 1 + rng.Next(40), len = 1 + rng.Next(400), period = 1 + rng.Next(8);
                var reference = new double[n];
                var delayed = new double[len];
                for (int i = 0; i < n; i++) reference[i] = rng.Next(3) == 0 ? rng.Next(-2, 3) : 1;
                var pattern = new double[period];
                for (int i = 0; i < period; i++) pattern[i] = rng.Next(4) == 0 ? rng.Next(-2, 3) : 0.5 + rng.NextDouble();
                for (int i = 0; i < len; i++) delayed[i] = pattern[i % period];
                int nudges = rng.Next(3);
                for (int j = 0; j < nudges; j++)
                {
                    int at = rng.Next(len);
                    delayed[at] = rng.Next(2) == 0 ? delayed[at] + Math.Pow(2, -30) : BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(delayed[at]) + 1);
                }
                double scale = Math.Pow(2, rng.Next(-600, 600));
                for (int i = 0; i < len; i++) delayed[i] *= scale;
                var (lag, _) = Peak(reference, delayed);
                CheckPeak(reference, delayed, lag, "trial " + trial);
            }
        }

        // Past the budget the near-ties highest in the FFT were summed: exact ties at more lags than it holds went by the
        // FFT's rounding (ones(20000) against ones(40000) took a lag other than 0). Taken nearest zero first instead, a bump
        // of 2^-40 over the second half was lost; and a slip in the grid check (the highest bit's place counted from the
        // exponent) took its sums as exact.
        public void Peak_TiesAndBumpsPastTheBudget_AreFound()
        {
            CheckPeak(Fill(20000, 1), Fill(40000, 1), 0, "exact ties");
            var delayed = Fill(40000, 1);
            for (int i = 20000; i < 40000; i++) delayed[i] = 1 + Math.Pow(2, -40);
            CheckPeak(Fill(20000, 1), delayed, 20000, "bump over the second half");
        }

        // Integers of up to 27 bits, some on the grid where every sum is exact and some just off it, against brute force.
        public void Peak_IntegersNearTheGridLimit_MatchExact()
        {
            var rng = new Random(3673);
            for (int trial = 0; trial < 400; trial++)
            {
                int n = 1 + rng.Next(64), len = 1 + rng.Next(200), bitsA = 1 + rng.Next(27), bitsB = 1 + rng.Next(27), period = 1 + rng.Next(5);
                var reference = new double[n];
                for (int i = 0; i < n; i++) reference[i] = rng.Next(1 << bitsA) - (1 << (bitsA - 1));
                var pattern = new double[period];
                for (int i = 0; i < period; i++) pattern[i] = rng.Next(1 << bitsB) - (1 << (bitsB - 1));
                var delayed = new double[len];
                for (int i = 0; i < len; i++) delayed[i] = pattern[i % period];
                if (rng.Next(2) == 0) delayed[rng.Next(len)] += 1;
                double scale = Math.Pow(2, rng.Next(-30, 30));
                for (int i = 0; i < n; i++) reference[i] *= scale;
                var (lag, _) = Peak(reference, delayed);
                CheckPeak(reference, delayed, lag, "trial " + trial);
            }
        }

        // Large integers just past the grid where every sum is exact (sums to 2^56), on it (2^53) and far past it, against
        // brute force: a constant reference with one 1 against a period with one sample 1 up. The lags of a period that
        // cover that sample tie exactly with their products in different orders, which plain sums round apart.
        public void Peak_IntegersPastTheGrid_MatchExact()
        {
            var rng = new Random(3675);
            for (int trial = 0; trial < 300; trial++)
            {
                int bitsB = 23 + rng.Next(6), period = 1 + rng.Next(4);
                double level = (1 << 23) + rng.Next(1 << 23);
                var reference = new double[64];
                for (int i = 0; i < 64; i++) reference[i] = level;
                reference[rng.Next(64)] = 1;
                var pattern = new double[period];
                for (int i = 0; i < period; i++) pattern[i] = (1 << (bitsB - 1)) + rng.Next(1 << (bitsB - 1));
                var delayed = new double[192];
                for (int i = 0; i < delayed.Length; i++) delayed[i] = pattern[i % period];
                delayed[64 + rng.Next(64)] += 1;
                var (lag, _) = Peak(reference, delayed);
                CheckPeak(reference, delayed, lag, "trial " + trial + ", " + bitsB + " bits");
            }
        }

        // General values, whose products round, against brute force: a period with a sample an ulp or two off.
        public void Peak_GeneralValues_MatchExact()
        {
            var rng = new Random(3676);
            for (int trial = 0; trial < 400; trial++)
            {
                int n = 1 + rng.Next(40), len = 1 + rng.Next(300), period = 1 + rng.Next(6);
                var reference = new double[n];
                for (int i = 0; i < n; i++) reference[i] = (rng.Next(4) == 0 ? -1 : 1) * (0.5 + rng.NextDouble());
                var pattern = new double[period];
                for (int i = 0; i < period; i++) pattern[i] = (rng.Next(4) == 0 ? -1 : 1) * (0.5 + rng.NextDouble());
                var delayed = new double[len];
                for (int i = 0; i < len; i++) delayed[i] = pattern[i % period];
                for (int j = rng.Next(3); j > 0; j--)
                {
                    int at = rng.Next(len);
                    delayed[at] = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(delayed[at]) + rng.Next(1, 3));
                }
                var (lag, _) = Peak(reference, delayed);
                CheckPeak(reference, delayed, lag, "trial " + trial);
            }
        }

        // Exact ties at every lag were summed twice, plainly and then compensated: ones(20000) against ones(40000) took
        // about 30 times as long as noise. Their plain sums are exact, which one pass over the samples shows.
        public void Peak_ConstantSignals_AreFast()
        {
            var rng = new Random(3674);
            var a = new double[20000];
            var b = new double[40000];
            for (int i = 0; i < a.Length; i++) a[i] = rng.NextDouble();
            for (int i = 0; i < b.Length; i++) b[i] = rng.NextDouble();
            var ones = Fill(20000, 1);
            var longOnes = Fill(40000, 1);
            CheckFast(() => TimeDelayEstimate.CrossCorrelationPeak(ones, longOnes), () => TimeDelayEstimate.CrossCorrelationPeak(a, b), 12, 20, "constant signals");
        }

        // Exact ties off the grid (one sample of 2^-60) whose compensated sums are exact need no exact comparison: 100
        // ones against 100000 took about 9 times as long as noise when compared exactly, and about 3 times without.
        public void Peak_ExactCompensatedTies_AreFast()
        {
            var rng = new Random(3677);
            var a = new double[100];
            var b = new double[100000];
            for (int i = 0; i < a.Length; i++) a[i] = rng.NextDouble();
            for (int i = 0; i < b.Length; i++) b[i] = rng.NextDouble();
            var ones = Fill(100, 1);
            var tied = Fill(100000, 1);
            tied[0] = Math.Pow(2, -60);
            CheckPeak(ones, tied, 1, "tied");
            CheckFast(() => TimeDelayEstimate.CrossCorrelationPeak(ones, tied), () => TimeDelayEstimate.CrossCorrelationPeak(a, b), 5, 10, "exact compensated ties");
        }

        // 64 exactly tied lags of 65536 terms each were compared in BigInteger: ones(65536) against ones(65599) took many
        // times as long as against ones(65536).
        public void Peak_LongExactTies_AreFast()
        {
            var reference = Fill(65536, 1);
            var tied = Fill(65599, 1);
            var plain = Fill(65536, 1);
            CheckPeak(reference, tied, 0, "tied");
            CheckFast(() => TimeDelayEstimate.CrossCorrelationPeak(reference, tied), () => TimeDelayEstimate.CrossCorrelationPeak(reference, plain), 4, 20, "64 tied lags");
        }
    }
}
