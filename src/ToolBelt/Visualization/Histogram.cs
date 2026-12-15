// ToolBelt drop-in — also copy Visualization/ImageBuffer.cs (for Rgba).
using System;
using System.Collections.Generic;
using System.Numerics;

namespace ToolBelt.Visualization
{
    /// <summary>Options for <see cref="Histogram.Render"/>.</summary>
    public sealed class HistogramOptions
    {
        /// <summary>Canvas background.</summary>
        public Rgba Background { get; set; } = Rgba.White;
        /// <summary>Bar fill color.</summary>
        public Rgba BarColor { get; set; } = new Rgba(70, 130, 180); // steel blue
        /// <summary>Frame color.</summary>
        public Rgba FrameColor { get; set; } = Rgba.Black;
        /// <summary>Pixels of margin between the frame and the image edge.</summary>
        public int Margin { get; set; } = 10;
        /// <summary>Whether to draw the plot frame.</summary>
        public bool DrawFrame { get; set; } = true;
        /// <summary>Explicit lower edge of the binning range (else the data minimum).</summary>
        public double? Min { get; set; }
        /// <summary>Explicit upper edge of the binning range (else the data maximum).</summary>
        public double? Max { get; set; }
    }

    /// <summary>
    /// Bins one-dimensional data into equal-width buckets and renders the counts as a bar chart. The
    /// binning is exposed separately via <see cref="Bin"/> so the numbers can be used without drawing.
    /// </summary>
    public static class Histogram
    {
#if NETSTANDARD2_0
        // .NET Framework caps an array of elements wider than a byte at 0x7FEFFFFF; Array.MaxLength (0x7FFFFFC7) is .NET's.
        // A length between passed the check there and threw OutOfMemoryException.
        private static readonly int ArrayMaxLength = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription
            .StartsWith(".NET Framework", StringComparison.Ordinal) ? 0x7FEFFFFF : 0x7FFFFFC7;
#else
        private const int ArrayMaxLength = 0x7FFFFFC7;   // Array.MaxLength
#endif

