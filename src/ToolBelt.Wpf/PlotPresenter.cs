// ToolBelt.Wpf drop-in — Windows-only (net8.0-windows), self-contained (BCL + WPF).
using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ToolBelt.Wpf
{
    /// <summary>
    /// Displays a figure — any <see cref="ImageSource"/>: a <see cref="BitmapSource"/> for raster plots, a
    /// <see cref="DrawingImage"/> for vector content — with zoom and pan: the mouse wheel zooms about the cursor, a
    /// left-button drag pans, a double-click fits the figure to the view. The figure is fitted automatically when the
    /// source or the control's size first becomes known, and when a source of a different size replaces it; a
    /// same-size source (a live plot's next frame) keeps the current zoom and pan. With <see cref="Smooth"/> off (the default) bitmaps are
    /// scaled nearest-neighbour, so individual cells of a heat map or waterfall stay crisp when zoomed.
    /// <para>
    /// Template-free (a <see cref="FrameworkElement"/> that draws itself), so it needs no theme resources. The view is
    /// a plain <see cref="Matrix"/> (<see cref="ViewTransform"/>) mapping figure coordinates to control coordinates;
    /// <see cref="ContentToView"/>/<see cref="ViewToContent"/> convert for overlays or a cursor readout, and the zoom
    /// math is exposed as pure functions (<see cref="ZoomAbout"/>, <see cref="FitMatrix"/>).
    /// <see cref="BitmapFromRgba"/> turns raw RGBA pixels (e.g. a portable renderer's output) into a bitmap.
    /// </para>
    /// </summary>
    public sealed class PlotPresenter : FrameworkElement
    {
        public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
            nameof(Source), typeof(ImageSource), typeof(PlotPresenter),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender,
                (d, e) => ((PlotPresenter)d).OnSourceChanged((ImageSource?)e.OldValue, (ImageSource?)e.NewValue)));

        public static readonly DependencyProperty SmoothProperty = DependencyProperty.Register(
            nameof(Smooth), typeof(bool), typeof(PlotPresenter),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender, (d, e) => ((PlotPresenter)d).ApplyScalingMode()));

        public static readonly DependencyProperty BackgroundProperty = DependencyProperty.Register(
            nameof(Background), typeof(Brush), typeof(PlotPresenter),
            new FrameworkPropertyMetadata(Brushes.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));

        private Matrix _view = Matrix.Identity;
        private bool _fitPending = true;
        private Point? _dragFrom;
        private double _wheelFactor = 1.2;

        public PlotPresenter()
        {
            ClipToBounds = true;
            Focusable = true;
            ApplyScalingMode();
        }

        public ImageSource? Source
        {
            get => (ImageSource?)GetValue(SourceProperty);
            set => SetValue(SourceProperty, value);
        }

        /// <summary>Smooth (linear) scaling for bitmaps; false keeps pixels crisp. Default false.</summary>
        public bool Smooth
        {
            get => (bool)GetValue(SmoothProperty);
            set => SetValue(SmoothProperty, value);
        }

        /// <summary>Fills the area around the figure (also makes it hit-testable for mouse input).</summary>
        public Brush? Background
        {
            get => (Brush?)GetValue(BackgroundProperty);
            set => SetValue(BackgroundProperty, value);
        }

        /// <summary>The smallest scale fitting and zooming allow: a positive finite number.</summary>
        public double MinZoom
        {
            get => _minZoom;
            set => _minZoom = value > 0 && !double.IsInfinity(value)
                ? value
                : throw new ArgumentOutOfRangeException(nameof(value), value, "MinZoom must be a positive finite number.");
        }

        /// <summary>
        /// The largest scale fitting and zooming allow: a positive finite number. Set below <see cref="MinZoom"/>, it reads
        /// as <see cref="MinZoom"/> (as a RangeBase's Maximum is coerced), so the order the two are set in does not matter.
        /// </summary>
        public double MaxZoom
        {
            get => Math.Max(_maxZoom, _minZoom);   // MinZoom 5 with MaxZoom 1 sent every zoom to 5, above the "largest" scale
            set => _maxZoom = value > 0 && !double.IsInfinity(value)
                ? value
                : throw new ArgumentOutOfRangeException(nameof(value), value, "MaxZoom must be a positive finite number.");
        }

        private double _minZoom = 0.02, _maxZoom = 64;

        /// <summary>Zoom multiplier per mouse-wheel notch: a positive finite number (below 1 reverses the wheel).</summary>
        public double WheelFactor
        {
            get => _wheelFactor;
            set => _wheelFactor = value > 0 && !double.IsInfinity(value)
                ? value
                : throw new ArgumentOutOfRangeException(nameof(value), value, "WheelFactor must be a positive finite number.");
        }

        /// <summary>Figure → control coordinates.</summary>
        public Matrix ViewTransform => _view;

        /// <summary>The current scale (1 = one figure unit per device-independent pixel).</summary>
        public double Zoom => _view.M11;

        /// <summary>Raised whenever the view (zoom or pan) changes.</summary>
        public event EventHandler? ViewChanged;

        public Point ContentToView(Point content) => _view.Transform(content);

        public Point ViewToContent(Point view)
        {
            Matrix inverse = _view;
            inverse.Invert();
            return inverse.Transform(view);
        }

        /// <summary>Zooms by <paramref name="factor"/> keeping <paramref name="viewPoint"/> fixed on screen.</summary>
        public void ZoomAt(Point viewPoint, double factor) => SetView(ZoomAbout(_view, viewPoint, factor, MinZoom, MaxZoom));

        /// <summary>
        /// Moves the figure by <paramref name="delta"/> device-independent pixels (which must be finite). A pan whose
        /// offset would overflow to infinity is ignored.
        /// </summary>
        public void PanBy(Vector delta)
        {
            if (!double.IsFinite(delta.X) || !double.IsFinite(delta.Y))
                throw new ArgumentOutOfRangeException(nameof(delta), delta, "The pan must be finite.");   // NaN stuck in the view
            Matrix m = _view;
            m.Translate(delta.X, delta.Y);
            if (IsFinite(m)) SetView(m);
        }

        /// <summary>Scales the figure to fit the control, centred, preserving aspect ratio.</summary>
        public void FitToView()
        {
            _fitPending = false;
            ImageSource? src = Source;
            if (src is null || ActualWidth <= 0 || ActualHeight <= 0) { _fitPending = src != null; return; }
            SetView(ClampedFit(src));
        }

        // The fit matrix with its scale clamped to [MinZoom, MaxZoom] — shared by FitToView and the render-time auto-fit.
        private Matrix ClampedFit(ImageSource src)
        {
            Matrix fit = FitMatrix(new Size(src.Width, src.Height), new Size(ActualWidth, ActualHeight));
            double s = Clamp(fit.M11, MinZoom, MaxZoom);
            Matrix m = s != fit.M11 ? FitAtScale(new Size(src.Width, src.Height), new Size(ActualWidth, ActualHeight), s) : fit;
            // A figure too big to fit at a scale WPF can invert (with MinZoom below that scale) kept the old view: it is
            // shown at the smallest invertible scale, centred, when MaxZoom allows it.
            if (!m.HasInverse && SmallestInvertibleScale <= MaxZoom && s < SmallestInvertibleScale)
                m = FitAtScale(new Size(src.Width, src.Height), new Size(ActualWidth, ActualHeight), SmallestInvertibleScale);
            // A 1e10-wide figure fitted to a scale ViewToContent could not invert; a clamp to 1e308 gave infinite offsets,
            // which every later pan and zoom then refused.
            return m.HasInverse && IsFinite(m) ? m : _view;
        }

        /// <summary>
        /// Shows the figure at 1:1 from the top-left corner, or at the nearest zoom in [<see cref="MinZoom"/>,
        /// <see cref="MaxZoom"/>] when 1 is outside it.
        /// </summary>
        public void ResetView()
        {
            _fitPending = false;
            // Identity ignored the zoom limits: with MinZoom 2 the view sat at 1 and the next zoom by 1 jumped to 2.
            double s = Clamp(1.0, MinZoom, MaxZoom);
            // A MaxZoom below about 5e-8 gave a scale WPF treats as singular, and ViewToContent then threw: such a view is
            // refused here as ZoomAbout and Fit refuse it.
            var m = new Matrix(s, 0, 0, s, 0, 0);
            if (m.HasInverse) SetView(m);
        }

        // ---------- pure view math ----------

        /// <summary>
        /// The view after zooming <paramref name="view"/> by <paramref name="factor"/> about <paramref name="viewPoint"/>,
        /// with the resulting scale clamped to [<paramref name="minZoom"/>, <paramref name="maxZoom"/>]. The scale is the
        /// length of the x axis (|M11| for an unrotated view); both axes are scaled by the same factor, so a mirrored
        /// (y-up) or non-uniform view keeps its signs and aspect. The figure point under <paramref name="viewPoint"/>
        /// stays under it. A zoom that would leave the view non-invertible (WPF treats
        /// a scale below about 5e-8 as singular) or not finite returns <paramref name="view"/> unchanged.
        /// <paramref name="viewPoint"/> must be finite, and the bounds not NaN with <paramref name="minZoom"/> at most
        /// <paramref name="maxZoom"/>.
        /// </summary>
        public static Matrix ZoomAbout(Matrix view, Point viewPoint, double factor, double minZoom = 0, double maxZoom = double.MaxValue)
        {
            if (!(factor > 0) || double.IsInfinity(factor)) throw new ArgumentOutOfRangeException(nameof(factor), factor, "Factor must be positive.");
            if (!double.IsFinite(viewPoint.X) || !double.IsFinite(viewPoint.Y))
                throw new ArgumentOutOfRangeException(nameof(viewPoint), viewPoint, "The point must be finite.");   // a NaN offset still "had an inverse"
            // A NaN bound turned that side of the clamp off; min above max sent every zoom to min.
            if (double.IsNaN(minZoom)) throw new ArgumentOutOfRangeException(nameof(minZoom), minZoom, "The bound must not be NaN.");
            if (double.IsNaN(maxZoom) || maxZoom < minZoom)
                throw new ArgumentOutOfRangeException(nameof(maxZoom), maxZoom, "The bound must not be NaN or below minZoom.");
            // The signed M11 was the scale and M11 and M22 were clamped apart: a y-up view (M22 = -1) was clamped to a
            // positive scale, flipping the figure and losing the anchor, and a non-uniform view lost its anchor.
            bool axisAligned = view.M12 == 0 && view.M21 == 0;
            double current = axisAligned ? Math.Abs(view.M11) : Hypot(view.M11, view.M12);
            double target = Clamp(current * factor, minZoom, maxZoom);
            double f = target / current;
            if (double.IsNaN(f) || double.IsInfinity(f)) return view;
            Matrix m = view;
            m.ScaleAt(f, f, viewPoint.X, viewPoint.Y);
            // current * (target / current) can miss target by an ulp, leaving the scale just outside the bounds.
            if (axisAligned)
            {
                bool uniform = Math.Abs(view.M22) == Math.Abs(view.M11);
                m.M11 = Math.CopySign(Clamp(Math.Abs(m.M11), minZoom, maxZoom), m.M11);
                if (uniform) m.M22 = Math.CopySign(Math.Abs(m.M11), m.M22);
            }
            return m.HasInverse && IsFinite(m) ? m : view;   // ViewToContent and panning invert the view
        }

        private static double Hypot(double x, double y)
        {
            x = Math.Abs(x); y = Math.Abs(y);
            double big = Math.Max(x, y), small = Math.Min(x, y);
            if (big == 0 || double.IsInfinity(big)) return big;
            double r = small / big;
            return big * Math.Sqrt(1 + r * r);
        }

        private static bool IsFinite(Matrix m)
            => double.IsFinite(m.M11) && double.IsFinite(m.M12) && double.IsFinite(m.M21) && double.IsFinite(m.M22)
            && double.IsFinite(m.OffsetX) && double.IsFinite(m.OffsetY);

        // WPF treats a matrix whose determinant is under 10 * double.Epsilon (2.2e-15) as singular: a uniform scale under
        // 4.72e-8. This is the smallest round scale above that.
        private const double SmallestInvertibleScale = 5e-8;

        /// <summary>
        /// The uniform scale-and-centre transform that fits <paramref name="content"/> inside <paramref name="viewport"/>.
        /// A figure more than about 2e7 times the viewport needs a scale below about 5e-8, which WPF treats as singular:
        /// the matrix is the exact fit but has no inverse (<see cref="Matrix.HasInverse"/> is false), and
        /// <see cref="ZoomAbout"/> leaves such a view unchanged. The control's own fit uses the smallest invertible scale.
        /// </summary>
        public static Matrix FitMatrix(Size content, Size viewport)
        {
            // NaN and ∞ sizes gave a NaN matrix, which can't be inverted or drawn.
            if (!(content.Width > 0) || !(content.Height > 0) || !(viewport.Width > 0) || !(viewport.Height > 0)
                || double.IsInfinity(content.Width) || double.IsInfinity(content.Height)
                || double.IsInfinity(viewport.Width) || double.IsInfinity(viewport.Height)) return Matrix.Identity;
            double s = Math.Min(viewport.Width / content.Width, viewport.Height / content.Height);
            if (!(s > 0) || double.IsInfinity(s)) return Matrix.Identity;   // a subnormal content size overflowed the scale
            return FitAtScale(content, viewport, s);
        }

        /// <summary>
        /// A frozen 32-bit bitmap from row-major RGBA bytes (4 per pixel, not premultiplied) — the layout portable
        /// raster renderers produce. Alpha is premultiplied into the colour on the way, as WPF's Pbgra32 expects. A dpi WPF
        /// would not keep (it turns a tiny one into 96 and gives a huge one a size of 0) throws ArgumentOutOfRangeException.
        /// </summary>
        public static BitmapSource BitmapFromRgba(int width, int height, byte[] rgba, double dpi = 96)
        {
            if (width < 1) throw new ArgumentOutOfRangeException(nameof(width), width, "Width must be positive.");
            if (height < 1) throw new ArgumentOutOfRangeException(nameof(height), height, "Height must be positive.");
            if (rgba is null) throw new ArgumentNullException(nameof(rgba));
            if (!(dpi > 0) || double.IsInfinity(dpi)) throw new ArgumentOutOfRangeException(nameof(dpi), dpi, "DPI must be a positive finite number.");
            // In long: int arithmetic wrapped, so 32768² × 4 matched an empty array.
            if (rgba.Length != (long)width * height * 4) throw new ArgumentException("Expected width × height × 4 bytes.", nameof(rgba));
            var bgra = new byte[rgba.Length];
            for (int i = 0; i < rgba.Length; i += 4)
            {
                int a = rgba[i + 3];
                bgra[i] = (byte)((rgba[i + 2] * a + 127) / 255);
                bgra[i + 1] = (byte)((rgba[i + 1] * a + 127) / 255);
                bgra[i + 2] = (byte)((rgba[i] * a + 127) / 255);
                bgra[i + 3] = (byte)a;
            }
            BitmapSource bmp = BitmapSource.Create(width, height, dpi, dpi, PixelFormats.Pbgra32, null, bgra, width * 4);
            // WPF quietly replaces a dpi it cannot use: 1e-300 came back as 96, and 1e300 made a bitmap of size 0 that
            // showed nothing. Such a dpi is refused instead of giving a bitmap other than the one asked for.
            if (!Sized(bmp.Width, width * 96.0 / dpi) || !Sized(bmp.Height, height * 96.0 / dpi))
                throw new ArgumentOutOfRangeException(nameof(dpi), dpi, "DPI is outside the range WPF keeps for this bitmap.");
            bmp.Freeze();
            return bmp;
        }

        // Whether WPF's size is the expected one, pixels·96/dpi, to within its own rounding (at 2^-149 it kept the dpi but
        // sized the bitmap as at 96). A size of 0 or ∞ fails the comparison, and so does an expected size that overflowed.
        private static bool Sized(double actual, double expected)
            => !double.IsInfinity(expected) && Math.Abs(actual - expected) <= 1e-6 * expected;

        // ---------- rendering & input ----------

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Background, null, new Rect(RenderSize));
            ImageSource? src = Source;
            if (src is null) return;
            if (_fitPending) FitToViewSilently();
            dc.PushTransform(new MatrixTransform(_view));
            dc.DrawImage(src, new Rect(0, 0, src.Width, src.Height));
            dc.Pop();
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            if (_fitPending) FitToView();
        }

        // A new figure of the same size (a live plot's next frame) keeps the user's zoom and pan; a first or resized one is fitted.
        private void OnSourceChanged(ImageSource? old, ImageSource? now)
        {
            if (old is null || now is null || old.Width != now.Width || old.Height != now.Height) _fitPending = true;
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            base.OnMouseWheel(e);
            if (Source is null || e.Delta == 0) return;
            double factor = Math.Pow(WheelFactor, e.Delta / 120.0);
            if (!(factor > 0) || double.IsInfinity(factor)) return;   // a huge delta can overflow or underflow the power
            ZoomAt(e.GetPosition(this), factor);
            e.Handled = true;
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            Focus();
            if (e.ClickCount == 2) { FitToView(); e.Handled = true; return; }
            _dragFrom = e.GetPosition(this);
            CaptureMouse();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragFrom is Point from && IsMouseCaptured)
            {
                Point now = e.GetPosition(this);
                PanBy(now - from);
                _dragFrom = now;
            }
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            _dragFrom = null;
            if (IsMouseCaptured) ReleaseMouseCapture();
        }

        private void FitToViewSilently()
        {
            // Called from OnRender: compute the fit without invalidating the visual we are drawing, and tell listeners
            // (overlays, cursor readouts) after the render pass rather than from inside it.
            ImageSource? src = Source;
            if (src is null || ActualWidth <= 0 || ActualHeight <= 0) return;
            _view = ClampedFit(src);
            _fitPending = false;
            Dispatcher.BeginInvoke(new Action(() => ViewChanged?.Invoke(this, EventArgs.Empty)), System.Windows.Threading.DispatcherPriority.Render);
        }

        private void SetView(Matrix m)
        {
            _view = m;
            InvalidateVisual();
            ViewChanged?.Invoke(this, EventArgs.Empty);
        }

        private void ApplyScalingMode()
            => RenderOptions.SetBitmapScalingMode(this, Smooth ? BitmapScalingMode.HighQuality : BitmapScalingMode.NearestNeighbor);

        private static Matrix FitAtScale(Size content, Size viewport, double s)
        {
            var m = new Matrix(s, 0, 0, s, (viewport.Width - content.Width * s) / 2, (viewport.Height - content.Height * s) / 2);
            return m;
        }

        private static double Clamp(double v, double lo, double hi) => v < lo ? lo : (v > hi ? hi : v);
    }
}
