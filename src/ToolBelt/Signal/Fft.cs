// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Numerics;

namespace ToolBelt.Signal
{
    /// <summary>
    /// Discrete Fourier transform. Radix-2 Cooley–Tukey for power-of-two lengths and Bluestein's
    /// chirp-z algorithm for every other length, so the transform is O(n log n) for <em>any</em> n —
    /// not just powers of two — and exact to floating-point rounding. The direct convolutions in
    /// <see cref="Convolution"/> are the O(n·m) reference these fast paths are graded against.
    /// </summary>
    public static class Fft
    {
        /// <summary>Forward transform. Returns a new array; the input is not modified.</summary>
        public static Complex[] Forward(Complex[] input)
        {
            if (input is null) throw new ArgumentNullException(nameof(input));
            if (input.Length == 0) return Array.Empty<Complex>();
            CheckLength(input.Length, nameof(input));
            var data = (Complex[])input.Clone();
            Transform(data, inverse: false, nameof(input));
            return data;
        }

        /// <summary>Forward transform of a real-valued signal (imaginary parts taken as zero).</summary>
        public static Complex[] Forward(double[] real)
        {
            if (real is null) throw new ArgumentNullException(nameof(real));
            if (real.Length == 0) return Array.Empty<Complex>();
            CheckLength(real.Length, nameof(real));
            var data = new Complex[real.Length];
            for (int i = 0; i < real.Length; i++) data[i] = new Complex(real[i], 0);
            Transform(data, inverse: false, nameof(real));
            return data;
        }

        /// <summary>
        /// Inverse transform, normalized by 1/N so that <c>Inverse(Forward(x))</c> recovers <c>x</c>.
        /// Returns a new array; the input is not modified.
        /// </summary>
        public static Complex[] Inverse(Complex[] spectrum)
        {
            if (spectrum is null) throw new ArgumentNullException(nameof(spectrum));
            if (spectrum.Length == 0) return Array.Empty<Complex>();
            CheckLength(spectrum.Length, nameof(spectrum));
            var data = (Complex[])spectrum.Clone();
            double scale = 1.0 / data.Length;
            // The transform applies 1/N before or with its own scale-back, so a subnormal result is rounded once: by the 2^-600
            // and again by 1/N it was −10ε for −10.53ε, and Bluestein's −0 for −0.58ε at N = 6.
            Transform(data, inverse: true, nameof(spectrum), scale);
            bool finite = true;
            for (int i = 0; i < data.Length; i++) finite &= IsFinite(data[i]);
            // The unscaled sum overflowed ([1e308, 1e308] gave ∞ + NaN·i); scaling first can't, but would lose denormals,
            // so it is only the fallback.
            if (!finite && AllFinite(spectrum))
            {
                for (int i = 0; i < data.Length; i++) data[i] = Scale(spectrum[i], scale);
                Transform(data, inverse: true, nameof(spectrum));
            }
            return data;
        }

        /// <summary>True if <paramref name="n"/> is a positive power of two.</summary>
        public static bool IsPowerOfTwo(int n) => n > 0 && (n & (n - 1)) == 0;

        // Part by part: Complex × double is a complex product, and ∞ · (s + 0i) gives ∞ + NaN·i (Inverse([∞]) was (∞, NaN)).
        private static Complex Scale(Complex c, double s) => new Complex(c.Real * s, c.Imaginary * s);

        private static bool IsFinite(Complex c)
            => !double.IsNaN(c.Real) && !double.IsInfinity(c.Real) && !double.IsNaN(c.Imaginary) && !double.IsInfinity(c.Imaginary);

        private static bool AllFinite(Complex[] values)
        {
            foreach (var c in values) if (!IsFinite(c)) return false;
            return true;
        }

        // The convolution length is a power of two ≥ 2n − 1; past 2³⁰ it no longer fits an int. Checked before anything is
        // allocated: the copy and Bluestein's chirp (about 17 GB at 2^29 + 1) came first, so the caller got
        // OutOfMemoryException instead.
        private static void CheckLength(int n, string paramName)
        {
            if (!IsPowerOfTwo(n) && 2L * n - 1 > 1 << 30)
                throw new ArgumentException($"A length-{n} transform that is not a power of two is too long (Bluestein needs 2n − 1 ≤ 2^30); pad it to a power of two.", paramName);
        }

