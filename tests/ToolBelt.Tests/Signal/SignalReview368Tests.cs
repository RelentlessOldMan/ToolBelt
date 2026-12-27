using System;
using System.Diagnostics;
using System.Numerics;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 368 (Signal analysis, thirtieth pass). Each test failed before its fix, or guards a new
    // path against an exact reference. Timing tests time the slow and the plain input in turns, so a burst of load slows
    // both.
    public sealed class SignalReview368Tests
    {
        // The best of five runs of each, in turns, after at least three of each and 300 ms to warm up (so the JIT has moved
        // both to their final tier): (slow, plain) in ms.
        private static (double, double) TimePair(Action slow, Action plain)
        {
            var warm = Stopwatch.StartNew();
            for (int i = 0; i < 3 || warm.ElapsedMilliseconds < 300; i++) { slow(); plain(); }
            double a = double.MaxValue, b = double.MaxValue;
            for (int i = 0; i < 5; i++)
            {
                var watch = Stopwatch.StartNew();
                slow();
                a = Math.Min(a, watch.Elapsed.TotalMilliseconds);
                watch.Restart();
                plain();
                b = Math.Min(b, watch.Elapsed.TotalMilliseconds);
            }
            return (a, b);
        }

        // Three attempts, each side's best over all of them compared once: load only slows code, and passing on
        // any one attempt let a burst that slowed only the plain runs pass slow code (R387-1, round 389).
        private static void CheckFast(Action slow, Action plain, double bound, double slack, string what)
        {
            string seen = "";
            double a = double.MaxValue, b = double.MaxValue;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                var (x, y) = TimePair(slow, plain);
                a = Math.Min(a, x);
                b = Math.Min(b, y);
                seen += " " + x + "/" + y + " ms";
            }
            if (!(a < bound * b + slack)) throw new CheckFailedException(what + ", slow/plain:" + seen);
        }

        // x as an integer mantissa times a power of two.
        private static (long Mantissa, int Exponent) Decompose(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int exp = (int)((bits >> 52) & 0x7FF);
            long man = bits & 0xFFFFFFFFFFFFFL;
            if (exp == 0) exp = 1; else man |= 1L << 52;
            return (bits < 0 ? -man : man, exp - 1075);
        }

        // x in units of 2^-1074.
        private static BigInteger Units(double x)
        {
            var (m, e) = Decompose(x);
            return new BigInteger(m) << (e + 1074);
        }

        // m·2^e rounded once to the nearest double, ties to even.
        private static double Nearest(BigInteger m, int e)
        {
            if (m.IsZero) return 0;
            bool negative = m.Sign < 0;
            if (negative) m = -m;
            int bits = (int)Math.Ceiling(BigInteger.Log(m + 1, 2));
            while (BigInteger.One << bits <= m) bits++;
            while (bits > 0 && BigInteger.One << (bits - 1) > m) bits--;
            int top = bits - 1 + e;
            if (top > 1023) return negative ? double.NegativeInfinity : double.PositiveInfinity;
            int ulp = Math.Max(top - 52, -1074), shift = ulp - e;
            BigInteger q;
            if (shift <= 0) q = m << -shift;
            else
            {
                q = m >> shift;
                BigInteger rem = m - (q << shift), half = BigInteger.One << (shift - 1);
                if (rem > half || (rem == half && !q.IsEven)) q++;
            }
            double r = (double)q * Math.Pow(2, ulp);
            return negative ? -r : r;
        }

        private static void Same(double got, double want, string what)
        {
            if (BitConverter.DoubleToInt64Bits(got) != BitConverter.DoubleToInt64Bits(want))
                throw new CheckFailedException(what + ": " + got.ToString("R") + " for " + want.ToString("R"));
        }

        // A double with a random mantissa and sign at 2^exponent.
        private static double At(Random rng, int exponent)
            => (rng.Next(2) == 0 ? -1 : 1) * (1 + rng.NextDouble()) * Math.Pow(2, exponent);

        // ---------- PhaseUnwrap.Unwrap: huge phases ----------

        // The unwrap as round 366 left it, its remainders taken with %.
        private static double[] UnwrapWithFmod(double[] phase)
        {
            const double Turn = 2 * Math.PI;
            var result = new double[phase.Length];
            result[0] = phase[0];
            double half = 0;
            for (int i = 1; i < phase.Length; i++)
            {
                double delta = phase[i] - phase[i - 1];
                if (Math.Abs(delta) >= Math.PI)
                {
                    double h = double.IsInfinity(delta) ? phase[i] * 0.5 - phase[i - 1] * 0.5 : delta * 0.5;
                    double rest = double.IsInfinity(delta) ? 2 * (h % Math.PI) : delta % Turn;
                    if (rest > Math.PI) rest -= Turn;
                    else if (rest < -Math.PI) rest += Turn;
                    half += rest * 0.5 - h;
                }
                double correction = 2 * half;
                result[i] = double.IsInfinity(correction) ? 2 * (phase[i] * 0.5 + half) : phase[i] + correction;
            }
            return result;
        }

        // Past 2^54 the remainder is now skipped (it cannot change the result there): against the unwrap with % at every
        // exponent, half the trials near that limit, both signs, and differences past double.MaxValue.
        public void Unwrap_HugePhases_MatchFmod()
        {
            var rng = new Random(3681);
            for (int trial = 0; trial < 4000; trial++)
            {
                var phase = new double[2 + rng.Next(8)];
                int top = trial % 2 == 0 ? 50 + rng.Next(8) : rng.Next(1024);
                for (int i = 0; i < phase.Length; i++)
                {
                    phase[i] = At(rng, Math.Max(-20, top - rng.Next(70)));
                    if (rng.Next(4) == 0) phase[i] = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(phase[i]) & ~0xFFFFFFFL);
                }
                double[] got, want;
                try { want = UnwrapWithFmod(phase); }
                catch (ArgumentException) { continue; }
                if (Array.Exists(want, double.IsInfinity) || Array.Exists(want, double.IsNaN)) continue;
                got = PhaseUnwrap.Unwrap(phase);
                for (int i = 0; i < phase.Length; i++) Same(got[i], want[i], "trial " + trial + ", [" + i + "]");
            }
        }

        // % took a step per bit of the difference's exponent past 2π's: phases near 1e307 took 12.5 to 16 times as long as
        // ordinary ones, near 1e200 11 times.
        public void Unwrap_HugePhases_AreFast()
        {
            var rng = new Random(3682);
            var huge = new double[200000];
            var large = new double[huge.Length];
            var plain = new double[huge.Length];
            for (int i = 0; i < huge.Length; i++)
            {
                huge[i] = (rng.NextDouble() - 0.5) * 1e307;
                large[i] = (rng.NextDouble() - 0.5) * 1e200;
                plain[i] = (rng.NextDouble() - 0.5) * 100;
            }
            CheckFast(() => PhaseUnwrap.Unwrap(huge), () => PhaseUnwrap.Unwrap(plain), BoundUnwrap, 5, "phases near 1e307");
            CheckFast(() => PhaseUnwrap.Unwrap(large), () => PhaseUnwrap.Unwrap(plain), BoundUnwrap, 5, "phases near 1e200");
        }

        private const double BoundUnwrap = 4;

        // ---------- Quantizer.Code: values on a code edge ----------

        // The code by brute force: ⌊(v − min)·2ᴺ / (max − min)⌋, clamped.
        private static int ExactCode(double v, int bits, double min, double max)
        {
            BigInteger num = (Units(v) - Units(min)) << bits, den = Units(max) - Units(min);
            if (num.Sign < 0) return 0;
            BigInteger q = num / den;
            return q >= (1 << bits) - 1 ? (1 << bits) - 1 : (int)q;
        }

        // The sign at an edge is now taken exactly in doubles: against brute force on edges, an ulp either side, and inside.
        public void Code_EdgeValues_MatchExact()
        {
            var rng = new Random(3683);
            for (int trial = 0; trial < 3000; trial++)
            {
                int bits = 1 + rng.Next(30), scale = rng.Next(-400, 400);
                double min = At(rng, scale), max = min + Math.Abs(At(rng, scale + rng.Next(-3, 4)));
                if (rng.Next(3) == 0) min = -Math.Abs(min);
                if (!(max > min) || double.IsInfinity(max - min)) continue;
                var q = new Quantizer(bits, min, max);
                for (int j = 0; j < 8; j++)
                {
                    long edge = (long)(rng.NextDouble() * ((1L << bits) + 1));
                    double v = min + edge * ((max - min) / (1L << bits));
                    long b = BitConverter.DoubleToInt64Bits(v);
                    if (j % 4 == 1) v = BitConverter.Int64BitsToDouble(b + 1);
                    if (j % 4 == 2) v = BitConverter.Int64BitsToDouble(b - 1);
                    if (j % 4 == 3) v = min + rng.NextDouble() * (max - min);
                    if (double.IsInfinity(v) || double.IsNaN(v)) continue;
                    int got = q.Code(v), want = ExactCode(v, bits, min, max);
                    if (got != want) throw new CheckFailedException("trial " + trial + ", " + bits + " bits over [" + min.ToString("R") + ", " + max.ToString("R") + "], " + v.ToString("R") + ": " + got + " for " + want);
                }
            }
        }

        // An edge within 2^-100 or so of 0 (min = −a, max ≈ a·(L − k)/k, edge k) and a few ulps either side: the five parts'
        // sum is tiny but not 0, so its sign is the top part's of the expansion. Against brute force.
        public void Code_EdgesNearZero_MatchExact()
        {
            var rng = new Random(3694);
            for (int trial = 0; trial < 3000; trial++)
            {
                int bits = 2 + rng.Next(29);
                long levels = 1L << bits, k = Math.Min(levels - 1, 1 + 2 * (long)(rng.NextDouble() * (levels / 2)));
                double a = Math.Abs(At(rng, rng.Next(-300, 300))), min = -a, max = a * (levels - k) / k;
                if (rng.Next(2) == 0)
                {
                    min = -max;
                    max = a;
                    k = levels - k;
                }
                if (!(max > min) || double.IsInfinity(max - min)) continue;
                var q = new Quantizer(bits, min, max);
                BigInteger units = Units(min) * (levels - k) + Units(max) * k;     // the edge times 2^(1074 + bits)
                double edge = 0;
                if (!units.IsZero)
                {
                    int shift = Math.Max(0, (int)BigInteger.Log(BigInteger.Abs(units), 2) - 60);
                    edge = TimesPowerOfTwo((double)(units >> shift), shift - 1074 - bits);
                }
                for (int j = -3; j <= 3; j++)
                {
                    double v = edge == 0 ? j * double.Epsilon : BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(edge) + j);
                    int got = q.Code(v), want = ExactCode(v, bits, min, max);
                    if (got != want) throw new CheckFailedException("trial " + trial + ", " + bits + " bits over [" + min.ToString("R") + ", " + max.ToString("R") + "], " + v.ToString("R") + ": " + got + " for " + want);
                }
            }
        }

        // x·2^n, in steps that stay exact until the last.
        private static double TimesPowerOfTwo(double x, int n)
        {
            for (; n > 500; n -= 500) x *= Math.Pow(2, 500);
            for (; n < -500; n += 500) x *= Math.Pow(2, -500);
            return x * Math.Pow(2, n);
        }

        // Edges ±r·2^-j of [−r, r] (on an edge, their parts inexact, the exact sign taken from all five parts) and an ulp
        // either side, against brute force.
        public void Code_EdgesOfSymmetricRanges_MatchExact()
        {
            var rng = new Random(3690);
            for (int trial = 0; trial < 4000; trial++)
            {
                int bits = 2 + rng.Next(29);
                double r = Math.Abs(At(rng, rng.Next(-300, 300)));
                var q = new Quantizer(bits, -r, r);
                for (int k = 0; k < 6; k++)
                {
                    double v = (rng.Next(2) == 0 ? r : -r) * Math.Pow(2, -1 - rng.Next(bits - 1));
                    long b = BitConverter.DoubleToInt64Bits(v);
                    if (k % 3 == 1) v = BitConverter.Int64BitsToDouble(b + 1);
                    if (k % 3 == 2) v = BitConverter.Int64BitsToDouble(b - 1);
                    int got = q.Code(v), want = ExactCode(v, bits, -r, r);
                    if (got != want) throw new CheckFailedException("trial " + trial + ", " + bits + " bits over ±" + r.ToString("R") + ", " + v.ToString("R") + ": " + got + " for " + want);
                }
            }
        }

        // A value on an edge whose parts were inexact (the sum exactly 0) went to BigIntegers: over [−0.7, 0.7] at 16 bits the
        // edges ±0.7·2^-j took 12.7 times as long as values inside a code.
        public void Code_EdgeValues_AreFast()
        {
            var rng = new Random(3684);
            var q = new Quantizer(16, -0.7, 0.7);
            var edges = new double[100000];
            var inside = new double[edges.Length];
            for (int i = 0; i < edges.Length; i++)
            {
                edges[i] = (i % 2 == 0 ? 0.7 : -0.7) * Math.Pow(2, -1 - (i / 2) % 16);
                inside[i] = (rng.NextDouble() - 0.5) * 1.4;
            }
            int sink = 0;
            CheckFast(() => { foreach (double v in edges) sink += q.Code(v); }, () => { foreach (double v in inside) sink += q.Code(v); }, BoundCode, 0.3, "values on code edges");
        }

        private const double BoundCode = 3;

        // Beyond the grid path (a step past 2^900, so the edges above scaled by 2^930) an edge's sign was taken from the
        // five-part sum, about 12 times as long as inside a code but not the 92 of BigIntegers. Round 369's NearSign
        // takes them now (SignalReview369Tests times it closer).
        public void Code_EdgesBeyondTheGrid_AreBounded()
        {
            var rng = new Random(3702);
            double scale = Math.Pow(2, 930);
            var q = new Quantizer(16, -0.7 * scale, 0.7 * scale);
            var edges = new double[100000];
            var inside = new double[edges.Length];
            for (int i = 0; i < edges.Length; i++)
            {
                edges[i] = (i % 2 == 0 ? 0.7 : -0.7) * scale * Math.Pow(2, -1 - (i / 2) % 15);
                inside[i] = (rng.NextDouble() - 0.5) * 1.4 * scale;
            }
            int sink = 0;
            CheckFast(() => { foreach (double v in edges) sink += q.Code(v); }, () => { foreach (double v in inside) sink += q.Code(v); }, 25, 0.3, "edges with a step past 2^900");
        }

        // Values near 2^-95 over ±2^920 (a step past 2^900, off the grid path) are near the edge at 0 and far above the
        // under-limit: their error bound, size·2^-50, would be subnormal, so it is compared as |z|·2^49 against size.
        // Against values on the edges nearest 0, which take the same sums.
        public void Code_TinyValuesBeyondTheGrid_AreFast()
        {
            var rng = new Random(3703);
            double top = Math.Pow(2, 920);
            var q = new Quantizer(16, -top, top);
            var tiny = new double[100000];
            var edges = new double[tiny.Length];
            for (int i = 0; i < tiny.Length; i++)
            {
                tiny[i] = (rng.NextDouble() - 0.5) * Math.Pow(2, -94);
                edges[i] = (rng.Next(2) == 0 ? -1 : 1) * (1 + rng.Next(8)) * Math.Pow(2, 905);
            }
            int sink = 0;
            CheckFast(() => { foreach (double v in tiny) sink += q.Code(v); }, () => { foreach (double v in edges) sink += q.Code(v); }, 2, 0.3, "values near 2^-95 over ±2^920");
        }

        // Through the sums, values on code edges still took 12 times as long as values inside a code (on .NET Framework
        // and .NET 8 alike; the test above had 5 ms of slack), and 0, the most common sample, is on the middle edge. On a
        // grid range (the step exact, min a whole number of steps) an edge is now checked with one product.
        public void Code_ZerosOnAGridRange_AreFast()
        {
            var rng = new Random(3700);
            var q = new Quantizer(16, -1, 1);
            var zeros = new double[100000];
            var inside = new double[zeros.Length];
            for (int i = 0; i < inside.Length; i++) inside[i] = (rng.NextDouble() - 0.5) * 2;
            int sink = 0;
            CheckFast(() => { foreach (double v in zeros) sink += q.Code(v); }, () => { foreach (double v in inside) sink += q.Code(v); }, 3, 0.3, "zeros over [−1, 1]");
        }

        // Grid ranges (step a few bits times a power of two, min = −M·step) and ranges off one (min or max an ulp off,
        // max − min or M·step inexact), the step inside and outside 2^±900: edges, an ulp or three either side, 0, tiny values and
        // random ones, against brute force. A step past 2^996 overflowed the split without a fused multiply-add.
        public void Code_GridRanges_MatchExact()
        {
            var rng = new Random(3701);
            for (int trial = 0; trial < 6000; trial++)
            {
                int bits = 1 + rng.Next(30);
                int e = trial % 10 == 0 ? (rng.Next(2) == 0 ? -1000 + rng.Next(40) : 1022 - bits - rng.Next(120)) : -890 + rng.Next(1770);
                // a full-width step makes −m·step inexact; m = 2ᴺ − 1 puts max at step, so an ulp on it makes max − min inexact
                double step = trial % 7 == 5 ? Math.Abs(At(rng, e)) : (1 + 2 * rng.Next(1 << 20)) * Math.Pow(2, e);
                long m = trial % 5 == 4 ? (1L << bits) - 1 : trial % 3 == 0 ? 0 : trial % 3 == 1 ? 1L << (bits - 1) : (long)(rng.NextDouble() * (1L << rng.Next(31)));
                double min = -m * step, max = min + (1L << bits) * step;
                if (double.IsInfinity(min) || double.IsInfinity(max) || min == 0 && step * (1L << bits) == 0) continue;
                switch (trial % 4)
                {
                    case 1: min = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(min) + (rng.Next(2) == 0 ? 1 : -1)); break;
                    case 2: max = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(max) + (rng.Next(2) == 0 ? 1 : -1)); break;
                }
                if (!(max > min) || double.IsNaN(min) || double.IsNaN(max)) continue;
                Quantizer q;
                try { q = new Quantizer(bits, min, max); }
                catch (ArgumentOutOfRangeException) { continue; }
                for (int j = 0; j < 12; j++)
                {
                    long edge = (long)(rng.NextDouble() * ((1L << bits) + 1));
                    double v = (edge - m) * step;
                    long b = BitConverter.DoubleToInt64Bits(v);
                    int d = 1 + rng.Next(3);
                    if (j % 6 == 1) v = BitConverter.Int64BitsToDouble(b + d);
                    if (j % 6 == 2) v = BitConverter.Int64BitsToDouble(b - d);
                    if (j % 6 == 3) v = j % 12 == 3 ? 0.0 : -0.0;
                    if (j % 6 == 4) v = (rng.Next(2) == 0 ? -1 : 1) * double.Epsilon * (1 + rng.Next(1 << 20)) * Math.Pow(2, rng.Next(1000));
                    if (j % 6 == 5) v = min + rng.NextDouble() * (max / 2 - min / 2) * 2;
                    if (double.IsInfinity(v) || double.IsNaN(v)) continue;
                    int got = q.Code(v), want = ExactCode(v, bits, min, max);
                    if (got != want) throw new CheckFailedException("trial " + trial + ", " + bits + " bits over [" + min.ToString("R") + ", " + max.ToString("R") + "], " + v.ToString("R") + ": " + got + " for " + want);
                }
            }
        }

        // Values near 1e-300 sit on the edge at 0 of [−1, 1], as 0 does, but their error bound was subnormal (a microcode
        // assist a use): Code on them took 26 to 33 times as long as on ordinary values, 5 to 7 times as long as on zeros.
        public void Code_TinyValuesOnAnEdge_AreFast()
        {
            var rng = new Random(3695);
            var q = new Quantizer(16, -1, 1);
            var tiny = new double[100000];
            var zeros = new double[tiny.Length];
            for (int i = 0; i < tiny.Length; i++) tiny[i] = (rng.NextDouble() - 0.5) * 1e-300;
            int sink = 0;
            CheckFast(() => { foreach (double v in tiny) sink += q.Code(v); }, () => { foreach (double v in zeros) sink += q.Code(v); }, 2, 0.3, "values near 1e-300");
        }

        // A value far below a wide range's step (±1e300, values near 1e-11) scaled to a subnormal, inexactly, and went to
        // BigIntegers: 50 times as long as zeros. Against brute force over ranges whose edge near 0 is at 0 or off it,
        // and ranges with an end too small to split.
        public void Code_ValuesFarBelowTheStep_MatchExact()
        {
            var rng = new Random(3698);
            for (int trial = 0; trial < 20000; trial++)
            {
                int bits = 1 + rng.Next(30);
                int top = 100 + rng.Next(922);
                double max = Math.Abs(At(rng, top));
                // the lower end the negated top, 0, another, or one so far under the top it is taken as 0 in the checks
                double min = trial % 4 == 0 ? -max : trial % 4 == 1 ? 0 : trial % 4 == 2 ? -Math.Abs(At(rng, 100 + rng.Next(922)))
                    : -Math.Abs(At(rng, Math.Max(-1074, top - 420 - rng.Next(600))));
                double v = trial % 7 == 0 ? double.Epsilon * (1 + rng.Next(5)) : At(rng, -1074 + rng.Next(1074));
                if (rng.Next(2) == 0) v = -v;
                // or on an edge away from 0 (rounded), where v's term counts
                if (trial % 5 == 0) v = min + rng.Next(1 << bits) * (max / (1 << bits) - min / (1 << bits));
                // or on the middle edge of a range just off symmetric, a sliver of a step from 0
                if (trial % 5 == 1)
                {
                    bits = 28 + rng.Next(3);
                    min = -max * (1 + Math.Pow(2, -20 - rng.Next(33)));
                    v = (min / 2 + max / 2) * (1 + (rng.Next(3) - 1) * 2.220446049250313E-16);
                }
                int got = new Quantizer(bits, min, max).Code(v), want = ExactCode(v, bits, min, max);
                if (got != want) throw new CheckFailedException("trial " + trial + ", " + bits + " bits over [" + min.ToString("R") + ", " + max.ToString("R") + "], " + v.ToString("R") + ": " + got + " for " + want);
            }
        }

        public void Code_ValuesFarBelowTheStep_AreFast()
        {
            var rng = new Random(3699);
            var q = new Quantizer(16, -1e300, 1e300);
            var small = new double[65536];
            var zeros = new double[small.Length];
            for (int i = 0; i < small.Length; i++) small[i] = (rng.NextDouble() - 0.5) * 1e-10;
            int sink = 0;
            CheckFast(() => { foreach (double v in small) sink += q.Code(v); }, () => { foreach (double v in zeros) sink += q.Code(v); }, 2, 0.3, "values near 1e-11 over ±1e300");
        }

        // ---------- FrequencyGrid.NearestBin: frequencies far from the rate ----------

        // The bin by brute force: ⌊f·N/fs + ½⌋, clamped to 0 .. N/2.
        private static int ExactBin(double f, int n, double fs)
        {
            BigInteger num = Units(f) * 2 * n + Units(fs), den = 2 * Units(fs);
            if (num.Sign < 0) return 0;
            BigInteger q = num / den;
            return q >= n / 2 ? n / 2 : (int)q;
        }

        // Signs that differ or sizes far apart now settle a midpoint comparison without BigIntegers: against brute force for
        // frequencies and rates at every exponent, both signs, and on midpoints.
        public void NearestBin_AnyScale_MatchesExact()
        {
            var rng = new Random(3685);
            for (int trial = 0; trial < 20000; trial++)
            {
                int n = 1 + rng.Next(1 << rng.Next(1, 31));
                double fs = Math.Abs(At(rng, rng.Next(-1074, 1024)));
                double f;
                switch (rng.Next(4))
                {
                    case 0: f = At(rng, rng.Next(-1074, 1024)); break;
                    case 1: f = (rng.Next(n + 2) + 0.5) * (fs / n); break;
                    case 2: f = Math.Abs(At(rng, (int)Math.Floor(Math.Log(fs, 2)) - rng.Next(60))); break;
                    default: f = rng.Next(n) * (fs / n); break;
                }
                if (double.IsInfinity(f) || double.IsNaN(f) || double.IsInfinity(fs) || fs == 0) continue;
                int got = FrequencyGrid.NearestBin(f, n, fs), want = ExactBin(f, n, fs);
                if (got != want) throw new CheckFailedException("trial " + trial + ": NearestBin(" + f.ToString("R") + ", " + n + ", " + fs.ToString("R") + ") = " + got + " for " + want);
            }
        }

        // A frequency under 2^-900 a little more than 2^30 below a rate in the split range, with FFT lengths near 2^30, puts
        // the midpoint comparison right at the size gap that settles it: against brute force.
        public void NearestBin_GapsNearTheLimit_MatchExact()
        {
            var rng = new Random(3691);
            for (int trial = 0; trial < 20000; trial++)
            {
                int n = (1 << 27) + rng.Next((1 << 30) - (1 << 27));
                double fs = Math.Abs(At(rng, -900 + rng.Next(30)));
                int g = (int)Math.Floor(Math.Log(2.0 * n, 2)) + rng.Next(-1, 3);
                double f = Math.Abs(At(rng, (int)Math.Floor(Math.Log(fs, 2)) - g));
                int got = FrequencyGrid.NearestBin(f, n, fs), want = ExactBin(f, n, fs);
                if (got != want) throw new CheckFailedException("trial " + trial + ": NearestBin(" + f.ToString("R") + ", " + n + ", " + fs.ToString("R") + ") = " + got + " for " + want);
            }
        }

        // A frequency near 1e-281 at a rate of 1 went to BigIntegers: 7.5 to 9 times as long as an ordinary one.
        public void NearestBin_TinyFrequencies_AreFast()
        {
            var rng = new Random(3686);
            var tiny = new double[200000];
            var plain = new double[tiny.Length];
            for (int i = 0; i < tiny.Length; i++)
            {
                tiny[i] = (1 + rng.NextDouble()) * Math.Pow(2, -1000 + rng.Next(80));
                plain[i] = rng.NextDouble() * 0.5;
            }
            int sink = 0;
            CheckFast(() => { foreach (double f in tiny) sink += FrequencyGrid.NearestBin(f, 1024, 1); }, () => { foreach (double f in plain) sink += FrequencyGrid.NearestBin(f, 1024, 1); }, BoundBin, 5, "frequencies near 1e-290");
        }

        private const double BoundBin = 2.5;

        // ---------- Window.CoherentGain: windows far from 1 ----------

        // The mean by brute force, rounded once.
        private static double ExactMean(double[] w)
        {
            BigInteger sum = BigInteger.Zero;
            foreach (double v in w) sum += Units(v);
            if (sum.IsZero) return Array.TrueForAll(w, v => BitConverter.DoubleToInt64Bits(v) < 0) ? -0.0 : 0.0;   // −0 only from −0s
            BigInteger q = BigInteger.DivRem(BigInteger.Abs(sum) << 1200, w.Length, out BigInteger rem);
            q = 2 * q + (rem.IsZero ? 0 : 1);
            double r = Nearest(q, -1074 - 1201);
            return sum.Sign < 0 ? -r : r;
        }

        // Windows far from 1 are now worked 2^600 up or down first: against brute force at every scale, with mixed entries.
        public void CoherentGain_AnyScale_MatchesExact()
        {
            var rng = new Random(3687);
            for (int trial = 0; trial < 3000; trial++)
            {
                int n = 1 + rng.Next(rng.Next(2) == 0 ? 8 : 200), top = rng.Next(-1074, 1024);
                var w = new double[n];
                for (int i = 0; i < n; i++)
                {
                    int e = Math.Max(-1074, top - (rng.Next(3) == 0 ? rng.Next(1100) : rng.Next(4)));
                    w[i] = rng.Next(8) == 0 ? 0 : At(rng, e);
                    if (double.IsInfinity(w[i])) w[i] = double.MaxValue;
                }
                if (rng.Next(4) == 0) w[rng.Next(n)] = -w[rng.Next(n)];
                Same(Window.CoherentGain(w), ExactMean(w), "trial " + trial + ", n " + n + ", top 2^" + top);
            }
        }

        // A huge window with one entry under 2^-422 that breaks a tie: [X, X + ulp, t, 0] has the mean X/2 + ulp/4 + t/4,
        // halfway between doubles but for t. Worked 2^600 down, t would be lost; and [X, X + ulp, a, a, −b, 0, 0, 0] with
        // a = 5·2^-477 and b = 11·2^-477, whose tiny entries each round up to 2^-1074 there, a sum of the wrong sign; and
        // [X, −X, t], whose sum there would be exactly 0. Against brute force.
        public void CoherentGain_TinyEntryBreaksATie_MatchesExact()
        {
            var rng = new Random(3692);
            for (int trial = 0; trial < 3000; trial++)
            {
                double x = (1 + 2 * rng.Next(1 << 30) * Math.Pow(2, -52)) * Math.Pow(2, 302 + rng.Next(719));
                double next = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(x) + 1);
                double t = (rng.Next(2) == 0 ? 1 : -1) * Math.Pow(2, -423 - rng.Next(651));
                double a = (rng.Next(2) == 0 ? 5 : -5) * Math.Pow(2, -477), b = -a / 5 * 11;
                var w = trial % 3 == 0 ? new[] { x, next, t, 0 } : trial % 3 == 1 ? new[] { x, next, a, a, b, 0, 0, 0 } : new[] { x, -x, t };
                for (int i = w.Length - 1; i > 0; i--)
                {
                    int j = rng.Next(i + 1);
                    (w[i], w[j]) = (w[j], w[i]);
                }
                Same(Window.CoherentGain(w), ExactMean(w), "trial " + trial);
            }
        }

        // Hann times 1e300 went exact (its mean past 2^990/n), 47 times as long as Hann itself; times 1e-300 its errors were
        // subnormal, 11.5 times as long.
        public void CoherentGain_ScaledWindows_AreFast()
        {
            var hann = Window.Create(WindowType.Hann, 200001);
            var big = new double[hann.Length];
            var small = new double[hann.Length];
            for (int i = 0; i < hann.Length; i++)
            {
                big[i] = hann[i] * 1e300;
                small[i] = hann[i] * 1e-300;
            }
            double sink = 0;
            CheckFast(() => sink += Window.CoherentGain(big), () => sink += Window.CoherentGain(hann), BoundGain, 2, "Hann times 1e300");
            CheckFast(() => sink += Window.CoherentGain(small), () => sink += Window.CoherentGain(hann), BoundGain, 2, "Hann times 1e-300");
        }

        private const double BoundGain = 3;

        // ---------- Convolution.Convolve: huge inputs ----------

        // The documented answer: the plain sum (each product added in turn from −0), except that an element that cancels
        // (its terms' magnitudes over 1024 times it), overflows or falls under 2^-970 is the exact sum rounded once.
        private static double[] ExactConvolution(double[] a, double[] b)
        {
            var result = new double[a.Length + b.Length - 1];
            var magnitude = new double[result.Length];
            for (int k = 0; k < result.Length; k++) result[k] = -0.0;
            for (int i = 0; i < a.Length; i++)
                for (int j = 0; j < b.Length; j++)
                {
                    result[i + j] += a[i] * b[j];
                    magnitude[i + j] += Math.Abs(a[i] * b[j]);
                }
            bool anyProduct = Array.Exists(a, v => v != 0) && Array.Exists(b, v => v != 0);
            for (int k = 0; k < result.Length; k++)
            {
                double r = result[k];
                bool plain = !double.IsInfinity(r) && !double.IsNaN(r) && Math.Abs(r) >= 1.0020841800044864E-292;   // 2^-970
                if (plain ? !(magnitude[k] / 1024 > Math.Abs(r)) : !anyProduct) continue;
                BigInteger sum = BigInteger.Zero;
                bool any = false, negativeZeros = true;                     // a product with no 0 factor; every one −0
                for (int i = Math.Max(0, k - (b.Length - 1)); i <= Math.Min(a.Length - 1, k); i++)
                {
                    var (ma, ea) = Decompose(a[i]);
                    var (mb, eb) = Decompose(b[k - i]);
                    if (ma != 0 && mb != 0) { sum += new BigInteger(ma) * mb << (ea + eb + 2148); any = true; }
                    negativeZeros &= (BitConverter.DoubleToInt64Bits(a[i]) < 0) != (BitConverter.DoubleToInt64Bits(b[k - i]) < 0);
                }
                result[k] = !any && negativeZeros ? -0.0 : Nearest(sum, -2148);
            }
            return result;
        }

        // Products past 2^1000 or sums past double.MaxValue are now worked 2^600 down: against brute force, inputs from 2^400
        // to 2^1023 with smaller entries mixed in, half of them a smooth signal against a difference kernel (every element
        // cancelling, so summed exactly).
        public void Convolve_HugeInputs_MatchExact()
        {
            var rng = new Random(3688);
            for (int trial = 0; trial < 3000; trial++)
            {
                int top = 400 + rng.Next(624);
                var a = new double[1 + rng.Next(12)];
                var b = new double[1 + rng.Next(12)];
                foreach (var x in new[] { a, b })
                    for (int i = 0; i < x.Length; i++)
                    {
                        int e = Math.Min(1023, top - (rng.Next(3) == 0 ? rng.Next(1400) : rng.Next(3)));
                        x[i] = rng.Next(8) == 0 ? 0 : At(rng, Math.Max(-1074, e));
                        if (double.IsInfinity(x[i])) x[i] = double.MaxValue;
                    }
                if (trial % 2 == 0)
                {
                    double y = At(rng, top - 1 - rng.Next(3)), level = At(rng, top - 2 - rng.Next(3)), step = level * Math.Pow(2, -10 - rng.Next(40));
                    b = rng.Next(2) == 0 ? new[] { y, -y } : new[] { y, -2 * y, y };
                    for (int i = 0; i < a.Length; i++) a[i] = level + (rng.Next(2) == 0 ? i : -i) * step * rng.Next(1, 4);
                }
                var got = Convolution.Convolve(a, b);
                var want = ExactConvolution(a, b);
                for (int k = 0; k < want.Length; k++) Same(got[k], want[k], "trial " + trial + ", element " + k);
            }
        }

        // [A, −A, A] ∗ [C, C, D] cancels to A·D at element 2, its other products past 2^1000, with D under 2^-422: worked
        // 2^600 down, the scale must go on A (D would lose bits). A at or past 2^995 is refused unscaled, so half the trials
        // keep it under. Against brute force.
        public void Convolve_HugeWithASmallFactor_MatchesExact()
        {
            var rng = new Random(3693);
            for (int trial = 0; trial < 3000; trial++)
            {
                int ea = trial % 2 == 0 ? 996 + rng.Next(23) : 960 + rng.Next(34);
                double a = At(rng, ea), c = At(rng, trial % 2 == 0 ? 5 + rng.Next(4) : 1002 - ea + rng.Next(18));
                double d = At(rng, -423 - rng.Next(600));
                var x = new[] { a, -a, a };
                var y = new[] { c, c, d };
                var got = Convolution.Convolve(x, y);
                var want = ExactConvolution(x, y);
                for (int k = 0; k < want.Length; k++) Same(got[k], want[k], "trial " + trial + ", element " + k);
            }
        }

        // [A, A, s] ∗ [t, B, −B] is s·t at element 2, its other products past 2^1000 and cancelling. Worked 2^600 down, s or
        // t (both under 2^-475) went to 0 and its product was dropped: 1e-300 + 1e310 − 1e310 gave 0. A third of the trials
        // have s from 2^-474 to 2^-424 and t far larger: only t, the larger, may be scaled (s would lose bits). Against
        // brute force, and through CrossCorrelate.
        public void Convolve_CancellingHugeWithTinyPairs_MatchExact()
        {
            var rng = new Random(3697);
            for (int trial = 0; trial < 3000; trial++)
            {
                double a = At(rng, 480 + rng.Next(40)), b = At(rng, 1001 - 480 + rng.Next(40));
                double s = At(rng, -476 - rng.Next(300)), t = At(rng, -476 - rng.Next(300));
                if (trial % 3 == 2)
                {
                    s = At(rng, -474 + rng.Next(51));
                    t = At(rng, 100 + rng.Next(400));
                }
                if (trial % 2 == 0) s = -s;
                var x = new[] { a, a, s };
                var y = new[] { t, b, -b };
                var got = Convolution.Convolve(x, y);
                var want = ExactConvolution(x, y);
                for (int k = 0; k < want.Length; k++) Same(got[k], want[k], "trial " + trial + ", element " + k);
            }
            var c = Convolution.CrossCorrelate(new[] { 1e160, 1e160, 1e-150 }, new[] { -1e150, 1e150, -1e-150 });
            var w = ExactConvolution(new[] { 1e160, 1e160, 1e-150 }, new[] { -1e-150, 1e150, -1e150 });
            for (int k = 0; k < w.Length; k++) Same(c[k], w[k], "CrossCorrelate, element " + k);
        }

        // A window under 2^-300 that sums to exactly 0 had its mean settled as 0 there, but 0 is under 2^-422 and was sent to
        // the exact sum: 37 times as long as the same window at 1.
        public void CoherentGain_ZeroSumTinyWindows_AreFast()
        {
            var hann = Window.Create(WindowType.Hann, 200001);
            var zero = new double[hann.Length - 1];
            var tiny = new double[zero.Length];
            for (int i = 0; i + 1 < zero.Length; i += 2)
            {
                zero[i] = hann[i + 1];
                zero[i + 1] = -hann[i + 1];
                tiny[i] = zero[i] * 1e-200;
                tiny[i + 1] = zero[i + 1] * 1e-200;
            }
            if (Window.CoherentGain(tiny) != 0) throw new CheckFailedException("not 0: " + Window.CoherentGain(tiny).ToString("R"));
            double sink = 0;
            CheckFast(() => sink += Window.CoherentGain(tiny), () => sink += Window.CoherentGain(zero), 2, 0.3, "a zero-sum window times 1e-200");
        }

        // Hann times 1e300 with one entry under 2^-422 could not be worked 2^600 down (the entry would lose bits) and its mean
        // is past 2^990/n: it went exact, 50 to 60 times as long. It is now worked 2^64 down, every entry from 2^-958 exact.
        public void CoherentGain_HugeWithATinyEntry_IsFast()
        {
            var hann = Window.Create(WindowType.Hann, 200001);
            var big = new double[hann.Length];
            for (int i = 0; i < big.Length; i++) big[i] = hann[i] * 1e300;
            var mixed = (double[])big.Clone();
            mixed[1] = 1e-200;
            double sink = 0;
            CheckFast(() => sink += Window.CoherentGain(mixed), () => sink += Window.CoherentGain(big), 2, 0.3, "Hann times 1e300 with 1e-200");
        }

        // Both inputs near 1e154 (products past 2^1000, many sums past double.MaxValue) went to the exact sum the slow way:
        // 8192 × 32 took 20 to 90 times as long as near 1. Such sums overflow, so they are still summed exactly, at about 6.
        // An alternating kernel near 2^505 over a smooth signal (products past 2^1000, sums that cancel and do not overflow)
        // is worked 2^600 down, about as fast as at 1 (the exact sum took 2.4 times as long).
        public void Convolve_HugeInputs_AreFast()
        {
            var rng = new Random(3689);
            var a = new double[8192];
            var b = new double[32];
            var bigA = new double[a.Length];
            var bigB = new double[b.Length];
            for (int i = 0; i < a.Length; i++) { a[i] = 2 * rng.NextDouble() - 1; bigA[i] = a[i] * 1e154; }
            for (int i = 0; i < b.Length; i++) { b[i] = 2 * rng.NextDouble() - 1; bigB[i] = b[i] * 1e154; }
            CheckFast(() => Convolution.Convolve(bigA, bigB), () => Convolution.Convolve(a, b), 12, 0.5, "inputs near 1e154");
            // an alternating kernel on a smooth signal cancels, so every element is summed exactly
            double scale = Math.Pow(2, 505);
            var kernel = new double[32];
            var bigKernel = new double[kernel.Length];
            for (int j = 0; j < kernel.Length; j++) { kernel[j] = j % 2 == 0 ? 0.7 : -0.7; bigKernel[j] = kernel[j] * scale; }
            for (int i = 0; i < a.Length; i++) { a[i] = Math.Sin(i * 1e-5); bigA[i] = a[i] * scale; }
            CheckFast(() => Convolution.Convolve(bigA, bigKernel), () => Convolution.Convolve(a, kernel), 1.6, 0.3, "an alternating kernel near 2^505");
        }

        // An element near 2^1022 whose terms' magnitudes sum past double.MaxValue (each product near 2^1019.5, 20 positive
        // and 12 negative, alternating so no partial sum overflows) does not cancel, but that sum overflowed and ∞ > |r|
        // sent it to the exact sum: 8192 × 32 took several times as long as the same 2^600 down.
        public void Convolve_MagnitudesPastTheRange_AreFast()
        {
            var rng = new Random(3696);
            double unit = Math.Pow(2, 509.75);
            var a = new double[8192];
            var b = new double[32];
            var smallA = new double[a.Length];
            for (int i = 0; i < a.Length; i++) { a[i] = unit * (1 + rng.NextDouble() * 1e-3); smallA[i] = a[i] * Math.Pow(2, -600); }
            for (int j = 0; j < b.Length; j++) b[j] = (j % 2 == 0 || j >= 24 ? 1 : -1) * unit;
            var got = Convolution.Convolve(a, b);
            if (!(got[100] > 0 && got[100] < double.PositiveInfinity)) throw new CheckFailedException("element 100: " + got[100].ToString("R"));
            CheckFast(() => Convolution.Convolve(a, b), () => Convolution.Convolve(smallA, b), BoundConvolve, 0.3, "magnitudes past the range");
        }

        private const double BoundConvolve = 2;
    }
}
