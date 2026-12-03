// ToolBelt.WinForms drop-in — Windows-only (net8.0-windows), self-contained (BCL + WinForms).
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ToolBelt.WinForms
{
    /// <summary>
    /// A zoom-and-pan image view for figures — the WinForms twin of the WPF <c>PlotPresenter</c>. The mouse wheel zooms
    /// about the cursor, a left-button drag pans, a double-click fits the image to the control. The image is fitted
    /// when it is assigned and re-fitted on resize until the user zooms or pans. With <see cref="Smooth"/> off (the
    /// default) scaling is nearest-neighbour, so heat-map and waterfall cells stay crisp. The view is a uniform scale
    /// <see cref="Zoom"/> plus an <see cref="Offset"/> (view = image × zoom + offset); <see cref="ContentToView"/> and
    /// <see cref="ViewToContent"/> convert for overlays or a cursor readout. Double-buffered, so no flicker.
    /// </summary>
    public sealed class PlotPictureBox : Control
    {
        private Image? _image;
        private bool _smooth;
        private bool _userAdjusted;
        private Point? _dragFrom;

        public PlotPictureBox()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
                | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Color.White;
        }

        /// <summary>
        /// The figure (not owned: the caller disposes it). Assign the next image (or null) before disposing the current
        /// one — the control keeps painting whatever is assigned, and a disposed image cannot be drawn.
        /// </summary>
        public Image? Image
        {
            get => _image;
            set
            {
                if (value is not null)
                {
                    // A disposed image was stored before FitToView threw (an ArgumentException with no name), so every
                    // later paint failed too.
                    try { _ = value.Width; }
                    catch (ArgumentException) { throw new ArgumentException("The image is disposed.", nameof(value)); }
                }
                _image = value;
                _userAdjusted = false;
                FitToView();
            }
        }

        /// <summary>High-quality interpolation instead of crisp nearest-neighbour pixels.</summary>
        public bool Smooth
        {
            get => _smooth;
            set { _smooth = value; Invalidate(); }
        }

        public double Zoom { get; private set; } = 1;

        /// <summary>The pan, in view pixels. Held as double inside, so small drags still move a view panned far off at deep zoom.</summary>
        public PointF Offset => new PointF((float)_ox, (float)_oy);

        private double _ox, _oy;
        /// <summary>
        /// The smallest zoom the wheel, <see cref="ZoomAt"/>, <see cref="FitToView"/> and <see cref="ResetView"/> reach;
        /// positive and finite. Above <see cref="MaxZoom"/> it wins. Changing a limit applies from the next zoom.
        /// </summary>
        public double MinZoom { get => _minZoom; set => _minZoom = PositiveFinite(value); }

        /// <summary>The largest zoom the wheel, <see cref="ZoomAt"/>, <see cref="FitToView"/> and <see cref="ResetView"/> reach; positive and finite.</summary>
        public double MaxZoom { get => _maxZoom; set => _maxZoom = PositiveFinite(value); }

        /// <summary>Zoom per wheel notch; positive and finite (above 1 zooms in on wheel-up).</summary>
        public double WheelFactor { get => _wheelFactor; set => _wheelFactor = PositiveFinite(value); }

        private double _minZoom = 0.02, _maxZoom = 64, _wheelFactor = 1.2;

        private static double PositiveFinite(double value)
            => value > 0 && !double.IsInfinity(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "Must be positive and finite.");

        /// <summary>Raised whenever zoom or pan changes (not for a zoom or pan that leaves the view as it was).</summary>
        public event EventHandler? ViewChanged;

        public PointF ContentToView(PointF p) => new PointF((float)(p.X * Zoom + _ox), (float)(p.Y * Zoom + _oy));

        public PointF ViewToContent(PointF p) => new PointF((float)((p.X - _ox) / Zoom), (float)((p.Y - _oy) / Zoom));

        /// <summary>Zooms by <paramref name="factor"/> keeping <paramref name="viewPoint"/> fixed.</summary>
        public void ZoomAt(PointF viewPoint, double factor)
        {
            if (!float.IsFinite(viewPoint.X) || !float.IsFinite(viewPoint.Y))
                throw new ArgumentOutOfRangeException(nameof(viewPoint), viewPoint, "Must be finite.");
            if (!(factor > 0) || double.IsInfinity(factor)) throw new ArgumentOutOfRangeException(nameof(factor), factor, "Factor must be positive.");
            var (zoom, ox, oy) = ZoomAboutCore(Zoom, _ox, _oy, viewPoint.X, viewPoint.Y, factor, MinZoom, MaxZoom);
            SetView(zoom, ox, oy, userAdjusts: true); // a zoom clamped to no change keeps auto-fit on
        }

        public void PanBy(float dx, float dy)
        {
            if (!float.IsFinite(dx)) throw new ArgumentOutOfRangeException(nameof(dx), dx, "Must be finite.");
            if (!float.IsFinite(dy)) throw new ArgumentOutOfRangeException(nameof(dy), dy, "Must be finite.");
            double ox = _ox + dx, oy = _oy + dy;
            if (!(Math.Abs(ox) <= float.MaxValue)) throw new ArgumentOutOfRangeException(nameof(dx), dx, "The offset would overflow.");
            if (!(Math.Abs(oy) <= float.MaxValue)) throw new ArgumentOutOfRangeException(nameof(dy), dy, "The offset would overflow.");
            SetView(Zoom, ox, oy, userAdjusts: true);
        }

        /// <summary>Fits the image to the control, centred, preserving aspect ratio (and resumes auto-fit on resize).</summary>
        public void FitToView()
        {
            _userAdjusted = false;
            if (_image is null || ClientSize.Width <= 0 || ClientSize.Height <= 0) { Invalidate(); return; }
            var (zoom, offset) = Fit(_image.Size, ClientSize);
            double clamped = Math.Max(MinZoom, Math.Min(MaxZoom, zoom));
            if (clamped != zoom)
                offset = new PointF(Centre(ClientSize.Width, _image.Width, clamped), Centre(ClientSize.Height, _image.Height, clamped));
            SetView(clamped, offset.X, offset.Y);
        }

        // The offset that centres `content` pixels at `zoom` in `view`, held to the float range: a huge MinZoom puts the
        // centre past float.MaxValue, and an infinite offset would make every later zoom or pan throw.
        private static float Centre(int view, int content, double zoom)
            => (float)Math.Max(-float.MaxValue, Math.Min(float.MaxValue, (view - content * zoom) / 2));

        /// <summary>1:1 at the top-left corner (or the nearest zoom the limits allow).</summary>
        public void ResetView()
        {
            _userAdjusted = true;
            SetView(Math.Max(MinZoom, Math.Min(MaxZoom, 1)), 0, 0);
        }

        // ---------- pure view math ----------

        /// <summary>
        /// The (zoom, offset) after zooming by <paramref name="factor"/> about <paramref name="at"/>, clamped to [min, max].
        /// A zoom that would leave (0, ∞) — e.g. underflow with <paramref name="minZoom"/> 0 — leaves the view unchanged, and
        /// so does a factor of 1, a clamp that would reverse the direction (zooming in on a view already above
        /// <paramref name="maxZoom"/>), or an offset that would overflow <see cref="float"/>.
        /// </summary>
        public static (double Zoom, PointF Offset) ZoomAbout(double zoom, PointF offset, PointF at, double factor, double minZoom = 0, double maxZoom = double.MaxValue)
        {
            if (!(zoom > 0) || double.IsInfinity(zoom)) throw new ArgumentOutOfRangeException(nameof(zoom), zoom, "Zoom must be positive and finite.");
            if (!float.IsFinite(offset.X) || !float.IsFinite(offset.Y)) throw new ArgumentOutOfRangeException(nameof(offset), offset, "Must be finite.");
            if (!float.IsFinite(at.X) || !float.IsFinite(at.Y)) throw new ArgumentOutOfRangeException(nameof(at), at, "Must be finite.");
            if (!(factor > 0) || double.IsInfinity(factor)) throw new ArgumentOutOfRangeException(nameof(factor), factor, "Factor must be positive.");
            // NaN or negative limits were taken silently (the view never moved) where the instance setters reject them.
            if (!(minZoom >= 0) || double.IsInfinity(minZoom)) throw new ArgumentOutOfRangeException(nameof(minZoom), minZoom, "The minimum zoom must be non-negative and finite.");
            if (!(maxZoom > 0)) throw new ArgumentOutOfRangeException(nameof(maxZoom), maxZoom, "The maximum zoom must be positive.");
            var (z, ox, oy) = ZoomAboutCore(zoom, offset.X, offset.Y, at.X, at.Y, factor, minZoom, maxZoom);
            return z == zoom && ox == offset.X && oy == offset.Y ? (zoom, offset) : (z, new PointF((float)ox, (float)oy));
        }

        private static (double Zoom, double X, double Y) ZoomAboutCore(double zoom, double ox, double oy, double atX, double atY, double factor, double minZoom, double maxZoom)
        {
            double target = Math.Max(minZoom, Math.Min(maxZoom, zoom * factor));
            if (!(target > 0) || double.IsInfinity(target)) return (zoom, ox, oy);
            // A factor of 1 has no direction: above a lowered MaxZoom it snapped the view down to the limit.
            if (factor == 1 || (factor > 1 ? target < zoom : target > zoom)) return (zoom, ox, oy);
            double f = target / zoom;
            // The content point under `at` must stay under it: at = c·z + o = c·z' + o'.
            double nx = atX - (atX - ox) * f, ny = atY - (atY - oy) * f;
            if (!(Math.Abs(nx) <= float.MaxValue) || !(Math.Abs(ny) <= float.MaxValue)) return (zoom, ox, oy);
            return (target, nx, ny);
        }

        /// <summary>The (zoom, offset) that fits <paramref name="content"/> inside <paramref name="viewport"/>, centred.</summary>
        public static (double Zoom, PointF Offset) Fit(Size content, Size viewport)
        {
            if (content.Width <= 0 || content.Height <= 0 || viewport.Width <= 0 || viewport.Height <= 0) return (1, PointF.Empty);
            double z = Math.Min((double)viewport.Width / content.Width, (double)viewport.Height / content.Height);
            return (z, new PointF((float)((viewport.Width - content.Width * z) / 2), (float)((viewport.Height - content.Height * z) / 2)));
        }

        /// <summary>A 32-bit ARGB <see cref="Bitmap"/> from row-major RGBA bytes (4 per pixel) — portable renderer output.</summary>
        public static Bitmap BitmapFromRgba(int width, int height, byte[] rgba)
        {
            if (width < 1) throw new ArgumentOutOfRangeException(nameof(width), width, "Width must be positive.");
            if (height < 1) throw new ArgumentOutOfRangeException(nameof(height), height, "Height must be positive.");
            if (rgba is null) throw new ArgumentNullException(nameof(rgba));
            if (rgba.LongLength != (long)width * height * 4) throw new ArgumentException("Expected width × height × 4 bytes.", nameof(rgba));
            var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            try
            {
                Fill(bmp, width, height, rgba);
            }
            catch
            {
                bmp.Dispose();
                throw;
            }
            return bmp;
        }

        private static void Fill(Bitmap bmp, int width, int height, byte[] rgba)
        {
            BitmapData data = bmp.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                var row = new byte[width * 4];
                for (int y = 0; y < height; y++)
                {
                    int src = y * width * 4;
                    for (int x = 0; x < width; x++)
                    {
                        int i = x * 4;
                        row[i] = rgba[src + i + 2];     // B
                        row[i + 1] = rgba[src + i + 1]; // G
                        row[i + 2] = rgba[src + i];     // R
                        row[i + 3] = rgba[src + i + 3]; // A
                    }
                    Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, row.Length);
                }
            }
            finally { bmp.UnlockBits(data); }
        }

        // ---------- painting & input ----------

        protected override void OnPaint(PaintEventArgs e)
        {
            // The image first, then the Paint event, so handlers draw overlays (via ContentToView) on top of it.
            if (_image is not null) DrawImage(e, _image);
            base.OnPaint(e);
        }

        private void DrawImage(PaintEventArgs e, Image image)
        {
            Graphics g = e.Graphics;
            g.InterpolationMode = _smooth ? InterpolationMode.HighQualityBicubic : InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = _smooth ? PixelOffsetMode.HighQuality : PixelOffsetMode.Half; // Half: no half-pixel shift
            double x = _ox, y = _oy, w = image.Width * Zoom, h = image.Height * Zoom;
            // GDI+'s nearest-neighbour stretch drifts from ContentToView once magnified far enough (a boundary meant for
            // view x 100 landed at 109 at zoom 2e4, and at 1e6 not at all), so a magnified view maps each pixel itself.
            if (!_smooth && Zoom > 1) { DrawNearest(g, image, e.ClipRectangle, x, y, Zoom); return; }
            // Its bicubic stretch drifts the same way (a boundary meant for view x 100.25 landed at 92.6 at zoom 1000, 141 at
            // 5000), so a magnified smooth view is interpolated here too.
            if (_smooth && Zoom > 1) { DrawBicubic(g, image, e.ClipRectangle, x, y, Zoom); return; }
            if (Math.Max(Math.Max(Math.Abs(x), Math.Abs(y)), Math.Max(Math.Abs(x + w), Math.Abs(y + h))) <= SafeCoordinate)
            {
                if (_smooth) DrawSmooth(g, image, x, y, w, h, 0, 0, image.Width, image.Height);
                else g.DrawImage(image, new RectangleF((float)x, (float)y, (float)w, (float)h));
                return;
            }
            // Far off the origin (deep zoom, long pan) GDI+ overflows on the full destination rectangle: draw only the
            // whole source pixels in view.
            Rectangle clip = e.ClipRectangle;
            double z = Zoom;
            int c0 = SourceIndex(Math.Floor((clip.Left - x) / z), image.Width), c1 = SourceIndex(Math.Ceiling((clip.Right - x) / z), image.Width);
            int r0 = SourceIndex(Math.Floor((clip.Top - y) / z), image.Height), r1 = SourceIndex(Math.Ceiling((clip.Bottom - y) / z), image.Height);
            if (c1 <= c0 || r1 <= r0) return;
            double dx = x + c0 * z, dy = y + r0 * z, dr = x + c1 * z, db = y + r1 * z;
            if (Math.Max(Math.Max(Math.Abs(dx), Math.Abs(dy)), Math.Max(Math.Abs(dr), Math.Abs(db))) <= SafeCoordinate)
            {
                var dest = new RectangleF((float)dx, (float)dy, (float)(dr - dx), (float)(db - dy));
                var src = new RectangleF(c0, r0, c1 - c0, r1 - r0);
                if (_smooth) DrawSmooth(g, image, dx, dy, dr - dx, db - dy, c0, r0, c1 - c0, r1 - r0);
                else g.DrawImage(image, dest, src, GraphicsUnit.Pixel);
                return;
            }
            // Each source pixel spans millions of view pixels, so only a few are in view: fill their blocks.
            using var pixels = new Bitmap(c1 - c0, r1 - r0, PixelFormat.Format32bppArgb);
            using (var pg = Graphics.FromImage(pixels))
            {
                pg.CompositingMode = CompositingMode.SourceCopy;
                pg.DrawImage(image, new Rectangle(0, 0, c1 - c0, r1 - r0), c0, r0, c1 - c0, r1 - r0, GraphicsUnit.Pixel);
            }
            for (int j = 0; j < r1 - r0; j++)
                for (int i = 0; i < c1 - c0; i++)
                {
                    double l = Math.Max(x + (c0 + i) * z, clip.Left), t = Math.Max(y + (r0 + j) * z, clip.Top);
                    double r = Math.Min(x + (c0 + i + 1) * z, clip.Right), b = Math.Min(y + (r0 + j + 1) * z, clip.Bottom);
                    if (!(r > l && b > t)) continue;
                    using var brush = new SolidBrush(pixels.GetPixel(i, j));
                    g.FillRectangle(brush, (float)l, (float)t, (float)(r - l), (float)(b - t));
                }
        }

        // Bicubic sampling reaches past the image's edge; the default wrap mode reads transparent black there, which faded
        // a magnified image's border. Mirroring the edge pixels keeps it solid.
        // GDI+ moves a fractional destination to a whole pixel (an offset of 5.4 was drawn at 4.6, up to 0.9 px off
        // ContentToView) but keeps a fractional source, so the destination is widened to whole pixels and the source with it.
        private static void DrawSmooth(Graphics g, Image image, double x, double y, double w, double h, double sx, double sy, double sw, double sh)
        {
            double zx = w / sw, zy = h / sh;
            double l = Math.Floor(x), t = Math.Floor(y), r = Math.Ceiling(x + w), b = Math.Ceiling(y + h);
            var src = new RectangleF((float)(sx + (l - x) / zx), (float)(sy + (t - y) / zy), (float)((r - l) / zx), (float)((b - t) / zy));
            using var attributes = new ImageAttributes();
            attributes.SetWrapMode(WrapMode.TileFlipXY);
            var corners = new[] { new PointF((float)l, (float)t), new PointF((float)r, (float)t), new PointF((float)l, (float)b) };
            g.DrawImage(image, corners, src, GraphicsUnit.Pixel, attributes);
        }

        // Each view pixel shows the source pixel under its centre, as ViewToContent maps it.
        private static void DrawNearest(Graphics g, Image image, Rectangle clip, double x, double y, double z)
        {
            if (clip.Width <= 0 || clip.Height <= 0) return;
            int c0 = SourceIndex(Math.Floor((clip.Left - x) / z), image.Width), c1 = SourceIndex(Math.Ceiling((clip.Right - x) / z), image.Width);
            int r0 = SourceIndex(Math.Floor((clip.Top - y) / z), image.Height), r1 = SourceIndex(Math.Ceiling((clip.Bottom - y) / z), image.Height);
            if (c1 <= c0 || r1 <= r0) return;
            int sw = c1 - c0, sh = r1 - r0;
            int[] cols = Indices(clip.Left, clip.Width, x, z, c0, c1), rows = Indices(clip.Top, clip.Height, y, z, r0, r1);
            var source = new int[sw * sh];
            using (var pixels = new Bitmap(sw, sh, PixelFormat.Format32bppArgb))
            {
                using (var pg = Graphics.FromImage(pixels))
                {
                    pg.CompositingMode = CompositingMode.SourceCopy;
                    pg.DrawImage(image, new Rectangle(0, 0, sw, sh), c0, r0, sw, sh, GraphicsUnit.Pixel);
                }
                BitmapData data = pixels.LockBits(new Rectangle(0, 0, sw, sh), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try { for (int j = 0; j < sh; j++) Marshal.Copy(data.Scan0 + j * data.Stride, source, j * sw, sw); }
                finally { pixels.UnlockBits(data); }
            }
            var view = new int[clip.Width];
            using var bmp = new Bitmap(clip.Width, clip.Height, PixelFormat.Format32bppArgb);
            BitmapData target = bmp.LockBits(new Rectangle(0, 0, clip.Width, clip.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int j = 0; j < clip.Height; j++)
                {
                    int row = rows[j];
                    for (int i = 0; i < clip.Width; i++) view[i] = row < 0 || cols[i] < 0 ? 0 : source[row * sw + cols[i]];
                    Marshal.Copy(view, 0, target.Scan0 + j * target.Stride, clip.Width);
                }
            }
            finally { bmp.UnlockBits(target); }
            g.DrawImage(bmp, clip, 0, 0, clip.Width, clip.Height, GraphicsUnit.Pixel);   // 1:1, so no resampling
        }

        // Each view pixel inside the image takes the bicubic (Keys, a = -0.5) interpolation of the premultiplied source at the
        // point under its centre, with the edge pixels repeated past the border so the edges stay solid.
        private static void DrawBicubic(Graphics g, Image image, Rectangle clip, double x, double y, double z)
        {
            if (clip.Width <= 0 || clip.Height <= 0) return;
            int c0 = SourceIndex(Math.Floor((clip.Left - x) / z) - 2, image.Width), c1 = SourceIndex(Math.Ceiling((clip.Right - x) / z) + 2, image.Width);
            int r0 = SourceIndex(Math.Floor((clip.Top - y) / z) - 2, image.Height), r1 = SourceIndex(Math.Ceiling((clip.Bottom - y) / z) + 2, image.Height);
            if (c1 <= c0 || r1 <= r0) return;
            int sw = c1 - c0, sh = r1 - r0;
            var source = new int[sw * sh];
            using (var pixels = new Bitmap(sw, sh, PixelFormat.Format32bppPArgb))
            {
                using (var pg = Graphics.FromImage(pixels))
                {
                    pg.CompositingMode = CompositingMode.SourceCopy;
                    pg.DrawImage(image, new Rectangle(0, 0, sw, sh), c0, r0, sw, sh, GraphicsUnit.Pixel);
                }
                BitmapData data = pixels.LockBits(new Rectangle(0, 0, sw, sh), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                try { for (int j = 0; j < sh; j++) Marshal.Copy(data.Scan0 + j * data.Stride, source, j * sw, sw); }
                finally { pixels.UnlockBits(data); }
            }
            Taps(clip.Left, clip.Width, x, z, image.Width, c0, sw, out int[] colTap, out double[] colWeight);
            Taps(clip.Top, clip.Height, y, z, image.Height, r0, sh, out int[] rowTap, out double[] rowWeight);
            // Source rows interpolated across the view columns, then each view row down four of them. A view row's taps are
            // at most four consecutive rows, so four slots (by row mod 4) hold them, recomputed as the rows move down.
            var across = new double[4][];
            var held = new[] { -1, -1, -1, -1 };
            for (int k = 0; k < 4; k++) across[k] = new double[clip.Width * 4];
            double[] Across(int j)
            {
                double[] line = across[j % 4];
                if (held[j % 4] == j) return line;
                held[j % 4] = j;
                for (int i = 0; i < clip.Width; i++)
                {
                    if (colTap[i * 4] < 0) continue;
                    double a = 0, r = 0, gr = 0, b = 0;
                    for (int k = 0; k < 4; k++)
                    {
                        int p = source[j * sw + colTap[i * 4 + k]];
                        double w = colWeight[i * 4 + k];
                        a += w * ((p >> 24) & 0xFF); r += w * ((p >> 16) & 0xFF); gr += w * ((p >> 8) & 0xFF); b += w * (p & 0xFF);
                    }
                    line[i * 4] = a; line[i * 4 + 1] = r; line[i * 4 + 2] = gr; line[i * 4 + 3] = b;
                }
                return line;
            }
            var view = new int[clip.Width];
            using var bmp = new Bitmap(clip.Width, clip.Height, PixelFormat.Format32bppPArgb);
            BitmapData target = bmp.LockBits(new Rectangle(0, 0, clip.Width, clip.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                var lines = new double[4][];
                for (int j = 0; j < clip.Height; j++)
                {
                    if (rowTap[j * 4] >= 0)
                        for (int k = 0; k < 4; k++) lines[k] = Across(rowTap[j * 4 + k]);
                    for (int i = 0; i < clip.Width; i++)
                    {
                        if (rowTap[j * 4] < 0 || colTap[i * 4] < 0) { view[i] = 0; continue; }
                        double a = 0, r = 0, gr = 0, b = 0;
                        for (int k = 0; k < 4; k++)
                        {
                            double[] line = lines[k];
                            double w = rowWeight[j * 4 + k];
                            a += w * line[i * 4]; r += w * line[i * 4 + 1]; gr += w * line[i * 4 + 2]; b += w * line[i * 4 + 3];
                        }
                        // Overshoot is clipped, and a premultiplied colour never exceeds its alpha.
                        int ia = Channel(a, 255);
                        view[i] = (ia << 24) | (Channel(r, ia) << 16) | (Channel(gr, ia) << 8) | Channel(b, ia);
                    }
                    Marshal.Copy(view, 0, target.Scan0 + j * target.Stride, clip.Width);
                }
            }
            finally { bmp.UnlockBits(target); }
            g.DrawImage(bmp, clip, 0, 0, clip.Width, clip.Height, GraphicsUnit.Pixel);   // 1:1, so no resampling
        }

        // For each of count view pixels from start: the four source taps (less first, clamped to the image) and their weights
        // around the point under the pixel's centre, or a first tap of -1 where that point is outside the image.
        private static void Taps(int start, int count, double offset, double z, int size, int first, int span, out int[] taps, out double[] weights)
        {
            taps = new int[count * 4];
            weights = new double[count * 4];
            for (int i = 0; i < count; i++)
            {
                double u = (start + i + 0.5 - offset) / z;
                if (!(u >= 0 && u < size)) { taps[i * 4] = -1; continue; }
                double s = u - 0.5, f = Math.Floor(s), t = s - f;
                for (int k = 0; k < 4; k++)
                {
                    double index = Math.Max(0, Math.Min(size - 1, f - 1 + k));
                    taps[i * 4 + k] = (int)Math.Max(0, Math.Min(span - 1, index - first));
                    weights[i * 4 + k] = Cubic(Math.Abs(t + 1 - k));
                }
            }
        }

        private static double Cubic(double d)
        {
            const double A = -0.5;
            return d <= 1 ? ((A + 2) * d - (A + 3)) * d * d + 1 : d < 2 ? ((A * d - 5 * A) * d + 8 * A) * d - 4 * A : 0;
        }

        private static int Channel(double v, int max) => (int)Math.Max(0, Math.Min(max, Math.Round(v)));

        // The source index (less first) under the centre of each of count view pixels from start, or -1 outside [first, end).
        private static int[] Indices(int start, int count, double offset, double z, int first, int end)
        {
            var result = new int[count];
            for (int i = 0; i < count; i++)
            {
                double s = Math.Floor((start + i + 0.5 - offset) / z);
                result[i] = s >= first && s < end ? (int)s - first : -1;
            }
            return result;
        }

        private static int SourceIndex(double index, int size) => (int)Math.Max(0, Math.Min(size, index));

        private const double SafeCoordinate = 1 << 22;

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (!_userAdjusted) FitToView();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_image is null || e.Delta == 0) return;
            double notches = Math.Max(-50, Math.Min(50, e.Delta / 120.0)); // a synthetic huge delta must not overflow the power
            double factor = Math.Pow(WheelFactor, notches);
            // A power that overflows (WheelFactor 1e200, two notches) dropped the turn; held to the double range, it zooms to the limit.
            factor = Math.Max(double.Epsilon, Math.Min(double.MaxValue, factor));
            ZoomAt(e.Location, factor);
            // Handled, as the WPF presenter marks it: otherwise the wheel went on to the parent, so a scrolling panel scrolled
            // while the plot zoomed.
            if (e is HandledMouseEventArgs handled) handled.Handled = true;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            // Capture before the handlers: one that releases it (or opens a modal dialog, which takes it) once left the plot
            // holding capture with no button down, so the next click anywhere in the app went to the plot.
            if (e.Button == MouseButtons.Left) { _dragFrom = e.Location; Capture = true; }
            base.OnMouseDown(e);
            // Focus on click, not on hover: stealing focus while the pointer merely crosses the plot would interrupt typing
            // elsewhere. (Windows 10+ delivers the wheel to the window under the cursor anyway.)
            if (CanFocus) Focus();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragFrom is Point from && e.Button == MouseButtons.Left)
            {
                PanBy(e.X - from.X, e.Y - from.Y);
                _dragFrom = e.Location;
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            // Only the left button ends the pan: a right-click during a drag ended it with the left button still held.
            if (e.Button != MouseButtons.Left) return;
            _dragFrom = null;
            Capture = false;
        }

        private bool _otherButtonUp;

        protected override void WndProc(ref Message m)
        {
            // WinForms releases capture after every button-up, so a right, middle or X release during a left drag took
            // capture away and OnMouseCaptureChanged ended the pan. Keep the drag through that release and take capture back.
            const int WM_RBUTTONUP = 0x205, WM_MBUTTONUP = 0x208, WM_XBUTTONUP = 0x20C, MK_LBUTTON = 1;
            if (_dragFrom != null && (m.Msg == WM_RBUTTONUP || m.Msg == WM_MBUTTONUP || m.Msg == WM_XBUTTONUP)
                && ((long)m.WParam & MK_LBUTTON) != 0)
            {
                _otherButtonUp = true;
                try { base.WndProc(ref m); }
                finally { _otherButtonUp = false; }
                if (_dragFrom != null && !Capture) Capture = true;
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            // Capture taken away mid-drag (Alt+Tab, a dialog) means no MouseUp comes; a later move with the button held
            // would pan from the stale start point. (WinForms' own release after another button's up is not that.)
            if (!_otherButtonUp) _dragFrom = null;
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left) FitToView();
        }

        // True if the view changed; ViewChanged is raised only then. A user zoom or pan turns auto-fit off before the event,
        // so a handler that calls FitToView turns it back on (it was once turned off again after the handler returned).
        private bool SetView(double zoom, double ox, double oy, bool userAdjusts = false)
        {
            bool changed = zoom != Zoom || ox != _ox || oy != _oy;
            Zoom = zoom;
            _ox = ox;
            _oy = oy;
            if (changed && userAdjusts) _userAdjusted = true;
            Invalidate();
            if (changed) ViewChanged?.Invoke(this, EventArgs.Empty);
            return changed;
        }
    }
}
