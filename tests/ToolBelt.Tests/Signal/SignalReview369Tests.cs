using System;
using System.Diagnostics;
using System.Numerics;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 369 (Signal analysis, thirty-first pass). Each test failed before its fix, or guards a new
    // path against an exact reference. Timing tests time the slow and the plain input in turns, so a burst of load slows
    // both.
    public sealed class SignalReview369Tests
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

        // ±(1 + u)·2^exponent, u uniform in [0, 1).
        private static double At(Random rng, int exponent)
            => (rng.Next(2) == 0 ? -1 : 1) * (1 + rng.NextDouble()) * Math.Pow(2, exponent);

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

        // x moved by k ulps along the doubles (through 0 as well).
        private static double Ulps(double x, int k)
        {
            long b = BitConverter.DoubleToInt64Bits(x);
            long ordered = b < 0 ? long.MinValue - b : b;                  // monotonic in x, −0 and +0 both 0
            ordered += k;
            return BitConverter.Int64BitsToDouble(ordered < 0 ? long.MinValue - ordered : ordered);
        }

        // ---------- Quantizer.Code: code edges of ranges off the grid ----------

        // The code by brute force: ⌊(v − min)·2ᴺ / (max − min)⌋, clamped.
        private static int ExactCode(double v, int bits, double min, double max)
        {
            BigInteger num = (Units(v) - Units(min)) << bits, den = Units(max) - Units(min);
            if (num.Sign < 0) return 0;
            BigInteger q = num / den;
            return q >= (1 << bits) - 1 ? (1 << bits) - 1 : (int)q;
        }

        // Edge c of [min, max] at the given bits, rounded once.
        private static double EdgeOf(long c, int bits, double min, double max)
            => Nearest((Units(min) << bits) + c * (Units(max) - Units(min)), -1074 - bits);

        // Ranges off the grid (inexact ranges, ends not a whole number of steps, tiny ends, ranges far from 1 and spans
        // near double.MaxValue) against brute force: on edges rounded once (on dyadic edges too, often exact), a few ulps
        // either side, the ends and just past them, values near 0, and inside.
        public void Code_OffGridEdges_MatchExact()
        {
            var rng = new Random(3690);
            for (int trial = 0; trial < 6000; trial++)
            {
                int bits = 1 + rng.Next(30);
                int e = trial % 10 == 0 ? -1074 + rng.Next(80) : trial % 10 == 1 ? 1023 - rng.Next(8) : rng.Next(-600, 600);
                double max = At(rng, e), min;
                switch (rng.Next(6))
                {
                    case 5: min = -max; break;                                             // past 2^900 off the grid
                    case 0: min = -max * (0.5 + rng.NextDouble()); break;                  // straddling 0
                    case 1: min = max * rng.NextDouble(); break;                           // same sign
                    case 2: min = At(rng, e - rng.Next(1, 800)); break;                    // a tiny end
                    case 3: min = -At(rng, e - rng.Next(0, 60)); break;
                    default: min = At(rng, e + rng.Next(-3, 4)); break;
                }
                if (min > max) { double t = min; min = max; max = t; }
                Quantizer q;
                try { q = new Quantizer(bits, min, max); }
                catch (ArgumentException) { continue; }                                    // too narrow or too wide
                long levels = 1L << bits;
                for (int j = 0; j < 24; j++)
                {
                    double v;
                    int kind = j % 8;
                    long c = j < 8 ? (long)(rng.NextDouble() * (levels + 1)) : j < 16 ? levels / 2 : (levels * (1 + 2 * rng.Next(4))) / 8;
                    if (kind < 5) v = Ulps(EdgeOf(c, bits, min, max), kind == 0 ? 0 : kind == 1 ? 1 : kind == 2 ? -1 : kind == 3 ? 2 : -3);
                    else if (kind == 5) v = rng.Next(2) == 0 ? Ulps(min, rng.Next(-2, 3)) : Ulps(max, rng.Next(-2, 3));
                    else if (kind == 6) v = (rng.Next(2) == 0 ? -1 : 1) * Math.Pow(2, -1074 + rng.Next(1100)) * (1 + rng.NextDouble());
                    else v = min + rng.NextDouble() * (max / 2 - min / 2) * 2;
                    if (double.IsInfinity(v) || double.IsNaN(v)) continue;
                    int got = q.Code(v), want = ExactCode(v, bits, min, max);
                    if (got != want)
                        throw new CheckFailedException("trial " + trial + ", " + bits + " bits over [" + min.ToString("R") + ", " + max.ToString("R") + "], " + v.ToString("R") + ": " + got + " for " + want);
                }
            }
        }

        // An edge exactly at 0 on a range off the grid (a step past 2^900) whose products are inexact: min = −c·k and
        // max = (L − c)·k, k with 53 − N bits. There L·v·2^s for a small v is lost against the products' rounded sum, and the
        // doubles' sum is 0: only the exact sign puts v on its side. Values from 2^-1074 up, either side of 0.
        public void Code_ZeroEdgeOffTheGrid_MatchExact()
        {
            var rng = new Random(3694);
            for (int trial = 0; trial < 3000; trial++)
            {
                int bits = 2 + rng.Next(29);
                long levels = 1L << bits, c = 1 + 2 * (long)(rng.NextDouble() * (levels / 2));
                long mantissa = (1L << (52 - bits)) | ((long)(rng.NextDouble() * (1L << (52 - bits))) | 1);
                double k = mantissa * Math.Pow(2, 901 + rng.Next(1015 - 901 - bits) - (52 - bits));
                double min = -c * k, max = (levels - c) * k;
                var q = new Quantizer(bits, min, max);
                for (int j = 0; j < 16; j++)
                {
                    double v = (j % 2 == 0 ? -1 : 1) * Math.Pow(2, -1074 + rng.Next(1100)) * (1 + rng.NextDouble());
                    if (j == 0) v = 0;
                    int got = q.Code(v), want = ExactCode(v, bits, min, max);
                    if (got != want)
                        throw new CheckFailedException("trial " + trial + ", " + bits + " bits over [" + min.ToString("R") + ", " + max.ToString("R") + "], " + v.ToString("R") + ": " + got + " for " + want);
                }
            }
        }

        // Ranges whose small end is 2^-100 to 2^-400 of the large one (not tiny: it still splits): each edge is then a
        // double plus a part far below its ulp, so the double nearest it misses it by under 2^-100 of the parts' size and
        // NearSign's bound fails, leaving the sign to the exact five-part sum (its largest error term included). Against
        // brute force, at the double nearest each edge and an ulp either side.
        public void Code_NearlyDoubleEdges_MatchExact()
        {
            var rng = new Random(3704);
            for (int trial = 0; trial < 3000; trial++)
            {
                int bits = 1 + rng.Next(30), e = rng.Next(-400, 400);
                double big = (1 + rng.NextDouble()) * Math.Pow(2, e), small = (rng.Next(2) == 0 ? -1 : 1) * (1 + rng.NextDouble()) * Math.Pow(2, e - 100 - rng.Next(300));
                double min = small, max = big;
                if (rng.Next(2) == 0) { min = -big; max = -small; }
                if (min > max) { double t = min; min = max; max = t; }
                var q = new Quantizer(bits, min, max);
                long levels = 1L << bits;
                for (int j = 0; j < 16; j++)
                {
                    long c = 1 + (long)(rng.NextDouble() * (levels - 1));
                    double v = Ulps(EdgeOf(c, bits, min, max), j % 3 - 1);
                    int got = q.Code(v), want = ExactCode(v, bits, min, max);
                    if (got != want)
                        throw new CheckFailedException("trial " + trial + ", " + bits + " bits over [" + min.ToString("R") + ", " + max.ToString("R") + "], " + v.ToString("R") + ": " + got + " for " + want);
                }
            }
        }

        // Over [−max/2^j, max] (off the grid: 2^j + 1 times a full max is inexact), edge c is max·(c·(2^j + 1) − 2ᴺ)/2^(N+j),
        // a double when c·(2^j + 1) − 2ᴺ is ± a power of two, while both its products are inexact. A value on such an edge
        // sums to exactly 0 from parts whose errors cancel, so the computed sum is rounding noise under NearSign's bound and
        // only the exact five-part sign puts the value in the code above. Both signs, against brute force.
        public void Code_ExactEdgesFromInexactParts_MatchExact()
        {
            var rng = new Random(3705);
            int checkedEdges = 0;
            for (int trial = 0; trial < 3000; trial++)
            {
                int bits = 2 + rng.Next(29), j = 1 + rng.Next(5);
                long levels = 1L << bits, mul = (1L << j) + 1;
                double max = (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(-600, 600)), min = -max / (1L << j);
                if (rng.Next(2) == 0) { double t = -max; max = -min; min = t; }
                var q = new Quantizer(bits, min, max);
                for (int k = 0; k < bits; k++)
                    foreach (long m in new[] { 1L << k, -(1L << k) })
                    {
                        if ((levels + m) % mul != 0) continue;
                        long c = (levels + m) / mul;
                        if (c <= 0 || c >= levels) continue;
                        double v = EdgeOf(c, bits, min, max);
                        int got = q.Code(v), want = ExactCode(v, bits, min, max);
                        if (got != want)
                            throw new CheckFailedException("trial " + trial + ", " + bits + " bits over [" + min.ToString("R") + ", " + max.ToString("R") + "], edge " + c + " " + v.ToString("R") + ": " + got + " for " + want);
                        checkedEdges++;
                    }
            }
            if (checkedEdges < 10000) throw new CheckFailedException("only " + checkedEdges + " edges checked");
        }

        // On a range off the grid with no tiny end a value on a code edge, or an ulp or so from one, was compared through
        // EdgeSign's Dekker sums: over [−0.7, 0.71] at 16 bits it took 8 to 9 times as long as a value inside a code on
        // .NET 8 (6 to 7 on .NET Framework), over [0.1, 0.3] at 12 bits 6 to 8, and over ±0.7·2^930 (past the grid's
        // limit) 8 to 9. They now take 2.2 to 4 times as long, much of it the branches values on edges mispredict.
        public void Code_OffGridEdges_AreFast()
        {
            CheckEdges(16, -0.7, 0.71, 3691);
            CheckEdges(12, 0.1, 0.3, 3692);
            CheckEdges(16, -0.7 * Math.Pow(2, 930), 0.7 * Math.Pow(2, 930), 3693);
        }

        private static void CheckEdges(int bits, double min, double max, int seed)
        {
            var rng = new Random(seed);
            var q = new Quantizer(bits, min, max);
            double step = (max - min) / (1 << bits);
            var edges = new double[100000];
            var inside = new double[edges.Length];
            for (int i = 0; i < edges.Length; i++)
            {
                double edge = min + rng.Next(1, 1 << bits) * step;
                edges[i] = i % 2 == 0 ? edge : Ulps(edge, rng.Next(2) == 0 ? 1 + rng.Next(3) : -1 - rng.Next(3));
                inside[i] = min + rng.NextDouble() * (max - min);
            }
            int sink = 0;
            CheckFast(() => { foreach (double v in edges) sink += q.Code(v); }, () => { foreach (double v in inside) sink += q.Code(v); }, BoundCode, 0.3,
                "values on and near code edges over [" + min.ToString("R") + ", " + max.ToString("R") + "]");
        }

        private const double BoundCode = 5;

        // ---------- Quantizer near double.MaxValue ----------

        // num/den·2^e rounded once (ties to even): the quotient taken to 120 more bits, the rest kept as a sticky bit.
        private static double NearestRatio(BigInteger num, BigInteger den, int e)
        {
            if (num.IsZero) return 0;
            bool negative = num.Sign < 0;
            BigInteger q = BigInteger.DivRem(BigInteger.Abs(num) << 120, den, out BigInteger rem);
            double r = Nearest((q << 1) | (rem.IsZero ? BigInteger.Zero : BigInteger.One), e - 121);
            return negative ? -r : r;
        }

        // The centre of code c by brute force: (min·2^(N+1) + (2c + 1)·range) / 2^(N+1), rounded once.
        private static double ExactCenter(int c, int bits, double min, double max)
            => Nearest((Units(min) << (bits + 1)) + (2 * (BigInteger)c + 1) * (Units(max) - Units(min)), -1074 - bits - 1);

        // A range whose larger end is at or past 2^1023 was scaled by 2^-1023, a subnormal: every value's product was a
        // microcode assist. Codes and centres there against brute force, on edges, near them, at the ends and inside.
        public void Code_RangesAt2To1023_MatchExact()
        {
            var rng = new Random(3695);
            for (int trial = 0; trial < 3000; trial++)
            {
                int bits = 1 + rng.Next(30);
                double max = (1 + rng.NextDouble()) * Math.Pow(2, 1023), min;
                switch (rng.Next(5))
                {
                    case 0: min = 0; break;
                    case 1: min = -max * rng.NextDouble(); break;
                    case 2: min = max * rng.NextDouble(); break;
                    case 3: min = At(rng, rng.Next(-1074, 1000)); break;
                    default: min = -(1 + rng.NextDouble()) * Math.Pow(2, 1000 + rng.Next(24)); break;
                }
                if (rng.Next(2) == 0) { double t = -min; min = -max; max = t; }   // the large end below as well
                if (min > max) { double t = min; min = max; max = t; }
                Quantizer q;
                try { q = new Quantizer(bits, min, max); }
                catch (ArgumentException) { continue; }                                    // too wide for this many bits
                long levels = 1L << bits;
                for (int j = 0; j < 16; j++)
                {
                    double v;
                    int kind = j % 4;
                    long c = (long)(rng.NextDouble() * (levels + 1));
                    if (kind < 2) v = Ulps(EdgeOf(c, bits, min, max), kind == 0 ? 0 : rng.Next(-3, 4));
                    else if (kind == 2) v = rng.Next(2) == 0 ? Ulps(min, rng.Next(-2, 3)) : Ulps(max, rng.Next(-2, 3));
                    else v = min + rng.NextDouble() * (max / 2 - min / 2) * 2;
                    if (double.IsInfinity(v) || double.IsNaN(v)) continue;
                    int got = q.Code(v), want = ExactCode(v, bits, min, max);
                    if (got != want)
                        throw new CheckFailedException("trial " + trial + ", " + bits + " bits over [" + min.ToString("R") + ", " + max.ToString("R") + "], " + v.ToString("R") + ": " + got + " for " + want);
                    double centre = q.Quantize(v), wantCentre = ExactCenter(want, bits, min, max);
                    if (BitConverter.DoubleToInt64Bits(centre) != BitConverter.DoubleToInt64Bits(wantCentre) && !(centre == 0 && wantCentre == 0))
                        throw new CheckFailedException("trial " + trial + ", " + bits + " bits over [" + min.ToString("R") + ", " + max.ToString("R") + "], centre of " + want + ": " + centre.ToString("R") + " for " + wantCentre.ToString("R"));
                }
            }
        }

        // Over [0, 1.7e308] values on code edges took 4 times as long as over [0, 1.7e300], and values inside a code twice
        // as long; now about the same.
        public void Code_RangesAt2To1023_AreFast()
        {
            foreach (bool edges in new[] { true, false })
            {
                double[] high = ScaleValues(16, 1.7e308, edges, 3696), low = ScaleValues(16, 1.7e300, edges, 3696);
                var qh = new Quantizer(16, 0, 1.7e308);
                var ql = new Quantizer(16, 0, 1.7e300);
                int sink = 0;
                CheckFast(() => { foreach (double v in high) sink += qh.Code(v); }, () => { foreach (double v in low) sink += ql.Code(v); }, BoundScale, 0.3,
                    (edges ? "values on and near code edges" : "values inside codes") + " over [0, 1.7e308] against [0, 1.7e300]");
            }
            // A tiny end (taken as 0 in the scaled frame) sends values on edges to EdgeSign: over [−1, 0.95e308] they took 4 times
            // as long as over [−1, 0.4e308].
            double[] wide = ScaleValues(16, 0.95e308, true, 3703), narrow = ScaleValues(16, 0.4e308, true, 3703);
            var tw = new Quantizer(16, -1, 0.95e308);
            var tn = new Quantizer(16, -1, 0.4e308);
            int sink1 = 0;
            CheckFast(() => { foreach (double v in wide) sink1 += tw.Code(v); }, () => { foreach (double v in narrow) sink1 += tn.Code(v); }, BoundScale, 0.3,
                "values on and near code edges over [−1, 0.95e308] against [−1, 0.4e308]");
            // Values in ±[1, 2) beside the edge at 0, the smallest NearSign takes when the larger end is at 2^1023 (smaller
            // ones there are under 2^-1022 times _fast, and EdgeSign takes them as 0), against the same times 2^-25 over a
            // range 2^26 narrower (its _fast is 2^-997, not 2^-998: the larger end's frame stops at 2^-1022).
            var rng = new Random(3701);
            var near = new double[100000];
            var nearLow = new double[near.Length];
            for (int i = 0; i < near.Length; i++)
            {
                near[i] = (rng.Next(2) == 0 ? -1 : 1) * (1 + rng.NextDouble());
                nearLow[i] = near[i] * 2.9802322387695313E-08;              // 2^-25
            }
            var sh = new Quantizer(16, -1.7e308, 1.7e308);
            var sl = new Quantizer(16, -1.7e308 / 67108864, 1.7e308 / 67108864);
            int sink2 = 0;
            CheckFast(() => { foreach (double v in near) sink2 += sh.Code(v); }, () => { foreach (double v in nearLow) sink2 += sl.Code(v); }, BoundScale, 0.3,
                "values in [1, 2) and their negatives over [-1.7e308, 1.7e308] against them times 2^-25 over a range 2^26 narrower");
        }

        private static double[] ScaleValues(int bits, double max, bool edges, int seed)
        {
            var rng = new Random(seed);
            double step = max / (1 << bits);
            var values = new double[100000];
            for (int i = 0; i < values.Length; i++)
            {
                double edge = rng.Next(1, 1 << bits) * step;
                values[i] = !edges ? rng.NextDouble() * max : i % 2 == 0 ? edge : Ulps(edge, rng.Next(2) == 0 ? 1 + rng.Next(3) : -1 - rng.Next(3));
            }
            return values;
        }

        private const double BoundScale = 1.6;

        // ---------- Quantizer: subnormal values ----------

        // Subnormal values went through value·_scale (a _scale of 1), value − min and the quotient by the step, each a
        // microcode assist: over [0, 1] they took 9 times as long as ordinary values, over [−0.7, 0.71] 5 times. Against the
        // same values times 2^100 (still far below a step, so the same codes and paths), and against brute force.
        public void Code_SubnormalValues_AreFastAndExact()
        {
            var rng = new Random(3702);
            var sub = new double[100000];
            var tiny = new double[sub.Length];
            for (int i = 0; i < sub.Length; i++)
            {
                sub[i] = (rng.Next(2) == 0 ? -1 : 1) * At(rng, -1074 + rng.Next(52));
                tiny[i] = sub[i] * 1.2676506002282294E+30;                  // 2^100
            }
            foreach (var (min, max) in new[] { (0.0, 1.0), (-0.7, 0.71), (-1.0, 1.0), (-1.0, 0.0), (0.0, 1e300) })
            {
                var q = new Quantizer(16, min, max);
                int sink = 0;
                CheckFast(() => { foreach (double v in sub) sink += q.Code(v); }, () => { foreach (double v in tiny) sink += q.Code(v); }, BoundScale, 0.3,
                    "subnormal values against them times 2^100 over [" + min + ", " + max + "]");
            }
            for (int trial = 0; trial < 3000; trial++)
            {
                int bits = 1 + rng.Next(30);
                double min, max;
                switch (rng.Next(4))
                {
                    case 0: min = -At(rng, rng.Next(-500, 1000)); max = At(rng, rng.Next(-500, 1000)); break;
                    case 1: min = 0; max = At(rng, rng.Next(-500, 1023)); break;
                    case 2: max = At(rng, rng.Next(-490, 1000)); min = -max * (1 << rng.Next(bits)) / ((1 << rng.Next(bits)) + 0.0); break;
                    default: min = -At(rng, rng.Next(-1074, 1000)); max = At(rng, rng.Next(-1074, 1000)); break;
                }
                if (min > max) { double t = min; min = max; max = t; }
                Quantizer q;
                try { q = new Quantizer(bits, min, max); }
                catch (ArgumentException) { continue; }
                for (int j = 0; j < 16; j++)
                {
                    double v = j == 0 ? 0 : (rng.Next(2) == 0 ? -1 : 1) * At(rng, -1074 + rng.Next(52));
                    int got = q.Code(v), want = ExactCode(v, bits, min, max);
                    if (got != want)
                        throw new CheckFailedException("trial " + trial + ", " + bits + " bits over [" + min.ToString("R") + ", " + max.ToString("R") + "], " + v.ToString("R") + ": " + got + " for " + want);
                }
            }
        }

        // ---------- Spectrum.Power: results on midpoints ----------

        // |X|²/d² by brute force, d = n at DC and Nyquist and n/2 inside, rounded once.
        private static double ExactPower(Complex z, int n, bool edge)
        {
            BigInteger re = Units(z.Real), im = Units(z.Imaginary);
            return NearestRatio((re * re + im * im) << (edge ? 0 : 2), (BigInteger)n * n, -2148);
        }

        private static void CheckPower(Complex[] fft, string what)
        {
            int n = fft.Length;
            double[] got = Spectrum.Power(fft);
            for (int k = 0; k < got.Length; k++)
            {
                bool edge = k == 0 || (n % 2 == 0 && k == n / 2);
                double want = ExactPower(fft[k], n, edge);
                if (BitConverter.DoubleToInt64Bits(got[k]) != BitConverter.DoubleToInt64Bits(want))
                    throw new CheckFailedException(what + ", n = " + n + ", bin " + k + " " + fft[k].Real.ToString("R") + " + " + fft[k].Imaginary.ToString("R") + "i: " + got[k].ToString("R") + " for " + want.ToString("R"));
            }
        }

        // Bins whose power falls on (or near) a midpoint between doubles: float32 parts, integers whose squares sum to 54
        // bits, at scales across the range (some with an imaginary part far below: its square puts the power just past a
        // midpoint, or does not split exactly); and subnormal results on a midpoint of the subnormal grid, odd multiples of
        // 2^-538 (n = 1) or 2^-537 (n = 2), or just either side of one (an imaginary part of 1 ± 2^-50 or so times that).
        // Against brute force.
        public void Power_OnMidpoints_MatchExact()
        {
            var rng = new Random(3697);
            for (int trial = 0; trial < 3000; trial++)
            {
                int kind = trial % 4, n = kind == 3 ? 1 + rng.Next(2) : 1 + rng.Next(16);
                var fft = new Complex[n];
                for (int k = 0; k < n; k++)
                {
                    double re, im;
                    if (kind == 0)
                    {
                        double scale = Math.Pow(2, rng.Next(-1000, 1000));
                        re = (float)(rng.NextDouble() - 0.5) * scale;
                        im = rng.Next(3) == 0 ? 0 : (float)(rng.NextDouble() - 0.5) * scale * Math.Pow(2, -rng.Next(30));
                    }
                    else if (kind == 1)
                    {
                        double scale = Math.Pow(2, rng.Next(-560, 480));
                        re = (rng.Next(2) == 0 ? -1 : 1) * (94906266 + rng.Next(134217727 - 94906266)) * scale;
                        int which = rng.Next(3);                                       // 0, an integer, or far below re
                        im = which == 0 ? 0 : (rng.Next(2) == 0 ? -1 : 1) * (which == 1 ? rng.Next(1 << 26) * scale : Math.Abs(re) * Math.Pow(2, -rng.Next(40, 1100)));
                    }
                    else if (kind == 2)
                    {
                        re = (float)(rng.NextDouble() * 2 - 1);
                        im = (float)(rng.NextDouble() * 2 - 1);
                    }
                    else
                    {
                        double scale = Math.Pow(2, n == 1 ? -538 : -537);
                        re = (1 + 2 * rng.Next(1 << 24)) * scale;
                        im = rng.Next(2) == 0 ? (1 + 2 * rng.Next(1 << 24)) * scale
                            : (rng.Next(2) == 0 ? 1 + Math.Pow(2, -50 - rng.Next(3)) : 1 - Math.Pow(2, -51 - rng.Next(3))) * scale;
                        if (rng.Next(2) == 0) im = -im;
                    }
                    fft[k] = new Complex(re, im);
                }
                CheckPower(fft, "trial " + trial);
            }
        }

        // 65536 bins each exactly on a midpoint (odd integers whose squares are 54 bits) went to BigIntegers, about 100
        // times as long as the same bins plus 0.5. Now a few times as long at most.
        public void Power_OnMidpoints_AreFast()
        {
            var rng = new Random(3698);
            var ties = new Complex[65536];
            var plain = new Complex[ties.Length];
            for (int i = 0; i < ties.Length; i++)
            {
                double re = 94906267 + 2 * rng.Next((134217727 - 94906267) / 2);
                ties[i] = new Complex(re, 0);
                plain[i] = new Complex(re + 0.5, 0);
            }
            double sink = 0;
            CheckFast(() => sink += Spectrum.Power(ties)[1], () => sink += Spectrum.Power(plain)[1], BoundPower, 0.3, "bins on midpoints against bins off them");
            // Subnormal results: inside bins are |X|²/2^30 here, so odd multiples of 2^-523 put them on a midpoint of the
            // subnormal grid, and with no imaginary part a quarter past a multiple.
            for (int i = 0; i < ties.Length; i++)
            {
                double scale = 3.641767935156351E-158;                       // 2^-523
                double re = (1 + 2 * rng.Next(1 << 24)) * scale;
                ties[i] = new Complex(re, (1 + 2 * rng.Next(1 << 24)) * scale);
                plain[i] = new Complex(re, 0);
            }
            CheckFast(() => sink += Spectrum.Power(ties)[1], () => sink += Spectrum.Power(plain)[1], BoundPower, 0.3, "subnormal bins on midpoints against bins off them");
        }

        private const double BoundPower = 4;

        // ---------- Resample.Decimate: blocks past 2^300 ----------

        // The mean of a block by brute force, rounded once.
        private static double ExactMean(double[] samples, int start, int count)
        {
            BigInteger sum = BigInteger.Zero;
            for (int j = 0; j < count; j++) sum += Units(samples[start + j]);
            return NearestRatio(sum, count, -1074);
        }

        // Blocks past 2^300, up to near double.MaxValue, with entries that cancel, tiny entries (at and under 2^-422 and
        // 2^-958, subnormals) and means on midpoints: against brute force.
        public void Decimate_HugeBlocks_MatchExact()
        {
            var rng = new Random(3699);
            for (int trial = 0; trial < 3000; trial++)
            {
                int factor = 2 + rng.Next(16), blocks = 1 + rng.Next(4);
                int e = 300 + rng.Next(723);
                var samples = new double[factor * blocks];
                for (int i = 0; i < samples.Length; i++)
                {
                    int kind = rng.Next(10);
                    double v = kind < 5 ? At(rng, e - rng.Next(6))
                        : kind == 5 ? At(rng, rng.Next(-1074, 300))
                        : kind == 6 ? (rng.Next(2) == 0 ? -1 : 1) * Math.Pow(2, new[] { -422, -423, -958, -959, -1074 }[rng.Next(5)])
                        : kind == 7 && i > 0 ? -samples[i - 1]
                        : kind == 8 ? (rng.Next(2) == 0 ? -1 : 1) * (double)rng.Next(1 << 20) * Math.Pow(2, e - 20)
                        : 0;
                    samples[i] = v;
                }
                double[] got = Resample.Decimate(samples, factor);
                for (int b = 0; b < blocks; b++)
                {
                    double want = ExactMean(samples, b * factor, factor);
                    if (BitConverter.DoubleToInt64Bits(got[b]) != BitConverter.DoubleToInt64Bits(want) && !(got[b] == 0 && want == 0))
                        throw new CheckFailedException("trial " + trial + ", block " + b + " by " + factor + ": " + got[b].ToString("R") + " for " + want.ToString("R"));
                }
            }
        }

        // Random samples times 1e300 took 2.5 (by 2) to 3.2 (by 16) times as long to decimate as times 1e290: every mean
        // past 2^990/factor went exact. Now about the same.
        public void Decimate_HugeBlocks_AreFast()
        {
            var rng = new Random(3700);
            var high = new double[1 << 18];
            var low = new double[high.Length];
            for (int i = 0; i < high.Length; i++)
            {
                double x = 0.5 + rng.NextDouble();
                high[i] = x * 1e300;
                low[i] = x * 1e290;
            }
            foreach (int factor in new[] { 2, 16 })
            {
                double sink = 0;
                CheckFast(() => sink += Resample.Decimate(high, factor)[0], () => sink += Resample.Decimate(low, factor)[0], BoundDecimate, 0.3,
                    "decimating by " + factor + " samples near 1e300 against 1e290");
            }
            // 53-bit integers by 2: half of the means are on a midpoint (settled by the exact midpoint check), times 2^950
            // against times 2^-20
            for (int i = 0; i < high.Length; i++)
            {
                double x = 4503599627370496.0 + rng.Next(1 << 30) * 4194304.0 + rng.Next(1 << 22);   // 2^52 + 52 random bits
                high[i] = x * Math.Pow(2, 950);
                low[i] = x * Math.Pow(2, -20);
            }
            double ties = 0;
            CheckFast(() => ties += Resample.Decimate(high, 2)[0], () => ties += Resample.Decimate(low, 2)[0], BoundDecimate, 0.3,
                "decimating by 2 integers on midpoints times 2^950 against 2^-20");
        }

        private const double BoundDecimate = 1.6;
    }
}
