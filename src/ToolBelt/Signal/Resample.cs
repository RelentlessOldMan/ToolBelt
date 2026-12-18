// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Numerics;

namespace ToolBelt.Signal
{
    /// <summary>
    /// Sample-rate conversion by linear interpolation, plus integer decimation with an anti-alias
    /// pre-average. Linear resampling is cheap and phase-linear — the right default when the signal is
    /// already comfortably oversampled; for aggressive downsampling, pre-filter first.
    /// </summary>
    public static class Resample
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
        /// Resamples <paramref name="samples"/> to exactly <paramref name="newLength"/> points by linear
        /// interpolation, holding the endpoints fixed. Each point is the exact interpolation rounded once (ties to even).
        /// </summary>
        public static double[] Linear(double[] samples, int newLength)
        {
            if (samples is null) throw new ArgumentNullException(nameof(samples));
            // Past Array.MaxLength the result threw OutOfMemoryException ("array dimensions exceeded").
            if (newLength < 1 || newLength > ArrayMaxLength) throw new ArgumentOutOfRangeException(nameof(newLength), newLength, "New length must be 1 to Array.MaxLength (0x7FFFFFC7; 0x7FEFFFFF on .NET Framework).");
            if (samples.Length == 0) throw new ArgumentException("Input must be non-empty.", nameof(samples));

            var result = new double[newLength];
            if (samples.Length == 1 || newLength == 1)
            {
                for (int i = 0; i < newLength; i++) result[i] = samples[0];
                return result;
            }

            // The position i·(L − 1)/(N − 1) in integers, whole part and remainder: i times a rounded scale missed input
            // points (3 to 99 points put output 49 a few ulps before input 1, interpolated, and NaN from a NaN input 0).
            double inv = 1.0 / (newLength - 1);
            for (int i = 0; i < newLength; i++)
            {
                long num = (long)i * (samples.Length - 1);
                int lo = (int)(num / (newLength - 1));
                // The last point is the last input: i·scale can round just below it ([0, 1] to 50 points ended at
                // 0.9999999999999999, and [NaN, 1] at NaN).
                if (lo >= samples.Length - 1 || i == newLength - 1) { result[i] = samples[samples.Length - 1]; continue; }
                long rem = num % (newLength - 1);
                // On an input point, take it as is: 0 × a NaN or ∞ neighbour is NaN.
                result[i] = rem == 0 ? samples[lo] : Between(samples[lo], samples[lo + 1], rem, 0, 0, newLength - 1, inv, rem, 0, 1, newLength - 1);
            }
            return result;
        }

        /// <summary>
        /// Resamples from <paramref name="sourceRate"/> to <paramref name="targetRate"/> (Hz) by linear interpolation. Output
        /// sample k is at time k/<paramref name="targetRate"/>, the same start as the input; the output covers the input's
        /// duration (length round(N·target/source), a half rounded up, and at least 1), and points past the last input sample
        /// hold its value. Each point is the exact interpolation at the exact position rounded once (ties to even).
        /// </summary>
        public static double[] ToRate(double[] samples, double sourceRate, double targetRate)
        {
            if (samples is null) throw new ArgumentNullException(nameof(samples));
            if (!(sourceRate > 0) || double.IsInfinity(sourceRate)) throw new ArgumentOutOfRangeException(nameof(sourceRate), sourceRate, "Source rate must be positive and finite.");
            if (!(targetRate > 0) || double.IsInfinity(targetRate)) throw new ArgumentOutOfRangeException(nameof(targetRate), targetRate, "Target rate must be positive and finite.");
            if (samples.Length == 0) throw new ArgumentException("Input must be non-empty.", nameof(samples));
            // Halves went to even: 5 samples halved gave 2 and 7 gave 4.
            double length = Math.Round(samples.Length * (targetRate / sourceRate), MidpointRounding.AwayFromZero);
            // N·(t/s) rounded the ratio first, so a length near a half went the wrong way (1269 samples from 7.8 to 11.7 gave
            // 1904, though the binary rates put N·t/s just under 1903.5): the estimate is corrected against the exact halves
            // 2N·t = (2L ± 1)·s.
            if (length < 4294967296.0)
            {
                long l = (long)length, twoN = 2L * samples.Length;
                while (l > 0 && CompareProducts(targetRate, twoN, sourceRate, 2 * l - 1) < 0) l--;
                while (CompareProducts(targetRate, twoN, sourceRate, 2 * l + 1) >= 0) l++;
                length = l;
            }
            // Past Array.MaxLength (not int.MaxValue) the result threw OutOfMemoryException.
            if (!(length <= ArrayMaxLength)) throw new ArgumentOutOfRangeException(nameof(targetRate), targetRate, "The resampled signal would be longer than Array.MaxLength (0x7FFFFFC7; 0x7FEFFFFF on .NET Framework).");
            int newLength = Math.Max(1, (int)length);

            // Not Linear(samples, newLength): that pins both endpoints, which stretches the spacing away from the target rate.
            // Output i is at i·source/target input samples: input lo plus the fraction w/target, w = i·source − lo·target,
            // worked with the rates scaled so the larger is in [1, 2) (their ratio is under 2^32 wherever a position is
            // inside the record).
            // (2^1072 for rates near 2^-1074 is past PowerOfTwo's range: Times splits it, and takes a subnormal rate whole.)
            double step = sourceRate / targetRate;
            int scale = -Exponent(Math.Max(sourceRate, targetRate));
            double s1 = Times(sourceRate, scale), t1 = Times(targetRate, scale), inv1 = 1 / t1;
            var result = new double[newLength];
            int last = samples.Length - 1;
            result[0] = samples[0];
            for (int i = 1; i < newLength; i++)
            {
                double scaled = i * sourceRate;
                double pos = double.IsInfinity(scaled) ? i * step : scaled / targetRate; // step = ∞ made 0·∞ = NaN, then an index out of range
                if (!(pos < last + 1.0)) { result[i] = samples[last]; continue; }
                // pos is rounded twice (the product's and the quotient's), so its whole part can be one off the true one:
                // output 1122 of s to 2s Hz came out 560.9999999999999, so input 561 (or a NaN there) was missed though the
                // output sits on it. The signs of w and of w − target settle it, exactly where they are close.
                int lo = (int)pos, side = 1;
                double wh, wl, we, frac = pos - lo;
                // pos is within 2^-51 of the true position, under 2^31: a fraction this far inside (0, 1) is on the right side.
                if (frac > 1E-6 && frac < 1 - 1E-6) Offset(i, lo, s1, t1, out wh, out wl, out we);
                else while (true)
                {
                    Offset(i, lo, s1, t1, out wh, out wl, out we);
                    side = Sign(wh, wl, we);
                    if (side == Doubt) side = -CompareProducts(targetRate, lo, sourceRate, i);
                    if (side < 0) { lo--; continue; }
                    double beyond = wh - t1;                                // rounded: its error goes in the bound
                    int over = Sign(beyond, wl, we + Math.Abs(beyond) * 2.2204460492503131E-16);
                    if (over == Doubt) over = -CompareProducts(targetRate, lo + 1L, sourceRate, i);
                    if (over >= 0) { lo++; continue; }
                    break;
                }
                if (lo >= last) result[i] = samples[last];
                else result[i] = side == 0 ? samples[lo] : Between(samples[lo], samples[lo + 1], wh, wl, we, t1, inv1, i, lo, sourceRate, targetRate);
            }
            return result;
        }

