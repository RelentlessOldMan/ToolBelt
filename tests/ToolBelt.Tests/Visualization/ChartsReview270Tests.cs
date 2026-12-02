using System;
using ToolBelt.Visualization;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Visualization
{
    // Regressions from review round 270 (charts, nineteenth pass): each test failed before its fix.
    public sealed class ChartsReview270Tests
    {
        // ---------- AxisTicks.Linear ----------

        // A tight axis across zero with both ends past 1e308 kept step 1e308 when 2e308 overflowed, so maxTicks 2 gave
        // three ticks (−1e308, 0, 1e308), where the same shape at 1.5 gives [0]. The bound holds for a tight axis.
        public void Linear_TightNearMaxValue_KeepsTheTickBound()
        {
            TickSet t = AxisTicks.Linear(-1.5e308, 1.5e308, 2, false);
            Check.Equal(1, t.Values.Count, "count");
            Check.Equal(0.0, t.Values[0]);
            Check.Equal("0", t.Labels[0]);

            var rng = new Random(270);
            for (int trial = 0; trial < 20000; trial++)
            {
                int maxTicks = rng.Next(4) == 0 ? 2 + rng.Next(9) : 2;
                double a = (rng.NextDouble() * 2 - 1) * double.MaxValue, b = (rng.NextDouble() * 2 - 1) * double.MaxValue;
                if (rng.Next(3) == 0) b = -a;
                double lo = Math.Min(a, b), hi = Math.Max(a, b);
                if (!(lo < hi)) continue;
                TickSet s = AxisTicks.Linear(a, b, maxTicks, false);
                string at = $"[{lo:R}, {hi:R}] max {maxTicks}";
                Check.True(s.Values.Count >= 1 && s.Values.Count <= maxTicks, at + ": " + s.Values.Count + " ticks");
                for (int i = 0; i < s.Values.Count; i++)
                {
                    Check.True(s.Values[i] >= lo && s.Values[i] <= hi, at + ": tick " + s.Values[i].ToString("R"));
                    if (i > 0) Check.True(s.Values[i] > s.Values[i - 1], at + ": ascending");
                }
                Check.Equal(s.Values.Count, s.Labels.Count, at + ": labels");
            }
        }

        // ---------- PlotFrame.Unmap, log axes ----------

        // Unmap scaled the minimum by Exp(e); where that factor was subnormal but the product normal (a reversed axis
        // from 1e300 down to 1e-30), the factor's lost digits came through: 1e-20 came back 1.1e-5 off.
        public void Unmap_LogAxisWithASubnormalFactor_RoundTrips()
        {
            var f = new PlotFrame(0, 0, 1000, 1000, 1e300, 1e-30, 1, 10, logX: true);
            foreach (double v in new[] { 1e-20, 1e-15, 1e-25 })
                Check.True(Math.Abs(f.UnmapX(f.MapX(v)) / v - 1) < 1e-12, v.ToString("R") + " came back " + f.UnmapX(f.MapX(v)).ToString("R"));

            var rng = new Random(2701);
            for (int trial = 0; trial < 20000; trial++)
            {
                double a = Math.Pow(10, rng.NextDouble() * 615 - 307), b = Math.Pow(10, rng.NextDouble() * 615 - 307);
                if (a == b || a < 2.3e-308 || b < 2.3e-308) continue;
                var frame = new PlotFrame(0, 0, 1000, 1000, a, b, 1, 10, logX: true);
                double lo = Math.Log(Math.Min(a, b)), hi = Math.Log(Math.Max(a, b));
                double v = Math.Exp(lo + rng.NextDouble() * (hi - lo));
                if (!(v >= 2.3e-308) || double.IsInfinity(v)) continue;
                double back = frame.UnmapX(frame.MapX(v));
                Check.True(Math.Abs(back / v - 1) < 1e-12, $"[{a:R}, {b:R}]: {v:R} came back {back:R}");
            }
        }

        // ---------- Axis-parallel lines on half pixels ----------

        // A horizontal or vertical DrawLineClipped line on a half pixel rounded its row (column) to even while its ends,
        // and a point there, round away from zero, so a line on y = 46.5 sat on row 46 and its ends on row 47.
        public void DrawLineClipped_AxisParallelOnAHalf_RoundsAsItsEnds()
        {
            var rng = new Random(2702);
            for (int trial = 0; trial < 3000; trial++)
            {
                int w = 8 + rng.Next(40), h = 8 + rng.Next(40);
                double a = rng.Next(w - 1) + (rng.Next(2) == 0 ? 0.5 : rng.NextDouble()), b = rng.Next(w - 1) + (rng.Next(2) == 0 ? 0.5 : rng.NextDouble());
                double c = rng.Next(h - 1) + 0.5;   // the ends on the canvas: a segment past its last column draws nothing
                bool vertical = rng.Next(2) == 0;
                if (vertical) { (w, h) = (h, w); }
                var img = new ImageBuffer(w, h, Rgba.White);
                if (vertical) img.DrawLineClipped(c, a, c, b, Rgba.Red, 0, 0, w - 1, h - 1);
                else img.DrawLineClipped(a, c, b, c, Rgba.Red, 0, 0, w - 1, h - 1);
                int across = (int)Math.Round(c, MidpointRounding.AwayFromZero);
                int along0 = (int)Math.Round(Math.Min(a, b), MidpointRounding.AwayFromZero);
                int along1 = Math.Min((vertical ? h : w) - 1, (int)Math.Round(Math.Max(a, b), MidpointRounding.AwayFromZero));
                for (int x = 0; x < w; x++)
                    for (int y = 0; y < h; y++)
                    {
                        int u = vertical ? y : x, v = vertical ? x : y;
                        bool expected = v == across && u >= along0 && u <= along1;
                        Check.Equal(expected, img.GetPixel(x, y).Equals(Rgba.Red), $"trial {trial}: ({x}, {y}) on {(vertical ? "x" : "y")} = {c}, {a:R}..{b:R}");
                    }
            }
        }

        // The error bar at x 20.5 had its whisker in column 20 (to even), its marker in 19..21 and its caps in 18..24:
        // each part now centres on column 21, and a zero-width cap sits on the whisker's end.
        public void ErrorBarChart_PointOnAHalfPixel_CentresEveryPart()
        {
            foreach (int cap in new[] { 0, 3 })
            {
                var img = ErrorBarChart.Render(42, 60, new double[] { 0, 1, 2 }, new double[] { 0, 5, 10 }, new double[] { 0, 3, 0 },
                    new ErrorBarOptions { DrawFrame = false, CapHalfWidth = cap });
                int rows = 0;
                for (int y = 0; y < 60; y++)
                {
                    int min = int.MaxValue, max = int.MinValue;
                    for (int x = 19 - cap; x <= 22 + cap; x++)   // the outer points (columns 12 and 29) and their caps lie outside
                        if (!img.GetPixel(x, y).Equals(Rgba.White)) { min = Math.Min(min, x); max = Math.Max(max, x); }
                    if (min > max) continue;
                    rows++;
                    Check.Equal(42, min + max, $"cap {cap}, row {y}: columns {min}..{max} centred on 21");
                }
                Check.True(rows > 10, "the middle bar was drawn");
            }

            // Rows too: with no error the caps lie on the point's row, so across the middle point's columns the drawn
            // rows centre on one row, half rows among the heights and values swept.
            int halves = 0;
            for (int height = 40; height <= 90; height++)
                for (int k = 1; k < 20; k++)
                {
                    var img = ErrorBarChart.Render(42, height, new double[] { 0, 1, 2 }, new double[] { 0, k * 0.5, 10 }, new double[] { 0, 0, 0 },
                        new ErrorBarOptions { DrawFrame = false, CapHalfWidth = 3 });
                    int? centre = null;
                    for (int x = 16; x <= 25; x++)
                    {
                        int min = int.MaxValue, max = int.MinValue;
                        for (int y = 0; y < height; y++)
                            if (!img.GetPixel(x, y).Equals(Rgba.White)) { min = Math.Min(min, y); max = Math.Max(max, y); }
                        if (min > max) continue;
                        if (centre == null) centre = min + max;
                        Check.Equal(centre, min + max, $"height {height}, y {k * 0.5}, column {x}: rows {min}..{max}");
                    }
                    if (centre % 2 != 0) halves++;
                }
            Check.Equal(0, halves, "every part centres on a row");
        }

        // Q1 on a half row: the box's bottom edge went on row 46 and both sides down to row 47, a corner pixel past the box.
        public void BoxPlot_QuartileOnAHalfRow_ClosesTheBox()
        {
            var rng = new Random(2703);
            for (int trial = 0; trial < 400; trial++)
            {
                double[] data = trial == 0 ? new double[] { 0, 1, 2, 3, 4 } : new double[5 + rng.Next(10)];
                if (trial > 0) for (int i = 0; i < data.Length; i++) data[i] = rng.Next(20);
                int w = trial == 0 ? 60 : 30 + rng.Next(90), h = trial == 0 ? 71 : 30 + rng.Next(170);
                var img = BoxPlot.Render(w, h, new[] { data }, new BoxPlotOptions { DrawFrame = false });
                int left = int.MaxValue, right = int.MinValue;
                for (int x = 0; x < w; x++)
                    for (int y = 0; y < h; y++)
                        if (!img.GetPixel(x, y).Equals(Rgba.White)) { left = Math.Min(left, x); right = Math.Max(right, x); }
                if (right - left < 2) continue;
                foreach (var (side, inward) in new[] { (left, left + 1), (right, right - 1) })
                {
                    int top = int.MaxValue, bottom = int.MinValue;
                    for (int y = 0; y < h; y++)
                        if (!img.GetPixel(side, y).Equals(Rgba.White)) { top = Math.Min(top, y); bottom = Math.Max(bottom, y); }
                    string at = $"trial {trial} ({w}×{h}), side {side}: rows {top}..{bottom}";
                    Check.False(img.GetPixel(inward, top).Equals(Rgba.White), at + ": the top edge reaches the corner");
                    Check.False(img.GetPixel(inward, bottom).Equals(Rgba.White), at + ": the bottom edge reaches the corner");
                }
            }
        }
    }
}
