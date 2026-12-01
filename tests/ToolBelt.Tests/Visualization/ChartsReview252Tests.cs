using System;
using System.Reflection;
using System.Text.RegularExpressions;
using ToolBelt.Visualization;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Visualization
{
    // Regressions from review round 252 (charts, sixteenth pass): each test failed before its fix.
    public sealed class ChartsReview252Tests
    {
        // ---------- Palettes.FromHex ----------

        // uint.TryParse takes trailing NULs as padding, so these parsed as colours.
        public void FromHex_TrailingNul_IsNotAColour()
        {
            foreach (string hex in new[] { "#12345\0", "ab\0", "1234567\0", "#1234567\0", "#12\0", "\0\0\0" })
                Check.Throws<FormatException>(() => Palettes.FromHex(hex));
            Check.Equal(new Rgba(0x12, 0x34, 0x56), Palettes.FromHex("#123456"));
            Check.Equal(new Rgba(0xAA, 0xBB, 0xCC), Palettes.FromHex("abc"));
        }

        // ---------- explicit limits at ±MaxValue ----------

        // One explicit limit at ±MaxValue could not open past itself, so the range stayed flat; AxisTicks then opened it
        // around the limit, and points beyond the limit were binned and drawn.
        public void HexBin_LimitAtMaxValue_DrawsNothingBeyondIt()
        {
            static int Hexes(string svg) => Regex.Matches(svg, "<path").Count;
            Check.Equal(0, Hexes(HexBin.RenderSvg(new[] { (1.5e308, 1.0), (1.6e308, 2.0) }, new HexBinOptions { XMin = double.MaxValue })));
            Check.Equal(0, Hexes(HexBin.RenderSvg(new[] { (1.0, -1.5e308), (2.0, -1.6e308) }, new HexBinOptions { YMax = -double.MaxValue })));
            Check.Equal(0, Hexes(HexBin.RenderSvg(new[] { (-1.5e308, 1.0), (-1.6e308, 2.0) }, new HexBinOptions { XMax = -double.MaxValue })));
            Check.Equal(0, Hexes(HexBin.RenderSvg(new[] { (1.0, 1.5e308), (2.0, 1.6e308) }, new HexBinOptions { YMin = double.MaxValue })));
        }

        // The same flat range in Waterfall's value scale: a cell at the limit was painted mid-scale and the colour scale
        // collapsed to one label.
        public void Waterfall_LimitAtMaxValue_OpensTheScale()
        {
            var (lo, hi) = Waterfall.ValueRange(new double[,] { { double.MaxValue, 1 } }, new WaterfallOptions { ValueMin = double.MaxValue });
            Check.True(lo < hi && hi == double.MaxValue, lo + " " + hi);
            (lo, hi) = Waterfall.ValueRange(new double[,] { { 1, -double.MaxValue } }, new WaterfallOptions { ValueMax = -double.MaxValue });
            Check.True(lo < hi && lo == -double.MaxValue, lo + " " + hi);
            var im = Waterfall.RenderImage(new double[,] { { 1, -double.MaxValue } },
                new WaterfallOptions { ValueMax = -double.MaxValue, RasterColorbar = false, Colormap = Colormap.Grayscale });
            Check.True(im.GetPixel(1, 0).R is 0 or 255, "the cell at the limit takes an end colour, not mid-grey");
        }

        // ---------- HexBin ties ----------

        // Column ties used Math.Round's half to even: midway between columns 0 and 1 went left, between 1 and 2 right.
        public void HexBin_ColumnTies_GoToTheLowerColumn()
        {
            var m = typeof(HexBin).GetMethod("Nearest", BindingFlags.NonPublic | BindingFlags.Static);
            Check.NotNull(m, "the hexagon is found by Nearest");
            for (int k = -6; k <= 6; k++)
            {
                var cell = ((int, int))m!.Invoke(null, new object[] { (k + 0.5) * 8.0, 0.0, 8.0, 16.0 })!;
                Check.Equal((k, 0), cell, k.ToString());
            }
        }

        // ---------- ScatterMatrix.Pearson ----------

        // Exact r from integer data, in decimal (every value and deviation here is an integer below 2^60).
        private static double ExactPearson(long[] x, long[] y)
        {
            int n = x.Length;
            decimal mx = 0, my = 0;
            for (int i = 0; i < n; i++) { mx += x[i]; my += y[i]; }
            decimal sxx = 0, syy = 0, sxy = 0;
            for (int i = 0; i < n; i++)
            {
                decimal dx = (decimal)x[i] * n - mx, dy = (decimal)y[i] * n - my;
                sxx += dx * dx; syy += dy * dy; sxy += dx * dy;
            }
            return (double)sxy / Math.Sqrt((double)sxx * (double)syy);
        }

        // The means were summed as x / n, whose rounding was as large as the deviations of a column only a few ulps wide:
        // 1e16, 1e16 + 2, 1e16 + 4, 1e16 + 6 against 1..4 gave r = 0.91, and the panel's "r =" label was wrong.
        public void Pearson_ColumnAFewUlpsWide_MatchesExact()
        {
            Check.Close(1.0, ScatterMatrix.Pearson(new[] { 1e16, 1e16 + 2, 1e16 + 4, 1e16 + 6 }, new[] { 1.0, 2, 3, 4 })!.Value, 1e-12);
            var rng = new Random(252);
            int checkedTrials = 0;
            for (int t = 0; t < 20000; t++)
            {
                int n = rng.Next(3, 13);
                long bx = 10_000_000_000_000_000L + 2L * rng.Next(0, 1000), by = rng.Next(2) == 0 ? 0 : 4_000_000_000_000_000L;
                var x = new long[n]; var y = new long[n]; var xd = new double[n]; var yd = new double[n];
                for (int i = 0; i < n; i++)
                {
                    x[i] = bx + 2L * rng.Next(0, 6); y[i] = by + rng.Next(0, 10);
                    xd[i] = x[i]; yd[i] = y[i];
                    Check.Equal((long)xd[i], x[i]); Check.Equal((long)yd[i], y[i]);
                }
                double? got = ScatterMatrix.Pearson(xd, yd);
                bool constant = Array.TrueForAll(x, v => v == x[0]) || Array.TrueForAll(y, v => v == y[0]);
                if (constant) { Check.True(got is null, "constant column"); continue; }
                Check.NotNull(got, "trial " + t);
                Check.Close(ExactPearson(x, y), got!.Value, 1e-9, "trial " + t);
                checkedTrials++;
            }
            Check.True(checkedTrials > 15000, checkedTrials.ToString());

            // Many values: the rounding of a mean summed as x / n grows with the count, past what the corrected sums repair.
            foreach (int n in new[] { 1 << 12, 1 << 16, 1 << 18 })
            {
                var x = new long[n]; var y = new long[n]; var xd = new double[n]; var yd = new double[n];
                for (int i = 0; i < n; i++)
                {
                    x[i] = 10_000_000_000_000_000L + 2L * rng.Next(0, 3); y[i] = (x[i] - 10_000_000_000_000_000L) / 2 + rng.Next(0, 2);
                    xd[i] = x[i]; yd[i] = y[i];
                }
                Check.Close(ExactPearson(x, y), ScatterMatrix.Pearson(xd, yd)!.Value, 1e-9, "n = " + n);
            }
        }
    }
}
