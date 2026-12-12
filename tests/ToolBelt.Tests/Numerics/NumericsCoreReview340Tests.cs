using System;
using System.Globalization;
using System.Numerics;
using ToolBelt.Numerics;
using ToolBelt.Tests.Framework;
using VisHistogram = ToolBelt.Visualization.Histogram;

namespace ToolBelt.Tests.Numerics
{
    // Regressions from review round 340 (numerics core, thirty-fourth pass): each test failed before its fix. The references
    // are worked exactly: a double is right when the exact value lies within its rounding interval (ties to the even one).
    public sealed class NumericsCoreReview340Tests
    {
        // ---------- Shortest decimals just above a power of two (Polynomial, Visualization.Histogram) ----------

        // Just above a power of two the gap below is half the one above, so the nearest decimal of n digits can fall short
        // below while the next one up reads back: 6.070840288205404e82 printed as 6.0708402882054033E+82, 17 digits.
        public void Polynomial_ToString_PowerOfTwo_IsShortest()
        {
            var rng = new Random(3401);
            for (int e = -1074; e <= 1023; e++)
            {
                double x = Pow2(e);
                CheckShortest(x, new Polynomial(x).ToString(), $"2^{e}");
                double y = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(x) + rng.Next(1, 1 << 20));
                CheckShortest(y, new Polynomial(y).ToString(), $"2^{e} and a few ulps");
            }
            Check.Equal("6.070840288205404E+82", new Polynomial(6.070840288205404e82).ToString());
        }

        // Bin's interior edges are worked from the bounds' shortest decimals, so the same slip moved an edge: 0 .. 2^275
        // (6.070840288205404e82) in 13 bins put edge 3 at 1.400963143432016e82, not 1.4009631434320162e82.
        public void Histogram_Bin_PowerOfTwoBound_EdgesFromTheShortestDecimal()
        {
            var rng = new Random(3402);
            for (int e = -1074; e <= 1023; e++)
            {
                double hi = Pow2(e);
                double lo = e % 2 == 0 || e < -1060 ? 0 : -hi * (rng.Next(1, 9) / 7.0);
                int bins = rng.Next(2, 40);
                var (edges, _) = VisHistogram.Bin(new[] { lo, hi }, bins, lo, hi);
                var (ln, ld) = DecimalOf(lo);
                var (hn, hd) = DecimalOf(hi);
                for (int i = 1; i < bins; i++)
                {
                    // lo + (hi − lo)·i/bins on the decimals, times 2^1074.
                    BigInteger num = (ln * hd * bins + (hn * ld - ln * hd) * i) << 1074, den = ld * hd * bins;
                    Check.True(IsNearest(edges[i], num, den), $"[{R(lo)}, {R(hi)}] in {bins} bins: edge {i} is {R(edges[i])}");
                }
            }
            var (ed, _) = VisHistogram.Bin(new[] { 0.0 }, 13, 0, 6.070840288205404e82);
            Check.Equal(1.4009631434320162e82, ed[3]);
        }

        // ---------- RunningStatistics: a subnormal variance ----------

        // M2 / n was rounded to 53 bits and then again onto the subnormal grid: −d, 0, d with d = 1.3922289437057274e-154
        // gave the population variance 1.29220095446131e-308, not 2d²/3 = 1.2922009544613104e-308.
        public void RunningStatistics_SubnormalVariance_RoundedOnce()
        {
            var rng = new Random(3403);
            for (int t = 0; t < 4000; t++)
            {
                int k = rng.Next(537, 548);
                long m = rng.Next(1 << 25, 1 << 26);
                double d = m * Pow2(-k);
                var s = new RunningStatistics();
                if (t % 2 == 0) { s.Push(-d); s.Push(0); s.Push(d); }
                else { s.Push(0); s.Push(-d); s.Push(d); }
                // Σ(x − mean)² = 2d² = 2m²·2^-2k; times 2^1074 over the divisor.
                BigInteger m2 = 2 * (BigInteger)m * m;
                Check.True(IsNearest(s.PopulationVariance, m2 << 1074, (BigInteger)3 << (2 * k)), $"population, d = {R(d)}: {R(s.PopulationVariance)}");
                Check.True(IsNearest(s.SampleVariance, m2 << 1074, (BigInteger)2 << (2 * k)), $"sample, d = {R(d)}: {R(s.SampleVariance)}");
            }
            // Ties: the sample variance of 0, d is d²/2 = m²·2^-1075 for d = m·2^-537, halfway between quanta when m is odd.
            for (int t = 0; t < 2000; t++)
            {
                long m = rng.Next(1 << 24, 1 << 26) | 1;
                double d = m * Pow2(-537);
                var s = new RunningStatistics();
                s.Push(0); s.Push(d);
                Check.True(IsNearest(s.SampleVariance, (BigInteger)m * m, 2), $"sample of 0, {R(d)}: {R(s.SampleVariance)}");
            }
            var r = new RunningStatistics();
            r.Push(-1.3922289437057274e-154); r.Push(0); r.Push(1.3922289437057274e-154);
            Check.Equal(1.2922009544613104e-308, r.PopulationVariance);
        }

