using System;
using System.Numerics;
using ToolBelt.Visualization;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Visualization
{
    // Regressions from review round 259 (charts, seventeenth pass): each test failed before its fix.
    public sealed class ChartsReview259Tests
    {
        // ---------- AxisTicks.Time ----------

        // Past a minute a sub-millisecond step's multiples need more digits than a double holds: Clean rounded two onto
        // one value, so a tick (and its label) came twice, and distinct ticks could still be labelled alike.
        public void Time_NarrowRangePastAMinute_TicksAscendWithDistinctLabels()
        {
            var cases = new (double, double, int, bool)[]
            {
                (430710.859603058, 430710.85960305826, 8, true),
                (3837797132.3932443, 3837797132.393247, 5, false),
                // Distinct ticks whose labels rounded alike.
                (-348.3657247868714, -348.36572478687106, 6, true), (-348.3657247868714, -348.36572478687106, 6, false),
                (37899961.885489255, 37899961.88548928, 6, true), (37899961.885489255, 37899961.88548928, 6, false),
                (422084971543.4404, 422084971543.44055, 6, true), (422084971543.4404, 422084971543.44055, 6, false),
            };
            foreach (var (lo, hi, n, loose) in cases) Ordered(AxisTicks.Time(lo, hi, n, loose), lo + " " + hi);
            var rng = new Random(259);
            for (int trial = 0; trial < 3000; trial++)
            {
                double lo = Math.Pow(10, 1.8 + rng.NextDouble() * 8) * (rng.Next(2) == 0 ? 1 : -1);
                double hi = lo + Math.Abs(lo) * Math.Pow(10, -16 + rng.NextDouble() * 10);
                int n = rng.Next(2, 11);
                bool loose = rng.Next(2) == 0;
                Ordered(AxisTicks.Time(lo, hi, n, loose), $"{lo:R} {hi:R} {n} {loose}");
            }
        }

        private static void Ordered(TickSet t, string what)
        {
            for (int i = 1; i < t.Count; i++)
            {
                Check.True(t.Values[i] > t.Values[i - 1], what + ": ticks ascend");
                Check.True(t.Labels[i] != t.Labels[i - 1], what + ": labels differ, " + t.Labels[i]);
            }
        }

        // The rounded multiples were not counted again, so a loose set on a range that does not straddle zero (the doc's
        // one exception) came out past maxTicks.
        public void Time_LooseTicksOffZero_KeepToMaxTicks()
        {
            var cases = new (double, double, int)[]
            {
                (12697535.9837974, 12697535.983797422, 6),
                (-14682.906863764525, -14682.906863764518, 3),
                (1.4266042038922218E+308, 1.4266042038922364E+308, 5),
            };
            foreach (var (lo, hi, n) in cases)
            {
                var t = AxisTicks.Time(lo, hi, n, loose: true);
                Check.True(t.Count <= n, $"{lo:R} {hi:R}: {t.Count} ticks for {n}");
                Check.True(t.Min <= lo && t.Max >= hi, "loose ticks bracket the range");
            }
            var rng = new Random(2591);
            for (int trial = 0; trial < 3000; trial++)
            {
                double lo = Math.Pow(10, rng.NextDouble() * 12) * (rng.Next(2) == 0 ? 1 : -1);
                double hi = lo + Math.Abs(lo) * Math.Pow(10, -16 + rng.NextDouble() * 14);
                int n = rng.Next(2, 11);
                if (lo <= 0 && hi >= 0) continue;
                var t = AxisTicks.Time(lo, hi, n, loose: true);
                Check.True(t.Count <= n, $"{lo:R} {hi:R}: {t.Count} ticks for {n}");
            }
        }

        // ---------- TimingSignal.FromSamples ----------

        // Only the first and last intervals were checked: at 2^52 + 1 and 2 samples a second the half-second steps round
        // to even, so samples 1 to 3 all fell on 2^52 + 2 and the one-sample pulse vanished.
        public void FromSamples_InteriorTimesThatCollide_Throw()
        {
            var e = Check.Throws<ArgumentOutOfRangeException>(() =>
                TimingSignal.FromSamples("s", new double[] { 0, 0, 1, 0, 0 }, 2, 0.5, 0.5, startTime: 4503599627370497));
            Check.Equal("sampleRate", e.ParamName);
            // Whole-second steps there resolve, and the pulse is kept (low at the start, high, low).
            var s = TimingSignal.FromSamples("s", new double[] { 0, 0, 1, 0, 0 }, 1, 0.5, 0.5, startTime: 4503599627370497);
            Check.Equal(3, s.Changes.Count);
            // Accepted signals never put two samples on one time: an edge per sample (the first replaces the unknown start).
            var rng = new Random(2592);
            for (int trial = 0; trial < 2000; trial++)
            {
                int n = rng.Next(2, 12);
                var samples = new double[n];
                for (int i = 0; i < n; i++) samples[i] = i % 2;
                double start = Math.Pow(2, 50 + rng.NextDouble() * 4) + rng.Next(8);
                double rate = Math.Pow(2, rng.Next(-1, 4)) * (1 + rng.Next(3) / 4.0);
                TimingSignal sig;
                try { sig = TimingSignal.FromSamples("s", samples, rate, 0.5, 0.5, start); }
                catch (ArgumentOutOfRangeException) { continue; }
                Check.Equal(n, sig.Changes.Count, $"{start:R} at {rate:R}: every sample's edge is kept");
            }
        }

        // ---------- TimingSignal.Clock ----------

        // A window wider than double.MaxValue made end − start ∞, so a 1.33-cycle clock was refused as too many cycles;
        // and k·period overflowed while the edge itself was finite, so the clock stopped early. Graded against the edges
        // counted in exact rationals (every double is a multiple of 2^-1074).
        public void Clock_WindowPastMaxValue_HasEveryCycle()
        {
            var cases = new (double Period, double Start, double End)[]
            {
                (1.5e308, -1e308, 1e308), (1e308, -1.7e308, 1.7e308), (6e307, -1.79e308, 1.79e308), (1.79e308, -1.79e308, 1.79e308),
            };
            var rng = new Random(2595);
            var all = new System.Collections.Generic.List<(double, double, double)>(cases);
            for (int trial = 0; trial < 300; trial++)
            {
                double start = -double.MaxValue * rng.NextDouble(), end = double.MaxValue * rng.NextDouble();
                all.Add(((end / 2 - start / 2) / (1 + rng.Next(1, 40) + rng.NextDouble()) * 2, start, end));
            }
            int drawn = 0;
            foreach (var (period, start, end) in all)
            {
                BigInteger s = Scaled(start), e = Scaled(end), p = Scaled(period);
                // Rising edges at start + k·period below end; the last one's fall past double.MaxValue (by half an ulp or
                // more) has no double to land on, which Clock refuses by name.
                BigInteger span = e - s, rises = (span + p - 1) / p;
                BigInteger lastFall2 = 2 * (s + (rises - 1) * p) + p, limit2 = 2 * Scaled(double.MaxValue) + (BigInteger.One << 2045);
                string what = $"{period:R} from {start:R} to {end:R}";
                if (lastFall2 >= limit2)
                {
                    var ex = Check.Throws<ArgumentException>(() => TimingSignal.Clock("clk", period, start, end), what);
                    Check.Equal("period", ex.ParamName, what);
                    continue;
                }
                var clock = TimingSignal.Clock("clk", period, start, end);
                Check.Equal((int)rises * 2, clock.Changes.Count, what);
                drawn++;
            }
            Check.True(drawn > 100, $"only {drawn} clocks drawn");
        }

        // ---------- BoxPlot.Compute ----------

        // a + f·(b − a) rounded the difference and the product, so where they cancel a quartile was far off (the median of
        // {−6.97e307, −4.47e307, 4.73e307, 4.73e307} by about 40 ulps). Graded against the double nearest the exact R-7
        // value, found by comparing exact distances.
        public void BoxPlot_Quartiles_AreCorrectlyRounded()
        {
            Quartiles(new[] { -6.97e307, -4.47e307, 4.73e307, 4.73e307 });
            Quartiles(new[] { 0.0016301, -0.000518 });
            var rng = new Random(2593);
            for (int trial = 0; trial < 20000; trial++)
            {
                int n = rng.Next(2, 9);
                var data = new double[n];
                double scale = Math.Pow(10, rng.Next(-310, 308));
                for (int i = 0; i < n; i++) data[i] = (rng.NextDouble() * 2 - 1) * scale;
                Quartiles(data);
            }
        }

        private static void Quartiles(double[] data)
        {
            var stats = BoxPlot.Compute(data);
            var sorted = (double[])data.Clone();
            Array.Sort(sorted);
            Check.Equal(Nearest(sorted, 25), stats.Q1, "Q1 of " + string.Join(", ", data));
            Check.Equal(Nearest(sorted, 50), stats.Median, "median of " + string.Join(", ", data));
            Check.Equal(Nearest(sorted, 75), stats.Q3, "Q3 of " + string.Join(", ", data));
        }

        // x·2^1074 as an integer.
        private static BigInteger Scaled(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int be = (int)((bits >> 52) & 0x7FF);
            long m = bits & 0xFFFFFFFFFFFFFL;
            if (be == 0) be = 1; else m |= 1L << 52;
            BigInteger r = (BigInteger)m << (be - 1);
            return bits < 0 ? -r : r;
        }

        private static double Nearest(double[] sorted, int p)
        {
            double rank = p / 100.0 * (sorted.Length - 1);
            int lo = (int)Math.Floor(rank);
            int q = (int)((rank - lo) * 4);
            double a = sorted[lo], b = sorted[Math.Min(lo + 1, sorted.Length - 1)];
            if (q == 0 || a == b) return a;
            BigInteger exact = 4 * Scaled(a) + q * (Scaled(b) - Scaled(a));   // the quartile times 4·2^1074
            // The nearest of the doubles in [a, b], ties to the even significand: walk from a rough guess.
            double guess = a + (b - a) * (q / 4.0);
            if (double.IsInfinity(guess) || double.IsNaN(guess)) guess = a * (1 - q / 4.0) + b * (q / 4.0);
            guess = Math.Max(a, Math.Min(b, guess));
            BigInteger Dist(double v) => BigInteger.Abs(4 * Scaled(v) - exact);
            double best = guess;
            while (true)
            {
                double up = Next(best, +1), down = Next(best, -1);
                if (up <= b && Dist(up) < Dist(best)) best = up;
                else if (down >= a && Dist(down) < Dist(best)) best = down;
                else break;
            }
            foreach (double v in new[] { Next(best, +1), Next(best, -1) })
                if (v >= a && v <= b && Dist(v) == Dist(best) && (BitConverter.DoubleToInt64Bits(v) & 1) == 0) best = v;
            return best;
        }

        private static double Next(double x, int dir)
        {
            if (x == 0) return dir > 0 ? double.Epsilon : -double.Epsilon;
            long bits = BitConverter.DoubleToInt64Bits(x);
            return BitConverter.Int64BitsToDouble((x > 0) == (dir > 0) ? bits + 1 : bits - 1);
        }

        // ---------- Annotations raster lines ----------

        // Horizontal and vertical lines were not cut to the plot area: one on the frame's edge painted half its pen into
        // the margin (a width-6 line, up to 192 pixels), where the SVG layer clips it.
        public void Annotations_RasterLinesOnTheEdge_StayInThePlotArea()
        {
            var frame = new PlotFrame(20, 10, 100, 80, 0, 10, 0, 5);
            foreach (double width in new[] { 1.5, 2, 6, 25 })
                foreach (LineDash dash in new[] { LineDash.Solid, LineDash.Dashed, LineDash.Dotted })
                {
                    var layer = new Annotations()
                        .HorizontalLine(0, dash: dash, width: width).HorizontalLine(5, dash: dash, width: width)
                        .VerticalLine(0, dash: dash, width: width).VerticalLine(10, dash: dash, width: width);
                    var image = new ImageBuffer(140, 100, Rgba.White);
                    layer.Draw(image, frame);
                    int inside = 0;
                    for (int y = 0; y < image.Height; y++)
                        for (int x = 0; x < image.Width; x++)
                        {
                            bool painted = !image.GetPixel(x, y).Equals(Rgba.White);
                            bool inArea = x >= 20 && x <= 120 && y >= 10 && y <= 90;
                            Check.True(!painted || inArea, $"width {width} {dash}: ({x}, {y}) is in the margin");
                            if (painted) inside++;
                        }
                    Check.True(inside > 0, "the lines are drawn");
                }
        }

        // ---------- PlotFrame.ClipToRanges ----------

        // 10^log10(MaxValue) is ∞, so a segment cut at a log axis's MaxValue top became an infinite pixel and SvgChart
        // threw, naming "y".
        public void SvgChart_LogAxisToppedAtMaxValue_Renders()
        {
            string svg = SvgChart.Render(new[] { new Series(new[] { double.MaxValue, 4.45e179 }, Rgba.Black) },
                new SvgChartOptions { YAxis = AxisKind.Log, YMin = double.MaxValue });
            Check.True(svg.Contains("<svg"));
            var rng = new Random(2594);
            for (int trial = 0; trial < 500; trial++)
            {
                var ys = new double[2 + rng.Next(4)];
                for (int i = 0; i < ys.Length; i++)
                    ys[i] = rng.Next(3) == 0 ? double.MaxValue : Math.Pow(10, rng.NextDouble() * 616 - 307);
                var o = new SvgChartOptions { YAxis = AxisKind.Log };
                if (rng.Next(2) == 0) o.YMax = double.MaxValue; else o.YMin = double.MaxValue;
                SvgChart.Render(new[] { new Series(ys, Rgba.Black) }, o);
            }
        }
    }
}
