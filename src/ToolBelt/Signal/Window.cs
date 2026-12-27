// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.Numerics;

namespace ToolBelt.Signal
{
    /// <summary>The tapering window applied before a transform to suppress spectral leakage.</summary>
    public enum WindowType
    {
        /// <summary>No taper (a boxcar). Best frequency resolution, worst leakage.</summary>
        Rectangular,
        /// <summary>Raised cosine. The sensible default for general spectral work.</summary>
        Hann,
        /// <summary>Raised cosine with a non-zero pedestal; lower first side-lobe than Hann.</summary>
        Hamming,
        /// <summary>Three-term cosine; strong side-lobe suppression.</summary>
        Blackman,
        /// <summary>Four-term cosine; ~92 dB side-lobe attenuation.</summary>
        BlackmanHarris,
        /// <summary>Five-term; near-flat main lobe for accurate amplitude estimation.</summary>
        FlatTop,
    }

    /// <summary>
    /// Tapering windows and the correction factors that go with them. Coefficients use the symmetric
    /// (N−1 denominator) definition, matching NumPy/MATLAB and the usual reference tables.
    /// </summary>
    public static class Window
    {
#if NETSTANDARD2_0
        // .NET Framework caps an array of elements wider than a byte at 0x7FEFFFFF; Array.MaxLength (0x7FFFFFC7) is .NET's.
        // A length between passed the check there and threw OutOfMemoryException.
        private static readonly int ArrayMaxLength = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription
            .StartsWith(".NET Framework", StringComparison.Ordinal) ? 0x7FEFFFFF : 0x7FFFFFC7;
#else
        private const int ArrayMaxLength = 0x7FFFFFC7;   // Array.MaxLength
#endif

        /// <summary>Builds a window of the given length.</summary>
        public static double[] Create(WindowType type, int length)
        {
            // Past Array.MaxLength the window threw OutOfMemoryException ("array dimensions exceeded").
            if (length <= 0 || length > ArrayMaxLength) throw new ArgumentOutOfRangeException(nameof(length), length, "Length must be 1 to Array.MaxLength (0x7FFFFFC7; 0x7FEFFFFF on .NET Framework).");
            if (!Enum.IsDefined(typeof(WindowType), type)) throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown window type.");
            var w = new double[length];
            if (length == 1) { w[0] = 1.0; return w; }

            // The first half, mirrored: computed across the whole length, w[n] and w[N-1-n] differed in the last bits at almost
            // every N from 4 on (cos x against cos(2 pi - x)), where the symmetric definition makes them equal.
            double denom = length - 1;
            for (int n = 0; n <= (length - 1) / 2; n++)
            {
                double x = 2.0 * Math.PI * n / denom;
                w[n] = type switch
                {
                    WindowType.Rectangular => 1.0,
                    WindowType.Hann => 0.5 - 0.5 * Math.Cos(x),
                    WindowType.Hamming => 0.54 - 0.46 * Math.Cos(x),
                    WindowType.Blackman => 0.42 - 0.5 * Math.Cos(x) + 0.08 * Math.Cos(2 * x),
                    WindowType.BlackmanHarris =>
                        0.35875 - 0.48829 * Math.Cos(x) + 0.14128 * Math.Cos(2 * x) - 0.01168 * Math.Cos(3 * x),
                    WindowType.FlatTop =>
                        0.21557895 - 0.41663158 * Math.Cos(x) + 0.277263158 * Math.Cos(2 * x)
                        - 0.083578947 * Math.Cos(3 * x) + 0.006947368 * Math.Cos(4 * x),
                    _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown window type."),
                };
                w[length - 1 - n] = w[n];
            }
            return w;
        }

        /// <summary>Returns <paramref name="samples"/> multiplied element-wise by the window.</summary>
        public static double[] Apply(IReadOnlyList<double> samples, WindowType type)
        {
            if (samples is null) throw new ArgumentNullException(nameof(samples));
            if (samples.Count == 0) return Array.Empty<double>();   // Create(type, 0) threw, naming "length"
            // Past Array.MaxLength Create threw too, naming its own "length".
            if (samples.Count > ArrayMaxLength) throw new ArgumentException($"The signal has {samples.Count} samples, more than Array.MaxLength (0x7FFFFFC7; 0x7FEFFFFF on .NET Framework) holds.", nameof(samples));
            var w = Create(type, samples.Count);
            var result = new double[samples.Count];
            for (int i = 0; i < samples.Count; i++) result[i] = samples[i] * w[i];
            return result;
        }

