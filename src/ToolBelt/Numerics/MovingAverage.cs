// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Numerics;

namespace ToolBelt.Numerics
{
    /// <summary>
    /// A simple moving average over the most recent <c>windowSize</c> samples. Backed by a ring buffer
    /// and an exact running sum (Shewchuk's non-overlapping partials, as Python's math.fsum), so each <see cref="Add"/>
    /// is amortised O(1) and a sample that leaves the window leaves no round-off behind. Huge finite samples whose sum would overflow
    /// (1e308 + 1e308) are summed scaled down by 2⁻³², so the average stays finite (values below 2⁻⁹⁹⁰, which the
    /// scaling would round, are kept apart unscaled, so the sum stays exact). Infinities and NaN are counted rather than summed,
    /// so they affect the average only while they are inside the window. Before the window fills, the average is over
    /// however many samples have been seen. Not thread-safe.
    /// </summary>
    public sealed class MovingAverage
    {
#if NETSTANDARD2_0
        // .NET Framework caps an array of elements wider than a byte at 0x7FEFFFFF; Array.MaxLength (0x7FFFFFC7) is .NET's.
        // A length between passed the check there and threw OutOfMemoryException.
        private static readonly int ArrayMaxLength = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription
            .StartsWith(".NET Framework", StringComparison.Ordinal) ? 0x7FEFFFFF : 0x7FFFFFC7;
#else
        private const int ArrayMaxLength = 0x7FFFFFC7;   // Array.MaxLength
#endif

        private readonly double[] _buffer;
        private int _next;   // index to write next; equals the oldest slot once full
        private int _count;
        // The window's exact sum as non-overlapping partials, smallest first. One compensation term could not hold three
        // magnitudes: after 1e300 and 1e200 left a window of three, {1, 1, 1} averaged 0.
        private double[] _partials = new double[4];
        private int _np;
        private int _nan, _posInf, _negInf; // non-finite samples in the window (kept out of the sum)
        private int _negZero;     // samples of −0 in the window: a window of nothing else averages to −0, as the plain sum does
        private int _huge;        // finite samples of magnitude 2⁹⁶⁰ or more in the window: only these can overflow the sum
        private const double Huge = 9.7453140114e288; // 2⁹⁶⁰, roughly: below it 2³¹ samples sum to under 2⁹⁹¹
        private bool _scaled;     // the sum holds v·2⁻³² because the plain sum overflowed (huge finite samples)
        // Scaled mode only: samples below 2⁻⁹⁹⁰, summed unscaled. Scaled by 2⁻³² they went subnormal and lost bits (with
        // 1e308, 1e308, −1e308, −1e308 in the window, 3e-300 averaged 38 ulps off and two 1e-320s averaged 0).
        private double[] _small = new double[4];
        private int _nSmall;
        private const double SmallBelow = 9.556619453472961e-299; // 2⁻⁹⁹⁰: from here up, v·2⁻³² is normal, so exact
        private bool _overflowed; // set by Accumulate; the next consistent point rebuilds in scaled mode
        private const double Down = 1.0 / 4294967296.0; // 2⁻³²: exact, and room for 2³¹ samples

        public MovingAverage(int windowSize)
        {
            // Past Array.MaxLength the buffer threw OutOfMemoryException ("array dimensions exceeded").
            if (windowSize <= 0 || windowSize > ArrayMaxLength)
                throw new ArgumentOutOfRangeException(nameof(windowSize), windowSize, "Window size must be 1 to Array.MaxLength (0x7FFFFFC7; 0x7FEFFFFF on .NET Framework).");
            _buffer = new double[windowSize];
        }

        public int WindowSize => _buffer.Length;

        public int Count => _count;

        public bool IsFull => _count == _buffer.Length;

