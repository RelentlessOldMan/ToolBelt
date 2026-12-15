using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using ToolBelt.Visualization;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Visualization
{
    // Regressions from review round 349 (charts, twenty-ninth pass): each test failed before its fix.
    public sealed class ChartsReview349Tests
    {
        private static readonly Rgba A = new Rgba(10, 20, 30), B = new Rgba(200, 100, 50), C = new Rgba(0, 250, 120);

        // ---------- Colormap: the side of a hard edge is the exact fraction's ----------

        // The segment was chosen on the double fraction and the channels settled on the exact one: 27.750000000000004 on
        // -30 … 54 is 4e-20 past a hard edge at 0.6875, but (v − min) / span rounds onto 0.6875 and took the color before
        // it (4,414 of 200,000 values near dyadic edges). A fraction that underflowed to 0 or rounded up to 1 likewise
        // took the end stop's color past a hard edge at that end.
        public void Colormap_HardEdge_SideIsTheExactFractions()
        {
            var edge = new Colormap((0, A), (0.6875, A), (0.6875, B), (1, B));
            Check.Equal(B, edge.MapBetween(27.750000000000004, -30, 54));
            Check.Equal(A, edge.MapBetween(27.75, -30, 54));
            // Hard edges at the ends: an underflowed fraction, and one rounded up to 1.
            var ends = new[] { (0.0, A), (0.0, B), (1.0, C), (1.0, A) };
            Check.Equal(B, new Colormap(ends).MapBetween(double.Epsilon, 0, 1e308));
            Check.Equal(C, new Colormap(ends).MapBetween(1 - 1.0 / (1L << 53), -1, 1));
            Check.Equal(Exact(ends, Scaled(double.Epsilon) << 1074, Scaled(1e308)), new Colormap(ends).MapBetween(double.Epsilon, 0, 1e308));

            var rng = new Random(3491);
            for (int trial = 0; trial < 40000; trial++)
            {
                // A hard edge at a dyadic position, a soft stop or two around it.
                double p = (1 + rng.Next(255)) / 256.0;
                var stops = new List<(double, Rgba)> { (0, Rand(rng)) };
                if (p > 0.1 && rng.Next(2) == 0) stops.Add((p / 2, Rand(rng)));
                stops.Add((p, Rand(rng))); stops.Add((p, Rand(rng)));
                if (p < 0.9 && rng.Next(2) == 0) stops.Add(((p + 1) / 2, Rand(rng)));
                stops.Add((1, Rand(rng)));
                var arr = stops.ToArray();
                var map = new Colormap(arr);
                double mn = Math.Round(rng.NextDouble() * 200 - 100, rng.Next(4)), mx = mn + Math.Round(1 + rng.NextDouble() * 200, rng.Next(4));
                double v = mn + p * (mx - mn);
                v = Step(v, rng.Next(5) - 2);
                if (!(v > mn && v < mx)) continue;
                BigInteger num = (Scaled(v) - Scaled(mn)) << 1074, den = Scaled(mx) - Scaled(mn);
                Check.Equal(Exact(arr, num, den), map.MapBetween(v, mn, mx), $"MapBetween({v:R}, {mn:R}, {mx:R}), edge {p}");
                double x = Step(p, rng.Next(3) - 1);
                Check.Equal(Exact(arr, Scaled(x), BigInteger.One), map.MapFraction(x), $"MapFraction({x:R}), edge {p}");
            }
        }

        // ---------- TimingDiagram: two tick labels when they fit ----------

        // At most plotW / 90 ticks on a tight 1-2-5 axis can leave a single tick: [0.004, 0.0942] on 327 px took 3, so a
        // step of 50 ms and one label, where 20 ms gives four labels that fit; and the thinning only ever lowered the cap.
        public void TimingDiagram_NarrowPlot_TwoTickLabelsWhenTheyFit()
        {
            var cases = new List<(double, double, double)> { (0.004, 0.0942, 403), (0.013, 0.822, 410), (900000, 8860000, 388) };
            var rng = new Random(3492);
            for (int i = 0; i < 1500; i++)
            {
                double t0 = Math.Round(rng.NextDouble() * 10, 3) * Math.Pow(10, rng.Next(-6, 7)), t1 = t0 + (0.05 + rng.NextDouble()) * Math.Pow(10, rng.Next(-6, 7));
                cases.Add((t0, t1, 380 + rng.Next(400)));
            }
            var tick = new Regex("<text x=@([^@]+)@ y=@[^@]+@ text-anchor=@(start|middle|end)@>([^<]*)</text>".Replace('@', '"'));
            var tickMark = new Regex(@"<line x1=@([^@]+)@ y1=@([^@]+)@ x2=@\1@ y2=@([^@]+)@ stroke=@#444@/>".Replace('@', '"'));
            // Wide labels: a denser step whose labels collide is not taken.
            Func<double, string> wide = v => "t = " + v.ToString("R", CultureInfo.InvariantCulture) + " seconds";
            foreach (var (t0, t1, width, format) in cases.Select(c => (c.Item1, c.Item2, c.Item3, (Func<double, string>?)null))
                .Concat(cases.Select(c => (c.Item1, c.Item2, c.Item3, (Func<double, string>?)wide))))
            {
                string svg = TimingDiagram.RenderSvg(new[] { TimingSignal.Digital("d", new (double, bool?)[] { (t0, false), (t1, true) }) },
                    new TimingDiagramOptions { Width = width, FormatTime = format });
                var spans = tick.Matches(svg).Cast<Match>().Select(m =>
                {
                    double x = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                    double lw = SvgUtils.EstimateTextWidth(m.Groups[3].Value, 11);
                    double start = m.Groups[2].Value == "end" ? x - lw : m.Groups[2].Value == "start" ? x : x - lw / 2;
                    return (Start: start, End: start + lw, Text: m.Groups[3].Value);
                }).ToList();
                if (format is null) Check.True(spans.Count >= 2, $"[{t0:R}, {t1:R}] at {width}: {string.Join(", ", spans.Select(sp => sp.Text))}");
                // A denser step is taken only when all its labels fit: none is left off.
                int tickMarks = tickMark.Matches(svg).Cast<Match>().Count(m =>
                    double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) - double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) == 4);
                // (Only two ticks too close for both labels leave one off.)
                if (!(format is not null && tickMarks == 2)) Check.Equal(tickMarks, spans.Count, $"[{t0:R}, {t1:R}] at {width}: labelled ticks");
                for (int k = 1; k < spans.Count; k++)
                    Check.True(spans[k].Start >= spans[k - 1].End + 4 - 1e-9, $"[{t0:R}, {t1:R}] at {width}: {spans[k - 1].Text} and {spans[k].Text} overlap");
            }
        }

        // x moved by k ulps (BitIncrement and BitDecrement are not on .NET Framework).
        private static double Step(double x, int k)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            if (x == 0) return k == 0 ? x : k * double.Epsilon;
            return BitConverter.Int64BitsToDouble(x > 0 ? bits + k : bits - k);
        }

        // ---------- TimingDiagram: a tick label wider than its room is squeezed ----------

        // Tick labels were the only TimingDiagram text never fitted: a custom FormatTime's 300-character label kept by the
        // thinning ended at the first tick and ran from about -3,061 to 60, nearly all of it off the canvas.
        public void TimingDiagram_WideTickLabel_StaysOnTheCanvas()
        {
            var text = new Regex("<text x=@([^@]+)@ y=@[^@]+@ text-anchor=@(start|middle|end)@( textLength=@([^@]+)@[^>]*)?>(W[^<]*)</text>".Replace('@', '"'));
            foreach (int chars in new[] { 30, 80, 300 })
            foreach (double width in new[] { 300.0, 900, 2000 })
            foreach (double end in new[] { 1, 1e4, 7.3e9 })
            {
                var o = new TimingDiagramOptions { Width = width, FormatTime = v => new string('W', chars) + v.ToString("R", CultureInfo.InvariantCulture) };
                string svg = TimingDiagram.RenderSvg(new[] { TimingSignal.Clock("clk", end / 4, 0, end) }, o);
                var labels = text.Matches(svg).Cast<Match>().ToList();
                Check.True(labels.Count >= 1, $"{chars} chars, width {width}, end {end}: labels");
                double prevEnd = double.NegativeInfinity;
                foreach (Match m in labels)
                {
                    double x = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                    double lw = m.Groups[4].Success ? double.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture) : SvgUtils.EstimateTextWidth(m.Groups[5].Value, 11);
                    double x0 = m.Groups[2].Value == "end" ? x - lw : m.Groups[2].Value == "start" ? x : x - lw / 2;
                    Check.True(x0 >= 1 - 1e-9 && x0 + lw <= width - 1 + 1e-9, $"{chars} chars, width {width}, end {end}: spans {x0}..{x0 + lw}");
                    Check.True(x0 >= prevEnd + 4 - 1e-9, $"{chars} chars, width {width}, end {end}: overlap");
                    // Squeezed, it takes the roomier side of its tick.
                    if (m.Groups[4].Success) Check.True(lw >= Math.Max(x - 2, width - 2 - x) - 1e-6, $"{chars} chars, width {width}, end {end}: {lw} wide at {x}");
                    prevEnd = x0 + lw;
                }
            }
        }

        private static Rgba Rand(Random rng) => new Rgba((byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256));

        // The color at position num/den (in units of 2^-1074), each channel rounded half away from zero; at a stop shared
        // by two, the segment before it (as Map does).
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
                    BigInteger t2 = 2 * (a * w + (b - a) * off) + w;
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
