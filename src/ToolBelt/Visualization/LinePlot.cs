// ToolBelt drop-in — also copy Visualization/ImageBuffer.cs (for Rgba) and PlotFrame.cs.
using System;
using System.Collections.Generic;

namespace ToolBelt.Visualization
{
    /// <summary>How a series is drawn.</summary>
    public enum PlotStyle
    {
        Line,
        Scatter,
        Bar,
    }

    /// <summary>One data series to plot.</summary>
    public sealed class Series
    {
        public Series(IReadOnlyList<double> y, Rgba color, PlotStyle style = PlotStyle.Line, IReadOnlyList<double>? x = null, string? name = null)
        {
            Y = y ?? throw new ArgumentNullException(nameof(y));
            // An undefined style drew nothing (no switch case) and set no bar width.
            if (style < PlotStyle.Line || style > PlotStyle.Bar) throw new ArgumentOutOfRangeException(nameof(style), style, "Unknown plot style.");
            if (x != null && x.Count != y.Count) throw new ArgumentException("x and y must have the same length.", nameof(x));
            X = x;
            Color = color;
            Style = style;
            Name = name;
        }

        public IReadOnlyList<double> Y { get; }

        // The lists are the caller's, so a later change of length (a reused buffer) is caught at render time: it indexed
        // past the end, failing as List's "index".
        internal bool CountsAgree => X is null || X.Count == Y.Count;
        /// <summary>X coordinates; if null, the point index 0..n-1 is used.</summary>
        public IReadOnlyList<double>? X { get; }
        public Rgba Color { get; }
        public PlotStyle Style { get; }
        /// <summary>Optional display name (shown in a legend by renderers that draw one).</summary>
        public string? Name { get; }
    }

    /// <summary>Options for <see cref="LinePlot.Render"/>.</summary>
    public sealed class PlotOptions
    {
        public Rgba Background { get; set; } = Rgba.White;
        public Rgba FrameColor { get; set; } = Rgba.Black;
        public int Margin { get; set; } = 10;
        public bool DrawFrame { get; set; } = true;
        /// <summary>Explicit axis limits (null: from the data, and on y zero too when a series is drawn as bars). A pair
        /// with Min above Max draws that axis reversed; an equal pair is rejected.</summary>
        public double? MinX { get; set; }
        public double? MaxX { get; set; }
        public double? MinY { get; set; }
        public double? MaxY { get; set; }
    }

