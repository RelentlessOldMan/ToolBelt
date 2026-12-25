// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Numerics;

namespace ToolBelt.Signal
{
    /// <summary>
    /// One-sided spectra derived from a full FFT of a real signal. "One-sided" folds the negative
    /// frequencies onto the positive half, so a pure cosine of amplitude A reads A in the amplitude
    /// spectrum (rather than being split into two half-height mirror images).
    /// </summary>
    public static class Spectrum
    {
        /// <summary>
        /// One-sided amplitude spectrum, length <c>N/2 + 1</c>. Scaled so a coherent tone at a bin center
        /// reads its physical amplitude: DC and Nyquist by |X[k]|/N, all interior bins by 2·|X[k]|/N.
        /// </summary>
        public static double[] Amplitude(Complex[] fft)
        {
            if (fft is null) throw new ArgumentNullException(nameof(fft));
            if (fft.Length == 0) throw new ArgumentException("Spectrum is empty.", nameof(fft));

            int n = fft.Length;
            int bins = n / 2 + 1;
            var result = new double[bins];
            for (int k = 0; k < bins; k++)
            {
                bool edge = k == 0 || (n % 2 == 0 && k == n / 2);
                // Divided by N or N/2 (both exact), so the magnitude rounds once: multiplying by a rounded 1/N gave
                // 0.30000000000000004 for |X| = 3 at N = 10, and an exact tie among subnormals rounded the wrong way.
                double divisor = edge ? n : n * 0.5;
                // A bin whose parts are both below 2^-900 rounded its magnitude on the subnormal grid and then again when
                // divided ((ε, ε) at N = 4 gave 0 for 0.707ε, so ε): its magnitude is taken scaled by 2^600 (exact) and divided
                // by divisor·2^600 (exact too). A subnormal amplitude is then the magnitude in units of ε rounded to an
                // integer, which rounded twice still when the magnitude's own rounding put it on a midpoint ((2^27 + 1)ε, ε)
                // at N = 4 gave 67108864ε for 67108865ε): a near-midpoint is settled exactly.
                Complex z = fft[k];
                if (Math.Abs(z.Real) < Tiny && Math.Abs(z.Imaginary) < Tiny)
                {
                    // a subnormal part is scaled up from its mantissa: times 2^600 it was a microcode assist (round 372)
                    double re = ScaleUp(z.Real), im = ScaleUp(z.Imaginary);
                    double scaled = new Complex(re, im).Magnitude;
                    double units = scaled * Units / divisor;                 // |z|/divisor in units of ε, a few ulps off
                    // under 2^52 (the subnormal range), with 64 to spare: units is a few ulps off, and a subnormal amplitude it
                    // put at 2^52 was rounded twice on the plain path ((26901887015300ε, 4503519278533920ε) gave 2^-1022 for
                    // 2^-1022 − ε, round 373). The grid is ε on both sides of 2^-1022, so the next 64 units round the same way.
                    result[k] = units < 4503599627370560.0                   // 2^52 + 64
                        ? SubnormalAmplitude(re, im, divisor, units)
                        : scaled / (divisor * Up);
                    continue;
                }
                double magnitude = Magnitude(fft[k]);
                // A bin of (Max, Max) has a magnitude past double.MaxValue but an amplitude that fits: halve the parts first.
                if (double.IsInfinity(magnitude) && !double.IsInfinity(fft[k].Real) && !double.IsInfinity(fft[k].Imaginary))
                    result[k] = new Complex(fft[k].Real / 2, fft[k].Imaginary / 2).Magnitude / (divisor * 0.5);
                else result[k] = magnitude / divisor;
            }
            return result;
        }

        /// <summary>
        /// One-sided power spectrum, length <c>N/2 + 1</c>: the square of <see cref="Amplitude"/> taken exactly, |X[k]|²/N² at
        /// DC and Nyquist and 4·|X[k]|²/N² inside, rounded once.
        /// </summary>
        public static double[] Power(Complex[] fft)
        {
            if (fft is null) throw new ArgumentNullException(nameof(fft));
            if (fft.Length == 0) throw new ArgumentException("Spectrum is empty.", nameof(fft));

            int n = fft.Length;
            var result = new double[n / 2 + 1];
            double[]? scratch = null;                                       // TieSign's expansion, made at the first tie
            for (int k = 0; k < result.Length; k++)
            {
                bool edge = k == 0 || (n % 2 == 0 && k == n / 2);
                // Squaring the rounded amplitude rounded twice: X0 = 1 at N = 10 gave 0.010000000000000002 for 0.01, and 45%
                // of random integer bins were an ulp off.
                double re = fft[k].Real, im = fft[k].Imaginary;
                if (double.IsNaN(re) || double.IsNaN(im) || double.IsInfinity(re) || double.IsInfinity(im))
                {
                    double amplitude = Magnitude(fft[k]);
                    result[k] = amplitude * amplitude;                      // ∞ or NaN, as the amplitude is
                }
                else if (re == 0 && im == 0) result[k] = 0;
                else result[k] = PowerOf(re, im, n, edge, ref scratch);
            }
            return result;
        }

