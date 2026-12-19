// ToolBelt drop-in — self-contained; depends on ToolBelt.Signal.Fft and ToolBelt.Signal.PhaseUnwrap.
using System;
using System.Numerics;

namespace ToolBelt.Signal
{
    /// <summary>
    /// The analytic signal and its by-products — amplitude envelope and instantaneous phase/frequency —
    /// computed via the FFT-domain Hilbert transform. The clean way to demodulate an AM/FM signal or to
    /// track the energy contour of an arbitrary waveform.
    /// </summary>
    public static class Hilbert
    {
        /// <summary>
        /// The analytic signal x + i·H{x}: a complex signal whose real part is the input and whose
        /// imaginary part is its Hilbert transform. Its magnitude is the envelope, its angle the phase. Samples must be
        /// finite.
        /// </summary>
        public static Complex[] Analytic(double[] samples)
        {
            if (samples is null) throw new ArgumentNullException(nameof(samples));
            if (samples.Length == 0) return Array.Empty<Complex>();
            // Fft refused it only after the copy below, and named its own parameter ("real").
            if ((samples.Length & (samples.Length - 1)) != 0 && 2L * samples.Length - 1 > 1 << 30)
                throw new ArgumentException($"A length-{samples.Length} signal that is not a power of two is too long for the FFT (2n − 1 ≤ 2^30); pad it to a power of two.", nameof(samples));

            // One NaN or ∞ made every output NaN, and InstantaneousFrequency then blamed a "phase" argument.
            double max = 0;
            for (int i = 0; i < samples.Length; i++)
            {
                double v = samples[i];
                if (double.IsNaN(v) || double.IsInfinity(v)) throw new ArgumentException($"samples[{i}] is {v}; samples must be finite.", nameof(samples));
                max = Math.Max(max, Math.Abs(v));
            }

            // The spectrum is up to n times the input, so a large (representable) signal overflowed to NaN: scale it to at
            // most 1 by a power of two (exact) and scale the analytic signal back.
            // A subnormal signal is scaled up by 2^600 the same way: its spectrum lost bits ([3, 0, −3, 0, 5, 7, −2]·ε gave −2ε
            // for −1.475ε).
            // Only a peak from 2^960 needs scaling down: below it the spectrum (at most n ≤ 2^30 times the peak) and its double
            // stay finite. Every record went to at most 1 until round 378, which halved a subnormal tail beside a peak of 1.1 (a
            // microcode assist each: the envelope took 1.5 times as long as the tail 2^80 up). Subnormal samples and results are
            // scaled from the bits.
            int exponent = max >= 9.7453140114e288 ? (int)Math.Ceiling(Math.Log(max, 2))                       // 2^960
                : max > 0 && max < 3.054936363499605e-151 ? -600 : 0;                                      // 2^-500
            int n = samples.Length;
            var scaled = new double[n];
            if (exponent == 0) Array.Copy(samples, scaled, n);
            else for (int i = 0; i < n; i++) scaled[i] = Times(samples[i], -exponent);
            var spectrum = Fft.Forward(scaled);

            // Zero the negative frequencies and double the positive ones (leave DC and Nyquist alone).
            int half = n / 2;
            for (int k = 0; k < n; k++)
            {
                double factor;
                if (k == 0 || (n % 2 == 0 && k == half)) factor = 1.0;
                else if (k < half || (n % 2 != 0 && k <= half)) factor = 2.0;
                else factor = 0.0;
                spectrum[k] *= factor;
            }
            var analytic = Fft.Inverse(spectrum);
            // The real part is the input itself: taken from the transform, its rounding scaled back by 2^1024 overflowed
            // ([double.MaxValue, 0, 0] had a real part of ∞, and so an envelope of ∞).
            for (int i = 0; i < n; i++) analytic[i] = new Complex(samples[i], exponent == 0 ? analytic[i].Imaginary : Times(analytic[i].Imaginary, exponent));
            return analytic;
        }

        // x·2^e (53 ≤ |e| ≤ 1024) rounded once, half to even. A subnormal operand or result is taken from the bits, without
        // the microcode assist either is: x's integer mantissa times 2^(e − 1074), or a result under 2^-1022 counted in units
        // of 2^-1074 (|x|·2^(e + 1074) is exact).
        private static double Times(double x, int e)
        {
            double a = Math.Abs(x);
            if (a == 0) return x;
            if (a < 2.2250738585072014E-308)                                                                  // 2^-1022
            {
                long bits = BitConverter.DoubleToInt64Bits(x), mantissa = bits & 0xFFFFFFFFFFFFFL;
                if (e < 0) return x < 0 ? -0.0 : 0.0;                                     // under 2^-1075: rounds to 0
                return (bits < 0 ? -mantissa : mantissa) * PowerOfTwo(e - 1074);
            }
            if (e > 0 || a >= PowerOfTwo(-1022 - e)) return x * PowerOfTwo(e / 2) * PowerOfTwo(e - e / 2);   // exact unless ∞
            long units = RoundUnits(a * PowerOfTwo(e + 1074));
            return BitConverter.Int64BitsToDouble(x < 0 ? units | long.MinValue : units);
        }

