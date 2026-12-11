// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Numerics;

namespace ToolBelt.Numerics
{
    /// <summary>
    /// Small dense linear algebra over <c>double[,]</c> matrices and <c>double[]</c> vectors: matrix
    /// multiply/transpose/identity, and LU-decomposition-with-partial-pivoting for solving systems,
    /// determinants and inverses. Deliberately small and honest — for small dense systems, not a
    /// general linear-algebra library.
    /// </summary>
    public static class LinearAlgebra
    {
        public static double[,] Identity(int n)
        {
            // n² past Array.MaxLength threw OutOfMemoryException ("array dimensions exceeded"); 46,339² is the largest that fits.
            if (n < 1 || (long)n * n > 0x7FFFFFC7) throw new ArgumentOutOfRangeException(nameof(n), n, "Size must be 1 to 46,339 (n² at most Array.MaxLength).");
            var m = new double[n, n];
            for (int i = 0; i < n; i++) m[i, i] = 1;
            return m;
        }

        public static double[,] Transpose(double[,] a)
        {
            if (a is null) throw new ArgumentNullException(nameof(a));
            RequireZeroBased(a, nameof(a));
            int rows = a.GetLength(0), cols = a.GetLength(1);
            var t = new double[cols, rows];
            for (int i = 0; i < rows; i++)
                for (int j = 0; j < cols; j++)
                    t[j, i] = a[i, j];
            return t;
        }

        public static double[,] Multiply(double[,] a, double[,] b)
        {
            if (a is null) throw new ArgumentNullException(nameof(a));
            if (b is null) throw new ArgumentNullException(nameof(b));
            RequireZeroBased(a, nameof(a));
            RequireZeroBased(b, nameof(b));
            int ar = a.GetLength(0), ac = a.GetLength(1), br = b.GetLength(0), bc = b.GetLength(1);
            if (ac != br) throw new ArgumentException($"Cannot multiply {ar}x{ac} by {br}x{bc}.", nameof(b));
            // 100000x0 by 0x100000 threw OutOfMemoryException: the product has more elements than an array can hold.
            if ((long)ar * bc > 0x7FFFFFC7)
                throw new ArgumentException($"The {ar}x{bc} product has more than Array.MaxLength elements.", nameof(b));
            var result = new double[ar, bc];
            for (int i = 0; i < ar; i++)
                for (int k = 0; k < ac; k++)
                {
                    double aik = a[i, k];
                    for (int j = 0; j < bc; j++)
                        result[i, j] += aik * b[k, j];
                }
            var row = new double[ac];
            var column = new double[ac];
            for (int j = 0; j < bc; j++)
            {
                bool loaded = false;
                for (int i = 0; i < ar; i++)
                    if (double.IsNaN(result[i, j]) || double.IsInfinity(result[i, j]))
                    {
                        if (!loaded) { for (int k = 0; k < ac; k++) column[k] = b[k, j]; loaded = true; }
                        for (int k = 0; k < ac; k++) row[k] = a[i, k];
                        result[i, j] = ExactDot(row, column, result[i, j]);
                    }
            }
            return result;
        }

        public static double[] Multiply(double[,] a, double[] x)
        {
            if (a is null) throw new ArgumentNullException(nameof(a));
            if (x is null) throw new ArgumentNullException(nameof(x));
            RequireZeroBased(a, nameof(a));
            int rows = a.GetLength(0), cols = a.GetLength(1);
            if (cols != x.Length) throw new ArgumentException($"Cannot multiply {rows}x{cols} matrix by length-{x.Length} vector.", nameof(x));
            var result = new double[rows];
            for (int i = 0; i < rows; i++)
            {
                double sum = 0;
                for (int j = 0; j < cols; j++) sum += a[i, j] * x[j];
                if (double.IsNaN(sum) || double.IsInfinity(sum))
                {
                    var row = new double[cols];
                    for (int j = 0; j < cols; j++) row[j] = a[i, j];
                    sum = ExactDot(row, x, sum);
                }
                result[i] = sum;
            }
            return result;
        }

