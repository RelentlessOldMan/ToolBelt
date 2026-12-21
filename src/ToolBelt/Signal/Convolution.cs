// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;

namespace ToolBelt.Signal
{
    /// <summary>
    /// Direct (time-domain) convolution and cross-correlation. These are the O(n·m) reference
    /// implementations — correct and simple; an FFT-based fast path would be graded against exactly these. An element whose
    /// terms cancel (its magnitude under 2^-10 of the sum of their magnitudes), or whose plain sum lands below 2^-970 or
    /// overflows, is summed exactly and rounded once; any other carries only a plain sum's rounding, within about n·2^-42 of
    /// it relatively for an overlap of n terms. Rounding once costs time: a difference or high-pass kernel over a smooth
    /// signal cancels at every element and takes several times as long as over noise, as does a signal whose every element
    /// lies below 2^-970 (with kernels of 1 to 3 taps, near 1e-306, 1e-300 or 1e-310 about 3 to 7 times as long as
    /// near 1e-290, and up to about 11 times on .NET Framework, where products are split without a fused multiply-add:
    /// such an element is summed twice, plainly and then scaled up; the ratio varies with the processor), or whose sums
    /// overflow (inputs near 1e154, about 6 times as long as near 1).
    /// </summary>
    public static class Convolution
    {
#if NETSTANDARD2_0
        // .NET Framework caps an array of elements wider than a byte at 0x7FEFFFFF; Array.MaxLength (0x7FFFFFC7) is .NET's.
        // A length between passed the check there and threw OutOfMemoryException.
        private static readonly int ArrayMaxLength = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription
            .StartsWith(".NET Framework", StringComparison.Ordinal) ? 0x7FEFFFFF : 0x7FFFFFC7;
#else
        private const int ArrayMaxLength = 0x7FFFFFC7;   // Array.MaxLength
#endif

        /// <summary>Full linear convolution of <paramref name="a"/> and <paramref name="b"/> (length a+b-1).</summary>
        public static double[] Convolve(IReadOnlyList<double> a, IReadOnlyList<double> b)
        {
            if (a is null) throw new ArgumentNullException(nameof(a));
            if (b is null) throw new ArgumentNullException(nameof(b));
            if (a.Count == 0 || b.Count == 0) return Array.Empty<double>();
            ResultLength(a, b);                                             // before a copy is allocated
            // Worked on arrays: through IReadOnlyList, the exact pass a high-pass kernel takes on a smooth signal (every
            // element cancelling) cost twice the plain pass, so [1, −1] over a sine took 2.5 times as long as [1, 1].
            return Convolve(a as double[] ?? ToArray(a), b as double[] ?? ToArray(b));
        }

        private static double[] ToArray(IReadOnlyList<double> x)
        {
            var copy = new double[x.Count];
            for (int i = 0; i < copy.Length; i++) copy[i] = x[i];
            return copy;
        }

