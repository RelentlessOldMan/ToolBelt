using System;
using System.Collections.Generic;
using System.Numerics;
using ToolBelt.Visualization;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Visualization
{
    // Regressions from review round 352 (charts, thirty-second pass): each test failed before its fix.
    public sealed class ChartsReview352Tests
    {
        // ---------- BoxPlot: a fence that overflows while the exact fence is finite ----------

        // k·IQR overflowed with a finite exact fence (IQR 1.2e308 at k = 1.5), so the rounded fence was ±∞ and a value
        // past the exact fence was far from it, skipped the exact comparison and was kept inside.
        public void BoxPlot_OverflowingFence_ComparedExactly()
        {
            var a = BoxPlot.Compute(new[] { -1.7835694041100358E+308, 1.7752378587947996E+308, -1.2131478623631361E+308, -7.687698721487994E+307 }, 1.5);
            Check.Equal(1, a.Outliers.Length);
            Check.Equal(1.7752378587947996E+308, a.Outliers[0]);
            Check.Equal(a.Q3, a.UpperWhisker);
            var b = BoxPlot.Compute(new[] { 1.0011281678667542E+308, 1.3014535219639577E+308, -1.7274274963086467E+308, 1.125480219168903E+308,
                1.776728648720672E+308, 2.503147826237454E+307 }, 2.5);
            Check.Equal(1, b.Outliers.Length);
            Check.Equal(-1.7274274963086467E+308, b.Outliers[0]);
            Check.Equal(2.503147826237454E+307, b.LowerWhisker);

            // Huge data, with the extreme values moved onto (and a few ulps either side of) the exact fences.
            var rng = new Random(3521);
            double[] ks = { 0, 0.5, 1, 1.5, 2, 2.5, 3 };
            for (int trial = 0; trial < 20000; trial++)
            {
                int n = rng.Next(6, 14);
                var data = new double[n];
                for (int i = 0; i < n; i++) data[i] = (rng.NextDouble() * 2 - 1) * double.MaxValue * (rng.Next(3) == 0 ? rng.NextDouble() : 1);
                Array.Sort(data);
                double k = rng.Next(3) == 0 ? rng.NextDouble() * 4 : ks[rng.Next(ks.Length)];
                (BigInteger lowX, BigInteger highX) = Fences(data, k);
                // The R-7 quartiles here never use the ends, so moving them (while they stay the ends) keeps the fences.
                double hi = Step(Approx(highX), rng.Next(7) - 3), lo = Step(Approx(lowX), rng.Next(7) - 3);
                if (!double.IsInfinity(hi) && hi >= data[n - 2]) data[n - 1] = hi;
                if (!double.IsInfinity(lo) && lo <= data[1]) data[0] = lo;

                var stats = BoxPlot.Compute(data, k);
                var expected = new List<double>();
                double lw = double.PositiveInfinity, uw = double.NegativeInfinity;
                foreach (double v in data)
                {
                    BigInteger vx = Scaled(v) << 1076;
                    if (vx < lowX || vx > highX) expected.Add(v);
                    else { lw = Math.Min(lw, v); uw = Math.Max(uw, v); }
                }
                string what = $"Compute([{string.Join(", ", Array.ConvertAll(data, d => d.ToString("R")))}], {k:R})";
                Check.Equal(expected.Count, stats.Outliers.Length, what);
                for (int i = 0; i < expected.Count; i++) Check.Equal(expected[i], stats.Outliers[i], what);
                Check.Equal(Math.Min(lw, stats.Q1), stats.LowerWhisker, what);
                Check.Equal(Math.Max(uw, stats.Q3), stats.UpperWhisker, what);
            }
        }

        // ---------- AxisTicks.Linear: the loose search started a decade too high at two ticks ----------

        // At maxTicks 2 the loose search started at 10^floor(log10(span)), so a step below the span that already reaches
        // the largest magnitude was never tried: Linear(−0.5, 0.5, 2) gave −1, 0, 1 where ±0.49 gave −0.5, 0, 0.5.
        public void AxisTicks_LinearLoose_TakesTheFirstNiceStepThatFits()
        {
            var t = AxisTicks.Linear(-0.5, 0.5, 2);
            Check.Equal(0.5, t.Step);
            Check.Equal(3, t.Values.Count);
            Check.Equal(-0.5, t.Min);
            Check.Equal(0.5, t.Max);
            Check.Equal(5.0, AxisTicks.Linear(-5, 5, 2).Step);
            Check.Equal(50.0, AxisTicks.Linear(-50, 50, 2).Step);

            // Decimal ends, against the 1, 2, 5 walk from far below in decimal arithmetic: the first step whose loose
            // ticks number at most maxTicks, or that reaches the largest magnitude.
            var rng = new Random(3522);
            decimal[] nice = { 1, 2, 5 };
            for (int trial = 0; trial < 20000; trial++)
            {
                int scale = rng.Next(0, 5), maxTicks = rng.Next(2, 6);
                decimal unit = 1m / Pow10(scale);
                decimal a = rng.Next(-1000, 1001) * unit, b = rng.Next(-1000, 1001) * unit;
                if (rng.Next(4) == 0) b = -a;
                if (a == b) continue;
                decimal lo = Math.Min(a, b), hi = Math.Max(a, b), reach = Math.Max(Math.Abs(lo), Math.Abs(hi)), want = 0;
                for (int e = -scale - 4; want == 0; e++)
                    foreach (decimal d in nice)
                    {
                        decimal s = d * (e >= 0 ? Pow10(e) : 1m / Pow10(-e));
                        decimal count = Math.Ceiling(hi / s) - Math.Floor(lo / s) + 1;
                        if (count <= maxTicks || s >= reach) { want = s; break; }
                    }
                var got = AxisTicks.Linear((double)lo, (double)hi, maxTicks);
                Check.Equal((double)want, got.Step, $"Linear({lo}, {hi}, {maxTicks})");
            }
        }

        private static decimal Pow10(int n)
        {
            decimal r = 1;
            for (int i = 0; i < n; i++) r *= 10;
            return r;
        }

        // The exact fences Q1 − k·IQR and Q3 + k·IQR times 2^2150, from R-7 quartiles (whole quarters at p = 25, 75).
        private static (BigInteger Low, BigInteger High) Fences(double[] sorted, double k)
        {
            BigInteger q1 = Quartile(sorted, 1), q3 = Quartile(sorted, 3), kx = Scaled(k), iqr = q3 - q1;
            return ((q1 << 1074) - kx * iqr, (q3 << 1074) + kx * iqr);
        }

        // The R-7 quartile times 2^1076.
        private static BigInteger Quartile(double[] sorted, int quarter)
        {
            int h4 = (sorted.Length - 1) * quarter, lo = h4 / 4, f4 = h4 % 4;
            BigInteger a = Scaled(sorted[lo]);
            return f4 == 0 ? a << 2 : (a << 2) + f4 * (Scaled(sorted[lo + 1]) - a);
        }

        // x·2^1074, exactly.
        private static BigInteger Scaled(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int be = (int)((bits >> 52) & 0x7FF);
            long m = bits & 0xFFFFFFFFFFFFFL;
            if (be == 0) be = 1; else m |= 1L << 52;
            BigInteger r = (BigInteger)m << (be - 1);
            return bits < 0 ? -r : r;
        }

        // X / 2^2150 to within an ulp or so (±∞ past the range).
        private static double Approx(BigInteger x)
        {
            int extra = (int)Math.Ceiling(BigInteger.Log(BigInteger.Abs(x) + 1, 2)) - 60;
            if (extra < 0) extra = 0;
            double r = (double)(x >> extra);
            int e = extra - 2150;
            while (e > 500) { r *= Math.Pow(2, 500); e -= 500; }
            while (e < -500) { r *= Math.Pow(2, -500); e += 500; }
            return r * Math.Pow(2, e);
        }

        // x moved n ulps up (n < 0: down).
        private static double Step(double x, int n)
        {
            for (; n > 0; n--) x = x >= 0 ? BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(x) + 1) : -BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(-x) - 1);
            for (; n < 0; n++) x = -Step(-x, 1);
            return x;
        }
    }
}
