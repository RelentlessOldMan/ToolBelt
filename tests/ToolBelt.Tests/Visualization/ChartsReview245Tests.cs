using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ToolBelt.Visualization;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Visualization
{
    // Regressions from review round 245 (charts, fifteenth pass): each test failed before its fix.
    public sealed class ChartsReview245Tests
    {
        private static readonly Rgba Ink = new Rgba(200, 30, 40);

        // ---------- SvgChart: segments clipped in data space ----------

        // The series line: the one path drawn with round joins.
        private static string? SeriesPath(string svg)
        {
            Match m = Regex.Match(svg, "<path d=\"([^\"]*)\" fill=\"none\"[^>]*stroke-linejoin=\"round\"");
            return m.Success ? m.Groups[1].Value : null;
        }

        // The plot frame: the unfilled rect.
        private static (double L, double T, double R, double B) PlotRect(string svg)
        {
            XElement rect = XElement.Parse(svg).Descendants().First(e => e.Name.LocalName == "rect" && (string?)e.Attribute("fill") == "none");
            double D(string n) => double.Parse((string)rect.Attribute(n)!, CultureInfo.InvariantCulture);
            return (D("x"), D("y"), D("x") + D("width"), D("y") + D("height"));
        }

        // Every coordinate of the series path inside the plot frame (to a hundredth of a pixel) and written short.
        private static void PathInside(string svg, string what)
        {
            string? d = SeriesPath(svg);
            if (d is null) return;
            var r = PlotRect(svg);
            var nums = Regex.Matches(d, @"-?[0-9.]+(?:[eE][-+]?[0-9]+)?").Cast<Match>().Select(m => m.Value).ToArray();
            Check.True(nums.Length % 2 == 0, what + ": " + d);
            for (int i = 0; i < nums.Length; i += 2)
            {
                Check.True(nums[i].Length < 20 && nums[i + 1].Length < 20, what + ": a coordinate " + nums[i].Length + " characters long");
                double x = double.Parse(nums[i], CultureInfo.InvariantCulture), y = double.Parse(nums[i + 1], CultureInfo.InvariantCulture);
                Check.True(x >= r.L - 0.01 && x <= r.R + 0.01 && y >= r.T - 0.01 && y <= r.B + 0.01, $"{what}: ({x}, {y}) outside {r} in {(d.Length > 300 ? d.Substring(0, 300) : d)}");
            }
        }

        private static string Segment(double ax, double ay, double bx, double by, double xMin, double xMax, double yMin, double yMax)
            => SvgChart.Render(new[] { new Series(new[] { ay, by }, Ink, PlotStyle.Line, new[] { ax, bx }) },
                new SvgChartOptions { XMin = xMin, XMax = xMax, YMin = yMin, YMax = yMax });

        // A tiny range against a segment whose ends are far past it: both ends' distances past the ranges overflowed to ∞
        // and tied, the clip ran from the far end and x0 + t·dx cancelled. Render threw (ParamName "y") on the first, and
        // wrote an x coordinate about 100 digits long on the second.
        public void SvgChart_FarSegmentOnATinyRange_ReviewCases()
        {
            string a = Segment(1.2654357479258605E+163, 3.793398090076352E+294, -2.800878627598695, -2.9801535596978638E+271,
                -8.24662611738156, 2.4657371977650278, -2.5827761285858173E-70, 4.6009494083006634E-197);
            PathInside(a, "case 1");
            Check.Equal(Crosses(1.2654357479258605E+163, 3.793398090076352E+294, -2.800878627598695, -2.9801535596978638E+271,
                -8.24662611738156, 2.4657371977650278, -2.5827761285858173E-70, 4.6009494083006634E-197), SeriesPath(a) != null, "case 1 drawn");
            string b = Segment(-9.685604069235548E+206, -8.605455112925478, 3.0431901933826454E-132, 3.7627102242609066E+107,
                -6.743777E-317, 0, 6.444211814759397, 1.6062400544091361E+221);
            PathInside(b, "case 3");
        }

        // Randomized over magnitudes from subnormal to 1e308: the segment is drawn when it meets the ranges (an exact
        // separating-axis test on the doubles as integers) and only then, and what is drawn stays in the plot.
        public void SvgChart_FarSegments_DrawnWhenTheyMeetTheRanges()
        {
            var rng = new Random(245);
            double Any() => (rng.Next(2) == 0 ? -1 : 1) * Math.Pow(10, rng.NextDouble() * 620 - 310) * (1 + rng.NextDouble());
            int drawn = 0;
            for (int trial = 0; trial < 3000; trial++)
            {
                double x0 = Any(), x1 = Any(), y0 = Any(), y1 = Any();
                if (x0 == x1 || y0 == y1) continue;
                if (x0 > x1) (x0, x1) = (x1, x0);
                if (y0 > y1) (y0, y1) = (y1, y0);
                // Half the trials pass the segment near the box, so that hits are common.
                double ax = Any(), ay = Any(), bx = Any(), by = Any();
                if (trial % 2 == 0) { double cx = x0 / 2 + x1 / 2, cy = y0 / 2 + y1 / 2; bx = 2 * cx - ax; by = 2 * cy - ay; }
                if (new[] { x0, x1, y0, y1, ax, ay, bx, by }.Any(double.IsInfinity)) continue;
                string what = $"trial {trial}: ({ax:R}, {ay:R})-({bx:R}, {by:R}) on [{x0:R}, {x1:R}] x [{y0:R}, {y1:R}]";
                string svg = Segment(ax, ay, bx, by, x0, x1, y0, y1);
                // Drawn when it meets the ranges; not drawn when it misses them by more than a billionth of their span (a
                // point 1e-200 px outside the frame rounds onto its edge, as any pixel position does).
                bool hit = Crosses(ax, ay, bx, by, x0, x1, y0, y1);
                double sx = (x1 / 2 - x0 / 2) * 2e-9, sy = (y1 / 2 - y0 / 2) * 2e-9;
                bool near = Crosses(ax, ay, bx, by, x0 - sx, x1 + sx, y0 - sy, y1 + sy);
                bool isDrawn = SeriesPath(svg) != null;
                Check.True(!hit || isDrawn, what + ": meets the ranges, not drawn");
                Check.True(isDrawn == false || near, what + ": misses the ranges, drawn");
                PathInside(svg, what);
                OnTheLine(svg, ax, ay, bx, by, x0, x1, y0, y1, what);
                if (hit) drawn++;
            }
            Check.True(drawn > 500, "drawn " + drawn);
        }

        // Every drawn point lies on the segment's line, within 1/8192 of the plot's size (its SVG numbers are rounded to
        // thousandths of a pixel). Worked exactly: with u = (x - XMin) / (XMax - XMin) and v likewise, the drawn point's
        // distance from the line in (u, v) is C / (2^1074 · sqrt(DX²·SY² + DY²·SX²)), all integers in units of 2^-1074.
        private static void OnTheLine(string svg, double ax, double ay, double bx, double by, double x0, double x1, double y0, double y1, string what)
        {
            string? d = SeriesPath(svg);
            if (d is null) return;
            var r = PlotRect(svg);
            var nums = Regex.Matches(d, @"-?[0-9.]+(?:[eE][-+]?[0-9]+)?").Cast<Match>()
                .Select(m => double.Parse(m.Value, CultureInfo.InvariantCulture)).ToArray();
            BigInteger AX = Exact(ax), AY = Exact(ay), DX = Exact(bx) - AX, DY = Exact(by) - AY;
            BigInteger X0 = Exact(x0), Y0 = Exact(y0), SX = Exact(x1) - X0, SY = Exact(y1) - Y0;
            BigInteger bound = (DX * DX * SY * SY + DY * DY * SX * SX) << 2148;
            for (int i = 0; i + 1 < nums.Length; i += 2)
            {
                double u = (nums[i] - r.L) / (r.R - r.L), v = (r.B - nums[i + 1]) / (r.B - r.T);
                BigInteger c = (Exact(u) * SX - ((AX - X0) << 1074)) * DY - (Exact(v) * SY - ((AY - Y0) << 1074)) * DX;
                Check.True((c * c) << 26 <= bound, $"{what}: ({nums[i]}, {nums[i + 1]}) is off the line in {d}");
            }
        }

        // v × 2^1074 exactly.
        private static BigInteger Exact(double v)
        {
            long bits = BitConverter.DoubleToInt64Bits(v);
            int e = (int)((bits >> 52) & 0x7FF);
            long m = bits & 0xFFFFFFFFFFFFFL;
            if (e == 0) e = 1; else m |= 1L << 52;
            BigInteger r = new BigInteger(m) << (e - 1);
            return bits < 0 ? -r : r;
        }

        // Does the closed segment meet the closed box? Its bounding box must overlap, and the box's corners must not all
        // lie strictly on one side of its line.
        private static bool Crosses(double ax, double ay, double bx, double by, double x0, double x1, double y0, double y1)
        {
            BigInteger AX = Exact(ax), AY = Exact(ay), BX = Exact(bx), BY = Exact(by);
            BigInteger X0 = Exact(x0), X1 = Exact(x1), Y0 = Exact(y0), Y1 = Exact(y1);
            if (BigInteger.Max(AX, BX) < X0 || BigInteger.Min(AX, BX) > X1 || BigInteger.Max(AY, BY) < Y0 || BigInteger.Min(AY, BY) > Y1) return false;
            int Side(BigInteger px, BigInteger py) => ((BX - AX) * (py - AY) - (BY - AY) * (px - AX)).Sign;
            int[] s = { Side(X0, Y0), Side(X0, Y1), Side(X1, Y0), Side(X1, Y1) };
            return !(s.All(v => v > 0) || s.All(v => v < 0));
        }

        // ---------- One explicit limit at ±double.MaxValue ----------

        // A limit at ±MaxValue could not open past itself, so the range stayed MaxValue..MaxValue (flat) and data wholly on
        // the other side was drawn on the centre line. It is drawn as for any limit past the data: not at all. The
        // reference is the same chart with the limit at ±1e308, which opens normally.
        public void Rasters_OneLimitAtMaxValue_DrawAsALimitPastTheData()
        {
            double[] data = { 0, 1, 2, 3, 4 };
            foreach (double sign in new[] { 1.0, -1.0 })
            {
                bool min = sign > 0;
                double at = sign * double.MaxValue, near = sign * 1e308;

                ImageBuffer Box(double v) => BoxPlot.Render(80, 80, new IReadOnlyList<double>[] { data },
                    min ? new BoxPlotOptions { Min = v } : new BoxPlotOptions { Max = v });
                Same(Box(near), Box(at), "BoxPlot " + at);

                ImageBuffer Band(double v) => BandChart.Render(80, 80, data, data.Select(d => d + 1).ToArray(), data,
                    min ? new BandOptions { Min = v } : new BandOptions { Max = v });
                Same(Band(near), Band(at), "BandChart " + at);

                ImageBuffer Err(double v) => ErrorBarChart.Render(80, 80, data, data, data.Select(_ => 0.5).ToArray(),
                    min ? new ErrorBarOptions { MinY = v } : new ErrorBarOptions { MaxY = v });
                Same(Err(near), Err(at), "ErrorBarChart y " + at);
                ImageBuffer ErrX(double v) => ErrorBarChart.Render(80, 80, data, data, data.Select(_ => 0.5).ToArray(),
                    min ? new ErrorBarOptions { MinX = v } : new ErrorBarOptions { MaxX = v });
                Same(ErrX(near), ErrX(at), "ErrorBarChart x " + at);

                var series = new[] { new Series(data, Ink, PlotStyle.Line, data), new Series(data, Ink, PlotStyle.Scatter, data) };
                ImageBuffer Line(double v) => LinePlot.Render(80, 80, series, min ? new PlotOptions { MinY = v } : new PlotOptions { MaxY = v });
                Same(Line(near), Line(at), "LinePlot y " + at);
                ImageBuffer LineX(double v) => LinePlot.Render(80, 80, series, min ? new PlotOptions { MinX = v } : new PlotOptions { MaxX = v });
                Same(LineX(near), LineX(at), "LinePlot x " + at);
            }
        }

        private static void Same(ImageBuffer expected, ImageBuffer actual, string what)
        {
            for (int y = 0; y < expected.Height; y++)
                for (int x = 0; x < expected.Width; x++)
                    Check.Equal(expected.GetPixel(x, y), actual.GetPixel(x, y), $"{what}: pixel ({x}, {y})");
        }

        public void SvgChart_OneLimitAtMaxValue_DrawsNoSeries()
        {
            double[] data = { 0, 1, 2, 3, 4 };
            var series = new[] { new Series(data, Ink, PlotStyle.Line, data) };
            Check.Null(SeriesPath(SvgChart.Render(series, new SvgChartOptions { YMin = double.MaxValue })), "YMin = MaxValue");
            Check.Null(SeriesPath(SvgChart.Render(series, new SvgChartOptions { XMax = -double.MaxValue })), "XMax = -MaxValue");
            // The near limit draws nothing either: the reference.
            Check.Null(SeriesPath(SvgChart.Render(series, new SvgChartOptions { YMin = 1e308 })), "YMin = 1e308");
        }

        // On a log axis the limit at the bottom: YMax = 5e-324 opened to 5e-324 / 10 = 0 and threw for a non-positive limit.
        public void SvgChart_LogAxisMaxAtTheSmallestDouble_DrawsNoSeries()
        {
            double[] data = { 1, 2, 3, 4, 5 };
            var series = new[] { new Series(data, Ink, PlotStyle.Line, data) };
            foreach (double v in new[] { double.Epsilon, 2 * double.Epsilon, 1e-320 })
            {
                string svg = SvgChart.Render(series, new SvgChartOptions { YAxis = AxisKind.Log, YMax = v });
                Check.Null(SeriesPath(svg), "YMax = " + v.ToString("R", CultureInfo.InvariantCulture));
            }
            Check.Null(SeriesPath(SvgChart.Render(series, new SvgChartOptions { YAxis = AxisKind.Log, YMin = double.MaxValue })), "YMin = MaxValue");
            // A non-positive explicit limit is still refused.
            Check.Equal("options", Check.Throws<ArgumentOutOfRangeException>(
                () => SvgChart.Render(series, new SvgChartOptions { YAxis = AxisKind.Log, YMax = 0 })).ParamName);
        }

        // ---------- SvgChart: log-axis tick count ----------

        // The tick labels of each axis: x labels are centred under the plot, y labels end left of it.
        private static (int X, int Y) TickLabels(string svg)
        {
            var texts = XElement.Parse(svg).Descendants().Where(e => e.Name.LocalName == "text").ToList();
            return (texts.Count(t => (string?)t.Attribute("text-anchor") == "middle"), texts.Count(t => (string?)t.Attribute("text-anchor") == "end"));
        }

        // Log10 takes no tick count, so MaxXTicks and MaxYTicks were ignored on a log axis: 1e-300..1e300 with
        // MaxXTicks = 3 drew 601 decade labels.
        public void SvgChart_LogAxis_KeepsToMaxTicks()
        {
            var rng = new Random(2450);
            for (int trial = 0; trial < 300; trial++)
            {
                double lo = Math.Pow(10, rng.NextDouble() * 600 - 300), hi = lo * Math.Pow(10, rng.NextDouble() * 300);
                if (double.IsInfinity(hi)) continue;
                int mx = rng.Next(2, 12), my = rng.Next(2, 12);
                bool tight = trial % 3 == 0;
                var series = new[] { new Series(new[] { lo, hi }, Ink, PlotStyle.Line, new[] { lo, hi }) };
                var o = new SvgChartOptions { XAxis = AxisKind.Log, YAxis = AxisKind.Log, MaxXTicks = mx, MaxYTicks = my };
                if (tight) { o.XMin = lo; o.XMax = hi; o.YMin = lo; o.YMax = hi; }
                var (x, y) = TickLabels(SvgChart.Render(series, o));
                string what = $"{lo:R}..{hi:R}, max {mx} x {my}, tight {tight}";
                Check.True(x >= 1 && x <= mx, what + ": x labels " + x);
                Check.True(y >= 1 && y <= my, what + ": y labels " + y);
            }
            var wide = new[] { new Series(new[] { 1e-300, 1e300 }, Ink, PlotStyle.Line, new[] { 1e-300, 1e300 }) };
            Check.Equal(3, TickLabels(SvgChart.Render(wide, new SvgChartOptions { XAxis = AxisKind.Log, MaxXTicks = 3 })).X);
        }

        // ---------- Annotations: a band label near the right edge ----------

        // The label of a band starting within about 6 px of the plot's right edge had room ≤ 0, which sets no limit, so it
        // ran off the chart. Randomized: every band label lies inside the plot.
        public void Annotations_BandLabel_StaysInThePlot()
        {
            var rng = new Random(2451);
            var frame = new PlotFrame(40, 20, 560, 300, 0, 10, 0, 1);
            for (int trial = 0; trial < 2000; trial++)
            {
                double a = rng.NextDouble() * 10, b = Math.Min(10, a + rng.NextDouble() * (trial % 2 == 0 ? 0.2 : 10));
                if (trial % 5 == 0) { a = 10 - rng.NextDouble() * 0.15; b = 10; }
                string label = new string('W', rng.Next(1, 60));
                string svg = new Annotations().VerticalBand(a, b, label).ToSvg(frame);
                XElement t = XElement.Parse("<svg>" + svg + "</svg>").Descendants().First(e => e.Name.LocalName == "text");
                double x = double.Parse((string)t.Attribute("x")!, CultureInfo.InvariantCulture);
                double w = t.Attribute("textLength") is XAttribute len ? double.Parse(len.Value, CultureInfo.InvariantCulture)
                    : SvgUtils.EstimateTextWidth(label, 11);
                bool end = (string?)t.Attribute("text-anchor") == "end";
                double from = end ? x - w : x, to = end ? x : x + w;
                Check.True(from >= frame.Left - 1e-9 && to <= frame.Left + frame.Width + 1e-9,
                    $"band {a:R}..{b:R}, {label.Length} characters: [{from}, {to}]");
            }
        }

        // ---------- ImageBuffer / LinePlot: half-pixel ends ----------

        // A line's end columns rounded half to even, its marker's (and Annotations') half away from zero: a line ending at
        // x = 24.5 stopped at column 24 and its marker sat in column 25. Randomized over half-pixel ends.
        public void DrawLineClipped_HalfPixelEnds_RoundAwayFromZero()
        {
            var rng = new Random(2452);
            for (int trial = 0; trial < 2000; trial++)
            {
                var img = new ImageBuffer(60, 10, Rgba.White);
                double a = rng.Next(0, 119) / 2.0, b = rng.Next(0, 119) / 2.0;
                if (a == b) continue;
                img.DrawLineClipped(a, 5, b, 5, Ink, 0, 0, 59, 9);
                int lo = (int)Math.Round(Math.Min(a, b), MidpointRounding.AwayFromZero), hi = (int)Math.Round(Math.Max(a, b), MidpointRounding.AwayFromZero);
                for (int x = 0; x < 60; x++)
                    Check.Equal(x >= lo && x <= hi, img.GetPixel(x, 5) == Ink, $"{a}..{b}: column {x}");
            }
            // An end cut by the rectangle's top edge at a half column rounds the same way (slope 1/4, so it crosses the
            // top at x = c + 0.5, from where the line is on rows 0 and 1).
            foreach (int c in new[] { 0, 1, 20, 21 })
            {
                var img = new ImageBuffer(60, 10, Rgba.White);
                img.DrawLineClipped(c + 0.5 - 4, -1, c + 0.5 + 4, 1, Ink, -10, 0, 59, 9);
                Check.Equal(false, img.GetPixel(c, 0) == Ink, $"cut at {c + 0.5}: column {c}");
                Check.Equal(true, img.GetPixel(c + 1, 0) == Ink, $"cut at {c + 0.5}: column {c + 1}");
            }
        }

        public void LinePlot_LineEnd_IsItsMarkersCentreColumn()
        {
            var rng = new Random(2453);
            var marker = new Rgba(10, 160, 20);
            for (int trial = 0; trial < 500; trial++)
            {
                int w = rng.Next(30, 120);
                // Margin 10 and x in [0, 100]: the plot is w − 20 px wide, so x maps to 10 + x·(w − 21)/100 or so; pick
                // the x that lands on a half pixel from the frame itself.
                var probe = new[] { new Series(new[] { 0.5, 0.5 }, Ink, PlotStyle.Line, new[] { 0.0, 100 }) };
                var opts = new PlotOptions { MinX = 0, MaxX = 100, MinY = 0, MaxY = 1, DrawFrame = false };
                PlotFrame f = LinePlot.Frame(w, 40, probe, opts);
                double px = Math.Floor(f.Left + rng.NextDouble() * (f.Width - 2)) + 1.5;
                double x = (px - f.Left) / f.Width * 100;
                if (f.MapX(x) != px) continue;                             // not exactly a half pixel
                // The marker's centre column, and the line alone: its last column must be that one.
                int centre = (int)Math.Round(px, MidpointRounding.AwayFromZero);
                int lineRow = (int)Math.Round(f.MapY(0.5), MidpointRounding.AwayFromZero);
                ImageBuffer dot = LinePlot.Render(w, 40, new[] { new Series(new[] { 0.5 }, marker, PlotStyle.Scatter, new[] { x }) }, opts);
                Check.Equal(marker, dot.GetPixel(centre, lineRow), $"w {w}, px {px}: marker centre");
                Check.False(dot.GetPixel(centre + 2, lineRow) == marker || dot.GetPixel(centre - 2, lineRow) == marker, $"w {w}, px {px}: marker 3 wide");
                ImageBuffer line = LinePlot.Render(w, 40, new[] { new Series(new[] { 0.5, 0.5 }, Ink, PlotStyle.Line, new[] { 0.0, x }) }, opts);
                int last = Enumerable.Range(0, w).Last(c => line.GetPixel(c, lineRow) == Ink);
                Check.Equal(centre, last, $"w {w}, px {px}: the line's last column");
            }
        }

        // ---------- FormatSeconds and FormatTime: rounded once, exactly ----------

        // |v| exactly as a decimal: digits × 10^−scale.
        private static (BigInteger Digits, int Scale) ExactDecimal(double v)
        {
            long bits = BitConverter.DoubleToInt64Bits(Math.Abs(v));
            int e = (int)((bits >> 52) & 0x7FF);
            long m = bits & 0xFFFFFFFFFFFFFL;
            if (e == 0) e = 1; else m |= 1L << 52;
            e -= 1075;
            return e >= 0 ? (new BigInteger(m) << e, 0) : (m * BigInteger.Pow(5, -e), -e);
        }

        // |v| × 10^k written with three decimals, halves away from zero, by cutting its exact decimal digits; trailing
        // zeros dropped as "0.###" drops them.
        private static string Three(double v, int k)
        {
            var (digits, scale) = ExactDecimal(v);
            scale -= k;
            string s = digits.ToString(CultureInfo.InvariantCulture);
            BigInteger kept;
            if (scale <= 3) kept = BigInteger.Parse(s + new string('0', 3 - scale), CultureInfo.InvariantCulture);
            else
            {
                int cut = scale - 3;
                string head = cut >= s.Length ? "0" : s.Substring(0, s.Length - cut);
                char next = cut > s.Length ? '0' : s[s.Length - cut];
                kept = BigInteger.Parse(head, CultureInfo.InvariantCulture) + (next >= '5' ? 1 : 0);
            }
            string t = kept.ToString(CultureInfo.InvariantCulture).PadLeft(4, '0');
            string whole = t.Substring(0, t.Length - 3), frac = t.Substring(t.Length - 3).TrimEnd('0');
            return frac.Length == 0 ? whole : whole + "." + frac;
        }

        private static string FormatSecondsReference(double v)
        {
            double a = Math.Abs(v);
            (int k, string unit) = a >= 1 ? (0, "s") : a >= 1e-3 ? (3, "ms") : a >= 1e-6 ? (6, "µs") : a >= 1e-9 ? (9, "ns") : (12, "ps");
            string label = Three(a, k);
            if (k > 0 && double.Parse(label, CultureInfo.InvariantCulture) >= 1000)
            {
                k -= 3;
                unit = unit == "ms" ? "s" : unit == "µs" ? "ms" : unit == "ns" ? "µs" : "ns";
                label = Three(a, k);
            }
            return (v < 0 ? "-" : "") + label + " " + unit;
        }

        // "0.###" rounds to 15 significant digits before its three decimals: 2.0004999999999997 read "2.001 s" and
        // 999.9994999999999 "1000 s". Randomized near the halves of the last decimal, within a few ulps.
        public void FormatSeconds_RoundsOnceExactly()
        {
            Check.Equal("2 s", TimingDiagram.FormatSeconds(2.0004999999999997));
            Check.Equal("999.999 s", TimingDiagram.FormatSeconds(999.9994999999999));
            // Rounding up to 1000 of a unit moves to the next unit.
            Check.Equal("1 s", TimingDiagram.FormatSeconds(0.9999996));
            Check.Equal("1 ms", TimingDiagram.FormatSeconds(-9.999996e-4).TrimStart('-'));
            var rng = new Random(2454);
            int[] ks = { 0, 3, 6, 9, 12 };
            for (int trial = 0; trial < 20000; trial++)
            {
                int k = ks[rng.Next(ks.Length)];
                double n = rng.Next(1000, 999999) + 0.5;                       // a half of the last decimal, in thousandths
                double v = n / 1000 / Math.Pow(10, k);
                if (k == 0 && rng.Next(2) == 0) v *= Math.Pow(10, rng.Next(0, 12));
                long bits = BitConverter.DoubleToInt64Bits(v) + rng.Next(-4, 5);
                v = BitConverter.Int64BitsToDouble(bits) * (rng.Next(2) == 0 ? 1 : -1);
                if (Math.Abs(v) >= 1e15 || Math.Abs(v) < 1e-12) continue;
                Check.Equal(FormatSecondsReference(v), TimingDiagram.FormatSeconds(v), v.ToString("R", CultureInfo.InvariantCulture));
            }
        }

        // The exponent forms, FormatSeconds' (from 1e15 s and below 1 ps) and FormatTime's (from 2^53 s), rounded once:
        // 1.2344999999999999e20 read "1.235e+20". The reference finds the exponent from the exact digits.
        public void ExponentForms_RoundOnceExactly()
        {
            string Reference(double v)
            {
                double a = Math.Abs(v);
                int p = (int)Math.Floor(Math.Log10(a));
                string m = Three(a, -p);
                if (double.Parse(m, CultureInfo.InvariantCulture) >= 10) m = Three(a, -++p);
                else if (double.Parse(m, CultureInfo.InvariantCulture) < 1) m = Three(a, -(--p));
                return (v < 0 ? "-" : "") + m + "e" + (p < 0 ? "-" : "+") + Math.Abs(p).ToString(CultureInfo.InvariantCulture);
            }
            Check.Equal("1.234e+20s", AxisTicks.FormatTime(1.2344999999999999e20, 1e21));
            // A mantissa that rounds up to 10 moves to the next exponent.
            Check.Equal("1e+21s", AxisTicks.FormatTime(9.99951e20, 1e21));
            Check.Equal("1e+21 s", TimingDiagram.FormatSeconds(9.99951e20));
            Check.Equal("1e-13 s", TimingDiagram.FormatSeconds(9.99951e-14));
            var rng = new Random(2455);
            for (int trial = 0; trial < 20000; trial++)
            {
                bool big = rng.Next(2) == 0;
                // Up to 9999.5 thousandths, which round up to the next exponent; small values from 1e-14 down, as
                // 9.9995e-13 rounds to 1 ps.
                int p = big ? rng.Next(16, 300) : -rng.Next(14, 320);
                double v = double.Parse((rng.Next(1000, 10000) + 0.5).ToString(CultureInfo.InvariantCulture) + "E" + (p - 3).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
                if (v == 0 || double.IsInfinity(v)) continue;
                v = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(v) + rng.Next(-4, 5)) * (rng.Next(2) == 0 ? 1 : -1);
                if (v == 0) continue;
                string what = v.ToString("R", CultureInfo.InvariantCulture);
                Check.Equal(Reference(v) + " s", TimingDiagram.FormatSeconds(v), what);
                if (big) Check.Equal(Reference(v) + "s", AxisTicks.FormatTime(v, 1e21), what);
            }
        }
    }
}
