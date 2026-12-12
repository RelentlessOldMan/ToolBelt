// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.Numerics;

namespace ToolBelt.Numerics
{
    /// <summary>
    /// The empirical cumulative distribution of a sample as a step function, with lookups in both
    /// directions: <see cref="Cdf"/> gives the fraction of samples ≤ a value, and <see cref="Quantile"/> the
    /// value at a probability (type-7 interpolation, matching <see cref="Percentile"/>). This is what you
    /// actually plot when arguing about a distribution's shape. NaN samples are rejected. Immutable.
    /// </summary>
    public sealed class EmpiricalDistribution
    {
        private readonly double[] _sorted;

        public EmpiricalDistribution(IEnumerable<double> samples)
        {
            if (samples is null) throw new ArgumentNullException(nameof(samples));
            _sorted = new List<double>(samples).ToArray();
            if (_sorted.Length == 0) throw new ArgumentException("At least one sample is required.", nameof(samples));
            for (int i = 0; i < _sorted.Length; i++)
                if (double.IsNaN(_sorted[i])) throw new ArgumentException($"Sample [{i}] is NaN.", nameof(samples));
            Array.Sort(_sorted);
        }

        public int Count => _sorted.Length;
        public double Min => _sorted[0];
        public double Max => _sorted[_sorted.Length - 1];

        /// <summary>The fraction of samples less than or equal to <paramref name="value"/>, in [0, 1] (NaN for NaN).</summary>
        public double Cdf(double value)
        {
            if (double.IsNaN(value)) return double.NaN; // compared false against everything, so it read as 0
            // Count of samples <= value via the index of the first element strictly greater.
            int lo = 0, hi = _sorted.Length;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (_sorted[mid] <= value) lo = mid + 1;
                else hi = mid;
            }
            return (double)lo / _sorted.Length;
        }

        /// <summary>The value at probability <paramref name="p"/> in [0, 1] (type-7 linear interpolation).</summary>
        public double Quantile(double p)
        {
            if (!(p >= 0 && p <= 1)) throw new ArgumentOutOfRangeException(nameof(p), p, "Probability must be in [0, 1].");
            if (_sorted.Length == 1) return _sorted[0];
            double position = Rank(p, _sorted.Length - 1);
            int lower = (int)Math.Floor(position);
            int upper = (int)Math.Ceiling(position);
            if (lower == upper) return _sorted[lower];
            double frac = position - lower;
            double a = _sorted[lower], b = _sorted[upper];
            // As Percentile: a·(1 − f) + b·f put 0.1 and 0.1 at 0.09999999999999999 and overflowed for ±1e308.
            if (a == b) return a;
            if (double.IsInfinity(a) && double.IsInfinity(b)) return frac < 0.5 ? a : b;   // −∞ to +∞: (1 − f)·a + f·b is NaN
            double d = b - a;
            return double.IsInfinity(d) ? (1 - frac) * a + frac * b : a + frac * d;
        }

        // p·(n − 1) rounds twice (p itself is already rounded): p = 0.29 over 101 samples ranked 28.999999999999996, where
        // Percentile(29) ranks 29, and 0.7 over 198 ranked an ulp off 137.9 (an answer 3e-8 low for data i·1e6). A p that is
        // the nearest double to k / (n − 1) is rank k; one that is the nearest double to a decimal of up to 17 places is
        // ranked from that decimal, rounded once (from 14 places m·(n − 1) passed 2^53 and was rounded twice). Percentile
        // forms its rank the same way, so the two agree where P = 100p is a decimal of up to 15 places.
        private static double Rank(double p, int last)
        {
            double plain = p * last, k = Math.Round(plain);
            if (k / last == p) return k;
            return Decimal(p, out BigInteger m, out int places) ? Ratio(m * last, BigInteger.Pow(10, places)) : plain;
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
    }
}