        /// <summary>The average of the current window, or NaN if no samples have been added.</summary>
        public double Average
        {
            get
            {
                if (_count == 0) return double.NaN;
                if (_nan > 0 || (_posInf > 0 && _negInf > 0)) return double.NaN;
                if (_posInf > 0) return double.PositiveInfinity;
                if (_negInf > 0) return double.NegativeInfinity;
                // Partials of +0 and −0 cancelled to +0 once a −0 window had dropped a −0 (−0, −0, −0 in a window of 2).
                if (_negZero == _count) return -0.0;
                // One exact partial divides correctly rounded. Otherwise the exact sum is divided exactly and rounded once:
                // rounding the sum first and then the quotient put {0.1, 0.1, 0.1} at 0.10000000000000002, outside the
                // window's own range.
                if (!_scaled && _np <= 1) return Total() / _count;
                return ExactMean(_partials, _np, _scaled ? 32 : 0, _small, _scaled ? _nSmall : 0, _count);
            }
        }

        /// <summary>Adds a sample and returns the updated average.</summary>
        public double Add(double value)
        {
            if (_count < _buffer.Length)
            {
                _buffer[_next] = value;
                Include(value, +1);
                _count++;
            }
            else
            {
                // Full: replace the oldest sample (at _next) and adjust the running sum by the delta.
                double old = _buffer[_next];
                _buffer[_next] = value;
                Include(value, +1);
                Include(old, -1);
            }
            _next = (_next + 1) % _buffer.Length;
            // Rebuild only here, where the buffer and count agree: once per lap (unscaled if it fits), or at once when
            // the sum just overflowed.
            // Scaled mode ends once the huge samples have left: kept to the lap, tiny samples after them were flushed to 0.
            if ((_next == 0 && IsFull) || (_scaled && _huge == 0)) Rebuild(scaled: false);
            else if (_overflowed) Rebuild(scaled: true);
            return Average;
        }

        public void Clear()
        {
            Array.Clear(_buffer, 0, _buffer.Length);
            _next = 0;
            _count = 0;
            _np = _nSmall = 0;
            _nan = _posInf = _negInf = _huge = _negZero = 0;
            _scaled = _overflowed = false;
        }

        private void Include(double v, int sign)
        {
            if (double.IsNaN(v)) _nan += sign;
            else if (double.IsPositiveInfinity(v)) _posInf += sign;
            else if (double.IsNegativeInfinity(v)) _negInf += sign;
            else
            {
                if (Math.Abs(v) >= Huge) _huge += sign;
                if (v == 0 && BitConverter.DoubleToInt64Bits(v) < 0) _negZero += sign;
                if (_scaled && Math.Abs(v) < SmallBelow) AccumulateSmall(sign * v);
                else Accumulate(sign * v);
            }
        }

        private void Accumulate(double v)
        {
            if (_scaled) v *= Down;
            int k = 0;
            for (int i = 0; i < _np; i++)
            {
                double y = _partials[i];
                if (Math.Abs(v) < Math.Abs(y)) { double s = v; v = y; y = s; }
                double hi = v + y;
                if (double.IsInfinity(hi)) { _overflowed = true; _partials[0] = hi; _np = 1; return; } // rebuilt scaled
                double lo = y - (hi - v);
                if (lo != 0) _partials[k++] = lo;
                v = hi;
            }
            if (k == _partials.Length) Array.Resize(ref _partials, 2 * k);
            _partials[k++] = v;
            _np = k;
        }

        // As Accumulate, for the unscaled small samples of scaled mode (their sum cannot overflow).
        private void AccumulateSmall(double v)
        {
            int k = 0;
            for (int i = 0; i < _nSmall; i++)
            {
                double y = _small[i];
                if (Math.Abs(v) < Math.Abs(y)) { double s = v; v = y; y = s; }
                double hi = v + y;
                double lo = y - (hi - v);
                if (lo != 0) _small[k++] = lo;
                v = hi;
            }
            if (k == _small.Length) Array.Resize(ref _small, 2 * k);
            _small[k++] = v;
            _nSmall = k;
        }

