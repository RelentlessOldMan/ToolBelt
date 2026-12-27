using System;
using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 373 (Signal analysis, thirty-fifth pass). Each test failed before its fix, or guards a new
    // path against an exact reference. Timing tests time the slow and the plain input in turns, so a burst of load slows
    // both.
    public sealed class SignalReview373Tests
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

        // m·2^e (m > 0) rounded once to the nearest double, ties to even; m carries a sticky last bit when it was cut.
        private static double Nearest(BigInteger m, int e)
        {
            int bits = 0;
            while (BigInteger.One << bits <= m) bits++;
            int top = bits - 1 + e;
            if (top > 1023) return double.PositiveInfinity;
            int ulp = Math.Max(top - 52, -1074), shift = ulp - e;
            if (shift <= 0) return (double)(m << -shift) * Math.Pow(2, ulp);
            BigInteger q = m >> shift, rem = m - (q << shift), half = BigInteger.One << (shift - 1);
            if (rem > half || (rem == half && !q.IsEven)) q++;
            return (double)q * Math.Pow(2, ulp);
        }

        private static double NearestRatio(BigInteger num, BigInteger den, int e)
        {
            if (num.IsZero) return 0;
            BigInteger q = BigInteger.DivRem(BigInteger.Abs(num) << 200, den, out BigInteger rem);
            if (!rem.IsZero) q |= 1;
            double r = Nearest(q, e - 200);
            return num.Sign < 0 ? -r : r;
        }

        private static void Same(double got, double want, string what)
        {
            if (BitConverter.DoubleToInt64Bits(got) != BitConverter.DoubleToInt64Bits(want))
                throw new CheckFailedException(what + ": " + got.ToString("R") + " for " + want.ToString("R"));
        }

        // ---------- Window.CoherentGain and the exact sum ----------

        private static double ExactMean(double[] w)
        {
            BigInteger sum = 0;
            foreach (double v in w) sum += Units(v);
            return NearestRatio(sum, w.Length, -1074);
        }

        // Alternating ±(0.5 + k/16) that sum to exactly 0, times scale, with the last entry replaced by tail.
        private static double[] Cancelling(int n, double scale, double tail)
        {
            var w = new double[n];
            for (int i = 0; i + 1 < n; i += 2)
            {
                double a = (0.5 + ((i / 2) % 7) * 0.0625) * scale;
                w[i] = a;
                w[i + 1] = -a;
            }
            w[n - 1] = tail;
            return w;
        }

        // Windows of normal, huge and subnormal entries that cancel to any mean, subnormal ones most of all, with entries
        // from ε to MaxValue and either sign: against the exact mean.
        public void CoherentGain_CancellingWindows_MatchExact()
        {
            var rng = new Random(3731);
            for (int trial = 0; trial < 4000; trial++)
            {
                int n = 2 + rng.Next(trial % 10 == 0 ? 2000 : 30);
                var w = new double[n];
                double scale = Math.Pow(2, rng.Next(-1074, 1000));
                for (int i = 0; i + 1 < n; i += 2)
                {
                    double a = (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(-1074, 1023));
                    if (trial % 3 == 0) a = (0.5 + rng.Next(64) / 64.0) * scale;
                    w[i] = a;
                    w[i + 1] = -a;
                }
                for (int j = rng.Next(1, 4); j > 0; j--)
                {
                    int at = rng.Next(n);
                    int kind = rng.Next(4);
                    w[at] = kind == 0 ? BitConverter.Int64BitsToDouble(rng.Next(1, 1 << 20))
                        : kind == 1 ? (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(-1074, -1000))
                        : kind == 2 ? (rng.NextDouble() - 0.5) * double.MaxValue
                        : BitConverter.Int64BitsToDouble((long)(rng.NextDouble() * (1L << 52)) * n);
                    if (rng.Next(2) == 0) w[at] = -w[at];
                }
                Same(Window.CoherentGain(w), ExactMean(w), "trial " + trial + ", n " + n);
            }
            // every entry at MaxValue, and the reviewer's windows
            var big = new double[1000];
            for (int i = 0; i < big.Length; i++) big[i] = i % 3 == 2 ? -double.MaxValue : double.MaxValue;
            Same(Window.CoherentGain(big), ExactMean(big), "MaxValue");
            foreach (double scale in new[] { 1.0, 1e305, 1e-300 })
                foreach (double tail in new[] { 3 * double.Epsilon * 4097, -double.Epsilon * 4097, 0.75 * scale, 2.2250738585072014E-308 * 4097 })
                {
                    var w = Cancelling(4097, scale, tail);
                    Same(Window.CoherentGain(w), ExactMean(w), "cancelling " + scale + ", " + tail);
                }
        }

        // The exact sum's significand, used by EquivalentNoiseBandwidth: against the exact sum, over the whole range.
        public void ExactSignificand_MatchesExactSum()
        {
            var method = typeof(Window).GetMethod("ExactSignificand", BindingFlags.NonPublic | BindingFlags.Static);
            var rng = new Random(3732);
            for (int trial = 0; trial < 3000; trial++)
            {
                int n = 1 + rng.Next(40);
                var w = new double[n];
                for (int i = 0; i < n; i++)
                    w[i] = (rng.Next(2) == 0 ? -1 : 1) * (trial % 4 == 0 ? BitConverter.Int64BitsToDouble(rng.Next(0, 1 << 30))
                        : (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(-1074, 1023)));
                if (trial % 5 == 0) w[n - 1] = -w[0];
                var args = new object[] { w, 0 };
                double got = (double)method!.Invoke(null, args)!;
                int exponent = (int)args[1]!;
                BigInteger sum = 0;
                foreach (double v in w) sum += Units(v);
                if (sum.IsZero) { Same(got, 0, "zero sum " + trial); continue; }
                int bits = 0;
                while (BigInteger.One << bits <= BigInteger.Abs(sum)) bits++;
                double want = Nearest(BigInteger.Abs(sum), 1 - bits) * sum.Sign;
                Same(got, want, "trial " + trial);
                if (exponent != bits - 1075) throw new CheckFailedException("trial " + trial + ": exponent " + exponent + " for " + (bits - 1075));
            }
        }

        private const double BoundGain = 3;

        // Normal or huge entries that cancel to a subnormal mean went to a BigInteger sum, shifted and added per entry: 35 to
        // 94 times as long as the same window with a normal mean (66 for entries near 1e305).
        public void CoherentGain_CancellingToSubnormal_IsFast()
        {
            foreach (double scale in new[] { 1.0, 1e305 })
            {
                const int n = 65537;                                      // odd: the pairs cancel, the last entry is the tail
                double[] slow = Cancelling(n, scale, 3 * double.Epsilon * n), plain = Cancelling(n, scale, 0.75 * scale);
                CheckFast(() => Window.CoherentGain(slow), () => Window.CoherentGain(plain), BoundGain, 0.02, "scale " + scale);
            }
        }

        // ---------- Spectrum.Amplitude at 2^-1022 ----------

        private static BigInteger ISqrt(BigInteger x)
        {
            if (x.IsZero) return 0;
            BigInteger r = (BigInteger)Math.Sqrt((double)x);
            while (r * r > x) r--;
            while ((r + 1) * (r + 1) <= x) r++;
            return r;
        }

        // √(a² + b²)/divisor in units of ε (a, b whole units, divisor = twice/2) rounded to a whole number, half to even.
        private static BigInteger NearestUnits(BigInteger a, BigInteger b, BigInteger twice)
        {
            BigInteger s16 = 16 * (a * a + b * b), g = ISqrt(4 * (a * a + b * b) / (twice * twice));
            while (true)
            {
                int above = s16.CompareTo(BigInteger.Pow((2 * g + 1) * twice, 2));
                if (above > 0 || (above == 0 && !g.IsEven)) { g++; continue; }
                if (g.IsZero) return g;
                int below = s16.CompareTo(BigInteger.Pow((2 * g - 1) * twice, 2));
                if (below < 0 || (below == 0 && !g.IsEven)) { g--; continue; }
                return g;
            }
        }

        // Amplitudes within a few hundred units of 2^52 (2^-1022), at lengths 1 to 12, against the exact amplitude: one an
        // ulp or two under 2^52 was put at 2^52 by Complex.Magnitude and rounded twice. Normal ones are checked to 4 ulps.
        public void Amplitude_NearSmallestNormal_MatchExact()
        {
            var rng = new Random(3734);
            Same(Spectrum.Amplitude(new[] { new Complex(26901887015300 * double.Epsilon, 4503519278533920 * double.Epsilon) })[0],
                 BitConverter.Int64BitsToDouble(4503599627370495), "reviewer's bin");
            // exact midpoints just past 2^52 units, ties to even: legs of a Pythagorean triple a² + b² = (2g + 1)², at N = 2
            // (divisor 2), so the side test is taken where 2g + 1 is not a double
            int found = 0;
            const long Two53 = 1L << 53;
            for (long v = 1; v < 63_000_000 && found < 40; v++)
            {
                long u = (long)Math.Sqrt(Two53 - (double)v * v);
                while (u * u + v * v <= Two53) u++;
                long h = u * u + v * v, a = u * u - v * v, b = 2 * u * v;   // a² + b² = h²
                if (h >= Two53 + 128 || (u + v) % 2 == 0 || a >= Two53 || a <= 0) continue;   // h odd; a odd, so a double
                found++;
                long g = (h - 1) / 2;
                if (g % 2 != 0) g++;
                double ad = a * double.Epsilon, bd = b * double.Epsilon;    // b even, so a double past 2^53 too
                double[] got = Spectrum.Amplitude(new[] { new Complex(ad, bd), new Complex(bd, -ad) });
                Same(got[0], BitConverter.Int64BitsToDouble(g), "midpoint (" + a + ", " + b + ")");
                Same(got[1], BitConverter.Int64BitsToDouble(g), "midpoint (" + b + ", " + a + ")");
            }
            if (found < 10) throw new CheckFailedException("only " + found + " midpoints");
            for (int trial = 0; trial < 20000; trial++)
            {
                int n = 1 + trial % 12;
                var fft = new Complex[n];
                var units = new (long A, long B)[n];
                for (int k = 0; k <= n / 2; k++)
                {
                    bool edge = k == 0 || (n % 2 == 0 && k == n / 2);
                    double target = (4503599627370496.0 + rng.Next(-300, 300) + rng.NextDouble()) * (edge ? n : n * 0.5);
                    double angle = rng.NextDouble() * Math.PI / 2;
                    // whole doubles, so a·ε and b·ε are exact
                    double a = Math.Floor(target * Math.Cos(angle)), b = Math.Floor(Math.Sqrt(Math.Max(0, target * target - a * a)));
                    if (trial % 7 == 0) { a = Math.Floor(target); b = rng.Next(1 << 26); }
                    units[k] = ((long)a, (long)b);
                    fft[k] = new Complex(a * double.Epsilon, b * double.Epsilon);
                }
                double[] got = Spectrum.Amplitude(fft);
                for (int k = 0; k <= n / 2; k++)
                {
                    bool edge = k == 0 || (n % 2 == 0 && k == n / 2);
                    BigInteger g = NearestUnits(units[k].A, units[k].B, edge ? 2 * n : n);
                    string what = "n " + n + ", k " + k + ", (" + units[k].A + ", " + units[k].B + ")";
                    // a subnormal amplitude is rounded once; a normal one is promised only to a few ulps (Complex.Magnitude)
                    if (g < 4503599627370496) Same(got[k], BitConverter.Int64BitsToDouble((long)g), what);
                    else if (BigInteger.Abs(BitConverter.DoubleToInt64Bits(got[k]) - g) > 4) throw new CheckFailedException(what + ": " + got[k].ToString("R"));
                }
            }
        }

        // ---------- Goertzel on subnormal signals ----------

        // A subnormal signal and the same signal 2^400 up are scaled to the same samples, so their estimates agree: the same
        // phase, and the magnitude 2^400 apart, rounded once.
        public void Goertzel_SubnormalSignal_MatchesScaledSignal()
        {
            var rng = new Random(3735);
            for (int trial = 0; trial < 3000; trial++)
            {
                int n = 1 + rng.Next(trial % 10 == 0 ? 2000 : 40);
                var x = new double[n];
                var y = new double[n];
                int kind = trial % 3;
                for (int i = 0; i < n; i++)
                {
                    long units = kind == 0 ? rng.Next(-(1 << 20), 1 << 20) : (long)((rng.NextDouble() * 2 - 1) * (1L << 52));
                    if (kind == 2 && rng.Next(3) == 0) units = 0;
                    x[i] = units * double.Epsilon;
                    y[i] = units * 1.2758009537404886E-203;                  // 2^-674: units·ε·2^400
                }
                if (kind == 2) x[0] = y[0] = -0.0;
                double f = rng.NextDouble() * 0.5, rate = 1;
                var a = Goertzel.Estimate(x, f, rate);
                var b = Goertzel.Estimate(y, f, rate);
                Same(a.Phase, b.Phase, "phase, trial " + trial);
                Same(a.Magnitude, b.Magnitude * 3.8725919148493183E-121, "magnitude, trial " + trial);   // 2^-400
            }
        }

        private const double BoundGoertzel = 1.5;

        // Each subnormal sample times the powers of two was a microcode assist: 4.7 times as long as a signal near 1e-300.
        public void Goertzel_SubnormalSignal_IsFast()
        {
            const int n = 65536;
            var tiny = new double[n];
            var small = new double[n];
            for (int i = 0; i < n; i++)
            {
                double v = Math.Sin(0.1 * i);
                tiny[i] = v * 1e-310;
                small[i] = v * 1e-300;
            }
            CheckFast(() => Goertzel.Estimate(tiny, 0.1, 1), () => Goertzel.Estimate(small, 0.1, 1), BoundGoertzel, 0.02, "1e-310");
        }

        // ---------- PhaseUnwrap.Wrap at whole turns ----------

        private const int Bits = 1300;
        private static readonly BigInteger TwoPi = TwoPiFixed();

        // 2π·2^Bits, by Machin's formula with guard bits.
        private static BigInteger TwoPiFixed()
        {
            int guard = Bits + 64;
            BigInteger one = BigInteger.One << guard;
            BigInteger ArcCot(int x)
            {
                BigInteger sum = 0, term = one / x, x2 = x * x;
                for (int k = 0; !term.IsZero; k++)
                {
                    sum += (k % 2 == 0 ? term : -term) / (2 * k + 1);
                    term /= x2;
                }
                return sum;
            }
            BigInteger pi = 16 * ArcCot(5) - 4 * ArcCot(239);
            return (2 * pi) >> 64;
        }

        // angle less the nearest whole number of turns, in (−π, π], rounded once (|angle| > π).
        private static double ExactWrap(double angle)
        {
            var (m, e) = Decompose(angle);
            BigInteger a = BigInteger.Abs(new BigInteger(m)) << (e + Bits);
            BigInteger r = BigInteger.Remainder(a, TwoPi);
            if (r > TwoPi >> 1) r -= TwoPi;
            double w = r.IsZero ? 0 : Nearest(BigInteger.Abs(r), -Bits) * r.Sign;
            if (angle < 0) w = -w;
            return w <= -Math.PI || w > Math.PI ? Math.PI : w;
        }

        // Whole turns 2π·k and their neighbours, and angles anywhere below 2^40, against the exact reduction.
        public void Wrap_WholeTurns_MatchExact()
        {
            var rng = new Random(3733);
            for (int trial = 0; trial < 20000; trial++)
            {
                double angle = (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(2, 40)) * (rng.Next(2) == 0 ? -1 : 1);
                Same(PhaseUnwrap.Wrap(angle), ExactWrap(angle), "angle " + angle.ToString("R"));
            }
            for (int trial = 0; trial < 20000; trial++)
            {
                double k = trial < 2000 ? trial + 1 : Math.Floor(Math.Pow(10, rng.NextDouble() * 11));
                double angle = 2 * Math.PI * k;
                if (trial % 3 == 1) angle = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(angle) + rng.Next(-3, 4));
                if (trial % 5 == 0) angle = -angle;
                if (Math.Abs(angle) <= Math.PI) continue;
                Same(PhaseUnwrap.Wrap(angle), ExactWrap(angle), "angle " + angle.ToString("R"));
            }
        }

        private const double BoundWrap = 1.6;

        // 97% of 2π·k went to Payne and Hanek: 5 times as long as 2π·k + 1.
        public void Wrap_WholeTurns_AreFast()
        {
            var turns = new double[2000];
            var offset = new double[2000];
            for (int k = 0; k < turns.Length; k++)
            {
                turns[k] = 2 * Math.PI * (k + 1);
                offset[k] = turns[k] + 1;
            }
            double sink = 0;
            CheckFast(() => { foreach (double a in turns) sink += PhaseUnwrap.Wrap(a); },
                      () => { foreach (double a in offset) sink += PhaseUnwrap.Wrap(a); }, BoundWrap, 0.005, "2π·k");
            if (double.IsNaN(sink)) throw new CheckFailedException("NaN");
        }
    }
}