        private static double[] Convolve(double[] a, double[] b)
        {
            // Every element under 2^-971, so every one is summed below: the plain pass first worked in subnormal products,
            // a fraction of the speed (inputs near 1e-160 took 8 times as long as near 1 even once the sums were fast).
            double peakA = FinitePeak(a), peakB = FinitePeak(b);
            int subnormals = 0;                                             // Exact's: 0 not yet looked for, 1 none, 2 some
            if (peakA > 0 && peakB > 0 && peakA * peakB * Math.Min(a.Length, b.Length) < TinyResult / 4 && AllFinite(a) && AllFinite(b))
            {
                var tiny = new double[ResultLength(a, b)];
                long[]? scratch = null;
                for (int k = 0; k < tiny.Length; k++)
                    tiny[k] = Exact(a, b, k, Math.Max(0, k - (b.Length - 1)), Math.Min(a.Length - 1, k), ref scratch, ref subnormals,
                        k > 0 && Math.Abs(tiny[k - 1]) >= MinNormal, false);
                return tiny;
            }

            var result = new double[ResultLength(a, b)];
            // From −0, which adds nothing: from +0, a sum of −0 products ([−0] ∗ [1]) gave +0.
            for (int k = 0; k < result.Length; k++) result[k] = -0.0;
            // A subnormal input beside normal ones made every product with it an assist, and its magnitude term another: a
            // subnormal tail on a normal head, through a 64-tap kernel, took 44 times as long as the same tail 2^80 up (round
            // 375). The plain pass then works on copies 2^up up (exact, with room left under 2^1000 for every product and sum),
            // its thresholds scaled with it; an element it settles is at least 2^-970 unscaled, so scaling it back is exact,
            // and every other is summed exactly from the inputs as they are.
            int up = 0;
            bool split = false;
            double[] pa = a, pb = b;
            if (peakA > 0 && peakB > 0 && AllFinite(a) && AllFinite(b))
            {
                bool subA = HasSubnormal(a), subB = HasSubnormal(b);
                if (subA || subB)
                {
                    // Each product under 2^(ea + eb + 2 + up) and a sum of fewer than 2^bits of them, each input under
                    // 2^1000 too, and up at most 1000 (2^-up and the scaled thresholds stay normal). Two subnormal inputs
                    // share the room, each 2^64 up at least where it allows: the first took it all, and the second's
                    // subnormals made it 3.6 times as long at peaks of 2^300 (round 376).
                    int ea = Exponent(peakA), eb = Exponent(peakB);
                    int room = Math.Min(1000, 990 - (ea + eb + 2 + BitLength(Math.Min(a.Length, b.Length))));
                    int upA = subA ? Math.Min(Math.Min(600, subB && room >= 128 ? room / 2 : room), 999 - ea) : 0;
                    int upB = subB ? Math.Min(Math.Min(600, room - Math.Max(upA, 0)), 999 - eb) : 0;
                    // Both inputs subnormal need both to go up: with one left as it is (room for one only, from peaks whose
                    // product is near 2^860), every product with its subnormals was an assist, 7 times as long (round 379).
                    if (subA && subB ? upA >= 64 && upB >= 64 : upA >= 64 || upB >= 64)
                    {
                        upA = upA >= 64 ? upA : 0;
                        upB = upB >= 64 ? upB : 0;
                        pa = upA > 0 ? Scaled(a, upA) : a;
                        pb = upB > 0 ? Scaled(b, upB) : b;
                        up = upA + upB;
                    }
                    else if (subA != subB)
                    {
                        // No room up (peaks whose product is near 2^920 or more: 10 to 37 times as long, round 376): the
                        // subnormal input goes 2^u up and the other 2^u down, its smallest entry staying normal. Both exact,
                        // so every product, and so the whole pass, is the same but for the assists.
                        double[] other = subA ? b : a;
                        int u = Math.Min(Math.Min(600, 999 - (subA ? ea : eb)), 1022 + Exponent(SmallestNonzero(other)));
                        if (u >= 64)
                        {
                            pa = subA ? Scaled(a, u) : Halved(a, u);
                            pb = subA ? Halved(b, u) : Scaled(b, u);
                        }
                        else split = true;
                    }
                    else split = true;
                }
            }
            double down = PowerOfTwo(-up), tinyResult = TinyResult * PowerOfTwo(up), normalUp = MinNormal * PowerOfTwo(up);
            // Every product under 2^-900 when the magnitude is under 2^-910 (scaled): each one from 2^-900 adds at least
            // 2^-910 to it, exactly. The sum at scale 1 can only refuse then, at an assist and a call a term.
            double magnitudeFloor = 1.155324400553491E-274 * PowerOfTwo(up);   // 2^-910
            // The sum of each element's |terms| over 1024, kept so: summed whole, it overflowed for inputs near 1e154 (32
            // products near 1e308), and ∞ > |r| sent every such element to the exact sum, 7 times as long as near 1.
            var magnitude = new double[result.Length];
            if (split) SplitPass(a, b, result, magnitude);
            else if (up > 0) ScaledPass(pa, pb, result, magnitude);
            else PlainPass(pa, pb, result, magnitude);

            // Products or partial sums overflowed where the true element is representable ([1e200, 1e200] ∗ [1e200, −1e200]
            // gave [∞, NaN, −∞] for [∞, 0, −∞]), subnormal products were each rounded ([2^-537 ×3] ∗ [2^-538 ×3] gave zeros
            // for [0, ε, 2ε, ε, 0]), or the terms cancelled to 0 or near it: such an element is summed exactly. An element
            // whose overlap holds a non-finite input is left alone: its ∞ or NaN is the answer (one such input anywhere
            // turned the rescue off for every element). A finite element has none (∞·0 is NaN, ∞·x is ∞). These went
            // through a re-sum of inputs scaled to a peak near 1, two Math.Pow calls a term, which kept a plain sum's rounding
            // for an element that stayed normal, and [1, −1] ∗ 20,000 ones (every element exactly 0) took 7 times as long as
            // [1, 1] ∗ the same.
            bool anyProduct = true;
            bool checkedPeaks = false;
            long[]? digits = null;                                          // ExactSum's accumulator, made once
            for (int k = 0; k < result.Length; k++)
            {
                double r = result[k];
                bool nonFinite = double.IsInfinity(r) || double.IsNaN(r);
                int from = Math.Max(0, k - (b.Length - 1)), to = Math.Min(a.Length - 1, k);
                if (!nonFinite && Math.Abs(r) >= tinyResult)
                {
                    if (up != 0) result[k] = r * down;                      // exact: at least 2^-970
                    // Terms that cancel leave their rounding as the answer: [2^60, 1, −2^60] ∗ [1, 200, 1] gave 256 for 200.
                    // r is finite, so every term is, and only the sum of their magnitudes over 1024 can have overflowed (past
                    // 2^1034), which is cancellation too. The magnitude is scaled down, not r up: 1024·|r| overflowed from
                    // 2^1014, and ∞ > ∞ is false, so such an element kept its plain sum.
                    // The hint too: without it an element under 2^-900 that cancels tried the subnormal sum first, which
                    // cannot settle a normal one ([1, −1] over a sine of 2^-900 took 4 times as long as of 2^-890).
                    if (magnitude[k] > Math.Abs(r)) result[k] = Exact(a, b, k, from, to, ref digits, ref subnormals, Math.Abs(r) >= normalUp);
                    continue;
                }
                if (!checkedPeaks)
                {
                    anyProduct = FinitePeak(a) != 0 && FinitePeak(b) != 0;
                    checkedPeaks = true;
                }
                if (!anyProduct) continue;                                  // every product is 0 or non-finite
                if (nonFinite && HasNonFinite(a, b, k, from, to)) continue;
                result[k] = Exact(a, b, k, from, to, ref digits, ref subnormals, Math.Abs(r) >= normalUp, !(magnitude[k] < magnitudeFloor));
            }
            return result;
        }

