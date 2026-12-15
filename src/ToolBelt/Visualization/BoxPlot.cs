// ToolBelt drop-in — also copy Visualization/ImageBuffer.cs (for Rgba).
using System;
using System.Collections.Generic;
using System.Numerics;

namespace ToolBelt.Visualization
{
    /// <summary>The five-number summary plus Tukey whiskers and outliers for one dataset.</summary>
    public sealed class BoxStats
    {
        internal BoxStats(double min, double q1, double median, double q3, double max,
            double lowerWhisker, double upperWhisker, double[] outliers)
        {
            Min = min; Q1 = q1; Median = median; Q3 = q3; Max = max;
            LowerWhisker = lowerWhisker; UpperWhisker = upperWhisker; Outliers = outliers;
        }

        /// <summary>The minimum value.</summary>
        public double Min { get; }
        /// <summary>First quartile (25th percentile).</summary>
        public double Q1 { get; }
        /// <summary>The median (50th percentile).</summary>
        public double Median { get; }
        /// <summary>Third quartile (75th percentile).</summary>
        public double Q3 { get; }
        /// <summary>The maximum value.</summary>
        public double Max { get; }
        /// <summary>Lowest value still within the lower Tukey fence, but never above <see cref="Q1"/>.</summary>
        public double LowerWhisker { get; }
        /// <summary>Highest value still within the upper Tukey fence, but never below <see cref="Q3"/>.</summary>
        public double UpperWhisker { get; }
        /// <summary>Values beyond the fences.</summary>
        public double[] Outliers { get; }

        /// <summary>Interquartile range, <c>Q3 − Q1</c>.</summary>
        public double Iqr => Q3 - Q1;
    }

    /// <summary>Options for <see cref="BoxPlot.Render"/>.</summary>
    public sealed class BoxPlotOptions
    {
        /// <summary>Canvas background.</summary>
        public Rgba Background { get; set; } = Rgba.White;
        /// <summary>Box outline and whisker color.</summary>
        public Rgba BoxColor { get; set; } = new Rgba(70, 130, 180);
        /// <summary>Median line color.</summary>
        public Rgba MedianColor { get; set; } = new Rgba(220, 50, 47);
        /// <summary>Outlier marker color.</summary>
        public Rgba OutlierColor { get; set; } = new Rgba(120, 120, 120);
        /// <summary>Frame color.</summary>
        public Rgba FrameColor { get; set; } = Rgba.Black;
        /// <summary>Pixels of margin.</summary>
        public int Margin { get; set; } = 12;
        /// <summary>Whether to draw the plot frame.</summary>
        public bool DrawFrame { get; set; } = true;
        /// <summary>Explicit value-axis minimum (else derived from the data).</summary>
        public double? Min { get; set; }
        /// <summary>Explicit value-axis maximum (else derived from the data).</summary>
        public double? Max { get; set; }
        /// <summary>Whisker reach as a multiple of the IQR (Tukey's 1.5 by default).</summary>
        public double WhiskerReach { get; set; } = 1.5;
    }

