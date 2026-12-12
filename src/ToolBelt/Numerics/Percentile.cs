// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.Numerics;

namespace ToolBelt.Numerics
{
    /// <summary>
    /// Computes percentiles of a data set using linear interpolation between closest ranks (the
    /// inclusive "type 7" method used by NumPy and Excel's PERCENTILE.INC). The input is never mutated —
    /// a sorted copy is taken internally. NaN values are rejected (they sorted first and silently shifted
    /// every rank); ±infinity is allowed.
    /// </summary>
    public static class Percentile
    {
        /// <summary>The <paramref name="percentile"/>-th percentile (0..100) of <paramref name="data"/>.</summary>
        public static double Compute(IReadOnlyList<double> data, double percentile)
        {
            if (data is null) throw new ArgumentNullException(nameof(data));
            if (data.Count == 0) throw new ArgumentException("Data must not be empty.", nameof(data));
            if (double.IsNaN(percentile) || percentile < 0 || percentile > 100)
                throw new ArgumentOutOfRangeException(nameof(percentile), percentile, "Percentile must be in [0, 100].");

            var sorted = new double[data.Count];
            for (int i = 0; i < data.Count; i++)
            {
                sorted[i] = data[i];
                if (double.IsNaN(sorted[i])) throw new ArgumentException($"Value [{i}] is NaN.", nameof(data));
            }
            Array.Sort(sorted);

            if (sorted.Length == 1)
                return sorted[0];

            double rank = Rank(percentile, sorted.Length - 1);
            int lo = (int)Math.Floor(rank);
            int hi = (int)Math.Ceiling(rank);
            if (lo == hi)
                return sorted[lo];

            double frac = rank - lo;
            double a = sorted[lo], b = sorted[hi];
            if (a == b) return a;                         // also ∞ and ∞, where b − a is NaN
            if (double.IsInfinity(a) && double.IsInfinity(b)) return frac < 0.5 ? a : b;   // −∞ to +∞, as EmpiricalDistribution
            double d = b - a;
            return double.IsInfinity(d) ? (1 - frac) * a + frac * b : a + frac * d; // d overflows for ±1e308
        }

        // Multiplied before dividing: p / 100 rounds first (the 29th percentile of 101 points ranked 28.999999999999996).
        // A percentile that is the nearest double to 100·k / (n − 1) is rank k, and one that is the nearest double to a
        // decimal of up to 17 places is ranked from that decimal, rounded once (70.3·197 rounded before the division).
        // EmpiricalDistribution.Quantile forms its rank the same way, so the two agree wherever p = P / 100 is a decimal
        // of up to 17 places too (P of up to 15).
        private static double Rank(double percentile, int last)
        {
            double plain = percentile * last / 100.0, k = Math.Round(plain);
            if (k * 100 / last == percentile) return k;
            return Decimal(percentile, out BigInteger m, out int places)
                ? Ratio(m * last, BigInteger.Pow(10, places + 2)) : plain;
        }

        // The decimal m / 10^k (k ≤ 17, fewest places first) whose nearest double is v, worked exactly; false if none.
        // In doubles, m·10^k passed 2^53 at 14 places and m was itself rounded.
        private static bool Decimal(double v, out BigInteger m, out int places)
        {
            long bits = BitConverter.DoubleToInt64Bits(v);
            int be = (int)((bits >> 52) & 0x7FF);
            long mant = bits & 0xFFFFFFFFFFFFFL;
            if (be != 0) mant |= 1L << 52; else be = 1;
            int e = be - 1075; // v = mant·2^e exactly
            BigInteger pow = BigInteger.One;
            for (places = 0; places <= 17; places++, pow *= 10)
            {
                if (e >= 0) m = (new BigInteger(mant) << e) * pow;
                else
                {
                    BigInteger den = BigInteger.One << -e;
                    m = BigInteger.DivRem(new BigInteger(mant) * pow, den, out BigInteger r);
                    int c = (r << 1).CompareTo(den);
                    if (c > 0 || (c == 0 && !m.IsEven)) m += BigInteger.One;
                }
                if (Ratio(m, pow) == v) return true;
            }
            m = BigInteger.Zero;
            return false;
        }

        // n / d rounded once (n, d > 0, the quotient normal): a quotient of 62–63 bits, n·2^s / d, with a sticky bit for
        // the remainder, converted through long, whose conversion rounds correctly (as Fraction.ToDouble).
        private static double Ratio(BigInteger n, BigInteger d)
        {
            int s = 62 - (BitLength(n) - BitLength(d));
            BigInteger q = s >= 0 ? BigInteger.DivRem(n << s, d, out BigInteger rem) : BigInteger.DivRem(n, d << -s, out rem);
            if (!rem.IsZero) q |= BigInteger.One;
            return (long)q * Math.Pow(2, -s);
        }

        private static int BitLength(BigInteger v)
        {
            byte[] bytes = v.ToByteArray(); // little-endian two's complement; v > 0 here
            int top = bytes.Length - 1;
            while (top > 0 && bytes[top] == 0) top--;
            int bits = top * 8;
            for (int b = bytes[top]; b != 0; b >>= 1) bits++;
            return bits;
        }

        /// <summary>The median (50th percentile).</summary>
        public static double Median(IReadOnlyList<double> data) => Compute(data, 50);

        /// <summary>The <paramref name="quartile"/>-th quartile: 1 → 25th, 2 → 50th, 3 → 75th percentile.</summary>
        public static double Quartile(IReadOnlyList<double> data, int quartile)
        {
            if (quartile < 1 || quartile > 3)
                throw new ArgumentOutOfRangeException(nameof(quartile), quartile, "Quartile must be 1, 2, or 3.");
            return Compute(data, quartile * 25.0);
        }
    }
}
