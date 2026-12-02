using System;
using System.Numerics;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    /// <summary>Regressions from review round 256 (signal analysis, seventeenth pass): each test failed before its fix.</summary>
    public sealed class SignalReview256Tests
    {
        private static (BigInteger Mantissa, int Exponent) Decompose(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int be = (int)((bits >> 52) & 0x7FF);
            long f = bits & 0xFFFFFFFFFFFFFL;
            if (be == 0) be = 1; else f |= 1L << 52;
            return (bits < 0 ? -f : f, be - 1075);
        }

        // x·2^1074, exactly.
        private static BigInteger Units(double x)
        {
            var (m, e) = Decompose(x);
            return m << (e + 1074);
        }

        private static double Next(double x, int step)
        {
            if (x == 0) return step > 0 ? double.Epsilon : -double.Epsilon;
            long bits = BitConverter.DoubleToInt64Bits(x);
            return BitConverter.Int64BitsToDouble(x > 0 ? bits + step : bits - step);
        }

        // Whether got is n/d (in units of 2^-1074, d > 0) rounded to the nearest double, ties to even: no neighbour is closer.
        private static bool Nearest(BigInteger n, BigInteger d, double got)
        {
            BigInteger distance = BigInteger.Abs(Units(got) * d - n);
            foreach (int step in new[] { -1, 1 })
            {
                double other = Next(got, step);
                if (double.IsInfinity(other)) continue;
                BigInteger od = BigInteger.Abs(Units(other) * d - n);
                if (od < distance) return false;
                if (od == distance && (BitConverter.DoubleToInt64Bits(got) & 1) != 0) return false;
            }
            return true;
        }

        private static double Random(Random rng, int minExp, int maxExp)
            => (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(minExp, maxExp + 1)) * (rng.Next(2) == 0 ? -1 : 1);

        // A cancelling window's sum was squared as it was, which underflowed: [2^-30, −2^-30, 2^-540] gave ∞ for 6.7e307, and
        // sums below about 2^-511 lost bits. Graded against the exact N·Σw²/(Σw)² within a few ulps.
        public void EquivalentNoiseBandwidth_CancellingWindow_DoesNotUnderflow()
        {
            Check.Equal(3 * Math.Pow(2, 1021), Window.EquivalentNoiseBandwidth(new[] { Math.Pow(2, -30), -Math.Pow(2, -30), Math.Pow(2, -540) }));
            Check.Close(3.31e217, Window.EquivalentNoiseBandwidth(new[] { Math.Pow(2, -200), -Math.Pow(2, -200), Math.Pow(2, -560) }), 1e215);
            var rng = new Random(256);
            for (int trial = 0; trial < 20000; trial++)
            {
                int n = rng.Next(1, 4);
                double a = Random(rng, -200, -20);
                var w = new double[2 * n + 1];
                for (int i = 0; i < n; i++) { double v = a * (1 + rng.Next(8)); w[2 * i] = v; w[2 * i + 1] = -v; }
                w[2 * n] = Math.Abs(a) * Math.Pow(2, -rng.Next(400, 480)) * (1 + rng.NextDouble());
                BigInteger s = 0, q = 0;
                foreach (double v in w) { BigInteger u = Units(v); s += u; q += u * u; }
                BigInteger num = w.Length * q, den = s * s;                 // the exact bandwidth is num/den
                double got = Window.EquivalentNoiseBandwidth(w);
                var (gm, ge) = Decompose(got);
                BigInteger lhs = ge >= 0 ? (gm << ge) * den : gm * den, rhs = ge >= 0 ? num : num << -ge;
                Check.True(BigInteger.Abs(lhs - rhs) <= rhs >> 49, $"trial {trial}: {got:R}");
            }
        }

        // The scale-up was decided by the window's largest value, so one ordinary sample among subnormal ones left the
        // median, MAD and threshold on the subnormal grid. The filter must give what it gives for the data scaled by 2^600.
        public void Hampel_SubnormalWindowWithOneOrdinarySample_MatchesTheScaledData()
        {
            double e = double.Epsilon;
            Check.Equal(4, Hampel.CountOutliers(new[] { -4 * e, Math.Pow(2, -400), -4 * e, 4 * e, -2 * e }, 4, 0.5));
            Check.Equal(6 * e, Hampel.Filter(new[] { 0, -Math.Pow(2, -450), -6 * e, 6 * e, -5 * e }, 3, 1.5)[3]);
            var rng = new Random(2560);
            double[] sigmas = { 0.5, 1.5, 2.5, 3.5 };
            for (int trial = 0; trial < 20000; trial++)
            {
                var x = new double[rng.Next(3, 12)];
                for (int i = 0; i < x.Length; i++) x[i] = rng.Next(-8, 9) * e;
                // The ordinary sample is up to 2^520, so the data can be scaled up by less than 2^600 without overflowing.
                int big = rng.Next(2) == 0 ? -rng.Next(380, 460) : rng.Next(300, 521);
                x[rng.Next(x.Length)] = Math.Pow(2, big) * (rng.Next(2) == 0 ? -1 : 1);
                double up = Math.Pow(2, Math.Min(600, 998 - big)), down = 1 / up;
                int h = rng.Next(1, 4);
                double ns = sigmas[rng.Next(sigmas.Length)];
                double[] got = Hampel.Filter(x, h, ns), want = Hampel.Filter(Array.ConvertAll(x, v => v * up), h, ns);
                for (int i = 0; i < x.Length; i++) Check.Equal(want[i] * down, got[i], $"trial {trial}, sample {i}");
                Check.Equal(Hampel.CountOutliers(Array.ConvertAll(x, v => v * up), h, ns), Hampel.CountOutliers(x, h, ns), $"trial {trial}: [{string.Join(", ", Array.ConvertAll(x, v => v.ToString("R")))}], {h}, {ns}");
            }
        }

        // A subnormal bin's magnitude rounded on the subnormal grid and again when divided: (ε, ε) at N = 4 gave 0 for 0.707ε.
        public void SpectrumAmplitude_SubnormalBin_RoundsToTheNearest()
        {
            double e = double.Epsilon;
            Check.Equal(e, Spectrum.Amplitude(new[] { Complex.Zero, new Complex(e, e), Complex.Zero, Complex.Zero })[1]);
            var rng = new Random(25600);
            for (int trial = 0; trial < 20000; trial++)
            {
                int n = rng.Next(2, 9);
                var fft = new Complex[n];
                for (int k = 0; k < n; k++) fft[k] = new Complex(rng.Next(-4000, 4001) * e, rng.Next(-4000, 4001) * e);
                double[] amp = Spectrum.Amplitude(fft);
                for (int k = 0; k < amp.Length; k++)
                {
                    double divisor = k == 0 || (n % 2 == 0 && k == n / 2) ? n : n / 2.0;
                    double units = Math.Sqrt((double)(Units(fft[k].Real) * Units(fft[k].Real) + Units(fft[k].Imaginary) * Units(fft[k].Imaginary))) / divisor;
                    double frac = units - Math.Floor(units);
                    if (Math.Abs(frac - 0.5) < 1e-6) continue;                       // too near a tie for this reference
                    Check.Equal(Math.Round(units) * e, amp[k], $"trial {trial}, bin {k}");
                }
            }
        }

        // Members that cancel left the small ones to the rounding of the sum: [1e16, 1e16, 1, −1e16, −1e16] by 5 gave 0 for
        // 0.2. Graded against the exact mean, rounded once.
        public void Decimate_CancellingBlock_IsTheExactMean()
        {
            Check.Equal(0.2, Resample.Decimate(new[] { 1e16, 1e16, 1, -1e16, -1e16 }, 5)[0]);
            Check.Equal(1.0 / 3, Resample.Decimate(new[] { 1e16, 1, -1e16 }, 3)[0]);
            var rng = new Random(256000);
            for (int trial = 0; trial < 20000; trial++)
            {
                int factor = rng.Next(3, 9);
                var x = new double[factor];
                int pairs = rng.Next(1, factor / 2 + 1);
                double big = Random(rng, -900, 900);
                for (int i = 0; i < pairs; i++) { x[2 * i] = big * (1 + rng.Next(4)); x[2 * i + 1] = -x[2 * i]; }
                for (int i = 2 * pairs; i < factor; i++) x[i] = big * Math.Pow(2, -rng.Next(25, 60)) * rng.NextDouble();
                for (int i = factor - 1; i > 0; i--) { int j = rng.Next(i + 1); (x[i], x[j]) = (x[j], x[i]); }
                BigInteger sum = 0;
                foreach (double v in x) sum += Units(v);
                double got = Resample.Decimate(x, factor)[0];
                Check.True(Nearest(sum, factor, got), $"trial {trial}: {got:R}");
            }
        }

        // The peak value was scaled back by value·sa·sb, two roundings on the subnormal grid: ([2ε], [1.5]) gave 4ε, and the
        // arguments swapped gave the exact 3ε. It is now the exact product, rounded once.
        public void CrossCorrelationPeak_SubnormalValue_IsRoundedOnce()
        {
            double e = double.Epsilon;
            Check.Equal(3 * e, TimeDelayEstimate.CrossCorrelationPeak(new[] { 2 * e }, new[] { 1.5 }).Value);
            Check.Equal(3 * e, TimeDelayEstimate.CrossCorrelationPeak(new[] { 1.5 }, new[] { 2 * e }).Value);
            var rng = new Random(2560000);
            for (int trial = 0; trial < 20000; trial++)
            {
                double a = Random(rng, -1074, 0), b = Random(rng, -60, 60);
                if (Math.Abs(a) < 1e-320) a = rng.Next(1, 100) * e;
                if (rng.Next(2) == 0) (a, b) = (b, a);
                var (ma, ea) = Decompose(a);
                var (mb, eb) = Decompose(b);
                int ex = ea + eb + 1074;
                BigInteger n = ma * mb, d = 1;
                if (ex >= 0) n <<= ex; else d <<= -ex;
                if (n.Sign < 0) continue;                                    // the peak is the largest positive value
                double got = TimeDelayEstimate.CrossCorrelationPeak(new[] { a }, new[] { b }).Value;
                Check.True(Nearest(n, d, got), $"trial {trial}: {a:R} × {b:R} gave {got:R}");
            }
        }

        // The doc promised length round(N·target/source), which is 0 for one sample at 1 Hz to 0.4 Hz, but the result has at
        // least one sample. The doc now says so (a doc fix: this pins the behaviour it describes).
        public void ToRate_ShortInput_HasAtLeastOneSample()
        {
            Check.Equal(1, Resample.ToRate(new[] { 7.0 }, 1, 0.4).Length);
            Check.Equal(7.0, Resample.ToRate(new[] { 7.0 }, 1, 0.4)[0]);
        }
    }
}