        // (re² + im²)/d² rounded once, d = n at the edges and n/2 inside: the parts taken to a peak in [1, 2) by a power of two,
        // the sum of squares and its quotient by d² worked in double-doubles (within 2^-100), and a result too near a
        // rounding boundary to tell, or past the normal range at the ends, worked exactly. A result exactly on a midpoint
        // never clears the bound: those went exact, about 100 times as long (2 to 5% of the bins of a float32 spectrum,
        // which then took 1.65 to 2.5 times as long as a double one). Near a midpoint its side is now taken exactly in
        // doubles (TieSign) when the squares split exactly.
        private static double PowerOf(double re, double im, int n, bool edge, ref double[]? scratch)
        {
            int e = Exponent(Math.Max(Math.Abs(re), Math.Abs(im)));
            double x = Scale(re, -e), y = Scale(im, -e);                    // the smaller may lose bits below ε: charged in the bound
            TwoProduct(x, x, out double x1, out double x2);
            TwoProduct(y, y, out double y1, out double y2);
            double h = x1 + y1, v = h - x1, l = ((x1 - (h - v)) + (y1 - v)) + (x2 + y2);   // x² + y² = h + l, nearly
            double d = edge ? n : n * 0.5;
            TwoProduct(d, d, out double d1, out double d2);                 // d² = d1 + d2 exactly
            double q = h / d1;
            TwoProduct(q, d1, out double t1, out double t2);
            double ql = (((h - t1) - t2) + l - q * d2) / d1;                // h − t1 is exact (Sterbenz)
            double qh = q + ql, ql2 = ql - (qh - q);                        // |q| ≥ |ql|: qh + ql2 = q + ql exactly
            double bound = Math.Abs(qh) * 7.8886090522101181E-31 + 4 * double.Epsilon;   // 2^-100
            int top = Exponent(qh) + 2 * e;
            // Results from 2^1023 up went exact, 21 times as long: the rounding there is the same, and Scale is exact (a
            // neighbour past double.MaxValue is ∞, as the exact rounding gives). From 2^1024 the power is within 2^-100 of
            // qh, past MaxValue's midpoint 2^1024 − 2^970: ∞.
            if (top >= -1022 && top < 1024)
            {
                long bits = BitConverter.DoubleToInt64Bits(qh);
                double above = BitConverter.Int64BitsToDouble(bits + 1) - qh, below = qh - BitConverter.Int64BitsToDouble(bits - 1);
                double margin = 0.5 * (1 - 1.0 / (1 << 20));
                if (ql2 + bound < margin * above && bound - ql2 < margin * below) return Scale(qh, 2 * e);
                if (top > -1022 && Exact(re, x) && Exact(im, y))
                {
                    // the midpoint qh + half, half the gap towards the side in doubt (a power of two, so exact); above the
                    // smallest normal exponent, so a neighbour scales back exactly too
                    bool up = ql2 + bound >= margin * above;
                    double half = up ? 0.5 * above : -0.5 * below, next = up ? qh + above : qh - below;
                    int side = TieSign(x1, x2, y1, y2, d1, d2, qh, half, ref scratch);
                    double r = side == 0 ? ((bits & 1) == 0 ? qh : next) : (side > 0) == up ? next : qh;
                    return Scale(r, 2 * e);
                }
            }
            else if (top < -1080) return 0;                                 // under ε/4 even rounded up
            else if (top < -1022)
            {
                // A subnormal result is rounded on its own grid, ε·2^-2e here, so once.
                double quantum = PowerOfTwo(-1074 - 2 * e), u = qh / quantum, whole = Math.Floor(u);   // u < 2^52, exact
                double rem = (u - whole) + ql2 / quantum;
                if (Math.Abs(rem - 0.5) > bound / quantum + 1.0 / (1L << 50)) return Subnormal(rem > 0.5 ? whole + 1 : whole);
                if (Exact(re, x) && Exact(im, y))
                {
                    int side = TieSign(x1, x2, y1, y2, d1, d2, (whole + 0.5) * quantum, 0, ref scratch);   // whole < 2^52: exact
                    double r = side > 0 ? whole + 1 : side < 0 ? whole : whole + (whole % 2);
                    return Subnormal(r);
                }
            }
            else if (top >= 1024) return double.PositiveInfinity;
            return ExactPower(re, im, n, edge);
        }