        // Unnormalized transform in place, then multiplied by post; dispatches by length.
        private static void Transform(Complex[] data, bool inverse, string paramName, double post = 1)
        {
            int n = data.Length;
            if (n <= 1) { if (post != 1) for (int k = 0; k < n; k++) data[k] = Scale(data[k], post); return; }
            if ((n & (n - 1)) == 0)
            {
                // An infinite sample spread ∞·0 and ∞ − ∞ through the butterflies: Forward([0, ∞, 0, 0]) gave (∞, NaN) where
                // the definition gives (∞, 0). As Bluestein: the finite samples are transformed, each non-finite one added
                // to every bin directly.
                int count = 0;
                for (int k = 0; k < n; k++) if (!IsFinite(data[k])) count++;
                int[]? at = null;
                Complex[]? odd = null;
                if (count > 0)
                {
                    at = new int[count];
                    odd = new Complex[count];
                    for (int k = 0, j = 0; k < n; k++)
                    {
                        if (IsFinite(data[k])) continue;
                        at[j] = k;
                        odd[j++] = data[k];
                        data[k] = Complex.Zero;
                    }
                }
                // Subnormal inputs lost bits in the twiddle products ([7ε, 3ε, 5ε, 0, 0, 0, 0, 0] was 8% off in bins 1 and 7),
                // so a tiny input is scaled up by 2^600 (exact) and back, as Bluestein does. Huge inputs overflowed the partial
                // sums (four 1e308s gave NaN in bins that are 0), so a peak from 2^900 goes down to 2^900: the sums stay under
                // 2^932 (n ≤ 2^30). It went 2^-512 down from 2^512 until round 377, which lost a tail under 2^-510 to the
                // subnormal grid (a part of 2^-530 beside two of 2^600 came out 1.7 million ulps off, one of 2^-600 as 0) and made
                // a normal one slow (6.9 times at 2^-540).
                double max = 0, least = double.MaxValue;
                for (int k = 0; k < n; k++) max = Math.Max(max, Least(data[k], ref least));
                // A part under 2^-960 beside a larger peak made subnormal products in the butterflies, each a microcode assist:
                // a subnormal tail beside a peak of 1 took 3.7 times as long as the tail 2^80 up, and a tail near 2^-1000 1.5
                // times (round 377). Such a record goes up too, its peak to about 2^400, or 2^128 up (which keeps a product
                // with the smallest twiddle part normal) where that is higher, but not past 2^900. So a part 2^1974 below the
                // peak is still kept (beyond that it can't be: the frame spans 2^900 to 2^-1074).
                bool finite = max > 0 && !double.IsInfinity(max);
                int peak = finite ? Exponent(max) : 0;
                int up = finite && max < 3.054936363499605e-151 ? 600                                     // 2^-500
                    : finite && least < 1.0261342003245941E-289 ? Math.Min(900, Math.Max(400, peak + 128)) - peak   // 2^-960
                    : finite && peak >= 900 ? 900 - peak : 0;
                double down = PowerOfTwo(up);
                // A subnormal times 2^600, and a result rounded to a subnormal by the scale-back, were microcode assists: a
                // record near 2^-1040 took 4 times as long as one near 1e-300 (round 374). Both are done from the bits, from 2^51
                // up (2^(1074 − up) is then a double); a smaller step is taken by multiplying, which rounds once all the same.
                bool tiny = up >= 51;
                if (tiny)
                {
                    double unit = PowerOfTwo(up - 1074);
                    for (int k = 0; k < n; k++) data[k] = new Complex(Up(data[k].Real, unit, down, 1), Up(data[k].Imaginary, unit, down, 1));
                }
                else if (down != 1) for (int k = 0; k < n; k++) data[k] = Scale(data[k], down);
                Radix2(data, inverse);
                double back = 1 / down * post;                                          // exact: powers of two
                if (tiny)
                {
                    double toUnits = post * PowerOfTwo(1074 - up);                           // back·2^1074
                    for (int k = 0; k < n; k++) data[k] = new Complex(Down(data[k].Real, toUnits, back, 1), Down(data[k].Imaginary, toUnits, back, 1));
                }
                else if (back != 1) for (int k = 0; k < n; k++) data[k] = Scale(data[k], back);
                if (at != null) AddNonFinite(data, at, odd!, inverse ? 1 : -1, post);
                return;
            }
            Bluestein(data, inverse, paramName, post);
        }

