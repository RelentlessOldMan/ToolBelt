// ToolBelt drop-in — also copy Visualization/ImageBuffer.cs, PlotFrame.cs, AxisTicks.cs, SvgUtils.cs and Palettes.cs.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;

namespace ToolBelt.Visualization
{
    /// <summary>Options for <see cref="ScatterMatrix.RenderSvg"/>.</summary>
    public sealed class ScatterMatrixOptions
    {
        /// <summary>Size of each panel in pixels.</summary>
        public double CellSize { get; set; } = 150;

        public double Gap { get; set; } = 8;
        public double PointRadius { get; set; } = 1.8;
        public double PointOpacity { get; set; } = 0.6;

        /// <summary>Histogram bins on the diagonal.</summary>
        public int Bins { get; set; } = 20;

        /// <summary>Optional group per row (colours points and stacks nothing — histograms stay overall).</summary>
        public IReadOnlyList<string>? Groups { get; set; }

        public IReadOnlyList<Rgba> Palette { get; set; } = Palettes.OkabeItoNoBlack;

        /// <summary>Show Pearson r in the corner of every off-diagonal panel.</summary>
        public bool ShowCorrelation { get; set; } = true;

        public string? Title { get; set; }
    }

    /// <summary>
    /// A scatter-plot matrix ("pairs plot"): for k variables, a k×k grid where panel (row i, column j) plots variable j
    /// against variable i and the diagonal shows each variable's histogram — the first look at any multi-channel
    /// dataset, revealing correlations, clusters and outliers at once. Each column shares its x range and each row its y
    /// range (padded 5% so nothing sits on a panel edge), ticks are drawn only on the outer edges, points can be coloured by group (with a legend), and the
    /// Pearson correlation is printed in each panel. Rows with a non-finite value in a pair are skipped for that pair.
    /// </summary>
    public static class ScatterMatrix
    {
        public static string RenderSvg(IReadOnlyList<string> names, IReadOnlyList<IReadOnlyList<double>> columns, ScatterMatrixOptions? options = null)
        {
            if (names is null) throw new ArgumentNullException(nameof(names));
            if (columns is null) throw new ArgumentNullException(nameof(columns));
            int k = names.Count;
            if (k < 1 || columns.Count != k) throw new ArgumentException("Need one column per name (at least one).", nameof(columns));
            // A null name failed inside SvgUtils, naming "text".
            if (names.Any(nm => nm is null)) throw new ArgumentException("Names must not be null.", nameof(names));
            if (columns.Any(c => c is null)) throw new ArgumentException("Columns must not be null.", nameof(columns));
            int n = columns[0].Count;
            if (columns.Any(c => c.Count != n)) throw new ArgumentException("All columns must have the same length.", nameof(columns));
            var o = options ?? new ScatterMatrixOptions();
            if (o.Groups != null && o.Groups.Count != n) throw new ArgumentException("Groups must have one entry per row.", nameof(options));
            if (o.Groups != null && o.Groups.Any(g => g is null)) // threw from inside a dictionary as "key"
                throw new ArgumentException("Groups must not contain null labels.", nameof(options));
            // Checked here so a bad value names the option (they failed inside SvgUtils as "value" or "width"); Bins is
            // capped as each diagonal panel allocates them (int.MaxValue ran out of memory).
            if (o.Bins < 1 || o.Bins > 100_000) throw new ArgumentOutOfRangeException(nameof(options), "Bins must be in [1, 100000].");
            if (!(o.CellSize > 0) || o.CellSize > 1e6) throw new ArgumentOutOfRangeException(nameof(options), "CellSize must be in (0, 1e6].");
            if (!(o.Gap >= 0) || o.Gap > 1e6) throw new ArgumentOutOfRangeException(nameof(options), "Gap must be in [0, 1e6].");
            if (!(o.PointRadius >= 0) || o.PointRadius > 1e6) throw new ArgumentOutOfRangeException(nameof(options), "PointRadius must be in [0, 1e6].");
            if (!(o.PointOpacity >= 0 && o.PointOpacity <= 1)) throw new ArgumentOutOfRangeException(nameof(options), "PointOpacity must be in [0, 1].");
            // A null or empty palette failed inside Palettes.Cycle, naming "palette".
            if (o.Palette is null || o.Palette.Count == 0) throw new ArgumentException("Palette must have at least one colour.", nameof(options));

            var ticks = new TickSet[k];
            for (int v = 0; v < k; v++)
            {
                var finite = columns[v].Where(IsFinite).ToArray();
                double lo = finite.Length > 0 ? finite.Min() : 0, hi = finite.Length > 0 ? finite.Max() : 1;
                if (hi <= lo) { lo -= 0.5; hi += 0.5; }
                // Pad 5% and label only ticks strictly inside: "nice" outer ticks sit on the panel edges, where adjacent
                // panels' labels collide and points are half-clipped by the frame.
                // Halved only when (hi − lo) overflows (finite columns spanning ±1e308), and clamped. Halving always made
                // a subnormal pad 0, so points sat on the panel edges; it is at least the smallest step.
                double span = hi - lo;
                double pad = Math.Max(double.IsInfinity(span) ? 0.05 * hi - 0.05 * lo : 0.05 * span, double.Epsilon);
                ticks[v] = AxisTicks.Linear(Math.Max(-double.MaxValue, lo - pad), Math.Min(double.MaxValue, hi + pad), maxTicks: 6, loose: false);
            }
            var groupNames = o.Groups?.Distinct().ToArray() ?? Array.Empty<string>();
            var groupIndex = groupNames.Select((g, i) => (g, i)).ToDictionary(t => t.g, t => t.i);

            // The legend's width and height follow its entries: a fixed 120 px column and a canvas sized for the panels
            // alone cut off long group names and every entry below the last panel.
            double legendText = groupNames.Length > 0 ? groupNames.Max(g => SvgUtils.EstimateTextWidth(g, 10)) : 0;
            double left = 56, top = o.Title != null ? 34 : 12, bottom = 40, legendWidth = groupNames.Length > 0 ? Math.Max(120, 36 + legendText) : 12;
            double size = o.CellSize, gap = o.Gap;
            double width = left + k * size + (k - 1) * gap + legendWidth, height = top + k * size + (k - 1) * gap + bottom;
            height = Math.Max(height, top + 8 + groupNames.Length * 16 + 4);
            var sb = new StringBuilder();
            sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"").Append(SvgUtils.Number(width)).Append("\" height=\"").Append(SvgUtils.Number(height))
              .Append("\" viewBox=\"0 0 ").Append(SvgUtils.Number(width)).Append(' ').Append(SvgUtils.Number(height))
              .Append("\" font-family=\"Helvetica, Arial, sans-serif\" font-size=\"10\">\n<rect width=\"100%\" height=\"100%\" fill=\"#ffffff\"/>\n");
            if (o.Title != null)
            {
                // Fitted to the canvas around its centre: a long title ran off both sides.
                double cx = left + (k * size + (k - 1) * gap) / 2;
                sb.Append("<text x=\"").Append(SvgUtils.Number(cx)).Append("\" y=\"20\" text-anchor=\"middle\" font-size=\"14\" font-weight=\"bold\"")
                  .Append(SvgUtils.FitWidth(o.Title, 14, 2 * Math.Min(cx, width - cx) - 8, bold: true)).Append('>')
                  .Append(SvgUtils.EscapeText(o.Title)).Append("</text>\n");
            }

