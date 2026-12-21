// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Numerics;

namespace ToolBelt.Signal
{
    /// <summary>
    /// Removes the 2π discontinuities from a wrapped phase sequence, turning a sawtooth of principal
    /// values into the continuous phase it stands for. The prerequisite for differentiating phase into
    /// instantaneous frequency.
    /// </summary>
    public static class PhaseUnwrap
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
        /// Unwraps <paramref name="phase"/> (radians): wherever a successive difference is at least <paramref name="tolerance"/>
        /// in magnitude, whole turns of 2π are added or removed to bring it into [−π, π] (a jump of exactly ±π keeps its
        /// sign), as NumPy's <c>unwrap</c> (with <c>discont</c>) and MATLAB's <c>unwrap</c> (with <c>tol</c>) do. A tolerance below π therefore acts like π (a
        /// jump already within π is left alone); one above π leaves jumps below it alone. Phases must be finite.
        /// </summary>
        public static double[] Unwrap(double[] phase, double tolerance = Math.PI)
        {
            if (phase is null) throw new ArgumentNullException(nameof(phase));
            if (!(tolerance > 0) || double.IsInfinity(tolerance)) throw new ArgumentOutOfRangeException(nameof(tolerance), tolerance, "Tolerance must be positive and finite.");
            if (phase.Length == 0) return Array.Empty<double>();

            const double Turn = 2 * Math.PI;
            var result = new double[phase.Length];
            result[0] = phase[0];
            // The correction is kept halved: [−1e308, 1e308] needs −2e308, past double.MaxValue, though every result fits.
            double half = 0;
            for (int i = 0; i < phase.Length; i++)
            {
                if (double.IsNaN(phase[i]) || double.IsInfinity(phase[i]))
                    throw new ArgumentException($"Phase[{i}] is {phase[i]}; phases must be finite.", nameof(phase));
                if (i == 0) continue;
                double delta = phase[i] - phase[i - 1];
                // A jump at the tolerance is corrected, and into [−π, π]: correcting only past it, and only to within it, left
                // [0, 10] at tolerance 4 as [0, 3.72] where NumPy gives [0, −2.57].
                if (Math.Abs(delta) >= tolerance)
                {
                    // The remainder is exact (% is), and ±π keeps the jump's sign, as NumPy's does. Counting turns as
                    // ⌊(delta + π)/2π⌋ could not step by one turn past 2^53, so [0, 1.7e308] gave −2e292 for 0. A difference
                    // past double.MaxValue is taken halved ([−1e308, 1e308] threw "too large to unwrap").
                    double h = double.IsInfinity(delta) ? phase[i] * 0.5 - phase[i - 1] * 0.5 : delta * 0.5;
                    // From 2^54 an ulp of h is at least 4, so rest/2 (at most π/2) is under half of it and rest·0.5 − h
                    // rounds to −h whatever rest is: % took a step per bit of delta's exponent past 2π's, and phases near
                    // 1e307 took 12.5 times as long to unwrap as ordinary ones, for a remainder that could not count.
                    if (Math.Abs(h) >= 18014398509481984.0)                 // 2^54
                    {
                        half -= h;
                    }
                    else
                    {
                        double rest = double.IsInfinity(delta) ? 2 * (h % Math.PI) : delta % Turn;
                        if (rest > Math.PI) rest -= Turn;                   // exact (Sterbenz)
                        else if (rest < -Math.PI) rest += Turn;
                        half += rest * 0.5 - h;                             // (rest − delta)/2, rounded once
                    }
                }
                double correction = 2 * half;
                result[i] = double.IsInfinity(correction) ? 2 * (phase[i] * 0.5 + half) : phase[i] + correction;
                if (double.IsInfinity(result[i]) || double.IsNaN(result[i]))
                    throw new ArgumentException($"The jump at phase[{i}] is too large to unwrap.", nameof(phase));
            }
            return result;
        }

