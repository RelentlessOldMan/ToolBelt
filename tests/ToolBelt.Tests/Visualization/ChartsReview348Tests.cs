using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using ToolBelt.Visualization;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Visualization
{
    // Regressions from review round 348 (charts, twenty-eighth pass): each test failed before its fix.
    public sealed class ChartsReview348Tests
    {
        // ---------- BoxPlot: box centres on the exact half ----------

        // Round 347 rounded (i + 0.5)·slot half away from zero, but as a double 3.5 · (61 / 7) is a hair under 30.5: the
        // middle of 7 boxes on a 61-px plot went to column 30, not 31. Graded against the exact (2i + 1)·W / 2n in decimal.
        public void BoxPlot_BoxCentres_RoundTheExactHalfAwayFromZero()
        {
            for (int n = 1; n <= 12; n++)
                for (int plotWidth = Math.Max(20, 6 * n); plotWidth <= 140; plotWidth++)   // boxes (5 px at least) apart
                {
                    var o = new BoxPlotOptions { DrawFrame = false, Min = -5, Max = 10 * n + 5 };
                    // Each set's median on its own row, higher sets higher up.
                    var sets = Enumerable.Range(0, n).Select(i => (IReadOnlyList<double>)new[] { 10.0 * i, 10 * i + 1, 10 * i + 2 }).ToArray();
                    ImageBuffer img = BoxPlot.Render(plotWidth + 1 + 2 * o.Margin, 150, sets, o);
                    var centres = new List<(int Row, int Centre)>();
                    for (int y = 0; y < img.Height; y++)
                    {
                        int x0 = -1, x1 = -1;
                        for (int x = 0; x < img.Width; x++)
                            if (img.GetPixel(x, y).Equals(o.MedianColor)) { if (x0 < 0) x0 = x; x1 = x; }
                        // A median line clipped at the plot's edge is not centred on its box: graded only when whole.
                        if (x0 >= 0) centres.Add((y, x0 > o.Margin && x1 < o.Margin + plotWidth ? (x0 + x1) / 2 : -1));
                    }
                    Check.Equal(n, centres.Count, $"{n} sets on {plotWidth} px: median rows");
                    centres.Sort((a, b) => b.Row.CompareTo(a.Row));
                    for (int i = 0; i < n; i++)
                    {
                        int expected = o.Margin + (int)Math.Round((decimal)(2 * i + 1) * plotWidth / (2 * n), MidpointRounding.AwayFromZero);
                        if (centres[i].Centre >= 0) Check.Equal(expected, centres[i].Centre, $"{n} sets on {plotWidth} px: box {i}");
                    }
                }
        }

        // ---------- Colormap: a narrow segment magnifies the fraction's error ----------

        // The exact settling ran only within 1e-9 of a half, but g = (fraction − prev) / (f − prev) magnifies the
        // fraction's ulp-sized error by 1 / (f − prev): in a 1e-7 wide segment, 43.90000505 on 13.6 … 114.6 is exactly
        // 3.2e-9 above 127.5 and came out 127. Graded against the exact rational interpolation.
        public void Colormap_NarrowSegment_ChannelsMatchTheExactRatio()
        {
            var maps = new[]
            {
                new[] { (0.0, Rgba.Black), (0.3, Rgba.Black), (0.3 + 1e-7, Rgba.White), (1.0, Rgba.White) },
                new[] { (0.0, new Rgba(0, 255, 0)), (0.5, new Rgba(10, 200, 0)), (0.5 + 1e-9, new Rgba(250, 0, 255)), (1.0, new Rgba(255, 0, 255)) },
                new[] { (0.0, Rgba.White), (1e-6, Rgba.Black), (1.0, Rgba.Black) },
            };
            var rng = new Random(3481);
            Check.Equal(new Rgba(128, 128, 128), new Colormap(maps[0]).MapBetween(43.90000505, 13.6, 114.6));
            foreach (var stops in maps)
            {
                var map = new Colormap(stops);
                // Values in and either side of the narrowest segment.
                int k = Enumerable.Range(1, stops.Length - 1).OrderBy(j => stops[j].Item1 - stops[j - 1].Item1).First();
                double w = stops[k].Item1 - stops[k - 1].Item1;
                double lo = Math.Max(0, stops[k - 1].Item1 - w), hi = stops[k].Item1 + w;
                for (int trial = 0; trial < 60000; trial++)
                {
                    double mn = Math.Round(rng.NextDouble() * 200 - 100, 2), mx = mn + Math.Round(1 + rng.NextDouble() * 200, 2);
                    double v = mn + (lo + rng.NextDouble() * (hi - lo)) * (mx - mn);
                    if (trial % 2 == 0) v = Math.Round(v, 8);
                    if (!(v > mn && v < mx)) continue;
                    BigInteger num = (Scaled(v) - Scaled(mn)) << 1074, den = Scaled(mx) - Scaled(mn);
                    Check.Equal(Exact(stops, num, den), map.MapBetween(v, mn, mx), $"MapBetween({v:R}, {mn:R}, {mx:R})");
                    double x = lo + rng.NextDouble() * (hi - lo);
                    Check.Equal(Exact(stops, Scaled(x), BigInteger.One), map.MapFraction(x), $"MapFraction({x:R})");
                }
            }
        }

        // ---------- TimingDiagram: tick labels do not collide ----------

        // A tick was given 90 px, but epoch-second labels ("4175100000 s") are about 70 and the offsets wider still, and the
        // last label, anchored at its end, ran back over its neighbour: 31 of 1,239 random windows overlapped.
        public void TimingDiagram_TickLabels_DoNotOverlap()
        {
            var windows = new List<(double, double, double)>
            {
                (4174741953.2270837, 4175159427.422406, 900), (-180384086761802.47, -180203702675040.66, 900),
                (4313682424516269.5, 4313725561340514.5, 900), (1.7e9, 1.7e9 + 400000, 900), (0, 10, 900),
            };
            var rng = new Random(3482);
            for (int i = 0; i < 400; i++)
            {
                double t0 = (rng.Next(2) == 0 ? -1 : 1) * Math.Pow(10, rng.NextDouble() * 16);
                double t1 = t0 + Math.Abs(t0) * Math.Pow(10, -rng.NextDouble() * 8);
                windows.Add((t0, t1, 130 + rng.Next(1500)));
            }
            var tick = new Regex("<text x=@([^@]+)@ y=@[^@]+@ text-anchor=@(start|middle|end)@>([^<]*)</text>".Replace('@', '"'));
            var tickMark = new Regex(@"<line x1=@([^@]+)@ y1=@([^@]+)@ x2=@\1@ y2=@([^@]+)@ stroke=@#444@/>".Replace('@', '"'));
            foreach (var (t0, t1, width) in windows)
            {
                if (!(t1 > t0)) continue;
                var o = new TimingDiagramOptions { Start = t0, End = t1, Width = width };
                string svg = TimingDiagram.RenderSvg(new[] { TimingSignal.Digital("d", new (double, bool?)[] { (t0, false), ((t0 + t1) / 2, true) }) }, o);
                var spans = tick.Matches(svg).Cast<Match>().Select(m =>
                {
                    double x = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                    double lw = SvgUtils.EstimateTextWidth(m.Groups[3].Value, 11);
                    double start = m.Groups[2].Value == "end" ? x - lw : m.Groups[2].Value == "start" ? x : x - lw / 2;
                    return (Start: start, End: start + lw, Text: m.Groups[3].Value);
                }).ToList();
                // On a plot wide enough, fewer ticks are asked for until every one is labelled; only a narrow one leaves a label off.
                int tickMarks = tickMark.Matches(svg).Cast<Match>().Count(m =>
                    double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) - double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) == 4);
                if (width >= 900) Check.Equal(tickMarks, spans.Count, $"[{t0:R}, {t1:R}] at {width}: labelled ticks");
                Check.True(spans.Count >= 1, $"[{t0:R}, {t1:R}] at {width}: no tick labels");
                for (int k = 1; k < spans.Count; k++)
                    Check.True(spans[k].Start >= spans[k - 1].End + 4 - 1e-9, $"[{t0:R}, {t1:R}] at {width}: {spans[k - 1].Text} ends at {spans[k - 1].End}, {spans[k].Text} starts at {spans[k].Start}");
            }

            // Thinning steps down to the count it got, not one at a time: a wide plot with wide labels stays quick.
            int calls = 0;
            var wide = new TimingDiagramOptions { Start = 0, End = 1e6, Width = 1e6, FormatTime = v => { calls++; return v.ToString("R", CultureInfo.InvariantCulture) + new string('x', 30); } };
            TimingDiagram.RenderSvg(new[] { TimingSignal.Digital("d", new (double, bool?)[] { (0, false), (5e5, true) }) }, wide);
            Check.True(calls < CallBound, $"{calls} FormatTime calls");
        }

        private const int CallBound = 50000; // about 7,000 with the fix

        // ---------- MultiPanel: a panel too small points at PanelWidth/PanelHeight ----------

        // Each panel's Width and Height are overwritten with PanelWidth and PanelHeight, but a panel too small for its labels
        // failed advising to "increase Width/Height", which does nothing. It still names "panels" and the panel: the panel's
        // own FontSize can be at fault too.
        public void MultiPanel_PanelTooSmall_PointsAtPanelWidthAndHeight()
        {
            var series = new[] { new Series(new[] { 1.0, 2, 3 }, Rgba.Black) };
            foreach (var panelOptions in new[] { new SvgChartOptions { Title = "t", XLabel = "x" }, new SvgChartOptions { Width = 5000, Height = 5000 } })
            {
                var e = Check.Throws<ArgumentException>(() => MultiPanel.RenderSvg(new[] { new ChartPanel(series, panelOptions) },
                    new MultiPanelOptions { PanelWidth = 30, PanelHeight = 30 }));
                Check.Equal("panels", e.ParamName);
                Check.True(e.Message.StartsWith("Panel 0: ", StringComparison.Ordinal) && e.Message.Contains("PanelWidth/PanelHeight")
                    && !e.Message.Contains("increase Width/Height"), e.Message);
            }
        }

        // The color at position num/den (in units of 2^-1074), each channel rounded half away from zero. Strictly increasing
        // stops: near a boundary both segments give about the stop's own (integer) channel, so the choice cannot matter.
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
                    BigInteger t2 = 2 * (a * w + (b - a) * off) + w; // 2·(a + (b − a)·off/w)·w + w, floored over 2w
                    BigInteger q = BigInteger.Divide(t2, 2 * w);
                    if (t2.Sign < 0 && q * 2 * w != t2) q -= 1;
                    return (byte)(q < 0 ? 0 : q > 255 ? 255 : (int)q);
                }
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
    }
}