            for (int row = 0; row < k; row++)
            {
                for (int col = 0; col < k; col++)
                {
                    double x0 = left + col * (size + gap), y0 = top + row * (size + gap);
                    var xt = ticks[col];
                    sb.Append("<g>\n<rect x=\"").Append(SvgUtils.Number(x0)).Append("\" y=\"").Append(SvgUtils.Number(y0)).Append("\" width=\"")
                      .Append(SvgUtils.Number(size)).Append("\" height=\"").Append(SvgUtils.Number(size)).Append("\" fill=\"#fafafa\" stroke=\"#999\" stroke-width=\"0.75\"/>\n");
                    if (row == col)
                    {
                        AppendHistogram(sb, columns[col], xt, x0, y0, size, o.Bins);
                        sb.Append("<text x=\"").Append(SvgUtils.Number(x0 + 5)).Append("\" y=\"").Append(SvgUtils.Number(y0 + 13))
                          .Append("\" font-weight=\"bold\" font-size=\"11\"").Append(SvgUtils.FitWidth(names[col], 11, Math.Max(1, size - 10), bold: true)) // a long name ran into the next cells; FitWidth reads a room of 0 or less as no limit
                          .Append('>').Append(SvgUtils.EscapeText(names[col])).Append("</text>\n");
                    }
                    else
                    {
                        var yt = ticks[row];
                        var frame = new PlotFrame(x0, y0, size, size, xt.Min, xt.Max, yt.Min, yt.Max);
                        for (int i = 0; i < n; i++)
                        {
                            double xv = columns[col][i], yv = columns[row][i];
                            if (!IsFinite(xv) || !IsFinite(yv)) continue;
                            Rgba c = o.Groups != null ? Palettes.Cycle(o.Palette, groupIndex[o.Groups[i]]) : Palettes.Cycle(o.Palette, 0);
                            sb.Append("<circle cx=\"").Append(SvgUtils.Number(frame.MapX(xv))).Append("\" cy=\"").Append(SvgUtils.Number(frame.MapY(yv)))
                              .Append("\" r=\"").Append(SvgUtils.Number(o.PointRadius)).Append("\" fill=\"").Append(SvgUtils.Color(c))
                              .Append("\" fill-opacity=\"").Append(SvgUtils.Number(o.PointOpacity)).Append("\"/>\n");
                        }
                        if (o.ShowCorrelation && Pearson(columns[col], columns[row]) is double r0)
                        {
                            // Rounded first, then zero unsigned: r = −0.001 printed "−0.00". Half away from zero, as the
                            // format rounds: an exact r = −0.125 read "−0.12".
                            double r = LabelR(columns[col], columns[row], r0);
                            sb.Append("<text x=\"").Append(SvgUtils.Number(x0 + size - 4)).Append("\" y=\"").Append(SvgUtils.Number(y0 + 12))
                              .Append("\" text-anchor=\"end\" fill=\"#555\" stroke=\"#fafafa\" stroke-width=\"3\" paint-order=\"stroke\">r = ").Append(r.ToString("0.00", CultureInfo.InvariantCulture)).Append("</text>\n");
                        }
                    }
                    sb.Append("</g>\n");

                    // Outer-edge ticks: bottom row gets x ticks, left column gets y ticks (diagonal panels use their x scale).
                    if (row == k - 1)
                        for (int t = 0; t < xt.Count; t++)
                        {
                            double fx = Fraction(xt.Values[t], xt.Min, xt.Max);
                            if (OnEdge(fx)) continue;
                            double px = x0 + fx * size;
                            sb.Append("<line x1=\"").Append(SvgUtils.Number(px)).Append("\" y1=\"").Append(SvgUtils.Number(y0 + size)).Append("\" x2=\"").Append(SvgUtils.Number(px))
                              .Append("\" y2=\"").Append(SvgUtils.Number(y0 + size + 4)).Append("\" stroke=\"#444\"/>\n<text x=\"").Append(SvgUtils.Number(px)).Append("\" y=\"")
                              .Append(SvgUtils.Number(y0 + size + 15)).Append("\" text-anchor=\"middle\">").Append(SvgUtils.EscapeText(xt.Labels[t])).Append("</text>\n");
                        }
                    if (col == 0 && row != 0)
                    {
                        var yt = ticks[row];
                        for (int t = 0; t < yt.Count; t++)
                        {
                            double fy = Fraction(yt.Values[t], yt.Min, yt.Max);
                            if (OnEdge(fy)) continue;
                            double py = y0 + size - fy * size;
                            sb.Append("<line x1=\"").Append(SvgUtils.Number(x0 - 4)).Append("\" y1=\"").Append(SvgUtils.Number(py)).Append("\" x2=\"").Append(SvgUtils.Number(x0))
                              .Append("\" y2=\"").Append(SvgUtils.Number(py)).Append("\" stroke=\"#444\"/>\n<text x=\"").Append(SvgUtils.Number(x0 - 6)).Append("\" y=\"")
                              .Append(SvgUtils.Number(py + 3.5)).Append("\" text-anchor=\"end\">").Append(SvgUtils.EscapeText(yt.Labels[t])).Append("</text>\n");
                        }
                    }
                }
                // The column's name, squeezed to its column and the canvas: a long one ran over its neighbours and off the left edge.
                double cx = left + row * (size + gap) + size / 2;
                double room = Math.Max(1, Math.Min(size + gap - 4, 2 * Math.Min(cx, width - cx) - 8));
                sb.Append("<text x=\"").Append(SvgUtils.Number(cx)).Append("\" y=\"").Append(SvgUtils.Number(height - 6))
                  .Append("\" text-anchor=\"middle\" font-size=\"11\"").Append(SvgUtils.FitWidth(names[row], 11, room))
                  .Append('>').Append(SvgUtils.EscapeText(names[row])).Append("</text>\n");
            }

