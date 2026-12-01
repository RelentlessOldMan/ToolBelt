using System;
using System.Numerics;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    /// <summary>Regressions from review round 249 (signal analysis, sixteenth pass): each test failed before its fix.</summary>
    public sealed class SignalReview249Tests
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

        // The 2^600 scale-up that keeps a subnormal MAD exact was decided by the record's largest value, so one ordinary
        // sample far outside the window put every tiny window back on the subnormal grid, where 1.4826·2ε rounds to 3ε and
        // a 3ε outlier was kept. A window's result must not depend on samples outside it.
        public void Hampel_TinyWindow_DoesNotDependOnFarSamples()
        {
            double e = double.Epsilon;
            var seven = new[] { -2 * e, -2 * e, 0, 3 * e, 0, 0, 2 * e };
            var far = new double[seven.Length + 11];
            Array.Copy(seven, far, seven.Length);
            far[far.Length - 1] = 1.0;
            Check.Equal(0.0, Hampel.Filter(seven, 3, 1)[3]);
            Check.Equal(0.0, Hampel.Filter(far, 3, 1)[3]);

            var rng = new Random(2491);
            for (int t = 0; t < 3000; t++)
            {
                int length = 3 + rng.Next(30), h = 1 + rng.Next(4);
                double sigmas = new[] { 0.5, 1, 1.5, 2, 3 }[rng.Next(5)];
                double unit = t % 3 == 0 ? e : t % 3 == 1 ? e * (1 + rng.Next(1000)) : Math.Pow(2, -600 - rng.Next(400));
                var tiny = new double[length];
                for (int i = 0; i < length; i++) tiny[i] = unit * (rng.Next(9) - 4);
                var wide = new double[length + h + 1 + rng.Next(5)];
                Array.Copy(tiny, wide, length);
                wide[wide.Length - 1] = rng.Next(2) == 0 ? 1.0 : -1e300;
                double[] a = Hampel.Filter(tiny, h, sigmas), b = Hampel.Filter(wide, h, sigmas);
                for (int i = 0; i + h < length; i++)
                    Check.Equal(a[i], b[i], $"trial {t}, index {i}, h {h}, nσ {sigmas}");

                // A window of tiny values (infinities aside) is filtered as the same values scaled up by 2^600 would be.
                for (int k = rng.Next(3); k > 0; k--) tiny[rng.Next(length)] = rng.Next(2) == 0 ? double.PositiveInfinity : double.NegativeInfinity;
                double up = Math.Pow(2, 600);
                double[] plain = Hampel.Filter(tiny, h, sigmas), scaled = Hampel.Filter(Array.ConvertAll(tiny, v => v * up), h, sigmas);
                for (int i = 0; i < length; i++)
                    Check.Equal(scaled[i] / up, plain[i], $"trial {t}, index {i}, h {h}, nσ {sigmas}, scaled");
            }
        }

        // The overflow path scaled every entry by 2^-k before summing, which rounded a small entry away: [M, M, −M, −M, 3ε]
        // gave 0 for 0.6ε (ε) and [..., 5ε] gave 2ε for ε. The mean is exact, rounded once.
        public void CoherentGain_OverflowingWindow_IsTheExactMean()
        {
            double m = double.MaxValue, e = double.Epsilon;
            Check.Equal(e, Window.CoherentGain(new[] { m, m, -m, -m, 3 * e }));
            Check.Equal(e, Window.CoherentGain(new[] { m, m, -m, -m, 5 * e }));
            var rng = new Random(2492);
            for (int t = 0; t < 3000; t++)
            {
                int n = 2 + rng.Next(12);
                var w = new double[n];
                w[0] = m * (0.5 + rng.NextDouble() / 2);
                w[1] = m * (0.5 + rng.NextDouble() / 2);
                for (int i = 2; i < n; i++)
                {
                    int kind = rng.Next(4);
                    w[i] = kind == 0 ? -w[i % 2] : kind == 1 ? -m * rng.NextDouble()
                         : kind == 2 ? (rng.Next(9) - 4) * e : (rng.NextDouble() - 0.5) * Math.Pow(2, rng.Next(-1074, 1000));
                }
                BigInteger sum = BigInteger.Zero;
                foreach (double v in w) sum += Units(v);
                double got = Window.CoherentGain(w);
                if (double.IsInfinity(got)) { Check.True(BigInteger.Abs(sum) / n > Units(m), $"trial {t}"); continue; }
                Check.True(Nearest(sum, n, got), $"trial {t}: [{string.Join(", ", Array.ConvertAll(w, v => v.ToString("R")))}] gave {got:R}");
            }
        }

        // The 10% and 90% references were rounded to doubles, onto the low and high levels for a step a few ulps high, so
        // [1 ×4, 1 + 2u ×4] rose in 1 sample for 0.8 (from 0.1 to 0.9 of one linear segment). On a single-segment edge the
        // fractions are exactly the reference percentages, so the rise time is highPct − lowPct (the fall time is
        // (1 − lowPct) − (1 − highPct), each fraction rounded, so within an ulp or two of it).
        public void RiseAndFallTime_StepOfAFewUlps_IsExact()
        {
            double u = Math.Pow(2, -52);
            Check.Equal(0.9 - 0.1, PulseMeasurements.RiseTime(new[] { 1, 1, 1, 1, 1 + 2 * u, 1 + 2 * u, 1 + 2 * u, 1 + 2 * u }, 1));
            Check.Equal(0.9 - 0.1, PulseMeasurements.RiseTime(new[] { 1e16, 1e16, 1e16 + 6, 1e16 + 6 }, 1));
            var rng = new Random(2493);
            for (int t = 0; t < 4000; t++)
            {
                double lo = (rng.NextDouble() - 0.5) * Math.Pow(2, rng.Next(-1074, 1023));
                double hi = t % 2 == 0 ? Next(lo, 1 + rng.Next(16)) : lo + Math.Abs(lo) * rng.NextDouble() + double.Epsilon;
                if (!(hi > lo) || double.IsInfinity(hi)) continue;
                double lowPct = t % 3 == 0 ? 0.1 : rng.NextDouble() / 2, highPct = t % 3 == 0 ? 0.9 : 0.5 + rng.NextDouble() / 2;
                int before = 1 + rng.Next(4), after = 1 + rng.Next(4);
                var up = new double[before + after];
                var down = new double[before + after];
                for (int i = 0; i < up.Length; i++) { up[i] = i < before ? lo : hi; down[i] = i < before ? hi : lo; }
                string what = $"trial {t}: lo {lo:R}, hi {hi:R}, {lowPct:R} to {highPct:R}";
                Check.Equal(highPct - lowPct, PulseMeasurements.RiseTime(up, 1, lowPct, highPct), what);
                Check.Close(highPct - lowPct, PulseMeasurements.FallTime(down, 1, lowPct, highPct), 4e-16, what);
                // The mid level (lo + hi)/2 of a step of an ulp or two rounds onto lo or hi; the samples at hi are still above it.
                Check.Equal((double)after / up.Length, PulseMeasurements.DutyCycle(up), what);
            }
        }

        // min + (code + ½)·step rounded the product and the sum, 1 to 2 ulps off the bin's centre in about one case in six.
        public void Quantize_IsTheBinCentreRoundedOnce()
        {
            var rng = new Random(2494);
            for (int t = 0; t < 20000; t++)
            {
                int bits = 1 + rng.Next(t % 4 == 0 ? 30 : 12);
                double min = (rng.NextDouble() - 0.5) * Math.Pow(2, rng.Next(-1074, 1023));
                double max = t % 5 == 0 ? Next(min, 1 + rng.Next(1000)) : min + Math.Abs(min) * 4 * rng.NextDouble() + Math.Pow(2, rng.Next(-1074, 1020));
                if (!(max > min) || double.IsInfinity(max) || double.IsInfinity(max - min)) continue;
                var q = new Quantizer(bits, min, max);
                double x = min + (max - min) * rng.NextDouble();
                int code = q.Code(x);
                // centre = (min·2^(N+1) + (2·code + 1)·(max − min)) / 2^(N+1)
                BigInteger lo = Units(min), twice = (lo << (bits + 1)) + (2 * (BigInteger)code + 1) * (Units(max) - lo);
                double got = q.Quantize(x);
                Check.True(Nearest(twice, BigInteger.One << (bits + 1), got), $"trial {t}: {bits} bits, [{min:R}, {max:R}], code {code}: {got:R}");
            }
        }

        // 1/(τ·fs) was 0 once τ·fs passed double.MaxValue, so the envelope never moved (τ = 1e300 s at 1e10 Hz).
        public void Envelope_HugeTimeConstant_StillMoves()
        {
            double first = EnvelopeFollower.Process(new[] { 1.0 }, 1e10, 1e300, 1e300)[0];
            Check.True(Math.Abs(first - 1e-310) <= 1e-310 * 1e-9, $"{first:R}");
            first = EnvelopeFollower.Process(new[] { 1.0 }, 1e300, 1e10, 1e10)[0];
            Check.True(Math.Abs(first - 1e-310) <= 1e-310 * 1e-9, $"{first:R}");
        }

        // 1/(1 − b/a) overflowed b/a the other way: [1e-10, −1e300] crossed at 0 for 1e-310.
        public void ZeroCrossing_TinyThenHuge_IsInterpolated()
        {
            Check.Equal(1e-10 / (1e-10 + 1e300), ZeroCrossing.Find(new[] { 1e-10, -1e300 })[0]);
            Check.Equal(1 - 1e-10 / (1e-10 + 1e300), ZeroCrossing.Find(new[] { -1e300, 1e-10 })[0]);
            var rng = new Random(2495);
            for (int t = 0; t < 5000; t++)
            {
                double a = Math.Pow(2, rng.Next(-1074, 1023)) * (1 + rng.NextDouble()), b = -Math.Pow(2, rng.Next(-1074, 1023)) * (1 + rng.NextDouble());
                if (double.IsInfinity(a) || double.IsInfinity(b)) continue;
                double got = ZeroCrossing.Find(new[] { a, b })[0];
                // The exact a/(a − b), within a few ulps or one unit of the subnormal grid.
                double expected = (double)(new BigRational(Units(a), Units(a) - Units(b)));
                Check.True(Math.Abs(got - expected) <= Math.Max(4e-16 * expected, 2 * double.Epsilon), $"trial {t}: [{a:R}, {b:R}] gave {got:R} for {expected:R}");
            }
        }

        // n/d as a double, for the references above (d > 0).
        private readonly struct BigRational
        {
            private readonly BigInteger _n, _d;
            public BigRational(BigInteger n, BigInteger d) { _n = n; _d = d; }

            public static explicit operator double(BigRational r)
            {
                if (r._n.IsZero) return 0;
                // 2^-1100 resolution, so the result is a few ulps from exact at worst, also in the subnormal range.
                BigInteger q = (r._n << 1100) / r._d;
                if (q < BigInteger.One << 1000) return (double)q * Math.Pow(2, -550) * Math.Pow(2, -550);
                return (double)(q >> 100) * Math.Pow(2, -1000);
            }
        }
    }
}
