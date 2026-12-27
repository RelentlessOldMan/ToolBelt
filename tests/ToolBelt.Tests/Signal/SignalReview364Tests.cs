using System;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 364 (Signal analysis, twenty-sixth pass). Each test failed before its fix. The timing
    // tests time the slow and the plain input in turns, so a burst of load slows both.
    public sealed class SignalReview364Tests
    {
        // The best of three runs of each, in turns, after two of each to warm up: (slow, plain) in ms.
        private static (double, double) TimePair(Action slow, Action plain)
        {
            for (int i = 0; i < 2; i++) { slow(); plain(); }
            double a = double.MaxValue, b = double.MaxValue;
            for (int i = 0; i < 3; i++)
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

        private static void CheckSame(double want, double got, string what)
        {
            if (BitConverter.DoubleToInt64Bits(want) != BitConverter.DoubleToInt64Bits(got))
                throw new CheckFailedException(what + ": " + got.ToString("R") + " for " + want.ToString("R"));
        }

        private static void CheckNegativeZero(double x, string what) =>
            Check.True(BitConverter.DoubleToInt64Bits(x) == long.MinValue, what + ": " + x.ToString("R") + (x == 0 ? " (+0)" : ""));

        // ---------- ZeroCrossing.Find: rounded once ----------

        // i + a/(a − b) rounded a − b, the quotient and the sum: about a quarter of the crossings at i = 0 were an ulp off,
        // and one in seven where a − b overflowed.
        public void Find_Crossings_RoundOnce()
        {
            // 1 + 1/(2 − 2^-51) = 1.5 + 2^-53 + 2^-105: i + q tied at 1.5 + 2^-53 and went to even; the tail breaks it up
            var near = ZeroCrossing.Find(new[] { 1, 1, -(1 - Math.Pow(2, -51)) });
            Check.Equal(1, near.Count);
            CheckSame(1.5 + Math.Pow(2, -52), near[0], "a near-tie");
            var rng = new Random(364);
            for (int trial = 0; trial < 20000; trial++)
            {
                int i = trial % 3 == 0 ? 0 : rng.Next(0, 5000);
                double a = Sample(rng, trial), b = -Sample(rng, trial + 1);
                if (rng.Next(2) == 0) { double t = a; a = b; b = t; }
                var signal = new double[i + 2];
                for (int k = 0; k < i; k++) signal[k] = a;
                signal[i] = a;
                signal[i + 1] = b;
                var found = ZeroCrossing.Find(signal);
                Check.Equal(1, found.Count);
                // i + |a|/(|a| + |b|) = ((i + 1)|a| + i|b|)/(|a| + |b|)
                var (ma, ea) = Decompose(Math.Abs(a));
                var (mb, eb) = Decompose(Math.Abs(b));
                int e0 = Math.Min(ea, eb);
                BigInteger A = ma << (ea - e0), B = mb << (eb - e0);
                CheckSame(Divide((i + 1) * A + i * B, A + B, 0), found[0], "i " + i + ", [" + a.ToString("R") + ", " + b.ToString("R") + "]");
            }
        }

        // A positive sample over every range the code scales: ordinary, near the limits and subnormal.
        private static double Sample(Random rng, int trial)
        {
            switch (trial % 6)
            {
                case 0: return rng.NextDouble() + 1e-3;
                case 1: return (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(-1074, 1023));
                case 2: return double.MaxValue * (0.5 + rng.NextDouble() / 2);
                case 3: return double.Epsilon * rng.Next(1, 1 << 20);
                case 4: return rng.Next(1, 1000);
                default: return (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(-520, -480));
            }
        }

        // ---------- PulseMeasurements: rounded once ----------

        // Each fraction rounded, then their difference, the sum with j − i and the quotient by the rate: a pulse width was
        // an ulp off one time in twenty.
        public void PulseWidth_RoundsOnce()
        {
            var rng = new Random(3641);
            double[] scales = { 1, Math.Pow(2, 400), Math.Pow(2, -400), Math.Pow(2, -1010), Math.Pow(2, 1000) };
            double[] rates = { 1, 3, 48000, 0.1, 1e300, 1e-300 };
            int checkedCount = 0;
            for (int trial = 0; trial < 4000; trial++)
            {
                double lo = rng.Next(-4, 2) + rng.NextDouble() * 0.01, hi = lo + 1 + rng.Next(0, 4) + rng.NextDouble();
                double scale = scales[trial % scales.Length], rate = rates[trial % rates.Length];
                int pre = 3 + rng.Next(5), width = 3 + rng.Next(6), post = 3 + rng.Next(5);
                var x = new double[pre + width + post + 2];
                for (int k = 0; k < x.Length; k++) x[k] = lo * scale;
                for (int k = pre + 1; k <= pre + width; k++) x[k] = hi * scale;
                x[pre] = (lo + (hi - lo) * (0.25 + 0.5 * rng.NextDouble())) * scale;
                x[pre + width + 1] = (lo + (hi - lo) * (0.25 + 0.5 * rng.NextDouble())) * scale;
                var (low, high) = PulseMeasurements.StateLevels(x);
                if (low != x[0] || high != x[pre + 1]) continue;
                checkedCount++;
                // in units of the smallest exponent: L, H, the edge samples U1 and U2, and 2·mid = L + H
                int e0 = -1200;
                BigInteger L = Units(x[0], e0), H = Units(x[pre + 1], e0), U1 = Units(x[pre], e0), U2 = Units(x[pre + width + 1], e0), mid2 = L + H;
                BigInteger tn, td, fn, fd;
                if (2 * U1 > mid2) { tn = (pre - 1) * 2 * (U1 - L) + (mid2 - 2 * L); td = 2 * (U1 - L); }
                else if (2 * U1 == mid2) { tn = pre; td = 1; }
                else { tn = pre * 2 * (H - U1) + (mid2 - 2 * U1); td = 2 * (H - U1); }
                int k2 = pre + width;
                if (2 * U2 < mid2) { fn = k2 * 2 * (H - U2) + (2 * H - mid2); fd = 2 * (H - U2); }
                else if (2 * U2 == mid2) { fn = k2 + 1; fd = 1; }
                else { fn = (k2 + 1) * 2 * (U2 - L) + (2 * U2 - mid2); fd = 2 * (U2 - L); }
                var (mr, er) = Decompose(rate);
                double want = Divide(fn * td - tn * fd, fd * td * mr, -er);
                CheckSame(want, PulseMeasurements.PulseWidth(x, rate), "scale " + scale.ToString("R") + " rate " + rate.ToString("R") + " [" + string.Join(", ", Array.ConvertAll(x, v => v.ToString("R"))) + "]");
            }
            Check.True(checkedCount > 3000, "only " + checkedCount + " pulses checked");
        }

        // The rise time as the time between the 10% and 90% crossings of one straight edge, exactly.
        public void RiseTime_RoundsOnce()
        {
            var rng = new Random(3642);
            double[] rates = { 1, 7, 44100, 1e-300 };
            for (int trial = 0; trial < 2000; trial++)
            {
                // [0, 0, 0, u, v, 1, 1, 1], u and v clear of the levels' bins: the 10% crossing in segment 2, the 90% in 4
                double u = 0.15 + 0.7 * rng.NextDouble(), v = u + (0.85 - u) * rng.NextDouble();
                var x = new[] { 0, 0, 0, u, v, 1, 1, 1 };
                var (low, high) = PulseMeasurements.StateLevels(x);
                Check.True(low == 0 && high == 1, "levels " + low + ", " + high);
                double rate = rates[trial % rates.Length];
                int e0 = -1200;
                // the reference p (the double 0.1 or 0.9: the levels are 0 and 1) crossed in segment s: s + (p − y_s)/(y_s+1 − y_s)
                (BigInteger N, BigInteger D) At(double p)
                {
                    BigInteger c = Units(p, e0);
                    BigInteger[] y = { 0, 0, 0, Units(u, e0), Units(v, e0), Units(1, e0) };
                    for (int s = 2; s < 5; s++)
                        if (y[s] < c && y[s + 1] >= c) return (s * (y[s + 1] - y[s]) + (c - y[s]), y[s + 1] - y[s]);
                    throw new InvalidOperationException();
                }
                var (n1, d1) = At(0.1);
                var (n9, d9) = At(0.9);
                var (mr, er) = Decompose(rate);
                double want = Divide(n9 * d1 - n1 * d9, d1 * d9 * mr, -er);
                CheckSame(want, PulseMeasurements.RiseTime(x, rate), "[0, 0, 0, " + u.ToString("R") + ", " + v.ToString("R") + ", 1, 1, 1] at " + rate.ToString("R"));
            }
        }

        // ---------- SavitzkyGolay: silence ----------

        // Every output of digital silence (zeros, −0, or a constant 1e-300) was redone 2^600 up: two to four times as long
        // as random data.
        public void Smooth_Silence_IsFast()
        {
            var rng = new Random(3643);
            int n = 400000;
            var random = new double[n];
            for (int i = 0; i < n; i++) random[i] = rng.NextDouble() * 2 - 1;
            var zeros = new double[n];
            var negativeZeros = new double[n];
            var tiny = new double[n];
            for (int i = 0; i < n; i++) { negativeZeros[i] = -0.0; tiny[i] = 1e-300; }
            CheckFast(() => SavitzkyGolay.Smooth(zeros, 21, 3), () => SavitzkyGolay.Smooth(random, 21, 3), 1.5, 5, "zeros");
            CheckFast(() => SavitzkyGolay.Smooth(negativeZeros, 21, 3), () => SavitzkyGolay.Smooth(random, 21, 3), 1.5, 5, "−0");
            CheckFast(() => SavitzkyGolay.Smooth(tiny, 21, 3), () => SavitzkyGolay.Smooth(random, 21, 3), 1.5, 5, "1e-300");
            var smoothed = SavitzkyGolay.Smooth(negativeZeros, 21, 3);
            CheckNegativeZero(smoothed[0], "−0 at the edge");
            CheckNegativeZero(smoothed[n / 2], "−0 inside");
        }

        // ---------- Convolution: difference and high-pass kernels ----------

        // A smooth signal under a difference or high-pass kernel cancels at every element, so each went to the exact
        // pass: [1, −1] and a 31-tap high-pass over a sine took 17 to 29 and 25 to 43 times a plain direct convolution. The exact pass
        // is cheaper now (each element's sum settled in doubles with its errors kept, on arrays), the high-pass about 7 times;
        // what is left is the cost of rounding a cancelling element once.
        public void Convolve_DifferenceKernels_AreFast()
        {
            int n = 40000;
            var sine = new double[n];
            for (int i = 0; i < n; i++) sine[i] = Math.Sin(0.001 * i);
            var highPass = new double[31];
            for (int i = 0; i < 31; i++) highPass[i] = (i == 15 ? 1 : 0) - 1.0 / 31;
            var difference = new[] { 1.0, -1 };
            for (int attempt = 0; ; attempt++)
            {
                var (d, dp) = WarmPair(() => Convolution.Convolve(sine, difference), () => Plain(sine, difference));
                var (h, hp) = WarmPair(() => Convolution.Convolve(sine, highPass), () => Plain(sine, highPass));
                if (h < HighPassBound * hp && d < 30 * dp + 0.5) return;
                if (attempt == 2)
                    throw new CheckFailedException("[1, −1]: " + d + " ms against " + dp + "; high-pass: " + h + " ms against " + hp);
            }
        }

        // On .NET Framework 4.8 (no fused multiply-add: the products are split by hand) the high-pass takes 14 times the
        // direct convolution, against 30 to 40 before.
        private static readonly double HighPassBound = RuntimeInformation.FrameworkDescription.StartsWith(".NET Framework", StringComparison.Ordinal) ? 22 : 14;

        // As TimePair, warmed long enough for the tiered JIT to settle on both (its first optimized code ran a loop several
        // times slower).
        private static (double, double) WarmPair(Action slow, Action plain)
        {
            for (int i = 0; i < 40; i++) { slow(); plain(); }
            double a = double.MaxValue, b = double.MaxValue;
            for (int i = 0; i < 7; i++)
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

        // The direct convolution, no rescue.
        private static double[] Plain(double[] a, double[] b)
        {
            var r = new double[a.Length + b.Length - 1];
            for (int i = 0; i < a.Length; i++)
                for (int j = 0; j < b.Length; j++) r[i + j] += a[i] * b[j];
            return r;
        }

        // ---------- Convolution: the cancellation check near the top of the range ----------

        // 1024·|r| overflowed from 2^1014, and ∞ > ∞ is false, so a cancelling element there kept its plain sum: 2^1014 for
        // 2^1014 + 2^962. Elements that cancel (their terms' magnitudes over 1024 times the sum) are rounded once.
        public void Convolve_CancellationNearMaxValue_IsExact()
        {
            double big = Math.Pow(2, 1023), target = Math.Pow(2, 1014) + Math.Pow(2, 962);
            var a = new[] { big, target, -big, big, -big, big, -big };
            var ones = new double[] { 1, 1, 1, 1, 1, 1, 1 };
            CheckSame(target, Convolution.Convolve(a, ones)[6], "the full overlap");
            var rng = new Random(3644);
            int cancelling = 0;
            for (int trial = 0; trial < 3000; trial++)
            {
                int la = rng.Next(2, 12), lb = rng.Next(2, 9);
                var x = new double[la];
                var y = new double[lb];
                // ±B alternating against near-ones: whole windows cancel but for one perturbed sample and the near-ones' tails
                double peak = Math.Pow(2, 1023 - rng.Next(0, 12)) * (1 + rng.Next(0, 4) / 4.0);
                for (int i = 0; i < la; i++) x[i] = i % 2 == 0 ? peak : -peak;
                for (int i = 0; i < lb; i++) y[i] = rng.Next(3) == 0 ? 1 + Math.Pow(2, -rng.Next(40, 53)) : 1;
                int at = rng.Next(la);
                x[at] = rng.Next(2) == 0 ? (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(960, 1016)) : x[at] + (rng.Next(2) == 0 ? 1 : -1) * (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(960, 1016));
                var got = Convolution.Convolve(x, y);
                for (int k = 0; k < got.Length; k++)
                {
                    BigInteger sum = BigInteger.Zero, magnitude = BigInteger.Zero;
                    int e0 = -2200;
                    for (int i = Math.Max(0, k - lb + 1); i <= Math.Min(k, la - 1); i++)
                    {
                        var (mx, ex) = Decompose(x[i]);
                        var (my, ey) = Decompose(y[k - i]);
                        BigInteger p = (mx * my) << (ex + ey - e0);
                        sum += p;
                        magnitude += BigInteger.Abs(p);
                    }
                    if (sum.IsZero || magnitude <= 1100 * BigInteger.Abs(sum)) continue;
                    cancelling++;
                    double want = Divide(sum, BigInteger.One, e0);
                    if (double.IsInfinity(want)) continue;
                    CheckSame(want, got[k], "element " + k + " of [" + string.Join(", ", Array.ConvertAll(x, v => v.ToString("R"))) + "] ∗ [" + string.Join(", ", Array.ConvertAll(y, v => v.ToString("R"))) + "]");
                }
            }
            Check.True(cancelling > 300, "only " + cancelling + " cancelling elements");
        }

        // ---------- Window.CoherentGain and Resample.Decimate: −0 from a subnormal error ----------

        // The bound size·count·2^-51 underflowed to 0 for an error of ε, so a sum whose −ε was kept only in the errors
        // passed as exactly 0, signed +.
        public void Mean_SubnormalError_KeepsSign()
        {
            var x = new[] { -double.Epsilon, -1e20, 1, -1, 1e20 };
            CheckNegativeZero(Window.CoherentGain(x), "CoherentGain");
            CheckNegativeZero(Resample.Decimate(x, 5)[0], "Decimate");
            x = new[] { double.Epsilon, -1e20, 1, -1, 1e20 };
            Check.True(BitConverter.DoubleToInt64Bits(Window.CoherentGain(x)) == 0, "+ε/5 is +0");
            Check.True(BitConverter.DoubleToInt64Bits(Resample.Decimate(x, 5)[0]) == 0, "+ε/5 is +0 (Decimate)");
            x = new[] { -3 * double.Epsilon, -1e20, 1, -1, 1e20 };
            CheckSame(-double.Epsilon, Window.CoherentGain(x), "−3ε/5");
            CheckSame(-double.Epsilon, Resample.Decimate(x, 5)[0], "−3ε/5 (Decimate)");
        }

        // ---------- Hilbert.InstantaneousFrequency: rounded once ----------

        // 2π, the rate over 2π and the product each rounded: 26 of 63 frequencies were an ulp off. Below a rate of 2^-900
        // each frequency was rounded to 53 bits and then onto the subnormal grid.
        public void InstantaneousFrequency_RoundsOnce()
        {
            var rng = new Random(3645);
            BigInteger twoPi = TwoPiScaled(1300);
            double[] rates = { 1, 2 * Math.PI, 48000, 3 * double.Epsilon, 1e-310, Math.Pow(2, -950) * 3, 1e-300, 1e300, double.MaxValue, 0.7 };
            int subnormal = 0;
            for (int trial = 0; trial < 120; trial++)
            {
                int n = rng.Next(2, 40);
                var x = new double[n];
                for (int i = 0; i < n; i++) x[i] = trial % 4 == 0 ? Math.Cos(0.3 * i + rng.NextDouble()) : rng.NextDouble() * 2 - 1;
                double rate = rates[trial % rates.Length];
                var phase = PhaseUnwrap.Unwrap(Hilbert.InstantaneousPhase(x));
                var got = Hilbert.InstantaneousFrequency(x, rate);
                Check.Equal(n - 1, got.Length);
                for (int i = 0; i < got.Length; i++)
                {
                    var (ma, ea) = Decompose(phase[i]);
                    var (mb, eb) = Decompose(phase[i + 1]);
                    var (mr, er) = Decompose(rate);
                    int e0 = Math.Min(ea, eb);
                    BigInteger d = (mb << (eb - e0)) - (ma << (ea - e0));
                    double want = d.IsZero ? (phase[i + 1] - phase[i]) * rate : Divide(d * mr << 1300, twoPi, e0 + er);
                    if (want != 0 && Math.Abs(want) < 2.2250738585072014e-308) subnormal++;
                    CheckSame(want, got[i], "rate " + rate.ToString("R") + " step " + i + " of [" + string.Join(", ", Array.ConvertAll(x, v => v.ToString("R"))) + "]");
                }
            }
            Check.True(subnormal > 100, "only " + subnormal + " subnormal frequencies");
        }

        // ---------- TimeDelayEstimate.CrossCorrelationPeak: the value rounded once ----------

        // A plain sum within 1e-12 of the correlation stood: the value was an ulp or two off for one peak in twenty.
        public void CrossCorrelationPeak_ValueRoundsOnce()
        {
            // lag 0 is 1 + 2^-53 + 2^-120, every other lag far below: summed in order the tie went to even, 1, and the 2^-120
            // that breaks it was lost
            var (nearLag, nearValue) = TimeDelayEstimate.CrossCorrelationPeak(new[] { 1, Math.Pow(2, -52), Math.Pow(2, -119) }, new[] { 1, 0.5, 0.5 });
            Check.Equal(0, nearLag);
            CheckSame(1 + Math.Pow(2, -52), nearValue, "a near-tie");
            var rng = new Random(3646);
            double[] scales = { 1, Math.Pow(2, 400), Math.Pow(2, -400), Math.Pow(2, 600), Math.Pow(2, -600), Math.Pow(2, -1000), Math.Pow(2, 1000), Math.Pow(2, -1060) };
            for (int trial = 0; trial < 3000; trial++)
            {
                int la = 1 + rng.Next(8), lb = 1 + rng.Next(8), kind = trial % 3;
                var a = new double[la];
                var b = new double[lb];
                double Next() => kind == 0 ? rng.Next(-3, 4)
                               : kind == 1 ? (rng.Next(2) == 0 ? 1 : -1) * (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(-3, 4))
                               : rng.Next(-3, 4) + (rng.Next(4) == 0 ? Math.Pow(2, -rng.Next(40, 60)) * rng.Next(-2, 3) : 0);
                for (int i = 0; i < la; i++) a[i] = Next();
                for (int i = 0; i < lb; i++) b[i] = Next();
                double sa = scales[rng.Next(scales.Length)], sb = scales[rng.Next(scales.Length)];
                for (int i = 0; i < la; i++) a[i] *= sa;
                for (int i = 0; i < lb; i++) b[i] *= sb;
                if (Array.TrueForAll(a, v => v == 0) || Array.TrueForAll(b, v => v == 0)) continue;
                var (lag, value) = TimeDelayEstimate.CrossCorrelationPeak(a, b);
                int e0 = -2300;
                BigInteger best = BigInteger.Zero;
                int bestLag = 0;
                bool first = true;
                for (int k = -(la - 1); k <= lb - 1; k++)
                {
                    BigInteger s = BigInteger.Zero;
                    for (int l = 0; l < la; l++)
                    {
                        int j = l + k;
                        if (j < 0 || j >= lb) continue;
                        var (m1, e1) = Decompose(a[l]);
                        var (m2, e2) = Decompose(b[j]);
                        s += (m1 * m2) << (e1 + e2 - e0);
                    }
                    if (first || s > best || (s == best && (Math.Abs(k) < Math.Abs(bestLag) || (Math.Abs(k) == Math.Abs(bestLag) && k < bestLag))))
                    { best = s; bestLag = k; first = false; }
                }
                string what = "[" + string.Join(", ", Array.ConvertAll(a, v => v.ToString("R"))) + "] against [" + string.Join(", ", Array.ConvertAll(b, v => v.ToString("R"))) + "]";
                Check.True(lag == bestLag, what + ": lag " + lag + " for " + bestLag);
                double want = Divide(best, BigInteger.One, e0);
                if (want == 0 && value == 0) continue;
                CheckSame(want, value, what);
            }
        }

        // ---------- Exact helpers ----------

        private static (BigInteger Mantissa, int Exponent) Decompose(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int exp = (int)((bits >> 52) & 0x7FF);
            long man = bits & 0xFFFFFFFFFFFFFL;
            if (exp == 0) exp = 1; else man |= 1L << 52;
            return (bits < 0 ? -man : man, exp - 1075);
        }

        // x in units of 2^e0 (x a multiple of it).
        private static BigInteger Units(double x, int e0)
        {
            var (m, e) = Decompose(x);
            return m << (e - e0);
        }

        private static int BitLength(BigInteger m)
        {
            m = BigInteger.Abs(m);
            int n = 0;
            for (; !m.IsZero; m >>= 1) n++;
            return n;
        }

        // num/den·2^e (den > 0) rounded once to the nearest double, half to even, ∞ past the range.
        private static double Divide(BigInteger num, BigInteger den, int e)
        {
            if (num.IsZero) return 0;
            bool negative = num.Sign < 0;
            num = BigInteger.Abs(num);
            int k = Math.Max(0, BitLength(den) - BitLength(num)) + 70;
            BigInteger q = BigInteger.DivRem(num << k, den, out BigInteger rem);
            q = (q << 1) | (rem.IsZero ? BigInteger.Zero : BigInteger.One);
            e -= k + 1;
            int top = BitLength(q) + e - 1;
            double r;
            if (top > 1023) r = double.PositiveInfinity;
            else
            {
                int ulp = Math.Max(top - 52, -1074), shift = ulp - e;
                BigInteger t = q >> shift, remainder = q - (t << shift), half = BigInteger.One << (shift - 1);
                if (remainder > half || (remainder == half && !t.IsEven)) t++;
                r = (double)t * Math.Pow(2, ulp + 1074) * double.Epsilon;
                if (ulp > -1074) r = (double)t * Math.Pow(2, ulp);
            }
            return negative ? -r : r;
        }

        // 2π·2^bits, truncated, from Machin's formula.
        private static BigInteger TwoPiScaled(int bits)
        {
            BigInteger one = BigInteger.One << (bits + 64);
            BigInteger Arctan(int x)
            {
                BigInteger x2 = x * x, term = one / x, sum = term;
                for (int n = 1; !term.IsZero; n++)
                {
                    term /= x2;
                    BigInteger t = term / (2 * n + 1);
                    sum += n % 2 == 1 ? -t : t;
                }
                return sum;
            }
            return 2 * (16 * Arctan(5) - 4 * Arctan(239)) >> 64;
        }
    }
}