        private const double Down32 = 1.0 / 4294967296.0, Up32 = 4294967296.0;

        /// <summary>
        /// Downsamples by an integer <paramref name="factor"/>, averaging each block of
        /// <paramref name="factor"/> samples first to suppress aliasing. The result has
        /// <c>samples.Length / factor</c> samples: a trailing partial block (the last <c>Length % factor</c> samples) is
        /// dropped, not averaged short (SciPy's <c>decimate</c> keeps ⌈n/q⌉ samples).
        /// </summary>
        public static double[] Decimate(double[] samples, int factor)
        {
            if (samples is null) throw new ArgumentNullException(nameof(samples));
            if (factor < 1) throw new ArgumentOutOfRangeException(nameof(factor), factor, "Factor must be at least 1.");
            if (factor == 1) return (double[])samples.Clone();

            int outLen = samples.Length / factor;
            var result = new double[outLen];
            for (int i = 0; i < outLen; i++)
            {
                bool finite = true;
                for (int j = 0; j < factor && finite; j++)
                {
                    double x = samples[i * factor + j];
                    finite = !double.IsInfinity(x) && !double.IsNaN(x);
                }
                // A finite block is averaged exactly, rounded once (settled in doubles when that is certain). A plain sum
                // with a correction pass was a few ulps off on ordinary blocks ([1, 0.1, 0, 0, −1] by 5 gave
                // 0.020000000000000018) and up to 2^20 off where members cancelled to just above the 2^-20 of their
                // magnitude that sent a block exact, so the same block gave different means at different scales (overflow
                // sent it exact too). Before that: a sum that overflowed was retried scaled by 2^-32, which lost a small
                // member's low bits; x/factor summed rounded every term (three double.MaxValue samples gave ∞); members
                // that cancelled left the small ones' sum to rounding ([1e16, 1e16, 1, −1e16, −1e16] by 5 gave 0 for 0.2).
                if (finite) { result[i] = Mean(samples, i * factor, factor); continue; }
                // With an infinite or NaN sample, the scaled sum gives its ∞ or NaN.
                double sum = 0;
                for (int j = 0; j < factor; j++) sum += samples[i * factor + j] * Down32;
                result[i] = sum / factor * Up32;
            }
            return result;
        }

        // Between a and b at the fraction f = w/t, w = i·s − lo·t = wh + wl within we (0 < f < 1; i, lo under 2^31; s and
        // t in [2^-33, 2), or s = 1 and t under 2^31), a + (b − a)·f rounded once. A plain a + (b − a)·f rounded f, the product and the sum: about one
        // output in five was an ulp off, and near a zero crossing the result was off by more than itself (Linear([0.1,
        // −0.5], 7)[1] was 1.39e-17 for 4.63e-18). The value is worked in double-double with a bound on its error, at the
        // power of two that puts the larger end in [1, 2) (a subnormal end taken from its mantissa, as multiplying one cost a
        // microcode assist). It is kept when the bound leaves no doubt which way it rounds, and otherwise found exactly
        // (near ties, and results far smaller than the ends). rate and rateTo are s and t unscaled, for the exact path.
        // Ends that are equal, NaN or infinite are taken as before (round 375).
        private static double Between(double a, double b, double wh, double wl, double we, double t, double inv, long i, long lo, double rate, double rateTo)
        {
            // Equal ends are returned as they are (two +∞ samples gave ∞ − ∞ = NaN between them); between −0 and 0 is 0, as
            // a + (b − a)·f gives.
            if (a == b) return a + b == 0 ? a + b : a;
            if (double.IsNaN(a) || double.IsNaN(b) || double.IsInfinity(a) || double.IsInfinity(b))
            {
                double f = (wh + wl) / t, d = b - a;
                return double.IsInfinity(d) ? a * (1 - f) + b * f : a + d * f;
            }
            // f = fh + fl, within fe.
            double fh = wh / t;
            TwoProduct(fh, t, out double m, out double me);
            double rem = (wh - m - me) + wl;                                // wh − fh·t is exact; adding wl rounds
            double fl = rem * inv;                                          // inv = 1/t rounded: fl within 2.0001 ulps
            double fe = (Math.Abs(fl) * 4.4408920985006262E-16 + (we == 0 ? 0 : we / t)) * (1 + 1E-15);
            if (Math.Abs(a) < 1E290 && Math.Abs(b) < 1E290)
            {
                // Most outputs: c = a + (b − a)·f in doubles, and its distance from the value, res, worked to a bound e far
                // under c's ulp. c is the value rounded once when res stays inside c's rounding cell by more than e. Every
                // step is inside the normal range (1e290: Dekker's split on netstandard2.0 multiplies by 2^27) but for
                // products of small terms, each off by at most 2^-1075, in the last term of e.
                TwoSum(b, -a, out double dh0, out double dl0);
                TwoProduct(dh0, fh, out double p0, out double pe0);
                TwoSum(a, p0, out double c0, out double ce);
                double x0 = dh0 * fl, y0 = dl0 * fh, res0 = (ce + pe0) + (x0 + y0);
                double c1 = c0 + res0, step0 = c0 - c1, res = step0 + res0;    // the low parts can carry c0 an ulp
                double e0 = 4.4408920985006262E-16 * (Math.Abs(ce) + Math.Abs(pe0) + Math.Abs(x0) + Math.Abs(y0) + Math.Abs(res0)
                    + Math.Abs(step0) + Math.Abs(res)) + Math.Abs(dl0) * (Math.Abs(fl) + fe) + Math.Abs(dh0) * fe + 1.0E-320;
                c0 = c1;
                double ac0 = Math.Abs(c0);
                if (ac0 > 1E-290)
                {
                    double half0 = (ac0 - BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(ac0) - 1)) * 0.5;
                    if (Math.Abs(res) * (1 + 1E-15) + e0 < half0) return c0;
                }
            }