    /// <summary>
    /// Computes box-and-whisker statistics and renders one or more datasets side by side. Quartiles use
    /// linear interpolation between ranks (the R-7 / Excel convention); whiskers extend to the most extreme
    /// values still inside Q1−k·IQR … Q3+k·IQR, and anything past that is drawn as an outlier point.
    /// </summary>
    public static class BoxPlot
    {
        /// <summary>Computes the box statistics for one dataset. NaN values are ignored.</summary>
        public static BoxStats Compute(IReadOnlyList<double> data, double whiskerReach = 1.5)
        {
            if (data is null) throw new ArgumentNullException(nameof(data));
            if (data.Count == 0) throw new ArgumentException("Dataset must be non-empty.", nameof(data));
            if (!(whiskerReach >= 0)) throw new ArgumentOutOfRangeException(nameof(whiskerReach), whiskerReach, "Whisker reach must be non-negative.");

            // NaN has no rank: Array.Sort put it first, so it became the minimum and shifted every quartile.
            var kept = new List<double>(data.Count);
            for (int i = 0; i < data.Count; i++) if (!double.IsNaN(data[i])) kept.Add(data[i]);
            if (kept.Count == 0) throw new ArgumentException("Dataset has no non-NaN values.", nameof(data));
            var sorted = kept.ToArray();
            Array.Sort(sorted);

            double q1 = Quartile(sorted, 25), median = Quartile(sorted, 50), q3 = Quartile(sorted, 75);
            double reach = Reach(whiskerReach, q1, q3);
            double lowerFence = q1 - reach, upperFence = q3 + reach;

            // Near a fence (or past an overflowed one) a value is compared with the exact fence, from the exact quartiles:
            // rounded, a value on its fence could fall outside it ({0.1, 0.7} at k = 0.5 made 0.1 an outlier and kept
            // 0.7), and a fence that overflowed kept +∞ inside it ({0, 0, 1e308 ×3, ∞}, whose fence is about 2.1e308).
            bool exact = !double.IsInfinity(whiskerReach) & ExactQuartile(sorted, 25, out BigInteger q1x) & ExactQuartile(sorted, 75, out BigInteger q3x);
            BigInteger lowX = 0, highX = 0;
            if (exact)
            {
                BigInteger k = Exact(whiskerReach), iqr = q3x - q1x;
                lowX = q1x * Unit - k * iqr;
                highX = q3x * Unit + k * iqr;
            }
            double margin = 1e-9 * (Math.Abs(q1) + Math.Abs(q3)) * (1 + whiskerReach) + 1e-300;

            double lowerWhisker = double.PositiveInfinity, upperWhisker = double.NegativeInfinity;
            var outliers = new List<double>();
            // Sorted, equal values are neighbours and share a verdict: with IQR 0 every value lies near a fence, and
            // 2M equal values took the exact path one by one (6.9 s, eleven times as long as random data).
            bool lastOutlier = false;
            for (int i = 0; i < sorted.Length; i++)
            {
                double v = sorted[i];
                bool outlier;
                if (i > 0 && v == sorted[i - 1]) outlier = lastOutlier;
                else if (exact && double.IsInfinity(v)) outlier = true;          // the exact fences are finite
                // An overflowed k·IQR is compared exactly too: its fences are ±∞ where the exact ones can be finite (IQR
                // 1.2e308 at k = 1.5 kept 1.78e308, past the exact 1.70e308, inside). A finite reach can overflow only a
                // fence whose exact value is past double.MaxValue, which no finite value crosses.
                else if (exact && !(Math.Abs(v - lowerFence) > margin && Math.Abs(v - upperFence) > margin && !double.IsInfinity(reach)))
                {
                    BigInteger vx = Exact(v) * Unit * 4;
                    outlier = vx < lowX || vx > highX;
                }
                else outlier = v < lowerFence || v > upperFence;
                lastOutlier = outlier;
                if (outlier) outliers.Add(v);
                else
                {
                    if (v < lowerWhisker) lowerWhisker = v;
                    if (v > upperWhisker) upperWhisker = v;
                }
            }
            // As matplotlib does, a whisker never ends inside the box: with no value between the box and the
            // fence (or every value an outlier) it stops at the quartile.
            lowerWhisker = Math.Min(lowerWhisker, q1);
            upperWhisker = Math.Max(upperWhisker, q3);

            return new BoxStats(sorted[0], q1, median, q3, sorted[sorted.Length - 1],
                lowerWhisker, upperWhisker, outliers.ToArray());
        }

        private static readonly BigInteger Unit = BigInteger.Pow(2, 1074);

        // x·2^1074, an integer for every finite double.
        private static BigInteger Exact(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int be = (int)((bits >> 52) & 0x7FF);
            long m = bits & 0xFFFFFFFFFFFFFL;
            if (be == 0) be = 1; else m |= 1L << 52;
            BigInteger r = (BigInteger)m << (be - 1);
            return bits < 0 ? -r : r;
        }

        // The R-7 percentile times 4·2^1074, exactly (its fraction is a whole number of quarters at p = 25 and 75); false
        // when an endpoint is infinite.
        private static bool ExactQuartile(double[] sorted, double p, out BigInteger q)
        {
            q = 0;
            double rank = p / 100.0 * (sorted.Length - 1);
            int lo = (int)Math.Floor(rank), hi = (int)Math.Ceiling(rank);
            double a = sorted[lo], b = sorted[hi];
            if (double.IsInfinity(a) || double.IsInfinity(b)) return false;
            int quarters = (int)((rank - lo) * 4);
            BigInteger ax = Exact(a);
            q = 4 * ax + quarters * (Exact(b) - ax);
            return true;
        }

        // The R-7 quartile rounded once from its exact value: a + f·(b − a) rounds the difference and the product, so where
        // they cancel it was far off (the median of {−6.97e307, −4.47e307, 4.73e307, 4.73e307} by about 40 ulps).
        private static double Quartile(double[] sorted, double p)
        {
            double v = Percentile(sorted, p);
            if (sorted.Length == 1 || !ExactQuartile(sorted, p, out BigInteger q)) return v;
            return v == 0 && q.IsZero ? v : ToDouble(q);   // keeps a −0 that both ends share
        }