            if (groupNames.Length > 0)
            {
                double lx = left + k * size + (k - 1) * gap + 14, ly = top + 8;
                for (int g = 0; g < groupNames.Length; g++)
                    sb.Append("<circle cx=\"").Append(SvgUtils.Number(lx + 5)).Append("\" cy=\"").Append(SvgUtils.Number(ly + g * 16)).Append("\" r=\"4\" fill=\"")
                      .Append(SvgUtils.Color(Palettes.Cycle(o.Palette, g))).Append("\"/>\n<text x=\"").Append(SvgUtils.Number(lx + 14)).Append("\" y=\"")
                      .Append(SvgUtils.Number(ly + g * 16 + 3.5)).Append("\">").Append(SvgUtils.EscapeText(groupNames[g])).Append("</text>\n");
            }
            sb.Append("</svg>\n");
            return sb.ToString();
        }

        // (v − lo) / (hi − lo), halved only when the span overflows: halving always rounded subnormals (0.5·3ε is 2ε),
        // which put values in the wrong histogram bin.
        private static double Fraction(double v, double lo, double hi)
            => double.IsInfinity(hi - lo) ? (0.5 * v - 0.5 * lo) / (0.5 * hi - 0.5 * lo) : (v - lo) / (hi - lo);

        // floor((v − lo)·bins / (hi − lo)), the bin a value belongs to. The quotient in doubles rounded up onto an edge (a
        // fraction times 18 came to exactly 4 for −3012.777777777778, just under edge 4 of [−5247, 4807]), counting the value
        // a bin high; within 1e-6 of an edge the bin is settled exactly on the values' binary expansions.
        private static int Bin(double v, double lo, double hi, int bins)
        {
            double t = Fraction(v, lo, hi) * bins;
            double k = Math.Round(t);
            if (!(Math.Abs(t - k) <= 1e-6) || k <= 0 || k >= bins) return (int)Math.Floor(t);
            var (mv, ev) = Dyadic(v);
            var (ml, el) = Dyadic(lo);
            var (mh, eh) = Dyadic(hi);
            int e = Math.Min(ev, Math.Min(el, eh));
            BigInteger V = mv << (ev - e), L = ml << (el - e), H = mh << (eh - e);
            // v is in bin k or above exactly when (v − lo)·bins ≥ k·(hi − lo).
            return (V - L) * bins >= (H - L) * (BigInteger)k ? (int)k : (int)k - 1;
        }

