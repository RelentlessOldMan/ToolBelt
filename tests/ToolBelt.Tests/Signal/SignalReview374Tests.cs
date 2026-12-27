using System;
using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 374 (Signal analysis, thirty-sixth pass). Each test failed before its fix, or guards a new
    // path against an exact reference. Timing tests time the slow and the plain input in turns, so a burst of load slows
    // both.
    public sealed class SignalReview374Tests
    {
        // The best of five runs of each, in turns, after at least ten of each and 500 ms to warm up (so the JIT has moved
        // both to their final tier: with three and 300 ms, a first attempt still timed the plain side at 4 times its speed
        // and passed a mutant): (slow, plain) in ms.
        private static (double, double) TimePair(Action slow, Action plain)
        {
            var warm = Stopwatch.StartNew();
            for (int i = 0; i < 10 || warm.ElapsedMilliseconds < 500; i++) { slow(); plain(); }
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

        // ---------- exact amplitudes ----------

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


        // ---------- Spectrum.Amplitude's double-double route ----------

        // The route took the nearest whole number to q alone and moved it one step, but q's tail can pass 1: the reviewer's
        // bin, 4503599627370230.498 units, came out at …231. Amplitudes from 2^51 units to just past 2^52, at lengths 1 to 40.
        public void Amplitude_DoubleDoubleRoute_MatchExact()
        {
            var z = new Complex[33];
            z[0] = new Complex(6.121703939522676E-307, 4.05470423168204E-307);
            Same(Spectrum.Amplitude(z)[0], BitConverter.Int64BitsToDouble(0x000FFFFFFFFFFEF6), "reviewer's bin");
            var rng = new Random(3741);
            for (int trial = 0; trial < 60000; trial++)
            {
                int n = 1 + trial % 40;
                var fft = new Complex[n];
                var units = new (long A, long B)[n];
                for (int k = 0; k <= n / 2; k++)
                {
                    bool edge = k == 0 || (n % 2 == 0 && k == n / 2);
                    double amp = trial % 3 == 0 ? 4503599627370496.0 - rng.Next(1 << 12) - rng.NextDouble() : (1 + rng.NextDouble()) * 2251799813685248.0;
                    double target = amp * (edge ? n : n * 0.5);
                    double angle = rng.NextDouble() * Math.PI / 2;
                    double a = Math.Floor(target * Math.Cos(angle)), b = Math.Floor(Math.Sqrt(Math.Max(0, target * target - a * a)));
                    units[k] = ((long)a, (long)b);
                    fft[k] = new Complex(a * double.Epsilon, b * double.Epsilon);
                }
                double[] got = Spectrum.Amplitude(fft);
                for (int k = 0; k <= n / 2; k++)
                {
                    bool edge = k == 0 || (n % 2 == 0 && k == n / 2);
                    BigInteger g = NearestUnits(units[k].A, units[k].B, edge ? 2 * n : n);
                    if (g < 4503599627370496)
                        Same(got[k], BitConverter.Int64BitsToDouble((long)g), "n " + n + ", k " + k + ", (" + units[k].A + ", " + units[k].B + ")");
                }
            }
        }

        // ---------- subnormal records: speed ----------

        // Each test times a record near 2^-1040 (or one with a subnormal tail) against the same shape near 1e-300 (or with a
        // tail of zeros). Before the fixes the slow side took 4 to 10 times as long; the bound leaves room for noise. Resample
        // and CycleMeasurements still pay for their bit work on every subnormal (1.25 and 1.5 times), so their bounds are
        // wider, still well under the 6.5 and 5.4 times before.
        private const double Bound = 1.6, Slack = 0.05;
        private const int N = 65536;
        private static readonly double Tiny = Math.Pow(2, -1040);

        private static double[] Shape(int n, Func<int, double> f, double scale)
        {
            var r = new double[n];
            for (int i = 0; i < n; i++) r[i] = f(i) * scale;
            return r;
        }

        private static double Sine(int i) => Math.Sin(0.0123 * i);
        private static double Pulse(int i) => Math.Tanh(4 * Math.Sin(2 * Math.PI * i / 1000.0));

        // 0.5·sin for the first eighth, then tail·sin.
        private static double[] Tail(double tail) => Shape(N, i => i < N / 8 ? 0.5 * Sine(i) : tail * Sine(i), 1);

        public void Resample_Subnormal_IsFast()
        {
            double[] tiny = Shape(N, Sine, Tiny), small = Shape(N, Sine, 1e-300);
            CheckFast(() => Resample.Linear(tiny, 3 * N + 1), () => Resample.Linear(small, 3 * N + 1), 2, Slack, "Linear");
            CheckFast(() => Resample.ToRate(tiny, 7, 23), () => Resample.ToRate(small, 7, 23), 2, Slack, "ToRate");
            // against a tail near 1e-300, not zeros: equal neighbours return at once
            double[] tail = Tail(Tiny), near = Tail(1e-300);
            CheckFast(() => Resample.Linear(tail, 3 * N + 1), () => Resample.Linear(near, 3 * N + 1), 2, Slack, "Linear, tail");
        }

        public void PulseMeasurements_Subnormal_AreFast()
        {
            double[] tiny = Shape(N, Pulse, Tiny), small = Shape(N, Pulse, 1e-300);
            CheckFast(() => PulseMeasurements.StateLevels(tiny), () => PulseMeasurements.StateLevels(small), Bound, Slack, "StateLevels");
            CheckFast(() => PulseMeasurements.RiseTime(tiny, 1000), () => PulseMeasurements.RiseTime(small, 1000), Bound, Slack, "RiseTime");
            CheckFast(() => PulseMeasurements.DutyCycle(tiny), () => PulseMeasurements.DutyCycle(small), Bound, Slack, "DutyCycle");
        }

        public void CycleMeasurements_Subnormal_IsFast()
        {
            double[] tiny = Shape(N, Pulse, Tiny), small = Shape(N, Pulse, 1e-300);
            CheckFast(() => CycleMeasurements.Measure(tiny, 1000), () => CycleMeasurements.Measure(small, 1000), 2.5, Slack, "Measure");
        }

        public void Rms_Subnormal_IsFast()
        {
            double[] tiny = Shape(N, Sine, Tiny), small = Shape(N, Sine, 1e-300);
            CheckFast(() => LevelConversions.Rms(tiny), () => LevelConversions.Rms(small), Bound, Slack, "subnormal record");
            double[] tail = Tail(Tiny), zeros = Tail(0);
            CheckFast(() => LevelConversions.Rms(tail), () => LevelConversions.Rms(zeros), Bound, Slack, "subnormal tail");
        }

        public void Fft_Subnormal_IsFast()
        {
            Complex[] Record(int n, double scale)
            {
                var r = new Complex[n];
                for (int i = 0; i < n; i++) r[i] = new Complex(Sine(i) * scale, Pulse(i) * scale);
                return r;
            }
            Complex[] tiny = Record(16384, Tiny), small = Record(16384, 1e-300);
            CheckFast(() => Fft.Forward(tiny), () => Fft.Forward(small), Bound, Slack, "radix 2");
            Complex[] tinyB = Record(12000, Tiny), smallB = Record(12000, 1e-300);
            CheckFast(() => Fft.Forward(tinyB), () => Fft.Forward(smallB), Bound, Slack, "Bluestein");
        }

        public void Goertzel_SubnormalTail_IsFast()
        {
            double[] tail = Tail(Tiny), zeros = Tail(0);
            CheckFast(() => Goertzel.Estimate(tail, 0.1, 1), () => Goertzel.Estimate(zeros, 0.1, 1), Bound, Slack, "0.5 peak");
            double[] loud = Shape(N, i => i < N / 8 ? 1e10 * Sine(i) : Tiny * Sine(i), 1);
            double[] loudZeros = Shape(N, i => i < N / 8 ? 1e10 * Sine(i) : 0, 1);
            CheckFast(() => Goertzel.Estimate(loud, 0.1, 1), () => Goertzel.Estimate(loudZeros, 0.1, 1), Bound, Slack, "1e10 peak");
        }

        public void EquivalentNoiseBandwidth_Subnormal_IsFast()
        {
            double[] hann = Window.Create(WindowType.Hann, N);
            double[] tiny = Shape(N, i => hann[i], Tiny), small = Shape(N, i => hann[i], 1e-300);
            CheckFast(() => Window.EquivalentNoiseBandwidth(tiny), () => Window.EquivalentNoiseBandwidth(small), Bound, Slack, "Hann");
        }

        // ---------- subnormal records: values ----------

        // y·2^s rounded once to the nearest double, ties to even.
        private static double TimesPow2(double y, int s)
        {
            if (y == 0 || double.IsInfinity(y) || double.IsNaN(y)) return y;
            var (m, e) = Decompose(y);
            double r = Nearest(BigInteger.Abs(m), e + s);
            return m < 0 ? -r : r;
        }

        // A tiny draw: a random mantissa at a random scale from 2^-1074 up to about 2^-1000, either sign, sometimes 0.
        private static double TinyDraw(Random rng)
        {
            if (rng.Next(20) == 0) return 0;
            double v = (1 + rng.NextDouble()) * Math.Pow(2, -1000 - rng.Next(60));
            if (v == 0) v = double.Epsilon;
            return rng.Next(2) == 0 ? v : -v;
        }

        // Radix 2 works a record under 2^-500 at 2^600 up, so its results are the transform of the record 2^600 up (normal,
        // with no scaling of its own) scaled back and rounded once; Bluestein works at 2^-e, e from the peak. Forward and
        // inverse, at random tiny records.
        public void Fft_TinyRecords_MatchScaledRecords()
        {
            var rng = new Random(3742);
            int[] lengths = { 1, 2, 4, 8, 16, 64, 3, 5, 6, 7, 12, 100 };
            for (int trial = 0; trial < 3000; trial++)
            {
                int n = lengths[trial % lengths.Length];
                var x = new Complex[n];
                double max = 0;
                for (int i = 0; i < n; i++)
                {
                    x[i] = new Complex(TinyDraw(rng), TinyDraw(rng));
                    max = Math.Max(max, Math.Max(Math.Abs(x[i].Real), Math.Abs(x[i].Imaginary)));
                }
                if (max == 0) continue;
                int shift = Fft.IsPowerOfTwo(n) ? 600 : -(int)Math.Ceiling(Math.Log(max, 2));
                var up = new Complex[n];
                double half = Math.Pow(2, shift / 2), rest = Math.Pow(2, shift - shift / 2);   // 2^1074 alone is ∞
                for (int i = 0; i < n; i++) up[i] = new Complex(x[i].Real * half * rest, x[i].Imaginary * half * rest);
                foreach (bool inverse in new[] { false, true })
                {
                    Complex[] got = inverse ? Fft.Inverse(x) : Fft.Forward(x), want = inverse ? Fft.Inverse(up) : Fft.Forward(up);
                    for (int k = 0; k < n; k++)
                    {
                        string what = (inverse ? "inverse" : "forward") + " n " + n + ", trial " + trial + ", bin " + k;
                        Same(got[k].Real, TimesPow2(want[k].Real, -shift), what + " real");
                        Same(got[k].Imaginary, TimesPow2(want[k].Imaginary, -shift), what + " imaginary");
                    }
                }
            }
        }

        // A loud peak scales every sample down by 2^-e; a sample that lands subnormal was rounded twice (by 2^-(e/2), then
        // the rest; round 374). The tiny samples come first so they shape the state before the last, loud one: the phase reads it.
        public void Goertzel_LoudPeak_ScalesTinySamplesOnce()
        {
            var rng = new Random(3743);
            for (int trial = 0; trial < 4000; trial++)
            {
                int n = 2 + rng.Next(40);
                var x = new double[n];
                // short mantissas k·ε·2^j (j under e + 8), so the two roundings meet ties: 11ε at e = 3 gave 2ε for ε
                int top = trial % 4 == 0 ? 1 + rng.Next(1000) : 2 + rng.Next(60);
                for (int i = 0; i < n - 1; i++)
                    x[i] = (rng.Next(2) == 0 ? 1 : -1) * (1 + rng.Next(255)) * double.Epsilon * Math.Pow(2, rng.Next(Math.Min(top + 8, 900)));
                x[n - 1] = (1 + rng.NextDouble()) * Math.Pow(2, top - 1);
                double peak = 0;
                foreach (double v in x) peak = Math.Max(peak, Math.Abs(v));
                int e = (int)Math.Ceiling(Math.Log(peak, 2));
                var scaled = new double[n];
                for (int i = 0; i < n; i++) scaled[i] = TimesPow2(x[i], -e);
                double f = rng.NextDouble() * 0.5;
                var (gm, gp) = Goertzel.Estimate(x, f, 1);
                var (wm, wp) = Goertzel.Estimate(scaled, f, 1);
                Same(gp, wp, "phase, trial " + trial + ", e " + e);
                Same(gm, wm * Math.Pow(2, e / 2) * Math.Pow(2, e - e / 2), "magnitude, trial " + trial);
            }
        }

        // A subnormal sample over a peak of at least 2^-484 is skipped (its square is 0); under it, both are taken from their
        // mantissas. Either way Rms must match the plain formula, Σ (x/peak)², at every scale.
        public void Rms_MatchesPlainFormula()
        {
            var rng = new Random(3744);
            for (int trial = 0; trial < 20000; trial++)
            {
                int n = 1 + rng.Next(30);
                var x = new double[n];
                double top = Math.Pow(2, -1060 + rng.Next(1100));
                for (int i = 0; i < n; i++)
                    x[i] = rng.Next(3) == 0 ? TinyDraw(rng) : (rng.NextDouble() - 0.5) * top;
                double scale = 0;
                foreach (double v in x) scale = Math.Max(scale, Math.Abs(v));
                double want = scale;
                if (scale != 0)
                {
                    double sum = 0;
                    foreach (double v in x) { double r = v / scale; sum += r * r; }
                    want = scale * Math.Sqrt(sum / n);
                }
                Same(LevelConversions.Rms(x), want, "trial " + trial);
            }
        }

        // Interpolated 2^600 up and scaled back, a tiny record must give what the record 2^1000 up gives scaled back, once
        // rounded (both work in normal numbers there). Since round 375 the tiny record's value is rounded once on the
        // subnormal grid, and the record 2^1000 up rounded to 53 bits first: the two agree wherever scaling back is exact,
        // and elsewhere within a unit of 2^-1074 (SignalReview375Tests checks the values against an exact reference).
        private static void SameOnce(double got, double up, string what)
        {
            double back = TimesPow2(up, -1000);
            if (TimesPow2(back, 1000) == up) Same(got, back, what);
            else Check.True(Math.Abs(got - back) <= double.Epsilon, what + ": " + got.ToString("R") + " for about " + back.ToString("R"));
        }

        public void Resample_TinyRecords_MatchScaledRecords()
        {
            var rng = new Random(3745);
            for (int trial = 0; trial < 3000; trial++)
            {
                int n = 2 + rng.Next(10), length = 2 + rng.Next(40);
                var x = new double[n];
                for (int i = 0; i < n; i++) x[i] = TinyDraw(rng) * Math.Pow(2, -rng.Next(20));
                var up = new double[n];
                for (int i = 0; i < n; i++) up[i] = x[i] * Math.Pow(2, 1000);
                double[] got = Resample.Linear(x, length), want = Resample.Linear(up, length);
                for (int k = 0; k < length; k++) SameOnce(got[k], want[k], "Linear, trial " + trial + ", point " + k);
                double target = 1 + rng.Next(20);
                got = Resample.ToRate(x, 7, target);
                want = Resample.ToRate(up, 7, target);
                for (int k = 0; k < got.Length; k++) SameOnce(got[k], want[k], "ToRate, trial " + trial + ", point " + k);
            }
        }

        // Up, the bandwidth's sums take a subnormal entry from its mantissa: the same value as the window 2^600 up.
        public void EquivalentNoiseBandwidth_SubnormalWindow_MatchesScaledWindow()
        {
            var rng = new Random(3746);
            for (int trial = 0; trial < 3000; trial++)
            {
                int n = 1 + rng.Next(30);
                var w = new double[n];
                for (int i = 0; i < n; i++) w[i] = TinyDraw(rng) * Math.Pow(2, -rng.Next(30));
                if (Array.TrueForAll(w, v => v == 0)) continue;
                var up = new double[n];
                for (int i = 0; i < n; i++) up[i] = w[i] * Math.Pow(2, 600);
                Same(Window.EquivalentNoiseBandwidth(w), Window.EquivalentNoiseBandwidth(up), "trial " + trial);
            }
        }

        // A result's bits, or the exception's type: a refusal must be the same refusal.
        private static string Outcome(Func<double> f)
        {
            try { return BitConverter.DoubleToInt64Bits(f()).ToString("X16"); }
            catch (Exception e) { return e.GetType().Name; }
        }

        // A tiny pulse train: (pulse + noise)·2^-k, k from 1000 to 1059, so most samples are subnormal and some negative.
        private static double[] TinyPulses(Random rng, int n)
        {
            double scale = Math.Pow(2, -1000 - rng.Next(60)), period = 8 + rng.Next(40);
            var x = new double[n];
            for (int i = 0; i < n; i++) x[i] = (Math.Tanh(3 * Math.Sin(2 * Math.PI * i / period)) + 0.2 * (rng.NextDouble() - 0.5)) * scale;
            return x;
        }

        // Pulse and cycle measurements take a record under 2^-1000 2^600 up, a subnormal sample from its mantissa: times and
        // fractions must be those of the record 2^600 up, and levels those levels times 2^-600.
        public void PulseAndCycle_TinyRecords_MatchScaledRecords()
        {
            var rng = new Random(3747);
            for (int trial = 0; trial < 1500; trial++)
            {
                double[] x = TinyPulses(rng, 20 + rng.Next(200));
                var up = new double[x.Length];
                for (int i = 0; i < x.Length; i++) up[i] = x[i] * Math.Pow(2, 600);
                string what = "trial " + trial;
                var (lo, hi) = PulseMeasurements.StateLevels(x);
                var (ulo, uhi) = PulseMeasurements.StateLevels(up);
                Same(lo, ulo * Math.Pow(2, -600), what + " low");
                Same(hi, uhi * Math.Pow(2, -600), what + " high");
                Equal(Outcome(() => PulseMeasurements.RiseTime(x, 1000)), Outcome(() => PulseMeasurements.RiseTime(up, 1000)), what + " rise");
                Equal(Outcome(() => PulseMeasurements.FallTime(x, 1000)), Outcome(() => PulseMeasurements.FallTime(up, 1000)), what + " fall");
                Equal(Outcome(() => PulseMeasurements.PulseWidth(x, 1000)), Outcome(() => PulseMeasurements.PulseWidth(up, 1000)), what + " width");
                Equal(Outcome(() => PulseMeasurements.DutyCycle(x)), Outcome(() => PulseMeasurements.DutyCycle(up)), what + " duty");
                CycleStatistics c = CycleMeasurements.Measure(x, 1000), cu = CycleMeasurements.Measure(up, 1000);
                Same(c.Level, cu.Level * Math.Pow(2, -600), what + " level");
                Same(c.MeanPeriod, cu.MeanPeriod, what + " period");
                Same(c.MeanDutyCycle, cu.MeanDutyCycle, what + " cycle duty");
                Same(c.PeakToPeakJitter, cu.PeakToPeakJitter, what + " jitter");
            }
        }

        private static void Equal(string got, string want, string what)
        {
            if (got != want) throw new CheckFailedException(what + ": " + got + " for " + want);
        }

        // ---------- a result just over half a unit (the .NET Framework suite) ----------

        // .NET Framework's Math.Round took 0.5000000000000001 to 0 (floor(u + 0.5), the sum rounding to 1, less 1 as odd), so
        // results built from a count of 2^-1074 units came out 0 for ε there. Each value here is exactly 0.5 + 2^-53 units.
        public void JustOverHalfAUnit_RoundsUp()
        {
            const double JustOver = 0.50000000000000011;                   // 0.5 + 2^-53
            double e = double.Epsilon;
            Same(Resample.ToRate(new[] { 0, e }, JustOver, 1)[1], e, "ToRate");
            Same(Resample.ToRate(new[] { 0, -e }, JustOver, 1)[1], -e, "ToRate, negative");
            Same(Convolution.Convolve(new[] { e }, new[] { JustOver })[0], e, "Convolve");
            Same(Convolution.Convolve(new[] { -e }, new[] { JustOver })[0], -e, "Convolve, negative");
            Same(Convolution.Convolve(new[] { 3 * e }, new[] { JustOver })[0], 2 * e, "Convolve, 1.5 + 3·2^-53 units");
            // and ties to even, either way
            for (int k = 1; k <= 7; k += 2)
            {
                double half = (k / 2 % 2 == 0 ? k / 2 : k / 2 + 1) * e;      // k/2 units to even
                Same(Resample.ToRate(new[] { 0, k * e }, 0.5, 1)[1], half, "ToRate, " + k + "/2 units");
                Same(Convolution.Convolve(new[] { k * e }, new[] { 0.5 })[0], half, "Convolve, " + k + "/2 units");
                Same(Convolution.Convolve(new[] { -k * e }, new[] { 0.5 })[0], -half, "Convolve, −" + k + "/2 units");
            }
            // an inverse whose bin 1 is −0.5 units and a rounding error over (the twiddles): the round 104 suite's trial 298
            var spec = new[] { new Complex(23 * e, -17 * e), new Complex(-26 * e, -24 * e), new Complex(-14 * e, -11 * e), new Complex(-30 * e, -17 * e) };
            var big = new Complex[4];
            for (int i = 0; i < 4; i++) big[i] = new Complex(spec[i].Real * Math.Pow(2, 600), spec[i].Imaginary * Math.Pow(2, 600));
            Complex[] got = Fft.Inverse(spec), want = Fft.Inverse(big);
            for (int i = 0; i < 4; i++)
            {
                Same(got[i].Real, want[i].Real * Math.Pow(2, -600), "Inverse, bin " + i + " real");
                Same(got[i].Imaginary, want[i].Imaginary * Math.Pow(2, -600), "Inverse, bin " + i + " imaginary");
            }
        }
    }
}
