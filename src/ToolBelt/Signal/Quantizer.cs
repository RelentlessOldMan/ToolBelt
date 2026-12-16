// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Numerics;

namespace ToolBelt.Signal
{
    /// <summary>
    /// A uniform mid-rise quantizer / ideal-ADC model: maps a continuous voltage to one of 2ᴺ codes and
    /// back. Useful for modelling bit-depth reduction and for sanity-checking measured SNR against the
    /// textbook <c>6.02·N + 1.76 dB</c> figure.
    /// </summary>
    public sealed class Quantizer
    {
        private readonly double _min;
        private readonly double _max;
        private readonly int _levels;
        private readonly double _step;
        // A range so narrow that its step is subnormal (0 to 100ε at 4 bits: 6ε for 6.25ε) rounded the step and every code
        // computed from it; min, max and step are kept scaled up by 2^600 (exact) then, and values are scaled to match.
        private readonly double _scale;
        // min and max − min in units of 2^-1074, made once for the exact comparisons.
        private readonly BigInteger _exactMin, _exactRange;
        // min and max times _fast, a power of two that brings the larger into [1, 2), for the checks in doubles. Unscaled, a
        // range outside [2^-400, 2^400] (±1e125, ±1e-125) sent every value to BigIntegers, 9 to 33 times as long as over
        // [−1, 1]. A smaller end below 2^-400 there (where its splits are not exact) is taken as 0, and its products, under
        // 2^32 times it, go into the error bounds as _tinyBound (an edge the rest puts exactly on 0 is then on the side its
        // sign gives): refused, every Quantize over [−1e-130, 1] went exact, 12 to 19 times as long as over [−1, 1].
        private readonly double _fast, _fastMin, _fastMax, _tinyBound;
        private readonly int _tinyMinSign, _tinyMaxSign;                    // the sign of an end taken as 0 there
        private readonly int _centerExponent;                               // a centre found in that frame is w·2^this
        private readonly double _centerScale1, _centerScale2;               // 2^_centerExponent in two normal halves
        private readonly double _quantum;                                   // 2^-1074 in that frame, or 0 if not normal there

        /// <summary>Number of bits of resolution.</summary>
        public int Bits { get; }

        /// <summary>The quantization step (LSB) size in input units (rounded, if it is subnormal).</summary>
        public double Step => _step / _scale;

        /// <summary>Builds a quantizer of <paramref name="bits"/> bits spanning [<paramref name="min"/>, <paramref name="max"/>].</summary>
        public Quantizer(int bits, double min = -1.0, double max = 1.0)
        {
            if (bits < 1 || bits > 30) throw new ArgumentOutOfRangeException(nameof(bits), bits, "Bits must be in 1..30.");
            if (double.IsNaN(min) || double.IsInfinity(min)) throw new ArgumentOutOfRangeException(nameof(min), min, "The range must be finite.");
            if (double.IsNaN(max) || double.IsInfinity(max)) throw new ArgumentOutOfRangeException(nameof(max), max, "The range must be finite.");
            if (!(max > min)) throw new ArgumentException("max must exceed min.", nameof(max));
            _scale = max - min < 3.054936363499605e-151 ? Math.Pow(2, 600) : 1;                     // 2^-500
            min *= _scale;
            max *= _scale;
            double step = (max - min) / (1 << bits);
            // ±1e308 overflowed max − min and the range was refused, although its step is representable: the halves are
            // divided separately then. A step that is still ∞ can't be used.
            if (double.IsInfinity(step)) step = max / (1 << bits) - min / (1 << bits);
            if (double.IsInfinity(step) || !(step > 0)) throw new ArgumentOutOfRangeException(nameof(max), max, "The range is too wide or too narrow for this many bits.");
            Bits = bits;
            _min = min;
            _max = max;
            _levels = 1 << bits;
            _step = step;
            _exactMin = Exact(min);
            _exactRange = Exact(max) - _exactMin;
            long top = (BitConverter.DoubleToInt64Bits(Math.Max(Math.Abs(min), Math.Abs(max))) >> 52) & 0x7FF;
            double fast = Math.Pow(2, 1023 - top);                         // the larger is normal: the range is at least 2^-500
            double fastMin = min * fast, fastMax = max * fast, tiny = 0;   // the larger scales exactly into [1, 2)
            if (!(Splittable(fastMin) && fastMin / fast == min)) { tiny = Math.Abs(fastMin) + double.Epsilon; fastMin = 0; _tinyMinSign = Math.Sign(min); }
            if (!(Splittable(fastMax) && fastMax / fast == max)) { tiny = Math.Abs(fastMax) + double.Epsilon; fastMax = 0; _tinyMaxSign = Math.Sign(max); }
            _fast = fast;
            _centerExponent = -(bits + 1) - (_scale == 1 ? 0 : 600) - (1023 - (int)top);
            _centerScale1 = Math.Pow(2, _centerExponent / 2);
            _centerScale2 = Math.Pow(2, _centerExponent - _centerExponent / 2);
            int quantum = -1074 - _centerExponent;
            if (quantum >= -1022 && quantum <= 1023) _quantum = Math.Pow(2, quantum);
            _fastMin = fastMin;
            _fastMax = fastMax;
            _tinyBound = tiny * 4294967296.0;                               // 2^32
        }