        // Each element's plain sum, and the sum of its |terms| over 1024.
        private static void PlainPass(double[] a, double[] b, double[] result, double[] magnitude)
        {
            for (int i = 0; i < a.Length; i++)
            {
                double ai = a[i];
                for (int j = 0; j < b.Length; j++)
                {
                    double p = ai * b[j];
                    result[i + j] += p;
                    magnitude[i + j] += Math.Abs(p) * 0.0009765625;            // 2^-10
                }
            }
        }

        // The plain pass where the subnormal inputs cannot all go up (peaks whose product is near 2^920 or more; two subnormal
        // inputs from near 2^860): a product with a subnormal factor goes to a second sum 2^600 up, that factor taken from its
        // bits, so no operand is subnormal (a product of two subnormals is skipped: it is ±0 in doubles, and the sign of a zero
        // matters only to an element under 2^-970, which is summed exactly). Each sum is a plain sum and the two are added once,
        // so an element keeps a plain sum's rounding (and one more on the subnormal grid, under 2^-1074); the magnitudes go the
        // same way. Before, every product with a subnormal was an assist: 7 to 7.7 times as long as the subnormals 2^80 up
        // (round 379).
        private static void SplitPass(double[] a, double[] b, double[] result, double[] magnitude)
        {
            // One array for both sums, the 2^600 one from L on: each product of b's taps goes to its sum by the tap's offset,
            // in one loop over b with no operand subnormal (b's subnormal taps 2^600 up, and 0 where the row's factor is
            // subnormal too). A row against b twice, zeros in place of the other kind, was 1.5 times as long as the
            // subnormals 2^80 up, and b in runs of each kind twice as long when the runs were short (round 379).
            int L = result.Length;
            var sums = new double[2 * L];
            var sizes = new double[2 * L];
            double[] all = new double[b.Length], normal = new double[b.Length];
            var offset = new int[b.Length];
            for (int j = 0; j < b.Length; j++)
            {
                bool sub = b[j] != 0 && Math.Abs(b[j]) < MinNormal;
                all[j] = sub ? ScaleUp(b[j]) : b[j];
                normal[j] = sub ? 0 : b[j];
                offset[j] = sub ? L : 0;
            }
            for (int i = 0; i < a.Length; i++)
            {
                double ai = a[i];
                if (ai != 0 && Math.Abs(ai) < MinNormal)
                {
                    double factor = ScaleUp(ai);
                    for (int j = 0; j < normal.Length; j++)
                    {
                        double p = factor * normal[j];
                        sums[L + i + j] += p;
                        sizes[L + i + j] += Math.Abs(p) * 0.0009765625;     // 2^-10
                    }
                    continue;
                }
                for (int j = 0; j < all.Length; j++)
                {
                    double p = ai * all[j];
                    int k = offset[j] + i + j;
                    sums[k] += p;
                    sizes[k] += Math.Abs(p) * 0.0009765625;                 // 2^-10
                }
            }
            for (int k = 0; k < L; k++)
            {
                result[k] += sums[k];
                result[k] += sums[L + k] * Down;
                magnitude[k] += sizes[k];
                magnitude[k] += sizes[L + k] * Down;
            }
        }

        // The plain pass on inputs scaled up, without the products of two entries under 2^-511: such a product is subnormal
        // (an assist), and under 2^-1022 against an element the pass settles, at least 2^-970 times 2^up (64 or more), so
        // only the plain sum's rounding moves. With each input 2^490 up, the products of a subnormal tail with a kernel's
        // tail were still subnormal, and took 6.6 times as long as a tail of normal samples under 2^-970 (round 379). A row
        // under 2^-511 runs over b with its entries under 2^-511 set to 0 (b in runs of each kind was twice as long as
        // before when the runs were short).
        private static void ScaledPass(double[] a, double[] b, double[] result, double[] magnitude)
        {
            const double Small = 1.4916681462400413E-154;                   // 2^-511
            var large = new double[b.Length];
            for (int j = 0; j < b.Length; j++) large[j] = Math.Abs(b[j]) < Small ? 0 : b[j];
            for (int i = 0; i < a.Length; i++)
            {
                double ai = a[i];
                double[] from = ai != 0 && Math.Abs(ai) < Small ? large : b;
                for (int j = 0; j < from.Length; j++)
                {
                    double p = ai * from[j];
                    result[i + j] += p;
                    magnitude[i + j] += Math.Abs(p) * 0.0009765625;         // 2^-10
                }
            }
        }