        /// <summary>Multiplies <paramref name="samples"/> element-wise by <paramref name="window"/> in place-free fashion.</summary>
        public static double[] Apply(IReadOnlyList<double> samples, double[] window)
        {
            if (samples is null) throw new ArgumentNullException(nameof(samples));
            if (window is null) throw new ArgumentNullException(nameof(window));
            if (samples.Count != window.Length)
                throw new ArgumentException("Sample and window lengths differ.", nameof(window));
            var result = new double[samples.Count];
            for (int i = 0; i < samples.Count; i++) result[i] = samples[i] * window[i];
            return result;
        }

        /// <summary>
        /// Coherent gain: the mean of the window. Amplitude estimates from a windowed transform must be
        /// divided by this to undo the taper's attenuation of a coherent tone.
        /// </summary>
        public static double CoherentGain(double[] window)
        {
            if (window is null) throw new ArgumentNullException(nameof(window));
            if (window.Length == 0) throw new ArgumentException("Window is empty.", nameof(window));
            // Divided once at the end: divided entry by entry, subnormal windows underflowed ([ε, ε] gave 0). Only a plain
            // sum that overflows divides each entry first.
            RequireFinite(window);
            // The mean rounded once: the compensated sum rounded and then divided rounded twice (Hann of 5 sums to 2 − 2^-53,
            // and gave 0.4 for 0.39999999999999997; one window in eight was an ulp off). Settled in doubles when that is
            // certain, a tiny window 2^600 up; otherwise exactly: each entry divided by n rounded on its own ([M, M, −M,
            // −M⁻, 0] gave 4.99e291 for 3.99e291), and scaled by 2^-k first a small entry was rounded away ([M, M, −M, −M,
            // 3ε] gave 0 for ε).
            // A window far from 1 is worked 2^600 up or down first: the plain try failed for a mean past 2^990/n (Hann times
            // 1e300 went exact, 47 times as long as at 1), and below 2^-300 its errors were subnormal, each a microcode
            // assist (Hann times 1e-300 took 11.5 times as long). Down only when every entry stays exact (at or above 2^-422),
            // or else 2^64 down when every entry is at or above 2^-958: one entry under 2^-422 sent the window exact, 50 times
            // as long. A mean settled as exactly 0 is kept too: it went exact (37 times as long for a zero-sum window under 2^-300).
            double peak = 0, least = double.MaxValue;
            foreach (double w in window)
            {
                double a = Math.Abs(w);
                if (a > peak) peak = a;
                if (a != 0 && a < least) least = a;
            }
            double mean;
            if (peak != 0 && peak < 4.9090934652977266E-91)                 // 2^-300 (all zeros keep the plain sum's sign)
            {
                // every entry subnormal: so is the mean, settled on its own grid (worked 2^600 up, each entry was a microcode
                // assist and the window then went exact, 26 times as long as one whose mean is normal, round 372)
                if (peak < 2.2250738585072014E-308 && TryMean(window, 0, out mean)) return mean;   // 2^-1022
                if (TryMean(window, Up, out mean) && (mean == 0 || Math.Abs(mean) >= 1.7210290925524478E-127))
                    return mean * Down;                                     // 2^-422 times 2^-600 is 2^-1022: exact
                // a subnormal mean is settled on its own grid, in units of 2^-1074
                if (Math.Abs(mean) < 1.8465957235571472E-127 && TryMean(window, 0, out mean)) return mean;   // 2^-421
                return ExactMean(window, window.Length, 0);
            }
            if (peak > 2.0370359763344861E+90)                              // 2^300
            {
                // An entry under 2^-422 rounds when scaled down, by at most half of 2^-1074 there: charged to the bound. It
                // was left to the 2^-64 try, and under 2^-958 to the exact sum, 70 times as long (Hann times 1e300 with one
                // entry of 1e-300, round 372).
                if (TryMean(window, Down, out mean, least >= 1.7210290925524478E-127 ? 0 : window.Length * double.Epsilon))
                    return mean * Up;                                       // normal there, so exact here
                if (least >= 4.1045368012983762E-289 && TryMean(window, 5.421010862427522E-20, out mean))   // 2^-958; 2^-64
                    return mean * 18446744073709551616.0;                   // 2^64
            }
            if (TryMean(window, 1, out mean)) return mean;
            if (Math.Abs(mean) < 1.1830521861667747E-271 && Math.Abs(mean) >= 1.1125369292536007E-308 && TryMean(window, Up, out mean) && (mean == 0 || Math.Abs(mean) >= 1.7210290925524478E-127))
                return mean * Down;                                         // 2^-422 times 2^-600 is 2^-1022: exact
            return ExactMean(window, window.Length, 0);
        }

