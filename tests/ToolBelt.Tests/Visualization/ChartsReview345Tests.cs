using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using ToolBelt.Visualization;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Visualization
{
    // Regressions from review round 345 (charts, twenty-fifth pass): each test failed before its fix.
    public sealed class ChartsReview345Tests
    {
        // ---------- MultiPanel: a panel's ticks are capped at the size its margins were measured at ----------

        // Plan measured each panel's margins at PanelWidth × PanelHeight and drew it at its column's width and row's height,
        // which are smaller when another column or row needs less margin. SvgChart caps the tick count at the canvas size,
        // so with MaxYTicks past the drawn height the drawn panel chose coarser ticks, a wider loose range (to 1 000 000),
        // longer labels and a wider left margin than planned: the plot areas in one column were 6.67 px apart.
        public void MultiPanel_TicksPastThePanelSize_PlotAreasLineUp()
        {
            var panels = new[]
            {
                new ChartPanel(new[] { new Series(new[] { 1.0, 2, 3 }, Rgba.Black) },
                    new SvgChartOptions { Title = "T", XLabel = "x", Legend = false }),
                new ChartPanel(new[] { new Series(new[] { 599000.0, 997000, 115000, 923000, 112000 }, Rgba.Black, x: new[] { 1.0, 2, 3, 4, 5 }) },
                    new SvgChartOptions { MaxYTicks = 580, Legend = false }),
            };
            AssertAligned(panels, new MultiPanelOptions { Columns = 1, PanelWidth = 400, PanelHeight = 446 }, "reviewer's case");

            // The same across: the right column is narrower than the panel (the left one's y labels are longer), and its
            // MaxXTicks of 262 passed the drawn width, so the lower panel's plot was 3.3 px narrower than the upper one's.
            Series Ys(double s) => new Series(new[] { s, 2 * s }, Rgba.Black);
            var across = new[]
            {
                new ChartPanel(new[] { Ys(1e7) }, new SvgChartOptions { Legend = false }),
                new ChartPanel(new[] { Ys(1e4) }, new SvgChartOptions { Legend = false }),
                new ChartPanel(new[] { Ys(1) }, new SvgChartOptions { Legend = false }),
                new ChartPanel(new[] { new Series(new[] { 0.0, 1, 2, 3, 4, 5 }, Rgba.Black, x: new[] { 9950.0, 2200, 4430, 1290, 3060, 9040 }) },
                    new SvgChartOptions { Legend = false, MaxXTicks = 262 }),
            };
            AssertAligned(across, new MultiPanelOptions { Columns = 2, PanelWidth = 175, PanelHeight = 300 }, "width case");

            var rng = new Random(345);
            for (int trial = 0; trial < 600; trial++)
            {
                int n = rng.Next(2, 7);
                var list = new List<ChartPanel>();
                for (int i = 0; i < n; i++)
                {
                    int len = rng.Next(2, 7);
                    var x = new double[len]; var y = new double[len];
                    double scale = Math.Pow(10, rng.Next(-3, 8));
                    for (int k = 0; k < len; k++) { x[k] = k + 1; y[k] = Math.Round(rng.NextDouble() * 1000) * scale; }
                    list.Add(new ChartPanel(new[] { new Series(y, Rgba.Black, x: x) }, new SvgChartOptions
                    {
                        Legend = false,
                        Title = rng.Next(3) == 0 ? "T" : null,
                        XLabel = rng.Next(3) == 0 ? "x" : null,
                        YLabel = rng.Next(3) == 0 ? "y" : null,
                        MaxXTicks = rng.Next(2) == 0 ? 8 : rng.Next(50, 800),
                        MaxYTicks = rng.Next(2) == 0 ? 6 : rng.Next(50, 800),
                    }));
                }
                var figure = new MultiPanelOptions
                {
                    Columns = rng.Next(1, 4), ShareX = rng.Next(2) == 0, ShareY = rng.Next(2) == 0,
                    PanelWidth = rng.Next(250, 600), PanelHeight = rng.Next(200, 600),
                };
                AssertAligned(list, figure, $"trial {trial}");
            }
        }

        private static void AssertAligned(IReadOnlyList<ChartPanel> panels, MultiPanelOptions figure, string what)
        {
            IReadOnlyList<PlotFrame> frames;
            try { frames = MultiPanel.Layout(panels, figure); }
            catch (ArgumentException ex) when (ex.ParamName == "options") { return; } // too small for its labels
            int cols = Math.Min(figure.Columns, panels.Count);
            for (int i = 0; i < frames.Count; i++)
                for (int j = i + 1; j < frames.Count; j++)
                {
                    if (i % cols == j % cols)
                    {
                        Check.Equal(frames[i].Left, frames[j].Left, $"{what}: panels {i}, {j} left");
                        Check.Equal(frames[i].Width, frames[j].Width, $"{what}: panels {i}, {j} width");
                    }
                    if (i / cols == j / cols)
                    {
                        Check.Equal(frames[i].Top, frames[j].Top, $"{what}: panels {i}, {j} top");
                        Check.Equal(frames[i].Height, frames[j].Height, $"{what}: panels {i}, {j} height");
                    }
                }
        }

        // ---------- Waterfall: flat data's colour-scale label fits the canvas ----------

        // The right margin was sized from the value ticks' labels, but flat data draws its one value round-tripped instead:
        // 0.30000000000000004 ended at 810 on a 720-wide canvas.
        public void Waterfall_FlatData_ScaleLabelFitsTheCanvas()
        {
            foreach (double v in new[] { 0.1 + 0.2, -1.0 / 3, 12345.678, 5, -0.0, -1.2345678901234567e-300, double.MaxValue })
            {
                var data = new double[4, 4];
                for (int i = 0; i < 4; i++) for (int j = 0; j < 4; j++) data[i, j] = v;
                foreach (double fs in new[] { 12.0, 20 })
                {
                    var o = new WaterfallOptions { FontSize = fs };
                    string svg = Waterfall.RenderSvg(data, o);
                    string label = v == 0 ? "0" : v.ToString("R", CultureInfo.InvariantCulture);
                    Match m = Regex.Match(svg, "<text x=\"([^\"]+)\"[^>]*text-anchor=\"start\"[^>]*>" + Regex.Escape(label) + "</text>");
                    Check.True(m.Success, $"{v}: label {label} drawn");
                    double right = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) + SvgUtils.EstimateTextWidth(label, fs);
                    Check.True(right <= o.Width + 1e-9, $"{v} at {fs}: the label ends at {right}, past {o.Width}");
                }
            }
        }

        // ---------- SvgChart: a callout or arrow that a log axis cannot draw does not range the other axis ----------

        // Annotations' extents were taken one coordinate at a time, so a callout at x = −5 on a log x axis, which is not
        // drawn, still stretched y to 1e6 and squeezed the data into a sixth of the plot. A point counts only when both its
        // coordinates can be shown, as a series point does.
        public void SvgChart_LogAxis_UndrawablePointsDoNotRange()
        {
            var series = new[] { new Series(new[] { 1.0, 2, 5, 10 }, Rgba.Black, x: new[] { 1.0, 2, 5, 10 }) };
            SvgChartOptions Opts(Annotations? a) => new SvgChartOptions { XAxis = AxisKind.Log, YAxis = AxisKind.Log, Legend = false, Annotations = a };
            PlotFrame bare = SvgChart.Layout(series, Opts(null));
            foreach (var (name, a) in new (string, Annotations)[]
            {
                ("callout x", new Annotations().Callout(-5, 1e6, "HIDDEN")),
                ("callout y", new Annotations().Callout(1e6, -5, "HIDDEN")),
                ("arrow tail", new Annotations().Arrow(-5, 1e6, 2, 2, "ARR")),
                ("arrow tip", new Annotations().Arrow(2, 2, 1e-6, 0, "ARR")),
                ("arrow both", new Annotations().Arrow(-5, 1e6, 0, 1e-6, "ARR")),
            })
            {
                PlotFrame f = SvgChart.Layout(series, Opts(a));
                Check.Equal(bare.XMin, f.XMin, name); Check.Equal(bare.XMax, f.XMax, name);
                Check.Equal(bare.YMin, f.YMin, name); Check.Equal(bare.YMax, f.YMax, name);
            }
            // An arrow is drawn whole or not at all, so a drawable end does not count on its own (round 346): the tail at
            // (100, 1000) of an arrow whose tip is at x = −1 ranges neither axis.
            PlotFrame g = SvgChart.Layout(series, Opts(new Annotations().Arrow(100, 1000, -1, 1e-6)));
            Check.Equal(bare.XMax, g.XMax, "x max"); Check.Equal(bare.YMax, g.YMax, "y max");
            Check.Equal(bare.XMin, g.XMin, "x min"); Check.Equal(bare.YMin, g.YMin, "y min");
            // On linear axes every point is usable, and Extents (unfiltered) is unchanged.
            var e = new Annotations().Callout(-5, 1e6, "c").Extents();
            Check.Equal(-5.0, e.XMin); Check.Equal(1e6, e.YMax);
        }

        // ---------- Axis titles and ScatterMatrix's names are squeezed to fit ----------

        // Titles, legend names and annotation labels were squeezed with SvgUtils.FitWidth, but not the axis titles of
        // SvgChart, Waterfall (frequency, time and value) and HexBin, nor ScatterMatrix's column names: a 400-character
        // label ran thousands of pixels off the canvas, or into the next cells.
        public void LongAxisTitles_AreSqueezedOntoTheCanvas()
        {
            string Long(char c) => new string(c, 400);
            var series = new[] { new Series(new[] { 1.0, 2, 3 }, Rgba.Black) };
            foreach (double fs in new[] { 11.0, 30 })
            {
                var so = new SvgChartOptions { XLabel = Long('X'), YLabel = Long('Y'), Title = Long('T'), FontSize = fs };
                string svg = SvgChart.Render(series, so);
                AssertOnCanvas(svg, Long('X'), so.Width, so.Height, $"SvgChart x at {fs}");
                AssertOnCanvas(svg, Long('Y'), so.Width, so.Height, $"SvgChart y at {fs}");

                var data = new double[3, 3] { { 1, 2, 3 }, { 4, 5, 6 }, { 7, 8, 9 } };
                var wo = new WaterfallOptions { FrequencyLabel = Long('F'), TimeLabel = Long('M'), ValueLabel = Long('V'), FontSize = fs };
                svg = Waterfall.RenderSvg(data, wo);
                foreach (char c in "FMV") AssertOnCanvas(svg, Long(c), wo.Width, wo.Height, $"Waterfall {c} at {fs}");
            }
            var ho = new HexBinOptions { XLabel = Long('X'), YLabel = Long('Y') };
            string hex = HexBin.RenderSvg(new[] { (1.0, 2.0), (3.0, 4.0), (5.0, 1.0) }, ho);
            AssertOnCanvas(hex, Long('X'), ho.Width, ho.Height, "HexBin x");
            AssertOnCanvas(hex, Long('Y'), ho.Width, ho.Height, "HexBin y");

            // A name stays inside its diagonal cell: from its 5-px inset to 5 px short of the cell's right edge.
            var mo = new ScatterMatrixOptions();
            string sm = ScatterMatrix.RenderSvg(new[] { Long('A'), "b" }, new[] { new[] { 1.0, 2, 3 }, new[] { 3.0, 1, 2 } }, mo);
            Match m = Regex.Match(sm, "<text [^>]*textLength=\"([^\"]+)\"[^>]*>" + Long('A') + "</text>");
            Check.True(m.Success, "ScatterMatrix name squeezed");
            Check.True(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) <= mo.CellSize - 10, "ScatterMatrix name inside its cell");
            // A short name is left alone.
            Check.False(Regex.IsMatch(sm, "textLength=\"[^\"]+\"[^>]*>b</text>"), "short name untouched");
        }

        // The text element holding `label` is squeezed (textLength) and, centred on its anchor along its own direction, lies
        // within the canvas: across it when upright, down it when rotated.
        private static void AssertOnCanvas(string svg, string label, double width, double height, string what)
        {
            Match m = Regex.Match(svg, "<text x=\"([^\"]+)\" y=\"([^\"]+)\"([^>]*)>" + Regex.Escape(label) + "</text>");
            Check.True(m.Success, what + ": drawn");
            Match len = Regex.Match(m.Groups[3].Value, "textLength=\"([^\"]+)\"");
            Check.True(len.Success, what + ": squeezed");
            Check.True(m.Groups[3].Value.Contains("text-anchor=\"middle\""), what + ": centred");
            double x = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), y = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            double l = double.Parse(len.Groups[1].Value, CultureInfo.InvariantCulture);
            bool rotated = m.Groups[3].Value.Contains("rotate(");
            double c = rotated ? y : x, size = rotated ? height : width;
            Check.True(c - l / 2 >= 0 && c + l / 2 <= size, $"{what}: spans {c - l / 2}..{c + l / 2} of {size}");
        }

        // ---------- MultiPanel: a huge margin that fits is not "too small" ----------

        // Margins were rounded up to the micro-pixel through v·1e6, which overflowed to ∞ past 1.8e302: a 1e303 margin on a
        // 1e308 panel was rejected as "too small for its labels".
        public void MultiPanel_HugeMarginThatFits_Renders()
        {
            foreach (string side in new[] { "left", "right", "top", "bottom" })
            {
                var so = new SvgChartOptions { Legend = false };
                if (side == "left") so.MinMarginLeft = 1e303;
                if (side == "right") so.MinMarginRight = 1e303;
                if (side == "top") so.MinMarginTop = 1e303;
                if (side == "bottom") so.MinMarginBottom = 1e303;
                var panels = new[] { new ChartPanel(new[] { new Series(new[] { 1.0, 2, 3 }, Rgba.Black) }, so) };
                var figure = new MultiPanelOptions { PanelWidth = 1e308, PanelHeight = 1e308 };
                PlotFrame f = MultiPanel.Layout(panels, figure)[0];
                Check.True(f.Width > 0.9e308 && f.Height > 0.9e308, $"{side}: plot {f.Width} × {f.Height}");
                Check.True(MultiPanel.RenderSvg(panels, figure).Contains("<svg"), side);
            }
        }
    }
}
