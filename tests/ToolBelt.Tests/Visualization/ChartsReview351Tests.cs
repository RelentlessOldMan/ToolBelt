using System;
using System.Numerics;
using ToolBelt.Visualization;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Visualization
{
    // Regressions from review round 351 (charts, thirty-first pass): each test failed before its fix.
    public sealed class ChartsReview351Tests
    {
        // ---------- Colormap: stops that share a double fraction ----------

        // Two stops a few ulps apart on a range other than [0, 1] can map to one double fraction: g was 0/0 and the error
        // bound 0·∞, a NaN that skipped both exact paths, so a channel equal at both stops came out 0. A hard edge written
        // 0.3 and 0.1 + 0.2 on -1 … 1 gave a fully transparent pixel.
        public void Colormap_StopsSharingAFraction_KeepTheirChannels()
        {
            (double, Rgba)[] stops = { (-1, new Rgba(0, 0, 255)), (0.3, new Rgba(255, 0, 0)), (0.1 + 0.2, new Rgba(0, 255, 0)), (1, new Rgba(255, 255, 255)) };
            var cm = new Colormap(stops);
            Check.Equal(new Rgba(0x4B, 0xB4, 0x00, 0xFF), cm.MapBetween(1.4e-14, -650, 350));
            Check.Equal(ExactBetween(stops, 1.4e-14, -650, 350), cm.MapBetween(1.4e-14, -650, 350));
            Check.Equal((byte)255, HeatMap.Render(new double[,] { { -650, 1.4e-14, 350 } }, cm).GetPixel(1, 0).A);
            (double, Rgba)[] fuzzed = { (-6321.998031959868, new Rgba(0xCA, 0x74, 0xFF, 0xFF)), (535.5798269322049, new Rgba(0xFF, 0xAB, 0xF1, 0xFE)),
                (535.5798269322053, new Rgba(0xFF, 0x15, 0xFF, 0xFF)), (5207.887862440147, new Rgba(0xFF, 0x35, 0x56, 0xFF)) };
            Check.Equal(ExactFraction(fuzzed, 0.5947654574988249), new Colormap(fuzzed).MapFraction(0.5947654574988249));

            var rng = new Random(3511);
            for (int trial = 0; trial < 30000; trial++)
            {
                // Stops on an arbitrary range, two of them 0 to 8 ulps apart; channels often shared across the pair.
                double s = (rng.NextDouble() - 0.5) * Math.Pow(10, rng.Next(6)), e = s + rng.NextDouble() * Math.Pow(10, rng.Next(6)) + 1e-3;
                double q = s + (e - s) * (0.05 + 0.9 * rng.NextDouble()), q2 = Step(q, rng.Next(9));
                Rgba c1 = Rand(rng), c2 = rng.Next(2) == 0 ? c1 : Mix(rng, c1);
                var arr = new[] { (s, Rand(rng)), (q, c1), (q2, c2), (e, Rand(rng)) };
                var map = new Colormap(arr);
                double mn = (rng.NextDouble() - 0.5) * 2000, mx = mn + 1 + rng.NextDouble() * 1000;
                double fq = (q - s) / (e - s);
                double v = Step(mn + fq * (mx - mn), rng.Next(9) - 4);
                if (v > mn && v < mx)
                    Check.Equal(ExactBetween(arr, v, mn, mx), map.MapBetween(v, mn, mx), $"MapBetween({v:R}, {mn:R}, {mx:R}), stops {q:R} … {q2:R} on {s:R} … {e:R}");
                double x = Step(fq, rng.Next(5) - 2);
                if (x > 0 && x < 1)
                    Check.Equal(ExactFraction(arr, x), map.MapFraction(x), $"MapFraction({x:R}), stops {q:R} … {q2:R} on {s:R} … {e:R}");
            }
        }

        // ---------- Colormap: every stop at one position takes the last only at an exact fraction of 1 ----------

        // MapBetween(1 − 2^-53, −3, 1) rounds its fraction up to 1, and with every stop at one position that took the last
        // stop's color: the exact fraction is below 1, which is the hard edge's first color.
        public void Colormap_CoincidentStops_RoundedUpFractionKeepsTheFirstColor()
        {
            Rgba black = new Rgba(0, 0, 0), white = new Rgba(255, 255, 255);
            var cm = new Colormap((0.5, black), (0.5, white));
            Check.Equal(cm.Map(0.5), cm.MapBetween(Step(1, -1), -3, 1));
            Check.Equal(black, cm.MapBetween(Step(1, -1), -3, 1));
            Check.Equal(white, cm.MapBetween(1, -3, 1));
            Check.Equal(white, cm.MapFraction(1));
            Check.Equal(cm.Map(0.5), cm.MapFraction(Step(1, -1)));

            var rng = new Random(3512);
            for (int trial = 0; trial < 20000; trial++)
            {
                double p = (rng.NextDouble() - 0.5) * 100;
                var map = new Colormap((p, Rand(rng)), (p, Rand(rng)), (p, Rand(rng)));
                double mn = (rng.NextDouble() - 0.5) * Math.Pow(10, rng.Next(-3, 8)), mx = mn + rng.NextDouble() * Math.Pow(10, rng.Next(-3, 8));
                if (!(mx > mn)) continue;
                double v = Step(mx, -rng.Next(1, 6));
                string what = $"MapBetween({v:R}, {mn:R}, {mx:R})";
                if (v > mn) Check.Equal(map.Map(p), map.MapBetween(v, mn, mx), what);
                Check.Equal(map.MapFraction(1), map.MapBetween(mx, mn, mx), what);
            }
        }

        // ---------- AxisTicks.Linear: loose ticks bracket the data ----------

        // The slack was added to the ends in doubles, and rounding there widened it: 1e15 − 0.25 + 0.2 (step 2e8) rounded
        // to 1e15, so Linear(1e15 − 0.25, 1e15 + 0.25, 2) came back as the single tick 1e15, 0.25 inside both ends.
        public void AxisTicks_LinearLoose_BracketsTheData()
        {
            TickSet t = AxisTicks.Linear(999999999999999.75, 1000000000000000.25, 2, true);
            Check.True(t.Count >= 2, string.Join(",", t.Labels));
            Check.True(t.Values[0] - 999999999999999.75 <= t.Step * 1e-9, string.Join(",", t.Labels));
            Check.True(1000000000000000.25 - t.Values[t.Count - 1] <= t.Step * 1e-9, string.Join(",", t.Labels));

            var rng = new Random(3513);
            for (int trial = 0; trial < 40000; trial++)
            {
                double c = (rng.Next(2) == 0 ? -1 : 1) * Math.Pow(10, rng.Next(-5, 17)) * (1 + rng.NextDouble());
                double a = c + (rng.NextDouble() - 0.5) * Math.Abs(c) * Math.Pow(10, -rng.Next(0, 17));
                double b = rng.Next(4) == 0 ? Step(a, rng.Next(1, 200)) : c + (rng.NextDouble() - 0.5) * Math.Abs(c) * Math.Pow(10, -rng.Next(0, 17));
                if (a > b) (a, b) = (b, a);
                if (a == b) continue;
                int maxTicks = 2 + rng.Next(10);
                t = AxisTicks.Linear(a, b, maxTicks, true);
                string what = $"Linear({a:R}, {b:R}, {maxTicks})";
                // A tick within a billionth of a step inside an end stands for it; past that it must not.
                BigInteger slack = Scaled(t.Step * 1e-9);
                Check.True(Scaled(t.Values[0]) - Scaled(a) <= slack, what + ": first tick above the data");
                Check.True(Scaled(b) - Scaled(t.Values[t.Count - 1]) <= slack, what + ": last tick below the data");
                Check.True(t.Min <= a && t.Max >= b, what + ": Min/Max");
                Check.True(t.Count >= 2, what + ": one tick cannot bracket a range");
            }
        }

        // ---------- Histogram.Bin: wide or long-decimal ranges are fast and exact ----------

        // Past 2^53 every edge took a BigInteger division, 2.6 µs an edge: a million bins over ±1e308 took 1.9 s, over
        // [1e-310, 3e-310] 2.6 s. The edges must stay the exact lo + (hi − lo)·i/bins on the decimals, rounded once.
        public void Histogram_WideRanges_EdgesAreExactAndFast()
        {
            var empty = new double[0];
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Histogram.Bin(empty, 1000000, -1e308, 1e308);
            Histogram.Bin(empty, 1000000, 1e-310, 3e-310);
            Histogram.Bin(empty, 1000000, 0.1234567890123, 98765.4321);
            Check.True(watch.Elapsed.TotalSeconds < 1.0, $"three million edges took {watch.Elapsed.TotalSeconds:F2} s");

            var rng = new Random(3514);
            for (int trial = 0; trial < 600; trial++)
            {
                double lo, hi;
                switch (trial % 6)
                {
                    case 0: lo = -double.MaxValue * rng.NextDouble(); hi = double.MaxValue * rng.NextDouble(); break;
                    case 1: lo = double.Epsilon * rng.Next(1, 1 << 20); hi = lo + double.Epsilon * rng.Next(1, 1 << 30); break;
                    case 2: lo = (rng.NextDouble() - 0.5) * 1e5; hi = lo + rng.NextDouble() * 1e5; break;
                    case 3: lo = -rng.NextDouble() * 1e-300; hi = rng.NextDouble() * 1e-300; break;
                    case 4: lo = rng.NextDouble() * 1e300; hi = lo * (1 + rng.NextDouble() * 1e-12); break;
                    default: lo = -rng.NextDouble(); hi = Step(lo, rng.Next(1, 100)); break;
                }
                if (!(hi > lo)) continue;
                int bins = rng.Next(1, 3000);
                double[] edges = Histogram.Bin(empty, bins, lo, hi).Edges;
                var (nLo, dLo) = DecimalOf(lo);
                var (nHi, dHi) = DecimalOf(hi);
                for (int i = 1; i < bins; i++)
                {
                    // lo + (hi − lo)·i/bins = (nLo·dHi·(bins − i) + nHi·dLo·i) / (dLo·dHi·bins)
                    BigInteger num = nLo * dHi * (bins - i) + nHi * dLo * i, den = dLo * dHi * bins;
                    Check.True(RoundsTo(num, den, edges[i]), $"Bin({lo:R}, {hi:R}, {bins}) edge {i} = {edges[i]:R}");
                }
            }

            // A range symmetric about 0 has an exact 0 edge, which the fixed-point estimate lands a few units below (a
            // negative far under an ulp, or −0 for subnormal ranges): it must be the exact +0.
            for (int trial = 0; trial < 400; trial++)
            {
                double x = trial % 2 == 0 ? rng.NextDouble() * Math.Pow(10, rng.Next(-300, 300)) : double.Epsilon * rng.Next(1, 1 << 30);
                int bins = 2 * rng.Next(1, 1500);
                double[] edges = Histogram.Bin(empty, bins, -x, x).Edges;
                Check.Equal(0L, BitConverter.DoubleToInt64Bits(edges[bins / 2]), $"Bin({-x:R}, {x:R}, {bins}) middle edge {edges[bins / 2]:R}");
            }

            // The 128-bit rounding itself, against the exact quotient: ties, a sticky bit anywhere below the half bit
            // (low word included), negatives whose low word is 0, and results down in the subnormals.
            var round128 = typeof(Histogram).GetMethod("Round128", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            for (int trial = 0; trial < 200000; trial++)
            {
                int d = rng.Next(1, 66) + (rng.Next(2) == 0 ? 0 : rng.Next(0, 54));
                BigInteger kept = (BigInteger)(rng.NextDouble() * (1L << 52)) | (rng.Next(4) == 0 ? BigInteger.Zero : BigInteger.One << 52);
                BigInteger v = (kept << d) | (rng.Next(2) == 0 ? BigInteger.Zero : BigInteger.One << (d - 1));
                switch (rng.Next(4))
                {
                    case 0: break;                                                       // a tie (or exact)
                    case 1: if (d >= 2) v |= BigInteger.One; break;                      // sticky in the lowest bit
                    case 2: if (d >= 2) v |= BigInteger.One << rng.Next(0, d - 1); break; // sticky anywhere below the half
                    default: if (d >= 2) v |= (BigInteger)(ulong)rng.Next() << 1 & ((BigInteger.One << (d - 1)) - 1); break;
                }
                if (v >= BigInteger.One << 120) continue;
                if (rng.Next(2) == 0) v = -v;
                int bits = (int)Math.Ceiling(BigInteger.Log(BigInteger.Abs(v) + 1, 2));
                int shift = bits - rng.Next(-1130, 1000);
                long hi = (long)(v >> 64);
                ulong lo = (ulong)(v & ulong.MaxValue);
                double got = (double)round128.Invoke(null, new object[] { hi, lo, shift })!;
                BigInteger num = shift >= 0 ? v : v << -shift, den = shift >= 0 ? BigInteger.One << shift : BigInteger.One;
                Check.True(RoundsTo(num, den, got), $"Round128({v}, {shift}) = {got:R}");
            }
        }

        // x's shortest round-trip decimal as num / den, found exactly (.NET Framework's "E" formatting is not exact for
        // subnormals): the nearest n-digit decimal for n = 1, 2, … until one rounds back to x.
        private static (BigInteger Num, BigInteger Den) DecimalOf(double x)
        {
            if (x == 0) return (BigInteger.Zero, BigInteger.One);
            BigInteger sx = BigInteger.Abs(Scaled(x)), two = BigInteger.One << 1074;
            int e = (int)Math.Floor(Math.Log10(Math.Abs(x)));
            for (int n = 1; n <= 18; n++)
            {
                int q = e - n + 1;
                BigInteger num = q >= 0 ? sx : sx * BigInteger.Pow(10, -q), den = q >= 0 ? two * BigInteger.Pow(10, q) : two;
                BigInteger d = BigInteger.Divide(2 * num + den, 2 * den);
                BigInteger cn = q >= 0 ? d * BigInteger.Pow(10, q) : d, cd = q >= 0 ? BigInteger.One : BigInteger.Pow(10, -q);
                if (RoundsTo(cn, cd, Math.Abs(x))) return (x < 0 ? -cn : cn, cd);
            }
            throw new InvalidOperationException(x.ToString("R"));
        }

        // Whether e is num / den rounded to the nearest double, ties to even (den > 0, e finite).
        private static bool RoundsTo(BigInteger num, BigInteger den, double e)
        {
            BigInteger x2 = num << 1075, down = Scaled(Step(e, -1)) + Scaled(e), up = Scaled(e) + Scaled(Step(e, 1));
            if (e == 0) { down = -Scaled(double.Epsilon); up = Scaled(double.Epsilon); }
            bool even = (BitConverter.DoubleToInt64Bits(e) & 1) == 0;
            int cd = x2.CompareTo(down * den), cu = x2.CompareTo(up * den);
            return (cd > 0 || (cd == 0 && even)) && (cu < 0 || (cu == 0 && even));
        }

        private static Rgba Rand(Random rng) => new Rgba((byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256));

        // Some channels kept, some changed.
        private static Rgba Mix(Random rng, Rgba c) => new Rgba(rng.Next(2) == 0 ? c.R : (byte)rng.Next(256), rng.Next(2) == 0 ? c.G : (byte)rng.Next(256),
            rng.Next(2) == 0 ? c.B : (byte)rng.Next(256), rng.Next(2) == 0 ? c.A : (byte)rng.Next(256));

        private static double Step(double x, int k)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            if (x == 0) return k == 0 ? x : k * double.Epsilon;
            return BitConverter.Int64BitsToDouble(x > 0 ? bits + k : bits - k);
        }

        // The color at the exact fraction (v − mn) / (mx − mn) of the stop range.
        private static Rgba ExactBetween((double Position, Rgba Color)[] stops, double v, double mn, double mx)
        {
            BigInteger s = Scaled(stops[0].Position), e = Scaled(stops[stops.Length - 1].Position), d = Scaled(mx) - Scaled(mn);
            return Exact(stops, s * d + (Scaled(v) - Scaled(mn)) * (e - s), d);
        }

        // The color at the exact fraction x of the stop range.
        private static Rgba ExactFraction((double Position, Rgba Color)[] stops, double x)
        {
            BigInteger s = Scaled(stops[0].Position), e = Scaled(stops[stops.Length - 1].Position), one = BigInteger.One << 1074;
            return Exact(stops, s * one + Scaled(x) * (e - s), one);
        }

        // The color at the exact position num / den (in units of 2^-1074), each channel rounded half away from zero; a
        // position on a stop takes the segment before it.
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
