// ToolBelt drop-in — also copy Visualization/ImageBuffer.cs (Rgba) and Visualization/Colormap.cs.
using System;

namespace ToolBelt.Visualization
{
    /// <summary>
    /// Renders a colormap as a gradient strip — the legend that tells a heat map what its colors mean.
    /// A vertical bar runs high value at the top to low at the bottom; a horizontal bar runs low at the
    /// left to high at the right, matching the usual reading conventions.
    /// </summary>
    public static class Colorbar
    {
        /// <summary>
        /// Renders <paramref name="map"/> across the whole image. When <paramref name="vertical"/> is true
        /// the gradient runs bottom (the first stop) to top (the last); otherwise left to right. An optional border is
        /// drawn around the strip.
        /// </summary>
        public static ImageBuffer Render(int width, int height, Colormap map, bool vertical = true, Rgba? border = null)
        {
            if (map is null) throw new ArgumentNullException(nameof(map));
            var image = new ImageBuffer(width, height);

            if (vertical)
            {
                for (int y = 0; y < height; y++)
                {
                    // A one-pixel bar shows the map's middle: vertical took the top (1) and horizontal the bottom (0).
                    // The whole stop range: positions 0 … 1 showed half of a map whose stops span −1 … 1. Through
                    // MapBetween, as the exact ratio: y / (height − 1) as a double put some halves on the wrong side.
                    Rgba c = height == 1 ? map.MapFraction(0.5) : map.MapBetween(height - 1 - y, 0, height - 1);
                    for (int x = 0; x < width; x++) image.SetPixel(x, y, c);
                }
            }
            else
            {
                for (int x = 0; x < width; x++)
                {
                    Rgba c = width == 1 ? map.MapFraction(0.5) : map.MapBetween(x, 0, width - 1);
                    for (int y = 0; y < height; y++) image.SetPixel(x, y, c);
                }
            }

            if (border.HasValue) image.DrawRectangle(0, 0, width, height, border.Value);
            return image;
        }
    }
}
