using System;
using System.Globalization;
using System.Numerics;
using ToolBelt.Numerics;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Numerics
{
    // Regressions from review round 342 (numerics core, thirty-sixth pass): each test failed before its fix. The references
    // are worked exactly: a double is right when the exact value lies within its rounding interval (ties to the even one).
    public sealed class NumericsCoreReview342Tests
    {
        // ---------- ExponentialMovingAverage: a step that cancels ----------

        // The step's error terms are summed after rounding, so where v + α(s − v) cancels to far below v the slack passes
        // half an ulp of the result; with no rounding error left in the last sum the near-tie check never looked
        // (α = 0.3, 173.0896033687003 then −403.87574119363404 gave 7.212602133581061E-16, 32 ulps off).
        public void Ema_Cancelling_RoundedOnce()
        {
            Check.Equal(7.212602133581029E-16, Step(0.3, 173.0896033687003, -403.87574119363404));
            Check.Equal(2.1303383606744374E-14, Step(0.9, 1901.3228057424178, -211.25808952693524));
            Check.Equal(1.1102230246247711E-16, Step(0.9999999999999999, 1.0000000000000002, -3.856925710511731E-29));
            var rng = new Random(3421);
            double[] alphas = { 0.3, 0.1, 0.7, 0.9, 0.6, 0.123456789, 0.999, 0.75 };
            for (int t = 0; t < 40000; t++)
            {
                double alpha = t % 3 == 0 ? rng.NextDouble() : alphas[t % alphas.Length];
                if (alpha == 0) continue;
                double v = Signed(rng, (1 + rng.NextDouble()) * Pow2(rng.Next(-60, 60)));
                // s ≈ v(1 − 1/α), so the step lands near 0, nudged by δ in 2^-52 .. 2^-20.
                double delta = Signed(rng, (1 + rng.NextDouble()) * Pow2(-rng.Next(20, 53)));
                double s = v * (1 - 1 / alpha) * (1 + delta);
                if (double.IsInfinity(s)) continue;
                CheckStep(alpha, v, s);
            }
            // A step to exactly 0 stays 0: α = 1/2, 1 then −1.
            Check.Equal(0.0, Step(0.5, 1, -1));
        }

        private static void CheckStep(double alpha, double v, double s)
        {
            double r = Step(alpha, v, s);
            BigInteger V = Quanta(v), S = Quanta(s);
            Check.True(IsNearest(r, (V << 1074) + Quanta(alpha) * (S - V), BigInteger.One << 1074),
                $"α = {R(alpha)}, {R(v)} then {R(s)}: {R(r)}");
        }

        private static double Step(double alpha, double v, double s)
        {
            var ema = new ExponentialMovingAverage(alpha);
            ema.Add(v);
            return ema.Add(s);
        }

        // With no error left in the last sum the near-tie check looks at the nearer midpoint, the one toward 0: below a
        // power of two of either sign the gap is half the one above. The search found no such step reachable at random
        // (none of 2 million cancelling steps summed to a power of two with no error), so the check is pinned directly.
        public void Ema_NearTie_ZeroErrorLooksTowardZero()
        {
            var nearTie = typeof(ExponentialMovingAverage).GetMethod("NearTie",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            bool Near(double x, double e, double slack) => (bool)nearTie.Invoke(null, new object[] { x, e, slack })!;
            double gapBelowOne = Pow2(-53);
            foreach (double x in new[] { 1.0, -1.0, Pow2(-900), -Pow2(-900), Pow2(1000), -Pow2(1000) })
            {
                double gap = Math.Abs(x) * gapBelowOne;
                Check.True(Near(x, 0, gap / 2), "slack reaching the midpoint toward 0 of " + x.ToString("R", CultureInfo.InvariantCulture));
                Check.False(Near(x, 0, gap / 4), "slack short of the midpoint toward 0 of " + x.ToString("R", CultureInfo.InvariantCulture));
            }
            Check.True(Near(0, 0, 1e-300));
            Check.False(Near(0, 0, 0));
        }

        // ---------- RunningStatistics: a subnormal deviation ----------

        // m2 was carried with its rounding error, but Welford's offsets and running mean round too, so a subnormal standard
        // deviation was still an ulp off (2.012295611452307E-308 for 2.0122956114523073E-308).
        public void RunningStatistics_SubnormalDeviation_RoundedOnce()
        {
            CheckStats(-1.383816549267035E-309, 4.052869743504693E-308, -2.893222493636343E-309);
            CheckStats(3.6896315417807204E-308, -1.0306921616843655E-308, -4.498067369342495E-309);
            CheckStats(-1.9960605868268674E-308, -1.9960605868268654E-308, 1.996060586826865E-308);
            Check.Equal(2.0122956114523073E-308, Stats(-1.383816549267035E-309, 4.052869743504693E-308, -2.893222493636343E-309).PopulationStandardDeviation);
            var rng = new Random(3422);
            for (int t = 0; t < 6000; t++)
            {
                var xs = new double[rng.Next(2, 7)];
                int kind = t % 3;
                for (int i = 0; i < xs.Length; i++)
                    xs[i] = kind == 0 ? Signed(rng, (1 + rng.NextDouble()) * Pow2(-rng.Next(1015, 1030)))   // subnormal or nearly
                        : kind == 1 ? Signed(rng, (1 + rng.NextDouble()) * Pow2(-rng.Next(505, 520)))      // variance near 2^-1022
                        : Signed(rng, BitConverter.Int64BitsToDouble(rng.Next() * 4096L + rng.Next(4096)));
                CheckStats(xs);
            }
            Check.True(checkedStats > 16000, $"only {checkedStats} results below 2^-1021 checked");
            // A sample at or above 2^-400 ends the exact sums: the variance is normal, and Clear starts them again.
            var s = Stats(1e-310, 3e-310, 1);
            Check.True(s.PopulationVariance > 0.2, "mixed");
            s.Clear();
            s.Push(-1.383816549267035E-309);
            s.Push(4.052869743504693E-308);
            s.Push(-2.893222493636343E-309);
            Check.Equal(2.0122956114523073E-308, s.PopulationStandardDeviation);
            var t2 = Stats(1e-310, 3e-310, 7e-310);
            t2.Clear();
            t2.Push(-1.383816549267035E-309);
            t2.Push(4.052869743504693E-308);
            t2.Push(-2.893222493636343E-309);
            Check.Equal(2.0122956114523073E-308, t2.PopulationStandardDeviation);
            Check.Equal(0.0, Stats(5e-324, 5e-324, 5e-324).PopulationStandardDeviation);
        }

        private const double Below = 4.450147717014403E-308; // 2^-1021

        private static int checkedStats;

        private static RunningStatistics Stats(params double[] xs)
        {
            var stats = new RunningStatistics();
            foreach (double x in xs) stats.Push(x);
            return stats;
        }

        // Population and sample variance and deviation against Σ(x − mean)² = (n·Σq² − (Σq)²) / n in quanta.
        private static void CheckStats(params double[] xs)
        {
            CheckStats(Stats(xs), xs);
            // The same after Clear on statistics that had a sample above 2^-400.
            var cleared = Stats(1, -3);
            cleared.Clear();
            foreach (double x in xs) cleared.Push(x);
            CheckStats(cleared, xs);
        }

        private static void CheckStats(RunningStatistics stats, double[] xs)
        {
            BigInteger q1 = 0, q2 = 0, n = xs.Length;
            foreach (double x in xs) { BigInteger q = Quanta(x); q1 += q; q2 += q * q; }
            BigInteger m = n * q2 - q1 * q1;   // n·Σ(x − mean)², in quanta²
            string at = string.Join(", ", Array.ConvertAll(xs, R));
            double pv = stats.PopulationVariance, sv = stats.SampleVariance;
            double pd = stats.PopulationStandardDeviation, sd = stats.SampleStandardDeviation;
            // Rounded once is promised below the normal range (and kept to 2^-1021); above it only Welford's accuracy.
            if (pv < Below) Check.True(IsNearest(pv, m, (n * n) << 1074), $"population variance of {at}: {R(pv)}");
            if (sv < Below) Check.True(IsNearest(sv, m, (n * (n - 1)) << 1074), $"sample variance of {at}: {R(sv)}");
            if (pd < Below) Check.True(IsNearestRoot(pd, m, n * n), $"population deviation of {at}: {R(pd)}");
            if (sd < Below) Check.True(IsNearestRoot(sd, m, n * (n - 1)), $"sample deviation of {at}: {R(sd)}");
            checkedStats += (pv < Below ? 1 : 0) + (sv < Below ? 1 : 0) + (pd < Below ? 1 : 0) + (sd < Below ? 1 : 0);
        }

        // ---------- LookupTable: linear extrapolation out to ±∞ ----------

        // An end that rises by an odd subnormal was halved to 0 on the way out to ±∞: {0, −ε} gave 0·∞ = NaN at ±∞.
        public void LookupTable_ExtrapolatesSubnormalRiseToInfinity()
        {
            var down = new LookupTable(new[] { 0.0, 1.0 }, new[] { 0.0, -double.Epsilon }, Extrapolation.Linear);
            Check.Equal(double.PositiveInfinity, down.Interpolate(double.NegativeInfinity));
            Check.Equal(double.NegativeInfinity, down.Interpolate(double.PositiveInfinity));
            Check.Equal(-4.9406564584124655E-16, down.Interpolate(1e308));
            var up = new LookupTable(new[] { 0.0, 1.0, 2.0, 3.0, 4.0 }, new[] { 0.0, -double.Epsilon, 0.0, -7.1E-273, 0.0 }, Extrapolation.Linear);
            Check.Equal(double.PositiveInfinity, up.Interpolate(double.NegativeInfinity));
            Check.Equal(double.PositiveInfinity, up.Interpolate(double.PositiveInfinity));
            var three = new LookupTable(new[] { -1.0, 5.0 }, new[] { 3 * double.Epsilon, 0.0 }, Extrapolation.Linear);
            Check.Equal(double.PositiveInfinity, three.Interpolate(double.NegativeInfinity));
            Check.Equal(double.NegativeInfinity, three.Interpolate(double.PositiveInfinity));
            // Over spans that overflow, the halves are still used for finite x.
            var wide = new LookupTable(new[] { -1e308, 1e308 }, new[] { -1e308, 1e308 }, Extrapolation.Linear);
            Check.Equal(double.PositiveInfinity, wide.Interpolate(double.PositiveInfinity));
            Check.Equal(0.0, wide.Interpolate(0));
            var rng = new Random(3423);
            for (int t = 0; t < 2000; t++)
            {
                double y0 = Signed(rng, BitConverter.Int64BitsToDouble(rng.Next(0, 64)));
                double y1 = Signed(rng, BitConverter.Int64BitsToDouble(rng.Next(0, 64)));
                if (y0 == y1) continue;
                var table = new LookupTable(new[] { 0.0, 1.0 }, new[] { y0, y1 }, Extrapolation.Linear);
                double rising = y1 > y0 ? double.PositiveInfinity : double.NegativeInfinity;
                Check.Equal(rising, table.Interpolate(double.PositiveInfinity), $"{R(y0)}, {R(y1)} at +∞");
                Check.Equal(-rising, table.Interpolate(double.NegativeInfinity), $"{R(y0)}, {R(y1)} at −∞");
            }
        }

        // ---------- exception messages: invariant numbers ----------

        // Messages built with interpolated doubles took the current culture: under de-DE a weight of −1.5 read "(-1,5)".
        public void Messages_FormatNumbersInvariantly()
        {
            var saved = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("de-DE");
                CheckMessage(() => WeightedAverage.Compute(new[] { 1.0 }, new[] { -1.5 }), "-1.5");
                CheckMessage(() => new Random(1).WeightedChoice(new[] { "a" }, new[] { -1.5 }), "-1.5");
                CheckMessage(() => new Histogram(1.25e20, 1.25e20 + 262144, 64), "1.25E+20");
                CheckMessage(() => Differentiation.Sample(new[] { 1.5, 1.5, 2.0 }, new[] { 1.0, 2.0, 3.0 }), "1.5");
                CheckMessage(() => Differentiation.Derivative(x => x, 1.5, 1e-20), "1.5");
                CheckMessage(() => Differentiation.RichardsonDerivative(x => x, 1.5, 1e-20), "1.5");
            }
            finally { CultureInfo.CurrentCulture = saved; }
        }

        private static void CheckMessage(Action act, string expected)
        {
            try { act(); }
            catch (ArgumentException e)
            {
                Check.True(e.Message.Contains(expected) && !e.Message.Contains(expected.Replace('.', ',')), e.Message);
                return;
            }
            Check.True(false, "no exception for " + expected);
        }

        // ---------- exact references ----------

        private static string R(double v) => v.ToString("R", CultureInfo.InvariantCulture);

        private static double Signed(Random rng, double x) => rng.Next(2) == 0 ? x : -x;

        private static double Pow2(int e) => e >= -1022
            ? BitConverter.Int64BitsToDouble((long)(e + 1023) << 52)
            : BitConverter.Int64BitsToDouble(1L << (e + 1074));

        // x·2^1074, an integer for every finite double.
        private static BigInteger Quanta(double x)
        {
            long b = BitConverter.DoubleToInt64Bits(x);
            int e = (int)((b >> 52) & 0x7FF);
            long m = b & 0xFFFFFFFFFFFFFL;
            BigInteger q = e == 0 ? m : (BigInteger)(m | (1L << 52)) << (e - 1);
            return b < 0 ? -q : q;
        }

        private static double Up(double v) => v == 0 ? double.Epsilon
            : BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(v) + (v > 0 ? 1 : -1));

        private static double Down(double v) => -Up(-v);

        // Whether v is the double nearest num/den·2^-1074 (den > 0), ties to the even one.
        private static bool IsNearest(double v, BigInteger num, BigInteger den)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return false;
            BigInteger q = Quanta(v), twice = 2 * num;
            BigInteger below = (Quanta(Down(v)) + q) * den, above = (q + Quanta(Up(v))) * den;
            bool even = (BitConverter.DoubleToInt64Bits(v) & 1) == 0;
            return (twice > below || (twice == below && even)) && (twice < above || (twice == above && even));
        }

        // Whether v (≥ 0) is the double nearest √(num/den)·2^-1074, ties to the even one.
        private static bool IsNearestRoot(double v, BigInteger num, BigInteger den)
        {
            if (double.IsNaN(v) || double.IsInfinity(v) || v < 0) return false;
            if (v == 0) return 4 * num <= den;   // √(num/den) at most half a quantum (a tie goes to 0, which is even)
            BigInteger q = Quanta(v), below = Quanta(Down(v)) + q, above = q + Quanta(Up(v));
            BigInteger four = 4 * num, lo = below * below * den, hi = above * above * den;
            bool even = (BitConverter.DoubleToInt64Bits(v) & 1) == 0;
            return (four > lo || (four == lo && even)) && (four < hi || (four == hi && even));
        }
    }
}