        /// <summary>
        /// Group delay τ(f) = −dφ/dω, in seconds, from an <b>unwrapped</b> phase response (radians) sampled at
        /// <paramref name="frequencies"/> (Hz, strictly increasing; spacing may vary): central differences inside (on an
        /// uneven grid the second-order one, NumPy's <c>gradient</c>), one-sided at the ends. A pure delay of T seconds (φ = −2πfT) gives exactly T everywhere; dispersion shows up as variation.
        /// Phases and frequencies must be finite.
        /// </summary>
        public static double[] GroupDelay(System.Collections.Generic.IReadOnlyList<double> unwrappedPhase, System.Collections.Generic.IReadOnlyList<double> frequencies)
        {
            if (unwrappedPhase is null) throw new ArgumentNullException(nameof(unwrappedPhase));
            if (frequencies is null) throw new ArgumentNullException(nameof(frequencies));
            int n = unwrappedPhase.Count;
            if (n != frequencies.Count) throw new ArgumentException("Phase and frequency arrays must have the same length.", nameof(frequencies));
            if (n < 2) throw new ArgumentException("Need at least two points.", nameof(unwrappedPhase));
            // Past Array.MaxLength the result threw OutOfMemoryException ("array dimensions exceeded"), after the whole check.
            if (n > ArrayMaxLength) throw new ArgumentException($"The phase has {n} points, more than Array.MaxLength (0x7FFFFFC7; 0x7FEFFFFF on .NET Framework) holds.", nameof(unwrappedPhase));
            // An infinite frequency passed the order check and made Δf infinite: the delay at it and at its finite
            // neighbour came out 0. A NaN phase only spread NaN.
            for (int i = 0; i < n; i++)
            {
                if (double.IsNaN(frequencies[i]) || double.IsInfinity(frequencies[i]))
                    throw new ArgumentException($"Frequencies[{i}] is {frequencies[i]}; frequencies must be finite.", nameof(frequencies));
                if (double.IsNaN(unwrappedPhase[i]) || double.IsInfinity(unwrappedPhase[i]))
                    throw new ArgumentException($"UnwrappedPhase[{i}] is {unwrappedPhase[i]}; phases must be finite.", nameof(unwrappedPhase));
            }
            for (int i = 1; i < n; i++)
                if (!(frequencies[i] > frequencies[i - 1])) throw new ArgumentException("Frequencies must be strictly increasing.", nameof(frequencies));
            var tau = new double[n];
            for (int i = 0; i < n; i++)
            {
                int lo = Math.Max(0, i - 1), hi = Math.Min(n - 1, i + 1);
                // On an uneven grid the secant over [f(i−1), f(i+1)] is the slope at their midpoint, not at f(i): φ = −πf²
                // (τ = f) at f = [0, 1, 10] gave 5 at f = 1. The two one-sided slopes are weighted by the far spacing,
                // which is exact for a quadratic phase.
                if (lo < i && i < hi && frequencies[i] - frequencies[lo] != frequencies[hi] - frequencies[i])
                {
                    tau[i] = Uneven(unwrappedPhase, frequencies, i);
                    continue;
                }
                tau[i] = Delay(unwrappedPhase, frequencies, lo, hi);
            }
            return tau;
        }

        // Weighted mean of the one-sided delays either side of i, each weighted by the other side's spacing. A one-sided delay
        // that overflows on its own can still average to a finite one (phase [0, −5.6e306, −1.24e307] at f = [0, 0.01,
        // 0.015] gave ∞ for 1.74e308): the mean is then taken of quarter delays (phases scaled by 2^-2) and scaled back.
        private static double Uneven(System.Collections.Generic.IReadOnlyList<double> phase, System.Collections.Generic.IReadOnlyList<double> f, int i)
            => Uneven(phase, f, i, 1);

        private static double Uneven(System.Collections.Generic.IReadOnlyList<double> phase, System.Collections.Generic.IReadOnlyList<double> f, int i, double scale)
        {
            double left = Delay(phase, f, i - 1, i, scale), right = Delay(phase, f, i, i + 1, scale);
            if (scale == 1 && (double.IsInfinity(left) || double.IsInfinity(right))) return 4 * Uneven(phase, f, i, 0.25);
            if (left == right) return left;                                     // a pure delay stays exact
            double a = f[i] - f[i - 1], b = f[i + 1] - f[i];
            if (double.IsInfinity(a) || double.IsInfinity(b) || double.IsInfinity(a + b))
            {
                a = f[i] / 2 - f[i - 1] / 2;
                b = f[i + 1] / 2 - f[i] / 2;
            }
            else if (a + b < 2.2250738585072014e-308)
            {
                a *= Up;                                                        // exact: a subnormal spacing loses no bits
                b *= Up;
            }
            double sum = a + b;
            return left * (b / sum) + right * (a / sum);
        }