        private static readonly double Up = Math.Pow(2, 600), Down = Math.Pow(2, -600);

        // The sum is taken with every addition's error kept (TwoSum) and the errors summed with a bound on their rounding;
        // then q = sum / n is checked by splitting q·n exactly into a double and its error (Dekker): q is kept when the sum
        // minus q·n is further than the bounds from half of n's gap around q (q's neighbours are tried next). Only a mean
        // near a midpoint, or outside 2^-900 to 2^990/n, is left to the exact sum. The entries are taken times scale, a
        // power of two that leaves them exact, or within slack in all of the rounded sum; at scale 1 subnormal entries are
        // left out, their sizes in the bound. mean is left at the first q tried when it is not settled, for the caller to
        // see its size. A scale of 0 takes the entries in units of 2^-1074 (a
        // subnormal one from its mantissa) and settles a subnormal mean on that grid, the mean itself returned.
        private static bool TryMean(double[] window, double scale, out double mean, double slack = 0)
        {
            bool whole = scale == 0;
            mean = 0;
            int count = window.Length;
            double s = -0.0, c = 0, d = 0, size = 0, tiny = 0, tinySum = 0;  // from −0: a sum of −0 entries is −0 ([−0] gave +0)
            for (int j = 0; j <= count; j++)
            {
                double x;
                if (j == count)
                {
                    // The subnormal entries left out are added once, exactly while their sizes sum under 2^53 units (so every
                    // partial sum was exact): in the bound, a mean they carried could never be settled, and a normal window
                    // cancelling to a subnormal mean went exact, 2.2 to 2.8 times as long (round 388).
                    if (!(tiny != 0 && tiny < 9007199254740992.0)) break;   // 2^53
                    x = tinySum * double.Epsilon;
                    tiny = 0;
                }
                else
                {
                    double w = window[j];
                    // At scale 1 a subnormal entry is left out and its size, in units of 2^-1074 from its mantissa, goes into
                    // the bound: each one was a microcode assist in every sum it entered, and a window with a subnormal tail
                    // took 5 to 8.5 times as long as with the tail 2^80 up (round 379). Their total is a sum of whole numbers,
                    // within count·2^-53 of itself relatively.
                    if (scale == 1 && Math.Abs(w) < 2.2250738585072014E-308 && w != 0)   // 2^-1022
                    {
                        long bits = BitConverter.DoubleToInt64Bits(w), units = bits & 0xFFFFFFFFFFFFFL;
                        tiny += units;
                        tinySum += bits < 0 ? -units : units;
                        continue;
                    }
                    x = whole ? InUnits(w) : scale == Up ? ScaleUp(w) : w * scale;
                }
                double sum = s + x, v = sum - s, e = (s - (sum - v)) + (x - v);
                s = sum;
                double c1 = c + e, v1 = c1 - c, e1 = (c - (c1 - v1)) + (e - v1);
                c = c1;
                d += e1;
                size += Math.Abs(e1);
            }
            if (double.IsInfinity(s) || double.IsNaN(s) || double.IsInfinity(c) || double.IsNaN(c)) return false;
            // The errors are summed with their own errors kept too: summed plainly, the bound (count roundings, each a part
            // of the errors' total) grew as the square of the length, and every window near 2^26 or longer went exact (Hann of
            // 2^26 + 1 took 5.9 s for 0.09 s), as did [2^60, 1, …, 1, −2^60] at any length.
            if (tiny != 0) slack += tiny * (1 + count * 2.2204460492503131e-16) * double.Epsilon + double.Epsilon;   // rounded up
            double bound = size * count * 4.4408920985006262e-16 + slack;    // count roundings of d, each under 2^-53 of size
            double m = count, q = (s + (c + d)) / m;
            mean = q;
            if (whole) return TryUnits(s, c, d, bound, m, Math.Round(q), out mean);
            if (q == 0)
            {
                // every error 0, so d is: the bound alone underflowed to 0 for a subnormal error ([−ε, −1e20, 1, −1, 1e20]
                // gave +0, its −ε kept only in d)
                if (!(s == 0 && c == 0 && size == 0 && slack == 0)) return false;   // and nothing rounded away by the scaling
                mean = s;                                                   // exactly 0, signed as the sum is
                return true;
            }
            const double Split = 134217729.0;                               // 2^27 + 1
            double t = Split * m, mh = t - (t - m), ml = m - mh, limit = 1.0463951242053392E+298 / m;   // 2^990 / n
            for (int step = 0; step < 4; step++)
            {
                double aq = Math.Abs(q);
                // At scale 1 a mean under 2^-900 is settled too, subnormal ones on their own grid: every double is a multiple of
                // 2^-1074 and n a whole number, so each product and sum here is one, exact when it is subnormal, and Dekker's
                // split stays exact. Scaled, the mean would be rounded on the wrong grid.
                if (!(aq >= (scale == 1 ? double.Epsilon : 1.1830521861667747E-271) && aq <= limit)) return false;   // 2^-900
                t = Split * q;
                double p = q * m, qh = t - (t - q), ql = q - qh;
                double pe = ((qh * mh - p) + qh * ml + ql * mh) + ql * ml;  // q·n = p + pe exactly
                double h = s - p, v = h - s, he = (s - (h - v)) + (-p - v); // s − p = h + he exactly
                // h and c first: they cancel when the errors carry the mean, and four roundings each under 2^-53 of their
                // results are then small (a rounding charged at |c| sent [2^60, 1, …, 1, −2^60] exact)
                double hc = h + c, residual = hc + ((he - pe) + d);
                double error = bound + (Math.Abs(hc) + Math.Abs(he) + Math.Abs(pe) + Math.Abs(d) + Math.Abs(residual)) * 4.4408920985006262e-16;
                long bits = BitConverter.DoubleToInt64Bits(q);
                double gap = Math.Abs(BitConverter.Int64BitsToDouble(bits + 1) - q);  // the gap away from 0
                if ((bits & 0xFFFFFFFFFFFFFL) == 0) gap *= 0.5;             // at a power of two (normal here) the gap towards 0 is half
                if (Math.Abs(residual) + error < 0.5 * m * gap * (1 - 1.0 / (1 << 20))) { mean = q; return true; }
                // the sum lies past q's midpoint towards the residual's side (or too near it to tell)
                q = BitConverter.Int64BitsToDouble(bits + ((residual > 0) == (q > 0) ? 1 : -1));
            }
            return false;
        }