        // The partials' sum rounded once (math.fsum's last step, with its half-way correction).
        private double Total()
        {
            int n = _np;
            if (n == 0) return 0;
            double hi = _partials[--n], lo = 0;
            while (n > 0)
            {
                double x = hi, y = _partials[--n];
                hi = x + y;
                lo = y - (hi - x);
                if (lo != 0) break;
            }
            if (n > 0 && ((lo < 0 && _partials[n - 1] < 0) || (lo > 0 && _partials[n - 1] > 0)))
            {
                double y = lo * 2, x = hi + y;
                if (y == x - hi) hi = x;
            }
            return hi;
        }

        private void Rebuild(bool scaled)
        {
            _scaled = scaled;
            _overflowed = false;
            _np = _nSmall = 0;
            _nan = _posInf = _negInf = _huge = _negZero = 0;
            for (int i = 0; i < _count; i++) Include(_buffer[i], +1);
            if (_overflowed && !scaled) Rebuild(scaled: true);
        }

        private static double Pow2(int k) => BitConverter.Int64BitsToDouble((long)(k + 1023) << 52);

        // m·2^e rounded once to the nearest double (ties to even), subnormals and overflow included.
        private static double RoundToDouble(BigInteger m, long e)
        {
            if (m.IsZero) return 0;
            bool neg = m.Sign < 0;
            if (neg) m = -m;
            long top = BitLength(m) - 1 + e;               // floor(log2 |m·2^e|)
            if (top > 1023) return neg ? double.NegativeInfinity : double.PositiveInfinity;
            long q = Math.Max(top - 52, -1074);            // the result's ulp
            long shift = q - e;
            BigInteger kept;
            if (shift <= 0) kept = m << (int)-shift;
            else
            {
                kept = m >> (int)shift;
                BigInteger rest = m - (kept << (int)shift), half = BigInteger.One << (int)(shift - 1);
                if (rest > half || (rest == half && !kept.IsEven)) kept += 1;
            }
            double r = (long)kept;                         // at most 2^53, so exact; 2^53·2^971 overflows to ∞
            r = q >= -1022 ? r * Pow2((int)q) : r * Pow2(-1022) * Pow2((int)(q + 1022));
            return neg ? -r : r;
        }

        private static long BitLength(BigInteger m)
        {
            byte[] b = m.ToByteArray();
            int i = b.Length - 1;
            while (i > 0 && b[i] == 0) i--;
            long n = 8L * i;
            for (int t = b[i]; t != 0; t >>= 1) n++;
            return n;
        }

        // x = mantissa·2^exponent exactly.
        private static void Split(double x, out long mantissa, out int exponent)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int be = (int)((bits >> 52) & 0x7FF);
            long m = bits & 0xFFFFFFFFFFFFFL;
            if (be == 0) be = 1; else m |= 1L << 52;
            exponent = be - 1075;
            mantissa = bits < 0 ? -m : m;
        }

        // The exact sum of a·2^shiftA (each partial) and b, divided by count, rounded once. The quotient is kept to 64 bits or
        // more with a sticky bit for any remainder, so rounding it to 53 bits rounds the exact mean.
        private static double ExactMean(double[] a, int na, int shiftA, double[] b, int nb, int count)
        {
            var mant = new long[na + nb];
            var exp = new int[na + nb];
            int min = int.MaxValue;
            for (int i = 0; i < na + nb; i++)
            {
                Split(i < na ? a[i] : b[i - na], out mant[i], out exp[i]);
                if (i < na) exp[i] += shiftA;
                if (mant[i] != 0) min = Math.Min(min, exp[i]);
            }
            if (min == int.MaxValue) return 0;
            BigInteger sum = BigInteger.Zero;
            for (int i = 0; i < mant.Length; i++)
                if (mant[i] != 0) sum += (BigInteger)mant[i] << (exp[i] - min);
            if (sum.IsZero) return 0;
            int k = (int)Math.Max(0, 66 - BitLength(BigInteger.Abs(sum)) + BitLength(count));
            BigInteger q = BigInteger.DivRem(sum << k, count, out BigInteger rem);
            q = (q << 1) + (rem.IsZero ? 0 : rem.Sign);
            return RoundToDouble(q, (long)min - k - 1);
        }
    }
}
