using System;
using System.Collections.Generic;
using System.Numerics;
using ToolBelt.Visualization;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Visualization
{
    // Regressions from review round 350 (charts, thirtieth pass): each test failed before its fix.
    public sealed class ChartsReview350Tests
    {
        private static readonly Rgba A = new Rgba(10, 20, 30), B = new Rgba(200, 100, 50), C = new Rgba(0, 250, 120);

        // ---------- Colormap: a NaN of either sign takes the first stop ----------

        // !(fraction > 0) sent a NaN into round 349's underflow branch, where the exact comparison read its bits as a huge
        // number of the NaN's sign: double.NaN is negative and took the first stop, but -double.NaN (sign bit clear) read
        // as an underflowed fraction and took the color past a hard edge at 0.
        public void Colormap_PositiveNaN_TakesTheFirstStop()
        {
            var map = new Colormap((0, A), (0, B), (1, C));
            foreach (double nan in new[] { double.NaN, -double.NaN, BitConverter.Int64BitsToDouble(0x7FF8000000000000), BitConverter.Int64BitsToDouble(0x7FF0000000000001), BitConverter.Int64BitsToDouble(unchecked((long)0xFFF0000000000001)) })
            {
                string bits = BitConverter.DoubleToInt64Bits(nan).ToString("X16");
                Check.Equal(A, map.MapFraction(nan), bits);
                Check.Equal(A, map.MapBetween(nan, 0, 1), bits);
                Check.Equal(A, map.Map(nan), bits);
            }
        }

        // ---------- Colormap: a segment a few ulps wide is rounded on the exact fraction ----------

        // MapBetween's double fraction is about an ulp off, and across a segment 29 ulps wide that moves a + (b − a)·g by
        // several levels; the exact path only chose between floor(t) and floor(t) + 1 around the wrong t, so 1.3846757002802006
        // on 0 … 3 gave 0x61 where the exact channel is 0x64 (13,327 of 42,000 values on segments 1-40 ulps wide).
        public void Colormap_UlpWideSegment_ChannelsAreExact()
        {
            Rgba black = new Rgba(0, 0, 0), white = new Rgba(255, 255, 255);
            var spot = new[] { (0.0, black), (0.46155856676006624, black), (0.46155856676006785, white), (1.0, white) };
            Check.Equal(new Rgba(0x64, 0x64, 0x64), new Colormap(spot).MapBetween(1.3846757002802006, 0, 3));
            Check.Equal(Exact(spot, Scaled(1.3846757002802006) << 1074, Scaled(3)), new Colormap(spot).MapBetween(1.3846757002802006, 0, 3));
            // A segment 4 ulps wide past 1 on 0 … 3: MapBetween and MapFraction gave 0x55 and 0x2A where Map is exact.
            var four = new Colormap((0, black), (1, black), (1.0000000000000009, white), (3, white));
            Check.Equal(new Rgba(0x40, 0x40, 0x40), four.MapBetween(1.0000000000000002, 0, 3));
            Check.Equal(new Rgba(0xBF, 0xBF, 0xBF), four.MapBetween(1.0000000000000007, 0, 3));
            Check.Equal(four.Map(1.0000000000000002), four.MapBetween(1.0000000000000002, 0, 3));
            foreach (double x in new[] { 0.33333333333333337, 0.3333333333333334, 0.33333333333333354, 0.3333333333333336 })
                Check.Equal(Exact(new[] { (0.0, black), (1.0, black), (1.0000000000000009, white), (3.0, white) }, Scaled(x) * 3, BigInteger.One), four.MapFraction(x), $"MapFraction({x:R})");
            var spot2 = new[] { (0.0, black), (0.5375516180822401, black), (0.5375516180822424, white), (1.0, white) };
            Check.Equal(new Rgba(0x8E, 0x8E, 0x8E), new Colormap(spot2).MapBetween(-25.387345145753276, -27, -24));

            var rng = new Random(3501);
            for (int trial = 0; trial < 30000; trial++)
            {
                // A segment 1 to 2,000 ulps wide (the wider ones keep the double path honest), soft stops on either side.
                double q = 0.05 + 0.9 * rng.NextDouble();
                int width = trial % 3 == 0 ? 1 + rng.Next(2000) : 1 + rng.Next(40);
                double q2 = Step(q, width);
                var arr = new[] { (0.0, Rand(rng)), (q, Rand(rng)), (q2, Rand(rng)), (1.0, Rand(rng)) };
                var map = new Colormap(arr);
                double mn = Tidy(rng, rng.NextDouble() * 200 - 100), mx = mn + Tidy(rng, 1 + rng.NextDouble() * 200);
                double v = Step(mn + (q + (q2 - q) * rng.NextDouble()) * (mx - mn), rng.Next(7) - 3);
                if (!(v > mn && v < mx)) continue;
                BigInteger num = Scaled(v) - Scaled(mn), den = Scaled(mx) - Scaled(mn);
                Check.Equal(Exact(arr, num << 1074, den), map.MapBetween(v, mn, mx), $"MapBetween({v:R}, {mn:R}, {mx:R}), segment {q:R} … {q2:R}");
                double x = Step(q + (q2 - q) * rng.NextDouble(), rng.Next(3) - 1);
                Check.Equal(Exact(arr, Scaled(x), BigInteger.One), map.MapFraction(x), $"MapFraction({x:R}), segment {q:R} … {q2:R}");
            }
        }

        // A short decimal or a full double.
        private static double Tidy(Random rng, double x) => rng.Next(2) == 0 ? Math.Round(x, rng.Next(4)) : x;

        // ---------- AxisTicks.Log10: loose ticks round out past data a hair beyond a decade ----------

        // floor(Log10(min) + 1e-9) moved data within 1e-9 (in log) below a decade onto it, and the exact checks only ever
        // moved inward: Log10(0.9999999999, 50) gave 1, 10, 100 with Min 0.9999999999, and Log10(1, 100.0000001) ended at
        // 100 under the data (1,713 of 40,000 ranges near decades).
        public void AxisTicks_Log10Loose_BracketsTheDataWithDecades()
        {
            Check.Equal("0.1,1,10,100", string.Join(",", AxisTicks.Log10(0.9999999999, 50).Labels));
            Check.Equal(0.1, AxisTicks.Log10(0.9999999999, 50).Min);
            Check.Equal(1000.0, AxisTicks.Log10(1, 100.0000001).Max);

            var rng = new Random(3502);
            for (int trial = 0; trial < 40000; trial++)
            {
                double a = Near(rng), b = rng.Next(8) == 0 ? a : Near(rng);
                if (a > b) (a, b) = (b, a);
                TickSet t = AxisTicks.Log10(a, b);
                string what = $"Log10({a:R}, {b:R})";
                int first = Exponent(t.Values[0]), last = Exponent(t.Values[t.Count - 1]);
                Check.True(t.Count >= 2, what);
                for (int i = 0; i < t.Count; i++) Check.Equal(Decade(first + i), t.Values[i], what);
                // The tightest decades that bracket the data (none past the representable ends).
                Check.True(t.Values[0] <= a || first == -323, what + ": first tick above the data");
                Check.True(t.Values[t.Count - 1] >= b || last == 308, what + ": last tick below the data");
                // A flat range on a decade opens to the next one up (down at 1e308).
                bool flatOnDecade = t.Count == 2 && a == b && (a == t.Values[0] || a == t.Values[1]);
                Check.True(Decade(first + 1) > a || flatOnDecade, what + ": a decade too many below");
                Check.True(Decade(last - 1) < b || flatOnDecade, what + ": a decade too many above");
                Check.Equal(Math.Min(t.Values[0], a), t.Min, what);
                Check.Equal(Math.Max(t.Values[t.Count - 1], b), t.Max, what);
            }
        }

        private static double Decade(int e) => double.Parse("1e" + e, System.Globalization.CultureInfo.InvariantCulture);

        private static int Exponent(double decade)
        {
            int e = (int)Math.Round(Math.Log10(decade));
            for (int k = e - 1; k <= e + 1; k++) if (Decade(k) == decade) return k;
            throw new InvalidOperationException(decade.ToString("R"));
        }

        // A value at, a few ulps from, or within about 1e-9 of a decade, or anywhere.
        private static double Near(Random rng)
        {
            double d = Decade(rng.Next(-300, 300));
            switch (rng.Next(4))
            {
                case 0: return Step(d, rng.Next(9) - 4);
                case 1: return d * (1 + (rng.NextDouble() - 0.5) * 1e-8);
                case 2: return d * Math.Pow(10, rng.NextDouble());
                default: return d;
            }
        }

        private static Rgba Rand(Random rng) => new Rgba((byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256));

        private static double Step(double x, int k)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            if (x == 0) return k == 0 ? x : k * double.Epsilon;
            return BitConverter.Int64BitsToDouble(x > 0 ? bits + k : bits - k);
        }

        // The color at the exact fraction num / den (num in units of 2^-1074 times den's), each channel rounded half away
        // from zero; a fraction on a stop takes the segment before it.
        private static Rgba Exact((double Position, Rgba Color)[] stops, BigInteger num, BigInteger den)
        {
            for (int i = 1; i < stops.Length; i++)
            {
                BigInteger p1 = Scaled(stops[i].Position);
                if (num > p1 * den && i < stops.Length - 1) continue;
                BigInteger p0 = Scaled(stops[i - 1].Position), w = (p1 - p0) * den, off = num - p0 * den;
                Rgba c0 = stops[i - 1].Color, c1 = stops[i].Color;
                byte Ch(int a, int b)
                {
                    BigInteger t2 = 2 * (a * w + (b - a) * off) + w;
                    BigInteger q = BigInteger.Divide(t2, 2 * w);
                    if (t2.Sign < 0 && q * 2 * w != t2) q -= 1;
                    return (byte)(q < 0 ? 0 : q > 255 ? 255 : (int)q);
                }
                return new Rgba(Ch(c0.R, c1.R), Ch(c0.G, c1.G), Ch(c0.B, c1.B), Ch(c0.A, c1.A));
            }
            return stops[stops.Length - 1].Color;
        }

        // x · 2^1074, exactly.
        private static BigInteger Scaled(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int biased = (int)((bits >> 52) & 0x7FF);
            var m = new BigInteger((bits & 0xFFFFFFFFFFFFFL) | (biased == 0 ? 0 : 1L << 52)) << (Math.Max(1, biased) - 1);
            return bits < 0 ? -m : m;
        }
    }
}
