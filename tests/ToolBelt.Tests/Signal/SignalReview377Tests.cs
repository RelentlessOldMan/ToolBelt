using System;
using System.Diagnostics;
using System.Numerics;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 377 (Signal analysis, thirty-ninth pass). Each test failed before its fix, or guards a new
    // path against an independent reference. Timing tests time the slow and the plain input in turns, so a burst of load
    // slows both.
    public sealed class SignalReview377Tests
    {
        // The best of five runs of each, in turns, after at least ten of each and 500 ms to warm up: (slow, plain) in ms.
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

        // A normal head (an eighth, a sine near 0.6·2^head) and a tail m·2^e, m under 4e15 (so subnormal for e = −1074).
        private static double[] Tail(int n, int head, int e, int seed)
        {
            var rng = new Random(seed);
            var x = new double[n];
            for (int i = 0; i < n; i++)
                x[i] = i < n / 8 ? (0.5 * Math.Sin(i * 0.1) + 0.6) * Math.Pow(2, head) : (rng.NextDouble() - 0.5) * 8e15 * Math.Pow(2, e);
            return x;
        }

        // ---------- Fft: a subnormal tail beside a normal peak ----------

        // Products of the subnormal samples in the butterflies (and Bluestein's chirp products) were microcode assists: a tail
        // beside a peak near 1 took 3.7 times as long as the tail 2^80 up at 4096 points, 3 times at 3000. A peak of 2^273
        // (just past the first fix's 2^272) took 2.2 times as long as one of 2^271 (the robustness reviewer), and one of 2^460
        // 2.5 times (capped at 2^511, it went up too little).
        public void Forward_SubnormalTail_IsNotSlow()
        {
            double sink = 0;
            foreach (int n in new[] { 4096, 3000 })
                foreach (int head in new[] { 0, -400, 200, 273, 460, 500 })
                {
                    double[] tail = Tail(n, head, -1074, 3771), up = Tail(n, head, -994, 3771);
                    CheckFast(() => sink += Fft.Forward(tail)[7].Real, () => sink += Fft.Forward(up)[7].Real, 2, 0.1,
                        "n " + n + ", head 2^" + head);
                }
            GC.KeepAlive(sink);
        }

        // A complex record whose tiny parts are all imaginary is scaled up too.
        public void Forward_ImaginaryTail_IsNotSlow()
        {
            double[] tail = Tail(4096, 0, -1074, 3778), up = Tail(4096, 0, -994, 3778);
            Complex[] a = new Complex[4096], b = new Complex[4096];
            for (int i = 0; i < 4096; i++)
            {
                a[i] = i < 512 ? new Complex(tail[i], 0) : new Complex(0, tail[i]);
                b[i] = i < 512 ? new Complex(up[i], 0) : new Complex(0, up[i]);
            }
            double sink = 0;
            CheckFast(() => sink += Fft.Forward(a)[7].Real, () => sink += Fft.Forward(b)[7].Real, 2, 0.1, "imaginary tail");
            GC.KeepAlive(sink);
        }

        // Through the transform: GccPhat 3.5 times, CrossCorrelationLag 2.4, InstantaneousPhase 2.7 and Envelope 3.3 times
        // as long as the tail 2^80 up.
        public void FftUsers_SubnormalTail_AreNotSlow()
        {
            double[] a = Tail(4096, 0, -1074, 3773), au = Tail(4096, 0, -994, 3773), b = Tail(4096, 0, -1074, 3774), bu = Tail(4096, 0, -994, 3774);
            double sink = 0;
            CheckFast(() => sink += TimeDelayEstimate.GccPhat(a, b), () => sink += TimeDelayEstimate.GccPhat(au, bu), 2, 0.2, "GccPhat");
            CheckFast(() => sink += TimeDelayEstimate.CrossCorrelationLag(a, b), () => sink += TimeDelayEstimate.CrossCorrelationLag(au, bu), 2, 0.2, "CrossCorrelationLag");
            CheckFast(() => sink += Hilbert.InstantaneousPhase(a)[7], () => sink += Hilbert.InstantaneousPhase(au)[7], 2, 0.1, "InstantaneousPhase");
            CheckFast(() => sink += Hilbert.Envelope(a)[7], () => sink += Hilbert.Envelope(au)[7], 2, 0.1, "Envelope");
            GC.KeepAlive(sink);
        }

        // The scaling is exact, so the transform of a record with tiny parts is the transform of the record 2^174 up (which
        // has none under 2^-900, so is taken as it is) scaled back, each part rounded once; from a peak of 2^301, 2^114 up
        // (none under 2^-960). Complex records, peaks from 2^-700 to 2^397 (2^-174 for Bluestein, whose plain path works at a
        // peak of 1), parts from subnormal to 2^-960, signs mixed.
        public void Forward_TinyParts_MatchTheRecordScaledUp()
        {
            var rng = new Random(3775);
            for (int trial = 0; trial < 1500; trial++)
            {
                bool pow2 = rng.Next(2) == 0;
                int n = pow2 ? 1 << rng.Next(1, 9) : 3 + rng.Next(200);
                if (!pow2 && (n & (n - 1)) == 0) n++;
                int head = -700 + rng.Next(pow2 ? 1098 : 527);
                double up = Math.Pow(2, head > 300 ? 114 : 174), down = 1 / up;
                var x = new Complex[n];
                for (int i = 0; i < n; i++)
                    x[i] = new Complex(Part(rng, head), Part(rng, head));
                x[rng.Next(n)] = new Complex(Math.Pow(2, head), Part(rng, head));
                var scaled = new Complex[n];
                for (int i = 0; i < n; i++) scaled[i] = new Complex(x[i].Real * up, x[i].Imaginary * up);
                Complex[] got = Fft.Forward(x), want = Fft.Forward(scaled);
                for (int k = 0; k < n; k++)
                {
                    double re = want[k].Real * down, im = want[k].Imaginary * down;
                    Check.True(IsFinite(got[k]), "trial " + trial + ", bin " + k + ": " + got[k]);   // a reference may overflow alike
                    Check.True(got[k].Real.Equals(re) && got[k].Imaginary.Equals(im),
                        "trial " + trial + " (n " + n + ", head 2^" + head + "), bin " + k + ": " + got[k] + " for (" + re + ", " + im + ")");
                }
            }
        }

        // A record that is all tiny (peak 2^-1074 to 2^-500) goes up by as much as 2^1474: the transform is still the one
        // of the record 2^1000 up (parts from 2^-74, taken as it is) scaled back once, at both kinds of length.
        public void Forward_AllTiny_MatchTheRecordScaledUp()
        {
            var rng = new Random(3777);
            double up = Math.Pow(2, 1000), down = Math.Pow(2, -1000);
            for (int trial = 0; trial < 1000; trial++)
            {
                bool pow2 = rng.Next(2) == 0;
                int n = pow2 ? 1 << rng.Next(1, 9) : 3 + rng.Next(200);
                if (!pow2 && (n & (n - 1)) == 0) n++;
                int head = -1074 + rng.Next(575);
                var x = new Complex[n];
                for (int i = 0; i < n; i++)
                    x[i] = new Complex(Tiny(rng, head), Tiny(rng, head));
                x[rng.Next(n)] = new Complex(Math.Pow(2, head), Tiny(rng, head));
                var scaled = new Complex[n];
                for (int i = 0; i < n; i++) scaled[i] = new Complex(x[i].Real * up, x[i].Imaginary * up);
                Complex[] got = Fft.Forward(x), want = Fft.Forward(scaled);
                for (int k = 0; k < n; k++)
                {
                    double re = want[k].Real * down, im = want[k].Imaginary * down;
                    Check.True(IsFinite(got[k]), "trial " + trial + ", bin " + k + ": " + got[k]);   // a reference may overflow alike
                    Check.True(got[k].Real.Equals(re) && got[k].Imaginary.Equals(im),
                        "trial " + trial + " (n " + n + ", head 2^" + head + "), bin " + k + ": " + got[k] + " for (" + re + ", " + im + ")");
                }
            }
        }

        // A part up to 2^head, down to 2^-1074, or 0, sign either way.
        private static double Tiny(Random rng, int head)
        {
            int kind = rng.Next(3);
            double v = kind == 0 ? (0.25 + rng.NextDouble()) * Math.Pow(2, head)
                : kind == 1 ? Math.Max(double.Epsilon, Math.Floor(rng.NextDouble() * Math.Pow(2, head + 1074)) * double.Epsilon) : 0;
            return rng.Next(2) == 0 ? v : -v;
        }

        // The envelope takes the larger part directly when the other is under 2^-60 of it: still |z| exactly as Complex
        // gives it, over records whose samples span 2^-1074 to 2^60 (so ratios cross 2^-60 and parts cross 2^-962).
        public void Envelope_IsTheMagnitude()
        {
            var rng = new Random(3776);
            int shortcut = 0;
            for (int trial = 0; trial < 400; trial++)
            {
                int n = 2 + rng.Next(64);
                var x = new double[n];
                for (int i = 0; i < n; i++)
                    x[i] = (rng.Next(2) == 0 ? 1 : -1) * (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(3) == 0 ? -1074 + rng.Next(1134) : rng.Next(121) - 60);
                Complex[] analytic = Hilbert.Analytic(x);
                double[] envelope = Hilbert.Envelope(x);
                for (int i = 0; i < n; i++)
                {
                    double re = Math.Abs(analytic[i].Real), im = Math.Abs(analytic[i].Imaginary);
                    if (Math.Min(re, im) < Math.Max(re, im) * Math.Pow(2, -60)) shortcut++;
                    Check.True(envelope[i].Equals(analytic[i].Magnitude), "trial " + trial + ", sample " + i + ": " + envelope[i] + " for " + analytic[i].Magnitude);
                }
            }
            Check.True(shortcut > 100, "only " + shortcut + " samples took the shortcut");
        }

        // Peaks from 2^398 to 2^899: the transform is that of the record
        // 2^60 down scaled back, its tail parts multiples of 2^-1014 under 2^-962 so the record goes down exactly.
        public void Forward_HighPeaks_MatchTheRecordScaledDown()
        {
            var rng = new Random(3779);
            double down = Math.Pow(2, -60), up = Math.Pow(2, 60), unit = Math.Pow(2, -1014);
            for (int trial = 0; trial < 500; trial++)
            {
                int n = 1 << rng.Next(1, 9), head = 398 + rng.Next(502);
                var x = new Complex[n];
                for (int i = 0; i < n; i++)
                    x[i] = rng.Next(3) == 0
                        ? new Complex((rng.NextDouble() - 0.5) * Math.Pow(2, head), (rng.NextDouble() - 0.5) * Math.Pow(2, head))
                        : new Complex((rng.Next(2) == 0 ? -1 : 1) * Math.Floor(rng.NextDouble() * (1L << 52)) * unit, rng.Next(2) == 0 ? 0 : 3 * unit);
                x[rng.Next(n)] = new Complex(Math.Pow(2, head), 0);
                var scaled = new Complex[n];
                for (int i = 0; i < n; i++) scaled[i] = new Complex(x[i].Real * down, x[i].Imaginary * down);
                Complex[] got = Fft.Forward(x), want = Fft.Forward(scaled);
                for (int k = 0; k < n; k++)
                {
                    double re = want[k].Real * up, im = want[k].Imaginary * up;
                    Check.True(IsFinite(got[k]), "trial " + trial + ", bin " + k + ": " + got[k]);   // a reference may overflow alike
                    Check.True(Near(got[k].Real, want[k].Real) && Near(got[k].Imaginary, want[k].Imaginary),
                        "trial " + trial + " (n " + n + ", head 2^" + head + "), bin " + k + ": " + got[k] + " for (" + re + ", " + im + ")");
                }
            }
        }

        // The part equals the reference's 2^60 up; a subnormal reference part was rounded a second time, to the grid 2^-1074,
        // so it may be off by up to that grid's unit (2^-1014 up).
        private static bool Near(double got, double reference)
        {
            double want = reference * Math.Pow(2, 60);
            return Math.Abs(reference) >= 2.2250738585072014E-308 || reference == 0 && got == 0 ? got.Equals(want)
                : Math.Abs(got - want) <= Math.Pow(2, -1014);
        }

        // A peak from 2^512 took the record 2^-512 down, so a tail under 2^-510 went to the subnormal grid or to 0: two parts
        // of 2^600 beside one of 2^-530 gave bin 1 1.7 million ulps off, beside 2^-600 gave 0 (the correctness reviewer).
        // Bluestein's frame put the peak at 1, so a tail 2^1100 below it went too. Graded against the record 2^(400 − head)
        // down, peak 2^400 and tail parts from 2^-952 (its grid), which is taken as it is.
        public void Forward_HugePeaks_KeepTheTail()
        {
            var rng = new Random(3780);
            for (int trial = 0; trial < 600; trial++)
            {
                bool pow2 = rng.Next(2) == 0;
                int n = pow2 ? 1 << rng.Next(1, 9) : 3 + rng.Next(200);
                if (!pow2 && (n & (n - 1)) == 0) n++;
                int head = 512 + rng.Next(500), shift = 400 - head;
                double unit = Math.Pow(2, head - 1352);
                var x = new Complex[n];
                for (int i = 0; i < n; i++)
                    x[i] = rng.Next(4) == 0
                        ? new Complex((rng.NextDouble() - 0.5) * Math.Pow(2, head), (rng.NextDouble() - 0.5) * Math.Pow(2, head))
                        : new Complex((rng.Next(2) == 0 ? -1 : 1) * Math.Floor(rng.NextDouble() * (1L << 52)) * unit, rng.Next(2) == 0 ? 0 : -5 * unit);
                x[rng.Next(n)] = new Complex(Math.Pow(2, head), 0);
                var scaled = new Complex[n];
                for (int i = 0; i < n; i++) scaled[i] = new Complex(x[i].Real * Math.Pow(2, shift), x[i].Imaginary * Math.Pow(2, shift));
                Complex[] got = Fft.Forward(x), want = Fft.Forward(scaled);
                for (int k = 0; k < n; k++)
                {
                    double re = want[k].Real * Math.Pow(2, -shift), im = want[k].Imaginary * Math.Pow(2, -shift);
                    Check.True(IsFinite(got[k]), "trial " + trial + ", bin " + k + ": " + got[k]);   // a reference may overflow alike
                    Check.True(got[k].Real.Equals(re) && got[k].Imaginary.Equals(im),
                        "trial " + trial + " (n " + n + ", head 2^" + head + "), bin " + k + ": " + got[k] + " for (" + re + ", " + im + ")");
                }
            }
        }

        // A normal tail far below a huge peak went subnormal in the scaled record: 6.9 times as long at 4096 points (peak 2^600,
        // tail near 2^-540), and Bluestein 3.1 times at 3000 (peak 2^200, tail near 2^-830), against the tail 2^140 up.
        public void Forward_NormalTailFarBelowThePeak_IsNotSlow()
        {
            double sink = 0;
            foreach (var (n, head, e) in new[] { (4096, 600, -592), (4096, 1000, -200), (3000, 200, -882), (3000, 600, -500) })
            {
                double[] tail = Tail(n, head, e, 3790), up = Tail(n, head, e + 140, 3790);
                CheckFast(() => sink += Fft.Forward(tail)[7].Real, () => sink += Fft.Forward(up)[7].Real, 2, 0.1,
                    "n " + n + ", head 2^" + head + ", tail 2^" + (e + 52));
            }
            GC.KeepAlive(sink);
        }

        // Bluestein's target of 2^400 leaves the spectra and their products room: a long record of ones (its DC bin n times
        // the peak, coherent through the convolution) with a subnormal tail stays finite, its DC bin the sum of the ones.
        public void Forward_LongBluesteinTail_StaysFinite()
        {
            foreach (int n in new[] { 3001, 12289 })
            {
                var x = new double[n];
                for (int i = 0; i < n; i++) x[i] = i % 2 == 0 ? 1 : 3 * double.Epsilon;
                var got = Fft.Forward(x);
                for (int k = 0; k < n; k++) Check.True(IsFinite(got[k]), "n " + n + ", bin " + k + ": " + got[k]);
                Check.True(Math.Abs(got[0].Real - (n + 1) / 2) < 1e-9 * n && Math.Abs(got[0].Imaginary) < 1e-9 * n, "n " + n + ", bin 0: " + got[0]);
            }
        }

        private static bool IsFinite(Complex z)
            => !double.IsNaN(z.Real) && !double.IsInfinity(z.Real) && !double.IsNaN(z.Imaginary) && !double.IsInfinity(z.Imaginary);

        // A part near 2^head, or under 2^-960 (subnormal or not), or 0, sign either way.
        private static double Part(Random rng, int head)
        {
            int kind = rng.Next(4);
            double v = kind == 0 ? (0.25 + rng.NextDouble()) * Math.Pow(2, head)
                : kind == 1 ? rng.Next(1, int.MaxValue) * (double)rng.Next(1, 1 << 21) * double.Epsilon
                : kind == 2 ? (1 + rng.NextDouble()) * Math.Pow(2, -1022 + rng.Next(62)) : 0;
            return rng.Next(2) == 0 ? v : -v;
        }
    }
}