        /// <summary>
        /// Counts <paramref name="data"/> into <paramref name="bins"/> equal-width bins. Returns the bin
        /// edges (length <c>bins+1</c>) and counts (length <c>bins</c>). Values are placed in bin
        /// <c>i</c> when they fall in <c>[edge[i], edge[i+1])</c>; the maximum lands in the last bin. Interior edges are
        /// <c>lo + (hi − lo)·i/bins</c> worked exactly on the shortest decimals of the bounds and rounded once, so decimal
        /// edges (0.3, 93.35) are exactly the doubles that print that way.
        /// NaN values and values outside the range are ignored; infinities never set an automatic range. Explicit
        /// bounds must be finite with <paramref name="min"/> ≤ <paramref name="max"/>.
        /// </summary>
        public static (double[] Edges, int[] Counts) Bin(
            IReadOnlyList<double> data, int bins, double? min = null, double? max = null)
        {
            if (data is null) throw new ArgumentNullException(nameof(data));
            // bins + 1 edges past Array.MaxLength threw OutOfMemoryException ("array dimensions exceeded").
            if (bins < 1 || bins >= ArrayMaxLength) throw new ArgumentOutOfRangeException(nameof(bins), bins, "Need between 1 and Array.MaxLength (0x7FFFFFC7; 0x7FEFFFFF on .NET Framework) − 1 bins.");

            if (min.HasValue && (double.IsNaN(min.Value) || double.IsInfinity(min.Value)))
                throw new ArgumentOutOfRangeException(nameof(min), min, "Min must be finite.");
            if (max.HasValue && (double.IsNaN(max.Value) || double.IsInfinity(max.Value)))
                throw new ArgumentOutOfRangeException(nameof(max), max, "Max must be finite.");
            if (min > max) throw new ArgumentException("Min must not exceed Max.", nameof(min));

            double lo = min ?? double.PositiveInfinity, hi = max ?? double.NegativeInfinity;
            if (min is null || max is null)
            {
                foreach (double v in data)
                {
                    // ±∞ cannot set a range: one ∞ used to discard every finite value for [0, 1].
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    if (min is null && v < lo) lo = v;
                    if (max is null && v > hi) hi = v;
                }
            }
            if (double.IsInfinity(lo) || double.IsInfinity(hi)) // no finite data on an auto side
            {
                if (double.IsInfinity(lo) && double.IsInfinity(hi)) { lo = 0; hi = 1; }
                else if (double.IsInfinity(lo)) lo = hi - 1;
                else hi = lo + 1;
            }
            double keepLo = double.NegativeInfinity, keepHi = double.PositiveInfinity; // values counted, beyond [lo, hi]
            if (hi <= lo)
            {
                // One explicit bound at or past all the data stays, and the other side opens beyond it: centring moved
                // min = 5 to 4.5 and counted 4.7 and 4.8, both below it.
                // At ±double.MaxValue the range cannot open past the bound, so it opens on the other side and counts only
                // from the bound: min = double.MaxValue gave five edges all equal to it.
                if (min.HasValue && !max.HasValue)
                {
                    hi = Math.Min(double.MaxValue, lo + Math.Max(1, Math.Abs(lo) * 0.1));
                    if (!(hi > lo)) { keepLo = lo; lo = hi - Math.Abs(hi) * 0.1; }
                }
                else if (max.HasValue && !min.HasValue)
                {
                    lo = Math.Max(-double.MaxValue, hi - Math.Max(1, Math.Abs(hi) * 0.1));
                    if (!(hi > lo)) { keepHi = hi; hi = lo + Math.Abs(lo) * 0.1; }
                }
                else
                {
                    // Degenerate range. ±0.5 did nothing past 4.5e15 ({1e20, 1e20} gave five equal edges), and an explicit
                    // min = max = 5 counted 4.6 and 5.4: the bins open around the value but count only the value itself.
                    if (min.HasValue && max.HasValue) { keepLo = lo; keepHi = lo; }
                    double pad = Math.Max(0.5, Math.Abs(lo) * 1e-9);
                    hi = Math.Min(double.MaxValue, lo + pad);
                    lo = Math.Max(-double.MaxValue, lo - pad);
                }
            }

            var edges = new double[bins + 1];
            edges[0] = lo;
            // Each edge is lo + (hi − lo)·i/bins worked exactly on the decimals lo and hi print as, rounded once, so decimal
            // edges land where expected. In doubles (lo + span·i/bins) a quarter of them came out an ulp off: 70.9..115.8
            // in 12 bins gave 93.35000000000001, and -0.46 on the edge of [-0.5, -0.42] in 2 bins was counted in the bin
            // below. Exact, the edges are monotone and finite for any finite range (±double.MaxValue included).
            var (nLo, dLo) = DecimalRational(lo);
            var (nHi, dHi) = DecimalRational(hi);
            BigInteger wLo = nLo * dHi, wHi = nHi * dLo, den = dLo * dHi * bins;
            // Below 2^53 the numerator and denominator are exact doubles, and one IEEE division rounds correctly.
            BigInteger limit = BigInteger.One << 53;
            BigInteger reach = BigInteger.Max(BigInteger.Abs(wLo), BigInteger.Abs(wHi)) * bins;
            bool small = den < limit && reach < limit;
            long sLo = small ? (long)wLo : 0, sHi = small ? (long)wHi : 0;
            double sDen = small ? (double)(long)den : 0;
            // Otherwise each edge is stepped in 128-bit fixed point, about 2^117 at the widest edge: x_i = x_0 + i·d with
            // both floored, so the exact edge lies in [x_i, x_i + i + 1) and is settled when both ends round to one double
            // (rounding is monotone); the BigInteger division is left for the rare edge near a tie or near zero. Dividing
            // every edge took 2.6 µs an edge: a million bins over ±1e308 took 1.9 s, over [1e-310, 3e-310] 2.6 s.
            int shift = 116 - (BitLength(reach) - BitLength(den));
            BigInteger x0 = small ? 0 : FloorScaled(wLo * bins, shift, den), dx = small ? 0 : FloorScaled(wHi - wLo, shift, den);
            long xHi = (long)(x0 >> 64), stepHi = (long)(dx >> 64);
            ulong xLo = (ulong)(x0 & ulong.MaxValue), stepLo = (ulong)(dx & ulong.MaxValue);
            for (int i = 1; i < bins; i++)
            {
                double edge;
                if (small) edge = (sLo * (long)(bins - i) + sHi * (long)i) / sDen;
                else
                {
                    // Two's-complement words with their carries (unchecked: the low word wraps by design).
                    ulong yLo;
                    long yHi;
                    unchecked
                    {
                        xLo += stepLo; xHi += stepHi + (xLo < stepLo ? 1 : 0);
                        yLo = xLo + (ulong)i + 1;
                        yHi = xHi + (yLo < xLo ? 1 : 0);
                    }
                    edge = Round128(xHi, xLo, shift);
                    if (BitConverter.DoubleToInt64Bits(edge) != BitConverter.DoubleToInt64Bits(Round128(yHi, yLo, shift)))
                        edge = RoundRational(wLo * (bins - i) + wHi * i, den);
                }
                edges[i] = Math.Min(hi, Math.Max(edges[i - 1], edge));
            }
            edges[bins] = hi;

            // Scaled by bins first so ±1e308 ranges do not overflow; only a first guess at each value's bin.
            double width = hi / bins - lo / bins;
            var counts = new int[bins];
            foreach (double v in data)
            {
                if (double.IsNaN(v) || v < lo || v > hi || v < keepLo || v > keepHi) continue;
                // A NaN quotient (width 0) cast to int.MinValue and indexed below the array; start at 0 and settle.
                double q = Math.Floor(v / width - lo / width);
                int idx = double.IsNaN(q) ? 0 : (int)Math.Min(bins - 1, Math.Max(0, q));
                // Settle against the returned edges, so a value equal to edge[i] is always in bin i (the
                // quotient alone disagreed with the edges for values on them).
                // A guess far off (a subnormal or underflowed width) walked up to `bins` steps per value, n × bins in all, so
                // past a few steps the last bin whose lower edge is ≤ v is found by bisection.
                for (int step = 0; step < 4 && idx > 0 && v < edges[idx]; step++) idx--;
                for (int step = 0; step < 4 && idx < bins - 1 && v >= edges[idx + 1]; step++) idx++;
                if ((idx > 0 && v < edges[idx]) || (idx < bins - 1 && v >= edges[idx + 1]))
                {
                    int a = 0, b = bins - 1; // edges[a] ≤ v always holds (edges[0] = lo ≤ v)
                    while (a < b)
                    {
                        int mid = a + (b - a + 1) / 2;
                        if (edges[mid] <= v) a = mid; else b = mid - 1;
                    }
                    idx = a;
                }
                counts[idx]++;
            }
            return (edges, counts);
        }