    /// <summary>
    /// Renders one or more data series to an <see cref="ImageBuffer"/> as lines, scatter points or bars, with
    /// an optional frame — for a quick, portable picture of the data's shape. This renderer draws no text
    /// labels (there is no font engine here); use it for at-a-glance figures, and layer labels elsewhere if
    /// needed.
    /// </summary>
    public static class LinePlot
    {
        public static ImageBuffer Render(int width, int height, IReadOnlyList<Series> series, PlotOptions? options = null)
        {
            CheckSeries(series);
            options ??= new PlotOptions();
            var image = new ImageBuffer(width, height, options.Background);

            int m = options.Margin;
            // A negative margin put the plot area outside the image (SetPixel threw "x", or int.MinValue overflowed).
            if (m < 0) throw new ArgumentOutOfRangeException(nameof(options), m, "Margin must not be negative.");
            int left = m, right = width - 1 - m, top = m, bottom = height - 1 - m;
            if (right <= left || bottom <= top) throw new ArgumentException("Image is too small for the margin.", nameof(options));

            if (options.DrawFrame)
                image.DrawRectangle(left, top, right - left + 1, bottom - top + 1, options.FrameColor);

            // Mapped through the frame Frame() returns, so overlays line up: a local mapping centred a reversed range
            // (MinX > MaxX) that the frame drew reversed, and divided by a ±1e308 span that overflowed.
            PlotFrame frame = Frame(width, height, series, options);

            // Mapped coordinates stay doubles until they are clipped to the plot area: a NaN, ∞ or far
            // out-of-range value cast to int gave int.MinValue, and DrawLine's Math.Abs then overflowed.
            double MapX(double x) => frame.MapX(x);
            double MapY(double y) => frame.MapY(y);
            // Halves away from zero, as Annotations rounds: to even, a scatter point and a VerticalLine at the same x
            // landed a column apart for a quarter of the x values.
            int Px(double v) => (int)Math.Round(v, MidpointRounding.AwayFromZero);

            foreach (Series s in series)
            {
                bool havePrev = false;
                double prevX = 0, prevY = 0, prevXv = 0, prevYv = 0;
                for (int i = 0; i < s.Y.Count; i++)
                {
                    double xv = s.X?[i] ?? i, yv = s.Y[i];
                    if (!IsFinite(xv) || !IsFinite(yv)) { havePrev = false; continue; } // a gap in the line
                    double px = MapX(xv), py = MapY(yv);
                    switch (s.Style)
                    {
                        case PlotStyle.Line:
                            if (havePrev && (IsFinite(px) && IsFinite(py) && IsFinite(prevX) && IsFinite(prevY)))
                                image.DrawLineClipped(prevX, prevY, px, py, s.Color, left, top, right, bottom);
                            else if (havePrev)
                            {
                                // A finite sample whose pixel position overflows (1e300 on a 1e-10 range): DrawLineClipped
                                // skipped the segment. Clipped to the ranges in data space first, its ends map to pixels.
                                double ax = prevXv, ay = prevYv, bx = xv, by = yv;
                                if (frame.ClipToRanges(ref ax, ref ay, ref bx, ref by))
                                    image.DrawLineClipped(MapX(ax), MapY(ay), MapX(bx), MapY(by), s.Color, left, top, right, bottom);
                            }
                            else if (!(i + 1 < s.Y.Count && IsFinite(s.X?[i + 1] ?? i + 1) && IsFinite(s.Y[i + 1])))
                            {
                                // No finite neighbour on either side (one point, or one between gaps): it drew nothing.
                                if (px >= left && px <= right && py >= top && py <= bottom) image.SetPixel(Px(px), Px(py), s.Color);
                            }
                            break;
                        case PlotStyle.Scatter:
                            if (px >= left && px <= right && py >= top && py <= bottom)
                            {
                                // Cut to the plot area: a point on the frame painted over it and into the margin.
                                int x0 = Math.Max(left, Px(px) - 1), x1 = Math.Min(right, Px(px) + 1);
                                int y0 = Math.Max(top, Px(py) - 1), y1 = Math.Min(bottom, Px(py) + 1);
                                image.DrawRectangle(x0, y0, x1 - x0 + 1, y1 - y0 + 1, s.Color, filled: true);
                            }
                            break;
                        case PlotStyle.Bar:
                            if (px >= left && px <= right)
                            {
                                int a = Px(Clamp(py, top, bottom)), b = Px(Clamp(MapY(0), top, bottom));
                                image.DrawRectangle(Px(px), Math.Min(a, b), 1, Math.Abs(a - b) + 1, s.Color, filled: true);
                            }
                            break;
                    }
                    prevX = px; prevY = py; prevXv = xv; prevYv = yv; havePrev = true;
                }
            }
            return image;
        }

        /// <summary>
        /// The data-to-pixel mapping <see cref="Render"/> uses for the same arguments, so overlays such as
        /// <c>Annotations.Draw</c> line up with the plotted series (round the mapped coordinates to pixels). With
        /// no plottable data the range defaults to [0, 1].
        /// </summary>
        public static PlotFrame Frame(int width, int height, IReadOnlyList<Series> series, PlotOptions? options = null)
        {
            CheckSeries(series);
            options ??= new PlotOptions();
            if (width < 1) throw new ArgumentOutOfRangeException(nameof(width), width, "Width must be positive.");
            if (height < 1) throw new ArgumentOutOfRangeException(nameof(height), height, "Height must be positive.");
            int m = options.Margin;
            // A negative margin put the plot area outside the image (SetPixel threw "x", or int.MinValue overflowed).
            if (m < 0) throw new ArgumentOutOfRangeException(nameof(options), m, "Margin must not be negative.");
            int left = m, right = width - 1 - m, top = m, bottom = height - 1 - m;
            if (right <= left || bottom <= top) throw new ArgumentException("Image is too small for the margin.", nameof(options));
            // A NaN limit fell to the [0, 1] default and ∞ failed inside PlotFrame, naming "xMin" or "yMin".
            if (!Limit(options.MinX) || !Limit(options.MaxX) || !Limit(options.MinY) || !Limit(options.MaxY))
                throw new ArgumentOutOfRangeException(nameof(options), "MinX, MaxX, MinY and MaxY must be finite.");
            // An equal pair drew every point, those outside it too, on the centre line.
            if (options.MinX.HasValue && options.MinX == options.MaxX || options.MinY.HasValue && options.MinY == options.MaxY)
                throw new ArgumentOutOfRangeException(nameof(options), "An explicit axis minimum must differ from its maximum.");
            Bounds(series, options, out double minX, out double maxX, out double minY, out double maxY);
            OpenPastLimit(ref minX, ref maxX, options.MinX.HasValue, options.MaxX.HasValue);
            OpenPastLimit(ref minY, ref maxY, options.MinY.HasValue, options.MaxY.HasValue);
            if (double.IsInfinity(minX) || double.IsInfinity(maxX)) { minX = 0; maxX = 1; }
            if (double.IsInfinity(minY) || double.IsInfinity(maxY)) { minY = 0; maxY = 1; }
            return new PlotFrame(left, top, right - left, bottom - top, minX, maxX, minY, maxY);
        }

