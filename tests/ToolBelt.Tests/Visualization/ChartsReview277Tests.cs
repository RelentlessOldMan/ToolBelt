using System;
using System.Linq;
using ToolBelt.Visualization;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Visualization
{
    // Regressions from review round 277 (charts, twenty-second pass): each test failed before its fix.
    public sealed class ChartsReview277Tests
    {
        // ---------- TimingSignal.Clock: the last edge ----------

        // The loop ran ceil((end − start) / period) times, and that quotient rounded down onto a whole number dropped the
        // last edge before the end: period 0.5 from −0.00474 to 0.49526000000000003 gave one rising edge, not two. Every
        // edge start + k·period below the end is drawn now.
        public void Clock_LastEdgeBeforeTheEnd_IsKept()
        {
            Check.Equal(2, Rising(TimingSignal.Clock("c", 0.5, -0.00474, 0.49526000000000003)), "period 0.5");
            Check.Equal(7, Rising(TimingSignal.Clock("c", 1.16, -0.004, 6.956)), "period 1.16");

            var rng = new Random(2771);
            for (int t = 0; t < 20000; t++)
            {
                // Windows a whole number of periods long, give or take an ulp, where the quotient rounds either way.
                double period = Math.Round(0.1 + rng.NextDouble() * 3, rng.Next(1, 5));   // never 0: the reference loop needs a step
                double start = Math.Round((rng.NextDouble() - 0.5) * 20, rng.Next(1, 6));
                int n = 1 + rng.Next(60);
                double end = start + n * period;
                end = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(end) + rng.Next(5) - 2);
                if (!(end > start)) continue;
                int want = 0;
                while (start + want * period < end) want++;
                Check.Equal(want, Rising(TimingSignal.Clock("c", period, start, end)), $"trial {t}: period {period:R}, {start:R} to {end:R}");
            }
        }

        private static int Rising(TimingSignal s) => s.Changes.Count(c => c.Value == "1");

        // ---------- Argument checks ----------

        // A colorbar width under int.MaxValue but past ImageBuffer's pixel cap failed in ImageBuffer, naming its own
        // "width"; the int-overflow case already named options.
        public void Waterfall_ColorbarPastThePixelCap_NamesOptions()
        {
            foreach (int w in new[] { 536870900, 536870893, 300_000_000 })
            {
                var e = Check.Throws<ArgumentOutOfRangeException>(() => Waterfall.RenderImage(new double[,] { { 1 }, { 2 } }, new WaterfallOptions { ColorbarWidth = w }));
                Check.Equal("options", e.ParamName, "ColorbarWidth " + w);
            }
            ImageBuffer ok = Waterfall.RenderImage(new double[,] { { 1 } }, new WaterfallOptions { ColorbarWidth = 1000 });
            Check.True(ok.Width > 1000, "a colorbar that fits");
        }

        // Panels too large together named "gap", even at gap 0; the gap is named now only when the gutters overflow.
        public void Compose_PanelsTooLargeTogether_NamePanels()
        {
            var panel = new ImageBuffer(50000, 1);
            var many = Enumerable.Repeat(panel, 11000).ToList();
            foreach (int gap in new[] { 0, 1 })
            {
                var e = Check.Throws<ArgumentException>(() => MultiPanel.Compose(many, columns: 1, gap: gap));
                Check.Equal("panels", e.ParamName, "gap " + gap);
            }
            var small = new[] { new ImageBuffer(2, 2) };
            var g = Check.Throws<ArgumentOutOfRangeException>(() => MultiPanel.Compose(small, columns: 1, gap: 30000));
            Check.Equal("gap", g.ParamName, "a gap that overflows on its own");
        }

        // A NaN span fails both span tests, so it chose h:mm:ss without a word.
        public void FormatTime_NaNSpan_Throws()
        {
            var e = Check.Throws<ArgumentOutOfRangeException>(() => AxisTicks.FormatTime(5, double.NaN));
            Check.Equal("span", e.ParamName);
            Check.Equal("1:02:05", AxisTicks.FormatTime(3725, double.PositiveInfinity));
        }

        // ---------- AxisTicks.Time: labels from 2^53 s ----------

        // Labels from 2^53 s were v.ToString("E" + n), and on .NET Framework that gives 15 significant digits and pads the
        // rest with zeros: ticks 10 s apart near 1e17 s read alike there and fell back to the linear labels, where .NET 8
        // printed them. Each label is now v's exact digits rounded once, halves away from zero, on every runtime.
        public void Time_HugeLabels_HaveExactDigits()
        {
            System.Reflection.MethodInfo m = typeof(AxisTicks).GetMethod("ExponentSeconds", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            Check.NotNull(m, "AxisTicks.ExponentSeconds is missing");
            Check.Equal("1.0000000000000002e+17s", (string)m.Invoke(null, new object[] { 100000000000000016.0, 16.0 })!);
            Check.Equal("1e+17s", (string)m.Invoke(null, new object[] { 99995e12, 1e16 })!, "a carry into the next power of ten");
            Check.Equal("-1e+17s", (string)m.Invoke(null, new object[] { -99995e12, 1e16 })!, "a carry, negative");
            var rng = new Random(2773);
            for (int t = 0; t < 20000; t++)
            {
                double v = Math.Pow(10, 15.96 + rng.NextDouble() * (t % 3 == 0 ? 292 : 4)) * (rng.Next(2) == 0 ? 1 : -1);
                double step = Math.Pow(10, Math.Floor(Math.Log10(Math.Abs(v))) - rng.Next(18)) * new[] { 1, 2, 5 }[rng.Next(3)];
                Check.Equal(Exponent(v, step), (string)m.Invoke(null, new object[] { v, step })!, $"ExponentSeconds({v:R}, {step:R})");
            }

            // Ticks 16 s apart near 1e17 s keep their own labels (on .NET Framework they read alike and fell back to the
            // linear labels).
            TickSet ts = AxisTicks.Time(1e17, 1e17 + 60, 6);
            Check.True(ts.Count >= 2, "ticks");
            for (int i = 0; i < ts.Count; i++)
                Check.Equal(Exponent(ts.Values[i], ts.Step), ts.Labels[i], string.Join(" ", ts.Labels));
        }

        // v's exact decimal digits (v is a whole number from 2^53), rounded half away from zero to ExponentSeconds' count.
        private static string Exponent(double v, double step)
        {
            int digits = Math.Max(4, Math.Min(17, (int)Math.Floor(Math.Log10(Math.Abs(v))) - (int)Math.Floor(Math.Log10(step)) + 2));
            string all = new System.Numerics.BigInteger(Math.Abs(v)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            int exponent = all.Length - 1;
            all = all.PadRight(digits + 1, '0');
            var kept = System.Numerics.BigInteger.Parse(all.Substring(0, digits), System.Globalization.CultureInfo.InvariantCulture);
            if (all[digits] >= '5') kept += 1;
            string d = kept.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (d.Length > digits) { exponent++; d = d.Substring(0, digits); }
            string mantissa = d.Substring(0, 1) + (digits > 1 ? "." + d.Substring(1) : "");
            if (mantissa.IndexOf('.') >= 0) mantissa = mantissa.TrimEnd('0').TrimEnd('.');
            return (v < 0 ? "-" : "") + mantissa + "e+" + exponent.ToString(System.Globalization.CultureInfo.InvariantCulture) + "s";
        }

        // ---------- Histogram.Render: half pixels ----------

        // Bar edges and heights rounded halves to even, where the rest of the charts round them away from zero: a bar of
        // exactly 6.5 pixels drew 6 high. Each is now the exact value rounded once, halves up.
        public void Histogram_HalfPixelBars_RoundUp()
        {
            var opts = new HistogramOptions { Margin = 0, DrawFrame = false, Min = 0, Max = 2 };
            ImageBuffer img = Histogram.Render(20, 13, new[] { 0.5, 1.5, 1.5 }, 2, opts);
            Check.Equal(7, Height(img, 2, opts), "a 6.5-pixel bar");

            var rng = new Random(2772);
            for (int t = 0; t < 600; t++)
            {
                int width = 4 + rng.Next(60), height = 2 + rng.Next(40), bins = 1 + rng.Next(Math.Min(width, 12));
                var data = new System.Collections.Generic.List<double>();
                int n = 1 + rng.Next(40);
                for (int i = 0; i < n; i++) data.Add((rng.Next(bins) + 0.5) / bins);
                var o = new HistogramOptions { Margin = 0, DrawFrame = false, Min = 0, Max = 1 };
                var counts = new int[bins];
                foreach (double v in data) counts[(int)(v * bins)]++;
                int max = counts.Max();
                ImageBuffer im = Histogram.Render(width, height, data, bins, o);
                // Bin b covers columns [round(b·w/bins), round((b+1)·w/bins)), halves up (at least one wide while
                // bins ≤ width); its height is round(count·h/max), halves up. Every column is checked.
                for (int x = 0; x < width; x++)
                {
                    int b = bins - 1;
                    while ((2 * b * width + bins) / (2 * bins) > x) b--;
                    int want = (int)((2L * counts[b] * height + max) / (2L * max));
                    Check.Equal(want, Height(im, x, o), $"trial {t}: column {x} in bin {b} of {bins}, {counts[b]} of {max}, {width} x {height}");
                }
            }
        }

        private static int Height(ImageBuffer img, int x, HistogramOptions o)
        {
            int h = 0;
            for (int y = 0; y < img.Height; y++) if (img.GetPixel(x, y).Equals(o.BarColor)) h++;
            return h;
        }
    }
}
