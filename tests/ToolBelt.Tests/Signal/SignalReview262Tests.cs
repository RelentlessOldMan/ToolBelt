using System;
using System.Numerics;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    /// <summary>Regressions from review round 262 (signal analysis, eighteenth pass): each test failed before its fix.</summary>
    public sealed class SignalReview262Tests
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

        // The binary exponent of a normal x (Math.ILogB is not on .NET Framework).
        private static int Log2(double x) => (int)((BitConverter.DoubleToInt64Bits(x) >> 52) & 0x7FF) - 1023;

        // Σ a[i]·b[k − i], exactly, in units of 2^-2148 (so n/d with d = 2^1074 in Nearest's units).
        private static BigInteger ExactElement(double[] a, double[] b, int k)
        {
            BigInteger sum = 0;
            for (int i = Math.Max(0, k - b.Length + 1); i <= Math.Min(a.Length - 1, k); i++) sum += Units(a[i]) * Units(b[k - i]);
            return sum;
        }

        // The rescue scaled a sum that had rounded to 53 bits back into the subnormal range, which rounded it again:
        // [2.4215097428303153e-255] ∗ [6.184037203339179e-54] gave 1.497470633791096e-308 for 1.4974706337910956e-308.
        public void Convolve_ResultNearTheSubnormalRange_RoundsOnce()
        {
            Check.Equal(1.4974706337910956E-308, Convolution.Convolve(new[] { 2.4215097428303153E-255 }, new[] { 6.184037203339179E-54 })[0]);
            var rng = new Random(262);
            BigInteger d = BigInteger.One << 1074;
            for (int trial = 0; trial < 20000; trial++)
            {
                double x = Random(rng, -600, 300), target = rng.Next(-1074, -1000);
                double y = Random(rng, (int)target - Log2(x) - 1, (int)target - Log2(x) + 1);
                if (trial % 2 == 0)
                {
                    Check.Equal(x * y, Convolution.Convolve(new[] { x }, new[] { y })[0], $"trial {trial}: {x:R} * {y:R}");
                    continue;
                }
                var a = new[] { x, Random(rng, -1074, -1030) };
                var b = new[] { Random(rng, -1074, -1030), y };
                double got = Convolution.Convolve(a, b)[1];
                Check.True(Nearest(ExactElement(a, b, 1), d, got), $"trial {trial}: {got:R}");
            }
        }

        // Cancellation was rescued only below 2^-969, so terms that cancelled left their rounding as the answer:
        // [2^60, 1, −2^60] ∗ [1, 200, 1] gave 256 for 200.
        public void Convolve_CancellingTerms_SumExactly()
        {
            double p = Math.Pow(2, 60);
            var r = Convolution.Convolve(new[] { p, 1, -p }, new[] { 1, 200.0, 1 });
            Check.Equal(200.0, r[2]);
            var rng = new Random(2621);
            BigInteger d = BigInteger.One << 1074;
            for (int trial = 0; trial < 20000; trial++)
            {
                int n = rng.Next(2, 6);
                var a = new double[n];
                var b = new double[n];
                for (int i = 0; i < n; i++) { a[i] = Random(rng, -40, 40); b[i] = Random(rng, -40, 40); }
                // Make element n − 1 cancel: its last term is minus the rounded sum of the others, plus a leftover 2^-12 to
                // 2^-40 of it (a sum that does not cancel keeps a plain sum's few ulps).
                double s = 0;
                for (int i = 0; i < n - 1; i++) s += a[i] * b[n - 1 - i];
                b[0] = 1;
                a[n - 1] = -s + s * Math.Pow(2, -rng.Next(12, 41)) * (1 + rng.NextDouble());
                double got = Convolution.Convolve(a, b)[n - 1];
                Check.True(Nearest(ExactElement(a, b, n - 1), d, got), $"trial {trial}: {got:R}");
            }
        }

        // Whole decades took Math.Pow(10, q), which is not correctly rounded: 230 dB of power gave 1.0000000000000001e23.
        public void DbToPowerAndAmplitude_WholeDecades_AreCorrectlyRounded()
        {
            Check.Equal(1e23, LevelConversions.DbToPower(230));
            Check.Equal(1e23, LevelConversions.DbToAmplitude(460));
            BigInteger one = BigInteger.One << 1074;
            for (int q = -323; q <= 308; q++)
            {
                if (Math.Abs(q) < 2) continue;
                BigInteger n = q >= 0 ? BigInteger.Pow(10, q) * one : one, den = q >= 0 ? 1 : BigInteger.Pow(10, -q);
                double power = LevelConversions.DbToPower(10.0 * q), amplitude = LevelConversions.DbToAmplitude(20.0 * q);
                Check.True(Nearest(n, den, power), $"10^{q} of power: {power:R}");
                Check.True(Nearest(n, den, amplitude), $"10^{q} of amplitude: {amplitude:R}");
            }
            Check.Equal(double.PositiveInfinity, LevelConversions.DbToPower(3090));
            Check.Equal(0.0, LevelConversions.DbToPower(-3240));
        }

        // The coefficient was 2u/(1 + u) with u = tanh(x/2), and x/2 below 2^-1022 dropped x's last bit: τ = 3.98e307 at
        // 1 Hz gave 2.5126548745776643e-308 for 2.512654874577665e-308. For tiny x the coefficient is x rounded.
        public void EnvelopeFollower_TinyCoefficient_KeepsEveryBit()
        {
            Check.Equal(2.512654874577665E-308, new EnvelopeFollower(3.979854177816933E+307, 1, 0).Next(1));
            var rng = new Random(2622);
            for (int trial = 0; trial < 20000; trial++)
            {
                double fs = Math.Abs(Random(rng, 0, 40)), tau = Math.Abs(Random(rng, 960, 1022 - Log2(fs) - 1));
                double product = tau * fs;
                if (double.IsInfinity(product)) continue;
                Check.Equal(1 / product, new EnvelopeFollower(fs, tau, 0).Next(1), $"trial {trial}: fs {fs:R}, τ {tau:R}");
            }
        }

        // A one-sided delay that overflowed on its own made the weighted mean ∞ where the delay is finite: phase
        // [0, −5.65e306, −1.24e307] at f = [0, 0.01, 0.015] gave ∞ for 1.7377700303669054e308 at the middle point.
        public void GroupDelay_UnevenGridWithOneOverflowingSide_StaysFinite()
        {
            var tau = PhaseUnwrap.GroupDelay(new[] { 0, -5.647619545892256E+306, -1.2424763000962963E+307 }, new[] { 0, 0.01, 0.015 });
            Check.Close(1.7377700303669054E+308, tau[1], 1e293);
            Check.Equal(double.PositiveInfinity, tau[2]);
            // The scaled path must agree with the plain one where neither overflows: the same phases scaled down by 2^-8.
            var small = PhaseUnwrap.GroupDelay(new[] { 0, -5.647619545892256E+306 / 256, -1.2424763000962963E+307 / 256 }, new[] { 0, 0.01, 0.015 });
            Check.Equal(small[1] * 256, tau[1]);
        }
    }
}