        // u (0 ≤ u < 2^53) to the nearest whole number, half to even. Math.Round alone isn't on .NET Framework: it is
        // floor(u + 0.5) less 1 on an odd tie, and 0.5000000000000001 + 0.5 rounds to 1, so it gave 0. The nearest is never
        // under u − 0.5 (exact from 0.5 to 2^52), so a result under it is that miss.
        private static long RoundUnits(double u)
        {
            long whole = (long)Math.Round(u);
            return whole < u - 0.5 ? whole + 1 : whole;
        }

        /// <summary>The amplitude envelope: the magnitude of the <see cref="Analytic"/> signal.</summary>
        public static double[] Envelope(double[] samples)
        {
            var analytic = Analytic(samples);
            var env = new double[analytic.Length];
            for (int i = 0; i < env.Length; i++) env[i] = Magnitude(analytic[i]);
            return env;
        }

        // |z| with an infinite part is ∞: Complex.Magnitude of (∞, NaN) is NaN on .NET Core and ∞ on .NET Framework.
        // A part under 2^-60 of the other leaves the larger, exactly (√(1 + r²) rounds to 1 for r under 2^-26): its ratio
        // and square were subnormal for a subnormal sample, microcode assists that made the envelope of a subnormal tail
        // beside a normal head 15 times as long to take (round 377).
        private static double Magnitude(Complex z)
        {
            double re = Math.Abs(z.Real), im = Math.Abs(z.Imaginary);
            if (double.IsInfinity(re) || double.IsInfinity(im)) return double.PositiveInfinity;
            // Taken only for a larger part from 2^-962, so its 2^-60 is normal too (a subnormal operand is an assist itself).
            if (im >= 2.5653355008114852E-290 && re < im * 8.6736173798840355E-19) return im;   // 2^-962, 2^-60
            if (re >= 2.5653355008114852E-290 && im < re * 8.6736173798840355E-19) return re;
            // A subnormal part was an operand of the ratio and the product, and a subnormal result their rounding, microcode
            // assists: the envelope of a subnormal record took 1.8 times as long as the record 2^80 up, its magnitudes 13
            // times (round 378). Such parts (both under 2^-962 here) go 2^600 up, exactly, through the same formula.
            if (re != 0 && re < 2.2250738585072014E-308 || im != 0 && im < 2.2250738585072014E-308) return TinyMagnitude(re, im);
            return z.Magnitude;
        }

        // Complex.Magnitude's large·√(1 + (small/large)²) for parts under 2^-962, one subnormal, without an assist: the
        // ratio and root are the same 2^600 up, and the product is rounded once onto the subnormal grid (units of 2^-1074,
        // the product 2^474 up) with its rounding error from Dekker's split deciding a tie, so the result is the same bits.
        private static double TinyMagnitude(double re, double im)
        {
            double a = Up600(re), b = Up600(im);
            double large = Math.Max(a, b), small = Math.Min(a, b);
            if (small == 0) return large * 2.4099198651028841E-181;                          // 2^-600, exact (the part itself)
            double ratio = small / large, root = Math.Sqrt(1.0 + ratio * ratio), p = large * root;
            if (p >= 9.232978617785736E-128) return p * 2.4099198651028841E-181;   // 2^-422: normal, exact
            double lh = Split(large), rh = Split(root), ll = large - lh, rl = root - rh;
            double e = ((lh * rh - p) + lh * rl + ll * rh) + ll * rl;                          // large·root − p, exactly
            const double ToUnits = 4.877732109868738E+142;                                    // 2^474
            double units = p * ToUnits, error = e * ToUnits;                                   // exact
            long whole = RoundUnits(units);
            double rest = units - whole;                                                       // exact
            if (rest == 0.5 && error > 0) whole++;                                             // a tie that was not one
            else if (rest == -0.5 && error < 0) whole--;
            return BitConverter.Int64BitsToDouble(whole);
        }

