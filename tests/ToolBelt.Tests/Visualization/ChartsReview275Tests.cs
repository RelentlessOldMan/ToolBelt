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
    // Regressions from review round 275 (charts, twenty-first pass): each test failed before its fix.
    public sealed class ChartsReview275Tests
    {
        private static readonly Rgba Ink = new Rgba(0, 0, 255);

        // ---------- SvgChart: bar widths ----------

        // Bars at ±1e308 are 2e308 apart, which overflowed and read as "no two bars": the axis was padded by half of 1, so
        // both bars sat on the frame's edges, cut to half width. They now keep the shape of bars at ±1 (bars nearer ±MaxValue than
        // their own half width are still cut: the axis cannot open past MaxValue).
        public void Svg_BarsSpacedPastMaxValue_KeepFullWidth()
        {
            double want = WidthOverSpacing(new[] { -1.0, 1 });
            foreach (double[] xs in new[] { new[] { -1e308, 1e308 }, new[] { -9e307, 9.5e307 }, new[] { -8.9e307, 8.9e307 } })
            {
                double got = WidthOverSpacing(xs);
                Check.True(Math.Abs(got - want) < 1e-3, $"bars at {xs[0]:R}, {xs[1]:R}: {got:R}, expected {want:R}");
            }
        }

        // A finite bar whose pixel overflows (1e300 on a 1e-10 range) is drawn, clipped at the top, but the width left it
        // out: bars at 0, 0.1 and 1 were sized by the gap from 0.1 to 1, ten times their spacing, and overlapped. A bar past
        // the edge now counts as one inside it does.
        public void Svg_BarPastTheTopEdge_CountsForTheWidth()
        {
            var o = new SvgChartOptions { Legend = false, YMin = 0, YMax = 1e-10, XMin = -0.5, XMax = 1.5 };
            double[] xs = { 0, 0.1, 1 };
            var inside = Rects(SvgChart.Render(new[] { new Series(new[] { 5e-11, 9e-11, 5e-11 }, Ink, PlotStyle.Bar, xs) }, o));
            foreach (double tall in new[] { 1e300, 1e-9, double.MaxValue, -1e300 })
            {
                var past = Rects(SvgChart.Render(new[] { new Series(new[] { 5e-11, tall, 5e-11 }, Ink, PlotStyle.Bar, xs) }, o));
                Check.Equal(3, past.Count, "bars for " + tall.ToString("R", CultureInfo.InvariantCulture));
                for (int i = 0; i < 3; i++)
                    Check.Equal(inside[i].W, past[i].W, $"bar {i} with {tall:R}");
            }
        }

        private static double WidthOverSpacing(double[] xs)
        {
            var r = Rects(SvgChart.Render(new[] { new Series(new[] { 1.0, 2 }, Ink, PlotStyle.Bar, xs) }, new SvgChartOptions { Legend = false }));
            Check.Equal(2, r.Count, "bars");
            return r[0].W / ((r[1].X + r[1].W / 2) - (r[0].X + r[0].W / 2));
        }

        private static List<(double X, double W)> Rects(string svg)
        {
            XNamespace ns = "http://www.w3.org/2000/svg";
            return XDocument.Parse(svg).Descendants(ns + "rect")
                .Where(r => string.Equals((string?)r.Attribute("fill"), "#0000ff", StringComparison.OrdinalIgnoreCase))
                .Select(r => (double.Parse((string)r.Attribute("x")!, CultureInfo.InvariantCulture), double.Parse((string)r.Attribute("width")!, CultureInfo.InvariantCulture)))
                .OrderBy(r => r.Item1).ToList();
        }

        // ---------- AxisTicks: flat ranges near the subnormals ----------

        // A flat range opened by 10% and still under the subnormal guard's 1e-300 span was opened again, and the tight
        // result handed back the caller's flat ends: Linear(4e-300, 4e-300, 6, false) had Min == Max and one tick, though
        // a flat range is opened so the axis has width.
        public void AxisTicks_TinyFlatRange_OpensTheAxis()
        {
            var values = new List<double> { 4e-300, 1e-301, 1e-320, double.Epsilon, 2.2250738585072014E-308, 5e-300, 6e-300, 0, 3, 1e300 };
            var rng = new Random(2751);
            for (int t = 0; t < 3000; t++) values.Add(Math.Pow(10, -rng.NextDouble() * 323) * (1 + rng.NextDouble()));
            foreach (double v0 in values)
                foreach (double v in new[] { v0, -v0 })
                    foreach (bool loose in new[] { false, true })
                    {
                        int maxTicks = 2 + (int)(Math.Abs(BitConverter.DoubleToInt64Bits(v) % 9));
                        Opened(AxisTicks.Linear(v, v, maxTicks, loose), v, $"Linear({v:R}, {maxTicks}, {loose})");
                        Opened(AxisTicks.Time(v, v, maxTicks, loose), v, $"Time({v:R}, {maxTicks}, {loose})");
                        if (v > 0)
                        {
                            TickSet log = AxisTicks.Log10(v, v, loose);
                            Opened(log, v, $"Log10({v:R}, {loose})");
                            Check.True(log.Min > 0, $"Log10({v:R}, {loose}): Min {log.Min:R} on a log axis");
                        }
                    }
        }

        private static void Opened(TickSet t, double v, string what)
        {
            Check.True(t.Min < t.Max, $"{what}: [{t.Min:R}, {t.Max:R}]");
            Check.True(t.Min <= v && v <= t.Max, $"{what}: the value outside [{t.Min:R}, {t.Max:R}]");
            Check.True(t.Count >= 1, $"{what}: no ticks");
            foreach (double x in t.Values) Check.True(x >= t.Min && x <= t.Max, $"{what}: tick {x:R} outside [{t.Min:R}, {t.Max:R}]");
        }

        // ---------- AxisTicks.FormatTime: one rounding ----------

        // Scaled by 10^decimals before rounding, a value just under a tie landed on it and rounded up: 23.65 (the double
        // 23.6499999999999986) printed "23.7s", 2376.645 "39:36.65". Each label is now the exact value rounded once.
        public void FormatTime_RoundsTheExactValueOnce()
        {
            Check.Equal("23.6s", AxisTicks.FormatTime(23.65, 30, 1));
            Check.Equal("39:36.64", AxisTicks.FormatTime(2376.645, 3000, 2));
            var rng = new Random(2752);
            for (int t = 0; t < 200000; t++)
            {
                int d = rng.Next(7);
                double span = rng.Next(3) switch { 0 => 30, 1 => 3000, _ => 300000 };
                double magnitude = span < 60 ? 60 : span < 3600 ? 3600 : 360000;
                // On (or a few ulps off) a tie at d decimals.
                double v = (Math.Floor(rng.NextDouble() * magnitude * Math.Pow(10, d)) + 0.5) / Math.Pow(10, d);
                v = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(v) + rng.Next(7) - 3);
                if (rng.Next(6) == 0) v = rng.NextDouble() * magnitude;
                if (rng.Next(4) == 0) v = -v;
                Check.Equal(Reference(v, span, d), AxisTicks.FormatTime(v, span, d), $"FormatTime({v:R}, {span}, {d})");
            }
        }

        // |v| · 10^d rounded half away from zero on the exact double, then split into h, m, s.
        private static string Reference(double v, double span, int d)
        {
            BigInteger p = BigInteger.Pow(10, d), one = BigInteger.One << 1074;
            BigInteger n = (2 * Scaled(Math.Abs(v)) * p + one) / (2 * one);
            BigInteger whole = n / p, frac = n % p;
            string fraction = d == 0 ? "" : "." + frac.ToString(CultureInfo.InvariantCulture).PadLeft(d, '0');
            string sign = v < 0 && n > 0 ? "-" : "";
            if (span < 60) return sign + whole.ToString(CultureInfo.InvariantCulture) + fraction + "s";
            long w = (long)whole, s = w % 60, m = w / 60 % 60, h = w / 3600;
            string secs = s.ToString("00", CultureInfo.InvariantCulture) + fraction;
            return span < 3600
                ? sign + (w / 60).ToString(CultureInfo.InvariantCulture) + ":" + secs
                : sign + h.ToString(CultureInfo.InvariantCulture) + ":" + m.ToString("00", CultureInfo.InvariantCulture) + ":" + secs;
        }

        // v · 2^1074, exactly (v ≥ 0).
        private static BigInteger Scaled(double v)
        {
            long bits = BitConverter.DoubleToInt64Bits(v);
            int biased = (int)((bits >> 52) & 0x7FF);
            return new BigInteger((bits & 0xFFFFFFFFFFFFFL) | (biased == 0 ? 0 : 1L << 52)) << (Math.Max(1, biased) - 1);
        }

        // ---------- BoxPlot: outliers on half rows ----------

        // Outlier markers rounded their row to even, where the box, median and caps (DrawLineClipped) round halves away
        // from zero: an outlier at 2.5 sat on row 2 and a cap at 2.5 on row 3. They now round as the lines do.
        public void BoxPlot_OutlierOnAHalfRow_RoundsAsTheLines()
        {
            var opts = new BoxPlotOptions { Margin = 0, DrawFrame = false, Min = 0, Max = 100 };
            var rng = new Random(2753);
            for (int t = 0; t < 400; t++)
            {
                double v = t < 100 ? t + 0.5 : rng.Next(400) / 4.0;
                if (Math.Abs(v - 50) < 4) continue;
                var img = BoxPlot.Render(40, 101, new[] { new[] { 50.0, 50, 50, 50, 50, v } }, opts);
                double oy = 100 - v / 100 * 100; // BoxPlot's own mapping, (v − min) / range · height
                int row = (int)Math.Round(oy, MidpointRounding.AwayFromZero);
                var want = Enumerable.Range(row - 1, 3).Where(y => y >= 0 && y <= 100).ToList();
                var got = new List<int>();
                for (int y = 0; y < img.Height; y++)
                    for (int x = 0; x < img.Width; x++)
                        if (img.GetPixel(x, y).Equals(opts.OutlierColor)) { got.Add(y); break; }
                Check.Equal(string.Join(",", want), string.Join(",", got), "outlier at " + v.ToString("R", CultureInfo.InvariantCulture));
            }
        }
    }
}