        // x = m·2^e exactly, for a finite x.
        private static (BigInteger M, int E) Dyadic(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int biased = (int)((bits >> 52) & 0x7FF);
            long mantissa = (bits & 0xFFFFFFFFFFFFFL) | (biased == 0 ? 0 : 1L << 52);
            var m = new BigInteger(mantissa);
            return (bits < 0 ? -m : m, Math.Max(1, biased) - 1075);
        }

        private static void AppendHistogram(StringBuilder sb, IReadOnlyList<double> values, TickSet xt, double x0, double y0, double size, int bins)
        {
            var counts = new int[bins];
            double lo = xt.Min, hi = xt.Max;
            foreach (double v in values)
            {
                if (!IsFinite(v)) continue;
                counts[Math.Max(0, Math.Min(bins - 1, Bin(v, lo, hi, bins)))]++;
            }
            int max = Math.Max(1, counts.Max());
            // size − 18 went negative for a cell under 18 px and wrote negative heights (invalid SVG).
            double bw = size / bins, usable = Math.Max(0.5 * size, size - 18);
            for (int b = 0; b < bins; b++)
            {
                if (counts[b] == 0) continue;
                double h = usable * counts[b] / max;
                sb.Append("<rect x=\"").Append(SvgUtils.Number(x0 + b * bw + 0.5)).Append("\" y=\"").Append(SvgUtils.Number(y0 + size - h)).Append("\" width=\"")
                  .Append(SvgUtils.Number(Math.Max(0.5, bw - 1))).Append("\" height=\"").Append(SvgUtils.Number(h)).Append("\" fill=\"#7f9fbf\"/>\n");
            }
        }