        // Σ a[k]·b[k] summed exactly and rounded once, for a sum that came out ±∞ or NaN: summed in doubles, a running
        // sum that overflowed stayed ∞ ({1e308, 1e308, −1e308}·{1, 1, 1} gave ∞, not 1e308), and opposite overflows met
        // as NaN. A non-finite entry, or a product past the range with nothing to cancel it, keeps the plain result.
        // Summed in a fixed-point accumulator of 32-bit digits spanning every product's bits (2^-2148 to 2^2048), each
        // product added as three pieces: summed as BigIntegers, an overflowing 600 × 600 product took 25 s, not 0.4.
        private static double ExactDot(double[] a, double[] b, double plain)
        {
            int n = a.Length;
            for (int k = 0; k < n; k++)
                if (double.IsNaN(a[k]) || double.IsInfinity(a[k]) || double.IsNaN(b[k]) || double.IsInfinity(b[k])) return plain;
            // A sum past the range for certain is ±∞ without the exact work: summed scaled by 2^-1200, where each product
            // loses at most 2^-649 to underflow and ε of itself to rounding, and the sum (n + 1)ε of Σ|p|.
            double scaled = 0, size = 0, down = Pow2(-600);
            for (int k = 0; k < n; k++)
            {
                double p = (a[k] * down) * (b[k] * down);
                scaled += p;
                size += Math.Abs(p);
            }
            if (Math.Abs(scaled) - ((n + 2) * 2.3e-16 * size + n * down) > Pow2(-176))
                return scaled > 0 ? double.PositiveInfinity : double.NegativeInfinity;
            var digits = new long[AccumulatorDigits];
            int pending = 0;
            for (int k = 0; k < n; k++)
            {
                if (a[k] == 0 || b[k] == 0) continue;
                SplitBits(a[k], out long ma, out int ea);
                SplitBits(b[k], out long mb, out int eb);
                bool negative = (ma < 0) != (mb < 0);
                long ua = Math.Abs(ma), ub = Math.Abs(mb);
                long ah = ua >> 26, al = ua & 0x3FFFFFF, bh = ub >> 26, bl = ub & 0x3FFFFFF; // each under 2^27
                int bit = ea + eb + 2148;
                AddAt(digits, ah * bh, bit + 52, negative);
                AddAt(digits, ah * bl + al * bh, bit + 26, negative);
                AddAt(digits, al * bl, bit, negative);
                // A digit takes under 2^34 a product; carried before it could pass 2^63.
                if (++pending == 1 << 24) { Carry(digits); pending = 0; }
            }
            Carry(digits);
            bool sign = digits[AccumulatorDigits - 1] < 0;
            if (sign)
            {
                for (int i = 0; i < AccumulatorDigits; i++) digits[i] = -digits[i];
                Carry(digits);
            }
            int low = 0, high = AccumulatorDigits - 1;
            while (low < AccumulatorDigits && digits[low] == 0) low++;
            if (low == AccumulatorDigits) return 0;
            while (digits[high] == 0) high--;
            var bytes = new byte[4 * (high - low + 1) + 1];
            for (int i = low; i <= high; i++)
                for (int k = 0; k < 4; k++) bytes[4 * (i - low) + k] = (byte)((digits[i] >> (8 * k)) & 0xFF);
            var value = new BigInteger(bytes);
            return RoundToDouble(sign ? -value : value, -2148 + 32L * low);
        }

        private const int AccumulatorDigits = 136; // 4352 bits: products reach 2^4196 above 2^-2148

        // Adds (or takes away) v < 2^55 at the given bit of the accumulator.
        private static void AddAt(long[] digits, long v, int bit, bool negative)
        {
            int i = bit >> 5, shift = bit & 31;
            long low = (v & (0xFFFFFFFFL >> shift)) << shift, rest = v >> (32 - shift);
            long mid = rest & 0xFFFFFFFFL, top = rest >> 32;
            if (negative) { digits[i] -= low; digits[i + 1] -= mid; digits[i + 2] -= top; }
            else { digits[i] += low; digits[i + 1] += mid; digits[i + 2] += top; }
        }

        // Leaves every digit but the last in [0, 2^32), the last holding the sign.
        private static void Carry(long[] digits)
        {
            for (int i = 0; i < digits.Length - 1; i++)
            {
                long c = digits[i] >> 32;
                digits[i] -= c << 32;
                digits[i + 1] += c;
            }
        }

        // x = mantissa·2^exponent exactly, for a finite x.
        private static void SplitBits(double x, out long mantissa, out int exponent)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int be = (int)((bits >> 52) & 0x7FF);
            long m = bits & 0xFFFFFFFFFFFFFL;
            if (be == 0) be = 1; else m |= 1L << 52;
            exponent = be - 1075;
            mantissa = bits < 0 ? -m : m;
        }

        // m·2^e rounded once to the nearest double (ties to even), subnormals and overflow included.
        private static double RoundToDouble(BigInteger m, long e)
        {
            if (m.IsZero) return 0;
            bool neg = m.Sign < 0;
            if (neg) m = -m;
            long top = BitLength(m) - 1 + e;               // floor(log2 |m·2^e|)
            if (top > 1023) return neg ? double.NegativeInfinity : double.PositiveInfinity;
            long q = Math.Max(top - 52, -1074);            // the result's ulp
            long shift = q - e;
            BigInteger kept;
            if (shift <= 0) kept = m << (int)-shift;
            else
            {
                kept = m >> (int)shift;
                BigInteger rest = m - (kept << (int)shift), half = BigInteger.One << (int)(shift - 1);
                if (rest > half || (rest == half && !kept.IsEven)) kept += 1;
            }
            double r = (long)kept;                         // at most 2^53, so exact; 2^53·2^971 overflows to ∞
            r = q >= -1022 ? r * Pow2((int)q) : r * Pow2(-1022) * Pow2((int)(q + 1022));
            return neg ? -r : r;
        }

