using System;
using System.Numerics;
using ToolBelt.Numerics;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Numerics
{
    /// <summary>
    /// Review round 233 (Numerics core, fifteenth pass): RunningStatistics' variance losing a spread below its running
    /// mean's rounding, a cubic with one real root given three, and RunningStatistics' −0.
    /// </summary>
    public sealed class NumericsCoreReview233Tests
    {
        private static bool IsNegativeZero(double x) => x == 0 && BitConverter.DoubleToInt64Bits(x) < 0;

        // x = m·2^e exactly.
        private static void Decompose(double x, out BigInteger m, out int e)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int be = (int)((bits >> 52) & 0x7FF);
            long f = bits & 0xFFFFFFFFFFFFFL;
            if (be == 0) be = 1; else f |= 1L << 52;
            m = bits < 0 ? -f : f;
            e = be - 1075;
        }

        // The population variance (n Σx² − (Σx)²) / n², exact and then rounded (to well within 1e-15), for moderate data.
        private static double ExactPopulationVariance(double[] xs)
        {
            var m = new BigInteger[xs.Length];
            var e = new int[xs.Length];
            int min = int.MaxValue;
            for (int i = 0; i < xs.Length; i++)
            {
                Decompose(xs[i], out m[i], out e[i]);
                if (!m[i].IsZero) min = Math.Min(min, e[i]);
            }
            if (min == int.MaxValue) return 0;
            BigInteger s1 = 0, s2 = 0;
            for (int i = 0; i < xs.Length; i++)
            {
                BigInteger x = m[i] << (e[i] - min);
                s1 += x;
                s2 += x * x;
            }
            BigInteger n = xs.Length, num = n * s2 - s1 * s1, den = n * n;
            if (num.IsZero) return 0;
            int k = 0;
            while ((num << k) / den < (BigInteger.One << 64)) k += 16;
            return (double)((num << k) / den) * Math.Pow(2, 2 * min - k);
        }

        // Welford stepped on the samples themselves: a spread below the running mean's rounding error was lost or doubled.
        public void RunningStatistics_ClusteredSamples_KeepTheirSpread()
        {
            double up = 1 + Math.Pow(2, -52), exact = Math.Pow(2, -106);
            foreach (double[] order in new[] { new[] { up, 1.0 }, new[] { 1.0, up } })
            {
                var s = new RunningStatistics();
                s.PushRange(order);
                Check.Equal(exact, s.PopulationVariance);            // 0 one way, 2^-105 the other
                Check.Equal(2 * exact, s.SampleVariance);
            }
            var big = new RunningStatistics();
            big.PushRange(new[] { 1e16, 1e16 + 2, 1e16 + 4 });
            Check.True(Math.Abs(big.PopulationVariance - 8.0 / 3) <= 1e-15 * 8 / 3, $"population {big.PopulationVariance:R}");   // was 4
            Check.Equal(4.0, big.SampleVariance);                                                                                 // was 6

            var rng = new Random(2331);
            double worst = 0;
            for (int t = 0; t < 3000; t++)
            {
                int n = 2 + rng.Next(30);
                double c = Math.Pow(10, rng.Next(-5, 11)) * (1 + rng.NextDouble()), spread = Math.Pow(2, -rng.Next(20, 61));
                var xs = new double[n];
                for (int i = 0; i < n; i++) xs[i] = c * (1 + spread * (rng.NextDouble() - 0.5));
                var s = new RunningStatistics();
                s.PushRange(xs);
                double want = ExactPopulationVariance(xs), got = s.PopulationVariance;
                double err = want == 0 ? Math.Abs(got) : Math.Abs(got - want) / want;
                worst = Math.Max(worst, err);
            }
            Check.True(worst <= 1e-12, $"worst relative error {worst:R}");   // was up to 1e-4
        }

        // Guard: data spanning more than the double range still steps, halved.
        public void RunningStatistics_SamplesSpanningTheRange_StayFinite()
        {
            var s = new RunningStatistics();
            s.PushRange(new[] { -1e308, 1e308, 1e308, -1e308 });
            Check.True(Math.Abs(s.PopulationStandardDeviation / 1e308 - 1) <= 1e-15, $"sd {s.PopulationStandardDeviation:R}");
            var t = new RunningStatistics();
            t.PushRange(new[] { 1e308, 0.0, -1.5e308 });
            double mean = -0.5e308 / 3;
            double want = (Math.Pow(1e308 / 1e300 - mean / 1e300, 2) + Math.Pow(mean / 1e300, 2) + Math.Pow(-1.5e308 / 1e300 - mean / 1e300, 2)) / 3;
            Check.True(Math.Abs(t.PopulationStandardDeviation / 1e300 / Math.Sqrt(want) - 1) <= 1e-14, $"sd {t.PopulationStandardDeviation:R}");
        }

        // The one-real-root branch added every turning point within round-off of 0, so the nearer one, where the cubic is
        // farther from 0 still, came back as a root too: three roots for one.
        public void RealRoots_OneRealRoot_IsNotJoinedByBothTurningPoints()
        {
            double[] r = new Polynomial(-5.37678093673786E+18, 21649636084778, -29057457, 13).RealRoots();
            // The real root, and the farther turning point (the cubic is about 203 there, within round-off of its terms,
            // about 1e19): the double root rounding the coefficients pushed over. The nearer one (about 213) was never one.
            Check.Equal(2, r.Length);   // was 745060.3479896418, 745062.4226497308, 745063.5773502692
            Check.True(Math.Abs(r[0] - 745060.3479896418) <= 1e-9, $"root {r[0]:R}");
            Check.True(Math.Abs(r[1] - 745063.5773502692) <= 1e-9, $"turning point {r[1]:R}");

            var rng = new Random(2332);
            int wrong = 0, tried = 0;
            for (int t = 0; t < 4000; t++)
            {
                double scale = Math.Pow(10, rng.Next(5, 8));
                double r1 = Math.Round(scale * (1 + rng.NextDouble())), r2 = r1 + rng.Next(0, 4), r3 = r1 + rng.Next(0, 4);
                double lead = 1 + rng.Next(20);
                var p = new Polynomial(-lead * r1 * r2 * r3, lead * (r1 * r2 + r1 * r3 + r2 * r3), -lead * (r1 + r2 + r3), lead);
                if (Discriminant(p) >= 0) continue;
                tried++;
                if (p.RealRoots().Length > 2) wrong++;
            }
            Check.True(tried > 100, $"tried {tried}");
            Check.Equal(0, wrong);
        }

        private static int Discriminant(Polynomial p)
        {
            var m = new BigInteger[4];
            var e = new int[4];
            int min = int.MaxValue;
            for (int i = 0; i < 4; i++)
            {
                Decompose(p.Coefficients[i], out m[i], out e[i]);
                if (!m[i].IsZero) min = Math.Min(min, e[i]);
            }
            for (int i = 0; i < 4; i++) m[i] <<= e[i] - min;
            BigInteger a = m[3], b = m[2], c = m[1], d = m[0];
            return (18 * a * b * c * d - 4 * b * b * b * d + b * b * c * c - 4 * a * c * c * c - 27 * a * a * d * d).Sign;
        }

        // Guard: the double root that rounding the coefficients pushed over is still reported.
        public void RealRoots_PushedOverDoubleRoot_IsStillReported()
        {
            var p = new Polynomial(-0.02, 0.41, -2.2, 1);   // (x − 0.1)²(x − 2) in doubles
            double[] r = p.RealRoots();
            Check.Equal(2, r.Length);
            Check.True(Math.Abs(r[0] - 0.1) <= 1e-7 && Math.Abs(r[1] - 2) <= 1e-12, $"{r[0]:R}, {r[1]:R}");
        }

        // −0 alone had the mean +0 and the sum −0; 0 then −0 had the minimum +0, and −0 then 0 the maximum −0.
        public void RunningStatistics_NegativeZero_IsOrderedBelowZero()
        {
            var s = new RunningStatistics();
            s.Push(-0.0);
            Check.True(IsNegativeZero(s.Sum));
            Check.True(IsNegativeZero(s.Mean), "mean of −0");
            foreach (double[] order in new[] { new[] { 0.0, -0.0 }, new[] { -0.0, 0.0 } })
            {
                var t = new RunningStatistics();
                t.PushRange(order);
                Check.True(IsNegativeZero(t.Min), "min");
                Check.True(!IsNegativeZero(t.Max), "max");
                Check.True(!IsNegativeZero(t.Mean), "mean");
            }
        }
    }
}