        // n / (4·2^1074), rounded to nearest, ties to even (finite: a quartile lies between two finite values).
        private static double ToDouble(BigInteger n)
        {
            if (n.IsZero) return 0;
            bool negative = n.Sign < 0;
            BigInteger a = BigInteger.Abs(n);
            int length = a.ToByteArray().Length * 8;           // an upper bound, brought down to the bit length
            while (length > 0 && (BigInteger.One << (length - 1)) > a) length--;
            int shift = Math.Max(length - 53, 2);          // 2^-1074, the least step, is 4 units
            BigInteger m = a >> shift, rest = a - (m << shift), half = BigInteger.One << (shift - 1);
            if (rest > half || (rest == half && !m.IsEven)) m++;
            int e = shift - 1076;
            double scale = e >= -1022 ? BitConverter.Int64BitsToDouble((long)(e + 1023) << 52) : BitConverter.Int64BitsToDouble(1L << (e + 1074));
            double r = (double)(long)m * scale;
            return negative ? -r : r;
        }

        // k·IQR. An IQR past double.MaxValue made the fences NaN at k = 0 (0·∞) and infinite at a tiny k, so nothing was
        // an outlier: it is taken from the halved quartiles, and k = 0 (or an empty box) reaches nowhere.
        private static double Reach(double k, double q1, double q3)
        {
            if (k == 0 || q1 == q3) return 0;
            double iqr = q3 - q1;
            return double.IsInfinity(iqr) ? k * (q3 * 0.5 - q1 * 0.5) * 2 : k * iqr;
        }