        // x·2^600, exactly: a subnormal x as its integer mantissa times 2^-474.
        private static double Up600(double x)
        {
            if (!(x < 2.2250738585072014E-308)) return x * 4.1495155688809929E+180;
            return (BitConverter.DoubleToInt64Bits(x) & 0xFFFFFFFFFFFFFL) * 2.0501330894674953E-143;   // 2^-474
        }

        // The high 26 bits of x (Dekker: x = high + low, each half fits 26 or 27 bits, so their products are exact).
        private static double Split(double x)
        {
            double t = 134217729.0 * x;                                                        // 2^27 + 1
            return t - (t - x);
        }

        /// <summary>The instantaneous phase (radians, wrapped to (−π, π]) of the analytic signal.</summary>
        public static double[] InstantaneousPhase(double[] samples)
        {
            var analytic = Analytic(samples);
            var phase = new double[analytic.Length];
            // Rounding noise of −2e-16 in the imaginary part of a negative constant gave exactly −π, outside (−π, π].
            for (int i = 0; i < phase.Length; i++) { double p = analytic[i].Phase; phase[i] = p == -Math.PI ? Math.PI : p; }
            return phase;
        }

        /// <summary>
        /// Instantaneous frequency in Hz: the unwrapped-phase derivative scaled by the sample rate, each
        /// (phase[i + 1] − phase[i])·sampleRate/2π of the unwrapped phases worked exactly and rounded once.
        /// Returns one fewer value than the input (a first difference).
        /// </summary>
        public static double[] InstantaneousFrequency(double[] samples, double sampleRate)
        {
            if (!(sampleRate > 0) || double.IsInfinity(sampleRate)) throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, "Sample rate must be positive and finite.");
            var phase = PhaseUnwrap.Unwrap(InstantaneousPhase(samples));
            if (phase.Length < 2) return Array.Empty<double>();
            var freq = new double[phase.Length - 1];
            // Each is (phase[i + 1] − phase[i])·sampleRate/2π rounded once. Rounded in three steps (2π, rate/2π, the product),
            // 26 of 63 frequencies were an ulp off, and at a rate below 2^-900 a frequency was rounded to 53 bits and then
            // again onto the subnormal grid. The difference and rate are taken to [1, 2) by powers of two and multiplied by
            // a double-double 1/2π; a result too near a rounding boundary to tell is worked exactly.
            int er = Exponent(sampleRate);
            double r = Scale(sampleRate, er);
            for (int i = 0; i < freq.Length; i++) freq[i] = Frequency(phase[i], phase[i + 1], r, er, sampleRate);
            return freq;
        }

        private const double InverseTwoPiHigh = 0.15915494309189535, InverseTwoPiLow = -9.839338337591243e-18;   // 1/2π

        // (b − a)·rate/2π rounded once; r is the rate times 2^-er, in [1, 2).
        private static double Frequency(double a, double b, double r, int er, double rate)
        {
            double dh = b - a, v = dh - b, dl = (b - (dh - v)) + (-a - v);  // b − a = dh + dl exactly
            if (dh == 0) return dh * rate;                                  // exactly 0, signed as the difference is
            if (double.IsInfinity(dh)) return Exact(a, b, rate);
            int ed = Exponent(dh), e = ed + er;
            double x = Scale(dh, ed), xl = Scale(dl, ed);                   // xl may lose bits below ε: charged in the bound
            TwoProduct(x, r, out double p1, out double e1);
            double t = e1 + xl * r;
            TwoProduct(p1, InverseTwoPiHigh, out double p2, out double e2);
            double lo = e2 + (p1 * InverseTwoPiLow + t * InverseTwoPiHigh);
            double yh = p2 + lo, yl = lo - (yh - p2);                       // |p2| ≥ |lo|: yh + yl = p2 + lo exactly
            // the terms dropped and rounded are under 2^-100 of the product, and xl's lost bits under 4ε
            double bound = Math.Abs(yh) * 7.8886090522101181E-31 + 4 * double.Epsilon;
            int top = Exponent(yh) + e;                                     // the result's exponent, or one under it
            if (top >= 1023) return Exact(a, b, rate);
            if (top >= -1022)
            {
                long bits = BitConverter.DoubleToInt64Bits(yh);
                double gap = Math.Min(Math.Abs(BitConverter.Int64BitsToDouble(bits + 1) - yh), Math.Abs(yh - BitConverter.Int64BitsToDouble(bits - 1)));
                if (!(Math.Abs(yl) + bound < 0.5 * gap * (1 - 1.0 / (1 << 20)))) return Exact(a, b, rate);
                return Scale(yh, -e);                                       // a normal result: exact
            }
            // A subnormal result is rounded on its own grid, ε·2^-e here, so once.
            double sign = yh < 0 ? -1 : 1;
            if (top < -1077) return sign * 0.0;                             // under ε/2
            double q = PowerOfTwo(-1074 - e), u = Math.Abs(yh) / q, k = Math.Floor(u);   // u < 2^52, exact
            double rem = (u - k) + sign * yl / q;
            if (!(Math.Abs(rem - 0.5) > bound / q + 1.0 / (1L << 50))) return Exact(a, b, rate);
            if (rem > 0.5) k++;
            // k ≤ 2^52, set as the bits: k·ε, a subnormal product, was a microcode assist, 2.9 times as long (round 372)
            return BitConverter.Int64BitsToDouble((long)k | (sign < 0 ? long.MinValue : 0));
        }