        private static long BitLength(BigInteger m)
        {
            byte[] bytes = m.ToByteArray();
            int i = bytes.Length - 1;
            while (i > 0 && bytes[i] == 0) i--;
            long n = 8L * i;
            for (int t = bytes[i]; t != 0; t >>= 1) n++;
            return n;
        }

        /// <summary>
        /// Solves A·x = b for a square, non-singular A. Throws if A is singular or an entry of A or b is not finite.
        /// Singular means a pivot within rounding of zero, or a determinant exactly zero: a matrix up to 256 × 256 (and a
        /// larger one that leaves a pivot near that bound) is settled exactly when n³ times its determinant's size in bits
        /// is at most about 2^35 (150 × 150 full-precision doubles, or 256 × 256 small integers), so an exactly singular
        /// one within that is never solved.
        /// </summary>
        public static double[] Solve(double[,] a, double[] b)
        {
            if (a is null) throw new ArgumentNullException(nameof(a));
            if (b is null) throw new ArgumentNullException(nameof(b));
            int n = RequireSquare(a);
            if (b.Length != n) throw new ArgumentException("Right-hand side length must match the matrix size.", nameof(b));
            for (int i = 0; i < n; i++)
                if (double.IsNaN(b[i]) || double.IsInfinity(b[i])) // one gave NaN for every component
                    throw new ArgumentException($"Right-hand side entry [{i}] is not finite.", nameof(b));
            if (!Decompose(a, out double[,] lu, out int[] pivot, out _, out int[] shift, out int[] colShift))
                throw new InvalidOperationException("Matrix is singular; the system has no unique solution.");
            // The rows were scaled by 2^−shift, so b is too. A common 2^k (taken out of x after) keeps the scaled b near 1:
            // scaling b alone underflowed a small b on a huge row and overflowed a large b on a tiny one. One k for all of b
            // still underflowed components far below the largest (I·x = [1e308, 1e-308] gave [1e308, 0]), so b is split by
            // linearity into bands of exponents at most 900 apart, each solved with its own k, and the solutions added.
            var e = new int[n];
            for (int i = 0; i < n; i++) e[i] = b[i] == 0 ? int.MinValue : Exponent(Math.Abs(b[i])) - shift[i];
            var x = new double[n];
            var scaled = new double[n];
            bool first = true;
            for (int above = int.MaxValue; ; first = false)
            {
                int k = int.MinValue; // the band's top exponent: the largest not yet solved
                for (int i = 0; i < n; i++)
                    if (e[i] != int.MinValue && e[i] < above) k = Math.Max(k, e[i]);
                if (k == int.MinValue && !first) break;
                if (k == int.MinValue) k = 0; // b = 0
                above = k - 900;
                for (int i = 0; i < n; i++) scaled[i] = e[i] != int.MinValue && e[i] <= k && e[i] >= above ? ScaleB(b[i], -shift[i] - k) : 0;
                double[] part = SolveDecomposed(lu, pivot, scaled);
                for (int i = 0; i < n; i++)
                {
                    double xi = ScaleB(part[i], k - colShift[i]); // the columns were scaled by 2^−colShift
                    x[i] = first ? xi : x[i] + xi;
                }
            }
            return x;
        }

        /// <summary>
        /// The determinant of a square A. Worked exactly and rounded once when that costs at most about 2^24
        /// multiplications (n³ times the determinant's size in bits: about 70 × 70 full-precision doubles, 110 × 110 small
        /// integers), so an exactly singular matrix gives 0 and an integer one its integer. Larger ones take the LU
        /// product, where a matrix up to 256 × 256 that is exactly singular, as <see cref="Solve"/> settles it, still gives 0.
        /// Throws if an entry is not finite.
        /// </summary>
        public static double Determinant(double[,] a)
        {
            if (a is null) throw new ArgumentNullException(nameof(a));
            int n = RequireSquare(a);
            // The LU product rounds at every step: {{−4, 4, 2, 2}, {−3, 5, 0, 3}, {−5, 3, 4, 1}, {1, 5, −4, 4}}, exactly
            // singular, gave −7.1e-15, another integer matrix −4.000000000000059, and {{3, 1}, {1, fl(1/3)}} 0 (an exactly
            // zero pivot), not 3·fl(1/3) − 1 = −5.6e-17.
            if (ExactDeterminant(a, out double exact)) return exact;
            // Only an exactly zero pivot makes the determinant 0; a small one is a small (but real) determinant.
            if (!Decompose(a, out double[,] lu, out _, out int sign, out int[] shift, out int[] colShift, exactZeroOnly: true))
                return 0.0;
            if (n <= 256 && ExactlySingular(a)) return 0.0;
            // The running product kept as mantissa · 2^exponent: multiplied directly, 1e200 · 1e200 · 1e-200 · 1e-200
            // overflowed to ∞ on the way to 1. Only the final scale saturates (to ±∞ or 0). Each pivot is split too:
            // a mantissa in [1, 2) times a pivot of 1.5e308 overflowed before it was rescaled.
            double mantissa = sign;
            int exponent = 0;
            foreach (int s in shift) exponent += s; // det A = det(scaled A) · 2^(Σshift + ΣcolShift)
            foreach (int s in colShift) exponent += s;
            for (int i = 0; i < n; i++)
            {
                double pivot = lu[i, i];
                int pe = Exponent(Math.Abs(pivot));
                mantissa *= ScaleB(pivot, -pe);
                exponent += pe;
                int e = Exponent(Math.Abs(mantissa));
                mantissa = ScaleB(mantissa, -e);
                exponent += e;
            }
            return ScaleB(mantissa, exponent);
        }