        // ---------- ExponentialMovingAverage: a subnormal result ----------

        // Below the normal range α·(s − v) lost its rounding error (itself below 2^-1074), so about 3 results in 10 were an
        // ulp off where the same digits at normal scale were exact.
        public void Ema_SubnormalResult_RoundedOnce()
        {
            var rng = new Random(3404);
            for (int t = 0; t < 6000; t++)
            {
                double alpha, v, s;
                if (t % 3 == 2)
                {
                    // A normal average stepping almost all the way to a subnormal sample.
                    alpha = 1 - rng.NextDouble() * Pow2(-30);
                    v = (1 + rng.NextDouble()) * Pow2(-rng.Next(1000, 1020));
                    s = Sub(rng, 1L << 50);
                }
                else
                {
                    alpha = rng.NextDouble();
                    if (alpha == 0) continue;
                    v = Sub(rng, t % 3 == 0 ? 1L << 52 : 1L << 30);
                    s = Sub(rng, t % 3 == 0 ? 1L << 52 : 1L << 30);
                }
                foreach (int up in new[] { 0, 600 })
                {
                    double vs = v * Pow2(up), ss = s * Pow2(up);
                    var ema = new ExponentialMovingAverage(alpha);
                    ema.Add(vs);
                    double r = ema.Add(ss);
                    // v + α(s − v), times 2^1074: V + A(S − V)/2^1074 with A = α·2^1074.
                    BigInteger V = Quanta(vs), S = Quanta(ss);
                    Check.True(IsNearest(r, (V << 1074) + Quanta(alpha) * (S - V), BigInteger.One << 1074),
                        $"α = {R(alpha)}, {R(vs)} then {R(ss)}: {R(r)}");
                }
            }
            // The lowest normal binade, where the gap is still 2^-1074, and a subnormal α against a sample near 1.
            for (int t = 0; t < 4000; t++)
            {
                double alpha, v, s;
                if (t % 2 == 0)
                {
                    alpha = rng.NextDouble();
                    if (alpha == 0) continue;
                    int sign = rng.Next(2) == 0 ? 1 : -1;
                    v = sign * (1 + rng.NextDouble()) * Pow2(-1022);
                    s = sign * (1 + rng.NextDouble()) * Pow2(-1022);
                }
                else
                {
                    alpha = BitConverter.Int64BitsToDouble(rng.Next(1, 1 << 30));
                    v = Sub(rng, 1L << 40);
                    s = (rng.Next(2) == 0 ? 1 : -1) * (0.5 + rng.NextDouble()) * Pow2(-rng.Next(0, 8));
                }
                var ema = new ExponentialMovingAverage(alpha);
                ema.Add(v);
                double r = ema.Add(s);
                BigInteger V = Quanta(v), S = Quanta(s);
                Check.True(IsNearest(r, (V << 1074) + Quanta(alpha) * (S - V), BigInteger.One << 1074),
                    $"α = {R(alpha)}, {R(v)} then {R(s)}: {R(r)}");
            }
        }

        // Ties: halfway between two subnormals an odd number of quanta apart.
        public void Ema_SubnormalMidpoint_TiesToEven()
        {
            var rng = new Random(3405);
            for (int t = 0; t < 2000; t++)
            {
                // v = a quanta, s = a + b quanta with b odd, either sign.
                long a = rng.Next(0, 1 << 30), b = (rng.Next(0, 1 << 29) * 2L + 1) * (rng.Next(2) == 0 ? 1 : -1), c = a + b;
                double v = BitConverter.Int64BitsToDouble(a), s = c >= 0 ? BitConverter.Int64BitsToDouble(c) : -BitConverter.Int64BitsToDouble(-c);
                var ema = new ExponentialMovingAverage(0.5);
                ema.Add(v);
                double r = ema.Add(s);
                BigInteger V = Quanta(v), S = Quanta(s);
                Check.True(IsNearest(r, V + S, 2), $"{R(v)} then {R(s)}: {R(r)}");
            }
        }

        // ---------- MinMaxScaler: a target of one point ----------

        // Every finite value maps onto [5, 5] at 5, but ∞ took t·0 = NaN.
        public void MinMaxScaler_OnePointTarget_TakesInfinityThere()
        {
            Check.Equal(5.0, MinMaxScaler.Scale(double.PositiveInfinity, 0, 1, 5, 5));
            Check.Equal(5.0, MinMaxScaler.Scale(double.NegativeInfinity, 0, 1, 5, 5));
            Check.Equal(-3.0, MinMaxScaler.Scale(double.PositiveInfinity, -1e308, 1e308, -3, -3));
            Check.Equal(5.0, MinMaxScaler.Scale(1e308, 0, 1e-300, 5, 5));
            Check.True(double.IsNaN(MinMaxScaler.Scale(double.NaN, 0, 1, 5, 5)), "NaN stays NaN");
            Check.Equal(double.PositiveInfinity, MinMaxScaler.Scale(double.PositiveInfinity, 0, 1, 0, 10));
        }

