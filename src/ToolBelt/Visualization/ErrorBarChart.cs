// ToolBelt drop-in — also copy Visualization/ImageBuffer.cs (for Rgba).
using System;
using System.Collections.Generic;

namespace ToolBelt.Visualization
{
    /// <summary>Options for <see cref="ErrorBarChart.Render"/>.</summary>
    public sealed class ErrorBarOptions
    {
        /// <summary>Canvas background.</summary>
        public Rgba Background { get; set; } = Rgba.White;
        /// <summary>Marker and error-bar color.</summary>
        public Rgba Color { get; set; } = new Rgba(70, 130, 180);
        /// <summary>Frame color.</summary>
        public Rgba FrameColor { get; set; } = Rgba.Black;
        /// <summary>Pixels of margin.</summary>
        public int Margin { get; set; } = 12;
        /// <summary>Whether to draw the plot frame.</summary>
        public bool DrawFrame { get; set; } = true;
        /// <summary>Half-width of the error-bar caps, in pixels.</summary>
        public int CapHalfWidth { get; set; } = 3;
        /// <summary>Explicit axis bounds (else derived from the data, including the error extents).</summary>
        public double? MinX { get; set; }
        /// <summary>Explicit axis bounds (else derived from the data).</summary>
        public double? MaxX { get; set; }
        /// <summary>Explicit axis bounds (else derived from the data).</summary>
        public double? MinY { get; set; }
        /// <summary>Explicit axis bounds (else derived from the data).</summary>
        public double? MaxY { get; set; }
    }

