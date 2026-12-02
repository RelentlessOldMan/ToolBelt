using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Xml.Linq;
using ToolBelt.Visualization;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Visualization
{
    // Regressions from review round 272 (charts, twentieth pass): each test failed before its fix.
    public sealed class ChartsReview272Tests
    {
        // ---------- ScatterMatrix: the diagonal histogram ----------

        // (v − lo) / (hi − lo) · bins rounded up onto an edge: −3012.777777777778, just under edge 4 of [−5247, 4807] in 18
        // bins, was counted in bin 4. Every bar now matches an exact bin count.
        public void ScatterMatrix_Histogram_BinsValuesExactly()
        {
            double v = -5247 + (4807.0 - -5247) * 4 / 18;
            var bars = Bars(new[] { -4790, 4350, v }, 18);
            Check.Equal("0,3,17", string.Join(",", bars.Keys.OrderBy(b => b)), "bins with a bar");

            var rng = new Random(2721);
            for (int t = 0; t < 1500; t++)
            {
                int bins = 1 + rng.Next(24);
                double scale = Math.Pow(10, rng.Next(11) - 5);
                var col = new List<double>();
                int n = 3 + rng.Next(37);
                for (int i = 0; i < n; i++) col.Add(Math.Round(rng.NextDouble() * 100 - 50, rng.Next(3)) * scale);
                double lo0 = col.Min(), hi0 = col.Max();
                if (!(hi0 > lo0)) continue;
                double pad = 0.05 * (hi0 - lo0);
                TickSet xt = AxisTicks.Linear(lo0 - pad, hi0 + pad, maxTicks: 6, loose: false);
                // Values on (or an ulp off) the edges, worked in doubles as a caller would.
                for (int i = 0; i < 5; i++)
                {
                    double e = xt.Min + (xt.Max - xt.Min) * (1 + rng.Next(Math.Max(1, bins - 1))) / bins;
                    e = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(e) + rng.Next(5) - 2);
                    if (e >= lo0 && e <= hi0) col.Add(e);
                }
                var expected = new int[bins];
                foreach (double x in col) expected[ExactBin(x, xt.Min, xt.Max, bins)]++;
                var got = Bars(col, bins);
                int max = expected.Max();
                for (int b = 0; b < bins; b++)
                {
                    double want = expected[b] == 0 ? 0 : 132.0 * (double)expected[b] / max;
                    Check.True(Math.Abs((got.TryGetValue(b, out double h) ? h : 0) - want) < 1e-3,
                        $"trial {t}, {bins} bins on [{xt.Min:R}, {xt.Max:R}]: bin {b} expected {expected[b]} of {max}");
                }
            }
        }

        // Bar heights by bin index, from the one-column matrix's diagonal panel (x0 56, 150 px).
        private static Dictionary<int, double> Bars(IReadOnlyList<double> column, int bins)
        {
            string svg = ScatterMatrix.RenderSvg(new[] { "a" }, new[] { column }, new ScatterMatrixOptions { Bins = bins });
            XNamespace ns = "http://www.w3.org/2000/svg";
            var bars = new Dictionary<int, double>();
            foreach (var r in XDocument.Parse(svg).Descendants(ns + "rect").Where(r => (string?)r.Attribute("fill") == "#7f9fbf"))
            {
                double x = double.Parse((string)r.Attribute("x")!, CultureInfo.InvariantCulture);
                bars[(int)Math.Round((x - 56.5) / (150.0 / bins))] = double.Parse((string)r.Attribute("height")!, CultureInfo.InvariantCulture);
            }
            return bars;
        }

        // floor((v − lo) · bins / (hi − lo)) on the doubles' exact values, clamped to the bins.
        private static int ExactBin(double v, double lo, double hi, int bins)
        {
            BigInteger V = Scaled(v), L = Scaled(lo), H = Scaled(hi);
            BigInteger q = BigInteger.Divide((V - L) * bins, H - L);
            return (int)BigInteger.Max(0, BigInteger.Min(bins - 1, q));
        }

        // v · 2^1074, exactly.
        private static BigInteger Scaled(double v)
        {
            long bits = BitConverter.DoubleToInt64Bits(v);
            int biased = (int)((bits >> 52) & 0x7FF);
            var m = new BigInteger((bits & 0xFFFFFFFFFFFFFL) | (biased == 0 ? 0 : 1L << 52)) << (Math.Max(1, biased) - 1);
            return bits < 0 ? -m : m;
        }

        // ---------- BandChart: the band against its centre line on half pixels ----------

        // The fill rounded half rows to even while the centre line rounds them away from zero: a band and its centre at 3.5
        // on a 20-row range sat on rows 16 and 17, and a one-unit band filled one row or three depending on its position.
        public void BandChart_CenterLine_StaysInsideItsBand()
        {
            var opts = new BandOptions { Margin = 0, DrawFrame = false, Min = 0, Max = 20 };
            var flat = new[] { 3.5, 3.5 };
            ImageBuffer both = BandChart.Render(5, 21, flat, flat, flat, opts);
            for (int x = 0; x < 5; x++)
                Check.Equal("17", string.Join(",", Painted(both, x, opts)), "column " + x);

            // A one-unit band fills the same number of rows wherever its half-row edges sit.
            var heights = new HashSet<int>();
            for (double a = 0.5; a < 18; a += 1)
                heights.Add(Painted(BandChart.Render(5, 21, new[] { a, a }, new[] { a + 1, a + 1 }, null, opts), 2, opts).Count);
            Check.Equal(1, heights.Count, "row counts " + string.Join(",", heights));

            var rng = new Random(2722);
            for (int t = 0; t < 3000; t++)
            {
                // A flat band, its edges and centre on quarter rows, the centre on either edge or between them.
                int n = 2 + rng.Next(5), width = 5 + rng.Next(30);
                double lo = rng.Next(80) / 4.0, hi = lo + rng.Next(8) / 4.0;
                double mid = rng.Next(3) switch { 0 => lo, 1 => hi, _ => lo + rng.Next((int)((hi - lo) * 4) + 1) / 4.0 };
                var lower = Enumerable.Repeat(lo, n).ToArray();
                var upper = Enumerable.Repeat(hi, n).ToArray();
                var center = Enumerable.Repeat(mid, n).ToArray();
                ImageBuffer band = BandChart.Render(width, 21, lower, upper, null, opts);
                ImageBuffer line = BandChart.Render(width, 21, lower, upper, center, opts);
                for (int x = 0; x < width; x++)
                    for (int y = 0; y < 21; y++)
                        if (line.GetPixel(x, y).Equals(opts.CenterColor) && band.GetPixel(x, y).Equals(opts.Background))
                            Check.True(false, $"trial {t}: centre pixel ({x}, {y}) outside the band");
            }
        }

        // Between samples the fill interpolated (1 − f)·a + f·b, an ulp off a flat band's value: a band at 6.5 on a 20-row
        // range sat on row 14 at its samples and row 13 at some columns between them. A flat band now paints the same
        // rows in every column.
        public void BandChart_FlatBand_PaintsTheSameRowsInEveryColumn()
        {
            var opts = new BandOptions { Margin = 0, DrawFrame = false, Min = 0, Max = 20 };
            for (int q = 0; q < 80; q++)
                for (int w = 0; w < 4; w++)
                    foreach (int n in new[] { 2, 3, 7 })
                    {
                        double lo = q / 4.0, hi = lo + w / 4.0;
                        ImageBuffer image = BandChart.Render(23, 21, Enumerable.Repeat(lo, n).ToArray(), Enumerable.Repeat(hi, n).ToArray(), null, opts);
                        string first = string.Join(",", Painted(image, 0, opts));
                        for (int x = 1; x < 23; x++)
                            Check.Equal(first, string.Join(",", Painted(image, x, opts)), $"band {lo}..{hi}, {n} samples, column {x}");
                    }
        }

        private static List<int> Painted(ImageBuffer image, int x, BandOptions opts)
        {
            var rows = new List<int>();
            for (int y = 0; y < image.Height; y++) if (!image.GetPixel(x, y).Equals(opts.Background)) rows.Add(y);
            return rows;
        }

        // ---------- HexBin: points on the plot's left edge ----------

        // A point on x = XMin in an odd row is as near column −1 as column 0, and the tie went to column −1, a hexagon wholly
        // outside the plot that clips to nothing: data starting at XMin lost 66 of 202 points from the picture.
        public void HexBin_LeftEdgePoints_LandInVisibleHexagons()
        {
            var frame = new PlotFrame(64, 14, 486, 432, 0, 10, 0, 100);
            var points = Enumerable.Range(0, 201).Select(i => (0.0, 0.5 * i)).ToList();
            var cells = HexBin.Compute(points, frame, 10);
            Check.Equal(201, cells.Sum(c => c.Count), "points");
            foreach (var c in cells)
            {
                Check.True(c.CenterX >= frame.Left, $"cell at x {c.CenterX:R} (left edge {frame.Left})");
                Check.True(c.DataX >= 0, "DataX " + c.DataX.ToString("R"));
            }

            // Any frame and radius: a point on the left edge never goes to a hexagon centred left of it.
            var rng = new Random(2723);
            for (int t = 0; t < 2000; t++)
            {
                double radius = 0.5 + rng.NextDouble() * 30, dy = radius * 1.5;
                var f = new PlotFrame(rng.Next(100), rng.Next(100), 50 + rng.Next(500), 50 + rng.Next(500), 0, 1, 0, 1);
                // On an odd row's hex edge: y from the plot's top at k·dy + the vertex offset, mapped back to data.
                int k = 2 * rng.Next(Math.Max(1, (int)(f.Height / dy / 2))) + 1;
                double py = k * dy + (rng.Next(2) == 0 ? 0 : (rng.NextDouble() - 0.5) * radius);
                if (py > f.Height) continue;
                var got = HexBin.Compute(new[] { (0.0, f.UnmapY(f.Top + py)) }, f, radius);
                Check.True(got.Count == 1 && got[0].CenterX > f.Left, $"trial {t}: cell at x {got[0].CenterX:R}, left edge {f.Left}");
            }
        }

        // ---------- Colormap: one rounding ----------

        // a + (b − a)·f rounded before the half-up rounding did: 255 · 0.00196078431372549 came to exactly 0.5 and gave 1,
        // though the exact value is under a half. Each channel is now the exact value rounded once.
        public void Colormap_Channel_RoundsTheExactValueOnce()
        {
            Check.Equal((byte)0, Colormap.Grayscale.MapFraction(0.00196078431372549).R);
            var rng = new Random(2724);
            for (int t = 0; t < 200000; t++)
            {
                int k = rng.Next(255);
                double f = (k + 0.5) / 255;
                f = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(f) + rng.Next(9) - 4);
                if (rng.Next(8) == 0) f = rng.NextDouble();
                // The exact 255·f rounded half up: floor(255·f + ½).
                int want = (int)BigInteger.Divide(2 * 255 * Scaled(f) + (BigInteger.One << 1074), (BigInteger)2 << 1074);
                byte got = Colormap.Grayscale.MapFraction(f).R;
                Check.Equal((byte)want, got, $"f {f:R}");
            }
        }
    }
}
