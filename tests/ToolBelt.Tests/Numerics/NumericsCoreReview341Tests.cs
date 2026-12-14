using System;
using System.Globalization;
using System.Numerics;
using ToolBelt.Numerics;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Numerics
{
    // Regressions from review round 341 (numerics core, thirty-fifth pass): each test failed before its fix. The references
    // are worked exactly: a double is right when the exact value lies within its rounding interval (ties to the even one).
    public sealed class NumericsCoreReview341Tests
    {
        // ---------- ExponentialMovingAverage: results and products just above the normal range ----------

        // Round 340 rounded the step once below 2^-1021, but a product's error is lost below 2^-1074 up to about 2^-968, so
        // results from 2^-1021 to about 2^-1009 were still an ulp off (7.047328874655773E-308 for 7.047328874655772E-308).
        public void Ema_NearUnderflow_RoundedOnce()
        {
            Check.Equal(7.047328874655772E-308, Step(0.12838557880762294, -2.282201358246656E-307, 2.098313944913445E-306));
            Check.Equal(2.6775175963224596E-304, Step(0.48417049901754156, 1.7686597915977625E-304, 3.645803910392512E-304));
            // Higher in the band, where the gap is above 2^-1074 and a lost bit no longer shows as a tie.
            CheckStep(0.4531202616417409, 5.25592125554878E-306, 1.8245316546222382E-306);
            CheckStep(0.5561382558923859, 1.634897776685366E-305, -1.467993889430416E-305);
            CheckStep(0.7034252405648237, 1.588668675824732E-306, 8.110591106751878E-307);
            CheckStep(0.5044197018744516, 2.0243800147389213E-306, -2.922392888684825E-306);
            var rng = new Random(3411);
            for (int t = 0; t < 20000; t++)
            {
                double alpha, v, s;
                switch (t % 5)
                {
                    case 0:     // both near 2^-1022 .. 2^-960, either sign
                        alpha = rng.NextDouble();
                        v = Signed(rng, (1 + rng.NextDouble()) * Pow2(-rng.Next(960, 1023)));
                        s = Signed(rng, (1 + rng.NextDouble()) * Pow2(-rng.Next(960, 1023)));
                        break;
                    case 3:     // both in the band, a few binades apart
                        alpha = rng.NextDouble();
                        v = Signed(rng, (1 + rng.NextDouble()) * Pow2(-rng.Next(968, 1018)));
                        s = Signed(rng, (1 + rng.NextDouble()) * Pow2(-rng.Next(968, 1018)));
                        break;
                    case 1:     // a result in the band from a step across 0
                        alpha = rng.NextDouble();
                        v = -(1 + rng.NextDouble()) * Pow2(-rng.Next(1000, 1020));
                        s = (1 + rng.NextDouble()) * Pow2(-rng.Next(995, 1015));
                        break;
                    case 2:     // a tiny product beside a larger average: the result is normal, the product is not
                        alpha = rng.NextDouble() * Pow2(-rng.Next(0, 60));
                        v = Signed(rng, (1 + rng.NextDouble()) * Pow2(-rng.Next(900, 1000)));
                        s = v + Signed(rng, (1 + rng.NextDouble()) * Pow2(-rng.Next(1000, 1022)));
                        break;
                    default:    // a subnormal α against samples near 2^-40 .. 1
                        alpha = BitConverter.Int64BitsToDouble(rng.Next(1, int.MaxValue));
                        v = Signed(rng, (1 + rng.NextDouble()) * Pow2(-rng.Next(950, 1022)));
                        s = Signed(rng, (1 + rng.NextDouble()) * Pow2(-rng.Next(0, 40)));
                        break;
                }
                if (alpha == 0) continue;
                double r = Step(alpha, v, s);
                BigInteger V = Quanta(v), S = Quanta(s);
                Check.True(IsNearest(r, (V << 1074) + Quanta(alpha) * (S - V), BigInteger.One << 1074),
                    $"α = {R(alpha)}, {R(v)} then {R(s)}: {R(r)}");
            }
        }

        // Ties in the band: v = a ulps and s = a + b ulps (b odd) at 2^-1020, α = 1/2, so the exact step is a midpoint.
        public void Ema_NearUnderflowMidpoint_TiesToEven()
        {
            var rng = new Random(3412);
            for (int t = 0; t < 2000; t++)
            {
                long a = (1L << 53) + rng.Next(0, 1 << 30), b = (rng.Next(0, 1 << 29) * 2L + 1);
                double v = BitConverter.Int64BitsToDouble(a), s = BitConverter.Int64BitsToDouble(a + b);   // same binade
                double r = Step(0.5, v, s);
                Check.True(IsNearest(r, Quanta(v) + Quanta(s), 2), $"{R(v)} then {R(s)}: {R(r)}");
            }
        }

        // At normal scale the step's error terms were summed after rounding, which can tip a sum next to a midpoint the
        // wrong way: α = 1/4, 1 + 2^-52 then −1e-300 gave 0.7500000000000002 for 0.7500000000000001.
        public void Ema_NearMidpoint_RoundedOnce()
        {
            Check.Equal(0.7500000000000001, Step(0.25, 1.0000000000000002, -1e-300));
            Check.Equal(-4.8000866057478335E-301, Step(0.1, -4.800086605735164E-301, -4.800086605861858E-301));
            Check.Equal(1.4042785815364196E-307, Step(0.09090909090909091, 2.1335183124214036E-308, 1.331354608447921E-306));
            CheckStep(0.25, 4.182851712304565E+99, -8.353031416588012E-291);
            CheckStep(0.125, 8.863658010430475E+307, -3.209353849854951E-301);
            // Just below a power of two the gap below is half the one above: 1 − 2^-54 is a midpoint, and a nudge down
            // from it rounds down.
            Check.Equal(1.0, Step(Pow2(-54), 1, 0));
            Check.Equal(0.9999999999999999, Step(Pow2(-54), 1, -1e-300));
            Check.Equal(-0.9999999999999999, Step(Pow2(-54), -1, 1e-300));
            Check.Equal(1.0, Step(Pow2(-54), 1, 1e-300));
            Check.Equal(0.9999999999999999, Step(Pow2(-54), 1, -Pow2(-60)));
            Check.Equal(-0.9999999999999999, Step(Pow2(-54), -1, Pow2(-60)));
            Check.Equal(1.0, Step(Pow2(-54), 1, Pow2(-60)));
            Check.Equal(1.9999999999999998, Step(Pow2(-54), 2, -Pow2(-59)));
            // A short α against an average and a sample far below it: the step is v·(1 − α) and a nudge, often next to a tie.
            var rng = new Random(3413);
            for (int t = 0; t < 20000; t++)
            {
                double alpha = rng.Next(1, 64) * Pow2(-rng.Next(6, 9));
                double v = Signed(rng, (1 + rng.NextDouble()) * Pow2(rng.Next(-1000, 1000)));
                double s = t % 3 == 0
                    ? Signed(rng, Math.Abs(v) * (1 + rng.NextDouble()) * Pow2(-rng.Next(54, 120)))
                    : Signed(rng, (1 + rng.NextDouble()) * Pow2(-rng.Next(60, 1074)));
                CheckStep(alpha, v, s);
            }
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

        // ---------- Integration.Trapezoid: panels of width 0 or height 0 ----------

        // A width-0 panel adds nothing, but (1 + ∞)·0 was NaN; a height-0 panel over an infinite width was 0·∞ = NaN.
        public void Trapezoid_ZeroWidthOrHeightPanel_AddsNothing()
        {
            double inf = double.PositiveInfinity;
            Check.Equal(1.0, Integration.Trapezoid(new double[] { 0, 1, 1 }, new double[] { 1, 1, inf }));
            Check.Equal(0.0, Integration.Trapezoid(new double[] { 0, 0 }, new double[] { inf, inf }));
            Check.Equal(0.0, Integration.Trapezoid(new double[] { 0, 0 }, new double[] { inf, -inf }));
            Check.Equal(0.0, Integration.Trapezoid(new double[] { 0, inf }, new double[] { 0, 0 }));
            Check.Equal(0.0, Integration.Trapezoid(new double[] { -inf, 0 }, new double[] { 0, 0 }));
            Check.Equal(3.0, Integration.Trapezoid(new double[] { -inf, 0, 2 }, new double[] { 0, 0, 3 }));
            Check.Equal(1.5, Integration.Trapezoid(new double[] { 0, 1, 1, 1 }, new double[] { 1, 2, -inf, 7 }));
            // NaN still propagates, a panel with height over an infinite width is still infinite, and ±1 over it is NaN.
            Check.True(double.IsNaN(Integration.Trapezoid(new double[] { 0, 1, 1 }, new double[] { 1, 1, double.NaN })), "NaN y");
            Check.True(double.IsNaN(Integration.Trapezoid(new double[] { 0, 0, 1 }, new double[] { double.NaN, 1, 1 })), "NaN first");
            Check.Equal(inf, Integration.Trapezoid(new double[] { 0, inf }, new double[] { 0, 1 }));
            Check.True(double.IsNaN(Integration.Trapezoid(new double[] { -inf, inf }, new double[] { 1, -1 })), "1, -1 over all");
            var ex = Check.Throws<ArgumentException>(() => Integration.Trapezoid(new double[] { 0, 1, 1, 0 }, new double[] { 0, 0, 0, 0 }));
            Check.Equal("x", ex.ParamName);
        }

        // ---------- WeightedAverage.Compute: a mean next to a midpoint ----------

        // The mean's error terms were summed after rounding, so a mean next to a midpoint could round the wrong way (96 in
        // 100,000 random pairs of a small and a large value): {-88.41, -1.8972347602539596E+183} weighted {1, 9}.
        public void WeightedAverage_NearMidpoint_RoundedOnce()
        {
            Check.Equal(-1.7075112842285638E+183, WeightedAverage.Compute(new[] { -88.41, -1.8972347602539596E+183 }, new[] { 1.0, 9 }));
            Check.Equal(-3.5506573464026015E+307, WeightedAverage.Compute(new[] { -440.87, -4.2607888156831215E+307 }, new[] { 1.0, 5 }));
            Check.Equal(3.020924760039942E+138,
                WeightedAverage.Compute(new[] { 4.027899680053255E+138, 1.088682592920636E+74, -7.9492213671485E-309 }, new[] { 6.0, 1, 1 }));
            // Just below a power of two: {1, 1 − 2^-53} alone is the midpoint 1 − 2^-54; a little more weight on the lower
            // value puts the mean below it.
            Check.Equal(1.0, WeightedAverage.Compute(new[] { 1.0, 0.9999999999999999 }, new[] { 1.0, 1 }));
            CheckMean(new[] { 1.0, 0.9999999999999999, 0.9999999999999999 }, new[] { 1.0, 1, Pow2(-80) });
            CheckMean(new[] { -1.0, -0.9999999999999999, -0.9999999999999999 }, new[] { 1.0, 1, Pow2(-80) });
            CheckMean(new[] { 1.0, 0.9999999999999999, -1e-300 }, new[] { 1.0, 1, Pow2(-80) });
            CheckMean(new[] { 8.0, 7.999999999999999, 7.999999999999999 }, new[] { 3.0, 3, Pow2(-70) });
            var rng = new Random(3414);
            for (int t = 0; t < 20000; t++)
            {
                int n = 2 + rng.Next(3);
                var values = new double[n];
                var weights = new double[n];
                for (int i = 0; i < n; i++)
                {
                    values[i] = Signed(rng, (1 + rng.NextDouble()) * Pow2(rng.Next(-300, 1000) - (i == 0 ? 0 : rng.Next(0, 700))));
                    weights[i] = t % 2 == 0 ? rng.Next(1, 16) : rng.NextDouble() + 0.01;
                }
                CheckMean(values, weights);
            }
        }

        private static void CheckMean(double[] values, double[] weights)
        {
            double r = WeightedAverage.Compute(values, weights);
            BigInteger num = 0, den = 0;
            for (int i = 0; i < values.Length; i++) { num += Quanta(values[i]) * Quanta(weights[i]); den += Quanta(weights[i]); }
            Check.True(IsNearest(r, num, den),
                $"[{string.Join(", ", Array.ConvertAll(values, R))}] weighted [{string.Join(", ", Array.ConvertAll(weights, R))}]: {R(r)}");
        }

        // ---------- RunningStatistics: a subnormal deviation or variance from a rounded m2 ----------

        // m2 was rounded and then worked exactly, so it rounded twice: the population deviation of {-1.206121E-317,
        // -9.6671786530255E-311} is half an odd number of quanta, a tie, and came out on the odd side.
        public void RunningStatistics_SubnormalFromExactM2()
        {
            Check.Equal(4.8335887234525E-311, Pair(-1.206121E-317, -9.6671786530255E-311).PopulationStandardDeviation);
            var rng = new Random(3415);
            for (int t = 0; t < 4000; t++)
            {
                // Two subnormals: the deviation is |a − b| / 2 exactly.
                double a = Signed(rng, BitConverter.Int64BitsToDouble(rng.Next() * 2048L + rng.Next(2048)));
                double b = Signed(rng, BitConverter.Int64BitsToDouble(rng.Next() * 2048L + rng.Next(2048)));
                double sd = Pair(a, b).PopulationStandardDeviation;
                Check.True(IsNearest(sd, BigInteger.Abs(Quanta(a) - Quanta(b)), 2), $"σ of {R(a)}, {R(b)}: {R(sd)}");
                // Two in one binade near 2^-520: the variance (a − b)² / 4 is subnormal.
                long bits = BitConverter.DoubleToInt64Bits(Pow2(-rng.Next(515, 540)));
                double c = BitConverter.Int64BitsToDouble(bits + rng.Next() * 2048L + rng.Next(2048));
                double d = BitConverter.Int64BitsToDouble(bits + rng.Next() * 2048L + rng.Next(2048));
                double variance = Pair(c, d).PopulationVariance;
                BigInteger diff = Quanta(c) - Quanta(d);
                Check.True(IsNearest(variance, diff * diff, BigInteger.One << 1076), $"variance of {R(c)}, {R(d)}: {R(variance)}");
                // Three, 0, 2a and a + 3c, whose running means a and a + c are exact: m2 = 2a² + 6c², two rounded squares
                // added, either the larger first or the smaller.
                long ia = rng.Next(1, 1 << 30) * 4096L + rng.Next(4096), ic = (rng.Next(1, 1 << 30) * 4096L + rng.Next(4096)) >> (t % 2 == 0 ? 0 : rng.Next(0, 30));
                if (rng.Next(2) == 0) ic = -ic;
                double unit = Pow2(-rng.Next(554, 558));   // a variance just below 2^-1022, where m2's error can reach a quantum
                double x2 = 2 * ia * unit, x3 = (ia + 3 * ic) * unit;
                var three = new RunningStatistics();
                three.Push(0);
                three.Push(x2);
                three.Push(x3);
                BigInteger qa = Quanta(ia * unit), qc = Quanta(ic * unit);
                double v3 = three.PopulationVariance;
                Check.True(IsNearest(v3, 2 * qa * qa + 6 * qc * qc, (BigInteger)3 << 1074), $"variance of 0, {R(x2)}, {R(x3)}: {R(v3)}");
            }
        }

        private static RunningStatistics Pair(double a, double b)
        {
            var stats = new RunningStatistics();
            stats.Push(a);
            stats.Push(b);
            return stats;
        }

        // ---------- MovingAverage: a window of −0 ----------

        // The partials of −0 added and taken out cancelled to +0: a window of 2 fed −0 three times averaged to +0.
        public void MovingAverage_AllNegativeZeroWindow_IsNegativeZero()
        {
            var ma = new MovingAverage(2);
            for (int i = 0; i < 5; i++) Check.True(IsNegativeZero(ma.Add(-0.0)), $"step {i}");
            var ma3 = new MovingAverage(3);
            ma3.Add(1);
            Check.Equal(0.5, ma3.Add(-0.0));
            Check.Equal(1.0 / 3, ma3.Add(-0.0));
            Check.True(IsNegativeZero(ma3.Add(-0.0)), "1 dropped");
            Check.True(IsNegativeZero(ma3.Average), "average");
            // One +0 in the window makes it +0, as the plain sum does; NaN still wins.
            Check.True(IsPositiveZero(ma3.Add(0.0)), "+0 joined");
            Check.True(double.IsNaN(ma3.Add(double.NaN)), "NaN");
            var ma1 = new MovingAverage(1);
            Check.True(IsNegativeZero(ma1.Add(-0.0)), "one");
            Check.True(IsPositiveZero(ma1.Add(0.0)), "one +0");
        }

        private static bool IsNegativeZero(double x) => x == 0 && BitConverter.DoubleToInt64Bits(x) < 0;

        private static bool IsPositiveZero(double x) => x == 0 && BitConverter.DoubleToInt64Bits(x) == 0;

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
    }
}
