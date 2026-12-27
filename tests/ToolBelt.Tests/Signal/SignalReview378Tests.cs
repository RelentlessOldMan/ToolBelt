using System;
using System.Diagnostics;
using System.Numerics;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 378 (Signal analysis, fortieth pass). Each test failed before its fix, or guards a new
    // path against an independent reference. Timing tests time the slow and the plain input in turns, so a burst of load
    // slows both.
    public sealed class SignalReview378Tests
    {
        // The best of five runs of each, in turns, after at least five of each and 500 ms to warm up: (slow, plain) in ms.
        private static (double, double) TimePair(Action slow, Action plain)
        {
            var warm = Stopwatch.StartNew();
            for (int i = 0; i < 5 || warm.ElapsedMilliseconds < 500; i++) { slow(); plain(); }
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

        // A normal head (an eighth, a sine near 0.6·2^head) and a tail m·2^e, m under 4e15 (so subnormal for e = −1074).
        private static double[] Tail(int n, int head, int e, int seed)
        {
            var rng = new Random(seed);
            var x = new double[n];
            for (int i = 0; i < n; i++)
                x[i] = i < n / 8 ? (0.5 * Math.Sin(i * 0.1) + 0.6) * Math.Pow(2, head) : (rng.NextDouble() - 0.5) * 8e15 * Math.Pow(2, e);
            return x;
        }

        // ---------- Hampel: windows of subnormal samples ----------

        // Each read of a tiny window multiplied a subnormal by 2^600 (and each read at scale 1 by 1), a microcode assist every
        // time: a subnormal tail took 1.8 to 2.2 times as long as the tail 2^80 up, a whole subnormal record the same.
        public void Filter_SubnormalSamples_AreNotSlow()
        {
            double sink = 0;
            foreach (int halfWindow in new[] { 3, 25, 200 })
                foreach (int head in new[] { 0, -1074 })
                {
                    double[] tail = Tail(8192, head, -1074, 3781), up = Tail(8192, head + 80, -994, 3781);
                    CheckFast(() => sink += Hampel.Filter(tail, halfWindow)[7], () => sink += Hampel.Filter(up, halfWindow)[7], 1.4, 0.2,
                        "half-window " + halfWindow + ", head 2^" + head);
                }
            GC.KeepAlive(sink);
        }

        // Values kept 2^600 up are built from the bits, so a record under 2^-500 (every window scaled) filters as the record
        // 2^600 up (no window scaled) does, scaled back: replaced samples rounded once, kept ones as they are.
        public void Filter_TinyRecords_MatchTheRecordScaledUp()
        {
            var rng = new Random(3782);
            double up = Math.Pow(2, 600), down = Math.Pow(2, -600);
            int replaced = 0;
            for (int trial = 0; trial < 400; trial++)
            {
                int n = 1 + rng.Next(120), halfWindow = 1 + rng.Next(8);
                int head = -1074 + rng.Next(574);
                var x = new double[n];
                for (int i = 0; i < n; i++)
                {
                    int kind = rng.Next(4);
                    double v = kind == 0 ? (0.25 + rng.NextDouble()) * Math.Pow(2, head)
                        : kind == 1 ? Math.Floor(rng.NextDouble() * 64) * double.Epsilon
                        : kind == 2 ? rng.Next(1, 1 << 30) * (double)(1 << rng.Next(23)) * double.Epsilon : 0;
                    x[i] = rng.Next(2) == 0 ? v : -v;
                }
                var scaled = new double[n];
                for (int i = 0; i < n; i++) scaled[i] = x[i] * up;
                double nSigmas = rng.Next(4) * 0.75;
                double[] got = Hampel.Filter(x, halfWindow, nSigmas), want = Hampel.Filter(scaled, halfWindow, nSigmas);
                for (int i = 0; i < n; i++)
                {
                    double w = want[i] * down;
                    if (!want[i].Equals(scaled[i])) replaced++;
                    Check.True(got[i].Equals(w), "trial " + trial + ", sample " + i + ": " + got[i] + " for " + w);
                }
            }
            Check.True(replaced > 200, "only " + replaced + " samples replaced");
        }

        // ---------- PeakInterpolation.SpectralPeak: a subnormal frequency ----------

        // A subnormal result was refused by the double fast path, so every call at a subnormal sample rate took the BigInteger
        // comparisons: 4.6 to 5 times as long as the rate 2^80 up. Then (round 378's correctness reviewer) x·y/n on the
        // subnormal rate before the fast path was 1.4 times, and a frequency under 1.5·2^-1074 (lengths from 20,000 at 1e-320)
        // still took the BigInteger path, 3.4 times.
        public void SpectralPeak_SubnormalRate_IsNotSlow()
        {
            var magnitude = new[] { 0.1, 0.5, 0.9, 0.7, 0.2 };
            double sink = 0;
            foreach (var (rate, length) in new[] { (3e-310, 1000), (1e-320, 1000), (1e-320, 20000), (1e-322, 1000), (2e-308, 1000) })
            {
                double plain = rate * Math.Pow(2, 80);
                CheckFast(() => { for (int i = 0; i < 5000; i++) sink += PeakInterpolation.SpectralPeak(magnitude, rate, length + i).Frequency; },
                    () => { for (int i = 0; i < 5000; i++) sink += PeakInterpolation.SpectralPeak(magnitude, plain, length + i).Frequency; },
                    1.2, 0.05, "rate " + rate + ", lengths from " + length);
            }
            GC.KeepAlive(sink);
        }

        // ---------- Hampel: an even window's median (round 378's correctness reviewer, documented) ----------

        // The median of two is their mean rounded to a double and the verdicts follow it: the exact midpoint of [1, 1 + 3ε]
        // is 1 + 1.5ε, which rounds to 1 + 2ε, so the first lies 2ε off and the second ε (MAD 1.5ε, threshold about 1.11ε).
        public void Filter_EvenWindowMedian_IsTheRoundedMean()
        {
            double e = Math.Pow(2, -52);
            double[] got = Hampel.Filter(new[] { 1, 1 + 3 * e }, 1, 0.5);
            Check.True(got[0].Equals(1 + 2 * e) && got[1].Equals(1 + 3 * e), got[0].ToString("R") + ", " + got[1].ToString("R"));
            Check.Equal(1, Hampel.CountOutliers(new[] { 1, 1 + 3 * e }, 1, 0.5));
        }

        // The frequency is bin·rate/fftLength rounded once, subnormal or not: graded against BigInteger rounding (ties to even).
        public void SpectralPeak_TinyFrequencies_AreRoundedOnce()
        {
            var rng = new Random(3783);
            int subnormal = 0;
            for (int trial = 0; trial < 20000; trial++)
            {
                int n = 1 + rng.Next(rng.Next(2) == 0 ? 64 : 1 << 20);
                var magnitude = new double[3 + rng.Next(5)];
                for (int i = 0; i < magnitude.Length; i++) magnitude[i] = rng.NextDouble();
                double rate = rng.Next(3) == 0 ? rng.Next(1, int.MaxValue) * (double)rng.Next(1, 1 << 22) * double.Epsilon
                    : (1 + rng.NextDouble()) * Math.Pow(2, -1074 + rng.Next(160));
                var peak = PeakInterpolation.SpectralPeak(magnitude, rate, n);
                double want = Rounded(peak.Bin, rate, n);
                if (want < 2.2250738585072014E-308) subnormal++;
                Check.True(peak.Frequency.Equals(want), "trial " + trial + ": bin " + peak.Bin.ToString("R") + ", rate " + rate.ToString("R") + ", n " + n
                    + ": " + peak.Frequency.ToString("R") + " for " + want.ToString("R"));
            }
            Check.True(subnormal > 5000, "only " + subnormal + " subnormal frequencies");
        }

        // x·y/n to the nearest double, ties to even (x, y ≥ 0 finite, the result under 2^971): the quotient on the coarsest
        // grid 2^f (f ≥ −1074) that gives it 53 bits, rounded there.
        private static double Rounded(double x, double y, long n)
        {
            var (mx, ex) = Split(x);
            var (my, ey) = Split(y);
            BigInteger product = new BigInteger(mx) * my;
            int e = ex + ey;
            for (int f = 971; f >= -1074; f--)
            {
                BigInteger a = product, b = n;
                if (e - f >= 0) a <<= e - f; else b <<= f - e;
                BigInteger k = BigInteger.DivRem(a, b, out BigInteger r);
                if (k < (BigInteger.One << 52) && f > -1074) continue;
                int c = (2 * r).CompareTo(b);
                if (c > 0 || (c == 0 && !k.IsEven)) k++;
                return (double)k * Math.Pow(2, f);                              // exact: k ≤ 2^53, a representable result
            }
            throw new InvalidOperationException("unreachable");
        }

        private static (long Mantissa, int Exponent) Split(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int exp = (int)((bits >> 52) & 0x7FF);
            long man = bits & 0xFFFFFFFFFFFFFL;
            if (exp == 0) exp = 1; else man |= 1L << 52;
            return (man, exp - 1075);
        }

        // ---------- Hilbert: subnormal samples ----------

        // Every record was scaled to at most 1, so a subnormal tail beside a peak of 1.1 was halved, sample by sample, and a
        // subnormal record went 2^600 up by multiplying: microcode assists. A tail took 1.5 times as long as the tail 2^80 up,
        // a whole subnormal record 1.9 times, and its envelope (subnormal magnitudes) 2.6 times.
        public void Hilbert_SubnormalSamples_AreNotSlow()
        {
            double sink = 0;
            foreach (int n in new[] { 4096, 4095 })
            {
                double[] tail = Tail(n, 0, -1074, 3784), up = Tail(n, 0, -994, 3784);
                var rng = new Random(3785);
                double[] all = new double[n], allUp = new double[n];
                for (int i = 0; i < n; i++) { all[i] = (rng.NextDouble() - 0.5) * 8e15 * double.Epsilon; allUp[i] = all[i] * Math.Pow(2, 80); }
                CheckFast(() => sink += Hilbert.Analytic(tail)[7].Imaginary, () => sink += Hilbert.Analytic(up)[7].Imaginary, 1.3, 0.05, "n " + n + ", Analytic of a tail");
                CheckFast(() => sink += Hilbert.Envelope(tail)[7], () => sink += Hilbert.Envelope(up)[7], 1.3, 0.05, "n " + n + ", Envelope of a tail");
                CheckFast(() => sink += Hilbert.Analytic(all)[7].Imaginary, () => sink += Hilbert.Analytic(allUp)[7].Imaginary, 1.3, 0.05, "n " + n + ", Analytic of a subnormal record");
                CheckFast(() => sink += Hilbert.Envelope(all)[7], () => sink += Hilbert.Envelope(allUp)[7], 1.4, 0.05, "n " + n + ", Envelope of a subnormal record");
            }
            GC.KeepAlive(sink);
        }

        // A record under 2^-500 goes 2^600 up, from the bits, so its analytic signal is that of the record 2^600 up (not
        // scaled) scaled back, rounded once; the real part is the record itself.
        public void Analytic_TinyRecords_MatchTheRecordScaledUp()
        {
            var rng = new Random(3786);
            double up = Math.Pow(2, 600), down = Math.Pow(2, -600);
            for (int trial = 0; trial < 600; trial++)
            {
                int n = 1 + rng.Next(rng.Next(2) == 0 ? 40 : 300);
                int head = -1074 + rng.Next(570);
                var x = new double[n];
                for (int i = 0; i < n; i++) x[i] = Tiny(rng, head);
                var scaled = new double[n];
                for (int i = 0; i < n; i++) scaled[i] = x[i] * up;
                Complex[] got = Hilbert.Analytic(x), want = Hilbert.Analytic(scaled);
                for (int i = 0; i < n; i++)
                {
                    double im = want[i].Imaginary * down;
                    Check.True(got[i].Real.Equals(x[i]) && got[i].Imaginary.Equals(im),
                        "trial " + trial + " (n " + n + ", head 2^" + head + "), sample " + i + ": " + got[i] + " for (" + x[i] + ", " + im + ")");
                }
            }
        }

        // A peak of 1 to 2^400 is not scaled: until round 378 a peak over 1 went down by 2^e, so beside 1.5 every subnormal
        // sample was halved (to 0 for one unit, its last bit lost otherwise). A head that cancels in the even bins (P at j,
        // −P at j + n/2) leaves them to the tail, so the tail shows in the imaginary parts: graded against the record 2^500
        // up (not scaled) scaled back, within a sixteenth and 4·n units of 2^-1074 (those bins round on the subnormal grid
        // before the inverse, about one unit each: far under the transform's own error beside the peak, not a miss).
        public void Analytic_SubnormalTailBesideAPeak_IsKept()
        {
            var rng = new Random(3789);
            double up = Math.Pow(2, 500), down = Math.Pow(2, -500);
            int tiny = 0;
            for (int trial = 0; trial < 1500; trial++)
            {
                int n = 2 * (1 + rng.Next(rng.Next(2) == 0 ? 4 : 64));
                var x = new double[n];
                for (int i = 0; i < n; i++) x[i] = Tiny(rng, -1074 + rng.Next(40));
                int j = rng.Next(n / 2);
                x[j] = (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(400));
                x[j + n / 2] = -x[j];
                var scaled = new double[n];
                for (int i = 0; i < n; i++) scaled[i] = x[i] * up;
                Complex[] got = Hilbert.Analytic(x), want = Hilbert.Analytic(scaled);
                for (int i = 0; i < n; i++)
                {
                    double im = want[i].Imaginary * down;
                    double slack = Math.Abs(im) / 16 + 4 * n * double.Epsilon;
                    if (Math.Abs(im) > 2 * slack && Math.Abs(im) < 2.2250738585072014E-308) tiny++;
                    Check.True(got[i].Real.Equals(x[i]) && Math.Abs(got[i].Imaginary - im) <= slack,
                        "trial " + trial + " (n " + n + ", peak " + x[j] + "), sample " + i + ": " + got[i] + " for (" + x[i] + ", " + im + ")");
                }
            }
            Check.True(tiny > 800, "only " + tiny + " subnormal imaginary parts");
        }

        // A peak from 2^960 is scaled down and back by 2^e: the analytic signal is that of the record 2^128 down (not scaled,
        // its parts kept exactly) scaled back, or ∞ alike.
        public void Analytic_HugeRecords_MatchTheRecordScaledDown()
        {
            var rng = new Random(3787);
            double down = Math.Pow(2, -128), up = Math.Pow(2, 64);
            for (int trial = 0; trial < 600; trial++)
            {
                int n = 1 + rng.Next(rng.Next(2) == 0 ? 40 : 300);
                int head = 960 + rng.Next(63);
                var x = new double[n];
                for (int i = 0; i < n; i++)
                {
                    double v = rng.Next(4) == 0 ? 0 : (1 + rng.NextDouble()) * Math.Pow(2, head - rng.Next(60));
                    x[i] = rng.Next(2) == 0 ? v : -v;
                }
                var scaled = new double[n];
                for (int i = 0; i < n; i++) scaled[i] = x[i] * down;
                Complex[] got = Hilbert.Analytic(x), want = Hilbert.Analytic(scaled);
                for (int i = 0; i < n; i++)
                {
                    double im = want[i].Imaginary * up * up;
                    Check.True(got[i].Real.Equals(x[i]) && got[i].Imaginary.Equals(im),
                        "trial " + trial + " (n " + n + ", head 2^" + head + "), sample " + i + ": " + got[i] + " for (" + x[i] + ", " + im + ")");
                }
            }
        }

        // Subnormal parts take the magnitude 2^600 up and round it once from the bits: the same bits as Complex.Magnitude.
        public void Envelope_SubnormalRecords_IsTheMagnitude()
        {
            var rng = new Random(3788);
            int tiny = 0;
            for (int trial = 0; trial < 3000; trial++)
            {
                int n = 1 + rng.Next(64);
                int head = -1074 + rng.Next(rng.Next(2) == 0 ? 60 : 130);
                var x = new double[n];
                for (int i = 0; i < n; i++) x[i] = Tiny(rng, head);
                Complex[] analytic = Hilbert.Analytic(x);
                double[] envelope = Hilbert.Envelope(x);
                for (int i = 0; i < n; i++)
                {
                    double re = Math.Abs(analytic[i].Real), im = Math.Abs(analytic[i].Imaginary);
                    if (re != 0 && re < 2.2250738585072014E-308 || im != 0 && im < 2.2250738585072014E-308) tiny++;
                    Check.True(envelope[i].Equals(analytic[i].Magnitude), "trial " + trial + ", sample " + i + ": " + envelope[i].ToString("R")
                        + " for " + analytic[i].Magnitude.ToString("R") + " of (" + analytic[i].Real.ToString("R") + ", " + analytic[i].Imaginary.ToString("R") + ")");
                }
            }
            Check.True(tiny > 20000, "only " + tiny + " subnormal parts");
        }

        // A part near 2^head, a few units of 2^-1074, any subnormal, or 0; sign either way.
        private static double Tiny(Random rng, int head)
        {
            int kind = rng.Next(4);
            double v = kind == 0 ? (0.25 + rng.NextDouble()) * Math.Pow(2, head)
                : kind == 1 ? rng.Next(64) * double.Epsilon
                : kind == 2 ? rng.Next(1, 1 << 30) * (double)(1 << rng.Next(23)) * double.Epsilon : 0;
            return rng.Next(2) == 0 ? v : -v;
        }
    }
}
