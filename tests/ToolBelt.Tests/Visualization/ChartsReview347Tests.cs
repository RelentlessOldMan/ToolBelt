using System;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using ToolBelt.Visualization;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Visualization
{
    // Regressions from review round 347 (charts, twenty-seventh pass): each test failed before its fix.
    public sealed class ChartsReview347Tests
    {
        // ---------- Annotations: a label with no room is still squeezed ----------

        // FitWidth reads a room of 0 or less as no limit: an arrow's tail on the plot's edge, or a line's or band's label
        // on a plot a few pixels wide, ran the whole label off the chart.
        public void Annotations_NoRoom_LabelIsStillSqueezed()
        {
            string label = "A rather long annotation label text";
            var wide = new PlotFrame(50, 20, 400, 300, 0, 10, 0, 10);
            var narrow = new PlotFrame(50, 20, 3, 300, 0, 10, 0, 10);
            foreach (var (name, a, f) in new (string, Annotations, PlotFrame)[]
            {
                ("arrow from the left edge", new Annotations().Arrow(0, 2, 0, 8, label), wide),
                ("arrow from the right edge", new Annotations().Arrow(10, 2, 5, 8, label), wide),
                ("horizontal line", new Annotations().HorizontalLine(5, label), narrow),
                ("horizontal band", new Annotations().HorizontalBand(2, 3, label), narrow),
            })
            {
                Match m = Regex.Match(a.ToSvg(f), "<text x=\"([^\"]+)\"[^>]*text-anchor=\"(start|end)\"([^>]*)>");
                Check.True(m.Success, name + ": label drawn");
                Match len = Regex.Match(m.Groups[3].Value, "textLength=\"([^\"]+)\"");
                Check.True(len.Success, name + ": squeezed");
                double x = Parse(m.Groups[1].Value), l = Parse(len.Groups[1].Value);
                double x0 = m.Groups[2].Value == "end" ? x - l : x, x1 = x0 + l;
                Check.True(x0 >= f.Left - 2 && x1 <= f.Right + 2, $"{name}: spans {x0}..{x1} on a {f.Left}..{f.Right} plot");
            }
        }

        // ---------- TimingDiagram: a marker label wider than both sides is squeezed ----------

        // The label flipped to end at the cursor only when it fitted there, and was never fitted: on a 200-px diagram it
        // ran about 200 px off the canvas.
        public void TimingDiagram_LongMarkerLabel_StaysOnTheCanvas()
        {
            string label = "A very long marker label that is wider than both sides";
            foreach (double width in new[] { 150.0, 200, 400 })
            foreach (double time in new[] { 0.5, 2, 5, 9.5 })
            {
                var o = new TimingDiagramOptions { Width = width, Markers = new[] { new TimingMarker(time, label) } };
                string svg = TimingDiagram.RenderSvg(new[] { TimingSignal.Clock("clk", 1, 0, 10) }, o);
                Match m = Regex.Match(svg, "<text x=\"([^\"]+)\"[^>]*>" + label + "</text>");
                Check.True(m.Success, $"width {width} time {time}: label drawn");
                Match len = Regex.Match(m.Value, "textLength=\"([^\"]+)\"");
                double x = Parse(m.Groups[1].Value);
                double l = len.Success ? Parse(len.Groups[1].Value) : SvgUtils.EstimateTextWidth(label, 11);
                bool end = m.Value.Contains("text-anchor=\"end\"");
                double x0 = end ? x - l : x, x1 = x0 + l;
                Check.True(x0 >= 0 && x1 <= width, $"width {width} time {time}: spans {x0}..{x1}");
                // Squeezed, it takes the roomier side of the cursor.
                double cursor = end ? x + 3 : x - 3, roomLeft = cursor - 5, roomRight = width - 2 - (cursor + 3);
                if (len.Success) Check.True(l >= Math.Max(roomLeft, roomRight) - 1e-6, $"width {width} time {time}: {l} wide, rooms {roomLeft} and {roomRight}");
            }
            // A label that fits keeps its natural width.
            var shortOpts = new TimingDiagramOptions { Markers = new[] { new TimingMarker(5, "T1") } };
            Check.False(TimingDiagram.RenderSvg(new[] { TimingSignal.Clock("clk", 1, 0, 10) }, shortOpts).Contains("textLength=\"1\""), "short label");
        }

        // ---------- HeatMap, Colorbar, HexBin: channels on a half are settled on the exact ratio ----------

        // (v − min) / (max − min) was rounded to a double before the colormap's exact half test: 1 on a 0 … 510 grayscale
        // gave 0, though 255/510 is exactly a half and rounds away from zero to 1 (127 of 255 halves went the wrong way).
        public void HeatMap_IntegerData_ChannelsMatchTheExactRatio()
        {
            var rng = new Random(347);
            // Small spans put Hot's doubles a hair off a half (24, 40) and its halves in the upper segments (8, 16).
            int[] spans = new[] { 8, 16, 24, 40, 510, 1020, 2550, 3570 }.Concat(Enumerable.Range(0, 12).Select(_ => rng.Next(2, 3000))).ToArray();
            foreach (var (map, stops) in Maps())
            foreach (int d in spans)
            {
                var data = new double[1, d + 1];
                for (int i = 0; i <= d; i++) data[0, i] = i;
                ImageBuffer img = HeatMap.Render(data, map);
                for (int i = 0; i <= d; i++)
                    Check.Equal(Reference(stops, i, d), img.GetPixel(i, 0), $"span {d} value {i}");
            }
        }

        public void Colorbar_ChannelsMatchTheExactRatio()
        {
            foreach (var (map, stops) in Maps())
            foreach (int d in new[] { 8, 24, 40, 510, 1020, 1530, 777 })
            {
                ImageBuffer h = Colorbar.Render(d + 1, 1, map, vertical: false);
                ImageBuffer v = Colorbar.Render(1, d + 1, map, vertical: true);
                for (int i = 0; i <= d; i++)
                {
                    Rgba expected = Reference(stops, i, d);
                    Check.Equal(expected, h.GetPixel(i, 0), $"horizontal {d} x {i}");
                    Check.Equal(expected, v.GetPixel(0, d - i), $"vertical {d} y {d - i}");
                }
            }
        }

        // The linear count scale took (count − 1) / (max − 1) as a double: a count of 2 under a maximum of 511 drew #000000.
        public void HexBin_LinearScale_ChannelsMatchTheExactRatio()
        {
            var points = Enumerable.Repeat((0.0, 0.0), 511)
                .Concat(Enumerable.Repeat((100.0, 100.0), 2))
                .Concat(Enumerable.Repeat((0.0, 100.0), 4))
                .Concat(Enumerable.Repeat((100.0, 0.0), 6)).ToArray();
            string svg = HexBin.RenderSvg(points, new HexBinOptions { Colormap = Colormap.Grayscale });
            foreach (int count in new[] { 2, 4, 6, 511 })
            {
                Match m = Regex.Match(svg, "fill=\"#([0-9a-fA-F]{6})\"[^>]*><title>" + count + "</title>");
                Check.True(m.Success, $"count {count} drawn");
                Rgba e = Reference(GrayStops, count - 1, 510);
                Check.Equal($"{e.R:x2}{e.G:x2}{e.B:x2}", m.Groups[1].Value.ToLowerInvariant(), $"count {count}");
            }
        }

        public void Colormap_MapBetween_ChecksItsArguments()
        {
            var map = Colormap.Grayscale;
            Check.Equal("min", Check.Throws<ArgumentOutOfRangeException>(() => map.MapBetween(1, double.NaN, 2)).ParamName);
            Check.Equal("min", Check.Throws<ArgumentOutOfRangeException>(() => map.MapBetween(1, double.NegativeInfinity, 2)).ParamName);
            Check.Equal("max", Check.Throws<ArgumentOutOfRangeException>(() => map.MapBetween(1, 0, double.PositiveInfinity)).ParamName);
            Check.Equal("max", Check.Throws<ArgumentException>(() => map.MapBetween(1, 2, 2)).ParamName);
            Check.Equal(Rgba.Black, map.MapBetween(double.NaN, 0, 1));
            Check.Equal(Rgba.Black, map.MapBetween(double.NegativeInfinity, 0, 1));
            Check.Equal(Rgba.White, map.MapBetween(double.PositiveInfinity, 0, 1));
            // A span past the double range is halved, and still exact: the midpoint of ±MaxValue is a half, up.
            Check.Equal(new Rgba(128, 128, 128), map.MapBetween(0, -double.MaxValue, double.MaxValue));
        }

        // On 0 … 1 the fraction is the value itself, exact, so MapBetween must agree with MapFraction everywhere: at a
        // segment's channel halves (0.875 is G's 242.5 in Hot's top segment), a hair either side of them, and at random.
        public void Colormap_MapBetween_OnZeroToOne_IsMapFraction()
        {
            static double Next(double x, int ulps) => BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(x) + ulps);
            var rng = new Random(3471);
            var values = new System.Collections.Generic.List<double>();
            for (int k = 1; k < 64; k++)
                foreach (int u in new[] { -2, -1, 0, 1, 2 }) values.Add(Next(k / 64.0, u));
            for (int i = 0; i < 2000; i++) values.Add(rng.NextDouble());
            foreach (var map in new[] { Colormap.Grayscale, Colormap.Hot, Colormap.Cool, Colormap.Viridis })
                foreach (double v in values)
                    Check.Equal(map.MapFraction(v), map.MapBetween(v, 0, 1), $"value {v:R}");
        }

        // Map and MapFraction settled a channel's half only when the double sum landed on it, and on the segment
        // fraction as a double: 0.000815… in Hot's first segment (3/8 wide) gave red 1 where the exact 0.4999… gives 0,
        // 70 points around Hot's halves came out a step off. Graded against the exact interpolation at the double given.
        public void Colormap_Map_ChannelsMatchTheExactInterpolation()
        {
            var custom = new Colormap((-3.0, new Rgba(0, 255, 10, 255)), (0.1, new Rgba(200, 3, 250, 0)), (7.25, new Rgba(17, 255, 0, 128)));
            var rng = new Random(3472);
            foreach (var (map, stops, fraction) in new (Colormap, (double, Rgba)[], bool)[]
            {
                (Colormap.Hot, new[] { (0.0, Rgba.Black), (0.375, new Rgba(230, 0, 0)), (0.75, new Rgba(255, 230, 0)), (1.0, Rgba.White) }, true),
                (Colormap.Viridis, new[] { (0.0, new Rgba(68, 1, 84)), (0.25, new Rgba(59, 82, 139)), (0.5, new Rgba(33, 145, 140)),
                    (0.75, new Rgba(94, 201, 98)), (1.0, new Rgba(253, 231, 37)) }, true),
                (custom, new[] { (-3.0, new Rgba(0, 255, 10, 255)), (0.1, new Rgba(200, 3, 250, 0)), (7.25, new Rgba(17, 255, 0, 128)) }, false),
            })
            {
                var points = new System.Collections.Generic.List<double>();
                for (int i = 1; i < stops.Length; i++)
                {
                    var (p0, c0) = stops[i - 1]; var (p1, c1) = stops[i];
                    foreach (Func<Rgba, byte> ch in new Func<Rgba, byte>[] { c => c.R, c => c.G, c => c.B, c => c.A })
                    {
                        int a = ch(c0), b = ch(c1);
                        for (int k = Math.Min(a, b); k < Math.Max(a, b); k++)
                        {
                            double x = p0 + (k + 0.5 - a) / (b - a) * (p1 - p0);
                            for (int u = -2; u <= 2; u++) points.Add(BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(x) + u));
                        }
                    }
                }
                for (int i = 0; i < 2000; i++) points.Add(stops[0].Item1 + rng.NextDouble() * (stops[stops.Length - 1].Item1 - stops[0].Item1));
                foreach (double x in points)
                {
                    Rgba expected = Exact(stops, x);
                    Check.Equal(expected, map.Map(x), $"Map({x:R})");
                    if (fraction) Check.Equal(expected, map.MapFraction(x), $"MapFraction({x:R})");
                }
            }
        }

        private static Rgba Exact((double Position, Rgba Color)[] stops, double x)
        {
            if (x <= stops[0].Position) return stops[0].Color;
            for (int i = 1; i < stops.Length; i++)
            {
                if (x > stops[i].Position) continue;
                BigInteger p0 = Scaled(stops[i - 1].Position), den = Scaled(stops[i].Position) - p0, off = Scaled(x) - p0;
                Rgba c0 = stops[i - 1].Color, c1 = stops[i].Color;
                byte Ch(int a, int b)   // a + (b − a)·off/den, rounded half away from zero (it is never negative)
                    => (byte)BigInteger.Divide(2 * (a * den + (b - a) * off) + den, 2 * den);
                return new Rgba(Ch(c0.R, c1.R), Ch(c0.G, c1.G), Ch(c0.B, c1.B), Ch(c0.A, c1.A));
            }
            return stops[stops.Length - 1].Color;
        }

        // x·2^1074 as an exact integer.
        private static BigInteger Scaled(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int biased = (int)((bits >> 52) & 0x7FF);
            var m = new BigInteger((bits & 0xFFFFFFFFFFFFFL) | (biased == 0 ? 0 : 1L << 52)) << (Math.Max(1, biased) - 1);
            return bits < 0 ? -m : m;
        }

        // Stops at multiples of 1/8, as the presets tested here have them, so the reference stays in integers.
        private static readonly (int Eighths, Rgba Color)[] GrayStops = { (0, Rgba.Black), (8, Rgba.White) };
        private static readonly (int Eighths, Rgba Color)[] HotStops =
            { (0, Rgba.Black), (3, new Rgba(230, 0, 0)), (6, new Rgba(255, 230, 0)), (8, Rgba.White) };

        private static (Colormap, (int, Rgba)[])[] Maps() => new[] { (Colormap.Grayscale, GrayStops), (Colormap.Hot, HotStops) };

        // The color at the exact fraction v / d: in the segment k0/8 … k1/8 holding it, each channel is
        // a + (b − a)(8v − k0·d) / ((k1 − k0)·d), rounded half away from zero in integers.
        private static Rgba Reference((int Eighths, Rgba Color)[] stops, int v, int d)
        {
            int i = 1;
            while ((long)8 * v > (long)stops[i].Eighths * d) i++;
            var (k0, a) = stops[i - 1];
            var (k1, b) = stops[i];
            BigInteger num = (BigInteger)8 * v - (BigInteger)k0 * d, den = (BigInteger)(k1 - k0) * d;
            byte Ch(byte ca, byte cb)
            {
                BigInteger t = ca * den + (cb - ca) * num; // the channel times den, ≥ 0
                return (byte)((2 * t + den) / (2 * den));
            }
            return new Rgba(Ch(a.R, b.R), Ch(a.G, b.G), Ch(a.B, b.B), Ch(a.A, b.A));
        }

        // ---------- PlotFrame: the parameter at fault is named ----------

        public void PlotFrame_BadMax_NamesTheMax()
        {
            Check.Equal("xMax", Check.Throws<ArgumentOutOfRangeException>(() => new PlotFrame(0, 0, 10, 10, 0, double.NaN, 0, 1)).ParamName);
            Check.Equal("yMax", Check.Throws<ArgumentOutOfRangeException>(() => new PlotFrame(0, 0, 10, 10, 0, 1, 0, double.PositiveInfinity)).ParamName);
            Check.Equal("xMax", Check.Throws<ArgumentOutOfRangeException>(() => new PlotFrame(0, 0, 10, 10, 1, -1, 1, 2, logX: true)).ParamName);
            Check.Equal("yMax", Check.Throws<ArgumentOutOfRangeException>(() => new PlotFrame(0, 0, 10, 10, 1, 2, 1, 0, logY: true)).ParamName);
            // The min is still named when it is at fault, first when both are.
            Check.Equal("xMin", Check.Throws<ArgumentOutOfRangeException>(() => new PlotFrame(0, 0, 10, 10, double.NaN, double.NaN, 0, 1)).ParamName);
            Check.Equal("yMin", Check.Throws<ArgumentOutOfRangeException>(() => new PlotFrame(0, 0, 10, 10, 1, 2, -1, -2, logY: true)).ParamName);
        }

        // ---------- BandChart and BoxPlot: a flat axis centres half away from zero ----------

        // (left + right) / 2 in ints truncated a 12..87 plot's centre 49.5 to 49, and BoxPlot's column rounded 36.5 to even:
        // a pixel off where LinePlot and ErrorBarChart put the same point.
        public void BandChart_FlatAxes_CentreHalfAwayFromZero()
        {
            foreach (int size in new[] { 98, 99, 100, 101 })
            {
                var o = new BandOptions { DrawFrame = false, Margin = 12 };
                ImageBuffer img = BandChart.Render(size, size, new[] { 5.0 }, new[] { 5.0 }, new[] { 5.0 }, o);
                int expected = Centre(12, size - 1 - 12);
                (int x0, int x1, int y0, int y1) = Bounds(img, c => !c.Equals(o.Background));
                Check.Equal(expected, (x0 + x1) / 2, $"size {size}: band x {x0}..{x1}");
                Check.Equal(expected, (y0 + y1) / 2, $"size {size}: band y {y0}..{y1}");
            }
        }

        public void BoxPlot_FlatData_CentresHalfAwayFromZero()
        {
            foreach (int size in new[] { 98, 99, 100, 101 })
            {
                var o = new BoxPlotOptions { DrawFrame = false };
                ImageBuffer img = BoxPlot.Render(size, size, new[] { new[] { 5.0, 5, 5 } }, o);
                int expected = Centre(o.Margin, size - 1 - o.Margin);
                (int x0, int x1, int y0, int y1) = Bounds(img, c => c.Equals(o.MedianColor));
                Check.Equal(expected, (x0 + x1) / 2, $"size {size}: median x {x0}..{x1}");
                Check.Equal(expected, y0, $"size {size}: median row");
                Check.Equal(expected, y1, $"size {size}: median row");
            }
        }

        private static int Centre(int lo, int hi) => (int)Math.Round((lo + hi) / 2.0, MidpointRounding.AwayFromZero);

        private static (int, int, int, int) Bounds(ImageBuffer img, Func<Rgba, bool> match)
        {
            int x0 = int.MaxValue, x1 = int.MinValue, y0 = int.MaxValue, y1 = int.MinValue;
            for (int y = 0; y < img.Height; y++)
                for (int x = 0; x < img.Width; x++)
                    if (match(img.GetPixel(x, y))) { x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y); }
            return (x0, x1, y0, y1);
        }

        private static double Parse(string s) => double.Parse(s, CultureInfo.InvariantCulture);
    }
}
