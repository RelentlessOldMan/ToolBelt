using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.RegularExpressions;
using ToolBelt.Visualization;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Visualization
{
    // Regressions from review round 344 (charts, twenty-fourth pass): each test failed before its fix.
    public sealed class ChartsReview344Tests
    {
        private static Series Line(string? name = null) => new Series(new[] { 1.0, 2, 3 }, Rgba.Black, name: name);

        // ---------- MultiPanel: a panel's own errors name "panels" and the panel ----------

        // A null series in a panel failed inside SvgChart as ParamName "series" ("Series 0 is null."), and a panel's bad
        // options as "options", the name of the figure's own options: neither said which panel. Both layout passes (the
        // shared-range pass and the margin pass) and every entry point name "panels" and the panel.
        public void MultiPanel_PanelErrors_NamePanelsAndThePanel()
        {
            foreach (bool share in new[] { false, true })
            {
                var figure = new MultiPanelOptions { ShareX = share, ShareY = share };
                var nullSeries = new[] { new ChartPanel(new[] { Line() }), new ChartPanel(new Series[] { Line(), null! }) };
                foreach (Action call in new Action[]
                {
                    () => MultiPanel.RenderSvg(nullSeries, figure),
                    () => MultiPanel.RenderSvgElement(nullSeries, figure),
                    () => MultiPanel.Layout(nullSeries, figure),
                })
                {
                    var ex = Check.Throws<ArgumentException>(call, $"share {share}");
                    Check.Equal("panels", ex.ParamName, $"share {share}");
                    Check.True(ex.Message.Contains("Panel 1") && ex.Message.Contains("Series 1 is null"), ex.Message);
                }

                foreach (SvgChartOptions bad in new[]
                {
                    new SvgChartOptions { FontSize = -1 },
                    new SvgChartOptions { FontSize = 1.7e308 },
                    new SvgChartOptions { MaxXTicks = 1 },
                    new SvgChartOptions { XMin = 2, XMax = 1 },
                    new SvgChartOptions { FontFamily = null! },
                })
                {
                    var panels = new[] { new ChartPanel(new[] { Line() }), new ChartPanel(new[] { Line() }), new ChartPanel(new[] { Line() }, bad) };
                    var ex = Check.Throws<ArgumentException>(() => MultiPanel.RenderSvg(panels, figure), $"share {share}");
                    Check.Equal("panels", ex.ParamName, $"share {share}: {ex.Message}");
                    Check.True(ex.Message.StartsWith("Panel 2: ", StringComparison.Ordinal) && !ex.Message.Contains("Parameter 'options'")
                        && !ex.Message.Contains("Parameter name: options"), ex.Message);
                }
                // An out-of-range option stays an ArgumentOutOfRangeException.
                var range = Check.Throws<ArgumentOutOfRangeException>(
                    () => MultiPanel.Layout(new[] { new ChartPanel(new[] { Line() }, new SvgChartOptions { FontSize = double.NaN }) }, figure));
                Check.Equal("panels", range.ParamName);
            }

            // The figure's own options still name "options".
            var own = Check.Throws<ArgumentOutOfRangeException>(
                () => MultiPanel.RenderSvg(new[] { new ChartPanel(new[] { Line() }) }, new MultiPanelOptions { FontSize = -1 }));
            Check.Equal("options", own.ParamName);
        }

        // A figure title too wide for the double range at a huge (finite) font size threw, naming "fontSize", from
        // SvgUtils.FitWidth: it is squeezed to the figure's width like any other long title.
        public void MultiPanel_HugeTitleFont_IsSqueezed()
        {
            string svg = MultiPanel.RenderSvg(new[] { new ChartPanel(new[] { Line() }) },
                new MultiPanelOptions { FontSize = 1e308, Title = new string('W', 40) });
            Check.True(svg.Contains("textLength=\""), "the title is squeezed");
        }

        // ---------- SvgChart, Waterfall: a huge font size names "options" ----------

        // A finite FontSize near double.MaxValue made a label's width ∞ inside SvgUtils.EstimateTextWidth, which threw
        // ParamName "fontSize", a parameter the caller never passed. The label is as wide as ∞ and the chart too small
        // for it, which is the options' fault.
        public void HugeFontSize_NamesOptions()
        {
            var chart = Check.Throws<ArgumentException>(() => SvgChart.Render(new[] { Line("n") },
                new SvgChartOptions { FontSize = 1.7e308, Width = 1.7e308, Height = 1.7e308, Title = "t", XLabel = "x", YLabel = "y" }));
            Check.Equal("options", chart.ParamName, chart.Message);
            var layout = Check.Throws<ArgumentException>(() => SvgChart.Layout(new[] { Line() },
                new SvgChartOptions { FontSize = 1.7e308, Width = 1.7e308, Height = 1.7e308 }));
            Check.Equal("options", layout.ParamName, layout.Message);

            var data = new double[,] { { 1, 2 }, { 3, 4 } };
            foreach (double fs in new[] { 1e308, 1.7e308, double.MaxValue })
            {
                var o = new WaterfallOptions { FontSize = fs };
                foreach (Action call in new Action[] { () => Waterfall.RenderSvg(data, o), () => Waterfall.Layout(data, o) })
                {
                    var ex = Check.Throws<ArgumentException>(call, $"FontSize {fs:R}");
                    Check.Equal("options", ex.ParamName, ex.Message);
                }
                Check.Equal(2, Waterfall.RenderImage(data, o).Height, "the raster has no text");
            }
            // Short time labels ("0s") that fit and long color-scale labels ("-0.00015") that do not.
            var small = new double[,] { { -1e-4, -1.5e-4 }, { -1.2e-4, -1.4e-4 } };
            var scale = Check.Throws<ArgumentException>(() => Waterfall.RenderSvg(small, new WaterfallOptions { FontSize = 1e308 }));
            Check.Equal("options", scale.ParamName, scale.Message);
        }

        // With room for the margins, a long title, legend name or annotation label at a huge font size still threw
        // "fontSize" while drawing. Each is squeezed to its room.
        public void SvgChart_HugeFontSize_LongTextIsSqueezed()
        {
            var notes = new Annotations()
                .HorizontalLine(2, new string('W', 30))
                .VerticalLine(2, new string('W', 30))
                .HorizontalBand(1.5, 2.5, new string('W', 30))
                .Callout(2, 2, new string('W', 30));
            var o = new SvgChartOptions
            {
                FontSize = 1e307, Width = 1.7e308, Height = 1.7e308, ShowXTickLabels = false, ShowYTickLabels = false,
                Title = new string('W', 60), Annotations = notes,
            };
            string svg = SvgChart.Render(new[] { Line(new string('W', 60)) }, o);
            Check.True(svg.Contains("textLength=\""), "long text is squeezed");

            // A legend with room for one row shows only "+2 more", whose width passes the double range though the names'
            // do not.
            string more = SvgChart.Render(new[] { Line("a"), Line("b") },
                new SvgChartOptions { FontSize = 1e308, Width = 1.7e308, Height = 1.7e308, ShowXTickLabels = false, ShowYTickLabels = false });
            Check.True(more.Contains("+2 more"), "the legend shows the overflow row");

            // Annotations.ToSvg on its own, at a font size whose label widths pass the double range.
            string direct = notes.ToSvg(new PlotFrame(0, 0, 1e308, 1e308, 0, 4, 0, 4), 1e308);
            Check.True(direct.Contains("textLength=\""), "annotation labels are squeezed");

            // FitWidth squeezes text whose estimate passes the double range; EstimateTextWidth itself still refuses it.
            Check.True(SvgUtils.FitWidth(new string('W', 10), 1e308, 100).Contains("textLength=\"100\""));
            Check.True(SvgUtils.FitWidth(new string('W', 10), 1e308, 100, bold: true).Contains("textLength=\"100\""));
            Check.Equal("", SvgUtils.FitWidth(new string('W', 10), 1e308, 0));
            Check.Equal("fontSize", Check.Throws<ArgumentOutOfRangeException>(() => SvgUtils.FitWidth("W", double.PositiveInfinity, 100)).ParamName);
            Check.Equal("fontSize", Check.Throws<ArgumentOutOfRangeException>(() => SvgUtils.EstimateTextWidth(new string('W', 10), 1e308)).ParamName);
        }

        // ---------- ScatterMatrix: the r label at an exact midpoint ----------

        // Pearson's r lands a few ulps below an exact midpoint, so the label, rounded half away from zero on the double,
        // rounded toward zero: an exact r = 3/8 read "r = 0.37". Graded against the exact label over random small-integer
        // data (found by search, as the reviewer found these), scaled by powers of two so subnormal and huge values count.
        public void ScatterMatrix_CorrelationLabel_RoundsExactMidpointsAway()
        {
            Check.Equal("0.38", Label(new double[] { 3, 5, 3, 3, 4 }, new double[] { 2, 6, 4, 3, 0 }));
            Check.Equal("-0.88", Label(new double[] { 3, 0, 4, 6, 7 }, new double[] { 4, 7, 3, 1, 3 }));
            Check.Equal("0.07", Label(new double[] { 1, 8, 1, 0, 9, 7 }, new double[] { 4, 7, 1, 6, 0, 8 }));
            // r = −0.0016 reads "0.00", unsigned.
            Check.Equal("0.00", Label(new double[] { 9, 7, 7, 2, 6, 0, 3, 1, 0 }, new double[] { 5, 5, 5, 9, 4, 0, 3, 5, 8 }));

            var rng = new Random(3441);
            int midpoints = 0;
            for (int t = 0; t < 200000; t++)
            {
                int n = 3 + rng.Next(5);
                var x = new double[n]; var y = new double[n];
                double sx = Math.Pow(2, new[] { 0, -1070, 1000, -30 }[rng.Next(4)]), sy = Math.Pow(2, new[] { 0, -1060, 990, 7 }[rng.Next(4)]);
                for (int i = 0; i < n; i++) { x[i] = (rng.Next(10) - 3) * sx; y[i] = (rng.Next(10) - 3) * sy; }
                if (rng.Next(8) == 0) x[rng.Next(n)] = double.NaN;
                (string expected, bool midpoint) = ExactLabel(x, y, sx, sy);
                if (expected is null) continue;                    // no variance: no label
                if (midpoint) midpoints++;
                else if (t % 50 != 0) continue;                      // every midpoint, and a sample of the rest
                Check.Equal(expected, Label(x, y), $"trial {t}: x = [{string.Join(", ", x)}], y = [{string.Join(", ", y)}]");
            }
            Check.True(midpoints >= 50, $"the trials reach exact midpoints ({midpoints})");
        }

        private static string Label(double[] x, double[] y)
        {
            string svg = ScatterMatrix.RenderSvg(new[] { "x", "y" }, new IReadOnlyList<double>[] { x, y });
            return Regex.Match(svg, "r = ([-0-9.]+)<").Groups[1].Value;
        }

        // The label by search: the largest k with |r| ≥ (2k − 1) / 200 on exact integer sums (each column is integers
        // times its power of two, which r ignores), and whether r is exactly a midpoint.
        private static (string Label, bool Midpoint) ExactLabel(double[] x, double[] y, double sx, double sy)
        {
            var xs = new List<BigInteger>(); var ys = new List<BigInteger>();
            for (int i = 0; i < x.Length; i++)
                if (!double.IsNaN(x[i])) { xs.Add(new BigInteger(x[i] / sx)); ys.Add(new BigInteger(y[i] / sy)); }
            BigInteger n = xs.Count, s1 = 0, s2 = 0, sxx = 0, syy = 0, sxy = 0;
            for (int i = 0; i < xs.Count; i++) { s1 += xs[i]; s2 += ys[i]; sxx += xs[i] * xs[i]; syy += ys[i] * ys[i]; sxy += xs[i] * ys[i]; }
            BigInteger cxx = n * sxx - s1 * s1, cyy = n * syy - s2 * s2, cxy = n * sxy - s1 * s2;
            if (n < 3 || cxx.IsZero || cyy.IsZero) return (null!, false);
            int k = 0; bool midpoint = false;
            for (int j = 1; j <= 100; j++)
            {
                BigInteger lhs = 40000 * cxy * cxy, rhs = (BigInteger)(2 * j - 1) * (2 * j - 1) * cxx * cyy;
                if (lhs == rhs) midpoint = true;
                if (lhs >= rhs) k = j;
            }
            string label = (k == 0 ? 0 : (cxy.Sign < 0 ? -k : k) / 100.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
            return (label, midpoint);
        }

        // ---------- SvgChart: annotations on a log axis ----------

        // The host took the annotations' overall minimum and dropped it when a log axis could not show it, so one band
        // at −5 hid a line at 1e-3 from the auto range. Each axis now counts the values it can show.
        public void SvgChart_LogAxis_AnnotationsAutoRangeOnUsableValues()
        {
            var s = new[] { new Series(new[] { 1.0, 2, 3 }, Rgba.Black, x: new[] { 10.0, 100, 1000 }) };
            var line = new SvgChartOptions { YAxis = AxisKind.Log, Annotations = new Annotations().HorizontalLine(1e-3) };
            Check.True(SvgChart.Layout(s, line).YMin <= 1e-3, "the line alone");
            var both = new SvgChartOptions { YAxis = AxisKind.Log, Annotations = new Annotations().HorizontalLine(1e-3).HorizontalBand(-5, 1e-2) };
            Check.True(SvgChart.Layout(s, both).YMin <= 1e-3, $"with a band at -5: YMin {SvgChart.Layout(s, both).YMin:R}");
            var high = new SvgChartOptions { YAxis = AxisKind.Log, Annotations = new Annotations().HorizontalLine(1e5).HorizontalLine(-1) };
            Check.True(SvgChart.Layout(s, high).YMax >= 1e5, "a line above the data with one below zero");

            var x = new SvgChartOptions { XAxis = AxisKind.Log, Annotations = new Annotations().VerticalLine(0.5).VerticalBand(-3, 2).Callout(1e4, 2, "c") };
            PlotFrame fx = SvgChart.Layout(s, x);
            Check.True(fx.XMin <= 0.5 && fx.XMax >= 1e4, $"x: [{fx.XMin:R}, {fx.XMax:R}]");

            // Extents() itself still reports every value.
            var e = both.Annotations!.Extents();
            Check.Equal(-5.0, e.YMin!.Value);
            Check.Equal(1e-2, e.YMax!.Value);
        }

        // ---------- LinePlot: bars stand on zero ----------

        // The y axis auto-ranged from the data minimum, so bars of 5, 6 and 7 stood 1, 10 and 20 pixels tall: not in
        // proportion, where SvgChart's axis reaches 0 for bars.
        public void LinePlot_Bars_AutoRangeReachesZero()
        {
            var up = new[] { new Series(new[] { 5.0, 6, 7 }, Rgba.Black, PlotStyle.Bar) };
            PlotFrame f = LinePlot.Frame(60, 40, up);
            Check.Equal(0.0, f.YMin);
            Check.Equal(7.0, f.YMax);
            ImageBuffer img = LinePlot.Render(60, 40, up, new PlotOptions { DrawFrame = false });
            var heights = new List<int>();
            for (int px = 0; px < 60; px++)
            {
                int h = 0;
                for (int py = 0; py < 40; py++) if (img.GetPixel(px, py).Equals(Rgba.Black)) h++;
                if (h > 0) heights.Add(h);
            }
            Check.Equal(3, heights.Count);
            Check.True(Math.Abs(heights[0] * 7.0 / 5 - heights[2]) <= 2, "bar heights in proportion: " + string.Join(", ", heights));

            var down = new[] { new Series(new[] { -5.0, -6 }, Rgba.Black, PlotStyle.Bar) };
            Check.Equal(0.0, LinePlot.Frame(60, 40, down).YMax);
            // Explicit limits win; lines and points still range on their data.
            Check.Equal(4.0, LinePlot.Frame(60, 40, up, new PlotOptions { MinY = 4 }).YMin);
            Check.Equal(5.0, LinePlot.Frame(60, 40, new[] { new Series(new[] { 5.0, 6, 7 }, Rgba.Black) }).YMin);
            Check.Equal(5.0, LinePlot.Frame(60, 40, new[] { new Series(new[] { 5.0, 6, 7 }, Rgba.Black, PlotStyle.Scatter) }).YMin);
            // A bar series with nothing plottable adds no range.
            var mixed = new[] { new Series(new[] { 5.0, 6 }, Rgba.Black), new Series(new[] { double.NaN }, Rgba.Black, PlotStyle.Bar) };
            Check.Equal(5.0, LinePlot.Frame(60, 40, mixed).YMin);
        }
    }
}