        private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);

        private static bool Limit(double? v) => v is null || IsFinite(v.Value);

        // One explicit limit past all the data (or with no data at all) opens the axis beyond it, as SvgChart's and
        // HexBin's axes do: Min = 100 over data 0..10 drew a reversed 100..10 axis.
        private static void OpenPastLimit(ref double lo, ref double hi, bool explicitMin, bool explicitMax)
        {
            if (explicitMin == explicitMax || lo < hi) return;
            if (explicitMin) { hi = lo + Math.Max(1, Math.Abs(lo) * 0.1); if (double.IsInfinity(hi)) hi = double.MaxValue; }
            else { lo = hi - Math.Max(1, Math.Abs(hi) * 0.1); if (double.IsInfinity(lo)) lo = -double.MaxValue; }
            // A limit at ±MaxValue cannot open past itself: Min = MaxValue stayed MaxValue..MaxValue, a flat range, so data
            // wholly below it was drawn on the centre line. It opens one step inside instead, which puts that data off the
            // plot (and a value one step inside the limit on its edge).
            if (!(lo < hi)) { if (explicitMin) lo = BelowMax; else hi = -BelowMax; }
        }

        private const double BelowMax = 1.7976931348623155E+308;   // the double just below MaxValue

        private static void CheckSeries(IReadOnlyList<Series> series)
        {
            if (series is null) throw new ArgumentNullException(nameof(series));
            for (int i = 0; i < series.Count; i++)
            {
                if (series[i] is null) throw new ArgumentException($"Series {i} is null.", nameof(series)); // was a NullReferenceException
                if (!series[i].CountsAgree) throw new ArgumentException($"Series {i}: x and y no longer have the same length.", nameof(series));
            }
        }

        private static double Clamp(double v, double lo, double hi) => v < lo ? lo : v > hi ? hi : v;

        // Data bounds across all series (finite values only), or the explicit option values.
        private static void Bounds(IReadOnlyList<Series> series, PlotOptions options,
            out double minX, out double maxX, out double minY, out double maxY)
        {
            minX = options.MinX ?? double.PositiveInfinity; maxX = options.MaxX ?? double.NegativeInfinity;
            minY = options.MinY ?? double.PositiveInfinity; maxY = options.MaxY ?? double.NegativeInfinity;
            if (options.MinX is null || options.MaxX is null || options.MinY is null || options.MaxY is null)
            {
                foreach (Series s in series)
                    for (int i = 0; i < s.Y.Count; i++)
                    {
                        double x = s.X?[i] ?? i;
                        double y = s.Y[i];
                        if (!IsFinite(x) || !IsFinite(y)) continue; // NaN/∞ points are gaps, not range
                        if (options.MinX is null && x < minX) minX = x;
                        if (options.MaxX is null && x > maxX) maxX = x;
                        if (options.MinY is null && y < minY) minY = y;
                        if (options.MaxY is null && y > maxY) maxY = y;
                        // Bars stand on 0, so an auto-ranged y axis reaches it, as SvgChart's does: from the data minimum,
                        // bars of 5, 6 and 7 stood 1, 10 and 20 pixels tall.
                        if (s.Style == PlotStyle.Bar)
                        {
                            if (options.MinY is null && 0 < minY) minY = 0;
                            if (options.MaxY is null && 0 > maxY) maxY = 0;
                        }
                    }
            }
        }
    }
}