        /// <summary>The integer code (0 .. 2ᴺ−1) for <paramref name="value"/>, clamped to range (±∞ included). NaN has no code.</summary>
        public int Code(double value)
        {
            if (double.IsNaN(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "NaN has no quantizer code.");
            // Clamp before the cast: an out-of-range double → int conversion is undefined (int.MinValue on x64 before .NET 9).
            value *= _scale;
            double offset = value - _min;
            // value − min overflows for a range near ±double.MaxValue; halved, it can't (an infinite value stays infinite).
            double ratio = double.IsInfinity(offset) && !double.IsInfinity(value) ? (value / 2 - _min / 2) / (_step / 2) : offset / _step;
            double code = Math.Floor(ratio);
            if (!(code > 0)) code = 0;
            if (code >= _levels - 1) code = _levels - 1;
            int c = (int)code;
            // The quotient is rounded, so a value an ulp below a bin edge could take the next code (Code(0.25⁻) at 3 bits
            // over [−1, 1] was 5). Its error is under 1e-6 of a step even at 30 bits; near an edge the code is settled exactly.
            // That was done in BigIntegers every time, so a value on an edge (every 16-bit PCM sample, and 0) took 54 times as
            // long as one off it: the side of the edge is now decided in doubles when that is certain.
            double frac = ratio - code;
            // Near the lower edge only that edge is in doubt, near the upper one only that one.
            if (!double.IsInfinity(value) && !(frac > 1e-5 && frac < 1 - 1e-5))
            {
                if (frac <= 1e-5) { while (c > 0 && EdgeSign(value, c) < 0) c--; }
                else { while (c < _levels - 1 && EdgeSign(value, c + 1) >= 0) c++; }
            }
            return c;
        }

        // The sign of (v − min)·2ᴺ − edge·(max − min): whether v is at or past the edge-th bin edge. In doubles, 2ᴺ·v is
        // exact and edge·max and (edge − 2ᴺ)·min are split exactly into a double and its error (Dekker); the sum is certain
        // when it is further from 0 than its error bound. Otherwise, or outside the range where the splits are exact, it is
        // compared exactly.
        private int EdgeSign(double v, int edge)
        {
            // all in the frame scaled by _fast, when v scales exactly too (its sign is the same there)
            double w = v * _fast;
            if (_fast != 0 && w / _fast == v && Math.Abs(w) < 8.452712498170644e+270)          // 2^900
            {
                TwoProduct(edge - (double)_levels, _fastMin, out double p1, out double e1);
                TwoProduct(-(double)edge, _fastMax, out double p2, out double e2);
                TwoSum(w * _levels, p1, out double s1, out double t1);
                TwoSum(s1, p2, out double s2, out double t2);
                double rest = ((t1 + t2) + e1) + e2;
                double bound = (Math.Abs(t1) + Math.Abs(t2) + Math.Abs(e1) + Math.Abs(e2)) * 8.881784197001252e-16; // 2^-50
                double z = s2 + rest;                                       // 0 only if s2 + rest is
                // exactly 0 without the tiny end: the sign is its term's, (edge − 2ᴺ)·min or −edge·max
                if (bound == 0 && z == 0)
                    return edge == _levels ? -_tinyMaxSign : edge == 0 ? -_tinyMinSign : -(_tinyMinSign + _tinyMaxSign);
                if (bound + _tinyBound == 0) return Math.Sign(z);
                if (Math.Abs(z) > 2 * (bound + _tinyBound)) return Math.Sign(z);
            }
            return ((Exact(v) - _exactMin) * _levels - _exactRange * edge).Sign;
        }

        // 0, or a magnitude in [2^-400, 2^400], where Dekker's split of its product with an integer under 2^31 is exact.
        private static bool Splittable(double x) => x == 0 || (Math.Abs(x) >= 3.8725919148493183e-121 && Math.Abs(x) <= 2.5822498780869086e+120);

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

        // x·2^1074 as an integer: exact for every finite double.
        private static BigInteger Exact(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int exponent = (int)((bits >> 52) & 0x7FF);
            long mantissa = bits & 0xFFFFFFFFFFFFFL;
            BigInteger m = exponent == 0 ? mantissa : (BigInteger)(mantissa | 1L << 52) << (exponent - 1);
            return bits < 0 ? -m : m;
        }

        /// <summary>The reconstructed (quantized) value for <paramref name="value"/>: the center of its code bin.</summary>
        public double Quantize(double value)
        {
            int code = Code(value);
            // min + (code + ½)·(max − min)/2ᴺ exactly, rounded once: min + (code + ½)·step rounded the product and the sum
            // (1 to 2 ulps off in 16% of random cases), and scaled back again for a narrow range (0 to 122ε gave 124ε for
            // the top code). In units of 2^-1074 the centre is (min·2^(N+1) + (2·code + 1)·range) / 2^(N+1). That took 90
            // times as long as Code on every value; it is now found in doubles when the rounding is certain.
            if (TryCenter(code, out double fast)) return fast;
            BigInteger twice = (_exactMin << (Bits + 1)) + (2 * (BigInteger)code + 1) * _exactRange;
            int e = -1074 - (Bits + 1) - (_scale == 1 ? 0 : 600);
            double center = ToDouble(BigInteger.Abs(twice), e);
            return twice.Sign < 0 ? -center : center;
        }

        // The centre ((2^(N+1) − 2·code − 1)·min + (2·code + 1)·max) / 2^(N+1) in doubles: both products split exactly
        // (Dekker), the rest summed with an error bound, and the result kept when it is further than that bound from a
        // midpoint between doubles and stays normal once scaled back (the scaling is then exact). A subnormal centre is
        // rounded to the multiples of 2^-1074 as they lie in the frame (refused, every Quantize over [0, 1e-310] went
        // exact, 20 to 30 times as long as over [−1, 1]); scaled back it is then exact too.
        private bool TryCenter(int code, out double center)
        {
            center = 0;
            if (_fast == 0) return false;
            double b = 2.0 * code + 1, a = 2.0 * _levels - b;
            TwoProduct(a, _fastMin, out double p1, out double e1);
            TwoProduct(b, _fastMax, out double p2, out double e2);
            TwoSum(p1, p2, out double s, out double t);
            double rest = (t + e1) + e2;
            double bound = (Math.Abs(t) + Math.Abs(e1) + Math.Abs(e2)) * 8.881784197001252e-16 + _tinyBound;   // 2^-50
            TwoSum(s, rest, out double w, out double d);
            if (w == 0)
            {
                if (d != 0 || bound != 0) return false;
                return true;                                                // exactly 0
            }
            long bits = BitConverter.DoubleToInt64Bits(w);
            double gap = Math.Min(Math.Abs(BitConverter.Int64BitsToDouble(bits + 1) - w), Math.Abs(w - BitConverter.Int64BitsToDouble(bits - 1)));
            if (_quantum != 0 && Math.Abs(w) < _quantum * 4503599627370496.0)     // 2^52 quanta: the centre is subnormal
            {
                // w/_quantum is exact and under 2^52; w − r is exact (both on w's grid, and under _quantum apart)
                double r = Math.Round(w / _quantum) * _quantum, off = (w - r) + d;
                if (!(Math.Abs(off) + bound < 0.5 * _quantum * (1 - 1.0 / (1 << 20)))) return false;
                center = r * _centerScale1 * _centerScale2;
                return true;
            }
            if (!(Math.Abs(d) + bound < 0.5 * gap * (1 - 1.0 / (1 << 20)))) return false;
            center = w * _centerScale1 * _centerScale2;                     // the first step stays normal: no rounding
            return Math.Abs(center) >= 2.2250738585072014e-308 && !double.IsInfinity(center);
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

        /// <summary>Quantizes an entire signal.</summary>
        public double[] Quantize(double[] samples)
        {
            if (samples is null) throw new ArgumentNullException(nameof(samples));
            var result = new double[samples.Length];
            for (int i = 0; i < samples.Length; i++)
            {
                // A NaN element was refused naming "value", the single-value overload's argument.
                if (double.IsNaN(samples[i])) throw new ArgumentOutOfRangeException(nameof(samples), samples[i], $"samples[{i}] is NaN; NaN has no quantizer code.");
                result[i] = Quantize(samples[i]);
            }
            return result;
        }

        /// <summary>The ideal SNR of an N-bit quantizer for a full-scale sine: <c>6.02·N + 1.76 dB</c>.</summary>
        public static double IdealSineSnrDb(int bits)
        {
            if (bits < 1) throw new ArgumentOutOfRangeException(nameof(bits), bits, "Bits must be positive.");
            return 6.02 * bits + 1.76;
        }
    }
}