        private static double Delay(System.Collections.Generic.IReadOnlyList<double> unwrappedPhase, System.Collections.Generic.IReadOnlyList<double> frequencies, int lo, int hi)
            => Delay(unwrappedPhase, frequencies, lo, hi, 1);

        // −Δφ / (2π·Δf) between two points, of the phases times scale (a power of two).
        private static double Delay(System.Collections.Generic.IReadOnlyList<double> unwrappedPhase, System.Collections.Generic.IReadOnlyList<double> frequencies, int lo, int hi, double scale)
        {
            {
                double p0 = unwrappedPhase[lo] * scale, p1 = unwrappedPhase[hi] * scale;
                double dp = p1 - p0, df = frequencies[hi] - frequencies[lo];
                // Frequencies spanning ±1e308 overflowed Δf or 2π·Δf and gave a delay of 0: the differences are halved
                // where one overflowed, and 2π divided out last where 2π·Δf would.
                if (double.IsInfinity(dp) || double.IsInfinity(df))
                {
                    dp = p1 / 2 - p0 / 2;
                    df = frequencies[hi] / 2 - frequencies[lo] / 2;
                }
                double omega = 2 * Math.PI * df;
                // A subnormal Δf lost bits in 2π·Δf (Δf = 3ε gave a delay 6% off): it is scaled up by 2^600 (exact) first.
                if (omega < 2.2250738585072014e-308) return -(dp / (2 * Math.PI * (df * Up))) * Up;
                return double.IsInfinity(omega) ? -(dp / df) / (2 * Math.PI) : -dp / omega;
            }
        }

        private static readonly double Up = Math.Pow(2, 600);

        /// <summary>Wraps a single angle into the principal range, (−<see cref="Math.PI"/>, <see cref="Math.PI"/>] in doubles:
        /// −<see cref="Math.PI"/> (just inside −π) is given as <see cref="Math.PI"/>, so the range's ends are a turn apart.
        /// An infinite or NaN angle has no direction and gives NaN, as <see cref="Math.Sin"/> does (<see cref="Unwrap"/> and
        /// <see cref="GroupDelay"/> refuse them).</summary>
        public static double Wrap(double angle)
        {
            if (double.IsNaN(angle) || double.IsInfinity(angle)) return double.NaN;
            if (Math.Abs(angle) <= Math.PI) return angle == -Math.PI ? Math.PI : angle;
            // angle % (2·Math.PI) reduced modulo the rounded 2π, 2.4e-16 short, and the shortfall grew with every turn: 0.39
            // rad off at 1e16, unrelated at 1e17 (Math.Sin reduces exactly). The angle is reduced exactly against 2π to
            // 1,200 bits, enough for any double, and rounded once. It is reduced in doubles first (below 2^40 against 2π in
            // three parts, above it against a window of 1/(2π)'s bits), and kept when that is provably the same answer:
            // exactly, every angle past π took 50 to 85 times as long as one within it, and past 2^40 18 times as long.
            if (TryReduce(angle, out double reduced) || TryReduceLarge(angle, out reduced)) return reduced;
            long bits = BitConverter.DoubleToInt64Bits(angle);
            int exp = (int)((bits >> 52) & 0x7FF);                         // |angle| > π, so normal
            BigInteger mantissa = (bits & 0xFFFFFFFFFFFFFL) | (1L << 52);
            BigInteger r = BigInteger.Remainder(mantissa << (exp - 1075 + TwoPiBits), TwoPiScaled);
            if (r > TwoPiScaled >> 1) r -= TwoPiScaled;
            double w = ToDouble(r, -TwoPiBits);
            if (bits < 0) w = -w;
            // Math.PI is π rounded down, so a remainder within half an ulp of ±π rounds to ±Math.PI or just past +Math.PI:
            // the range is (−Math.PI, Math.PI], as for small angles.
            return w <= -Math.PI || w > Math.PI ? Math.PI : w;
        }

        private const int TwoPiBits = 1200;