        // A tick on a panel edge collides with the neighbouring panel's edge label (the padded range often ends on a nice
        // number), so only ticks strictly inside are drawn.
        private static bool OnEdge(double fraction) => !(fraction > 1e-9 && fraction < 1 - 1e-9);

        /// <summary>Pearson correlation over rows where both values are finite (null if fewer than 3 such rows or no variance).</summary>
        public static double? Pearson(IReadOnlyList<double> x, IReadOnlyList<double> y)
        {
            if (x is null) throw new ArgumentNullException(nameof(x));
            if (y is null) throw new ArgumentNullException(nameof(y));
            // The longer list's tail was ignored without a word.
            if (x.Count != y.Count) throw new ArgumentException("x and y must have the same length.", nameof(y));
            // r does not depend on scale, so the deviations are halved (no overflow for ±1e308) and divided by their
            // largest: the squares and Sqrt(sxx·syy) overflowed at 1e200 and underflowed to 0 at 1e-90 (r came out 1).
            int count = Math.Min(x.Count, y.Count), n = 0;
            for (int i = 0; i < count; i++) if (IsFinite(x[i]) && IsFinite(y[i])) n++;
            if (n < 3) return null;
            // Each column is first scaled by a power of two (exactly) so its largest magnitude is in [1, 2): subnormal data
            // ({1..4}·ε against {4..1}·ε) rounded away in x / n and x / 2, and r came out −0.667.
            var xs = new double[n];
            var ys = new double[n];
            for (int i = 0, j = 0; i < count; i++) if (IsFinite(x[i]) && IsFinite(y[i])) { xs[j] = x[i]; ys[j] = y[i]; j++; }
            // No variance is no two values apart, checked on the values: the rounded mean of a constant column (0.1 seven
            // times) is not the constant, which left a deviation of an ulp and r ≈ ±2e-17 where null was documented.
            if (Constant(xs) || Constant(ys)) return null;
            ScaleToUnit(xs);
            ScaleToUnit(ys);
            // Means about the first value, as Correlation.Pearson's: summed as x / n their rounding was as large as the
            // deviations of a column a few ulps wide, and 1e16, 1e16 + 2, 1e16 + 4, 1e16 + 6 against 1..4 gave r = 0.91.
            double sx0 = 0, sy0 = 0;
            for (int i = 0; i < n; i++) { sx0 += xs[i] - xs[0]; sy0 += ys[i] - ys[0]; }
            double mx = xs[0] + sx0 / n, my = ys[0] + sy0 / n;
            double ax = 0, ay = 0;
            for (int i = 0; i < n; i++)
            {
                ax = Math.Max(ax, Math.Abs(xs[i] / 2 - mx / 2));
                ay = Math.Max(ay, Math.Abs(ys[i] / 2 - my / 2));
            }
            if (!(ax > 0) || !(ay > 0)) return null;
            // Corrected two-pass sums, as Correlation.Pearson's: the means are rounded, and about them alone r was off.
            double sxx = 0, syy = 0, sxy = 0, sdx = 0, sdy = 0;
            for (int i = 0; i < n; i++)
            {
                double dx = (xs[i] / 2 - mx / 2) / ax, dy = (ys[i] / 2 - my / 2) / ay;
                sxx += dx * dx; syy += dy * dy; sxy += dx * dy; sdx += dx; sdy += dy;
            }
            sxx -= sdx * sdx / n; syy -= sdy * sdy / n; sxy -= sdx * sdy / n;
            return sxx > 0 && syy > 0 ? Math.Max(-1, Math.Min(1, sxy / Math.Sqrt(sxx * syy))) : (double?)null;
        }