        // x·2^1074, exactly (x under 2^-300): a subnormal x is its mantissa, times a power of two it was a microcode assist.
        private static double InUnits(double x)
        {
            if (!(Math.Abs(x) < 2.2250738585072014E-308)) return x * Up * 4.877732109868738E+142;    // 2^-1022; 2^474
            long bits = BitConverter.DoubleToInt64Bits(x), mantissa = bits & 0xFFFFFFFFFFFFFL;
            return bits < 0 ? -mantissa : mantissa;
        }

        // x·2^600, exactly, a subnormal x from its mantissa.
        private static double ScaleUp(double x)
        {
            if (!(Math.Abs(x) < 2.2250738585072014E-308) || x == 0) return x * Up;   // 2^-1022
            long bits = BitConverter.DoubleToInt64Bits(x), mantissa = bits & 0xFFFFFFFFFFFFFL;
            return (bits < 0 ? -mantissa : mantissa) * 2.0501330894674953E-143;        // 2^-474
        }

        // The sum s + c + d (within bound) over m, in units of 2^-1074, rounded to a whole number q (half to even) when the
        // residual's distance from half of m is clear of the bound, and returned as the subnormal q·2^-1074, signed as the
        // sum is; false for a mean of 2^-1022 or more, or one too near a midpoint.
        private static bool TryUnits(double s, double c, double d, double bound, double m, double q, out double mean)
        {
            mean = 0;
            const double Split = 134217729.0;                               // 2^27 + 1
            double t = Split * m, mh = t - (t - m), ml = m - mh;
            for (int step = 0; step < 4; step++)
            {
                if (!(Math.Abs(q) <= 4503599627370496.0)) return false;     // 2^52: past 2^-1022
                t = Split * q;
                double p = q * m, qh = t - (t - q), ql = q - qh;
                double pe = ((qh * mh - p) + qh * ml + ql * mh) + ql * ml;  // q·m = p + pe exactly
                double h = s - p, v = h - s, he = (s - (h - v)) + (-p - v); // s − p = h + he exactly
                double hc = h + c, residual = hc + ((he - pe) + d);
                double error = bound + (Math.Abs(hc) + Math.Abs(he) + Math.Abs(pe) + Math.Abs(d) + Math.Abs(residual)) * 4.4408920985006262e-16;
                if (Math.Abs(residual) + error < 0.5 * m * (1 - 1.0 / (1 << 20)))
                {
                    // q = 0 takes the sum's sign: the sum is a whole number, +0 only when exactly 0, as the exact mean is
                    double r = BitConverter.Int64BitsToDouble((long)Math.Abs(q));
                    mean = q < 0 || (q == 0 && residual < 0) ? -r : r;
                    return true;
                }
                q += residual > 0 ? 1 : -1;
            }
            return false;
        }