        // x (finite) as numerator / denominator from its shortest round-trip decimal.
        private static (BigInteger Num, BigInteger Den) DecimalRational(double x)
        {
            if (x == 0) return (BigInteger.Zero, BigInteger.One);
            var (digits, q) = Shortest(Math.Abs(x));
            if (x < 0) digits = -digits;
            return q >= 0 ? (digits * BigInteger.Pow(10, q), BigInteger.One) : (digits, BigInteger.Pow(10, -q));
        }

        // num / den (den > 0) rounded once to the nearest double, ties to even.
        private static double RoundRational(BigInteger num, BigInteger den)
        {
            if (num.IsZero) return 0;
            bool negative = num.Sign < 0;
            num = BigInteger.Abs(num);
            int shift = 55 - (BitLength(num) - BitLength(den));      // a quotient of at least 54 bits
            BigInteger quotient = shift >= 0 ? BigInteger.DivRem(num << shift, den, out BigInteger rem)
                : BigInteger.DivRem(num, den << -shift, out rem);
            int bits = BitLength(quotient), exp = bits - 1 - shift;  // value in [2^exp, 2^(exp+1))
            int drop = bits - 53 + Math.Max(0, -1022 - exp);         // fewer bits kept for a subnormal
            BigInteger kept = quotient >> drop, rest = quotient - (kept << drop), half = BigInteger.One << (drop - 1);
            int cmp = rest.CompareTo(half);
            if (cmp > 0 || (cmp == 0 && (!rem.IsZero || !kept.IsEven))) kept++;
            double r = ScaleB((double)(long)kept, drop - shift);
            return negative ? -r : r;
        }

        // floor(v·2^shift / den), den > 0.
        private static BigInteger FloorScaled(BigInteger v, int shift, BigInteger den)
        {
            BigInteger q = shift >= 0 ? BigInteger.DivRem(v << shift, den, out BigInteger rem) : BigInteger.DivRem(v, den << -shift, out rem);
            return rem.Sign < 0 ? q - 1 : q;
        }