        // sum a[i]·b[k − i] over i = from..to rounded once: settled in doubles when that is certain, otherwise summed exactly.
        // Products under 2^-900 were all left to the exact sum (inputs near 1e-160 took 12 times as long as near 1): they are
        // worked 2^600 up then (exact), rounded to the grid that 2^-1074 is there, so the scaling back is exact too. A
        // subnormal result has so few bits that a plain sum with an error bound nearly always settles it.
        // A result likely normal (a plain sum or the last element at or above 2^-1022) tries the scaled sum before the
        // subnormal one, which cannot settle it: that pass cost a fifth of the time for a signal near 1e-300. Either order
        // gives the same result. plain is false where every product is known to be under 2^-900, so the sum at scale 1 can
        // only refuse: tried anyway, a gain of 0.0123 over samples near 1e-306 took 11 to 25 times as long as over 1e-290
        // (round 371).
        private static double Exact(double[] a, double[] b, int k, int from, int to, ref long[]? digits, ref int subnormals, bool normal = false, bool plain = true)
        {
            double sum = 0;
            bool tiny = true, huge = false;
            if (plain && TrySum(a, b, k, from, to, 1, out sum, out tiny, out huge)) return sum;
            // Products past 2^1000, or a sum past double.MaxValue, are worked 2^600 down (each on its larger factor, exact
            // there): left to the exact sum, inputs near 1e154 took 24 times as long as near 1.
            if (huge && TrySum(a, b, k, from, to, Down, out sum, out _, out _)) return sum * Up;
            if (tiny)
            {
                if (subnormals == 0) subnormals = HasSubnormal(a) || HasSubnormal(b) ? 2 : 1;
                bool some = subnormals == 2;
                if (normal
                        ? TrySum(a, b, k, from, to, Up, out sum, out _, out _) || TrySubnormal(a, b, k, from, to, some, out sum)
                        : TrySubnormal(a, b, k, from, to, some, out sum) || TrySum(a, b, k, from, to, Up, out sum, out _, out _))
                    return ScaleDown(sum);
            }
            return ExactSum(a, b, k, from, to, ref digits);
        }

        // The sum 2^600 up in plain doubles, when it and its error bound are under 2^-422 there (the result is subnormal
        // once scaled back): rounded to the multiples of 2^-474 (2^-1074 there), kept when it is further than the bound from
        // a midpoint between them. Each product and each addition is rounded by under 2^-53 of the products' total
        // magnitude, or by under 2^-1074 for a subnormal product.
        private static bool TrySubnormal(double[] a, double[] b, int k, int from, int to, bool subnormals, out double result)
        {
            result = 0;
            double s = 0, size = 0;
            // The check for a subnormal factor slowed every term, so it is made only when an input holds one.
            if (subnormals)
                for (int i = from; i <= to; i++)
                {
                    double p = ScaledProduct(a[i], b[k - i]);
                    s += p;
                    size += Math.Abs(p);
                }
            else
                for (int i = from; i <= to; i++)
                {
                    double p = a[i] * Up * b[k - i];
                    s += p;
                    size += Math.Abs(p);
                }
            if (double.IsInfinity(size) || double.IsNaN(size)) return false;
            int n = to - from + 1;
            // n·2^-1074 from its bits, and the quantum a constant: as products with ε, each was a microcode assist.
            double bound = size * (2 * n + 2) * 1.1102230246251565E-16 + BitConverter.Int64BitsToDouble(n);
            double Quantum = UpEpsilon;                                     // 2^-474
            if (!(Math.Abs(s) + bound < 1.7210290925524478E-127)) return false;   // 1.86·2^-422, under 2^-421
            // s/Quantum is exact and under 2^52; s − r is exact (both on s's grid, and under Quantum apart)
            double r = Math.Round(s / Quantum) * Quantum;
            if (!(Math.Abs(s - r) + bound < 0.5 * Quantum * (1 - 1.0 / (1 << 20)))) return false;
            // ±0 takes the exact sum's sign: [−1e-300] ∗ [1e-300] gave +0, its products having underflowed to −0
            if (r == 0 && !(Math.Abs(s) > bound)) return false;
            result = r;
            return true;
        }

        private static readonly double Up = Math.Pow(2, 600), Down = Math.Pow(2, -600), UpEpsilon = Math.Pow(2, -474);