        /// <summary>The inverse of a square, non-singular A. Throws if A is singular, as <see cref="Solve"/> decides it.</summary>
        public static double[,] Inverse(double[,] a)
        {
            if (a is null) throw new ArgumentNullException(nameof(a));
            int n = RequireSquare(a);
            if (!Decompose(a, out double[,] lu, out int[] pivot, out _, out int[] shift, out int[] colShift))
                throw new InvalidOperationException("Matrix is singular and cannot be inverted.");

            var inverse = new double[n, n];
            var e = new double[n];
            for (int col = 0; col < n; col++)
            {
                Array.Clear(e, 0, n);
                e[col] = 1; // A⁻¹ = C·(DAC)⁻¹·D for the row and column scalings D and C, applied after the solve so e stays 1
                double[] x = SolveDecomposed(lu, pivot, e);
                for (int row = 0; row < n; row++) inverse[row, col] = ScaleB(x[row], -shift[col] - colShift[row]);
            }
            return inverse;
        }

        // LU with partial pivoting. Returns false if the matrix is singular: a pivot at or below n·ε times the largest
        // entry of its own original row, i.e. what is left once elimination has cancelled that row away (relative per
        // row, so neither a uniformly tiny matrix nor diag(1e20, 1) is "singular"; one global scale rejected the
        // latter), or exactly zero when exactZeroOnly. Non-finite entries throw. Every row is first scaled by one power of
        // two, 2^−shift (exactly), that puts the matrix's largest entry in [1, 2): elimination overflowed on rows near
        // double.MaxValue (1e308 − (−1e308)) and lost subnormal ones, partial pivoting can grow entries by 2^(n−1) (a 70×70
        // Wilkinson matrix of 1e288s gave an all-NaN answer), and Solve's bands assume pivots near 1. Being common to all
        // rows, the scale leaves the choice of pivots and the rounding unchanged. An elimination that overflows anyway
        // throws rather than return NaN.
        // A matrix whose non-zero entries span more than 2^52 is instead balanced: rows and columns are both scaled by
        // powers of two (shift and colShift; see Balance) so that no entry is swamped by one it outweighs. Scaling rows alone
        // turned {{1e305, 1e-223}, {1e239, 1e-287}}'s small entries into 0 (determinant 0, "singular"), and unscaled, the
        // multiplier 1e-108 / 1e233 of {{1e-108, 1e-224}, {1e233, 1e212}} underflowed to 0 (determinant −1e9, not 1e104).
        private static bool Decompose(double[,] a, out double[,] lu, out int[] pivot, out int sign, out int[] shift,
            out int[] colShift, bool exactZeroOnly = false)
        {
            int n = a.GetLength(0);
            lu = (double[,])a.Clone();
            pivot = new int[n];
            for (int i = 0; i < n; i++) pivot[i] = i;
            sign = 1;

            var rowMax = new double[n]; // follows its row through the swaps
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                {
                    double v = a[i, j];
                    if (double.IsNaN(v) || double.IsInfinity(v))
                        throw new ArgumentException($"Matrix entry [{i}, {j}] is not finite.", nameof(a));
                    rowMax[i] = Math.Max(rowMax[i], Math.Abs(v));
                }
            shift = new int[n];
            colShift = new int[n];
            int[]? matched = null; // the column Balance matched to each row, followed through the swaps
            if (Balance(a, shift, colShift, matched = new int[n]))
            {
                for (int i = 0; i < n; i++)
                {
                    rowMax[i] = 0;
                    for (int j = 0; j < n; j++)
                    {
                        lu[i, j] = ScaleB(a[i, j], -shift[i] - colShift[j]);
                        rowMax[i] = Math.Max(rowMax[i], Math.Abs(lu[i, j]));
                    }
                }
            }
            else
            {
                matched = null;
                // Every entry is within 2^52 of the largest, so one power of two for all rows puts the largest in [1, 2)
                // with none subnormal; being common, it leaves the pivoting and the rounding as they were. Solve's bands
                // assume pivots near 1: scaled only past 2^±960, diag(4e149, 1.3e154) kept pivots near 2^512, and a
                // component 2^-584 of the scaled b divided by one underflowed to 0 for −1.7e-80.
                double top = 0;
                for (int i = 0; i < n; i++) top = Math.Max(top, rowMax[i]);
                int e = top == 0 ? 0 : Exponent(top);
                for (int i = 0; i < n; i++)
                {
                    shift[i] = e;
                    for (int j = 0; j < n; j++) lu[i, j] = ScaleB(lu[i, j], -e);
                    rowMax[i] = ScaleB(rowMax[i], -e);
                }
            }
            var colMax = new double[n];
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++) colMax[j] = Math.Max(colMax[j], Math.Abs(lu[i, j]));
            double relative = exactZeroOnly ? 0 : n * 2.220446049250313e-16;
            // Each entry's bound on what elimination has combined into it, |a| + Σ|l|·|u|: its rounding error is within
            // about nε of that. Against the original row and column alone, the rounding left in the last pivot of an
            // exactly singular matrix passed as a pivot ({{6, 7, -9}, {-5, -6, 4}, {-3, -4, -6}} solved to x ≈ 3e15; 721
            // of 20,000 random rank-deficient integer matrices, and 86 of 20,000 with rows and columns scaled, were
            // accepted).
            var mag = new double[n, n];
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++) mag[i, j] = Math.Abs(lu[i, j]);
            double closest = double.PositiveInfinity; // the smallest pivot against its rounding bound

            for (int col = 0; col < n; col++)
            {
                int max = col;
                double best = Math.Abs(lu[col, col]);
                for (int row = col + 1; row < n; row++)
                {
                    double v = Math.Abs(lu[row, col]);
                    if (v > best) { best = v; max = row; }
                }
                // Singular only when the pivot is negligible against both its row and its column: columns in mixed units
                // ({{1e-20, 1e20}, {2e-20, 3e20}}, determinant 1) are not singular.
                if (!(best > relative * rowMax[max]) && !(best > relative * colMax[col])) return false;
                if (!exactZeroOnly && !(best > 8 * relative * mag[max, col])) return false;
                // On a balanced matrix the row matched to this column, when within a factor of 10 of the largest (threshold
                // pivoting toward the pairing the scaling was built for): an entry that elimination filled in could
                // outweigh it, and the component that row settles then came out of a cancellation, so
                // {{0.22, 1.4e-73, 0}, {0.32, 0, −2.4e-239}, {−0.52, 2.2e13, 0}} solved x1 to −0, not −5.2e50.
                if (matched != null)
                {
                    int r = Array.IndexOf(matched, col, col);
                    if (r >= col && r != max)
                    {
                        double v = Math.Abs(lu[r, col]);
                        if (v >= 0.1 * best && (exactZeroOnly || v > 8 * relative * mag[r, col])) { max = r; best = v; }
                    }
                }

                if (!exactZeroOnly) closest = Math.Min(closest, best / (8 * relative * mag[max, col]));

                if (max != col)
                {
                    for (int j = 0; j < n; j++) (lu[col, j], lu[max, j]) = (lu[max, j], lu[col, j]);
                    for (int j = 0; j < n; j++) (mag[col, j], mag[max, j]) = (mag[max, j], mag[col, j]);
                    (pivot[col], pivot[max]) = (pivot[max], pivot[col]);
                    (rowMax[col], rowMax[max]) = (rowMax[max], rowMax[col]);
                    if (matched != null) (matched[col], matched[max]) = (matched[max], matched[col]);
                    sign = -sign;
                }

                for (int row = col + 1; row < n; row++)
                {
                    double factor = lu[row, col] / lu[col, col];
                    lu[row, col] = factor;
                    for (int j = col + 1; j < n; j++) lu[row, j] -= factor * lu[col, j];
                    // |l|·|u| with u as computed (Wilkinson's |L̂|·|Û|): adding the pivot row's own bound compounded it, about
                    // doubling per step, so 18 of 20 random 100 × 100 matrices were refused as singular.
                    double f = Math.Abs(factor);
                    for (int j = col + 1; j < n; j++) mag[row, j] += f * Math.Abs(lu[col, j]);
                }
            }
            foreach (double v in lu)
                if (double.IsNaN(v) || double.IsInfinity(v))
                    throw new InvalidOperationException("The elimination overflowed: pivot growth took an entry beyond the double range.");
            // The rounding bound does not bound how far an exactly singular matrix's last pivot can sit from zero (nor does it
            // see entries that balancing took into subnormals): {{4, −5, −2, −8}, {−6, −2, 1, 4}, {5, −4, −2, 8}, {0, −19, −4,
            // −16}} (row 4 = 3·row 1 + 2·row 2) left a last pivot just past it, and a 5 × 5 with rows and columns scaled by
            // powers of two one 2^20 past it, and each solved to x ≈ 1e15 or more. So every matrix up to 256 × 256 is settled
            // exactly, and a larger one when a pivot is within 2^20 of its bound, where that is affordable.
            if (!exactZeroOnly && (n <= 256 || closest < 1048576) && ExactlySingular(a)) return false;
            return true;
        }

        // True when det A is exactly 0, by elimination modulo primes just under 2^31 on the entries as integers, each row
        // scaled by its own power of two (which leaves the rank alone). A non-zero determinant modulo one prime proves A
        // regular; zero modulo primes whose product passes Hadamard's bound on |det| proves it singular. False, and the
        // rounding bound decides alone, when that proof costs more than about 2^29 multiplications (n³ times the bound's
        // bits past about 2^35: 150 × 150 full-precision doubles, or 256 × 256 small integers). Bareiss elimination on
        // BigIntegers took seconds at its size limit.
        private static bool ExactlySingular(double[,] a)
        {
            int n = a.GetLength(0);
            var low = new int[n];
            double bound = 0; // log2 of Hadamard's bound: Σ over rows of log2 √n + the row's widest entry in bits
            for (int i = 0; i < n; i++)
            {
                int lo = int.MaxValue, hi = int.MinValue;
                for (int j = 0; j < n; j++)
                {
                    if (a[i, j] == 0) continue;
                    lo = Math.Min(lo, LowBit(a[i, j]));
                    hi = Math.Max(hi, Exponent(Math.Abs(a[i, j])));
                }
                if (lo == int.MaxValue) return true; // a zero row
                low[i] = lo;
                bound += hi - lo + 1 + 0.5 * Math.Log(n, 2);
            }
            double work = (double)n * n * n / 3;
            int primes = (int)Math.Min(int.MaxValue, Math.Ceiling((bound + 1) / 30));
            var m = new long[n, n];
            long p = 2147483648;
            for (int k = 0; k < primes; k++)
            {
                // Only a singular-looking matrix goes past the first prime.
                if (k > 0 && (k + 1) * work > 536870912) return false;
                do p--; while (!IsPrime(p));
                for (int i = 0; i < n; i++)
                    for (int j = 0; j < n; j++) m[i, j] = Residue(a[i, j], low[i], p);
                if (!SingularModulo(m, p)) return false;
            }
            return true;
        }

        // det A exactly, rounded once, when every entry is finite and the work is at most about 2^24 multiplications:
        // modulo enough primes just under 2^31 that their product passes twice Hadamard's bound, on the entries as
        // integers (each row scaled by its own power of two, which det A carries back), joined by the Chinese remainder
        // theorem.
        private static bool ExactDeterminant(double[,] a, out double det)
        {
            det = 0;
            int n = a.GetLength(0);
            var low = new int[n];
            double bound = 0;
            long scale = 0;
            bool zeroRow = false;
            for (int i = 0; i < n; i++)
            {
                int lo = int.MaxValue, hi = int.MinValue;
                for (int j = 0; j < n; j++)
                {
                    double v = a[i, j];
                    if (double.IsNaN(v) || double.IsInfinity(v)) return false; // Decompose names it
                    if (v == 0) continue;
                    lo = Math.Min(lo, LowBit(v));
                    hi = Math.Max(hi, Exponent(Math.Abs(v)));
                }
                if (lo == int.MaxValue) { zeroRow = true; continue; }
                low[i] = lo;
                scale += lo;
                bound += hi - lo + 1 + 0.5 * Math.Log(n, 2);
            }
            // A 1 × 1 matrix's determinant is its entry, −0 included (it gave +0).
            if (zeroRow) { det = n == 1 ? a[0, 0] : 0; return true; }
            double primes = Math.Ceiling((bound + 2) / 30);
            if (primes * ((double)n * n * n / 3 + n * n) > 16777216) return false;
            BigInteger value = BigInteger.Zero, modulus = BigInteger.One;
            var m = new long[n, n];
            long p = 2147483648;
            for (int k = 0; k < primes; k++)
            {
                do p--; while (!IsPrime(p));
                for (int i = 0; i < n; i++)
                    for (int j = 0; j < n; j++) m[i, j] = Residue(a[i, j], low[i], p);
                long residue = DeterminantModulo(m, p);
                // value ≡ residue (mod p), kept in [0, modulus·p).
                long have = (long)(value % p), step = (long)(modulus % p);
                long t = (residue - have) % p;
                if (t < 0) t += p;
                t = (long)((BigInteger)t * PowMod(step, p - 2, p) % p);
                value += modulus * t;
                modulus *= p;
            }
            if (value * 2 > modulus) value -= modulus;
            det = RoundToDouble(value, scale);
            return true;
        }

        // Whether the matrix of residues is singular modulo the prime p (m is overwritten).
        private static bool SingularModulo(long[,] m, long p) => DeterminantModulo(m, p) == 0;

        // The determinant of the matrix of residues modulo the prime p, in [0, p) (Gaussian elimination in the field; m is
        // overwritten).
        private static long DeterminantModulo(long[,] m, long p)
        {
            int n = m.GetLength(0);
            long det = 1;
            for (int k = 0; k < n; k++)
            {
                int r = k;
                while (r < n && m[r, k] == 0) r++;
                if (r == n) return 0;
                if (r != k)
                {
                    for (int j = k; j < n; j++) (m[k, j], m[r, j]) = (m[r, j], m[k, j]);
                    det = p - det;
                }
                det = det * m[k, k] % p;
                long inverse = PowMod(m[k, k], p - 2, p);
                for (int i = k + 1; i < n; i++)
                {
                    if (m[i, k] == 0) continue;
                    long f = m[i, k] * inverse % p;
                    for (int j = k + 1; j < n; j++)
                    {
                        long v = (m[i, j] - f * m[k, j]) % p;
                        m[i, j] = v < 0 ? v + p : v;
                    }
                }
            }
            return det;
        }

        // x / 2^low modulo p, in [0, p), for a finite x whose lowest set bit is at or above 2^low.
        private static long Residue(double x, int low, long p)
        {
            if (x == 0) return 0;
            long bits = BitConverter.DoubleToInt64Bits(x);
            int biased = (int)((bits >> 52) & 0x7FF);
            long mantissa = (bits & 0xFFFFFFFFFFFFFL) | (biased == 0 ? 0 : 1L << 52);
            int e = Math.Max(1, biased) - 1075;
            while ((mantissa & 1) == 0) { mantissa >>= 1; e++; }
            long r = mantissa % p * PowMod(2, e - low, p) % p;
            return bits < 0 && r != 0 ? p - r : r;
        }

        // b^e modulo p, for 0 ≤ b < p < 2^31 and e ≥ 0.
        private static long PowMod(long b, long e, long p)
        {
            long r = 1;
            b %= p;
            for (; e > 0; e >>= 1, b = b * b % p)
                if ((e & 1) != 0) r = r * b % p;
            return r;
        }

        // Deterministic Miller–Rabin for n < 2^31 (bases 2, 3, 5, 7 suffice below 3,215,031,751).
        private static bool IsPrime(long n)
        {
            if (n < 2) return false;
            foreach (long q in new long[] { 2, 3, 5, 7 }) if (n % q == 0) return n == q;
            long d = n - 1;
            int s = 0;
            while ((d & 1) == 0) { d >>= 1; s++; }
            foreach (long q in new long[] { 2, 3, 5, 7 })
            {
                long x = PowMod(q, d, n);
                if (x == 1 || x == n - 1) continue;
                bool composite = true;
                for (int i = 1; i < s && composite; i++) { x = x * x % n; if (x == n - 1) composite = false; }
                if (composite) return false;
            }
            return true;
        }

        // The exponent of a non-zero double's lowest set mantissa bit.
        private static int LowBit(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int biased = (int)((bits >> 52) & 0x7FF);
            long mantissa = (bits & 0xFFFFFFFFFFFFFL) | (biased == 0 ? 0 : 1L << 52);
            int e = Math.Max(1, biased) - 1075;
            while ((mantissa & 1) == 0) { mantissa >>= 1; e++; }
            return e;
        }

        // Power-of-two row and column scalings (entry [i, j] times 2^−(shift[i] + colShift[j])) for a matrix whose
        // non-zero entries span more than 2^52; false, and nothing set, otherwise, or when no permutation picks only
        // non-zero entries (the matrix is then singular, and elimination finds that). Olschowka and Neumaier's scaling:
        // the permutation with the largest product of entries, found as an assignment problem on the exponents (the
        // Hungarian method), and its dual potentials, which put that permutation's entries in [1, 2) and every entry below
        // 2. Worked on exponents, so nothing overflows. Scaling to make each row's and column's largest entry about 1
        // (Ruiz) still let partial pivoting swamp the dominant product: ten of 15,000 random 3×3 and 4×4 determinants with
        // one term outweighing all the others came out wrong, some 0.
        private static bool Balance(double[,] a, int[] shift, int[] colShift, int[] matched)
        {
            int n = a.GetLength(0);
            var e = new int[n, n];
            int lo = int.MaxValue, hi = int.MinValue;
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                {
                    if (a[i, j] == 0) { e[i, j] = int.MinValue; continue; }
                    e[i, j] = Exponent(Math.Abs(a[i, j]));
                    lo = Math.Min(lo, e[i, j]);
                    hi = Math.Max(hi, e[i, j]);
                }
            if (lo == int.MaxValue || hi - lo <= 52) return false;
            // Minimise Σ −e over permutations, zero entries excluded. Rows and columns from 1; column 0 is the method's
            // dummy. u and v end with u[i] + v[j] ≤ −e[i, j], equal on the chosen entries.
            var u = new long[n + 1];
            var v = new long[n + 1];
            var p = new int[n + 1];
            var way = new int[n + 1];
            var minv = new long[n + 1];
            var used = new bool[n + 1];
            for (int i = 1; i <= n; i++)
            {
                p[0] = i;
                int j0 = 0;
                for (int j = 0; j <= n; j++) { minv[j] = long.MaxValue; used[j] = false; }
                do
                {
                    used[j0] = true;
                    int i0 = p[j0], j1 = -1;
                    long delta = long.MaxValue;
                    for (int j = 1; j <= n; j++)
                    {
                        if (used[j]) continue;
                        if (e[i0 - 1, j - 1] != int.MinValue)
                        {
                            long cur = -(long)e[i0 - 1, j - 1] - u[i0] - v[j];
                            if (cur < minv[j]) { minv[j] = cur; way[j] = j0; }
                        }
                        if (minv[j] < delta) { delta = minv[j]; j1 = j; }
                    }
                    if (j1 < 0) return false; // no permutation of non-zero entries
                    for (int j = 0; j <= n; j++)
                        if (used[j]) { u[p[j]] += delta; v[j] -= delta; }
                        else if (minv[j] != long.MaxValue) minv[j] -= delta;
                    j0 = j1;
                } while (p[j0] != 0);
                do { int j1 = way[j0]; p[j0] = p[j1]; j0 = j1; } while (j0 != 0);
            }
            for (int i = 1; i <= n; i++)
                if (Math.Abs(u[i]) > int.MaxValue / 4 || Math.Abs(v[i]) > int.MaxValue / 4) return false;
            for (int i = 0; i < n; i++)
            {
                shift[i] = (int)-u[i + 1]; // e − shift − colShift = e + u + v ≤ 0
                matched[p[i + 1] - 1] = i;  // the column matched to each row, to start with
                colShift[i] = (int)-v[i + 1];
            }
            return true;
        }

        private static double[] SolveDecomposed(double[,] lu, int[] pivot, double[] b)
        {
            int n = lu.GetLength(0);
            var y = new double[n];
            for (int i = 0; i < n; i++)
            {
                double sum = b[pivot[i]];
                for (int j = 0; j < i; j++) sum -= lu[i, j] * y[j];
                y[i] = sum; // unit lower-triangular diagonal
            }
            var x = new double[n];
            for (int i = n - 1; i >= 0; i--)
            {
                double sum = y[i];
                for (int j = i + 1; j < n; j++) sum -= lu[i, j] * x[j];
                x[i] = sum / lu[i, i];
            }
            return x;
        }

        // floor(log2 x) for a positive finite x, subnormals included.
        private static int Exponent(double x)
        {
            int e = (int)((BitConverter.DoubleToInt64Bits(x) >> 52) & 0x7FF);
            return e == 0 ? Exponent(x * 18446744073709551616.0) - 64 : e - 1023;
        }

        // x·2^k without overflowing the factor itself (2^k alone is out of range for |k| > 1023), rounded once. Steps of
        // 2^±1022 are exact while the result is normal; one that went subnormal and was scaled again rounded twice, so a
        // result below the normal range is reached from 2^-1022 in a single multiplication.
        private static double ScaleB(double x, int k)
        {
            if (x == 0 || double.IsNaN(x) || double.IsInfinity(x)) return x;
            long kk = k;
            if (Math.Abs(x) < 2.2250738585072014E-308) { x *= 18446744073709551616.0; kk -= 64; } // subnormal: made normal, exactly
            int e = Exponent(Math.Abs(x));
            long target = e + kk; // the result's exponent
            if (target > 1023) return x > 0 ? double.PositiveInfinity : double.NegativeInfinity;
            if (target >= -1022) return ScaleSteps(x, kk);
            x = ScaleSteps(x, -1022 - e); // exactly ±[1, 2)·2^-1022
            long rest = target + 1022;
            return rest < -1022 ? x * 0.0 : x * Pow2((int)rest);
        }

        // Exact: x and x·2^k are normal, and so is every step between them.
        private static double ScaleSteps(double x, long k)
        {
            while (k > 1023) { x *= Pow2(1023); k -= 1023; }
            while (k < -1022) { x *= Pow2(-1022); k += 1022; }
            return x * Pow2((int)k);
        }

        private static double Pow2(int k) => BitConverter.Int64BitsToDouble((long)(k + 1023) << 52);

        // An array made with Array.CreateInstance and non-zero lower bounds was indexed from 0 and threw
        // IndexOutOfRangeException.
        private static void RequireZeroBased(double[,] a, string paramName)
        {
            if (a.GetLowerBound(0) != 0 || a.GetLowerBound(1) != 0)
                throw new ArgumentException("Matrix must be indexed from 0.", paramName);
        }

        private static int RequireSquare(double[,] a)
        {
            RequireZeroBased(a, nameof(a));
            int rows = a.GetLength(0), cols = a.GetLength(1);
            if (rows != cols || rows == 0) throw new ArgumentException("Matrix must be square and non-empty.", nameof(a));
            return rows;
        }
    }
}