        // angle − n·2π (n the nearest whole number of turns, |angle| under 2^40) rounded to the nearest double, when that is
        // certain. 2π is carried as P1 + P2 + P3 (within 2^-161); n·P1 and n·P2 are split exactly into a double and its error
        // (Dekker), and |angle| − n·P1 is exact (the two are within a factor of 2). What is left is summed with an error
        // bound, and the result kept only if it is further than that bound from a midpoint between doubles, and plainly inside
        // (−π, π) (so it is the remainder in (−π, π] the exact path gives).
        private static bool TryReduce(double angle, out double reduced)
        {
            reduced = 0;
            double a = Math.Abs(angle);
            if (!(a < 1099511627776.0)) return false;                       // 2^40
            const double P1 = 6.283185307179586, P2 = 2.4492935982947064e-16, P3 = -5.989539619436679e-33;
            double n = Math.Floor(a * 0.15915494309189535 + 0.5);           // 1/(2π)
            TwoProduct(n, P1, out double p, out double pe);
            double t = a - p;
            TwoProduct(n, P2, out double q, out double qe);
            double q3 = n * P3;
            // pe taken off t first, exactly (both are multiples of 2^-51, and their difference is under 4): left in rest, its
            // rounding (2^-53 of n·P1's error) passed half the gap of an angle near a whole turn, and 97% of 2π·k went to
            // Payne and Hanek, 5 times as long (round 373).
            double r = t - pe;
            TwoSum(r, -q, out double s, out double e1);
            double rest = (e1 - qe) - q3;
            // Two roundings in rest (each under 2^-53 of the terms' magnitudes), n·P3's own, and 2π's tail past P3.
            double bound = (Math.Abs(e1) + Math.Abs(qe) + Math.Abs(q3)) * 8.8817841970012523e-16 + n * 2.7369110631344083e-48; // 2^-50, 2^-158
            TwoSum(s, rest, out double w, out double d);
            if (w == 0) return false;
            long bits = BitConverter.DoubleToInt64Bits(w);
            double gap = Math.Min(Math.Abs(BitConverter.Int64BitsToDouble(bits + 1) - w), Math.Abs(w - BitConverter.Int64BitsToDouble(bits - 1)));
            if (!(Math.Abs(d) + bound < 0.5 * gap * (1 - 1.0 / (1 << 20))) || !Inside(w, Math.Abs(d) + bound)) return false;
            reduced = angle < 0 ? -w : w;
            if (reduced == -Math.PI) reduced = Math.PI;
            return true;
        }

        // angle − n·2π as TryReduce, for any |angle| > π (Payne and Hanek): with |angle| = m·2^e, the fraction of a turn
        // is m·2^e/(2π) modulo 1, so the bits of 1/(2π) at 2^-1 .. 2^-e only make whole turns, and the 192 below them,
        // times m modulo 2^192, give the fraction within m·2^-192 < 2^-139 (bits past them, and 1/(2π)'s own error past
        // 2^-1200, add less). Taken to the nearest whole turn (a fraction in [−1/2, 1/2]), its leading 106 bits are scaled
        // by 2π in doubles with an error bound, and kept under the same test as TryReduce. No angle's remainder is within
        // 2^-62 of 0, so the 192 bits always hold more than 106 past the leading one.
        private static bool TryReduceLarge(double angle, out double reduced)
        {
            reduced = 0;
            long bits = BitConverter.DoubleToInt64Bits(angle);
            int e = (int)((bits >> 52) & 0x7FF) - 1075;                     // |angle| > π, so normal
            ulong m = (ulong)(bits & 0xFFFFFFFFFFFFFL) | (1UL << 52);
            Multiply(m, InverseBits(e + 129), out ulong h0, out ulong x0);
            Multiply(m, InverseBits(e + 65), out ulong h1, out ulong l1);
            // modulo 2^192: what carries past it is whole turns
            ulong x1 = unchecked(h0 + l1), x2 = unchecked(h1 + m * InverseBits(e + 1) + (x1 < h0 ? 1UL : 0));
            bool negative = x2 >> 63 != 0;                                  // a fraction past 1/2: 2^192 − 1 − x turns back
            if (negative)
            {
                x0 = ~x0;                                                   // 2^-192 short, inside the bound's 2^-128
                x1 = ~x1;
                x2 = ~x2;
            }
            int lz = 0;
            while (lz < 100 && x2 >> 63 == 0)
            {
                x2 = (x2 << 1) | (x1 >> 63);
                x1 = (x1 << 1) | (x0 >> 63);
                x0 <<= 1;
                lz++;
            }
            if (lz == 100) return false;
            // the fraction is x·2^(−192 − lz): its leading 53 bits and the next 53
            double fh = (x2 >> 11) * PowerOfTwo(-53 - lz), fl = (((x2 & 0x7FF) << 42) | (x1 >> 22)) * PowerOfTwo(-106 - lz);
            const double P1 = 6.283185307179586, P2 = 2.4492935982947064e-16, P3 = -5.989539619436679e-33;
            TwoProduct(fh, P1, out double p, out double pe);
            TwoProduct(fh, P2, out double q, out double qe);
            double rest = pe + (q + (fl * P1 + (qe + fl * P2 + fh * P3)));
            TwoSum(p, rest, out double w, out double d);
            if (w == 0) return false;
            // the fraction's truncation (under 2^-139 of a turn), the bits past fl and the roundings in rest
            double bound = Math.Abs(w) * 1.262177448353619e-29 + 2.938735877055719e-39;     // 2^-96, 2^-128
            long wb = BitConverter.DoubleToInt64Bits(w);
            double gap = Math.Min(Math.Abs(BitConverter.Int64BitsToDouble(wb + 1) - w), Math.Abs(w - BitConverter.Int64BitsToDouble(wb - 1)));
            if (!(Math.Abs(d) + bound < 0.5 * gap * (1 - 1.0 / (1 << 20))) || !Inside(w, Math.Abs(d) + bound)) return false;
            reduced = negative != (angle < 0) ? -w : w;
            if (reduced == -Math.PI) reduced = Math.PI;
            return true;
        }