        // x·2^-600 rounded once (ties to even), as the multiplication would: a subnormal result is built from its bits, as
        // the multiplication cost an assist (round 371). x need not be on the grid: TrySum keeps an exact sum unrounded.
        private static double ScaleDown(double x)
        {
            if (!(Math.Abs(x) < 1.7210290925524478E-127) || x == 0) return x * Down;   // 1.86·2^-422, under 2^-421
            long units = RoundUnits(Math.Abs(x) / UpEpsilon);               // the quotient exact, under 2^53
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

        // x·2^up for 64 ≤ up ≤ 600, exactly (no entry overflows: the caller leaves room), a subnormal from its mantissa.
        private static double[] Scaled(double[] x, int up)
        {
            var r = new double[x.Length];
            double scale = PowerOfTwo(up), unit = PowerOfTwo(up - 1074);
            for (int i = 0; i < x.Length; i++)
            {
                double v = x[i];
                if (Math.Abs(v) >= MinNormal || v == 0) r[i] = v * scale;
                else
                {
                    long bits = BitConverter.DoubleToInt64Bits(v), mantissa = bits & 0xFFFFFFFFFFFFFL;
                    r[i] = (bits < 0 ? -mantissa : mantissa) * unit;
                }
            }
            return r;
        }

        // x·2^-down for 0 ≤ down ≤ 1022, exact: the caller keeps every nonzero entry normal.
        private static double[] Halved(double[] x, int down)
        {
            var r = new double[x.Length];
            double scale = PowerOfTwo(-down);
            for (int i = 0; i < x.Length; i++) r[i] = x[i] * scale;
            return r;
        }

        // The smallest |x[i]| other than 0 (x holds one).
        private static double SmallestNonzero(double[] x)
        {
            double m = double.MaxValue;
            foreach (double v in x) if (v != 0 && Math.Abs(v) < m) m = Math.Abs(v);
            return m;
        }

        // 2^e for −1022 ≤ e ≤ 1023, from its bits.
        private static double PowerOfTwo(int e) => BitConverter.Int64BitsToDouble((long)(e + 1023) << 52);

        // floor(log2 |x|) for a finite x ≠ 0, −1023 for a subnormal (|x| < 2^(e + 1) either way).
        private static int Exponent(double x) => (int)((BitConverter.DoubleToInt64Bits(x) >> 52) & 0x7FF) - 1023;

        // The number of bits in n ≥ 1 (n < 2^BitLength(n)).
        private static int BitLength(int n)
        {
            int bits = 0;
            while (n > 0) { bits++; n >>= 1; }
            return bits;
        }

        private static bool HasSubnormal(double[] x)
        {
            foreach (double v in x) if (Math.Abs(v) < MinNormal && v != 0) return true;
            return false;
        }

        // x·y·2^600 rounded once, the 2^600 put on the subnormal factor (x·2^600·y multiplied a subnormal y, an assist
        // each, so a kernel near 1e-310 took over three times a plain sum's own subnormal cost).
        private static double ScaledProduct(double x, double y) => Math.Abs(y) < MinNormal ? x * ScaleUp(y) : ScaleUp(x) * y;

        // x·2^600, exactly: a subnormal x is taken from its integer mantissa (NaN and ∞ stay as they are).
        private static double ScaleUp(double x)
        {
            if (!(Math.Abs(x) < MinNormal) || x == 0) return x * Up;
            long bits = BitConverter.DoubleToInt64Bits(x), mantissa = bits & 0xFFFFFFFFFFFFFL;
            return (bits < 0 ? -mantissa : mantissa) * UpEpsilon;
        }

        // The sum in doubles (Ogita, Rump and Oishi's Dot2): each product split exactly into a double and its error (Dekker),
        // the products added with their errors kept (TwoSum), the errors added with theirs kept too, and those last summed
        // with a bound on their rounding (so the bound is near 2^-106 of the terms, not 2^-53: a zero-sum kernel over a
        // constant settles in doubles instead of failing every element). The result is kept when it is further than that bound from a midpoint between doubles, or is exactly 0 with no error
        // at all. Products outside 2^-900 to 2^1000, where the splits are not exact, are left to the exact sum (tiny says one
        // was under 2^-900, huge that one was past 2^1000 or the sum overflowed); scaled up, one under 2^-900 is dropped
        // into the bound instead. Each product is taken times scale, a power of
        // two put on a factor it leaves exact, and the result is rounded to the multiples of scale·2^-1074 (where the
        // subnormal grid lies once scaled back). Scaled down (scale 2^-600), the scaled factor is the larger, at or above
        // 2^-422 for a product that is not refused, and the result is normal: every product is a multiple of its own size
        // times 2^-106, at least 2^-1006, so a sum that is not 0 is too.
        private static bool TrySum(double[] a, double[] b, int k, int from, int to, double scale, out double result, out bool tiny, out bool huge)
        {
            result = 0;
            tiny = huge = false;
            double s = 0, c = 0, e = 0, size = 0, dropped = 0;
            int drops = 0;
            bool any = false, negativeZeros = true;                         // a product with no 0 factor; every one −0
            for (int i = from; i <= to; i++)
            {
                double x = a[i], y = b[k - i];
                // Zero factors are skipped before scaling: a factor under 2^-475 scaled down went to 0, its product was
                // dropped, and a sum whose other products cancelled came out 0 (1e-300 + 1e310 − 1e310 gave 0)
                if (x == 0 || y == 0)
                {
                    negativeZeros &= NegativeProduct(x, y);
                    continue;
                }
                if (scale < 1)
                {
                    if (Math.Abs(x) >= Math.Abs(y)) x *= scale;
                    else y *= scale;
                }
                else if (scale != 1)
                {
                    // 2^600 up on the subnormal side, from its mantissa: multiplying a subnormal cost a microcode assist
                    if (Math.Abs(y) < MinNormal) y = ScaleUp(y);
                    else x = ScaleUp(x);
                }
                any = true;
                double p = x * y;
                if (!(Math.Abs(p) >= 1.1830521861667747E-271 && Math.Abs(p) <= 1.0715086071862673E+301 && Math.Abs(x) < 3.3484643974570854E+299 && Math.Abs(y) < 3.3484643974570854E+299)) // 2^-900, 2^1000, under 2^995
                {
                    // Scaled up, a product under 2^-900 (2^-1500 unscaled) is dropped and its size goes into the bound: it
                    // is far under the grid the sum is rounded to. Refused, one product of two tail samples sent the
                    // element to the exact sum, and a subnormal tail through a kernel with a tail of its own took 8 times
                    // as long as through the kernel's head alone (round 379).
                    if (scale > 1 && Math.Abs(p) < 1.1830521861667747E-271)
                    {
                        dropped += Math.Abs(p);
                        drops++;
                        continue;
                    }
                    tiny = Math.Abs(p) < 1.1830521861667747E-271;
                    huge = !tiny;
                    return false;
                }
#if NET
                double pe = Math.FusedMultiplyAdd(x, y, -p);
#else
                const double Split = 134217729.0;                           // 2^27 + 1
                double t = Split * x, xh = t - (t - x), xl = x - xh;
                t = Split * y;
                double yh = t - (t - y), yl = y - yh;
                double pe = ((xh * yh - p) + xh * yl + xl * yh) + xl * yl;
#endif
                double sum = s + p, v = sum - s, se = (s - (sum - v)) + (p - v);
                s = sum;
                double q = se + pe, v1 = q - se, e1 = (se - (q - v1)) + (pe - v1);   // the two errors paired first, so c
                double c1 = c + q, v2 = c1 - c, e2 = (c - (c1 - v2)) + (q - v2);      // takes one addition a term
                c = c1;
                e += e1 + e2;
                size += Math.Abs(e1) + Math.Abs(e2);
            }
            if (double.IsInfinity(s) || double.IsNaN(s) || double.IsInfinity(c) || double.IsNaN(c) || double.IsInfinity(e) || double.IsNaN(e))
            {
                huge = true;
                return false;
            }
            // Every product and addition exact (a difference kernel on a smooth signal, by Sterbenz): s is the sum. The
            // checks below cost twice the loop, so [1, −1] over a sine took 2.5 times as long as over noise. Scaled too: the
            // caller's scaling back by a power of two rounds the exact sum once (to the subnormal grid, or ∞). Taken only at
            // scale 1, [1, −1] over a sine of 2^-900 took 2.7 times as long as of 2^-890.
            if (c == 0 && size == 0 && drops == 0 && s != 0)
            {
                result = s;
                return true;
            }
            // The sum is exactly s + c + (the e's); e took two roundings a term, each under 2^-53 of the e's total magnitude
            // (with room for any of them subnormal), and rest one more. When every e is 0, e is exactly 0.
            int n = to - from + 1;
            double w0 = s + c, u0 = w0 - s, d0 = (s - (w0 - u0)) + (c - u0);
            double rest = d0 + e;
            // A dropped product is within 2^-1075 of its rounded size, and their sum within n·2^-52 of it relatively.
            double bound = size == 0 && drops == 0 ? 0                      // no e at all: rest = d0 exactly
                : WithSubnormals(size * (2 * n + 2) * 2.2204460492503131e-16 + Math.Abs(rest) * 2.2204460492503131e-16
                    + dropped * (1 + (n + 1.0) * 2.2204460492503131e-16), n);
            double w = w0 + rest, u = w - w0, d = (w0 - (w - u)) + (rest - u);
            if (w == 0)
            {
                // exactly 0: −0 only as a sum of −0 products (terms that cancel give +0)
                if (!any && negativeZeros) result = -0.0;
                return d == 0 && bound == 0;
            }
            if (double.IsInfinity(w))
            {
                huge = true;
                return false;
            }
            long bits = BitConverter.DoubleToInt64Bits(w);
            double gap = Math.Min(Math.Abs(BitConverter.Int64BitsToDouble(bits + 1) - w), Math.Abs(w - BitConverter.Int64BitsToDouble(bits - 1)));
            // scale·2^-1074 (0 scaled down, where the result is normal), not worked out: the product with ε was an assist.
            double quantum = scale == 1 ? double.Epsilon : scale > 1 ? UpEpsilon : 0;
            if (gap < quantum)
            {
                // w/quantum is exact and under 2^53 here; w − r is exact (both on w's grid, and under 2 quanta apart). A w
                // exactly on a half quantum is rounded to even, maybe away from d: r then moves a quantum towards it, as in
                // Quantizer.TryCenter (1561 of 10,201 single subnormal products went exact; round 371).
                double r = Math.Round(w / quantum) * quantum, off = (w - r) + d;
                if (off > 0.5 * quantum) { r += quantum; off = (w - r) + d; }
                else if (off < -0.5 * quantum) { r -= quantum; off = (w - r) + d; }
                // With no bound, w + d is the sum exactly and off its distance from r rounded once (monotone), so under half a
                // quantum it is truly under: the margin sent products just past a midpoint (by 2^-32 of a quantum) exact,
                // 4 times as long as products on one (round 371).
                if (!(Math.Abs(off) + bound < 0.5 * quantum * (bound == 0 ? 1 : 1 - 1.0 / (1 << 20)))) return false;
                if (r == 0 && !(Math.Abs(w) > Math.Abs(d) + bound)) return false;    // ±0 takes the exact sum's sign
                result = r;
                return true;
            }
            // With no bound, w + d is the sum exactly and w is it rounded once (ties to even): kept. A sum of two terms of
            // one binade lies on a midpoint half the time, and those went exact: [1, 1] over samples near 1e-300 took 17
            // times as long as near 1e-290 (round 371).
            if (bound == 0)
            {
                result = w;
                return true;
            }
            // Each side against its own gap: at a power of two the gap away from 0 is twice the one towards it, and the
            // smaller one alone sent every element of [-0.2, -0.1, 0, 0.1, 0.2] over a ramp of slope 1 exact. Past
            // MaxValue the gap away is the one below (the sum rounds to ∞ there).
            double away = Math.Abs(BitConverter.Int64BitsToDouble(bits + 1) - w), toward = Math.Abs(w - BitConverter.Int64BitsToDouble(bits - 1));
            if (double.IsInfinity(away)) away = toward;
            double outward = w > 0 ? d : -d, margin = 0.5 * (1 - 1.0 / (1 << 20));
            if (!(outward + bound < margin * away && bound - outward < margin * toward)) return false;
            result = w;
            return true;
        }

        // bound + n·10·2^-1074, room for n subnormal roundings, worked without a subnormal operand where it can be: each one
        // costs a microcode assist on Intel, and the term alone made [1, −1] over a sine (every element to TrySum) take 6
        // times as long as over noise. Past 2^-1000 the term is under 2^-38 of the bound (n < 2^31), so a relative 2^-30 covers it.
        private static double WithSubnormals(double bound, int n)
            => bound >= 9.3326361850321888E-302 ? bound * (1 + 9.3132257461547852E-10) : bound + n * 4.9406564584124654E-323;   // 2^-1000, 2^-30

        // sum a[i]·b[k − i] over i = from..to, exactly, rounded once. Summed in a fixed-point accumulator of 32-bit digits
        // spanning every product's bits (2^-2148 to 2^2048), each product added as three pieces; only the digits the
        // products touch are carried, read and cleared, and the result is rounded from them directly. Building a BigInteger
        // from all 136 digits for each element made [1, −1] over a smooth signal (every element cancelling) 13 times as slow
        // as [1, 1] over it.
        private static double ExactSum(double[] a, double[] b, int k, int from, int to, ref long[]? digits)
        {
            if (digits is null) digits = new long[AccumulatorDigits];      // all zero between calls
            int lo = AccumulatorDigits, hi = -1, pending = 0;
            for (int i = from; i <= to; i++)
            {
                var (ma, xa) = Decompose(a[i]);
                var (mb, xb) = Decompose(b[k - i]);
                if (ma == 0 || mb == 0) continue;
                bool negative = (ma < 0) != (mb < 0);
                long ua = Math.Abs(ma), ub = Math.Abs(mb);
                long ah = ua >> 26, al = ua & 0x3FFFFFF, bh = ub >> 26, bl = ub & 0x3FFFFFF; // each under 2^27
                int bit = xa + xb + 2148;
                lo = Math.Min(lo, bit >> 5);
                hi = Math.Max(hi, ((bit + 52) >> 5) + 2);
                AddAt(digits, ah * bh, bit + 52, negative);
                AddAt(digits, ah * bl + al * bh, bit + 26, negative);
                AddAt(digits, al * bl, bit, negative);
                // A digit takes under 2^34 a product; carried before it could pass 2^63.
                if (++pending == 1 << 24) { Carry(digits, lo, hi); pending = 0; }
            }
            if (hi < 0) return 0;                                           // not reached: TrySum settles every 0 product
            Carry(digits, lo, hi);                                          // the top digit keeps the sign
            bool negativeSum = digits[hi] < 0;
            if (negativeSum)
            {
                for (int i = lo; i <= hi; i++) digits[i] = -digits[i];
                Carry(digits, lo, hi);
            }
            for (; digits[hi] >> 32 != 0; hi++) { digits[hi + 1] += digits[hi] >> 32; digits[hi] &= 0xFFFFFFFFL; }
            double result = Round(digits, lo, hi);
            Array.Clear(digits, lo, hi - lo + 1);
            return negativeSum ? -result : result;
        }

        // Whether x·y is negative or −0 (the signs differ).
        private static bool NegativeProduct(double x, double y) => (BitConverter.DoubleToInt64Bits(x) ^ BitConverter.DoubleToInt64Bits(y)) < 0;

        private const int AccumulatorDigits = 136;                          // 4352 bits: products reach 2^4196 above 2^-2148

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

        // Digits lo..hi (each in [0, 2^32); the number they make times 2^-2148) rounded once to the nearest double, ties to
        // even, subnormals included.
        private static double Round(long[] digits, int lo, int hi)
        {
            while (hi >= lo && digits[hi] == 0) hi--;
            if (hi < lo) return 0;
            int top = 31;
            while ((digits[hi] >> top) == 0) top--;
            int lead = 32 * hi + top;                                       // the leading bit's position
            if (lead - 2148 > 1023) return double.PositiveInfinity;
            int ulp = Math.Max(lead - 52, 1074);                            // 2^-1074 sits at bit 1074
            int at = ulp >> 5, shift = ulp & 31;
            ulong m = ((ulong)Digit(digits, at) | (ulong)Digit(digits, at + 1) << 32) >> shift;
            if (shift > 0) m |= (ulong)Digit(digits, at + 2) << (64 - shift);
            m &= (1UL << 53) - 1;                                           // bits past the leading one are 0 already
            int half = ulp - 1, h = half >> 5;
            bool roundBit = ((digits[h] >> (half & 31)) & 1) != 0;
            bool sticky = (digits[h] & ((1L << (half & 31)) - 1)) != 0;
            for (int i = lo; i < h && !sticky; i++) sticky = digits[i] != 0;
            if (roundBit && (sticky || (m & 1) != 0)) m++;
            int e = ulp - 2148;                                             // −1074 to 971: m·2^e is exact, or ∞ past the range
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

        // Below 2^-970 a sum of subnormal products may have lost bits to rounding each one.
        private const double TinyResult = 1.0020841800044864E-292;          // 2^-970
        private const double MinNormal = 2.2250738585072014E-308;           // 2^-1022

        // a + b − 1 overflowed int for two long virtual lists (OverflowException, not an argument error).
        private static int ResultLength(IReadOnlyList<double> a, IReadOnlyList<double> b)
        {
            long length = (long)a.Count + b.Count - 1;
            if (length > ArrayMaxLength) throw new ArgumentException($"The result would have {length} elements, more than Array.MaxLength (0x7FFFFFC7; 0x7FEFFFFF on .NET Framework) holds.", nameof(b));
            return (int)length;
        }

        private static double FinitePeak(double[] x)
        {
            double peak = 0;
            for (int i = 0; i < x.Length; i++)
            {
                double v = Math.Abs(x[i]);
                if (v > peak && !double.IsInfinity(v)) peak = v;           // NaN fails v > peak
            }
            return peak;
        }

        private static bool AllFinite(double[] x)
        {
            for (int i = 0; i < x.Length; i++)
                if (double.IsInfinity(x[i]) || double.IsNaN(x[i])) return false;
            return true;
        }

        private static bool HasNonFinite(double[] a, double[] b, int k, int from, int to)
        {
            for (int i = from; i <= to; i++)
            {
                double x = a[i], y = b[k - i];
                if (double.IsInfinity(x) || double.IsNaN(x) || double.IsInfinity(y) || double.IsNaN(y)) return true;
            }
            return false;
        }

        /// <summary>
        /// Full cross-correlation of <paramref name="a"/> and <paramref name="b"/> (NumPy's <c>correlate(a, b, 'full')</c>).
        /// Element <c>k</c> is the overlap at lag <c>k - (b.Count - 1)</c>, so zero lag is element <c>b.Count - 1</c> (the
        /// center element only when the lengths are equal).
        /// </summary>
        public static double[] CrossCorrelate(IReadOnlyList<double> a, IReadOnlyList<double> b)
        {
            if (a is null) throw new ArgumentNullException(nameof(a));
            if (b is null) throw new ArgumentNullException(nameof(b));
            if (a.Count == 0 || b.Count == 0) return Array.Empty<double>();
            ResultLength(a, b);                                             // before the reversed copy is allocated
            // Cross-correlation is convolution with the second sequence reversed.
            var reversed = new double[b.Count];
            for (int i = 0; i < b.Count; i++) reversed[i] = b[b.Count - 1 - i];
            return Convolve(a, reversed);
        }
    }
}