        private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);

        // r to two places, half away from zero, zero unsigned. Pearson's r is a few ulps off, so one within 1e-9 of a
        // midpoint is settled on exact sums: an exact r = 3/8 came back 0.37499999999999994 and read "r = 0.37".
        private static double LabelR(IReadOnlyList<double> x, IReadOnlyList<double> y, double r)
        {
            double q = Math.Abs(r) * 100, below = Math.Floor(q);
            int k = (int)below + (q - below >= 0.5 ? 1 : 0);
            if (Math.Abs(q - (below + 0.5)) < 1e-7) k = AtLeast(x, y, 2 * (int)below + 1) ? (int)below + 1 : (int)below;
            return (r < 0 ? -k : k) / 100.0;                                     // an int 0 carries no sign
        }

        // Whether |r| ≥ m / 200, on the exact values: r² = cxy² / (cxx·cyy) with c·· = n·Σ·· − Σ·Σ·, so the test is
        // 40000·cxy² ≥ m²·cxx·cyy.
        private static bool AtLeast(IReadOnlyList<double> x, IReadOnlyList<double> y, int m)
        {
            var xs = new List<double>(); var ys = new List<double>();
            for (int i = 0; i < x.Count; i++) if (IsFinite(x[i]) && IsFinite(y[i])) { xs.Add(x[i]); ys.Add(y[i]); }
            BigInteger[] X = Exact(xs), Y = Exact(ys);
            BigInteger sx = 0, sy = 0, sxx = 0, syy = 0, sxy = 0, n = xs.Count;
            for (int i = 0; i < X.Length; i++) { sx += X[i]; sy += Y[i]; sxx += X[i] * X[i]; syy += Y[i] * Y[i]; sxy += X[i] * Y[i]; }
            BigInteger cxx = n * sxx - sx * sx, cyy = n * syy - sy * sy, cxy = n * sxy - sx * sy;
            return 40000 * cxy * cxy >= (BigInteger)m * m * cxx * cyy;
        }

        // Each value as an integer, all in units of the column's smallest nonzero value's ulp (a common scale, which r
        // ignores).
        private static BigInteger[] Exact(List<double> v)
        {
            var f = new long[v.Count]; var e = new int[v.Count];
            int min = int.MaxValue;
            for (int i = 0; i < v.Count; i++)
            {
                long bits = BitConverter.DoubleToInt64Bits(v[i]);
                int be = (int)((bits >> 52) & 0x7FF);
                long frac = bits & 0xFFFFFFFFFFFFFL;
                if (be == 0) be = 1; else frac |= 1L << 52;                       // value = frac · 2^(be − 1075)
                f[i] = bits < 0 ? -frac : frac; e[i] = be;
                if (frac != 0) min = Math.Min(min, be);
            }
            var r = new BigInteger[v.Count];
            for (int i = 0; i < v.Count; i++) r[i] = f[i] == 0 ? BigInteger.Zero : (BigInteger)f[i] << (e[i] - min);
            return r;
        }

        // Multiplies every value by the power of two that brings the largest magnitude into [1, 2) (two steps for subnormals).
        private static bool Constant(double[] v)
        {
            for (int i = 1; i < v.Length; i++) if (v[i] != v[0]) return false;
            return true;
        }

        private static void ScaleToUnit(double[] v)
        {
            double max = 0;
            foreach (double d in v) max = Math.Max(max, Math.Abs(d));
            if (max == 0) return;
            if (max < 1e-290)
            {
                for (int i = 0; i < v.Length; i++) v[i] *= Pow2(600);
                max *= Pow2(600);
            }
            int e = (int)((BitConverter.DoubleToInt64Bits(max) >> 52) & 0x7FF) - 1023;
            double f1 = Pow2(-e / 2), f2 = Pow2(-e - (-e / 2)); // in halves: 2⁻¹⁰²³ is not a normal double
            for (int i = 0; i < v.Length; i++) v[i] = v[i] * f1 * f2;
        }

        private static double Pow2(int k) => BitConverter.Int64BitsToDouble((long)(k + 1023) << 52);
    }
}
