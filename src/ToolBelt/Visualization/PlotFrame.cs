// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Numerics;

namespace ToolBelt.Visualization
{
    /// <summary>
    /// The mapping between a plot's data space and its pixel area: a pixel rectangle (y grows downward, as in
    /// SVG and raster images) plus the data ranges shown in it, optionally logarithmic. Renderers and overlays
    /// share one frame so annotations, gridlines and series agree to the pixel. Degenerate (zero-width) data
    /// ranges map to the centre of the area rather than dividing by zero. Values outside the range map outside
    /// the area — clipping is the caller's choice.
    /// </summary>
    public readonly struct PlotFrame
    {
        public PlotFrame(
            double left, double top, double width, double height,
            double xMin, double xMax, double yMin, double yMax,
            bool logX = false, bool logY = false)
        {
            if (!(width > 0) || double.IsInfinity(width)) throw new ArgumentOutOfRangeException(nameof(width), width, "Width must be positive and finite.");
            if (!(height > 0) || double.IsInfinity(height)) throw new ArgumentOutOfRangeException(nameof(height), height, "Height must be positive and finite.");
            if (double.IsNaN(left) || double.IsInfinity(left)) throw new ArgumentOutOfRangeException(nameof(left), left, "Left must be finite.");
            if (double.IsNaN(top) || double.IsInfinity(top)) throw new ArgumentOutOfRangeException(nameof(top), top, "Top must be finite.");
            // Each finite on its own, but Right or Bottom overflowed to ∞ (1e308 + 1e308) and every mapping with it.
            if (double.IsInfinity(left + width)) throw new ArgumentOutOfRangeException(nameof(width), width, "Left + Width must be finite.");
            if (double.IsInfinity(top + height)) throw new ArgumentOutOfRangeException(nameof(height), height, "Top + Height must be finite.");
            CheckRange(xMin, xMax, logX, nameof(xMin), nameof(xMax));
            CheckRange(yMin, yMax, logY, nameof(yMin), nameof(yMax));
            Left = left;
            Top = top;
            Width = width;
            Height = height;
            XMin = xMin;
            XMax = xMax;
            YMin = yMin;
            YMax = yMax;
            LogX = logX;
            LogY = logY;
        }

        public double Left { get; }
        public double Top { get; }
        public double Width { get; }
        public double Height { get; }
        public double Right => Left + Width;
        public double Bottom => Top + Height;

        public double XMin { get; }
        public double XMax { get; }
        public double YMin { get; }
        public double YMax { get; }
        public bool LogX { get; }
        public bool LogY { get; }

        /// <summary>Data x to pixel x. On a log axis a non-positive value has no position and yields NaN.</summary>
        public double MapX(double x) => Map(x, XMin, XMax, LogX, Left, Width, invert: false);

        /// <summary>Data y to pixel y (larger values are higher, i.e. smaller pixel y). NaN for non-positive values on a log axis.</summary>
        public double MapY(double y) => Map(y, YMin, YMax, LogY, Top, Height, invert: true);

        /// <summary>Pixel x back to data x.</summary>
        public double UnmapX(double px) => Unmap(px, XMin, XMax, LogX, Left, Width, invert: false);

        /// <summary>Pixel y back to data y.</summary>
        public double UnmapY(double py) => Unmap(py, YMin, YMax, LogY, Top, Height, invert: true);

        /// <summary>True if <paramref name="x"/> lies within the x range (inclusive).</summary>
        public bool ContainsX(double x) => x >= Math.Min(XMin, XMax) && x <= Math.Max(XMin, XMax);

        /// <summary>True if <paramref name="y"/> lies within the y range (inclusive).</summary>
        public bool ContainsY(double y) => y >= Math.Min(YMin, YMax) && y <= Math.Max(YMin, YMax);

        /// <summary>The same data ranges in a different pixel rectangle (e.g. a panel of a multi-panel figure).</summary>
        public PlotFrame WithArea(double left, double top, double width, double height)
            => new PlotFrame(left, top, width, height, XMin, XMax, YMin, YMax, LogX, LogY);

        /// <summary>The same pixel rectangle showing different data ranges.</summary>
        public PlotFrame WithRanges(double xMin, double xMax, double yMin, double yMax)
            => new PlotFrame(Left, Top, Width, Height, xMin, xMax, yMin, yMax, LogX, LogY);

        private static double Map(double v, double min, double max, bool log, double origin, double extent, bool invert)
        {
            double t;
            if (log)
            {
                if (!(v > 0)) return double.NaN;
                // Logs of ratios, not differences of logs: Log10 rounded both ends of [1e300, 1e300 + 1 ulp] to one value,
                // so the range read as flat and every value, 1 and 1e-300 too, mapped to the centre.
                t = max == min ? 0.5 : LnRatio(v, min) / LnRatio(max, min);
            }
            else
            {
                t = max == min ? 0.5
                    // A ±1e308 range overflowed; so did v − min for a value far outside a finite range, which mapped to ±∞
                    // rather than outside the area (LinePlot dropped the segment, SvgChart drew a dot).
                    : double.IsInfinity(max - min) || double.IsInfinity(v - min) ? (v / 2 - min / 2) / (max / 2 - min / 2)
                    : (v - min) / (max - min);
            }
            return invert ? origin + extent - t * extent : origin + t * extent;
        }

        private static double Unmap(double p, double min, double max, bool log, double origin, double extent, bool invert)
        {
            double t = invert ? (origin + extent - p) / extent : (p - origin) / extent;
            if (log)
            {
                // As Map: on a range narrower than Log10 resolves, every pixel came back as min.
                // A factor below the normal range lost digits though the product was normal (1e300 down to 1e-30, 1e-20
                // came back 1.1e-5 off), so it is applied in two halves, each normal.
                const double MinNormal = 2.2250738585072014E-308;
                double e = t * LnRatio(max, min), f = Math.Exp(e);
                double r = f >= MinNormal ? min * f : min * Math.Exp(e / 2) * Math.Exp(e - e / 2);
                return r >= MinNormal && !double.IsInfinity(r) ? r : Math.Exp(Math.Log(min) + e);
            }
            return double.IsInfinity(max - min) ? 2 * (min / 2 + t * (max / 2 - min / 2)) : min + t * (max - min);
        }

        // ln(a / b) for positive a and b, accurate to a few ulps of the result. Within a factor of 2, a − b is exact
        // (Sterbenz) and log1p keeps the small result's digits; otherwise the quotient rounds once, and where it overflows
        // or is subnormal the logs differ by over 700, so their own rounding is negligible.
        private static double LnRatio(double a, double b)
        {
            double r = a / b;
            if (r > 0.5 && r < 2) return Log1p((a - b) / b);
            return r >= 2.2250738585072014E-308 && !double.IsInfinity(r) ? Math.Log(r) : Math.Log(a) - Math.Log(b);
        }

        // log(1 + x) for x > −1 (netstandard2.0 has no Math.Log1p): the rounding of 1 + x is divided back out.
        private static double Log1p(double x)
        {
            double u = 1 + x;
            return u == 1 ? x : Math.Log(u) * x / (u - 1);
        }

        // A segment to a point whose pixel position overflows (1e300 on a 1e-10 range maps to ±∞) was dropped as a gap by
        // the renderers. Clipped to the ranges in axis space (log10 on a log axis, the value on a linear one), where the
        // pixel map is affine, its ends map to finite pixels. The clip is exact: every double is an integer multiple of
        // 2^-1074, so the edge parameters and the cut points are rationals of BigIntegers. In doubles it went wrong when the
        // range was tiny against the segment: both ends' distances past the ranges overflowed to ∞ and tied, the clip ran
        // from the far end, and x0 + t·dx cancelled, so an end 1e271 past a 1e-70 range came back as "clipped" (SvgChart
        // then threw on its infinite pixel). Each cut point is rounded to a double and held in the ranges. False if the
        // segment misses the ranges.
        internal bool ClipToRanges(ref double x0, ref double y0, ref double x1, ref double y1)
        {
            double ax = Axis(x0, LogX), ay = Axis(y0, LogY), bx = Axis(x1, LogX), by = Axis(y1, LogY);
            if (double.IsNaN(ax) || double.IsNaN(ay) || double.IsNaN(bx) || double.IsNaN(by)
                || double.IsInfinity(ax) || double.IsInfinity(ay) || double.IsInfinity(bx) || double.IsInfinity(by)) return false;
            double xlo = Axis(Math.Min(XMin, XMax), LogX), xhi = Axis(Math.Max(XMin, XMax), LogX);
            double ylo = Axis(Math.Min(YMin, YMax), LogY), yhi = Axis(Math.Max(YMin, YMax), LogY);
            if ((ax < xlo && bx < xlo) || (ax > xhi && bx > xhi) || (ay < ylo && by < ylo) || (ay > yhi && by > yhi)) return false;
            BigInteger iax = Exact(ax), iay = Exact(ay), idx = Exact(bx) - iax, idy = Exact(by) - iay;
            BigInteger ixlo = Exact(xlo), ixhi = Exact(xhi), iylo = Exact(ylo), iyhi = Exact(yhi);
            // t0 = n0/d0 and t1 = n1/d1, denominators positive.
            BigInteger n0 = BigInteger.Zero, d0 = BigInteger.One, n1 = BigInteger.One, d1 = BigInteger.One;
            int e0 = -1, e1 = -1;
            if (!Edge(-idx, iax - ixlo, 0, ref n0, ref d0, ref n1, ref d1, ref e0, ref e1)
                || !Edge(idx, ixhi - iax, 1, ref n0, ref d0, ref n1, ref d1, ref e0, ref e1)
                || !Edge(-idy, iay - iylo, 2, ref n0, ref d0, ref n1, ref d1, ref e0, ref e1)
                || !Edge(idy, iyhi - iay, 3, ref n0, ref d0, ref n1, ref d1, ref e0, ref e1)) return false;
            double ux0 = e0 < 0 ? ax : Along(iax, idx, n0, d0, xlo, xhi), uy0 = e0 < 0 ? ay : Along(iay, idy, n0, d0, ylo, yhi);
            double ux1 = e1 < 0 ? bx : Along(iax, idx, n1, d1, xlo, xhi), uy1 = e1 < 0 ? by : Along(iay, idy, n1, d1, ylo, yhi);
            // An end cut at an edge lies on it.
            Snap(e0, ref ux0, ref uy0, xlo, xhi, ylo, yhi);
            Snap(e1, ref ux1, ref uy1, xlo, xhi, ylo, yhi);
            // Held in the ranges: on a log axis 10^log10(MaxValue) is ∞, so a segment cut at a MaxValue top became an
            // infinite pixel (SvgChart threw, naming "y").
            x0 = Held(Data(ux0, LogX), XMin, XMax); y0 = Held(Data(uy0, LogY), YMin, YMax);
            x1 = Held(Data(ux1, LogX), XMin, XMax); y1 = Held(Data(uy1, LogY), YMin, YMax);
            return true;
        }

        private static double Held(double v, double a, double b) => Math.Max(Math.Min(a, b), Math.Min(Math.Max(a, b), v));

        private static double Axis(double v, bool log) => log ? (v > 0 ? Math.Log10(v) : double.NaN) : v;

        private static double Data(double u, bool log) => log ? Math.Pow(10, u) : u;

        private static void Snap(int edge, ref double x, ref double y, double xlo, double xhi, double ylo, double yhi)
        {
            if (edge == 0) x = xlo;
            else if (edge == 1) x = xhi;
            else if (edge == 2) y = ylo;
            else if (edge == 3) y = yhi;
        }

        // Liang–Barsky's step for one edge, exactly: t = q/p narrows [t0, t1], or the segment misses.
        private static bool Edge(BigInteger p, BigInteger q, int edge,
            ref BigInteger n0, ref BigInteger d0, ref BigInteger n1, ref BigInteger d1, ref int e0, ref int e1)
        {
            if (p.IsZero) return q.Sign >= 0;
            BigInteger rn = p.Sign < 0 ? -q : q, rd = BigInteger.Abs(p);
            if (p.Sign < 0)
            {
                if (rn * d1 > n1 * rd) return false;
                if (rn * d0 > n0 * rd) { n0 = rn; d0 = rd; e0 = edge; }
            }
            else
            {
                if (rn * d0 < n0 * rd) return false;
                if (rn * d1 < n1 * rd) { n1 = rn; d1 = rd; e1 = edge; }
            }
            return true;
        }

        // a + (n/d)·delta in units of 2^-1074, rounded to a double (within an ulp or so) and held in [lo, hi].
        private static double Along(BigInteger a, BigInteger delta, BigInteger n, BigInteger d, double lo, double hi)
        {
            double v = Ratio(a * d + n * delta, d << 1074);
            return v < lo ? lo : v > hi ? hi : v;
        }

        // The double of v (finite), times 2^1074: an integer.
        private static BigInteger Exact(double v)
        {
            long bits = BitConverter.DoubleToInt64Bits(v);
            int e = (int)((bits >> 52) & 0x7FF);
            long m = bits & 0xFFFFFFFFFFFFFL;
            if (e == 0) e = 1; else m |= 1L << 52;
            BigInteger r = new BigInteger(m) << (e - 1);
            return bits < 0 ? -r : r;
        }

        // num/den (den positive) as a double: a quotient of 56 to 72 bits, converted once and scaled by a power of two.
        private static double Ratio(BigInteger num, BigInteger den)
        {
            if (num.IsZero) return 0;
            bool negative = num.Sign < 0;
            if (negative) num = -num;
            int shift = 64 - 8 * (num.ToByteArray().Length - den.ToByteArray().Length);
            BigInteger q = shift >= 0 ? (num << shift) / den : num / (den << -shift);
            double v = (double)q;
            int e = -shift;
            while (e > 1000) { v *= 1.0715086071862673e301; e -= 1000; }    // 2^1000
            while (e < -1000) { v *= 9.3326361850321888e-302; e += 1000; }  // 2^-1000
            v *= Math.Pow(2, e);
            return negative ? -v : v;
        }

        // Names the limit at fault: a NaN or infinite max, or a max ≤ 0 on a log axis, was reported as the min.
        private static void CheckRange(double min, double max, bool log, string minName, string maxName)
        {
            if (double.IsNaN(min) || double.IsInfinity(min))
                throw new ArgumentOutOfRangeException(minName, "Data range must be finite.");
            if (double.IsNaN(max) || double.IsInfinity(max))
                throw new ArgumentOutOfRangeException(maxName, "Data range must be finite.");
            if (log && !(min > 0))
                throw new ArgumentOutOfRangeException(minName, "A logarithmic range must be strictly positive.");
            if (log && !(max > 0))
                throw new ArgumentOutOfRangeException(maxName, "A logarithmic range must be strictly positive.");
        }
    }
}