    /// <summary>
    /// Plots points with symmetric vertical error bars (value ± error) — the standard way to show a mean
    /// with its uncertainty. The y-axis auto-scales to include the whole error range so no cap is clipped.
    /// </summary>
    public static class ErrorBarChart
    {
        /// <summary>Renders <paramref name="y"/> against <paramref name="x"/> with error bars of ±<paramref name="error"/>.</summary>
        public static ImageBuffer Render(int width, int height,
            IReadOnlyList<double> x, IReadOnlyList<double> y, IReadOnlyList<double> error, ErrorBarOptions? options = null)
        {
            if (x is null) throw new ArgumentNullException(nameof(x));
            if (y is null) throw new ArgumentNullException(nameof(y));
            if (error is null) throw new ArgumentNullException(nameof(error));
            if (x.Count != y.Count || x.Count != error.Count)
                throw new ArgumentException("x, y and error must have the same length.", x.Count != y.Count ? nameof(y) : nameof(error));
            options ??= new ErrorBarOptions();
            // An infinite bound made the mapping NaN: the markers vanished, or (int)NaN threw under checked arithmetic.
            foreach (double? bound in new[] { options.MinX, options.MaxX, options.MinY, options.MaxY })
                if (bound is double b && !IsFinite(b))
                    throw new ArgumentOutOfRangeException(nameof(options), "MinX, MaxX, MinY and MaxY must be finite.");
            // A reversed or empty range drew everything on the centre line as if it were in range.
            if (options.MinX >= options.MaxX || options.MinY >= options.MaxY)
                throw new ArgumentOutOfRangeException(nameof(options), "MinX must be below MaxX and MinY below MaxY.");

            var image = new ImageBuffer(width, height, options.Background);
            int m = options.Margin;
            // A negative margin put the plot area outside the image (SetPixel threw "x", or int.MinValue overflowed).
            if (m < 0) throw new ArgumentOutOfRangeException(nameof(options), m, "Margin must not be negative.");
            int left = m, right = width - 1 - m, top = m, bottom = height - 1 - m;
            if (right <= left || bottom <= top) throw new ArgumentException("Image is too small for the margin.", nameof(options));
            if (options.DrawFrame)
                image.DrawRectangle(left, top, right - left + 1, bottom - top + 1, options.FrameColor);

            double minX = options.MinX ?? double.PositiveInfinity, maxX = options.MaxX ?? double.NegativeInfinity;
            double minY = options.MinY ?? double.PositiveInfinity, maxY = options.MaxY ?? double.NegativeInfinity;
            for (int i = 0; i < x.Count; i++)
            {
                // A point with a NaN or ∞ coordinate is not plotted and does not set the range (a NaN made the
                // range NaN, which put every point on the centre row); a non-finite error draws no bar.
                if (!IsFinite(x[i]) || !IsFinite(y[i])) continue;
                double e = IsFinite(error[i]) ? Math.Abs(error[i]) : 0;
                if (options.MinX is null) minX = Math.Min(minX, x[i]);
                if (options.MaxX is null) maxX = Math.Max(maxX, x[i]);
                // Held at ±MaxValue: y ± e overflowed to ∞ for finite input (1e308 ± 1e308) and collapsed the axis.
                if (options.MinY is null) minY = Math.Min(minY, Math.Max(-double.MaxValue, y[i] - e));
                if (options.MaxY is null) maxY = Math.Max(maxY, Math.Min(double.MaxValue, y[i] + e));
            }
            OpenPastLimit(ref minX, ref maxX, options.MinX.HasValue, options.MaxX.HasValue);
            OpenPastLimit(ref minY, ref maxY, options.MinY.HasValue, options.MaxY.HasValue);
            double rangeX = maxX - minX, rangeY = maxY - minY;
            // A flat axis centres its points in floating point, then rounds as every point does: in ints, (12 + 87) / 2
            // truncated 49.5 to 49 and drew the marker a pixel up and left of LinePlot's.
            double MapX(double v) => rangeX > 0 ? left + Fraction(v, minX, maxX) * (right - left) : (left + right) / 2.0;
            double MapY(double v) => rangeY > 0 ? bottom - Fraction(v, minY, maxY) * (bottom - top) : (top + bottom) / 2.0;

            int cap = Math.Max(0, options.CapHalfWidth);
            for (int i = 0; i < x.Count; i++)
            {
                if (!IsFinite(x[i]) || !IsFinite(y[i])) continue;
                double px = MapX(x[i]);
                if (px < left || px > right) continue; // outside an explicit x range
                double py = MapY(y[i]);
                // Halves away from zero, as the whisker and caps round: to even, a point at x 20.5 put its marker a column off.
                int ix = (int)Math.Round(px, MidpointRounding.AwayFromZero);
                if (IsFinite(error[i]))
                {
                    double e = Math.Abs(error[i]);
                    double hiY = MapY(Math.Min(double.MaxValue, y[i] + e)), loY = MapY(Math.Max(-double.MaxValue, y[i] - e));
                    // Clipped as doubles: a huge error against an explicit range overflowed the int casts.
                    // The whisker is vertical, so its ends are clamped to the range in value space first: an end whose
                    // pixel overflowed to ±∞ (1e300 on a 1e-300 range) dropped the whole whisker. A whisker wholly
                    // outside the range is not drawn (clamped, it would leave a stub on the edge).
                    double wHi = MapY(Math.Max(minY, Math.Min(maxY, y[i] + e))), wLo = MapY(Math.Max(minY, Math.Min(maxY, y[i] - e)));
                    if (y[i] + e >= minY && y[i] - e <= maxY)
                        image.DrawLineClipped(px, wHi, px, wLo, options.Color, left, top, right, bottom);          // whisker
                    image.DrawLineClipped(px - cap, hiY, px + cap, hiY, options.Color, left, top, right, bottom);  // upper cap
                    image.DrawLineClipped(px - cap, loY, px + cap, loY, options.Color, left, top, right, bottom);  // lower cap
                }
                if (py >= top && py <= bottom)
                    Marker(image, ix, (int)Math.Round(py, MidpointRounding.AwayFromZero), options.Color, left, top, right, bottom);
            }
            return image;
        }

        private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);

        // A 3×3 marker cut to the plot area: one on the edge painted a pixel into the margin on every side.
        private static void Marker(ImageBuffer image, int x, int y, Rgba color, int left, int top, int right, int bottom)
        {
            int x0 = Math.Max(left, x - 1), x1 = Math.Min(right, x + 1), y0 = Math.Max(top, y - 1), y1 = Math.Min(bottom, y + 1);
            if (x0 <= x1 && y0 <= y1) image.DrawRectangle(x0, y0, x1 - x0 + 1, y1 - y0 + 1, color, filled: true);
        }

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

        // (v − min) / (max − min), halved when the span overflows (±1e308 data mapped everything to one edge).
        private static double Fraction(double v, double min, double max)
            // Halved when v − min overflows too (a value far outside an explicit range): its ±∞ pixel dropped the whole line.
            => double.IsInfinity(max - min) || double.IsInfinity(v - min) ? (v / 2 - min / 2) / (max / 2 - min / 2) : (v - min) / (max - min);
    }
}