        // Whether a remainder within slack of w is plainly inside (−π, π), so it is the one the exact path gives (which
        // takes a −Math.PI to Math.PI). Math.PI is π less 1.2246e-16, and Math.PI − |w| is exact near π. Only |w| under
        // 3.1415926 was kept, and every odd multiple of π (a tone's phase at a quarter of the rate) went exact, 10 to 30
        // times as long.
        private static bool Inside(double w, double slack)
            => slack < ((Math.PI - Math.Abs(w)) + 1.2246467991473532e-16) * (1 - 1.0 / (1 << 20));

        // The 64 bits of 1/(2π) from 2^-start down (bit 2^-i for i < 1 is 0).
        private static ulong InverseBits(int start)
        {
            int i = start - 1;                                              // from 0 at 2^-1
            if (i < 0) return i <= -64 ? 0 : InverseWord(0) >> -i;
            int w = i >> 6, shift = i & 63;
            ulong v = InverseWord(w) << shift;
            return shift == 0 ? v : v | InverseWord(w + 1) >> (64 - shift);
        }

        private static ulong InverseWord(int w) => w < InverseTwoPi.Length ? InverseTwoPi[w] : 0;

        // 1/(2π) to 1,280 bits in 64-bit words, the first holding 2^-1 .. 2^-64: 2^2480 / round(2π·2^1200), right past 2^-1200.
        private static readonly ulong[] InverseTwoPi = ComputeInverseTwoPi();

        private static ulong[] ComputeInverseTwoPi()
        {
            BigInteger v = (BigInteger.One << (TwoPiBits + 1280)) / ComputeTwoPi();   // TwoPiScaled is set after this field
            var words = new ulong[20];
            for (int w = 0; w < words.Length; w++) words[w] = (ulong)((v >> (1280 - 64 * (w + 1))) & ulong.MaxValue);
            return words;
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

        // x + y = s + e exactly.
        private static void TwoSum(double x, double y, out double s, out double e)
        {
            s = x + y;
            double v = s - x;
            e = (x - (s - v)) + (y - v);
        }

        // round(2π·2^1200), from Machin's formula π = 16·atan(1/5) − 4·atan(1/239) in fixed point with 70 guard bits.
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

        // m·2^e rounded once to the nearest double (ties to even), subnormals included.
        private static double ToDouble(BigInteger m, int e)
        {
            if (m.IsZero) return 0;
            bool negative = m.Sign < 0;
            if (negative) m = -m;
            byte[] bytes = m.ToByteArray();
            int bits = (bytes.Length - 1) * 8;
            for (int t = bytes[bytes.Length - 1]; t != 0; t >>= 1) bits++;
            int top = bits + e - 1;                                         // the exponent of the leading bit
            int ulp = Math.Max(top - 52, -1074), shift = ulp - e;
            BigInteger q;
            if (shift <= 0) q = m << -shift;
            else
            {
                q = m >> shift;
                BigInteger rem = m - (q << shift), half = BigInteger.One << (shift - 1);
                if (rem > half || (rem == half && !q.IsEven)) q++;
            }
            double r = (double)q * Math.Pow(2, ulp);                        // q ≤ 2^53: exact
            return negative ? -r : r;
        }
    }
}