            int k = -Exponent(Math.Max(Math.Abs(a), Math.Abs(b)));
            double a1 = Times(a, k), b1 = Times(b, k);                      // the larger exact; the smaller within 2^-1075
            TwoSum(b1, -a1, out double dh, out double dl);
            TwoProduct(dh, fh, out double p, out double pe);
            TwoSum(a1, p, out double vh, out double ve);
            TwoProduct(dh, fl, out double x, out double xe);
            TwoProduct(dl, fh, out double y, out double ye);
            TwoSum(ve, pe, out double s1, out double r1);
            TwoSum(s1, x, out double s2, out double r2);
            TwoSum(s2, y, out double s3, out double r3);
            TwoSum(r1, r2, out double q1, out double z1);
            TwoSum(q1, r3, out double q2, out double z2);
            TwoSum(q2, xe, out double q3, out double z3);
            TwoSum(q3, ye, out double rest, out double z4);
            TwoSum(s3, rest, out double vl, out double z5);
            // vh + vl is the value but for z1..z5 (exact), dl·fl and f's error, and a few units of 2^-1074 where a step
            // could have underflowed. Where every one is 0, c below is the value rounded once, ties included; Tie settles
            // the exact ties f's error leaves in doubt. A tie between doubles is common (records on a grid, f a fraction
            // like 41/80): for 44100 to 48000 Hz one output in 18, and every one went exact, each 4 µs.
            double err = (Math.Abs(z1) + Math.Abs(z2) + Math.Abs(z3) + Math.Abs(z4) + Math.Abs(z5) + Math.Abs(dl * fl)
                + (Math.Abs(dh) + Math.Abs(dl)) * fe) * (1 + 4.4408920985006262E-16);
            if (Tiny(a, a1) || Tiny(b, b1) || Tiny(dh, dh) || Tiny(dl, dl)) err += 8.6516952031207368E-320;
            double c = vh + vl;
            if (c != 0 && Exponent(Math.Abs(c)) - k >= -1022)
            {
                // A normal result, c·2^-k: kept when the error leaves it inside c's rounding cell (the half gap below |c|,
                // the narrower one).
                double ac = Math.Abs(c);
                double half = (ac - BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(ac) - 1)) * 0.5;
                double off = (vh - c) + vl;
                if (err == 0 || Math.Abs(off) * (1 + 1E-15) + err < half) return Times(c, -k);
                if (!Tiny(a, a1) && !Tiny(b, b1) && Tie(c, vh, vl, err, a1, b1, rate, rateTo, out double even)) return Times(even, -k);
            }
            else if (k - 1074 >= -1022)
            {
                // A subnormal result: a whole number of units of 2^-1074 (2^(k − 1074) here), built from its bits.
                double g = PowerOfTwo(k - 1074);
                long n = RoundUnits(Math.Abs(c) / g);
                double cand = c < 0 ? -(n * g) : n * g;
                double off = (vh - cand) + vl;
                // A result that rounds to 0 takes the value's sign, which the bound must settle too (an exact 0 is +0).
                int sign = n != 0 ? Math.Sign(c) : Sign(vh, vl, err);
                if ((sign == 1 || sign == -1) && Math.Abs(off) * (1 + 1E-15) + err < g * 0.5)
                    return BitConverter.Int64BitsToDouble(sign < 0 ? n | long.MinValue : n);
            }
            return ExactBetween(a, b, i, lo, rate, rateTo);
        }

        // Whether the value, within err of vh + vl and near the midpoint between c and its neighbour toward it, is that
        // midpoint exactly; r is then the even one of the two. The value v is a multiple of 2^p/odd (v·t = a1·(t − w) + b1·w,
        // the ends multiples of their lowest bit and w, t of the rates'; odd is t's odd part), the midpoint a multiple of
        // half the gap, so a nonzero difference is at least 2^min/odd: a bound under that leaves only the tie. f inexact
        // (41/80 for 44100 to 48000 Hz) leaves err nonzero though the tie is exact.
        private static bool Tie(double c, double vh, double vl, double err, double a1, double b1, double rate, double rateTo, out double r)
        {
            r = 0;
            TwoSum(vh, -c, out double u1, out double u2);
            TwoSum(u1, vl, out double oh, out double ol1);
            double ol = ol1 + u2;                                           // vh + vl − c = oh + ol, but for ol's rounding
            if (oh == 0) return false;
            long bits = BitConverter.DoubleToInt64Bits(c);
            double n = BitConverter.Int64BitsToDouble(bits + ((oh > 0) == (c > 0) ? 1 : -1));
            double hd = (n - c) * 0.5;                                      // exact: adjacent normals
            double dist = Math.Abs((oh - hd) + ol);                         // oh − hd exact where they are close
            int g = Math.Min(a1 != 0 ? LowBit(a1) : int.MaxValue, b1 != 0 ? LowBit(b1) : int.MaxValue);
            int lt = LowBit(rateTo), unit = Math.Min(g + Math.Min(LowBit(rate) - lt, 0), Exponent(Math.Abs(hd)));
            if (unit < -1000) return false;
            double odd = Times(rateTo, -lt);
            if (!(dist * (1 + 1E-15) + Math.Abs(ol) * 2.3E-16 + err < PowerOfTwo(unit) / odd * 0.999)) return false;
            r = (bits & 1) == 0 ? c : n;
            return true;
        }

        // The place of x's lowest set bit (x finite, nonzero).
        private static int LowBit(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int e = (int)(bits >> 52) & 0x7FF;
            long m = bits & 0xFFFFFFFFFFFFFL;
            if (e != 0) m |= 1L << 52; else e = 1;
            int place = e - 1075;
            for (; (m & 1) == 0; m >>= 1) place++;
            return place;
        }

        // x nonzero and its scaled value under 2^-700 (0 included, where it underflowed): the scaling or a product with it
        // could have rounded.
        private static bool Tiny(double x, double scaled) => x != 0 && Math.Abs(scaled) < 1.9055595316456977E-211;

        // w = i·s − lo·t as wh + wl, within we (i, lo under 2^31; s, t as Between takes them, so each product and its error
        // are exact as doubles).
        private static void Offset(long i, long lo, double s, double t, out double wh, out double wl, out double we)
        {
            TwoProduct(i, s, out double ph, out double pl);
            TwoProduct(lo, t, out double qh, out double ql);
            TwoSum(ph, -qh, out double h1, out double e1);
            TwoSum(h1, pl, out double h2, out double e2);
            TwoSum(h2, -ql, out wh, out double e3);
            wl = (e1 + e2) + e3;
            we = (Math.Abs(e1) + Math.Abs(e2) + Math.Abs(e3)) * 4.4408920985006262E-16;
        }

        // The sign of h + l, given within e: Doubt when e leaves it in doubt. With e = 0 it is h + l's own sign (a sum of two
        // doubles rounds to 0 only when it is exactly 0), l the larger part included.
        private static int Sign(double h, double l, double e)
        {
            if (h - Math.Abs(l) - e > 0) return 1;
            if (h + Math.Abs(l) + e < 0) return -1;
            return e == 0 ? Math.Sign(h + l) : Doubt;
        }

        private const int Doubt = 2;

        // a + (b − a)·w/t, w = i·s − lo·t, rounded once: [a·(t − w) + b·w]/t in integers.
        private static double ExactBetween(double a, double b, long i, long lo, double s, double t)
        {
            var (ms, es) = Decompose(s);
            var (mt, et) = Decompose(t);
            int f = Math.Min(es, et);
            BigInteger bs = new BigInteger(ms) << (es - f), bt = new BigInteger(mt) << (et - f);
            BigInteger w = i * bs - lo * bt;
            var (ma, ea) = Decompose(a);
            var (mb, eb) = Decompose(b);
            int e = Math.Min(ea, eb);
            BigInteger num = (new BigInteger(ma) << (ea - e)) * (bt - w) + (new BigInteger(mb) << (eb - e)) * w;
            if (num.IsZero) return 0;
            BigInteger n = BigInteger.Abs(num);
            int shift = Math.Max(0, BitLength(bt) - BitLength(n)) + 66;   // the bits past 66 folded into a sticky last bit
            BigInteger q = BigInteger.DivRem(n << shift, bt, out BigInteger r);
            if (!r.IsZero) q |= BigInteger.One;
            double v = ToDouble(q, e - shift);
            return num.Sign < 0 ? -v : v;
        }

        // m·2^e (m > 0) rounded once to the nearest double (ties to even), subnormals included.
        private static double ToDouble(BigInteger m, int e)
        {
            int top = BitLength(m) + e - 1;                                 // the exponent of the leading bit
            if (top > 1023) return double.PositiveInfinity;
            int ulp = Math.Max(top - 52, -1074), shift = ulp - e;
            BigInteger q;
            if (shift <= 0) q = m << -shift;
            else
            {
                q = m >> shift;
                BigInteger rest = m - (q << shift), half = BigInteger.One << (shift - 1);
                if (rest > half || (rest == half && !q.IsEven)) q++;
            }
            return (double)q * PowerOfTwo(ulp);                             // q ≤ 2^53: exact
        }

        private static int BitLength(BigInteger v)
        {
            byte[] bytes = v.ToByteArray();                                 // little-endian two's complement; v > 0 here
            int top = bytes.Length - 1;
            while (top > 0 && bytes[top] == 0) top--;
            int bits = top * 8;
            for (int x = bytes[top]; x != 0; x >>= 1) bits++;
            return bits;
        }

        // The exponent of x's leading bit (x > 0 finite), subnormals included.
        private static int Exponent(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int e = (int)(bits >> 52) & 0x7FF;
            if (e != 0) return e - 1023;
            int n = -1075;
            for (long m = bits & 0xFFFFFFFFFFFFFL; m != 0; m >>= 1) n++;
            return n;
        }

        // 2^e for −1074 ≤ e ≤ 1023.
        private static double PowerOfTwo(int e) =>
            BitConverter.Int64BitsToDouble(e >= -1022 ? (long)(e + 1023) << 52 : 1L << (e + 1074));

        // x·2^k, exact when the result is normal; a subnormal x is taken from its mantissa.
        private static double Times(double x, int k)
        {
            if (x == 0) return x;
            if (Math.Abs(x) < 2.2250738585072014E-308)
            {
                long bits = BitConverter.DoubleToInt64Bits(x), mantissa = bits & 0xFFFFFFFFFFFFFL;
                double m = bits < 0 ? -mantissa : mantissa;
                if (k - 1074 >= -1022) return m * PowerOfTwo(k - 1074);
                return k - 52 >= -1074 ? m * PowerOfTwo(-1022) * PowerOfTwo(k - 52) : m * 0.0;
            }
            return k >= -1022 && k <= 1023 ? x * PowerOfTwo(k) : x * PowerOfTwo(k / 2) * PowerOfTwo(k - k / 2);
        }

        private static void TwoSum(double x, double y, out double s, out double e)
        {
            s = x + y;
            double z = s - x;
            e = (x - (s - z)) + (y - z);
        }

        // x·y = p + e exactly, for x·y and its halves well inside the normal range.
        private static void TwoProduct(double x, double y, out double p, out double e)
        {
            p = x * y;
#if NETSTANDARD2_0
            const double Split = 134217729.0;                               // 2^27 + 1
            double t = Split * x, xh = t - (t - x), xl = x - xh;
            t = Split * y;
            double yh = t - (t - y), yl = y - yh;
            e = ((xh * yh - p) + xh * yl + xl * yh) + xl * yl;
#else
            e = Math.FusedMultiplyAdd(x, y, -p);
#endif
        }

        private static readonly double Up = Math.Pow(2, 600), Down = Math.Pow(2, -600);
        // The sign of x·a − y·b, exactly (x, y finite and ≥ 0; a, b ≥ 0). Each product is under 2^116, so it is compared as a
        // 128-bit integer: as BigIntegers, resampling at an equal or whole-ratio rate (every output on an input point) took
        // 20 times as long as at a rate a hair off.
        private static int CompareProducts(double x, long a, double y, long b)
        {
            var (mx, ex) = Decompose(x);
            var (my, ey) = Decompose(y);
            Multiply((ulong)mx, (ulong)a, out ulong ph, out ulong pl);
            Multiply((ulong)my, (ulong)b, out ulong qh, out ulong ql);
            bool pz = (ph | pl) == 0, qz = (qh | ql) == 0;
            if (pz || qz) return pz && qz ? 0 : pz ? -1 : 1;
            int tp = BitLength(ph, pl) + ex, tq = BitLength(qh, ql) + ey;   // one past each product's leading bit
            if (tp != tq) return tp < tq ? -1 : 1;
            // With the leading bits level, the one with the larger exponent shifts up to the other's, still under 2^128.
            if (ex > ey) ShiftLeft(ref ph, ref pl, ex - ey);
            else if (ey > ex) ShiftLeft(ref qh, ref ql, ey - ex);
            if (ph != qh) return ph < qh ? -1 : 1;
            return pl == ql ? 0 : pl < ql ? -1 : 1;
        }

        // x·y as a 128-bit integer.
        private static void Multiply(ulong x, ulong y, out ulong high, out ulong low)
        {
            ulong x0 = x & 0xFFFFFFFF, x1 = x >> 32, y0 = y & 0xFFFFFFFF, y1 = y >> 32;
            ulong p00 = x0 * y0, p01 = x0 * y1, p10 = x1 * y0, p11 = x1 * y1;
            ulong middle = (p00 >> 32) + (p01 & 0xFFFFFFFF) + (p10 & 0xFFFFFFFF);
            low = (middle << 32) | (p00 & 0xFFFFFFFF);
            high = p11 + (p01 >> 32) + (p10 >> 32) + (middle >> 32);
        }

        private static int BitLength(ulong high, ulong low)
        {
            int n = 0;
            if (high != 0) { n = 64; low = high; }
            for (; low != 0; low >>= 1) n++;
            return n;
        }

        private static void ShiftLeft(ref ulong high, ref ulong low, int by)
        {
            if (by >= 64) { high = low << (by - 64); low = 0; }
            else { high = (high << by) | (low >> (64 - by)); low <<= by; }
        }

        // The mean of samples[start .. start + count) rounded once: settled in doubles when that is certain, otherwise exactly.
        private static double Mean(double[] samples, int start, int count)
        {
            // A block under 2^-900 skips the plain try, whose mean is under 2^-900 too and never kept: worked on subnormal
            // samples, every step of it cost a microcode assist (as did scaling them up), and blocks near 1e-310 took 5
            // times as long as near 1e-300. The peak takes only comparisons.
            double mean = 0, peak = Peak(samples, start, count);
            bool tiny = !(peak >= 1.1830521861667747E-271);                // 2^-900
            if (peak < 2.2250738585072014E-308 && count <= 2048) return SubnormalMean(samples, start, count);   // 2^-1022
            // A block past 2^300 whose peak is past 2^990/count is tried at the largest power of two that brings the peak (so
            // the mean) to half that or under, when every sample stays normal and exact there. A mean past 2^990/count
            // failed the plain try and went exact (by 2, blocks near 1e300 took 2.5 times as long as near 1e297, by 16 3.2
            // times). A fixed 2^-64, tried only when every sample was at or above 2^-958, still sent blocks with samples
            // near 1e-290 exact (8 to 13 times as long), though 2^-10 was enough for them by 2.
            if (peak > 2.0370359763344861E+90)                              // 2^300
            {
                double room = 1.0463951242053392E+298 / count / peak;       // 2^990 / count / peak, at least 2^-65
                if (room < 2)
                {
                    double scale = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(room) & 0x7FF0000000000000L) * 0.5;
                    if (Least(samples, start, count) * scale >= 2.2250738585072014E-308   // 2^-1022
                        && (TryMean(samples, start, count, scale, out mean) || TryExactMidpoint(samples, start, count, scale, out mean)))
                        return mean / scale;                                // exact: a normal mean, a power of two
                }
            }
            if (!tiny && TryMean(samples, start, count, 1, out mean)) return mean;
            // A mean exactly on a midpoint never clears TryMean's bound: by 2, a third of the blocks of random samples went
            // exact (11 times as long as by 3). Where every step is exact, the midpoint is decided in doubles.
            // A mean below 2^-900 is settled at 2^600 times the samples (exact), when it scales back to a normal double
            // exactly: every block of tiny samples went exact, 14 times as long as samples near 1.
            if (!tiny && Math.Abs(mean) >= 1.1830521861667747E-271)         // 2^-900
            {
                if (TryExactMidpoint(samples, start, count, 1, out double tie)) return tie;
            }
            else if (TryMean(samples, start, count, Up, out mean) || TryExactMidpoint(samples, start, count, Up, out mean))
                return ScaleDown(mean);                                     // on the subnormal grid: exact
            return ExactMean(samples, start, count);
        }

        // The mean of a block of subnormal samples (and zeros), worked in whole units of 2^-1074: their sum is exact in a
        // long (each under 2^52, at most 2^11 of them), and the quotient rounds once, ties to even, its bits the result's.
        // By 2, half of the means of samples near 1e-310 fall on a midpoint of the grid and went to TryExactMidpoint: 2.3
        // times as long as samples near 1 (round 371). −0 only for a block of −0 alone; a negative mean that rounds to 0
        // is −0, as ExactMean gives.
        private static double SubnormalMean(double[] samples, int start, int count)
        {
            long sum = 0;
            bool negativeZeros = true;
            for (int j = 0; j < count; j++)
            {
                long bits = BitConverter.DoubleToInt64Bits(samples[start + j]), mantissa = bits & 0xFFFFFFFFFFFFFL;
                sum += bits < 0 ? -mantissa : mantissa;
                if (bits != long.MinValue) negativeZeros = false;
            }
            if (sum == 0) return negativeZeros ? -0.0 : 0.0;
            long units = Math.Abs(sum), q = units / count, r = units - q * count;
            if (2 * r > count || (2 * r == count && (q & 1) != 0)) q++;
            return BitConverter.Int64BitsToDouble(sum < 0 ? q | long.MinValue : q);
        }

        // The smallest nonzero |sample| in the block (double.MaxValue if none).
        private static double Least(double[] samples, int start, int count)
        {
            double least = double.MaxValue;
            for (int j = 0; j < count; j++)
            {
                double a = Math.Abs(samples[start + j]);
                if (a != 0 && a < least) least = a;
            }
            return least;
        }

        // The largest |sample| in the block, NaN not counted.
        private static double Peak(double[] samples, int start, int count)
        {
            double peak = 0;
            for (int j = 0; j < count; j++)
            {
                double a = Math.Abs(samples[start + j]);
                if (a > peak) peak = a;
            }
            return peak;
        }

        // x·2^600, exactly: a subnormal x is taken from its integer mantissa, as multiplying one cost a microcode assist,
        // 30 times a normal multiplication.
        private static double ScaleUp(double x)
        {
            if (!(Math.Abs(x) < 2.2250738585072014e-308) || x == 0) return x * Up;   // NaN and ∞ too
            long bits = BitConverter.DoubleToInt64Bits(x), mantissa = bits & 0xFFFFFFFFFFFFFL;
            return (bits < 0 ? -mantissa : mantissa) * UpEpsilon;
        }

        // x·2^-600 rounded once (half to even; exact for x a multiple of 2^-474): a subnormal result is built from its bits,
        // as the multiplication cost an assist. Bits under 2^53 count units of 2^-1074 straight through 2^-1022.
        private static double ScaleDown(double x)
        {
            if (!(Math.Abs(x) < 1.7210290925524478E-127) || x == 0) return x * Down;   // 1.86·2^-422, under 2^-421
            long units = RoundUnits(Math.Abs(x) / UpEpsilon);              // the quotient exact, under 2^53
            return BitConverter.Int64BitsToDouble(x < 0 ? units | long.MinValue : units);
        }

        // u (0 ≤ u < 2^53) to the nearest whole number, half to even. Math.Round alone isn't: on .NET Framework it is
        // floor(u + 0.5) less 1 on an odd tie, and 0.5000000000000001 + 0.5 rounds to 1, so it gave 0 (round 374). The
        // nearest is never under u − 0.5 (exact from 0.5 to 2^52), so a result under it is that miss.
        private static long RoundUnits(double u)
        {
            long whole = (long)Math.Round(u);
            return whole < u - 0.5 ? whole + 1 : whole;
        }

        private static readonly double UpEpsilon = Math.Pow(2, -474);     // 2^-1074 times 2^600

        // The sum is taken with every addition's error kept (TwoSum) and the errors summed with a bound on their rounding;
        // then q = sum / count is checked by splitting q·count exactly into a double and its error (Dekker): q is kept when
        // the sum minus q·count is further than the bounds from half of count's gap around q (q's neighbours are tried
        // next). Only a mean near a midpoint, or outside 2^-900 to 2^990, is left to the exact sum.
        // The samples are taken times scale, a power of two that leaves them exact. mean is left at the first q tried when
        // it is not settled, for the caller to see its size.
        private static bool TryMean(double[] samples, int start, int count, double scale, out double mean)
        {
            mean = 0;
            double s = -0.0, c = 0, d = 0, size = 0;                         // from −0: a sum of −0 entries is −0 ([−0] gave +0)
            for (int j = 0; j < count; j++)
            {
                double x = scale == 1 ? samples[start + j] : scale > 1 ? ScaleUp(samples[start + j]) : samples[start + j] * scale, sum = s + x, v = sum - s, e = (s - (sum - v)) + (x - v);
                s = sum;
                double c1 = c + e, v1 = c1 - c, e1 = (c - (c1 - v1)) + (e - v1);
                c = c1;
                d += e1;
                size += Math.Abs(e1);
            }
            if (double.IsInfinity(s) || double.IsNaN(s) || double.IsInfinity(c) || double.IsNaN(c)) return false;
            // The errors are summed with their own errors kept too: summed plainly, the bound (count roundings, each a part
            // of the errors' total) grew as the square of the length, and blocks of 2^26 went exact, as did [2^60, 1, …, 1,
            // −2^60] at any length.
            double bound = size * count * 4.4408920985006262e-16;            // count roundings of d, each under 2^-53 of size
            double m = count, q = (s + (c + d)) / m;
            mean = q;
            if (q == 0)
            {
                // every error 0, so d is: the bound alone underflowed to 0 for a subnormal error ([−ε, −1e20, 1, −1, 1e20]
                // gave +0, its −ε kept only in d)
                if (!(s == 0 && c == 0 && size == 0)) return false;
                mean = s;                                                   // exactly 0, signed as the sum is
                return true;
            }
            // Scaled up, a mean under 2^-422 is subnormal once scaled back: it is rounded to the multiples of scale·2^-1074
            // (2^-474 at 2^600), the grid there, which is even up to 2^-421. Such means were never kept, and every block of
            // samples near 1e-310 went exact, 8 to 16 times as long as near 1e-300.
            double quantum = 0;
            if (scale > 1 && Math.Abs(q) < 1.7210290925524478E-127)
            {
                quantum = UpEpsilon;                                        // scale is 2^600 here
                q = Math.Round(q / quantum) * quantum;                      // q/quantum is exact and under 2^52
            }
            const double Split = 134217729.0;                               // 2^27 + 1
            double t = Split * m, mh = t - (t - m), ml = m - mh, limit = 1.0463951242053392E+298 / m;   // 2^990 / count
            for (int step = 0; step < 4; step++)
            {
                double aq = Math.Abs(q);
                if (quantum == 0 && !(aq >= 1.1830521861667747E-271 && aq <= limit)) return false;   // 2^-900
                t = Split * q;
                double p = q * m, qh = t - (t - q), ql = q - qh;
                double pe = ((qh * mh - p) + qh * ml + ql * mh) + ql * ml;  // q·count = p + pe exactly
                double h = s - p, v = h - s, he = (s - (h - v)) + (-p - v); // s − p = h + he exactly
                // h and c first: they cancel when the errors carry the mean, and four roundings each under 2^-53 of their
                // results are then small (a rounding charged at |c| sent [2^60, 1, …, 1, −2^60] exact)
                double hc = h + c, residual = hc + ((he - pe) + d);
                double error = bound + (Math.Abs(hc) + Math.Abs(he) + Math.Abs(pe) + Math.Abs(d) + Math.Abs(residual)) * 4.4408920985006262e-16;
                long bits = BitConverter.DoubleToInt64Bits(q);
                double gap = Math.Abs(BitConverter.Int64BitsToDouble(bits + 1) - q);  // the gap away from 0
                if ((bits & 0xFFFFFFFFFFFFFL) == 0) gap *= 0.5;             // at a power of two (normal here) the gap towards 0 is half
                if (quantum != 0) gap = quantum;
                if (Math.Abs(residual) + error < 0.5 * m * gap * (1 - 1.0 / (1 << 20)))
                {
                    if (q != 0) { mean = q; return true; }
                    if (!(Math.Abs(residual) > error)) return false;        // 0 takes the sum's sign, so that must be certain
                    mean = residual < 0 ? -0.0 : 0.0;
                    return true;
                }
                // the sum lies past q's midpoint towards the residual's side (or too near it to tell)
                if (quantum != 0) q += residual > 0 ? quantum : -quantum;
                else q = BitConverter.Int64BitsToDouble(bits + ((residual > 0) == (q > 0) ? 1 : -1));
            }
            return false;
        }

        // TryMean's sum and check with every rounding confirmed to be 0 (each TwoSum's error), so the residual sum − q·count
        // is exact and is compared with half of count's gap towards it exactly: a midpoint rounds to the even neighbour. The
        // samples are taken times scale, as there.
        private static bool TryExactMidpoint(double[] samples, int start, int count, double scale, out double mean)
        {
            mean = 0;
            double s = 0, c = 0;
            for (int j = 0; j < count; j++)
            {
                double x = scale == 1 ? samples[start + j] : scale > 1 ? ScaleUp(samples[start + j]) : samples[start + j] * scale, sum = s + x, v = sum - s, e = (s - (sum - v)) + (x - v);
                s = sum;
                if (!AddExact(ref c, e)) return false;
            }
            if (double.IsInfinity(s) || double.IsNaN(s)) return false;
            double m = count, q = (s + c) / m;
            // On the subnormal grid as in TryMean (a subnormal mean on a midpoint went exact: by 2, half of the blocks of
            // samples near 1e-310), its ties to the even multiple, and a 0 signed as the sum is.
            double quantum = 0;
            if (scale > 1 && Math.Abs(q) < 1.7210290925524478E-127)
            {
                quantum = UpEpsilon;                                        // scale is 2^600 here
                q = Math.Round(q / quantum) * quantum;                      // q/quantum is exact and under 2^52
            }
            const double Split = 134217729.0;                               // 2^27 + 1
            double t = Split * m, mh = t - (t - m), ml = m - mh, limit = 1.0463951242053392E+298 / m;   // 2^990 / count
            for (int step = 0; step < 4; step++)
            {
                double aq = Math.Abs(q);
                if (quantum != 0)
                {
                    if (!GridMidpoint(s, c, m, mh, ml, ref q, quantum, out bool settled)) return false;
                    if (settled) { mean = q; return true; }
                    continue;
                }
                if (!(aq >= 1.1830521861667747E-271 && aq <= limit)) return false;   // 2^-900
                t = Split * q;
                double p = q * m, qh = t - (t - q), ql = q - qh;
                double pe = ((qh * mh - p) + qh * ml + ql * mh) + ql * ml;  // q·count = p + pe exactly
                double h = s - p, v = h - s, he = (s - (h - v)) + (-p - v); // s − p = h + he exactly
                double rest = he;
                if (!AddExact(ref rest, -pe) || !AddExact(ref rest, c) || !AddExact(ref rest, h)) return false;
                if (rest == 0) { mean = q; return true; }
                long bits = BitConverter.DoubleToInt64Bits(q);
                bool away = (rest > 0) == (q > 0);
                double half = 0.5 * m * Math.Abs(BitConverter.Int64BitsToDouble(bits + (away ? 1 : -1)) - q);   // exact
                double r = Math.Abs(rest);
                if (r < half || (r == half && (bits & 1) == 0)) { mean = q; return true; }
                q = BitConverter.Int64BitsToDouble(bits + (away ? 1 : -1));
                if (r == half) { mean = q; return true; }                   // the even neighbour
            }
            return false;
        }

        // One step of TryExactMidpoint on the grid of multiples of quantum: whether the residual was exact; settled when q
        // (left as the answer, a 0 signed as the sum is) is the rounded mean, otherwise q is moved to the neighbour.
        private static bool GridMidpoint(double s, double c, double m, double mh, double ml, ref double q, double quantum, out bool settled)
        {
            settled = false;
            const double Split = 134217729.0;                               // 2^27 + 1
            double t = Split * q, p = q * m, qh = t - (t - q), ql = q - qh;
            double pe = ((qh * mh - p) + qh * ml + ql * mh) + ql * ml;      // q·count = p + pe exactly
            double h = s - p, v = h - s, he = (s - (h - v)) + (-p - v);     // s − p = h + he exactly
            double rest = he;
            if (!AddExact(ref rest, -pe) || !AddExact(ref rest, c) || !AddExact(ref rest, h)) return false;
            double half = 0.5 * m * quantum, r = Math.Abs(rest);            // exact
            bool even = ((long)Math.Round(Math.Abs(q) / quantum) & 1) == 0;
            if (r < half || (r == half && even))
            {
                if (q == 0) q = rest < 0 ? -0.0 : 0.0;                      // the sum is rest; exactly 0 is +0
                settled = true;
                return true;
            }
            bool wasNegative = q < 0;
            q += rest > 0 ? quantum : -quantum;
            if (r == half)                                                  // the even neighbour
            {
                if (q == 0) q = wasNegative ? -0.0 : 0.0;                   // the sum is ±half: on the side q came from
                settled = true;
            }
            return true;
        }

        // a += b, and whether that was exact.
        private static bool AddExact(ref double a, double b)
        {
            double sum = a + b, v = sum - a;
            bool exact = (a - (sum - v)) + (b - v) == 0 && !double.IsInfinity(sum);
            a = sum;
            return exact;
        }

        // The mean of samples[start .. start + count), exactly, rounded once. Summed in a fixed-point accumulator of 32-bit
        // digits whose bit 0 is 2^-1170 (96 bits below the smallest subnormal, room for the quotient), then divided by count
        // digit by digit, what the division drops folded into a sticky last bit; only the digits the block touches are
        // worked. As BigIntegers, every zero-mean block (a whole period of a sine, ±1 alternating) took 18 to 88 times as
        // long as a block that did not cancel.
        private static double ExactMean(double[] samples, int start, int count)
        {
            var digits = new long[MeanDigits];
            int lo = MeanDigits, hi = -1, pending = 0;
            for (int j = 0; j < count; j++)
            {
                var (m, e) = Decompose(samples[start + j]);
                if (m == 0) continue;
                int bit = e + 1170;                                         // at least 96
                lo = Math.Min(lo, bit >> 5);
                hi = Math.Max(hi, (bit >> 5) + 2);
                AddAt(digits, Math.Abs(m), bit, m < 0);
                if (++pending == 1 << 24) { Carry(digits, lo, hi); pending = 0; }
            }
            if (hi < 0) return 0;
            Carry(digits, lo, hi);                                          // the top digit keeps the sign
            bool negative = digits[hi] < 0;
            if (negative)
            {
                for (int i = lo; i <= hi; i++) digits[i] = -digits[i];
                Carry(digits, lo, hi);
            }
            for (; digits[hi] >> 32 != 0; hi++) { digits[hi + 1] += digits[hi] >> 32; digits[hi] &= 0xFFFFFFFFL; }
            while (hi >= lo && digits[hi] == 0) hi--;
            if (hi < lo) return 0;
            // Four digits below the top (the quotient's leading bit is at most 31 below the sum's, so 53 bits and a rounding
            // bit sit above them), or down to digit 2 (below 2^-1074's rounding bit) for a subnormal mean: the remainder is
            // then a sticky bit below the rounding bit.
            int low = Math.Min(lo, Math.Max(2, hi - 4));
            long rem = 0;
            for (int i = hi; i >= low; i--)
            {
                long current = (rem << 32) | digits[i];
                digits[i] = current / count;
                rem = current % count;
            }
            if (rem != 0) digits[low] |= 1;
            double r = Round(digits, low, hi);
            return negative ? -r : r;
        }

        private const int MeanDigits = 72;                                  // 2304 bits: samples and their carries reach 2^2130

        // Adds (or takes away) v < 2^55 at the given bit of the accumulator.
        private static void AddAt(long[] digits, long v, int bit, bool negative)
        {
            int i = bit >> 5, shift = bit & 31;
            long low = (v & (0xFFFFFFFFL >> shift)) << shift, rest = v >> (32 - shift);
            long mid = rest & 0xFFFFFFFFL, top = rest >> 32;
            if (negative) { digits[i] -= low; digits[i + 1] -= mid; digits[i + 2] -= top; }
            else { digits[i] += low; digits[i + 1] += mid; digits[i + 2] += top; }
        }

        // Leaves digits lo..hi − 1 in [0, 2^32), digit hi holding the rest and the sign.
        private static void Carry(long[] digits, int lo, int hi)
        {
            for (int i = lo; i < hi; i++)
            {
                long c = digits[i] >> 32;
                digits[i] -= c << 32;
                digits[i + 1] += c;
            }
        }

        // Digits lo..hi (each in [0, 2^32); the number they make times 2^-1170) rounded once to the nearest double, ties to
        // even, subnormals included.
        private static double Round(long[] digits, int lo, int hi)
        {
            while (hi >= lo && digits[hi] == 0) hi--;
            if (hi < lo) return 0;
            int top = 31;
            while ((digits[hi] >> top) == 0) top--;
            int lead = 32 * hi + top;                                       // the leading bit's position
            if (lead - 1170 > 1023) return double.PositiveInfinity;
            int ulp = Math.Max(lead - 52, 96);                              // 2^-1074 sits at bit 96
            int at = ulp >> 5, shift = ulp & 31;
            ulong m = ((ulong)Digit(digits, at) | (ulong)Digit(digits, at + 1) << 32) >> shift;
            if (shift > 0) m |= (ulong)Digit(digits, at + 2) << (64 - shift);
            m &= (1UL << 53) - 1;                                           // bits past the leading one are 0 already
            int half = ulp - 1, h = half >> 5;
            bool roundBit = ((digits[h] >> (half & 31)) & 1) != 0;
            bool sticky = (digits[h] & ((1L << (half & 31)) - 1)) != 0;
            for (int i = lo; i < h && !sticky; i++) sticky = digits[i] != 0;
            if (roundBit && (sticky || (m & 1) != 0)) m++;
            int e = ulp - 1170;                                             // −1074 to 971: m·2^e is exact, or ∞ past the range
            long scale = e >= -1022 ? (long)(e + 1023) << 52 : 1L << (e + 1074);
            return m * BitConverter.Int64BitsToDouble(scale);
        }

        private static long Digit(long[] digits, int i) => i < digits.Length ? digits[i] : 0;

        // x as an integer mantissa times a power of two (zero has mantissa 0).
        private static (long Mantissa, int Exponent) Decompose(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int exp = (int)((bits >> 52) & 0x7FF);
            long man = bits & 0xFFFFFFFFFFFFFL;
            if (exp == 0) exp = 1; else man |= 1L << 52;
            return (bits < 0 ? -man : man, exp - 1075);
        }
    }
}