        // The signed 128-bit integer hi:lo times 2^-shift, rounded once to the nearest double, ties to even.
        private static double Round128(long hi, ulong lo, int shift)
        {
            bool negative = hi < 0;
            ulong mHi = unchecked((ulong)hi), mLo = lo;
            if (negative) unchecked { mLo = ~mLo + 1; mHi = ~mHi + (mLo == 0 ? 1UL : 0); }
            int n = mHi != 0 ? 64 + BitLength64(mHi) : BitLength64(mLo);
            if (n == 0) return 0;
            int exp = n - 1 - shift;                                  // value in [2^exp, 2^(exp+1))
            int drop = Math.Max(0, n - 53 + Math.Max(0, -1022 - exp)); // fewer bits kept for a subnormal
            ulong kept;
            if (drop == 0) kept = mLo;
            else if (drop > n) kept = 0;
            else
            {
                kept = drop >= 64 ? mHi >> (drop - 64) : (mLo >> drop) | (mHi << (64 - drop));
                int h = drop - 1;                                      // the half bit, then whether any below it is set
                bool half = (h >= 64 ? (mHi >> (h - 64)) & 1 : (mLo >> h) & 1) == 1;
                bool below = h >= 64 ? mLo != 0 || (mHi & ((1UL << (h - 64)) - 1)) != 0 : (mLo & ((1UL << h) - 1)) != 0;
                if (half && (below || (kept & 1) == 1)) kept++;
            }
            double r = ScaleB(kept, drop - shift);
            return negative ? -r : r;
        }

        private static int BitLength64(ulong x)
        {
            int n = 0;
            if (x >> 32 != 0) { x >>= 32; n += 32; }
            if (x >> 16 != 0) { x >>= 16; n += 16; }
            if (x >> 8 != 0) { x >>= 8; n += 8; }
            if (x >> 4 != 0) { x >>= 4; n += 4; }
            if (x >> 2 != 0) { x >>= 2; n += 2; }
            if (x >> 1 != 0) { x >>= 1; n += 1; }
            return n + (int)x;
        }

        private static int BitLength(BigInteger v)
        {
            byte[] bytes = v.ToByteArray(); // little-endian, positive
            int last = bytes.Length - 1;
            while (last > 0 && bytes[last] == 0) last--;
            int n = last * 8;
            for (int top = bytes[last]; top != 0; top >>= 1) n++;
            return n;
        }

        // x·2^k (exact when the result is representable; x ≤ 2^53, so no step underflows before the last).
        private static double ScaleB(double x, int k)
        {
            for (; k > 1000; k -= 1000) x *= Pow2(1000);
            for (; k < -1000; k += 1000) x *= Pow2(-1000);
            return k >= -1022 ? x * Pow2(k) : x * Pow2(-1000) * Pow2(k + 1000);
        }

        private static double Pow2(int k) => BitConverter.Int64BitsToDouble((long)(k + 1023) << 52); // −1022 ≤ k ≤ 1023

