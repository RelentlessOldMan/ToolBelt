using System;
using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 372 (Signal analysis, thirty-fourth pass). Each test failed before its fix, or guards a new
    // path against an exact reference. Timing tests time the slow and the plain input in turns, so a burst of load slows
    // both.
    public sealed class SignalReview372Tests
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

        private static BigInteger ISqrt(BigInteger x)
        {
            if (x.IsZero) return 0;
            var r = BigInteger.One << (x.ToByteArray().Length * 4 + 1);
            while (true)
            {
                var next = (r + x / r) >> 1;
                if (next >= r) break;
                r = next;
            }
            while (r * r > x) r--;
            while ((r + 1) * (r + 1) <= x) r++;
            return r;
        }

        // x moved by k ulps along the doubles (through 0 as well).
        private static double Ulps(double x, int k)
        {
            long b = BitConverter.DoubleToInt64Bits(x);
            long ordered = b < 0 ? long.MinValue - b : b;
            ordered += k;
            return BitConverter.Int64BitsToDouble(ordered < 0 ? long.MinValue - ordered : ordered);
        }

        // ---------- Hilbert: subnormal frequencies ----------

        private delegate double FrequencyStep(double a, double b, double r, int er, double rate);

        private static MethodInfo Private(string name, params Type[] types)
            => typeof(Hilbert).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static, null, types, null)!;

        private static FrequencyStep Step => (FrequencyStep)Private("Frequency", typeof(double), typeof(double), typeof(double), typeof(int), typeof(double))
            .CreateDelegate(typeof(FrequencyStep));

        private static Func<double, double, double, double> ExactStep => (Func<double, double, double, double>)Private("Exact", typeof(double), typeof(double), typeof(double))
            .CreateDelegate(typeof(Func<double, double, double, double>));

        // The rate as r·2^er with r in [1, 2), as InstantaneousFrequency splits it.
        private static (double R, int Er) Split(double rate)
        {
            int er = (int)Private("Exponent", typeof(double)).Invoke(null, new object[] { rate })!;
            double r = (double)Private("Scale", typeof(double), typeof(int)).Invoke(null, new object[] { rate, er })!;
            return (r, er);
        }

        // Phase pairs in ±3 at rates where every frequency is subnormal or near the bottom of the normal range: each step
        // against the exact one, bitwise.
        public void Frequency_SubnormalResults_MatchExact()
        {
            var rng = new Random(3721);
            var step = Step;
            var exact = ExactStep;
            int subnormal = 0;
            foreach (double rate in new[] { 1e-310, 1e-315, 3e-320, 2.2e-308, 1e-305 })
            {
                var (r, er) = Split(rate);
                if (!(r >= 1 && r < 2)) throw new CheckFailedException("split of " + rate.ToString("R") + ": " + r.ToString("R"));
                for (int i = 0; i < 4000; i++)
                {
                    double a = rng.NextDouble() * 6 - 3, b = i % 7 == 0 ? a : rng.NextDouble() * 6 - 3;
                    if (i % 11 == 0) b = -b;
                    double got = step(a, b, r, er, rate), want = exact(a, b, rate);
                    if (Math.Abs(want) < 2.2250738585072014E-308 && want != 0) subnormal++;
                    if (BitConverter.DoubleToInt64Bits(got) != BitConverter.DoubleToInt64Bits(want))
                        throw new CheckFailedException("rate " + rate.ToString("R") + ", " + a.ToString("R") + " to " + b.ToString("R") + ": " + got.ToString("R") + " for " + want.ToString("R"));
                }
            }
            if (subnormal < 10000) throw new CheckFailedException("only " + subnormal + " subnormal frequencies");
        }

        // Phase pairs in ±3 at a rate of 1e-310 against a rate of 1: k·ε, a subnormal product, was a microcode assist, 2.9
        // times as long.
        public void Frequency_SubnormalResults_AreFast()
        {
            var rng = new Random(3722);
            var a = new double[16384];
            var b = new double[a.Length];
            for (int i = 0; i < a.Length; i++) { a[i] = rng.NextDouble() * 6 - 3; b[i] = rng.NextDouble() * 6 - 3; }
            var step = Step;
            var (rt, et) = Split(1e-310);
            var (r1, e1) = Split(1);
            double sink = 0;
            CheckFast(() => { for (int i = 0; i < a.Length; i++) sink += step(a[i], b[i], rt, et, 1e-310); },
                () => { for (int i = 0; i < a.Length; i++) sink += step(a[i], b[i], r1, e1, 1); }, BoundFrequency, 0.1,
                "frequencies at a rate of 1e-310 against 1");
        }

        private const double BoundFrequency = 2.3;

        // ---------- Spectrum.Amplitude: subnormal amplitudes ----------

        // |z|/(num/den) rounded once onto the grid of ε (ties to even), in units of ε; −1 if the amplitude is normal.
        private static long ExactAmplitudeUnits(Complex z, long num, long den)
        {
            BigInteger re = Units(z.Real), im = Units(z.Imaginary), x = den * den * (re * re + im * im);
            BigInteger g = ISqrt(x) / num;                                  // ⌊√x/num⌋
            BigInteger mid = (2 * g + 1) * num;
            int side = (4 * x).CompareTo(mid * mid);
            if (side > 0 || (side == 0 && !g.IsEven)) g++;
            return g >= (BigInteger.One << 52) ? -1 : (long)g;
        }

        // A random part: 0, a subnormal (any, or a few units), or a normal one under 2^-992, either sign.
        private static double Part(Random rng)
        {
            int kind = rng.Next(5);
            double sign = rng.Next(2) == 0 ? -1 : 1;
            if (kind == 0) return sign * 0.0;
            if (kind == 1) return sign * BitConverter.Int64BitsToDouble((long)(rng.NextDouble() * (1L << 52)));
            if (kind == 2) return sign * BitConverter.Int64BitsToDouble(rng.Next(1, 1 << 20));
            return sign * (1 + rng.NextDouble()) * Math.Pow(2, -1022 + rng.Next(30));
        }

        // Spectra of length 64 and 63 whose amplitudes are mostly subnormal: random parts, Pythagorean triples (exact
        // amplitudes), and real parts on midpoints of the grid (2g + 1 halves of a unit at length 64) or an ulp beside,
        // against an integer square root. Amplitudes past 2^47 units took the exact sides before; now a double-double
        // route settles them.
        public void Amplitude_Subnormal_MatchExact()
        {
            var rng = new Random(3723);
            int checkedBins = 0;
            for (int trial = 0; trial < 1500; trial++)
            {
                int n = trial % 2 == 0 ? 64 : 63;
                var fft = new Complex[n];
                for (int k = 0; k < n; k++)
                {
                    int kind = rng.Next(4);
                    if (kind == 0)
                    {
                        long m = rng.Next(1, 1 << 30) * (long)rng.Next(1, 1 << 16);
                        double sa = rng.Next(2) == 0 ? -1 : 1, sb = rng.Next(2) == 0 ? -1 : 1;
                        fft[k] = new Complex(sa * BitConverter.Int64BitsToDouble(3 * m), sb * BitConverter.Int64BitsToDouble(4 * m));
                    }
                    else if (kind == 1)
                    {
                        long g = (long)(rng.NextDouble() * (1L << 46));
                        double v = BitConverter.Int64BitsToDouble((2 * g + 1) * 16);
                        if (rng.Next(3) == 0) v = Ulps(v, rng.Next(2) == 0 ? -1 : 1);
                        fft[k] = new Complex(rng.Next(2) == 0 ? -v : v, 0);
                    }
                    else fft[k] = new Complex(Part(rng), Part(rng));
                }
                var got = Spectrum.Amplitude(fft);
                for (int k = 0; k < got.Length; k++)
                {
                    bool edge = k == 0 || (n % 2 == 0 && k == n / 2);
                    long want = edge ? ExactAmplitudeUnits(fft[k], n, 1) : ExactAmplitudeUnits(fft[k], n, 2);
                    if (want < 0) continue;
                    checkedBins++;
                    if (BitConverter.DoubleToInt64Bits(got[k]) != want)
                        throw new CheckFailedException("n " + n + ", bin " + k + " " + fft[k].Real.ToString("R") + " + " + fft[k].Imaginary.ToString("R") + "i: " + got[k].ToString("R") + " for " + want + " units");
                }
            }
            if (checkedBins < 20000) throw new CheckFailedException("only " + checkedBins + " subnormal bins");
        }

        // Bins whose parts are subnormal (amplitudes about 1e-314) and whose parts are near 2e-304 (amplitudes about 2^50 ε),
        // against parts near 1e-300: subnormal parts times 2^600 were microcode assists (8.6 times as long), and from 2^47
        // units the midpoint test never passed, so each bin took the exact sides (8 times).
        public void Amplitude_Subnormal_AreFast()
        {
            var rng = new Random(3724);
            int n = 32768;
            Complex[] Make(double scale)
            {
                var z = new Complex[n];
                for (int k = 0; k < n; k++) z[k] = new Complex((rng.NextDouble() - 0.5) * scale, (rng.NextDouble() - 0.5) * scale);
                return z;
            }
            var plain = Make(1e-300);
            foreach (double scale in new[] { 1e-310, 2e-304 })
            {
                var tiny = Make(scale);
                CheckFast(() => Spectrum.Amplitude(tiny), () => Spectrum.Amplitude(plain), BoundAmplitude, 0.1,
                    "parts near " + scale + " against 1e-300");
            }
        }

        private const double BoundAmplitude = 5.5;

        // ---------- ZeroCrossing: crossings away from exponent 0 ----------

        // Alternating ±(1 to 9) against alternating ±[1, 2): Scale's Math.Pow(2, k) took most of each crossing, 2.6 times
        // as long.
        public void Find_IntegerSignal_IsFast()
        {
            var rng = new Random(3725);
            var ints = new double[16384];
            var unit = new double[ints.Length];
            for (int i = 0; i < ints.Length; i++)
            {
                double sign = i % 2 == 0 ? 1 : -1;
                ints[i] = sign * rng.Next(1, 10);
                unit[i] = sign * (1 + rng.NextDouble());
            }
            int sink = 0;
            CheckFast(() => sink += ZeroCrossing.Find(ints).Count, () => sink += ZeroCrossing.Find(unit).Count, BoundFind, 0.1,
                "crossings of ±(1 to 9) against ±[1, 2)");
        }

        private const double BoundFind = 1.6;

        // ---------- Window.CoherentGain: tiny windows ----------

        // The mean of finite values rounded once, from their exact sum.
        private static double ExactMean(double[] w)
        {
            BigInteger sum = 0;
            foreach (double v in w) sum += Units(v);
            return NearestRatio(sum, w.Length, -1074);
        }

        private static double NearestRatio(BigInteger num, BigInteger den, int e)
        {
            if (num.IsZero) return 0;
            BigInteger q = BigInteger.DivRem(BigInteger.Abs(num) << 200, den, out BigInteger rem);
            if (!rem.IsZero) q |= 1;
            double r = Nearest(q, e - 200);
            return num.Sign < 0 ? -r : r;
        }

        private static double Nearest(BigInteger m, int e)
        {
            int bits = 0;
            while (BigInteger.One << bits <= m) bits++;
            int top = bits - 1 + e;
            int ulp = Math.Max(top - 52, -1074), shift = ulp - e;
            BigInteger q = m >> shift, rem = m - (q << shift), half = BigInteger.One << (shift - 1);
            if (rem > half || (rem == half && !q.IsEven)) q++;
            return (double)q * Math.Pow(2, ulp);
        }

        private static double[] Hann(int n)
        {
            var w = new double[n];
            for (int i = 0; i < n; i++) w[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (n - 1));
            return w;
        }

        private static void CheckMean(double[] w, string what)
        {
            double got = Window.CoherentGain(w), want = ExactMean(w);
            if (BitConverter.DoubleToInt64Bits(got) != BitConverter.DoubleToInt64Bits(want))
                throw new CheckFailedException(what + ": " + got.ToString("R") + " for " + want.ToString("R"));
        }

        // Windows whose mean is subnormal (scaled Hann, random signs, cancellation, means on and beside midpoints), and huge
        // windows with a few tiny entries: against the exact mean.
        public void CoherentGain_TinyMeansAndEntries_MatchExact()
        {
            var rng = new Random(3726);
            for (int trial = 0; trial < 3000; trial++)
            {
                int n = 1 + rng.Next(trial % 10 == 0 ? 3000 : 40);
                var w = new double[n];
                int kind = trial % 5;
                for (int i = 0; i < n; i++)
                {
                    if (kind == 0) w[i] = BitConverter.Int64BitsToDouble((long)(rng.NextDouble() * (1L << 52)));
                    else if (kind == 1) w[i] = (rng.Next(2) == 0 ? -1 : 1) * BitConverter.Int64BitsToDouble(rng.Next(0, 1 << 20));
                    else if (kind == 2) w[i] = (rng.NextDouble() - 0.5) * Math.Pow(2, -1000 - rng.Next(60));
                    else if (kind == 3) w[i] = (1 + rng.NextDouble()) * Math.Pow(2, 900 + rng.Next(100)) * (rng.Next(4) == 0 ? -1 : 1);
                    else w[i] = BitConverter.Int64BitsToDouble(n * (2L * rng.Next(1 << 20) + 1) / 2);   // sums near midpoints
                }
                if (kind == 3)
                    for (int j = rng.Next(1, 4); j > 0; j--)
                        w[rng.Next(n)] = j == 1 ? double.Epsilon : (rng.NextDouble() - 0.5) * Math.Pow(2, -rng.Next(1074));
                if (kind == 2 && n > 2) { w[0] = Math.Pow(2, -1010); w[1] = -Math.Pow(2, -1010); }   // cancellation
                if (kind == 3 && trial % 2 == 0)
                    for (int i = 0; i + 1 < n; i += 2) w[i + 1] = -w[i];                // huge pairs that cancel
                CheckMean(w, "trial " + trial + " (kind " + kind + ", n " + n + ")");
            }
            CheckMean(new[] { double.Epsilon, double.Epsilon, double.Epsilon, 0 }, "[3ε, 0]/4");
            CheckMean(new[] { double.Epsilon, 2 * double.Epsilon }, "1.5ε");
            CheckMean(new[] { double.Epsilon, 4 * double.Epsilon }, "2.5ε");
            CheckMean(new[] { -double.Epsilon, 0.0 }, "−ε/2");
            CheckMean(new[] { -double.Epsilon, 0.0, 0.0 }, "−ε/3");
            // huge entries that cancel, beside tiny ones: worked 2^600 down, the tiny ones rounded to 0 there
            CheckMean(new[] { Math.Pow(2, 400), -Math.Pow(2, 400), 3 * double.Epsilon }, "[2^400, −2^400, 3ε]");
            CheckMean(new[] { -Math.Pow(2, 1000), 1e-300, Math.Pow(2, 1000), -1e-310 }, "[−2^1000, 1e-300, 2^1000, −1e-310]");
            CheckMean(new[] { 1e301, 1e-320, -1e301, 0.0, 1e-320, 2 * double.Epsilon }, "[1e301, 1e-320, −1e301, 0, 1e-320, 2ε]");
        }

        // Hann(4096) times 1e-310 and 1e-315 (subnormal means) against times 1e-300: every such window went exact, 26 times as
        // long, and entries that cancel or that are nearly all subnormal fared alike. Hann(4096) times 1e300 with one entry
        // of 1e-300, and of ε, against an entry of 1e-200: under 2^-958 the window went exact, 70 times as long.
        public void CoherentGain_TinyMeansAndEntries_AreFast()
        {
            var hann = Hann(4096);
            double[] Times(double s) { var w = new double[hann.Length]; for (int i = 0; i < w.Length; i++) w[i] = hann[i] * s; return w; }
            var plain = Times(1e-300);
            double sink = 0;
            foreach (double s in new[] { 1e-310, 1e-315 })
            {
                var tiny = Times(s);
                CheckFast(() => sink += Window.CoherentGain(tiny), () => sink += Window.CoherentGain(plain), BoundSubnormalGain, 0.002,
                    "Hann times " + s + " against 1e-300");
            }
            // normal entries in pairs that cancel to subnormal differences (a subnormal mean), and Hann times 1e-310 with one
            // entry of 1e-300 (a normal mean, nearly every entry subnormal)
            var rng = new Random(3727);
            var pairs = new double[hann.Length];
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                pairs[i] = (1 + rng.NextDouble()) * Math.Pow(2, -1000);
                pairs[i + 1] = -pairs[i] + rng.Next(1, 1000) * Math.Pow(2, -1052);
            }
            var peaked = Times(1e-310);
            peaked[2048] = 1e-300;
            foreach (var (w, what) in new[] { (pairs, "pairs cancelling to a subnormal mean"), (peaked, "Hann times 1e-310 with one entry of 1e-300") })
                CheckFast(() => sink += Window.CoherentGain(w), () => sink += Window.CoherentGain(plain), BoundGain, 0.005, what + " against Hann times 1e-300");
            var big = Times(1e300);
            big[1] = 1e-200;
            foreach (double e in new[] { 1e-300, double.Epsilon })
            {
                var odd = Times(1e300);
                odd[1] = e;
                CheckFast(() => sink += Window.CoherentGain(odd), () => sink += Window.CoherentGain(big), BoundGain, 0.005,
                    "Hann times 1e300 with an entry of " + e + " against 1e-200");
            }
        }

        private const double BoundGain = 4;

        // Every entry subnormal goes straight to the grid of ε, at about 1.05 times; through the 2^600 try first it took
        // 1.65 to 1.8 times.
        private const double BoundSubnormalGain = 1.35;
    }
}