        // Iterative in-place radix-2 Cooley–Tukey. Requires a power-of-two length. Unnormalized.
        private static void Radix2(Complex[] a, bool inverse)
        {
            int n = a.Length;

            // Bit-reversal permutation.
            for (int i = 1, j = 0; i < n; i++)
            {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                if (i < j) { var t = a[i]; a[i] = a[j]; a[j] = t; }
            }

            // Twiddles e^(∓2πik/n), each from its own cos/sin: building them by repeated multiplication (w *= wlen) lets the
            // rounding error grow with n, to about 1e-11 at 2²⁰.
            var twiddle = new Complex[n >> 1];
            double step = 2.0 * Math.PI / n * (inverse ? 1 : -1);
            for (int k = 0; k < twiddle.Length; k++) twiddle[k] = new Complex(Math.Cos(step * k), Math.Sin(step * k));

            // Counted by the half-length: at n = 2^30, len <<= 1 wrapped to int.MinValue, still ≤ n, and the loop never ended.
            for (int half = 1; half < n; half <<= 1)
            {
                int len = half << 1, stride = n / len;
                for (int i = 0; i < n; i += len)
                {
                    for (int k = 0; k < half; k++)
                    {
                        Complex u = a[i + k];
                        Complex v = a[i + k + half] * twiddle[k * stride];
                        a[i + k] = u + v;
                        a[i + k + half] = u - v;
                    }
                }
            }
        }

