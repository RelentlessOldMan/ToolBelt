using System;
using System.Diagnostics;
using System.Numerics;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 366 (Signal analysis, twenty-eighth pass). Each test failed before its fix. The timing
    // tests time the slow and the plain input in turns, so a burst of load slows both.
    public sealed class SignalReview366Tests
    {
        // The best of five runs of each, in turns, after three of each to warm up: (slow, plain) in ms.
        private static (double, double) TimePair(Action slow, Action plain)
        {
            for (int i = 0; i < 3; i++) { slow(); plain(); }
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

        private static void CheckClose(double want, double got, double tolerance, string what)
        {
            if (!(Math.Abs(got - want) <= tolerance * Math.Abs(want)))
                throw new CheckFailedException(what + ": " + got.ToString("R") + " for " + want.ToString("R"));
        }

        // ---------- PhaseUnwrap.Unwrap: huge jumps ----------

        // A difference past double.MaxValue threw "too large to unwrap", though every unwrapped value is the one before plus
        // a jump within ±π.
        public void Unwrap_OverflowingDifferences_Unwrap()
        {
            double[] u = PhaseUnwrap.Unwrap(new[] { -1e308, 1e308 });
            Check.Equal(-1e308, u[0]);
            Check.Equal(-1e308, u[1]);
            u = PhaseUnwrap.Unwrap(new[] { -9e307, 9e307, 9e307, -9e307 });
            for (int i = 0; i < u.Length; i++) CheckClose(-9e307, u[i], 1e-15, "u[" + i + "]");
            u = PhaseUnwrap.Unwrap(new[] { double.MaxValue, -double.MaxValue });
            Check.Equal(double.MaxValue, u[1]);
        }

        // The turn count ⌊(delta + π)/2π⌋ could not step by one turn past 2^53: [0, 1.7e308] gave −2e292 for 0. Against
        // x plus the correction (rest − x) rounded once, where rest is x's exact remainder by the double 2π, taken into
        // [−π, π] with ±π keeping x's sign.
        public void Unwrap_HugeJumps_MatchExact()
        {
            const double Turn = 2 * Math.PI;
            var rng = new Random(3661);
            var (mt, et) = Decompose(Turn);
            var (mp, ep) = Decompose(Math.PI);
            for (int trial = 0; trial < 20000; trial++)
            {
                double x = (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(3, 1023));
                if (rng.Next(2) == 0) x = -x;
                var (mx, ex) = Decompose(x);
                int e = Math.Min(ex, et);
                BigInteger bx = new BigInteger(mx) << (ex - e), bt = new BigInteger(mt) << (et - e), bp = new BigInteger(mp) << (ep - e);
                BigInteger rest = BigInteger.Remainder(bx, bt);
                if (rest > bp) rest -= bt;
                else if (rest < -bp) rest += bt;
                double step = Nearest(rest - bx, e);
                var (ms, es) = Decompose(step);
                int f = Math.Min(ex, es);
                double want = Nearest((new BigInteger(mx) << (ex - f)) + (new BigInteger(ms) << (es - f)), f);
                double got = PhaseUnwrap.Unwrap(new[] { 0, x })[1];
                if (BitConverter.DoubleToInt64Bits(got) != BitConverter.DoubleToInt64Bits(want) && !(got == 0 && want == 0))
                    throw new CheckFailedException($"Unwrap([0, {x:R}]): {got:R} for {want:R}");
            }
            Check.True(Math.Abs(PhaseUnwrap.Unwrap(new[] { 0, 1.7e308 })[1]) < 1e292, "[0, 1.7e308]");
        }

        // ---------- WelchPsd: a loud sample at zero weight ----------

        // The segment was scaled by its raw peak: 1e200 at the Hann window's zero weight took 1e-150 below the subnormal
        // range, and the density came out 0. A zero-weight sample changes nothing, so it matches the segment without it.
        public void Welch_LoudSampleAtZeroWeight_KeepsQuietOnes()
        {
            var (_, quiet) = WelchPsd.Estimate(new[] { 0, 1e-150, 1e-150, 0 }, 1, 4, 0, WindowType.Hann);
            var (_, loud) = WelchPsd.Estimate(new[] { 1e200, 1e-150, 1e-150, 0 }, 1, 4, 0, WindowType.Hann);
            Check.True(quiet[0] > 1e-301 && quiet[0] < 1e-299, "DC without the loud sample: " + quiet[0]);
            for (int k = 0; k < quiet.Length; k++) CheckClose(quiet[k], loud[k], 1e-14, "bin " + k);
            (_, loud) = WelchPsd.Estimate(new[] { double.MaxValue, 1e-150, 1e-150, 0 }, 1, 4, 0, WindowType.Hann);
            for (int k = 0; k < quiet.Length; k++) CheckClose(quiet[k], loud[k], 1e-14, "bin " + k + " beside MaxValue");
        }

        // ---------- Spectrum.Power: rounded once ----------

        // Squaring the rounded amplitude rounded twice: X0 = 1 at N = 10 gave 0.010000000000000002. Against the exact
        // c·(re² + im²)/N² (c = 1 at DC and Nyquist, 4 inside) rounded once, over integer bins, random bins of every size,
        // subnormal results and overflow.
        public void Power_MatchesExact()
        {
            var x = new Complex[10];
            x[0] = 1;
            Check.Equal(0.01, Spectrum.Power(x)[0]);
            // j odd with j² in [2^53, 2^54) sits exactly on a midpoint; 1e-10 imaginary takes it just past, lost in doubles
            for (long j = 94906267; j < 94906267 + 400; j += 2)
            {
                double got = Spectrum.Power(new[] { new Complex(j, 1e-10) })[0], want = ExactPower(j, 1e-10, 1, true);
                Check.True(got == want, $"Power of ({j}, 1e-10): {got:R} for {want:R}");
                got = Spectrum.Power(new[] { new Complex(0, 0), new Complex(j, 1e-10), new Complex(0, 0) })[1];
                want = ExactPower(j, 1e-10, 3, false);
                Check.True(got == want, $"Power of ({j}, 1e-10) inside: {got:R} for {want:R}");
            }
            var rng = new Random(3662);
            for (int trial = 0; trial < 3000; trial++)
            {
                int n = rng.Next(1, 40);
                var fft = new Complex[n];
                int kind = trial % 4;
                for (int k = 0; k < n; k++)
                {
                    double re, im;
                    if (kind == 0) { re = rng.Next(-1000, 1001); im = rng.Next(-1000, 1001); }
                    else
                    {
                        int lo = kind == 1 ? -1074 : kind == 2 ? -560 : 480, hi = kind == 1 ? 1023 : kind == 2 ? -500 : 540;
                        re = Random(rng, lo, hi);
                        im = rng.Next(4) == 0 ? 0 : Random(rng, lo, hi);
                    }
                    fft[k] = new Complex(re, im);
                }
                double[] got = Spectrum.Power(fft);
                for (int k = 0; k < got.Length; k++)
                {
                    bool edge = k == 0 || (n % 2 == 0 && k == n / 2);
                    double want = ExactPower(fft[k].Real, fft[k].Imaginary, n, edge);
                    if (BitConverter.DoubleToInt64Bits(got[k]) != BitConverter.DoubleToInt64Bits(want))
                        throw new CheckFailedException($"Power of ({fft[k].Real:R}, {fft[k].Imaginary:R}), N = {n}, k = {k}: {got[k]:R} for {want:R}");
                }
            }
        }

        // ±m·2^e with a random 53-bit m and e in [lo, hi] (subnormals as the grid allows).
        private static double Random(Random rng, int lo, int hi)
        {
            double m = 1 + rng.NextDouble();
            int e = rng.Next(lo, hi + 1);
            double v = m * Math.Pow(2, Math.Max(e, -1022)) * Math.Pow(2, Math.Min(0, e + 1022));
            return rng.Next(2) == 0 ? v : -v;
        }

        private static double ExactPower(double re, double im, int n, bool edge)
        {
            var (mr, er) = Decompose(re);
            var (mi, ei) = Decompose(im);
            int e = Math.Min(er, ei);
            BigInteger r = new BigInteger(mr) << (er - e), i = new BigInteger(mi) << (ei - e);
            BigInteger num = (r * r + i * i) * (edge ? 1 : 4), den = (BigInteger)n * n;
            if (num.IsZero) return 0;
            int shift = 0;
            while ((num << shift) / den < (BigInteger.One << 64)) shift += 8;
            BigInteger q = BigInteger.DivRem(num << shift, den, out BigInteger rem);
            q = (q << 1) | (rem.IsZero ? BigInteger.Zero : BigInteger.One);  // a sticky bit below
            return Nearest(q, 2 * e - shift - 1);
        }

        // ---------- SavitzkyGolay and Convolution: subnormal operands ----------

        // A window of subnormal samples was worked from ScaledUp's multiply by 2^600, which costs a microcode assist on a
        // subnormal: 32 times as long as normal data, and near 1e-305 12 times.
        public void SavitzkyGolay_SubnormalData_IsFast()
        {
            var rng = new Random(3663);
            int n = 200000;
            var normal = new double[n];
            var subnormal = new double[n];
            var near = new double[n];
            for (int i = 0; i < n; i++)
            {
                double v = rng.NextDouble() * 2 - 1;
                normal[i] = v;
                subnormal[i] = v * 1e-310;
                near[i] = v * 1e-305;
            }
            CheckFast(() => SavitzkyGolay.Smooth(subnormal, 11, 3), () => SavitzkyGolay.Smooth(normal, 11, 3), 4, 5, "subnormal");
            CheckFast(() => SavitzkyGolay.Smooth(near, 11, 3), () => SavitzkyGolay.Smooth(normal, 11, 3), 4, 5, "near 1e-305");
        }

        // A subnormal kernel's products went through a multiply by 2^600 on the subnormal side, and the tiny-result path
        // tried the subnormal sum first even where the last result was normal: 8 times as long as a kernel near 1e-300.
        public void Convolve_SubnormalKernel_IsFast()
        {
            var rng = new Random(3664);
            var a = new double[20000];
            var subnormal = new double[64];
            var small = new double[64];
            for (int i = 0; i < a.Length; i++) a[i] = rng.NextDouble() * 2 - 1;
            for (int i = 0; i < subnormal.Length; i++)
            {
                double v = rng.NextDouble() * 2 - 1;
                subnormal[i] = v * 1e-310;
                small[i] = v * 1e-300;
            }
            CheckFast(() => Convolution.Convolve(a, subnormal), () => Convolution.Convolve(a, small), 4, 5, "subnormal kernel");
        }

        // A finite x as an integer mantissa times a power of two.
        private static (long Mantissa, int Exponent) Decompose(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int exp = (int)((bits >> 52) & 0x7FF);
            long man = bits & 0xFFFFFFFFFFFFFL;
            if (exp == 0) exp = 1; else man |= 1L << 52;
            return (bits < 0 ? -man : man, exp - 1075);
        }

        // v·2^e rounded once to the nearest double, ties to even, subnormals and overflow included; 0 as +0.
        private static double Nearest(BigInteger v, int e)
        {
            if (v.IsZero) return 0;
            BigInteger m = BigInteger.Abs(v);
            int length = 0;
            for (BigInteger t = m; !t.IsZero; t >>= 1) length++;
            int ulp = Math.Max(length + e - 53, -1074), shift = ulp - e;
            BigInteger q;
            if (shift <= 0) q = m << -shift;
            else
            {
                q = m >> shift;
                BigInteger rem = m - (q << shift), halfUnit = BigInteger.One << (shift - 1);
                if (rem > halfUnit || (rem == halfUnit && !q.IsEven)) q++;
            }
            double r = (double)q * Math.Pow(2, Math.Max(ulp, -1022)) * Math.Pow(2, Math.Min(0, ulp + 1022));
            return v.Sign < 0 ? -r : r;
        }
    }
}
