// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.Numerics;

namespace ToolBelt.Signal
{
    /// <summary>
    /// Locates the points where a signal crosses zero, returning fractional sample indices via linear
    /// interpolation between the straddling samples. The shared primitive underneath period, frequency and
    /// pulse-timing measurements. A run of exact zeros counts once, at its middle, and only when the signal changes sign
    /// across it (touching zero and turning back is no crossing); a run at either end of the record counts once. A record of zeros alone has no crossing.
    /// Non-finite samples are dropouts: no crossing is reported next to them. An interpolated crossing is the exact
    /// i + |a|/(|a| + |b|), rounded once.
    /// </summary>
    public static class ZeroCrossing
    {
        public static IReadOnlyList<double> Find(IReadOnlyList<double> signal)
        {
            if (signal is null) throw new ArgumentNullException(nameof(signal));
            var crossings = new List<double>();

            int n = signal.Count;
            for (int i = 0; i < n; i++)
            {
                double a = signal[i];
                if (a == 0)
                {
                    // Every zero sample used to count, so N samples of digital silence were N crossings.
                    int end = i;
                    while (end + 1 < n && signal[end + 1] == 0) end++;
                    int before = i > 0 ? Sign(signal[i - 1]) : Edge, after = end + 1 < n ? Sign(signal[end + 1]) : Edge;
                    bool crosses = before == Edge ? after is 1 or -1
                                 : after == Edge ? before is 1 or -1
                                 : before * after == -1;
                    if (crosses) crossings.Add(i + (end - i) / 2.0);
                    i = end;
                    continue;
                }
                if (i + 1 >= n) break;
                double b = signal[i + 1];
                // Opposite signs (and b not exactly zero): interpolate the crossing between i and i+1. A NaN or ∞ on either
                // side (a dropout) is no crossing.
                if (IsFinite(a) && IsFinite(b) && ((a < 0 && b > 0) || (a > 0 && b < 0)))
                    crossings.Add(Crossing(i, Math.Abs(a), Math.Abs(b)));
            }
            return crossings;
        }

        // i + A/(A + B) for A, B > 0, rounded once. i + a/(a − b) rounded a − b, the quotient and the sum: a quarter of the
        // crossings at i = 0 were an ulp off. The ratio is the same with both scaled by one power of two, so the larger is
        // taken into [1, 2) and the sum worked in double-double; a result within its error bound of a midpoint, or a ratio
        // past 2^500, is decided exactly.
        private static double Crossing(int i, double A, double B)
        {
            int e = Math.Max(Exponent(A), Exponent(B));
            double a = Scale(A, -e), b = Scale(B, -e);
            if (Math.Min(a, b) >= Tiny)
            {
                double sh = a + b, bb = sh - a, sl = (a - (sh - bb)) + (b - bb);       // a + b = sh + sl exactly
                double q = a / sh;
                TwoProduct(q, sh, out double p, out double pe);
                double c = (((a - p) - pe) - q * sl) / sh;                             // a/(a + b) ≈ q + c
                double h = i + q, hq = h - i, l = (i - (h - hq)) + (q - hq);           // i + q = h + l exactly
                double l2 = l + c, r = h + l2, t = l2 - (r - h);                       // h + l2 = r + t exactly (|h| ≥ |l2|)
                double bound = Pow2Minus50 * (Math.Abs(l) + Math.Abs(c)) + Pow2Minus95 * q;
                double half = Ulp(r) / 2;
                // below a power of two the spacing halves: those go exact
                if ((BitConverter.DoubleToInt64Bits(r) & 0xFFFFFFFFFFFFFL) != 0 && Math.Abs(Math.Abs(t) - half) > bound)
                    return r;
            }
            // ((i + 1)·A + i·B)/(A + B), in units of 2^-1074
            BigInteger ea = Exact(A), eb = Exact(B), num = (i + 1) * ea + i * eb, den = ea + eb;
            int k = Math.Max(0, BitLength(den) - BitLength(num)) + 66;
            BigInteger quo = BigInteger.DivRem(num << k, den, out BigInteger rem);
            if (!rem.IsZero) quo |= BigInteger.One;
            return ToDouble(quo, -k);
        }

        private static readonly double Tiny = Math.Pow(2, -500), Pow2Minus50 = Math.Pow(2, -50), Pow2Minus95 = Math.Pow(2, -95);

        // The unbiased exponent of the leading bit of a positive finite x.
        private static int Exponent(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int exp = (int)(bits >> 52);
            if (exp != 0) return exp - 1023;
            int top = 63;
            while ((bits >> top) == 0) top--;
            return top - 1074;
        }

        // x·2^k in two steps, so neither factor overflows or underflows (k is in [−1023, 1074], each half normal). The
        // factors are built from their bits: Math.Pow took most of a crossing's time, an integer or PCM signal 2.5 to 3
        // times as long per crossing as one whose exponent is 0 (round 372).
        private static double Scale(double x, int k)
        {
            int k1 = k / 2;
            return x * PowerOfTwo(k1) * PowerOfTwo(k - k1);
        }

        private static double PowerOfTwo(int e) => BitConverter.Int64BitsToDouble((long)(e + 1023) << 52);

        // The spacing of doubles at a positive normal r.
        private static double Ulp(double r) => BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(r) + 1) - r;

        // x·y = p + e exactly (Dekker's TwoProduct by Veltkamp splitting), for operands well inside the range.
        private static void TwoProduct(double x, double y, out double p, out double e)
        {
            const double Split = 134217729.0;                                           // 2^27 + 1
            p = x * y;
            double t = Split * x, xh = t - (t - x), xl = x - xh;
            t = Split * y;
            double yh = t - (t - y), yl = y - yh;
            e = ((xh * yh - p) + xh * yl + xl * yh) + xl * yl;
        }

        // A positive finite x in units of 2^-1074, exactly.
        private static BigInteger Exact(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int exp = (int)(bits >> 52);
            long man = bits & 0xFFFFFFFFFFFFFL;
            if (exp == 0) exp = 1; else man |= 1L << 52;
            return new BigInteger(man) << (exp - 1);
        }

        private static int BitLength(BigInteger m)
        {
            byte[] bytes = m.ToByteArray();
            int bits = (bytes.Length - 1) * 8;
            for (int t = bytes[bytes.Length - 1]; t != 0; t >>= 1) bits++;
            return bits;
        }

        // m·2^e (m > 0) rounded once to the nearest double, ties to even, subnormals included.
        private static double ToDouble(BigInteger m, int e)
        {
            int top = BitLength(m) + e - 1;
            if (top > 1023) return double.PositiveInfinity;
            int ulp = Math.Max(top - 52, -1074), shift = ulp - e;
            BigInteger q;
            if (shift <= 0) q = m << -shift;
            else
            {
                q = m >> shift;
                BigInteger rem = m - (q << shift), half = BigInteger.One << (shift - 1);
                if (rem > half || (rem == half && !q.IsEven)) q++;
            }
            return (double)q * Math.Pow(2, ulp);
        }

        // Sign gives 1 or −1 for a finite non-zero value and 0 for a dropout (NaN or ∞); Edge is "beyond the record".
        private const int Edge = 2;

        private static int Sign(double v) => !IsFinite(v) ? 0 : v > 0 ? 1 : -1;

        private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
    }
}
