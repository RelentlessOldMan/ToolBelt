using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using ToolBelt.Visualization;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Visualization
{
    // Regressions from review round 346 (charts, twenty-sixth pass): each test failed before its fix.
    public sealed class ChartsReview346Tests
    {
        // ---------- ScatterMatrix: names are squeezed to their cells ----------

        // The name under each column was written unfitted: an 80-character name ran about 800 px across its neighbours
        // and off the left edge.
        public void ScatterMatrix_LongColumnName_IsSqueezedToItsColumn()
        {
            var cols = new[] { new[] { 1.0, 2, 3 }, new[] { 3.0, 1, 2 } };
            foreach (double gap in new[] { 8.0, 300 })   // a wide gap leaves the canvas edge, not the pitch, as the limit
            foreach (int index in new[] { 0, 1 })
            {
                var names = new[] { "a", "b" };
                names[index] = new string('W', 80);
                var o = new ScatterMatrixOptions { Gap = gap };
                string svg = ScatterMatrix.RenderSvg(names, cols, o);
                double width = Attr(Regex.Match(svg, "<svg[^>]*>").Value, "width");
                Match m = Regex.Match(svg, "<text x=\"([^\"]+)\" y=\"[^\"]+\" text-anchor=\"middle\" font-size=\"11\"([^>]*)>" + names[index] + "</text>");
                Check.True(m.Success, $"gap {gap} column {index}: name drawn");
                Match len = Regex.Match(m.Groups[2].Value, "textLength=\"([^\"]+)\"");
                Check.True(len.Success, $"gap {gap} column {index}: squeezed");
                double x = Parse(m.Groups[1].Value), l = Parse(len.Groups[1].Value);
                Check.True(l <= o.CellSize + o.Gap, $"gap {gap} column {index}: {l} wide in a {o.CellSize + o.Gap} pitch");
                Check.True(x - l / 2 >= 0 && x + l / 2 <= width, $"gap {gap} column {index}: spans {x - l / 2}..{x + l / 2} of {width}");
            }
        }

        // The diagonal name was squeezed to CellSize − 10, which is 0 or less in a cell of 10 or under, and FitWidth reads
        // a room of 0 or less as no limit: the smallest cells drew the whole name.
        public void ScatterMatrix_TinyCells_DiagonalNameIsStillSqueezed()
        {
            var cols = new[] { new[] { 1.0, 2, 3 }, new[] { 3.0, 1, 2 } };
            foreach (int cell in new[] { 1, 8, 10, 11 })
            {
                string name = new string('W', 30);
                string svg = ScatterMatrix.RenderSvg(new[] { name, "b" }, cols, new ScatterMatrixOptions { CellSize = cell });
                Match m = Regex.Match(svg, "<text [^>]*font-weight=\"bold\"[^>]*>" + name + "</text>");
                Check.True(m.Success, $"cell {cell}: name drawn");
                Match len = Regex.Match(m.Value, "textLength=\"([^\"]+)\"");
                Check.True(len.Success, $"cell {cell}: squeezed");
                Check.True(Parse(len.Groups[1].Value) <= Math.Max(1, cell - 10), $"cell {cell}: {len.Groups[1].Value} wide");
            }
        }

        // ---------- BoxPlot: equal values share one verdict ----------

        // With IQR 0 every value lies near a fence and took the exact BigInteger comparison one by one: 2M equal values
        // took 6.9 s, eleven times as long as 2M random ones. Timed in processor time, which a busy machine does not stretch.
        public void BoxPlot_EqualValues_AreNotAnExactComparisonEach()
        {
            const int n = 1_000_000;
            var rng = new Random(346);
            double[] random = new double[n];
            for (int i = 0; i < n; i++) random[i] = rng.NextDouble();
            double[] equal = Enumerable.Repeat(1.0, n).ToArray();
            BoxPlot.Compute(equal.Take(1000).ToArray());   // warm up
            BoxPlot.Compute(random.Take(1000).ToArray());

            TimeSpan tRandom = Cpu(() => BoxPlot.Compute(random));
            TimeSpan tEqual = Cpu(() => BoxPlot.Compute(equal));
            Check.True(tEqual.TotalMilliseconds < 3 * tRandom.TotalMilliseconds + 200,
                $"equal values {tEqual.TotalMilliseconds} ms of processor time, random {tRandom.TotalMilliseconds} ms");
        }

        // The shared verdict is the verdict: copies of an outlier are all outliers, copies of an inlier none.
        public void BoxPlot_CopiesShareTheirVerdict()
        {
            var s = BoxPlot.Compute(new double[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 100, 100, 100, -7, -7 });
            Check.Equal(5, s.Outliers.Length);
            Check.Equal(3, s.Outliers.Count(v => v == 100));
            Check.Equal(2, s.Outliers.Count(v => v == -7));
            Check.Equal(0.0, s.LowerWhisker);
            Check.Equal(0.0, s.UpperWhisker);

            var rng = new Random(3461);
            for (int trial = 0; trial < 300; trial++)
            {
                int len = rng.Next(1, 40);
                double[] data = new double[len];
                for (int i = 0; i < len; i++) data[i] = rng.Next(-5, 6) * (rng.Next(4) == 0 ? 10 : 1);
                double k = rng.Next(4) * 0.5;
                var got = BoxPlot.Compute(data, k);
                // Reference: integer data has quartiles in quarters and k is in halves, so the fences are exact in doubles.
                double iqr = got.Q3 - got.Q1;
                int expected = data.Count(v => v < got.Q1 - k * iqr || v > got.Q3 + k * iqr);
                Check.Equal(expected, got.Outliers.Length, $"trial {trial}");
                foreach (double v in data.Distinct())
                {
                    int copies = data.Count(d => d == v), outl = got.Outliers.Count(o => o == v);
                    Check.True(outl == 0 || outl == copies, $"trial {trial}: {outl} of {copies} copies of {v} are outliers");
                }
            }
        }

        // ---------- Annotations: an arrow that cannot be drawn does not range ----------

        // Round 345 filtered an arrow's ends one at a time, but an arrow is drawn only when both ends can be shown: with its
        // tail at x = −1 on a log x axis nothing was drawn, and its tip still stretched y to 1e6.
        public void SvgChart_LogAxis_HalfDrawableArrowDoesNotRange()
        {
            var series = new[] { new Series(new[] { 1.0, 10 }, Rgba.Black, x: new[] { 1.0, 100 }) };
            SvgChartOptions Opts(Annotations? a) => new SvgChartOptions { XAxis = AxisKind.Log, Legend = false, Annotations = a };
            PlotFrame bare = SvgChart.Layout(series, Opts(null));
            foreach (var (name, a) in new (string, Annotations)[]
            {
                ("tail", new Annotations().Arrow(-1, 5, 10, 1e6, "a")),
                ("tip", new Annotations().Arrow(10, 1e6, -1, 5, "a")),
            })
            {
                PlotFrame f = SvgChart.Layout(series, Opts(a));
                Check.Equal(bare.XMin, f.XMin, name); Check.Equal(bare.XMax, f.XMax, name);
                Check.Equal(bare.YMin, f.YMin, name); Check.Equal(bare.YMax, f.YMax, name);
                Check.False(SvgChart.Render(series, Opts(a)).Contains("<polygon"), name + ": not drawn");
            }
            // A whole arrow still ranges, and is drawn.
            var whole = new Annotations().Arrow(10, 1e6, 50, 5, "a");
            Check.True(SvgChart.Layout(series, Opts(whole)).YMax >= 1e6, "whole arrow ranges y");
            Check.True(SvgChart.Render(series, Opts(whole)).Contains("<polygon"), "whole arrow drawn");
        }

        // ---------- ErrorBarChart: a flat axis centres its points as LinePlot does ----------

        // A flat axis put its points at (left + right) / 2 in ints: on a 12..87 plot the centre 49.5 was truncated to 49,
        // a pixel up and left of where every other point (rounded half away from zero) and LinePlot's marker go.
        public void ErrorBarChart_FlatAxis_CentresHalfAwayFromZero()
        {
            foreach (int size in new[] { 100, 101, 60, 61 })
            {
                var o = new ErrorBarOptions { DrawFrame = false };
                ImageBuffer img = ErrorBarChart.Render(size, size, new[] { 5.0 }, new[] { 3.0 }, new[] { 0.0 }, o);
                int lo = o.Margin, hi = size - 1 - o.Margin;
                double centre = (lo + hi) / 2.0;
                int expected = (int)Math.Round(centre, MidpointRounding.AwayFromZero);
                (int x0, int x1, int y0, int y1) = Bounds(img, o.Color);
                Check.Equal(expected, (x0 + x1) / 2, $"size {size}: marker x {x0}..{x1}");
                Check.Equal(expected, (y0 + y1) / 2, $"size {size}: marker y {y0}..{y1}");
            }
        }

        private static (int, int, int, int) Bounds(ImageBuffer img, Rgba color)
        {
            int x0 = int.MaxValue, x1 = int.MinValue, y0 = int.MaxValue, y1 = int.MinValue;
            for (int y = 0; y < img.Height; y++)
                for (int x = 0; x < img.Width; x++)
                    if (img.GetPixel(x, y).Equals(color)) { x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y); }
            return (x0, x1, y0, y1);
        }

        private static TimeSpan Cpu(Action action)
        {
            var process = System.Diagnostics.Process.GetCurrentProcess();
            process.Refresh();
            TimeSpan start = process.TotalProcessorTime;
            action();
            process.Refresh();
            return process.TotalProcessorTime - start;
        }

        private static double Attr(string element, string name)
            => Parse(Regex.Match(element, " " + name + "=\"([^\"]+)\"").Groups[1].Value);

        private static double Parse(string s) => double.Parse(s, CultureInfo.InvariantCulture);
    }
}