        // units·2^-1074 for a whole number of units up to 2^53, from its bits: the product units·ε was a microcode assist,
        // and subnormal powers took 2.4 times as long as normal ones (round 371).
        private static double Subnormal(double units) => BitConverter.Int64BitsToDouble((long)units);

        // Whether a part (scaled to y) is 0 or large enough that y² splits exactly: the smaller part may have lost bits
        // below ε, or all of them. Only the imaginary part was checked, and a part scaled to 0 was taken as exact, so a
        // tiny real part, or one lost entirely, was left out of the tie: (1e-200 + 94906267i), whose power is just past
        // the midpoint 94906267², was rounded to even, down.
        private static bool Exact(double part, double y) => part == 0 || Math.Abs(y) >= 3.8725919148493183e-121;   // 2^-400

        // The sign of (x1 + x2 + y1 + y2) − (m + h)·(d1 + d2), exactly: x² + y² against the midpoint m + h times d², each
        // product split exactly (Dekker; h is a power of two or 0, so h·d1 and h·d2 are exact), the ten parts grown into an
        // expansion of parts that do not overlap (Shewchuk), whose largest part carries the sign.
        private static int TieSign(double x1, double x2, double y1, double y2, double d1, double d2, double m, double h, ref double[]? scratch)
        {
            if (scratch == null) scratch = new double[10];
            TwoProduct(m, d1, out double p1, out double e1);
            TwoProduct(m, d2, out double p2, out double e2);
            int length = 0;
            Grow(scratch, ref length, x1);
            Grow(scratch, ref length, x2);
            Grow(scratch, ref length, y1);
            Grow(scratch, ref length, y2);
            Grow(scratch, ref length, -p1);
            Grow(scratch, ref length, -e1);
            Grow(scratch, ref length, -p2);
            Grow(scratch, ref length, -e2);
            Grow(scratch, ref length, -(h * d1));
            Grow(scratch, ref length, -(h * d2));
            return length == 0 ? 0 : Math.Sign(scratch[length - 1]);
        }

        // Adds t to the expansion parts[0 .. length), smallest first, dropping zero parts.
        private static void Grow(double[] parts, ref int length, double t)
        {
            int k = 0;
            for (int i = 0; i < length; i++)
            {
                double s = t + parts[i], v = s - t, err = (t - (s - v)) + (parts[i] - v);
                if (err != 0) parts[k++] = err;
                t = s;
            }
            if (t != 0) parts[k++] = t;
            length = k;
        }

        // (re² + im²)/d² exactly, rounded once.
        private static double ExactPower(double re, double im, int n, bool edge)
        {
            var (mr, er) = Decompose(re);
            var (mi, ei) = Decompose(im);
            int e0 = Math.Min(er, ei);
            BigInteger num = (BigInteger.Abs(mr) * BigInteger.Abs(mr) << (2 * (er - e0))) + (BigInteger.Abs(mi) * BigInteger.Abs(mi) << (2 * (ei - e0)));
            BigInteger den = (BigInteger)n * n;                            // (n/2)² inside: the 4 goes in the exponent
            int ex = 2 * e0 + (edge ? 0 : 2);
            // at least 66 bits of quotient, the rest kept as a sticky bit
            int shift = Math.Max(0, 66 + BitLength(den) - BitLength(num));
            BigInteger quotient = BigInteger.DivRem(num << shift, den, out BigInteger remainder);
            quotient = (quotient << 1) | (remainder.IsZero ? BigInteger.Zero : BigInteger.One);
            return ToDouble(quotient, ex - shift - 1);
        }

        // The exponent of x's leading bit, for finite nonzero x.
        private static int Exponent(double x)
        {
            int exp = (int)((BitConverter.DoubleToInt64Bits(x) >> 52) & 0x7FF);
            if (exp != 0) return exp - 1023;
            return (int)((BitConverter.DoubleToInt64Bits(x * 18446744073709551616.0) >> 52) & 0x7FF) - 1023 - 64;   // 2^64
        }