        // Bluestein's chirp-z: turns an arbitrary-length DFT into a power-of-two convolution.
        private static void Bluestein(Complex[] data, bool inverse, string paramName, double post)
        {
            int n = data.Length;
            double dir = inverse ? 1 : -1;

            // A non-finite sample made every bin NaN ([∞, 0, 0] gave NaN everywhere, where the radix-2 path gives ∞ in each
            // bin): the chirp convolution spreads ∞·0 and ∞ − ∞ to all of them. The finite samples go through the
            // convolution; each non-finite one is added to every bin directly afterwards (AddNonFinite).
            int[]? at = null;
            Complex[]? odd = null;
            int count = 0;
            for (int k = 0; k < n; k++) if (!IsFinite(data[k])) count++;
            if (count > 0)
            {
                at = new int[count];
                odd = new Complex[count];
                for (int k = 0, j = 0; k < n; k++)
                {
                    if (IsFinite(data[k])) continue;
                    at[j] = k;
                    odd[j++] = data[k];
                    data[k] = Complex.Zero;
                }
            }

            // Chirp w[k] = exp(dir·iπk²/n). Reduce k² modulo 2n so the angle stays small and accurate.
            var chirp = new Complex[n];
            for (int k = 0; k < n; k++)
            {
                long kk = (long)k * k % (2L * n);
                double ang = dir * Math.PI * kk / n;
                chirp[k] = new Complex(Math.Cos(ang), Math.Sin(ang));
            }

            // CheckLength keeps 2n − 1 ≤ 2³⁰, so the doubling loop can't wrap to 0 and spin forever.
            CheckLength(n, paramName);
            int m = 1;
            while (m < 2 * n - 1) m <<= 1;

            // The convolution's spectra multiply to about n·m times the input, so large inputs overflowed (1e308 at n = 3 gave
            // NaN in every bin) although the transform is representable: the input is scaled to at most 1 by a power of two,
            // which is exact, and scaled back at the end.
            double max = 0, least = double.MaxValue;
            for (int k = 0; k < n; k++) max = Math.Max(max, Least(data[k], ref least));
            // Tiny inputs are scaled up the same way: subnormal samples lost bits in the chirp products ([7ε, 3ε, 0] gave
            // 5ε for 6ε). A non-finite maximum is left unscaled: (int)Math.Ceiling(∞) differs between runtimes.
            int exponent = 0;
            if (!double.IsInfinity(max) && !double.IsNaN(max) && (max > 1 || (max > 0 && max < 3.054936363499605e-151)))   // 2^-500
                exponent = (int)Math.Ceiling(Math.Log(max, 2));
            // A part under 2^-960 of the scaled peak made subnormal chirp products, each an assist (3 times as long as the
            // tail 2^80 up, round 377): the record goes to a peak near 2^400, where the spectra and their products stay under
            // 2^470. The test is on the scaled record: a normal tail 2^-1030 below a peak of 2^200 was 3.1 times as slow.
            if (max > 0 && !double.IsInfinity(max) && !double.IsNaN(max) && Exponent(least) - exponent < -960)
                exponent = Exponent(max) - 400;
            double downHalf = Math.Pow(2, -(exponent / 2)), downRest = Math.Pow(2, -(exponent - exponent / 2));
            double upHalf = Math.Pow(2, exponent / 2), upRest = Math.Pow(2, exponent - exponent / 2);

            // A tiny record is scaled up, and its results back down, from the bits (subnormals were microcode assists, round 374),
            // for a step from 2^51 (2^(1074 + exponent) is then a double); a smaller one by multiplying, which rounds once too.
            bool bits = exponent <= -51;
            if (exponent < 0 && !bits)
            {
                upHalf = Math.Pow(2, exponent);                                         // one product: a subnormal result rounds once
                upRest = 1;
            }
            double unit = bits ? Math.Pow(2, -1074 - exponent) : 0, toUnits = bits ? Math.Pow(2, 1074 + exponent) : 0;
            var a = new Complex[m];
            for (int k = 0; k < n; k++)
                a[k] = (bits ? new Complex(Up(data[k].Real, unit, downHalf, downRest), Up(data[k].Imaginary, unit, downHalf, downRest))
                    : Scale(Scale(data[k], downHalf), downRest)) * chirp[k];

            var b = new Complex[m];
            b[0] = Complex.Conjugate(chirp[0]);
            for (int k = 1; k < n; k++)
            {
                var c = Complex.Conjugate(chirp[k]);
                b[k] = c;
                b[m - k] = c;
            }

            Radix2(a, inverse: false);
            Radix2(b, inverse: false);
            for (int k = 0; k < m; k++) a[k] *= b[k];
            Radix2(a, inverse: true);

            // post (1/N for the inverse) while the values are still near 1, then the scale-back, exact unless subnormal: one
            // rounding there.
            double scale = 1.0 / m;
            for (int k = 0; k < n; k++)
            {
                var v = Scale(a[k], scale) * chirp[k];
                if (post != 1) v = Scale(v, post);
                data[k] = bits ? new Complex(Down(v.Real, toUnits, upHalf, upRest), Down(v.Imaginary, toUnits, upHalf, upRest))
                    : new Complex(Back(v.Real, upHalf, upRest), Back(v.Imaginary, upHalf, upRest));
            }
            if (at != null) AddNonFinite(data, at, odd!, dir, post);
        }

        // Adds x[j]·e^(dir·2πijk/n)·post to every bin k, part by part, for the non-finite samples, as the definition does: a
        // product with an exact zero (a zero part of the sample, or a twiddle on an axis) adds nothing, so ∞ + 0i at j = 0
        // gives ∞ + 0i, not ∞ + NaN·i. A NaN part still makes every part it multiplies NaN. A bin already NaN in both parts
        // is left, which keeps many infinities from costing n per sample.
        private static void AddNonFinite(Complex[] data, int[] at, Complex[] x, double dir, double post)
        {
            int n = data.Length;
            for (int k = 0; k < n; k++)
            {
                double re = data[k].Real, im = data[k].Imaginary;
                for (int j = 0; j < at.Length && !(double.IsNaN(re) && double.IsNaN(im)); j++)
                {
                    long r = (long)at[j] * k % n;
                    double c, s;
                    if (r * 4 % n == 0)
                    {
                        int q = (int)(r * 4 / n);                       // a quarter turn: exact
                        c = q == 0 ? 1 : q == 2 ? -1 : 0;
                        s = q == 1 ? dir : q == 3 ? -dir : 0;
                    }
                    else
                    {
                        double ang = dir * 2 * Math.PI * r / n;
                        c = Math.Cos(ang);
                        s = Math.Sin(ang);
                    }
                    re += (Times(x[j].Real, c) - Times(x[j].Imaginary, s)) * post;
                    im += (Times(x[j].Real, s) + Times(x[j].Imaginary, c)) * post;
                }
                data[k] = new Complex(re, im);
            }
        }