        // The sum of finite values divided by divisor, times 2^shift, exactly, rounded once.
        private static double ExactMean(double[] values, int divisor, int shift)
        {
            BigInteger sum = ExactSum(values);
            if (sum.IsZero) return 0;
            const int e0 = -1074;
            // 64 bits past the sum's, with what the division drops folded into a sticky last bit, so ToDouble rounds once.
            BigInteger q = BigInteger.DivRem(BigInteger.Abs(sum) << 96, divisor, out BigInteger rem);
            if (!rem.IsZero) q |= BigInteger.One;
            double r = ToDouble(q, e0 - 96 + shift);
            return sum.Sign < 0 ? -r : r;
        }

        // The exact sum of finite values as m·2^exponent, m in [1, 2] rounded once to 53 bits (2 when it rounds up), or 0.
        private static double ExactSignificand(double[] values, out int exponent)
        {
            exponent = 0;
            BigInteger sum = ExactSum(values);
            if (sum.IsZero) return 0;
            const int e0 = -1074;
            BigInteger a = BigInteger.Abs(sum);
            byte[] bytes = a.ToByteArray();
            int bits = (bytes.Length - 1) * 8;
            for (int t = bytes[bytes.Length - 1]; t != 0; t >>= 1) bits++;
            exponent = e0 + bits - 1;
            double r = ToDouble(a, 1 - bits);                               // the leading bit at 2^0
            return sum.Sign < 0 ? -r : r;
        }