        // x·2^e in two steps, each exact unless the result is subnormal (then rounded once, in the second).
        private static double Scale(double x, int e) => x * PowerOfTwo(e / 2) * PowerOfTwo(e - e / 2);

        // 2^e for e in −1022 .. 1023.
        private static double PowerOfTwo(int e) => BitConverter.Int64BitsToDouble((long)(e + 1023) << 52);

        // A finite x as an integer mantissa times a power of two (zero has mantissa 0).
        private static (long Mantissa, int Exponent) Decompose(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int exp = (int)((bits >> 52) & 0x7FF);
            long man = bits & 0xFFFFFFFFFFFFFL;
            if (exp == 0) exp = 1; else man |= 1L << 52;
            return (bits < 0 ? -man : man, exp - 1075);
        }

        private static int BitLength(BigInteger m)
        {
            byte[] bytes = BigInteger.Abs(m).ToByteArray();
            int bits = (bytes.Length - 1) * 8;
            for (int t = bytes[bytes.Length - 1]; t != 0; t >>= 1) bits++;
            return bits;
        }

        // m·2^e rounded once to the nearest double (ties to even), subnormals included; m ≥ 0.
        private static double ToDouble(BigInteger m, int e)
        {
            if (m.IsZero) return 0;
            int top = BitLength(m) + e - 1;                                 // the exponent of the leading bit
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
            return Scale((double)q, ulp);                                   // q ≤ 2^53: exact, or ∞ past the range
        }

        /// <summary>
        /// One-sided amplitude spectrum in decibels: <c>20·log10(amplitude)</c>, with a floor so that
        /// silent bins map to a finite value instead of −∞.
        /// </summary>
        public static double[] AmplitudeDb(Complex[] fft, double floor = 1e-12)
        {
            if (!(floor > 0) || double.IsInfinity(floor)) throw new ArgumentOutOfRangeException(nameof(floor), floor, "Floor must be positive and finite.");
            var amp = Amplitude(fft);
            for (int i = 0; i < amp.Length; i++)
                amp[i] = 20.0 * Math.Log10(Math.Max(amp[i], floor));
            return amp;
        }

        private static readonly double Up = Math.Pow(2, 600), Tiny = Math.Pow(2, -900), Units = Math.Pow(2, 474);

        // x·2^600, exactly: a subnormal x from its mantissa.
        private static double ScaleUp(double x)
        {
            if (!(Math.Abs(x) < 2.2250738585072014E-308) || x == 0) return x * Up;   // 2^-1022
            long bits = BitConverter.DoubleToInt64Bits(x), mantissa = bits & 0xFFFFFFFFFFFFFL;
            return (bits < 0 ? -mantissa : mantissa) * 2.0501330894674953E-143;        // 2^-474
        }

        // |z|/divisor rounded to the multiples of ε (half to even), given z·2^600 as (re, im) and units, that value in units
        // of ε within a few ulps: kept when units is clearly off a midpoint (Complex.Magnitude is within a few ulps, 2^-48
        // allows 32), else taken again in double-double, else the nearest whole number to units is moved until the
        // midpoints either side of it bracket |z|/divisor.
        private static double SubnormalAmplitude(double re, double im, double divisor, double units)
        {
            double frac = units - Math.Floor(units);
            if (Math.Abs(frac - 0.5) > units * 3.552713678800501E-15) return Subnormal(Math.Round(units));   // 2^-48
            double a = Math.Abs(re) * Units, b = Math.Abs(im) * Units;     // whole numbers, under 2^84
            // From 2^47 units 32 ulps reach half a unit, so that test never passed: amplitudes from about 7e-310 went to
            // Side below, 8 times as long as near 1e-300 (round 372). √(a² + b²)/divisor in double-double is within about
            // 2^-100 of itself (a² + b² split exactly, one Newton step on the root, the quotient's remainder kept).
            TwoProduct(a, a, out double a1, out double a2);
            TwoProduct(b, b, out double b1, out double b2);
            double sh = a1 + b1, bb = sh - a1, sl = ((a1 - (sh - bb)) + (b1 - bb)) + (a2 + b2);   // a² + b² ≈ sh + sl
            double y = Math.Sqrt(sh);
            TwoProduct(y, y, out double p, out double pe);
            double yl = (((sh - p) - pe) + sl) / (2 * y);                   // √(sh + sl) ≈ y + yl; sh − p exact
            double q = y / divisor;
            TwoProduct(q, divisor, out p, out pe);
            double ql = (((y - p) - pe) + yl) / divisor;                    // units ≈ q + ql; y − p exact
            double g = Math.Round(q), d = (q - g) + ql;                     // q − g exact
            // ql can pass 1 (a² + b² rounded in sh), so d's own nearest whole number moves g: one step left the reviewer's
            // 4503599627370230.498 units at …231 (round 374). d − k is exact, both under 4. .NET Framework's Math.Round
            // gives 0 for 0.5000000000000001 (in g too, which leaves d that, so this one step covers both; R374-3).
            double k = Math.Round(d);
            if (k < d - 0.5) k += 1;
            g += k;
            d -= k;
            if (Math.Abs(Math.Abs(d) - 0.5) > q * 8.0779356694631609E-28) // 2^-90
                return Subnormal(g);
            double twice = 2 * divisor;
            while (true)
            {
                int above = Side(a, b, twice, g);                            // |z|/divisor against g + 1/2
                if (above > 0 || (above == 0 && Math.IEEERemainder(g, 2) != 0)) { g++; continue; }
                if (g == 0) break;
                int below = Side(a, b, twice, g - 1);                        // against g − 1/2
                if (below < 0 || (below == 0 && Math.IEEERemainder(g, 2) != 0)) { g--; continue; }
                break;
            }
            return Subnormal(g);
        }

