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
        // min and max times _fast, a power of two that brings the larger into [1, 2) (it stops at 2^-1022, so a larger end
        // from 2^1023 is taken into [2, 4): at 2^-1023, a subnormal, every value's product was a microcode assist, edges
        // over [0, 1.7e308] 4 times as long as over [0, 1.7e300]), for the checks in doubles. Unscaled, a
        // range outside [2^-400, 2^400] (±1e125, ±1e-125) sent every value to BigIntegers, 9 to 33 times as long as over
        // [−1, 1]. A smaller end below 2^-400 there (where its splits are not exact) is taken as 0, and its products, under
        // 2^32 times it, go into the error bounds as _tinyBound (an edge the rest puts exactly on 0 is then on the side its
        // sign gives): refused, every Quantize over [−1e-130, 1] went exact, 12 to 19 times as long as over [−1, 1].
        private readonly double _fast, _fastMin, _fastMax, _tinyBound;
        private readonly int _tinyMinSign, _tinyMaxSign;                    // the sign of an end taken as 0 there
        private readonly int _centerExponent;                               // a centre found in that frame is w·2^this
        private readonly double _centerScale1, _centerScale2;               // 2^_centerExponent in two normal halves
        private readonly double _quantum;                                   // 2^-1074 in that frame, or 0 if not normal there
        private readonly double _under;                                     // 2^-1022 / _fast when that is a double, else 0
        // When the step is exact and min a whole number of steps (M), edge c is exactly (c + M)·step: _gridStep is the step
        // then (else 0) and _gridOrigin is M.
        private readonly double _gridStep, _gridOrigin;
        // _fastMin and _fastMax split into halves (Dekker), and _tinyBound·2^50 for NearSign's filter (0 with no tiny end;
        // normal, where _tinyBound itself can be subnormal).
        private readonly double _minHi, _minLo, _maxHi, _maxLo, _nearTiny;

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
            int shift = Math.Max(1023 - (int)top, -1022);                   // the larger is normal: the range is at least 2^-500
            double fast = Math.Pow(2, shift);
            double fastMin = min * fast, fastMax = max * fast, tiny = 0;   // the larger scales exactly into [1, 4)
            if (!(Splittable(fastMin) && fastMin / fast == min)) { tiny = Math.Abs(fastMin) + double.Epsilon; fastMin = 0; _tinyMinSign = Math.Sign(min); }
            if (!(Splittable(fastMax) && fastMax / fast == max)) { tiny = Math.Abs(fastMax) + double.Epsilon; fastMax = 0; _tinyMaxSign = Math.Sign(max); }
            _fast = fast;
            _centerExponent = -(bits + 1) - (_scale == 1 ? 0 : 600) - shift;
            _centerScale1 = Math.Pow(2, _centerExponent / 2);
            _centerScale2 = Math.Pow(2, _centerExponent - _centerExponent / 2);
            int quantum = -1074 - _centerExponent;
            if (quantum >= -1022 && quantum <= 1023) _quantum = Math.Pow(2, quantum);
            _fastMin = fastMin;
            _fastMax = fastMax;
            double split = 134217729.0 * fastMin;                           // 2^27 + 1
            _minHi = split - (split - fastMin);
            _minLo = fastMin - _minHi;
            split = 134217729.0 * fastMax;
            _maxHi = split - (split - fastMax);
            _maxLo = fastMax - _maxHi;
            _nearTiny = tiny * 4835703278458516698824704.0;                 // 2^82
            _tinyBound = tiny * 4294967296.0;                               // 2^32
            int under = -1022 - shift;
            if (under >= -1074) _under = BitConverter.Int64BitsToDouble(under >= -1022 ? (long)(under + 1023) << 52 : 1L << (under + 1074));
            // max − min exact, so step = (max − min)/2ᴺ is (a power of two, step normal); min/step a whole M under 2^52 with
            // M·step exactly min. A step up to 2^900 keeps the split of (c + M)·step and its remainder exact (it is at least
            // 2^-530: a range under 2^-500 is taken 2^600 up).
            TwoSum(max, -min, out double range, out double rangeError);
            double origin = min / step;
            if (rangeError == 0 && range / _levels == step && step <= 8.452712498170644e+270   // 2^900
                && Math.Abs(origin) <= 4503599627370496.0 && Math.Floor(origin) == origin)   // 2^52
            {
                TwoProduct(origin, step, out double p, out double e);
                if (p == min && e == 0)
                {
                    _gridStep = step;
                    _gridOrigin = origin;
                }
            }
        }

        /// <summary>The integer code (0 .. 2ᴺ−1) for <paramref name="value"/>, clamped to range (±∞ included). NaN has no code.</summary>
        public int Code(double value)
        {
            if (double.IsNaN(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "NaN has no quantizer code.");
            // Clamp before the cast: an out-of-range double → int conversion is undefined (int.MinValue on x64 before .NET 9).
            // A subnormal value under a _scale of 2^600 (a range under 2^-500) is scaled from its mantissa: multiplied, it
            // was a microcode assist, Code over [0, 1e-310] 7.8 times as long as over [0, 1e-200].
            if (_scale != 1) value = Math.Abs(value) < 2.2250738585072014E-308 ? ScaledSubnormal(value) : value * _scale;
            // A subnormal value (only with _scale 1, the range at least 2^-500) is placed as 0: it is under 2^-492 of a step
            // from it, so its code is 0's unless 0 is near an edge, and then Side takes the value itself. Every product,
            // difference and quotient of a subnormal was a microcode assist: subnormal values over [0, 1] took 9 times as
            // long as ordinary ones, and multiplied by a _scale of 1 alone 5 times over [−0.7, 0.71].
            double at = Math.Abs(value) < 2.2250738585072014E-308 ? 0 : value;   // 2^-1022
            double offset = at - _min;
            // value − min overflows for a range near ±double.MaxValue; halved, it can't (an infinite value stays infinite).
            double ratio = double.IsInfinity(offset) && !double.IsInfinity(at) ? (at / 2 - _min / 2) / (_step / 2) : offset / _step;
            double code = Math.Floor(ratio);
            if (!(code > 0)) code = 0;
            if (code >= _levels - 1) code = _levels - 1;
            int c = (int)code;
            // The quotient is rounded, so a value an ulp below a bin edge could take the next code (Code(0.25⁻) at 3 bits
            // over [−1, 1] was 5). Its error is under 1e-6 of a step even at 30 bits; near an edge the code is settled exactly.
            // That was done in BigIntegers every time, so a value on an edge (every 16-bit PCM sample, and 0) took 54 times as
            // long as one off it: the side of the edge is now decided in doubles when that is certain.
            double frac = ratio - code;
            // Near the lower edge only that edge is in doubt, near the upper one only that one, and the code moves at most
            // one: c is the edge if v is at or past it, else the code below. Taken without a branch on the side (values on
            // edges fall either way at random, and the mispredictions were much of their cost).
            if (!double.IsInfinity(value) && !(frac > 1e-5 && frac < 1 - 1e-5))
            {
                int edge = frac <= 1e-5 ? c : c + 1;
                if (edge > 0 && edge < _levels) c = edge - (Side(value, edge) < 0 ? 1 : 0);
            }
            return c;
        }

        // The sign of v − edge c: on a grid range that of v − (c + M)·step, exactly. Over [−0.7, 0.7] at 16 bits values on
        // code edges (0 among them) took 12 times as long as values inside a code through EdgeSign's sums; kept apart from
        // them, as entering their large frame alone took about as long again. Without a fused multiply-add, k·step
        // is p + e exactly; v − p is exact when v and p are within a factor of 2 (Sterbenz) or p is 0, and otherwise at
        // least |p|/2, far past e, so its rounding cannot change the comparison.
        private int Side(double v, int edge)
        {
            if (_gridStep == 0) return NearSign(v, edge);
            double k = edge + _gridOrigin;
#if NET
            double g = Math.FusedMultiplyAdd(-k, _gridStep, v);
            return (g > 0 ? 1 : 0) - (g < 0 ? 1 : 0);
#else
            TwoProduct(k, _gridStep, out double p, out double e);
            double d = v - p;
            return d > e ? 1 : d < e ? -1 : 0;
#endif
        }

        // EdgeSign's sign for a range off the grid, in a small frame of plain locals: through EdgeSign's out parameters,
        // values on or an ulp or so from code edges of [−0.7, 0.71] at 16 bits took 8 to 9 times as long as values inside a
        // code. The edge's part p1 + p2 = u + ue is found apart from v, then z = (L·w + u) + (ue + e1 + e2). The parts' sum
        // rounds by under 2^-52 of their size, and L·w + u by under 2^-53 of itself: past 4 sizes it carries z, below that
        // its rounding is under 2^-51 of the size. So a z past 2^-50 of the size has the exact sum's sign. A tiny end, taken
        // as 0, leaves out a term under _tinyBound, which the filter adds; when it fails, EdgeSign settles it. Ranges with a
        // tiny end went to EdgeSign for every value near an edge: [1e-130, 1] 5.6 times as long as inside values, and
        // [1e-300, 2^1022], whose _tinyBound is subnormal, 14 times.
        // A v under _under (2^-1022 in the frame) is taken as 0, as EdgeSign takes it: its term is under 2^-992, and a
        // nonzero sum of the others is at least 2^-452, so a certain sign of theirs is the answer, and an exact 0 with no
        // tiny end leaves v's own. Sent to EdgeSign, every |v| < 1 over [−M, M] (all on the centre edge) took 8.7 times as
        // long as a value inside a code over [−1, 1] (round 371).
        private int NearSign(double v, int edge)
        {
            bool under = Math.Abs(v) < _under;                              // before scaling: a subnormal product is slow
            double w = under ? 0 : v * _fast;                               // exact: normal, and under 2^900
            if (!(Math.Abs(w) < 8.452712498170644e+270)) return EdgeSign(v, edge);   // 2^900
            double x1 = edge - (double)_levels, x2 = -(double)edge;
            double p1 = x1 * _fastMin, p2 = x2 * _fastMax;
#if NET
            double e1 = Math.FusedMultiplyAdd(x1, _fastMin, -p1), e2 = Math.FusedMultiplyAdd(x2, _fastMax, -p2);
#else
            double t = 134217729.0 * x1, xh = t - (t - x1), xl = x1 - xh;
            double e1 = ((xh * _minHi - p1) + xh * _minLo + xl * _minHi) + xl * _minLo;
            t = 134217729.0 * x2;
            xh = t - (t - x2);
            xl = x2 - xh;
            double e2 = ((xh * _maxHi - p2) + xh * _maxLo + xl * _maxHi) + xl * _maxLo;
#endif
            double u = p1 + p2, b = u - p1, ue = (p1 - (u - b)) + (p2 - b);
            double a = w * _levels, d = a + u, z = d + ((ue + e1) + e2);
            double size = Math.Abs(ue) + Math.Abs(e1) + Math.Abs(e2) + _nearTiny;
            if (Math.Abs(z) * 1125899906842624.0 > size || size == 0)                                      // 2^50
                return under && z == 0 ? Math.Sign(v) : (z > 0 ? 1 : 0) - (z < 0 ? 1 : 0);
            return _nearTiny == 0 && !under ? ExactSign(a, u, ue, e1, e2) : EdgeSign(v, edge);
        }

        // The sign of (v − min)·2ᴺ − edge·(max − min): whether v is at or past the edge-th bin edge. In doubles, 2ᴺ·v is
        // exact and edge·max and (edge − 2ᴺ)·min are split exactly into a double and its error (Dekker); the sum is certain
        // when it is further from 0 than its error bound. Otherwise, or outside the range where the splits are exact, it is
        // compared exactly.
        private int EdgeSign(double v, int edge)
        {
            // all in the frame scaled by _fast, when v scales exactly too (its sign is the same there)
            // A v under 2^-1022 there (a range much wider than v: ±1e300 and v near 1e-11) went inexact or subnormal and to
            // BigIntegers, 50 times as long as 0; it is taken as 0, its term under 2^-992 (2ᴺ under 2^31). The edge is
            // inside (1 to 2ᴺ − 1), so the other terms are at least 1 with a tiny end, else multiples of 2^-452 (the ends
            // at or above 2^-400): their sign is the sum's, or v's if they cancel. Compared before scaling: the subnormal
            // product alone was a microcode assist, 4 times as long as 0.
            bool under = Math.Abs(v) < _under;
            double w = under ? 0 : v * _fast;
            if (_fast != 0 && (under || w / _fast == v) && Math.Abs(w) < 8.452712498170644e+270)          // 2^900
            {
                TwoProduct(edge - (double)_levels, _fastMin, out double p1, out double e1);
                TwoProduct(-(double)edge, _fastMax, out double p2, out double e2);
                TwoSum(w * _levels, p1, out double s1, out double t1);
                TwoSum(s1, p2, out double s2, out double t2);
                double rest = ((t1 + t2) + e1) + e2;
                // The error bound is size·2^-50, compared as |z|·2^49 against size (|z| is under 2^932, so that is exact):
                // formed, it was subnormal for a value near 1e-300 at a code edge, each use a microcode assist (Code there
                // took 26 to 33 times as long as on ordinary values), and a size under 2^-1024 made it 0, taken as exact.
                double size = Math.Abs(t1) + Math.Abs(t2) + Math.Abs(e1) + Math.Abs(e2);
                double z = s2 + rest;                                       // 0 only if s2 + rest is
                if (under)
                {
                    int sign = ExactSign(s2, t2, t1, e1, e2);
                    return sign != 0 ? sign : Math.Sign(v);
                }
                // Past here there is a tiny end (NearSign takes the rest). Exactly 0 without it: the sign is its term's,
                // (edge − 2ᴺ)·min or −edge·max.
                if (size == 0 && z == 0)
                    return edge == _levels ? -_tinyMaxSign : edge == 0 ? -_tinyMinSign : -(_tinyMinSign + _tinyMaxSign);
                if (Math.Abs(z) > 2 * (size * 8.881784197001252e-16 + _tinyBound)) return Math.Sign(z);   // 2^-50
            }
            return ((Exact(v) - _exactMin) * _levels - _exactRange * edge).Sign;
        }

        // The sign of a + b + c + d + e, exactly (no overflow): grown into an expansion of parts that do not overlap
        // (Shewchuk), whose largest nonzero part carries the sign.
        private static int ExactSign(double a, double b, double c, double d, double e)
        {
            double h0 = a, h1, h2, h3, h4;
            TwoSum(h0, b, out h1, out h0);                                  // h1 the larger
            TwoSum(h0, c, out double q, out h0);
            TwoSum(h1, q, out h2, out h1);
            TwoSum(h0, d, out q, out h0);
            TwoSum(h1, q, out q, out h1);
            TwoSum(h2, q, out h3, out h2);
            TwoSum(h0, e, out q, out h0);
            TwoSum(h1, q, out q, out h1);
            TwoSum(h2, q, out q, out h2);
            TwoSum(h3, q, out h4, out h3);
            if (h4 != 0) return Math.Sign(h4);
            if (h3 != 0) return Math.Sign(h3);
            if (h2 != 0) return Math.Sign(h2);
            if (h1 != 0) return Math.Sign(h1);
            return Math.Sign(h0);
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
                // w/_quantum is exact and under 2^52; w − r is exact (both on w's grid, and under 2 quanta apart). A w
                // exactly on a half quantum is rounded to even, maybe away from d: r then moves a quantum towards it
                // (refused, 6078 of the 65536 centres over [0, 4e-308] at 16 bits went exact, 12 times as long).
                double units = Math.Round(w / _quantum), r = units * _quantum, off = (w - r) + d;
                if (off > 0.5 * _quantum) { units++; off = (w - (r + _quantum)) + d; }
                else if (off < -0.5 * _quantum) { units--; off = (w - (r - _quantum)) + d; }
                if (!(Math.Abs(off) + bound < 0.5 * _quantum * (1 - 1.0 / (1 << 20)))) return false;
                // the centre is units·2^-1074, built from its bits (−0 kept): scaled down, the subnormal product was an assist
                double size = BitConverter.Int64BitsToDouble((long)Math.Abs(units));
                center = BitConverter.DoubleToInt64Bits(units) < 0 ? -size : size;
                return true;
            }
            if (!(Math.Abs(d) + bound < 0.5 * gap * (1 - 1.0 / (1 << 20)))) return false;
            center = w * _centerScale1 * _centerScale2;                     // the first step stays normal: no rounding
            return Math.Abs(center) >= 2.2250738585072014e-308 && !double.IsInfinity(center);
        }

        // A subnormal v times 2^600, exactly: its mantissa times 2^-474.
        private static double ScaledSubnormal(double v)
        {
            long bits = BitConverter.DoubleToInt64Bits(v), mantissa = bits & 0xFFFFFFFFFFFFFL;
            return (bits < 0 ? -mantissa : mantissa) * 2.0501330894674953E-143;   // 2^-474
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