        // The larger magnitude of c's parts; least becomes the smallest nonzero one if smaller.
        private static double Least(Complex c, ref double least)
        {
            double re = Math.Abs(c.Real), im = Math.Abs(c.Imaginary);
            if (re != 0 && re < least) least = re;
            if (im != 0 && im < least) least = im;
            return Math.Max(re, im);
        }

        // e with 2^e ≤ x < 2^(e + 1), for a positive finite x.
        private static int Exponent(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int biased = (int)(bits >> 52) & 0x7FF;
            if (biased != 0) return biased - 1023;
            int e = -1023;
            for (long m = bits & 0xFFFFFFFFFFFFFL; m < 1L << 52; m <<= 1) e--;
            return e + 1;
        }

        // 2^e, -1074 ≤ e ≤ 1023, from the bits.
        private static double PowerOfTwo(int e)
            => e >= -1022 ? BitConverter.Int64BitsToDouble((long)(e + 1023) << 52) : BitConverter.Int64BitsToDouble(1L << (e + 1074));

        // The scaled part times 2^e. A bin whose value is the largest double came back a rounding error over it, and the
        // scale-back overflowed: Forward([Max, 0, 0]) gave ∞ in bins 1 and 2. Within 2^-40 of it, the part is taken as the
        // largest double; one truly past it is still ∞.
        // x·s1·s2 (powers of two whose product is 2^-1074 / unit, so the result is exact): a subnormal x as its integer
        // mantissa times unit, without the assist of a subnormal operand.
        private static double Up(double x, double unit, double s1, double s2)
        {
            if (x == 0 || !(Math.Abs(x) < 2.2250738585072014E-308)) return x * s1 * s2;   // 2^-1022
            long bits = BitConverter.DoubleToInt64Bits(x), mantissa = bits & 0xFFFFFFFFFFFFFL;
            return (bits < 0 ? -mantissa : mantissa) * unit;
        }

        // v·s1·s2 (powers of two, the first product exact, toUnits = s1·s2·2^1074) rounded once, half to even: a result under
        // 2^-1021 is built from its bits (|v|·toUnits is exact, and bits under 2^53 count units of 2^-1074 straight through
        // 2^-1022), without the assist of rounding to a subnormal.
        private static double Down(double v, double toUnits, double s1, double s2)
        {
            double u = Math.Abs(v) * toUnits;
            if (!(u < 9007199254740992.0)) return v * s1 * s2;                   // 2^53; NaN and ∞ too
            long units = RoundUnits(u);
            return BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(v) < 0 ? units | long.MinValue : units);   // −0 kept
        }

        // u (0 ≤ u < 2^53) to the nearest whole number, half to even. Math.Round alone isn't: on .NET Framework it is
        // floor(u + 0.5) less 1 on an odd tie, and 0.5000000000000001 + 0.5 rounds to 1, so it gave 0 (round 374). The
        // nearest is never under u − 0.5 (exact from 0.5 to 2^52), so a result under it is that miss.
        private static long RoundUnits(double u)
        {
            long whole = (long)Math.Round(u);
            return whole < u - 0.5 ? whole + 1 : whole;
        }

        private static double Back(double s, double upHalf, double upRest)
        {
            double r = s * upHalf * upRest;
            if (!double.IsInfinity(r) || double.IsInfinity(s) || double.IsNaN(s)) return r;
            double limit = double.MaxValue / upRest / upHalf;                // exact: powers of two
            return Math.Abs(s) <= limit * (1 + 9.094947017729282E-13) ? Math.Sign(s) * double.MaxValue : r;
        }

        // a·b, but 0 where one is an exact zero and the other is not NaN (∞·0 is a term the sum does not have).
        private static double Times(double a, double b)
            => (a == 0 && !double.IsNaN(b)) || (b == 0 && !double.IsNaN(a)) ? 0 : a * b;
    }
}