        // The sign of 16·(a² + b²) − ((2g + 1)·twice)², that is of √(a² + b²)/divisor − (g + 1/2): each square split exactly
        // into doubles (Dekker), the ten parts summed with their rounding errors kept, which settles the sign unless it is
        // within 2^-96 of the parts' size (then it is taken in integers).
        private static int Side(double a, double b, double twice, double g)
        {
            if (!(g < 4503599627370496.0))                                  // 2^52: 2g + 1 is not a double, taken in integers
                return (16 * (new BigInteger(a) * new BigInteger(a) + new BigInteger(b) * new BigInteger(b))).CompareTo(BigInteger.Pow((2 * new BigInteger(g) + 1) * new BigInteger(twice), 2));
            double m = 2 * g + 1;                                           // exact: g is under 2^52
            TwoProduct(m, twice, out double q, out double e);
            TwoProduct(a, a, out double a1, out double a2);
            TwoProduct(b, b, out double b1, out double b2);
            TwoProduct(q, q, out double q1, out double q2);
            TwoProduct(q, e, out double c1, out double c2);
            TwoProduct(e, e, out double e1, out double e2);
            double s = 0, err = 0, size = 0;
            Add(ref s, ref err, ref size, 16 * a1);
            Add(ref s, ref err, ref size, 16 * b1);
            Add(ref s, ref err, ref size, -q1);
            Add(ref s, ref err, ref size, 16 * a2);
            Add(ref s, ref err, ref size, 16 * b2);
            Add(ref s, ref err, ref size, -q2);
            Add(ref s, ref err, ref size, -2 * c1);
            Add(ref s, ref err, ref size, -2 * c2);
            Add(ref s, ref err, ref size, -e1);
            Add(ref s, ref err, ref size, -e2);
            double total = s + err;
            if (Math.Abs(total) > size * 1.2621774483536189E-29) return Math.Sign(total);   // 2^-96
            BigInteger mm = new BigInteger(m) * new BigInteger(twice), aa = new BigInteger(a), bi = new BigInteger(b);
            return (16 * (aa * aa + bi * bi)).CompareTo(mm * mm);
        }

        // s += t with the rounding error (TwoSum) added to err, and |t| to size.
        private static void Add(ref double s, ref double err, ref double size, double t)
        {
            double sum = s + t, bb = sum - s;
            err += (s - (sum - bb)) + (t - bb);
            s = sum;
            size += Math.Abs(t);
        }

        // x·y = p + e exactly (Dekker), for |x|, |y| under 2^996.
        private static void TwoProduct(double x, double y, out double p, out double e)
        {
            p = x * y;
            const double Split = 134217729;                                 // 2^27 + 1
            double cx = Split * x, xh = cx - (cx - x), xl = x - xh;
            double cy = Split * y, yh = cy - (cy - y), yl = y - yh;
            e = ((xh * yh - p) + xh * yl + xl * yh) + xl * yl;
        }

        // |z| with an infinite part is ∞: Complex.Magnitude of (∞, NaN) is NaN on .NET Core and ∞ on .NET Framework, so
        // the same spectrum read differently on the two.
        private static double Magnitude(Complex z) => double.IsInfinity(z.Real) || double.IsInfinity(z.Imaginary) ? double.PositiveInfinity : z.Magnitude;
    }
}