        // The exact sum of finite values in units of 2^-1074. Each mantissa is added into 32-bit digits held in longs, carried
        // only at the end: a BigInteger shifted and added per entry took 200 to 460 ns an entry, and every window whose mean
        // is subnormal but whose entries are not went there (normal entries that cancel to 3ε took 38 times as long as with a
        // normal mean, round 373). A digit takes under 2^32 from each entry, so int.MaxValue entries stay under 2^63.
        private static BigInteger ExactSum(double[] values)
        {
            var digits = new long[68];                                      // 2^2176: past 2^1024 · 2^1074 · 2^31
            foreach (double v in values)
            {
                long bits = BitConverter.DoubleToInt64Bits(v);
                int exp = (int)((bits >> 52) & 0x7FF);
                ulong man = (ulong)(bits & 0xFFFFFFFFFFFFFL);
                if (exp == 0) { if (man == 0) continue; exp = 1; } else man |= 1UL << 52;
                int at = exp - 1, k = at >> 5, off = at & 31;               // the mantissa's lowest bit is 2^(at − 1074)
                ulong low = (man << off) & 0xFFFFFFFFUL, high = man >> (32 - off);
                long d0 = (long)low, d1 = (long)(high & 0xFFFFFFFFUL), d2 = (long)(high >> 32);
                if (bits < 0) { digits[k] -= d0; digits[k + 1] -= d1; digits[k + 2] -= d2; }
                else { digits[k] += d0; digits[k + 1] += d1; digits[k + 2] += d2; }
            }
            var bytes = new byte[digits.Length * 4 + 8];
            long carry = 0;
            for (int k = 0; k < digits.Length; k++)
            {
                long t = digits[k] + carry;
                uint digit = (uint)(t & 0xFFFFFFFFL);
                carry = t >> 32;                                            // floor: the digit is t's low 32 bits, unsigned
                unchecked { bytes[4 * k] = (byte)digit; bytes[4 * k + 1] = (byte)(digit >> 8); bytes[4 * k + 2] = (byte)(digit >> 16); bytes[4 * k + 3] = (byte)(digit >> 24); }
            }
            for (int b = 0; b < 8; b++) bytes[digits.Length * 4 + b] = unchecked((byte)(carry >> (8 * b)));   // two's complement, the sign
            return new BigInteger(bytes);
        }

        // m·2^e (m ≥ 0) rounded once to the nearest double (ties to even), subnormals included.
        private static double ToDouble(BigInteger m, int e)
        {
            if (m.IsZero) return 0;
            byte[] bytes = m.ToByteArray();
            int bits = (bytes.Length - 1) * 8;
            for (int t = bytes[bytes.Length - 1]; t != 0; t >>= 1) bits++;
            int top = bits + e - 1;                                         // the exponent of the leading bit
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
            return (double)q * Math.Pow(2, ulp);                            // q ≤ 2^53: exact, or ∞ past the range
        }


        // Σ v·scale, compensated (Neumaier): a plain sum lost a cancelling window's result ([1, 1, −(1 − 2^-53) ×2, 0]
        // summed to 2^-53 for 2^-52, so the gain was half and the bandwidth 4× off). The compensation's own sum rounds too
        // (within about n·2^-106 of Σ|v|), so the result is kept only above n·2^-40 of Σ|v|, where that is under 2^-13 of
        // its ulp; below, or when the sum overflows, NaN asks for the exact sum: [2^200, 2^100, 1, −2^100, −2^200] summed
        // to 0, so its gain was 0 and its bandwidth threw.
        private static double Sum(double[] window, double scale)
        {
            double s = 0, c = 0, magnitude = 0;
            foreach (var v in window)
            {
                // A subnormal from its mantissa (round 374); at scale 1 taken as it is: times 1 was an assist (round 376).
                double x = scale == 1 ? v : scale == Up ? ScaleUp(v) : v * scale, t = s + x;
                if (double.IsInfinity(t)) return double.NaN;
                c += Math.Abs(s) >= Math.Abs(x) ? (s - t) + x : (x - t) + s;
                s = t;
                magnitude += Math.Abs(x);
            }
            double r = s + c;
            return Math.Abs(r) > window.Length * 9.094947017729282E-13 * magnitude ? r : double.NaN;   // 2^-40
        }