        // The shortest decimal digits·10^exponent that reads back as x (positive and finite), found exactly with
        // BigInteger so every framework agrees (a private copy of Polynomial's).
        private static (BigInteger Digits, int Exponent) Shortest(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int be = (int)((bits >> 52) & 0x7FF);
            long m = bits & 0xFFFFFFFFFFFFFL;
            if (be == 0) be = 1; else m |= 1L << 52;
            int k = be - 1075;                                         // x = m·2^k
            bool tight = m == 1L << 52 && be > 1;                      // the gap below a power of two is half the one above
            int top = (int)Math.Floor(Math.Log10(x));
            for (int n = 1; n <= 18; n++)
            {
                int q = top - n + 1;                                   // the place of the last digit
                // Everything times A = 10^max(−q, 0)·2^max(2 − k, 0), so all terms are integers.
                BigInteger ten = BigInteger.Pow(10, Math.Max(-q, 0)), tenUp = BigInteger.Pow(10, Math.Max(q, 0));
                BigInteger xs = (BigInteger)m * BigInteger.Pow(2, Math.Max(k, 2)) * ten;
                BigInteger num = (BigInteger)m * BigInteger.Pow(2, Math.Max(k, 0)) * ten;
                BigInteger den = BigInteger.Pow(2, Math.Max(-k, 0)) * tenUp;
                BigInteger digits = BigInteger.DivRem(num, den, out BigInteger rem);
                int half = (2 * rem).CompareTo(den);
                if (half > 0 || (half == 0 && !digits.IsEven)) digits++;  // ties to even, as .NET Core rounds
                BigInteger lhs = digits * tenUp * BigInteger.Pow(2, Math.Max(2 - k, 0));
                BigInteger gap = lhs >= xs ? BigInteger.Pow(2, Math.Max(k - 1, 1)) * ten
                    : BigInteger.Pow(2, tight ? Math.Max(k - 2, 0) : Math.Max(k - 1, 1)) * ten;
                BigInteger diff = BigInteger.Abs(lhs - xs);
                if (diff < gap || (diff == gap && (m & 1) == 0)) return (digits, q);
                // Just above a power of two the gap below is half the one above, so the nearest decimal can fall short
                // below while the next one up reads back (6.070840288205404e82 took 17 digits, not 16): try that one.
                if (tight && lhs < xs)
                {
                    BigInteger up = lhs + tenUp * BigInteger.Pow(2, Math.Max(2 - k, 0)) - xs;
                    if (up <= BigInteger.Pow(2, Math.Max(k - 1, 1)) * ten) return (digits + 1, q);   // m is even
                }
            }
            throw new InvalidOperationException("Unreachable: 18 digits always read back.");
        }

        /// <summary>Bins <paramref name="data"/> and renders it as a bar chart.</summary>
        public static ImageBuffer Render(int width, int height, IReadOnlyList<double> data, int bins = 10, HistogramOptions? options = null)
        {
            options ??= new HistogramOptions();
            var image = new ImageBuffer(width, height, options.Background);

            int m = options.Margin;
            // A negative margin put the plot area outside the image (SetPixel threw "x", or int.MinValue overflowed).
            if (m < 0) throw new ArgumentOutOfRangeException(nameof(options), m, "Margin must not be negative.");
            int left = m, right = width - 1 - m, top = m, bottom = height - 1 - m;
            if (right <= left || bottom <= top) throw new ArgumentException("Image is too small for the margin.", nameof(options));
            // A bar needs a pixel column: 2e9 bins on a 100-pixel plot allocated 16 GB of edges to draw bars 0 wide.
            if (bins > right - left + 1) throw new ArgumentOutOfRangeException(nameof(bins), bins, $"More bins than the plot's {right - left + 1} pixel columns.");
            // Bin's own checks named its "min" and "max" parameters, which Render does not have.
            if (options.Min is double hmn && (double.IsNaN(hmn) || double.IsInfinity(hmn)) || options.Max is double hmx && (double.IsNaN(hmx) || double.IsInfinity(hmx)))
                throw new ArgumentOutOfRangeException(nameof(options), "Min and Max must be finite.");
            if (options.Min > options.Max) throw new ArgumentException("Min is above Max.", nameof(options));
            var (_, counts) = Bin(data, bins, options.Min, options.Max);

            if (options.DrawFrame)
                image.DrawRectangle(left, top, right - left + 1, bottom - top + 1, options.FrameColor);

            int maxCount = 1;
            foreach (int c in counts) if (c > maxCount) maxCount = c;

            int plotWidth = right - left + 1, plotHeight = bottom - top + 1;
            // n · size / d to the nearest pixel, halves up, in integers: Math.Round took halves to even (a 6.5-pixel bar
            // drew 6 high) where the rest of the charts round them away from zero.
            static int Scale(long n, long size, long d) => (int)((2 * n * size + d) / (2 * d));
            for (int b = 0; b < bins; b++)
            {
                if (counts[b] <= 0) continue;
                int bx0 = left + Scale(b, plotWidth, bins);
                int bx1 = left + Scale(b + 1, plotWidth, bins);
                int bw = Math.Max(1, bx1 - bx0);
                int barH = Scale(counts[b], plotHeight, maxCount);
                if (barH > 0) image.DrawRectangle(bx0, bottom - barH + 1, bw, barH, options.BarColor, filled: true);
            }
            return image;
        }
    }
}
