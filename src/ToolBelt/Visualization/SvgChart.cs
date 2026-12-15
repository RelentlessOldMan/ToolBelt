// ToolBelt drop-in — also copy Visualization/ImageBuffer.cs, LinePlot.cs (Series), PlotFrame.cs, AxisTicks.cs,
// SvgUtils.cs and Annotations.cs.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ToolBelt.Visualization
{
    /// <summary>How an axis is scaled and labelled.</summary>
    public enum AxisKind
    {
        /// <summary>Linear, with 1-2-5 ticks.</summary>
        Linear,
        /// <summary>Base-10 logarithmic, with decade ticks (non-positive values are skipped).</summary>
        Log,
        /// <summary>Linear in seconds, with clock-friendly ticks labelled m:ss / h:mm:ss.</summary>
        Time,
    }

    /// <summary>Options for <see cref="SvgChart"/>.</summary>
    public sealed class SvgChartOptions
    {
        public double Width { get; set; } = 640;
        public double Height { get; set; } = 400;
        public string? Title { get; set; }
        public string? XLabel { get; set; }
        public string? YLabel { get; set; }
        public AxisKind XAxis { get; set; } = AxisKind.Linear;
        public AxisKind YAxis { get; set; } = AxisKind.Linear;

        /// <summary>Explicit axis limits; any left null are taken from the data (rounded out to nice ticks).</summary>
        public double? XMin { get; set; }
        public double? XMax { get; set; }
        public double? YMin { get; set; }
        public double? YMax { get; set; }

        public int MaxXTicks { get; set; } = 8;
        public int MaxYTicks { get; set; } = 6;
        public bool Grid { get; set; } = true;

        /// <summary>Draw a legend (only when at least one series has a name).</summary>
        public bool Legend { get; set; } = true;

        /// <summary>Show tick labels — multi-panel figures hide them on panels that share an axis.</summary>
        public bool ShowXTickLabels { get; set; } = true;
        public bool ShowYTickLabels { get; set; } = true;

        public double FontSize { get; set; } = 12;
        public string FontFamily { get; set; } = "sans-serif";
        public Rgba Background { get; set; } = Rgba.White;
        public Rgba AxisColor { get; set; } = new Rgba(64, 64, 64);
        public Rgba GridColor { get; set; } = new Rgba(226, 226, 226);

        /// <summary>Overlays drawn in data coordinates; their values are included when auto-ranging.</summary>
        public Annotations? Annotations { get; set; }

        /// <summary>
        /// Minimum margins around the plot area. Leave at 0 for automatic margins; multi-panel figures raise them
        /// so neighbouring panels' plot areas line up exactly.
        /// </summary>
        public double MinMarginLeft { get; set; }
        public double MinMarginTop { get; set; }
        public double MinMarginRight { get; set; }
        public double MinMarginBottom { get; set; }

        // The sizes the tick caps are taken from when not the canvas: MultiPanel measures a panel's margins at the panel
        // size and draws it at its column's, and a cap taken from each chose coarser ticks, longer labels and a wider
        // margin than planned (plot areas in one column 6.7 px apart).
        internal double? TickCapWidth { get; set; }
        internal double? TickCapHeight { get; set; }

        /// <summary>A shallow copy (the <see cref="Annotations"/> instance is shared).</summary>
        public SvgChartOptions Clone() => (SvgChartOptions)MemberwiseClone();
    }

    /// <summary>
    /// A self-contained SVG XY chart — line, scatter and bar series with titled, ticked axes (linear, log or
    /// time), gridlines, a legend and an <see cref="Visualization.Annotations"/> overlay. The vector, labelled
    /// counterpart of the raster <see cref="LinePlot"/>, meant for reports: <see cref="Render"/> gives a complete
    /// standalone document, <see cref="RenderElement"/> a bare <c>&lt;svg&gt;</c> element to inline into HTML or
    /// nest in a multi-panel figure, and <see cref="Layout"/> the exact <see cref="PlotFrame"/> used.
    /// <para>
    /// Auto-ranged axes round out to nice tick values and include annotation values (so limit lines stay
    /// visible) and, for bar series, zero. Non-finite points break a line rather than failing. Drawing is
    /// clipped geometrically to the plot area, so explicit limits narrower than the data are safe and no SVG ids
    /// are emitted — any number of charts can share one page. Output is deterministic for identical input.
    /// </para>
    /// </summary>
    public static class SvgChart
    {
        /// <summary>A complete standalone SVG document (with XML declaration).</summary>
        public static string Render(IReadOnlyList<Series> series, SvgChartOptions? options = null)
            => "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" + RenderElement(series, options);

        /// <summary>
        /// A bare <c>&lt;svg&gt;</c> element (no XML declaration), optionally positioned at (<paramref name="x"/>,
        /// <paramref name="y"/>) — for inline HTML or nesting inside another SVG.
        /// </summary>
        public static string RenderElement(IReadOnlyList<Series> series, SvgChartOptions? options = null, double x = 0, double y = 0)
        {
            // Checked up front: they failed inside SvgUtils.Number, naming its "value".
            if (double.IsNaN(x) || double.IsInfinity(x)) throw new ArgumentOutOfRangeException(nameof(x), x, "x must be finite.");
            if (double.IsNaN(y) || double.IsInfinity(y)) throw new ArgumentOutOfRangeException(nameof(y), y, "y must be finite.");
            options ??= new SvgChartOptions();
            var layout = ComputeLayout(series, options);
            PlotFrame f = layout.Frame;
            double fs = options.FontSize;
            var sb = new StringBuilder();

            sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\"");
            if (x != 0 || y != 0) sb.Append(" x=\"").Append(SvgUtils.Number(x)).Append("\" y=\"").Append(SvgUtils.Number(y)).Append('"');
            sb.Append(" width=\"").Append(SvgUtils.Number(options.Width)).Append("\" height=\"").Append(SvgUtils.Number(options.Height))
              .Append("\" viewBox=\"0 0 ").Append(SvgUtils.Number(options.Width)).Append(' ').Append(SvgUtils.Number(options.Height))
              .Append("\" font-family=\"").Append(SvgUtils.EscapeAttribute(options.FontFamily))
              .Append("\" font-size=\"").Append(SvgUtils.Number(fs)).Append("\">\n");
            sb.Append("<rect width=\"").Append(SvgUtils.Number(options.Width)).Append("\" height=\"").Append(SvgUtils.Number(options.Height))
              .Append("\" ").Append(SvgUtils.FillAttributes(options.Background)).Append("/>\n");

            if (options.Grid) Grid(sb, layout, options);
            if (options.Annotations != null)
                sb.Append(options.Annotations.ToSvg(f, fs * 0.9, options.FontFamily, AnnotationLayer.Background));

            for (int i = 0; i < series.Count; i++)
                DrawSeries(sb, series[i], f, layout.BarWidth);

            if (options.Annotations != null)
                sb.Append(options.Annotations.ToSvg(f, fs * 0.9, options.FontFamily, AnnotationLayer.Foreground));

            Axes(sb, layout, options);
            if (options.Legend) Legend(sb, series, f, options);
            sb.Append("</svg>\n");
            return sb.ToString();
        }

        /// <summary>The plot area and data ranges <see cref="Render"/> would use for these arguments.</summary>
        public static PlotFrame Layout(IReadOnlyList<Series> series, SvgChartOptions? options = null)
            => ComputeLayout(series, options ?? new SvgChartOptions()).Frame;

        // As Layout, also saying which axes fell to the placeholder range (no limits and no usable data).
        internal static PlotFrame LayoutWithPlaceholders(IReadOnlyList<Series> series, SvgChartOptions options, out bool xPlaceholder, out bool yPlaceholder)
        {
            ChartLayout l = ComputeLayout(series, options);
            xPlaceholder = l.XPlaceholder; yPlaceholder = l.YPlaceholder;
            return l.Frame;
        }

        // ---------- layout ----------

        private sealed class ChartLayout
        {
            public PlotFrame Frame;
            public TickSet XTicks = null!;
            public TickSet YTicks = null!;
            public double BarWidth;
            public bool XPlaceholder, YPlaceholder;
        }

        private static ChartLayout ComputeLayout(IReadOnlyList<Series> series, SvgChartOptions o)
        {
            if (series is null) throw new ArgumentNullException(nameof(series));
            for (int i = 0; i < series.Count; i++)
            {
                if (series[i] is null) throw new ArgumentException($"Series {i} is null.", nameof(series));
                // The caller's lists can change length after the Series is made; that indexed past the end mid-render.
                if (!series[i].CountsAgree) throw new ArgumentException($"Series {i}: x and y no longer have the same length.", nameof(series));
            }
            // ∞ passed these checks and failed in PlotFrame or EstimateTextWidth, naming "width" or "fontSize"; NaN axis limits
            // failed in AxisTicks, naming "min".
            if (!(o.Width > 0) || !(o.Height > 0) || double.IsInfinity(o.Width) || double.IsInfinity(o.Height))
                throw new ArgumentOutOfRangeException("options", "Width and height must be positive and finite.");
            if (!(o.FontSize > 0) || double.IsInfinity(o.FontSize)) throw new ArgumentOutOfRangeException("options", "FontSize must be positive and finite.");
            // An undefined axis kind fell to linear ticks with no error.
            if (!KnownAxis(o.XAxis) || !KnownAxis(o.YAxis)) throw new ArgumentOutOfRangeException("options", "XAxis and YAxis must be Linear, Log or Time.");
            if (!Finite(o.XMin) || !Finite(o.XMax) || !Finite(o.YMin) || !Finite(o.YMax))
                throw new ArgumentOutOfRangeException("options", "Axis limits must be finite.");
            // A reversed pair was swapped without a word (ErrorBarChart and HeatMap reject it), and a non-positive log
            // limit failed naming "explicitMin", a private helper's parameter.
            // An equal pair drew every point on the centre line, data outside it included (the siblings reject it too).
            if (o.XMin >= o.XMax || o.YMin >= o.YMax) throw new ArgumentException("An axis minimum is not below its maximum.", "options");
            if (o.XAxis == AxisKind.Log && (o.XMin <= 0 || o.XMax <= 0) || o.YAxis == AxisKind.Log && (o.YMin <= 0 || o.YMax <= 0))
                throw new ArgumentOutOfRangeException("options", "A log axis needs strictly positive limits.");
            if (o.FontFamily is null) throw new ArgumentException("FontFamily must not be null.", "options");
            if (o.MaxXTicks < 2 || o.MaxYTicks < 2) // failed inside AxisTicks as "maxTicks"
                throw new ArgumentOutOfRangeException("options", "MaxXTicks and MaxYTicks must be at least 2.");

            // Data extents (finite values only; non-positive values cannot appear on a log axis).
            double? dxMin = null, dxMax = null, dyMin = null, dyMax = null;
            bool anyBar = false;
            foreach (Series s in series)
            {
                anyBar |= s.Style == PlotStyle.Bar;
                for (int i = 0; i < s.Y.Count; i++)
                {
                    double xv = s.X?[i] ?? i, yv = s.Y[i];
                    if (!Usable(xv, o.XAxis) || !Usable(yv, o.YAxis)) continue;
                    Extend(ref dxMin, ref dxMax, xv);
                    Extend(ref dyMin, ref dyMax, yv);
                }
            }
            if (o.Annotations != null)
            {
                var e = o.Annotations.ExtentsWhere(v => Usable(v, o.XAxis), v => Usable(v, o.YAxis));
                if (e.XMin is double ax0) Extend(ref dxMin, ref dxMax, ax0);
                if (e.XMax is double ax1) Extend(ref dxMin, ref dxMax, ax1);
                if (e.YMin is double ay0) Extend(ref dyMin, ref dyMax, ay0);
                if (e.YMax is double ay1) Extend(ref dyMin, ref dyMax, ay1);
            }
            if (anyBar && o.YAxis != AxisKind.Log) Extend(ref dyMin, ref dyMax, 0);
            if (anyBar && o.XAxis != AxisKind.Log && dxMin.HasValue)
            {
                // Bars are centred on their x, so the axis must reach half a slot past the end bars (they were
                // cut to half width). The slot is the closest spacing of bar centres, else 1.
                double gap = BarSpacing(series, o.YAxis);
                // Held finite: bars at 0 and 1.7e308 padded the axis to ±∞, which AxisTicks refused (naming its "min").
                Extend(ref dxMin, ref dxMax, Math.Max(-double.MaxValue, dxMin.Value - gap / 2));
                Extend(ref dxMin, ref dxMax, Math.Min(double.MaxValue, dxMax!.Value + gap / 2));
            }

            // More ticks than pixels cannot be drawn; MaxXTicks = 100 000 000 spent seconds building them.
            var (xTicks, xMin, xMax) = AxisRange(dxMin, dxMax, o.XMin, o.XMax, o.XAxis, CapTicks(o.MaxXTicks, o.TickCapWidth ?? o.Width));
            var (yTicks, yMin, yMax) = AxisRange(dyMin, dyMax, o.YMin, o.YMax, o.YAxis, CapTicks(o.MaxYTicks, o.TickCapHeight ?? o.Height));

            double fs = o.FontSize;
            double maxYLabel = 0;
            if (o.ShowYTickLabels)
                foreach (string l in yTicks.Labels) maxYLabel = Math.Max(maxYLabel, SvgUtils.EstimateTextWidth(l, 1) * fs);
            double lastXLabel = o.ShowXTickLabels && xTicks.Count > 0 ? SvgUtils.EstimateTextWidth(xTicks.Labels[xTicks.Count - 1], 1) * fs : 0;
            double firstXLabel = o.ShowXTickLabels && xTicks.Count > 0 ? SvgUtils.EstimateTextWidth(xTicks.Labels[0], 1) * fs : 0;

            double top = 12 + (string.IsNullOrEmpty(o.Title) ? 0 : fs * 1.35 + 8);
            double left = 10 + (string.IsNullOrEmpty(o.YLabel) ? 0 : fs + 8) + (o.ShowYTickLabels ? maxYLabel + 9 : 0);
            double bottom = 10 + (o.ShowXTickLabels ? fs + 8 : 0) + (string.IsNullOrEmpty(o.XLabel) ? 0 : fs + 8);
            double right = Math.Max(14, lastXLabel / 2 + 6);
            // Half the first x label hangs left of the plot: with no y tick labels it started off the canvas.
            left = Math.Max(left, firstXLabel / 2 + 6);
            // NaN made every margin NaN and failed inside PlotFrame, naming its "width".
            if (double.IsNaN(o.MinMarginLeft + o.MinMarginTop + o.MinMarginRight + o.MinMarginBottom)
                || double.IsPositiveInfinity(Math.Max(Math.Max(o.MinMarginLeft, o.MinMarginTop), Math.Max(o.MinMarginRight, o.MinMarginBottom))))
                throw new ArgumentOutOfRangeException("options", "MinMarginLeft, MinMarginTop, MinMarginRight and MinMarginBottom must not be NaN or +∞.");
            left = Math.Max(left, o.MinMarginLeft);
            top = Math.Max(top, o.MinMarginTop);
            right = Math.Max(right, o.MinMarginRight);
            bottom = Math.Max(bottom, o.MinMarginBottom);
            double pw = o.Width - left - right, ph = o.Height - top - bottom;
            if (pw < 20 || ph < 20)
                throw new ArgumentException(TooSmallMessage, "options");

            var frame = new PlotFrame(left, top, pw, ph, xMin, xMax, yMin, yMax, o.XAxis == AxisKind.Log, o.YAxis == AxisKind.Log);
            return new ChartLayout
            {
                Frame = frame, XTicks = xTicks, YTicks = yTicks, BarWidth = BarWidth(series, frame),
                XPlaceholder = dxMin is null && o.XMin is null && o.XMax is null,
                YPlaceholder = dyMin is null && o.YMin is null && o.YMax is null,
            };
        }

        private static (TickSet Ticks, double Min, double Max) AxisRange(
            double? dataMin, double? dataMax, double? explicitMin, double? explicitMax, AxisKind kind, int maxTicks)
        {
            double lo = explicitMin ?? dataMin ?? (kind == AxisKind.Log ? 1 : 0);
            double hi = explicitMax ?? dataMax ?? (kind == AxisKind.Log ? 10 : 1);
            if (explicitMin.HasValue != explicitMax.HasValue && !(lo < hi))
            {
                // One explicit limit past all the data: open the axis beyond it. (Swapping made the range
                // [limit, limit], which put every point on the centre line.)
                // Held at ±MaxValue: XMin = 1.7e308 opened to ∞ and failed in AxisTicks, naming "min".
                if (explicitMin.HasValue) hi = Math.Min(double.MaxValue, kind == AxisKind.Log ? lo * 10 : lo + Math.Max(1, Math.Abs(lo) * 0.1));
                else lo = Math.Max(-double.MaxValue, kind == AxisKind.Log ? hi / 10 : hi - Math.Max(1, Math.Abs(hi) * 0.1));
                // A limit at ±MaxValue cannot open past itself: XMin = MaxValue stayed MaxValue..MaxValue, and data wholly
                // below it was drawn on the centre line. It opens one step inside instead, which puts that data off the plot.
                // On a log axis the same at the bottom: YMax = 5e-324 opened to 5e-324 / 10 = 0 and threw for a non-positive limit.
                if (kind == AxisKind.Log && hi > 0 && !(lo > 0)) lo = double.Epsilon;
                if (!(lo < hi) && (kind != AxisKind.Log || lo > 0))
                {
                    // On a log axis one step is no width at all (both ends have the same log10): a millionth of the limit.
                    if (explicitMin.HasValue) lo = kind == AxisKind.Log ? double.MaxValue * 0.999999 : 1.7976931348623155E+308;
                    else hi = kind == AxisKind.Log ? 2 * double.Epsilon : -1.7976931348623155E+308;
                }
            }
            if (lo > hi) (lo, hi) = (hi, lo);
            if (kind == AxisKind.Log && (!(lo > 0) || !(hi > 0)))
                throw new ArgumentOutOfRangeException("options", "A log axis needs strictly positive limits.");
            bool tight = explicitMin.HasValue && explicitMax.HasValue;

            TickSet ticks = kind switch
            {
                AxisKind.Log => AxisTicks.Log10(lo, hi, loose: !tight),
                AxisKind.Time => AxisTicks.Time(lo, hi, maxTicks, loose: !tight),
                _ => AxisTicks.Linear(lo, hi, maxTicks, loose: !tight),
            };
            // Log10 takes no tick count (and its tight fallback asks Linear for 6), so MaxXTicks was ignored on a log axis:
            // 1e-300..1e300 with MaxXTicks = 3 drew 601 decade labels. Every k-th tick is kept, the first always.
            if (kind == AxisKind.Log && ticks.Count > maxTicks) ticks = Thin(ticks, maxTicks);
            double min = explicitMin ?? ticks.Min, max = explicitMax ?? ticks.Max;
            if (min > max) (min, max) = (max, min);
            // The limit itself came back past the opened range's ticks (nothing lies past ±MaxValue, or below the smallest
            // double on a log axis), flat again: the opened range is the axis.
            if (!(min < max) && lo < hi) { min = lo; max = hi; }
            return (ticks, min, max);
        }

        internal static bool KnownAxis(AxisKind k) => k >= AxisKind.Linear && k <= AxisKind.Time;

        // MultiPanel sets each panel's size from its own options, so it tells this failure apart and names those.
        internal const string TooSmallMessage = "The chart is too small for its labels; increase Width/Height or reduce FontSize.";

        private static bool Finite(double? v) => v is not double d || !double.IsNaN(d) && !double.IsInfinity(d);

        private static TickSet Thin(TickSet ticks, int maxTicks)
        {
            int stride = (ticks.Count - 1 + maxTicks - 2) / (maxTicks - 1);   // ⌈(n − 1) / (maxTicks − 1)⌉: at most maxTicks kept
            var values = new List<double>();
            var labels = new List<string>();
            for (int i = 0; i < ticks.Count; i += stride) { values.Add(ticks.Values[i]); labels.Add(ticks.Labels[i]); }
            // Decades (consecutive ticks a factor 10 apart; Linear's ticks, multiples of their step, never are) step by
            // 10^stride, Linear's fallback ticks by stride steps.
            bool decades = ticks.Values[1] / ticks.Values[0] > 9.5;
            double step = decades ? Math.Min(double.MaxValue, Math.Pow(10, stride)) : ticks.Step * stride;
            return new TickSet(values, labels, step, ticks.Min, ticks.Max);
        }

        private static int CapTicks(int maxTicks, double pixels)
            => maxTicks < 2 ? maxTicks : (int)Math.Min(maxTicks, Math.Max(2, Math.Min(pixels, 10000)));

        private static double BarSpacing(IReadOnlyList<Series> series, AxisKind yAxis)
        {
            double best = double.PositiveInfinity;
            bool found = false;
            foreach (Series s in series)
            {
                if (s.Style != PlotStyle.Bar) continue;
                var xs = new List<double>();
                for (int i = 0; i < s.Y.Count; i++)
                {
                    // Only bars that are drawn, as BarWidth: a NaN-y sample 2e-12 from a bar padded the axis by 1e-12, so
                    // the end bars were cut to half width.
                    double x = s.X?[i] ?? i, y = s.Y[i];
                    if (double.IsNaN(y) || double.IsInfinity(y) || (yAxis == AxisKind.Log && !(y > 0))) continue;
                    if (!double.IsNaN(x) && !double.IsInfinity(x)) xs.Add(x);
                }
                xs.Sort();
                // A gap that overflows (bars at ±1e308) is still a gap: read as "no two bars", it padded the axis by
                // half of 1, so the end bars were cut to half width. The caller holds the padded ends finite.
                for (int i = 1; i < xs.Count; i++)
                    if (xs[i] > xs[i - 1]) { best = Math.Min(best, xs[i] - xs[i - 1]); found = true; }
            }
            return found ? best : 1;
        }

        private static double BarWidth(IReadOnlyList<Series> series, PlotFrame f)
        {
            double best = double.PositiveInfinity;
            foreach (Series s in series)
            {
                if (s.Style != PlotStyle.Bar) continue;
                var xs = new List<double>();
                for (int i = 0; i < s.Y.Count; i++)
                {
                    // Only bars that are drawn (the drawing loop's test): a NaN-y sample 0.01 from a bar set the width of
                    // every bar (1.57 px for bars 157 px apart). A bar past the x range is still drawn, clipped, and so is a
                    // finite value whose pixel overflows (1e300 on a 1e-10 range): left out here, it made every bar ten times
                    // as wide as its spacing to its neighbour, overlapping it.
                    double px = f.MapX(s.X?[i] ?? i), py = f.MapY(s.Y[i]);
                    if (!double.IsNaN(px) && !double.IsNaN(py) && !double.IsInfinity(s.Y[i])) xs.Add(px);
                }
                xs.Sort();
                for (int i = 1; i < xs.Count; i++)
                    if (xs[i] - xs[i - 1] > 1e-9) best = Math.Min(best, xs[i] - xs[i - 1]);
            }
            if (double.IsInfinity(best)) best = f.Width / 10;
            return Math.Max(1, best * 0.8);
        }

        // ---------- drawing ----------

        private static void Grid(StringBuilder sb, ChartLayout l, SvgChartOptions o)
        {
            PlotFrame f = l.Frame;
            string stroke = SvgUtils.StrokeAttributes(o.GridColor, 1);
            foreach (double v in l.XTicks.Values)
            {
                if (!f.ContainsX(v)) continue;
                double px = f.MapX(v);
                sb.Append("<line x1=\"").Append(SvgUtils.Number(px)).Append("\" y1=\"").Append(SvgUtils.Number(f.Top))
                  .Append("\" x2=\"").Append(SvgUtils.Number(px)).Append("\" y2=\"").Append(SvgUtils.Number(f.Bottom)).Append("\" ").Append(stroke).Append("/>\n");
            }
            foreach (double v in l.YTicks.Values)
            {
                if (!f.ContainsY(v)) continue;
                double py = f.MapY(v);
                sb.Append("<line x1=\"").Append(SvgUtils.Number(f.Left)).Append("\" y1=\"").Append(SvgUtils.Number(py))
                  .Append("\" x2=\"").Append(SvgUtils.Number(f.Right)).Append("\" y2=\"").Append(SvgUtils.Number(py)).Append("\" ").Append(stroke).Append("/>\n");
            }
        }

        private static void DrawSeries(StringBuilder sb, Series s, PlotFrame f, double barWidth)
        {
            switch (s.Style)
            {
                case PlotStyle.Line:
                {
                    var path = new PathBuilder();
                    // A finite sample whose pixel position overflows (1e300 on a 1e-10 range) is still on the line: its
                    // segments are clipped in data space. It was a gap, so a line to it drew only a dot.
                    bool Plottable(int k)
                    {
                        if (k >= s.Y.Count) return false;
                        double qx = s.X?[k] ?? k, qy = s.Y[k];
                        return Finite(qx) && Finite(qy) && !double.IsNaN(f.MapX(qx)) && !double.IsNaN(f.MapY(qy));
                    }
                    bool havePrev = false, penDown = false, prevFar = false;
                    double prevX = 0, prevY = 0, prevDx = 0, prevDy = 0, penX = 0, penY = 0;
                    for (int i = 0; i < s.Y.Count; i++)
                    {
                        double dxv = s.X?[i] ?? i, dyv = s.Y[i];
                        double px = f.MapX(dxv), py = f.MapY(dyv);
                        if (double.IsNaN(px) || double.IsNaN(py) || !Finite(dxv) || !Finite(dyv))
                        {
                            havePrev = false; penDown = false; // a gap breaks the line
                            continue;
                        }
                        // Far also when finite but a million frame-sizes out: clipped in pixels, a segment from (−1e72, −1e70) px
                        // through the plot cancelled in x0 + t·dx and came back as (0, 0), outside the plot. Nearer, the
                        // pixel clip's rounding stays below a millionth of a pixel per frame-size.
                        bool far = double.IsInfinity(px) || double.IsInfinity(py) || Remote(px, py, f);
                        if (havePrev)
                        {
                            double ax = prevX, ay = prevY, bx = px, by = py;
                            bool hit;
                            if (far || prevFar)
                            {
                                double cx0 = prevDx, cy0 = prevDy, cx1 = dxv, cy1 = dyv;
                                hit = f.ClipToRanges(ref cx0, ref cy0, ref cx1, ref cy1);
                                if (hit) { ax = f.MapX(cx0); ay = f.MapY(cy0); bx = f.MapX(cx1); by = f.MapY(cy1); }
                            }
                            else hit = ClipSegment(ref ax, ref ay, ref bx, ref by, f);
                            if (hit)
                            {
                                if (!penDown || ax != penX || ay != penY) path.MoveTo(ax, ay);
                                path.LineTo(bx, by);
                                penDown = true; penX = bx; penY = by;
                            }
                            else penDown = false;
                        }
                        else if (!far && Inside(px, py, f) && !Plottable(i + 1))
                        {
                            // A lone point still shows (round caps): a single sample, or one between gaps ({NaN, 5, NaN}
                            // drew nothing for the 5).
                            path.MoveTo(px, py).LineTo(px, py);
                        }
                        prevX = px; prevY = py; prevDx = dxv; prevDy = dyv; prevFar = far; havePrev = true;
                    }
                    if (!path.IsEmpty)
                        sb.Append("<path d=\"").Append(path).Append("\" fill=\"none\" ")
                          .Append(SvgUtils.StrokeAttributes(s.Color, 1.75)).Append(" stroke-linejoin=\"round\" stroke-linecap=\"round\"/>\n");
                    break;
                }
                case PlotStyle.Scatter:
                    for (int i = 0; i < s.Y.Count; i++)
                    {
                        double px = f.MapX(s.X?[i] ?? i), py = f.MapY(s.Y[i]);
                        if (!Inside(px, py, f)) continue;
                        sb.Append("<circle cx=\"").Append(SvgUtils.Number(px)).Append("\" cy=\"").Append(SvgUtils.Number(py))
                          .Append("\" r=\"2.75\" ").Append(SvgUtils.FillAttributes(s.Color)).Append("/>\n");
                    }
                    break;
                case PlotStyle.Bar:
                {
                    double baseY = f.LogY ? f.Bottom : Clamp(f.MapY(0), f.Top, f.Bottom);
                    for (int i = 0; i < s.Y.Count; i++)
                    {
                        double cx = f.MapX(s.X?[i] ?? i), py = f.MapY(s.Y[i]);
                        if (double.IsNaN(cx) || double.IsNaN(py) || double.IsInfinity(s.Y[i])) continue;
                        // A finite value whose pixel overflows (1e300 on a 1e-10 range) is a bar past the edge: clipped there, as
                        // a line to it is, not dropped.
                        if (double.IsInfinity(py)) py = py < 0 ? f.Top : f.Bottom;
                        double x0 = Clamp(cx - barWidth / 2, f.Left, f.Right), x1 = Clamp(cx + barWidth / 2, f.Left, f.Right);
                        double y0 = Clamp(Math.Min(py, baseY), f.Top, f.Bottom), y1 = Clamp(Math.Max(py, baseY), f.Top, f.Bottom);
                        if (x1 - x0 <= 0) continue;
                        sb.Append("<rect x=\"").Append(SvgUtils.Number(x0)).Append("\" y=\"").Append(SvgUtils.Number(y0))
                          .Append("\" width=\"").Append(SvgUtils.Number(x1 - x0)).Append("\" height=\"").Append(SvgUtils.Number(y1 - y0))
                          .Append("\" ").Append(SvgUtils.FillAttributes(s.Color)).Append("/>\n");
                    }
                    break;
                }
            }
        }

        private static void Axes(StringBuilder sb, ChartLayout l, SvgChartOptions o)
        {
            PlotFrame f = l.Frame;
            double fs = o.FontSize;
            string axis = SvgUtils.StrokeAttributes(o.AxisColor, 1);
            string ink = SvgUtils.FillAttributes(o.AxisColor);
            sb.Append("<rect x=\"").Append(SvgUtils.Number(f.Left)).Append("\" y=\"").Append(SvgUtils.Number(f.Top))
              .Append("\" width=\"").Append(SvgUtils.Number(f.Width)).Append("\" height=\"").Append(SvgUtils.Number(f.Height))
              .Append("\" fill=\"none\" ").Append(axis).Append("/>\n");

            for (int i = 0; i < l.XTicks.Count; i++)
            {
                double v = l.XTicks.Values[i];
                if (!f.ContainsX(v)) continue;
                double px = f.MapX(v);
                sb.Append("<line x1=\"").Append(SvgUtils.Number(px)).Append("\" y1=\"").Append(SvgUtils.Number(f.Bottom))
                  .Append("\" x2=\"").Append(SvgUtils.Number(px)).Append("\" y2=\"").Append(SvgUtils.Number(f.Bottom + 5)).Append("\" ").Append(axis).Append("/>\n");
                if (o.ShowXTickLabels)
                    Text(sb, px, f.Bottom + 7 + fs * 0.85, l.XTicks.Labels[i], "middle", ink);
            }
            for (int i = 0; i < l.YTicks.Count; i++)
            {
                double v = l.YTicks.Values[i];
                if (!f.ContainsY(v)) continue;
                double py = f.MapY(v);
                sb.Append("<line x1=\"").Append(SvgUtils.Number(f.Left - 5)).Append("\" y1=\"").Append(SvgUtils.Number(py))
                  .Append("\" x2=\"").Append(SvgUtils.Number(f.Left)).Append("\" y2=\"").Append(SvgUtils.Number(py)).Append("\" ").Append(axis).Append("/>\n");
                if (o.ShowYTickLabels)
                    Text(sb, f.Left - 8, py + fs * 0.35, l.YTicks.Labels[i], "end", ink);
            }

            if (!string.IsNullOrEmpty(o.XLabel))
            {
                double ty = f.Bottom + (o.ShowXTickLabels ? fs + 8 : 4) + fs + 2;
                // Axis titles are squeezed to the room either side of their centre, as the title is: a long one ran off
                // both sides.
                double cx = f.Left + f.Width / 2;
                Text(sb, cx, ty, o.XLabel!, "middle", ink, fs, 2 * Math.Min(cx, o.Width - cx) - 8);
            }
            if (!string.IsNullOrEmpty(o.YLabel))
            {
                double cx = 10 + fs * 0.8, cy = f.Top + f.Height / 2;
                sb.Append("<text x=\"").Append(SvgUtils.Number(cx)).Append("\" y=\"").Append(SvgUtils.Number(cy))
                  .Append("\" text-anchor=\"middle\"").Append(SvgUtils.FitWidth(o.YLabel!, fs, 2 * Math.Min(cy, o.Height - cy) - 8))
                  .Append(" transform=\"").Append(SvgUtils.Rotate(-90, cx, cy)).Append("\" ").Append(ink).Append('>')
                  .Append(SvgUtils.EscapeText(o.YLabel!)).Append("</text>\n");
            }
            if (!string.IsNullOrEmpty(o.Title))
            {
                sb.Append("<text x=\"").Append(SvgUtils.Number(o.Width / 2)).Append("\" y=\"").Append(SvgUtils.Number(10 + fs * 1.2))
                  .Append("\" text-anchor=\"middle\" font-weight=\"bold\" font-size=\"").Append(SvgUtils.Number(fs * 1.2)).Append('"')
                  .Append(SvgUtils.FitWidth(o.Title!, fs * 1.2, o.Width - 8, bold: true)).Append(' ') // a long title ran off both sides
                  .Append(SvgUtils.FillAttributes(Rgba.Black)).Append('>').Append(SvgUtils.EscapeText(o.Title!)).Append("</text>\n");
            }
        }

        private static void Legend(StringBuilder sb, IReadOnlyList<Series> series, PlotFrame f, SvgChartOptions o)
        {
            var named = new List<Series>();
            foreach (Series s in series) if (!string.IsNullOrEmpty(s.Name)) named.Add(s);
            if (named.Count == 0) return;

            double fs = o.FontSize * 0.9, row = fs + 6, swatch = 18;
            // Held inside the plot: a long name put the box left of the plot and off the canvas, and many series ran it
            // past the bottom. Names are squeezed to the room left, and the rows that do not fit end in "+K more".
            int rows = (int)Math.Min(named.Count, Math.Floor((f.Height - 12 - 6) / row));
            if (rows < 1) return;
            int shown = rows < named.Count ? rows - 1 : rows;
            string? more = shown < named.Count ? "+" + (named.Count - shown).ToString(CultureInfo.InvariantCulture) + " more" : null;
            double textWidth = 0;
            for (int i = 0; i < shown; i++) textWidth = Math.Max(textWidth, SvgUtils.EstimateTextWidth(named[i].Name!, 1) * fs);
            if (more != null) textWidth = Math.Max(textWidth, SvgUtils.EstimateTextWidth(more, 1) * fs);
            double maxText = Math.Max(0, f.Width - 12 - (8 + swatch + 6 + 8));
            // No room for any text: FitWidth reads a limit of 0 as none, so a 50 px chart ran the names 150 px off the canvas.
            if (maxText < 1) return;
            textWidth = Math.Min(textWidth, maxText);
            double w = 8 + swatch + 6 + textWidth + 8, h = 6 + rows * row;
            double x0 = f.Right - w - 6, y0 = f.Top + 6;
            sb.Append("<g class=\"legend\" font-size=\"").Append(SvgUtils.Number(fs)).Append("\">\n");
            sb.Append("<rect x=\"").Append(SvgUtils.Number(x0)).Append("\" y=\"").Append(SvgUtils.Number(y0))
              .Append("\" width=\"").Append(SvgUtils.Number(w)).Append("\" height=\"").Append(SvgUtils.Number(h))
              .Append("\" fill=\"#ffffff\" fill-opacity=\"0.85\" ").Append(SvgUtils.StrokeAttributes(o.GridColor, 1)).Append("/>\n");
            if (more != null)
                Text(sb, x0 + 8, y0 + 3 + row * shown + row / 2 + fs * 0.35, more, "start", SvgUtils.FillAttributes(Rgba.Black), fs, maxText + swatch + 6);
            for (int i = 0; i < shown; i++)
            {
                Series s = named[i];
                double cy = y0 + 3 + row * i + row / 2, sx = x0 + 8;
                switch (s.Style)
                {
                    case PlotStyle.Scatter:
                        sb.Append("<circle cx=\"").Append(SvgUtils.Number(sx + swatch / 2)).Append("\" cy=\"").Append(SvgUtils.Number(cy))
                          .Append("\" r=\"3\" ").Append(SvgUtils.FillAttributes(s.Color)).Append("/>\n");
                        break;
                    case PlotStyle.Bar:
                        sb.Append("<rect x=\"").Append(SvgUtils.Number(sx + 3)).Append("\" y=\"").Append(SvgUtils.Number(cy - 5))
                          .Append("\" width=\"").Append(SvgUtils.Number(swatch - 6)).Append("\" height=\"10\" ").Append(SvgUtils.FillAttributes(s.Color)).Append("/>\n");
                        break;
                    default:
                        sb.Append("<line x1=\"").Append(SvgUtils.Number(sx)).Append("\" y1=\"").Append(SvgUtils.Number(cy))
                          .Append("\" x2=\"").Append(SvgUtils.Number(sx + swatch)).Append("\" y2=\"").Append(SvgUtils.Number(cy))
                          .Append("\" ").Append(SvgUtils.StrokeAttributes(s.Color, 2)).Append("/>\n");
                        break;
                }
                Text(sb, sx + swatch + 6, cy + fs * 0.35, s.Name!, "start", SvgUtils.FillAttributes(Rgba.Black), fs, maxText);
            }
            sb.Append("</g>\n");
        }

        private static void Text(StringBuilder sb, double x, double y, string text, string anchor, string fill, double fontSize = 0, double maxWidth = 0)
            => sb.Append("<text x=\"").Append(SvgUtils.Number(x)).Append("\" y=\"").Append(SvgUtils.Number(y))
                 .Append("\" text-anchor=\"").Append(anchor).Append('"').Append(SvgUtils.FitWidth(text, fontSize, maxWidth)).Append(' ').Append(fill).Append('>')
                 .Append(SvgUtils.EscapeText(text)).Append("</text>\n");

        // ---------- geometry ----------

        /// <summary>Liang–Barsky: clips the segment to the plot rectangle; false when nothing remains.</summary>
        // Clipped from the end nearer the area: from the far end x0 + t·dx cancels (t ≈ 1), so an end 1e17 px out moved the
        // clipped end by pixels, or past the near end.
        private static bool Remote(double px, double py, PlotFrame f)
        {
            double reach = 1e6 * (f.Width + f.Height + 1);
            return Math.Abs(px - (f.Left + f.Width / 2)) > reach || Math.Abs(py - (f.Top + f.Height / 2)) > reach;
        }

        private static bool ClipSegment(ref double x0, ref double y0, ref double x1, ref double y1, PlotFrame f)
        {
            double Out(double x, double y) => Math.Max(Math.Max(f.Left - x, x - f.Right), Math.Max(f.Top - y, y - f.Bottom));
            if (!(Out(x0, y0) > Out(x1, y1))) return ClipFrom(ref x0, ref y0, ref x1, ref y1, f);
            double ax = x1, ay = y1, bx = x0, by = y0;
            if (!ClipFrom(ref ax, ref ay, ref bx, ref by, f)) return false;
            x0 = bx; y0 = by; x1 = ax; y1 = ay;
            return true;
        }

        private static bool ClipFrom(ref double x0, ref double y0, ref double x1, ref double y1, PlotFrame f)
        {
            double t0 = 0, t1 = 1, dx = x1 - x0, dy = y1 - y0;
            // Halved when the span overflows (finite points ±1.6e308 apart): 0·∞ was NaN. Edge only uses ratios.
            double k = double.IsInfinity(dx) || double.IsInfinity(dy) ? 0.5 : 1;
            if (k != 1) { dx = x1 * k - x0 * k; dy = y1 * k - y0 * k; }
            if (!Edge(-dx, (x0 - f.Left) * k, ref t0, ref t1)) return false;
            if (!Edge(dx, (f.Right - x0) * k, ref t0, ref t1)) return false;
            if (!Edge(-dy, (y0 - f.Top) * k, ref t0, ref t1)) return false;
            if (!Edge(dy, (f.Bottom - y0) * k, ref t0, ref t1)) return false;
            double Along(double origin, double t, double d) => k == 1 ? origin + t * d : origin + t * d + t * d;
            // An end left uncut stays exactly where it was: x0 + (x1 − x0) can come back an ulp off, and the next segment,
            // starting from the unclipped point, then began a fresh subpath (2,090 of 3,000 in-frame lines were split).
            double nx0 = t0 == 0 ? x0 : Along(x0, t0, dx), ny0 = t0 == 0 ? y0 : Along(y0, t0, dy);
            double nx1 = t1 == 1 ? x1 : Along(x0, t1, dx), ny1 = t1 == 1 ? y1 : Along(y0, t1, dy);
            x0 = nx0; y0 = ny0; x1 = nx1; y1 = ny1;
            return true;
        }

        private static bool Edge(double p, double q, ref double t0, ref double t1)
        {
            if (p == 0) return q >= 0;
            double r = q / p;
            if (p < 0)
            {
                if (r > t1) return false;
                if (r > t0) t0 = r;
            }
            else
            {
                if (r < t0) return false;
                if (r < t1) t1 = r;
            }
            return true;
        }

        private static bool Inside(double px, double py, PlotFrame f)
            => !double.IsNaN(px) && !double.IsNaN(py) && px >= f.Left - 1e-9 && px <= f.Right + 1e-9 && py >= f.Top - 1e-9 && py <= f.Bottom + 1e-9;

        private static bool Usable(double v, AxisKind kind)
            => !double.IsNaN(v) && !double.IsInfinity(v) && (kind != AxisKind.Log || v > 0);

        private static void Extend(ref double? min, ref double? max, double v)
        {
            min = min is null ? v : Math.Min(min.Value, v);
            max = max is null ? v : Math.Max(max.Value, v);
        }

        private static double Clamp(double v, double lo, double hi) => v < lo ? lo : (v > hi ? hi : v);
    }
}