        private static double SumOfSquares(double[] window, double scale)
        {
            double s = 0, c = 0, skip = 1.4916681462400413E-154 / scale;    // 2^-511, unscaled
            foreach (var v in window)
            {
                // A square under 2^-1022 (scaled) is skipped: the caller's scale leaves the largest square at least 2^-400, so n
                // of them move the sum by under 2^-591 of it, and each was an assist (a subnormal, or a normal entry whose
                // square underflowed): a window with a subnormal tail took 12 times as long as with the tail 2^80 up (round
                // 375), one with a tail near 2^-530 7 times (round 376).
                if (Math.Abs(v) < skip) continue;
                double u = scale == 1 ? v : scale == Up ? ScaleUp(v) : v * scale, x = u * u, t = s + x;
                c += s >= x ? (s - t) + x : (x - t) + s;
                s = t;
            }
            return s + c;
        }

        /// <summary>
        /// Equivalent noise bandwidth (in bins): the width of the ideal rectangular filter passing the same
        /// noise power. Power-spectral-density estimates are divided by this to become density-correct.
        /// </summary>
        public static double EquivalentNoiseBandwidth(double[] window)
        {
            if (window is null) throw new ArgumentNullException(nameof(window));
            if (window.Length == 0) throw new ArgumentException("Window is empty.", nameof(window));
            // Scaled so that neither sum overflows (n·u² stays below 2^991), by a power of two, which is exact: divided by the
            // largest entry, every other entry rounded. An all-zero window has no bandwidth (it was 0/0 = NaN).
            RequireFinite(window);
            double max = 0;
            foreach (var v in window) max = Math.Max(max, Math.Abs(v));
            if (max == 0) throw new ArgumentException("The window is all zeros.", nameof(window));
            // Up, a subnormal entry is taken from its mantissa: times 2^600 each was a microcode assist, and a window times
            // 2^-1040 took 16 times as long as at 1 (round 374).
            // Up from under 2^-200 (not 2^-480), so the largest square is at least 2^-400 at every scale (SumOfSquares).
            double scale = max > 3.1217485503159922e144 ? Math.Pow(2, -600) : max < 6.2230152778611417E-61 ? Math.Pow(2, 600) : 1;   // 2^480, 2^-200
            double sum = Sum(window, scale), sumSq = SumOfSquares(window, scale), m;
            int e;
            // A cancelling window's sum can be tiny, and its square underflowed: [2^-30, −2^-30, 2^-540] gave ∞ for 6.7e307.
            // The sum is taken as m·2^e with m in [1, 2] (exact, or rounded once), and 2^-2e applied last: the bandwidth is at
            // least 1, so only an overflow to ∞ can round there. The exact sum is never made a double: scaled by 2^-600 it
            // underflowed to 0 ([2^500, −2^500, 2^-500] was refused as summing to zero, for ∞).
            if (double.IsNaN(sum))
            {
                m = ExactSignificand(window, out e);
                e += scale == 1 ? 0 : scale > 1 ? 600 : -600;
            }
            else
            {
                e = Exponent(sum);
                m = TimesPow2(sum, -e);
            }
            if (m == 0) throw new ArgumentException("The window sums to zero.", nameof(window));
            return TimesPow2(window.Length * sumSq / (m * m), -2 * e);
        }

        // x·2^k, in steps of at most 2^±1000 (each exact while the result stays normal; stops at ∞).
        private static double TimesPow2(double x, int k)
        {
            while (k != 0 && !double.IsInfinity(x))
            {
                int step = Math.Max(-1000, Math.Min(1000, k));
                x *= BitConverter.Int64BitsToDouble((long)(step + 1023) << 52);
                k -= step;
            }
            return x;
        }

        // floor(log2 |x|) of a finite nonzero x, subnormals included.
        private static int Exponent(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x) & long.MaxValue;
            int exp = (int)(bits >> 52);
            if (exp != 0) return exp - 1023;
            int e = -1024;
            for (long man = bits & 0xFFFFFFFFFFFFFL; man != 0; man >>= 1) e++;
            return e - 51;
        }

        // An entry of ∞ or NaN gave NaN, where every other unusable window is refused.
        private static void RequireFinite(double[] window)
        {
            for (int i = 0; i < window.Length; i++)
                if (double.IsNaN(window[i]) || double.IsInfinity(window[i]))
                    throw new ArgumentException($"Window[{i}] is {window[i]}; entries must be finite.", nameof(window));
        }
    }
}