        /// <summary>Renders side-by-side box plots for the given datasets.</summary>
        public static ImageBuffer Render(int width, int height, IReadOnlyList<IReadOnlyList<double>> datasets, BoxPlotOptions? options = null)
        {
            if (datasets is null) throw new ArgumentNullException(nameof(datasets));
            if (datasets.Count == 0) throw new ArgumentException("Provide at least one dataset.", nameof(datasets));
            options ??= new BoxPlotOptions();

            // NaN or ∞ limits, or Min ≥ Max, drew every box on the centre row as if it were in range.
            if (options.Min is double mn && (double.IsNaN(mn) || double.IsInfinity(mn)) || options.Max is double mx && (double.IsNaN(mx) || double.IsInfinity(mx)))
                throw new ArgumentOutOfRangeException(nameof(options), "Min and Max must be finite.");
            if (options.Min >= options.Max) throw new ArgumentOutOfRangeException(nameof(options), "Min must be below Max.");
            // Checked here so the errors name Render's own arguments (they named Compute's "whiskerReach" and "data").
            if (!(options.WhiskerReach >= 0)) throw new ArgumentOutOfRangeException(nameof(options), options.WhiskerReach, "WhiskerReach must be non-negative.");
            var stats = new BoxStats[datasets.Count];
            for (int i = 0; i < datasets.Count; i++)
            {
                try { stats[i] = Compute(datasets[i], options.WhiskerReach); }
                catch (ArgumentException e) when (e.ParamName == "data")
                {
                    throw new ArgumentException($"Dataset {i} is null, empty or all NaN.", nameof(datasets), e);
                }
            }

            var image = new ImageBuffer(width, height, options.Background);
            int m = options.Margin;
            // A negative margin put the plot area outside the image (SetPixel threw "x", or int.MinValue overflowed).
            if (m < 0) throw new ArgumentOutOfRangeException(nameof(options), m, "Margin must not be negative.");
            int left = m, right = width - 1 - m, top = m, bottom = height - 1 - m;
            if (right <= left || bottom <= top) throw new ArgumentException("Image is too small for the margin.", nameof(options));
            if (options.DrawFrame)
                image.DrawRectangle(left, top, right - left + 1, bottom - top + 1, options.FrameColor);

            double minV = options.Min ?? double.PositiveInfinity, maxV = options.Max ?? double.NegativeInfinity;
            if (options.Min is null || options.Max is null)
            {
                foreach (var s in stats)
                    foreach (double v in new[] { s.Min, s.LowerWhisker, s.Q1, s.Q3, s.UpperWhisker, s.Max })
                    {
                        if (double.IsInfinity(v)) continue; // an ∞ outlier cannot set the axis
                        if (options.Min is null && v < minV) minV = v;
                        if (options.Max is null && v > maxV) maxV = v;
                    }
            }
            // With no finite value to set the axis (every value infinite) it is [0, 1], as LinePlot's is: from +∞ to −∞ every
            // position was NaN and nothing was drawn.
            if (options.Min is null && options.Max is null && !(minV <= maxV)) { minV = 0; maxV = 1; }
            OpenPastLimit(ref minV, ref maxV, options.Min.HasValue, options.Max.HasValue);
            double range = maxV - minV;
            int plotHeight = bottom - top;
            // Halved when the span overflows (data near ±double.MaxValue): ∞ put every box on the bottom row.
            bool halve = double.IsInfinity(range);
            // Doubles, clipped when drawn: a value outside an explicit Min/Max overflowed the int cast.
            // Halved when v − minV overflows too: an upper whisker far above an explicit Max mapped to ∞ and was not drawn.
            // Held to a million plot heights from the bottom: the product overflowed (a Q3 of 4.5e307 or +∞ on a 0..10 axis
            // mapped to −∞), and the box sides and whisker toward it were dropped instead of clipped at the edge.
            double MapY(double v)
            {
                bool halved = halve || double.IsInfinity(v - minV);
                // In floating point, rounded half away from zero where it is drawn: in ints a 12..87 plot's centre 49.5
                // was truncated to row 49, a pixel above where LinePlot and ErrorBarChart put a flat value.
                if (!halved && !(range > 0)) return (top + bottom) / 2.0;
                double t = halved ? (0.5 * v - 0.5 * minV) / (0.5 * maxV - 0.5 * minV) : (v - minV) / range;
                return bottom - Math.Max(-1e6, Math.Min(1e6, t)) * plotHeight;
            }

            int plotWidth = right - left;
            double slot = (double)plotWidth / datasets.Count;
            int halfBox = Math.Max(2, (int)(slot * 0.3));

            void Line(double x0, double y0, double x1, double y1, Rgba c)
                => image.DrawLineClipped(x0, y0, x1, y1, c, left, top, right, bottom);

            for (int i = 0; i < stats.Length; i++)
            {
                var s = stats[i];
                // Halves away from zero, as the rows are: to even, a 73-px plot's centre 36.5 went to 36, a column left of
                // LinePlot's centre. In integers, the exact (2i + 1)·plotWidth / 2n: as a double, 3.5 · (61 / 7) came to a
                // hair under 30.5 and rounded down.
                int cx = left + (int)(((2L * i + 1) * plotWidth + datasets.Count) / (2L * datasets.Count));
                double q1y = MapY(s.Q1), q3y = MapY(s.Q3), medY = MapY(s.Median);
                double loY = MapY(s.LowerWhisker), hiY = MapY(s.UpperWhisker);

                // Box (Q1..Q3).
                Line(cx - halfBox, q1y, cx + halfBox, q1y, options.BoxColor);
                Line(cx - halfBox, q3y, cx + halfBox, q3y, options.BoxColor);
                Line(cx - halfBox, q1y, cx - halfBox, q3y, options.BoxColor);
                Line(cx + halfBox, q1y, cx + halfBox, q3y, options.BoxColor);
                // Median line.
                Line(cx - halfBox, medY, cx + halfBox, medY, options.MedianColor);
                // Whiskers + caps.
                Line(cx, q3y, cx, hiY, options.BoxColor);
                Line(cx, q1y, cx, loY, options.BoxColor);
                Line(cx - halfBox / 2, hiY, cx + halfBox / 2, hiY, options.BoxColor);
                Line(cx - halfBox / 2, loY, cx + halfBox / 2, loY, options.BoxColor);
                // Outliers.
                foreach (double o in s.Outliers)
                {
                    double oy = MapY(o);
                    if (oy >= top && oy <= bottom)
                    {
                        // Cut to the plot area: an outlier on the edge painted a pixel into the margin.
                        int x0 = Math.Max(left, cx - 1), x1 = Math.Min(right, cx + 1);
                        // Half rows away from zero, as the box, median and caps (DrawLineClipped) are drawn: to even, an
                        // outlier at 2.5 sat on row 2 and a cap at 2.5 on row 3.
                        int oyRow = (int)Math.Round(oy, MidpointRounding.AwayFromZero);
                        int y0 = Math.Max(top, oyRow - 1), y1 = Math.Min(bottom, oyRow + 1);
                        if (x0 <= x1 && y0 <= y1) image.DrawRectangle(x0, y0, x1 - x0 + 1, y1 - y0 + 1, options.OutlierColor, filled: true);
                    }
                }
            }
            return image;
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

        // R-7 / Excel linear-interpolation percentile on already-sorted data.
        private static double Percentile(double[] sorted, double p)
        {
            if (sorted.Length == 1) return sorted[0];
            double rank = p / 100.0 * (sorted.Length - 1);
            int lo = (int)Math.Floor(rank);
            int hi = (int)Math.Ceiling(rank);
            double a = sorted[lo], b = sorted[hi], f = rank - lo;
            // Weighted, not a + f·(b − a): the difference was ∞ − ∞ = NaN between infinities and overflowed for ±1e308.
            if (lo == hi || a == b) return a;
            if (double.IsInfinity(a) && double.IsInfinity(b)) return f < 0.5 ? a : b; // −∞ to +∞ (was NaN), as Percentile
            // a + f·(b − a) where the difference is finite: the weighted form left the hull (7 and 7+ulp gave less
            // than 7) and lost precision. Clamped, as rounding can still step just past b.
            double d = b - a;
            double v = double.IsInfinity(d) ? (1 - f) * a + f * b : a + f * d;
            return Math.Max(a, Math.Min(b, v));
        }
    }
}