        // ---------- Integration.Trapezoid: equal infinite x ----------

        // x ascending with ∞ twice took the width ∞ − ∞ = NaN and was refused as "not ascending", where [0, 1, ∞] was ∞.
        public void Trapezoid_RepeatedInfiniteX_IsAPanelOfWidthZero()
        {
            Check.Equal(double.PositiveInfinity, Integration.Trapezoid(new[] { 0, double.PositiveInfinity, double.PositiveInfinity }, new double[] { 1, 1, 1 }));
            Check.Equal(double.PositiveInfinity, Integration.Trapezoid(new[] { double.NegativeInfinity, double.NegativeInfinity, 0 }, new double[] { 1, 1, 1 }));
            Check.Equal(0.0, Integration.Trapezoid(new[] { double.PositiveInfinity, double.PositiveInfinity }, new double[] { 1, 2 }));
            Check.Equal(1.5, Integration.Trapezoid(new double[] { 0, 1, 1 }, new double[] { 1, 2, 7 }));
            var ex = Check.Throws<ArgumentException>(() => Integration.Trapezoid(new[] { 0, double.PositiveInfinity, 1 }, new double[] { 1, 1, 1 }));
            Check.Equal("x", ex.ParamName);
        }

        // ---------- exact references ----------

        private static string R(double v) => v.ToString("R", CultureInfo.InvariantCulture);

        private static double Pow2(int e) => e >= -1022
            ? BitConverter.Int64BitsToDouble((long)(e + 1023) << 52)
            : BitConverter.Int64BitsToDouble(1L << (e + 1074));

        // A random subnormal of up to lim·2^-1074, either sign.
        private static double Sub(Random rng, long lim)
        {
            double x = BitConverter.Int64BitsToDouble((long)(rng.NextDouble() * lim));
            return rng.Next(2) == 0 ? x : -x;
        }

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

        // The shortest decimal of x as num/den, by definition: the largest place 10^q with a multiple that reads back as
        // x, and the nearer of the two there (ties to the even one).
        private static (BigInteger Num, BigInteger Den) DecimalOf(double x)
        {
            if (x == 0) return (BigInteger.Zero, BigInteger.One);
            var (d, q) = Shortest(Math.Abs(x));
            if (x < 0) d = -d;
            return q >= 0 ? (d * BigInteger.Pow(10, q), BigInteger.One) : (d, BigInteger.Pow(10, -q));
        }

        private static (BigInteger Digits, int Exponent) Shortest(double x)
        {
            BigInteger X = Quanta(x);
            for (int q = (int)Math.Floor(Math.Log10(x)) + 1; ; q--)
            {
                BigInteger up = BigInteger.Pow(10, Math.Max(q, 0)), down = BigInteger.Pow(10, Math.Max(-q, 0));
                // c·10^q in quanta is c·up·2^1074/down.
                BigInteger c = X * down / (up << 1074);
                BigInteger best = -1;
                foreach (BigInteger cand in new[] { c, c + 1 })
                {
                    if (cand.IsZero || !IsNearest(x, (cand * up) << 1074, down)) continue;
                    if (best < 0) { best = cand; continue; }
                    int cmp = BigInteger.Abs(((cand * up) << 1074) - X * down).CompareTo(BigInteger.Abs(((best * up) << 1074) - X * down));
                    if (cmp < 0 || (cmp == 0 && cand.IsEven)) best = cand;   // a tie to the even digit, as .NET Core prints
                }
                if (best < 0) continue;
                while (best % 10 == 0) { best /= 10; q++; }
                return (best, q);
            }
        }

        private static void CheckShortest(double x, string text, string what)
        {
            var (digits, q) = Shortest(x);
            string mant = text;
            int exp = 0, ePos = text.IndexOf('E');
            if (ePos >= 0) { mant = text.Substring(0, ePos); exp = int.Parse(text.Substring(ePos + 1), CultureInfo.InvariantCulture); }
            int dot = mant.IndexOf('.');
            if (dot >= 0) { exp -= mant.Length - dot - 1; mant = mant.Remove(dot, 1); }
            BigInteger got = BigInteger.Parse(mant, CultureInfo.InvariantCulture);
            while (!got.IsZero && got % 10 == 0) { got /= 10; exp++; }
            Check.True(got == digits && exp == q, $"{what}: {text}, shortest {digits}E{q}");
        }
    }
}