        // (b − a)·rate/2π exactly, against 2π to 1200 bits, rounded once.
        private static double Exact(double a, double b, double rate)
        {
            var (ma, ea) = Decompose(a);
            var (mb, eb) = Decompose(b);
            var (mr, ex) = Decompose(rate);
            int e0 = Math.Min(ea, eb);
            BigInteger d = (new BigInteger(mb) << (eb - e0)) - (new BigInteger(ma) << (ea - e0));
            if (d.IsZero) return 0;
            BigInteger num = BigInteger.Abs(d) * mr;
            // at least 66 bits of quotient, the rest kept as a sticky bit
            int shift = Math.Max(0, 66 + BitLength(TwoPiScaled) - BitLength(num));
            BigInteger quotient = BigInteger.DivRem(num << shift, TwoPiScaled, out BigInteger remainder);
            quotient = (quotient << 1) | (remainder.IsZero ? BigInteger.Zero : BigInteger.One);
            double f = ToDouble(quotient, e0 + ex + TwoPiBits - shift - 1);
            return d.Sign < 0 ? -f : f;
        }

        // The exponent of x's leading bit, for finite nonzero x.
        private static int Exponent(double x)
        {
            int exp = (int)((BitConverter.DoubleToInt64Bits(x) >> 52) & 0x7FF);
            if (exp != 0) return exp - 1023;
            return (int)((BitConverter.DoubleToInt64Bits(x * 18446744073709551616.0) >> 52) & 0x7FF) - 1023 - 64;   // 2^64
        }

        // x·2^-e in two exact steps (bits below ε lost when the result is subnormal).
        private static double Scale(double x, int e) => x * PowerOfTwo(-(e / 2)) * PowerOfTwo(-(e - e / 2));

        // 2^e for e in −1022 .. 1023.
        private static double PowerOfTwo(int e) => BitConverter.Int64BitsToDouble((long)(e + 1023) << 52);

        // x·y = p + e exactly, for x·y and its halves well inside the normal range.
        private static void TwoProduct(double x, double y, out double p, out double e)
        {
            const double Split = 134217729.0;                               // 2^27 + 1
            p = x * y;
            double t = Split * x, xh = t - (t - x), xl = x - xh;
            t = Split * y;
            double yh = t - (t - y), yl = y - yh;
            e = ((xh * yh - p) + xh * yl + xl * yh) + xl * yl;
        }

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
            return (double)q * Math.Pow(2, ulp);                            // q ≤ 2^53: exact, or ∞ past the range
        }

        // round(2π·2^1200), from Machin's formula π = 16·atan(1/5) − 4·atan(1/239) in fixed point with 70 guard bits
        // (PhaseUnwrap's, copied: drop-in files share no private code).
        private const int TwoPiBits = 1200;

        private static readonly BigInteger TwoPiScaled = ComputeTwoPi();

        private static BigInteger ComputeTwoPi()
        {
            const int Guard = 70;
            BigInteger one = BigInteger.One << (TwoPiBits + Guard);
            BigInteger pi = 16 * ArctanInverse(5, one) - 4 * ArctanInverse(239, one);
            return (2 * pi + (BigInteger.One << (Guard - 1))) >> Guard;
        }

        // atan(1/x) in units of 1/one: the alternating series Σ (−1)^n / ((2n + 1)·x^(2n+1)).
        private static BigInteger ArctanInverse(int x, BigInteger one)
        {
            BigInteger power = one / x, sum = power, x2 = (BigInteger)x * x;
            for (int n = 1; !power.IsZero; n++)
            {
                power /= x2;
                BigInteger term = power / (2 * n + 1);
                sum = n % 2 == 0 ? sum + term : sum - term;
            }
            return sum;
        }
    }
}
