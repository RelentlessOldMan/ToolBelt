using System;
using System.Globalization;
using System.Numerics;
using ToolBelt.Control;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Control
{
    /// <summary>Round 293 review regressions (filters and control, fifteenth pass).</summary>
    public sealed class FiltersControlReview293Tests
    {
        // An exact rational, n/d with d > 0.
        private readonly struct Q
        {
            public readonly BigInteger N, D;
            public Q(BigInteger n, BigInteger d) { if (d.Sign < 0) { n = -n; d = -d; } N = n; D = d; }
            public int Sign => N.Sign;
            public static Q From(double x)
            {
                long bits = BitConverter.DoubleToInt64Bits(x);
                int exp = (int)((bits >> 52) & 0x7FF);
                long mant = bits & 0xFFFFFFFFFFFFFL;
                BigInteger m = exp == 0 ? mant : mant | (1L << 52);
                int e = Math.Max(exp, 1) - 1075;
                if (bits < 0) m = -m;
                return e >= 0 ? new Q(m << e, BigInteger.One) : new Q(m, BigInteger.One << -e);
            }
            public static Q operator +(Q a, Q b) => new Q(a.N * b.D + b.N * a.D, a.D * b.D);
            public static Q operator *(Q a, Q b) => new Q(a.N * b.N, a.D * b.D);
            public static Q operator /(Q a, Q b) => new Q(a.N * b.D, a.D * b.N);
        }

        private static long BitLength(BigInteger v)
        {
            byte[] b = BigInteger.Abs(v).ToByteArray();
            int i = b.Length - 1;
            while (i > 0 && b[i] == 0) i--;
            long n = 8L * i;
            for (int t = b[i]; t != 0; t >>= 1) n++;
            return n;
        }

        // The rational rounded once to the nearest double (ties to even), with subnormals and overflow.
        private static double Round(Q q)
        {
            if (q.N.IsZero) return 0;
            BigInteger n = BigInteger.Abs(q.N), d = q.D;
            long k = BitLength(n) - BitLength(d) - 53;
            if (k < -1074) k = -1074;
            for (; ; )
            {
                BigInteger num = k >= 0 ? n : n << (int)-k, den = k >= 0 ? d << (int)k : d;
                BigInteger whole = BigInteger.DivRem(num, den, out BigInteger rem);
                if (whole >= (BigInteger.One << 53)) { k++; continue; }
                if (whole < (BigInteger.One << 52) && k > -1074) { k--; continue; }
                int c = (rem * 2).CompareTo(den);
                if (c > 0 || (c == 0 && !whole.IsEven)) whole += 1;
                if (k + BitLength(whole) > 1024) return q.Sign > 0 ? double.PositiveInfinity : double.NegativeInfinity;
                double r = (double)(long)whole;
                for (long left = k; left != 0; )
                {
                    long s = Math.Max(-500, Math.Min(500, left));
                    r *= Math.Pow(2, s);
                    left -= s;
                }
                return q.Sign > 0 ? r : -r;
            }
        }

        // Distance in representable doubles (same sign assumed or either zero).
        private static long Ulps(double a, double b)
        {
            long x = BitConverter.DoubleToInt64Bits(a), y = BitConverter.DoubleToInt64Bits(b);
            if (x < 0) x = long.MinValue - x;
            if (y < 0) y = long.MinValue - y;
            return Math.Abs(x - y);
        }

        // Where dt/τ is below the normal range, 1 − e^(−dt/τ) underflowed (or kept a few bits), so the input's share,
        // input·dt/τ, was lost even when it is a normal number. e^(−dt/τ) is then 1 to far better than an ulp, so the
        // exact step is Value + input·dt/τ, graded here (after the clamp between Value and input).
        public void FirstOrderLag_TimeStepRatioBelowNormal_KeepsTheInputsShare()
        {
            var rng = new Random(293);
            int graded = 0, moved = 0;
            for (int trial = 0; trial < 20000; trial++)
            {
                double tau = Math.Pow(10, rng.NextDouble() * 330 - 30) * (1 + rng.NextDouble());            // dt = ratio·τ stays normal
                double ratio = Math.Pow(10, -308 - rng.NextDouble() * 40) * (1 + rng.NextDouble());   // subnormal or 0 as a double
                double dt = ratio * tau;
                if (!(dt > 0) || double.IsInfinity(dt) || dt / tau >= 2.2250738585072014e-308) continue;
                double value = rng.Next(8) == 0 ? 0 : Math.Pow(10, rng.NextDouble() * 600 - 300) * (rng.Next(2) == 0 ? -1 : 1);
                double input = Math.Pow(10, rng.NextDouble() * 616 - 308) * (1 + rng.NextDouble()) * (rng.Next(2) == 0 ? -1 : 1);
                if (double.IsInfinity(input)) continue;
                var lag = new FirstOrderLag(tau);
                lag.Reset(value);
                double got = lag.Update(input, dt);
                double exact = Round(Q.From(value) + Q.From(input) * Q.From(dt) / Q.From(tau));
                double expected = Math.Max(Math.Min(value, input), Math.Min(Math.Max(value, input), exact));
                if (expected != value) moved++;
                graded++;
                bool ok = expected == got || (Math.Sign(expected) == Math.Sign(got) && Ulps(expected, got) <= 4);
                Check.True(ok, string.Format(CultureInfo.InvariantCulture, "tau {0:R} dt {1:R} value {2:R} input {3:R}: {4:R}, expected {5:R}", tau, dt, value, input, got, expected));
            }
            Check.True(graded > 6000 && moved > 1000, graded + " graded, " + moved + " moved");
        }

        // The reviewer's case: τ 5.9e244, dt 1.5e-182, from -4.4e-180 toward 9.2e250 is 2.35e-176; it stayed put.
        public void FirstOrderLag_ReviewCase_MovesTowardTheInput()
        {
            var lag = new FirstOrderLag(5.864910233800196e244);
            lag.Reset(-4.352514646614742e-180);
            double got = lag.Update(9.178321767916357e250, 1.5050124836927825e-182);
            double expected = Round(Q.From(-4.352514646614742e-180) + Q.From(9.178321767916357e250) * Q.From(1.5050124836927825e-182) / Q.From(5.864910233800196e244));
            Check.True(Ulps(expected, got) <= 2, got.ToString("R", CultureInfo.InvariantCulture) + " vs " + expected.ToString("R", CultureInfo.InvariantCulture));
            Check.True(got > 2.35e-176 && got < 2.36e-176, got.ToString("R", CultureInfo.InvariantCulture));
        }

        // A huge product that overflows or one that underflows past the subnormals still lands where it should.
        public void FirstOrderLag_TinyRatio_ExtremeProducts()
        {
            var lag = new FirstOrderLag(1e300);
            lag.Reset(0);
            Check.Equal(Round(Q.From(1e300) * Q.From(1e-20) / Q.From(1e300)), lag.Update(1e300, 1e-20));   // ratio 1e-320, share 1e-20
            lag = new FirstOrderLag(1e300);
            lag.Reset(0);
            Check.Equal(0.0, lag.Update(1e-300, 1e-20));                                                    // share 1e-620: 0
            lag = new FirstOrderLag(1e300);
            lag.Reset(0);
            double got = lag.Update(5e-310, 1e-10);                                                         // share 5e-620
            Check.Equal(0.0, got);
            lag = new FirstOrderLag(1e200);
            lag.Reset(1);
            Check.Equal(Round(Q.From(1) + Q.From(1e100) * Q.From(1e-120) / Q.From(1e200)), lag.Update(1e100, 1e-120));
            lag = new FirstOrderLag(4.9e-324);
            lag.Reset(0);
            Check.Equal(3.0, lag.Update(3, 1e300));                                                         // ratio ∞: all the way
        }

        // The predicted covariance P + Q was a plain sum: past double.MaxValue it was ∞, so the gain was exactly 1 and the
        // estimate jumped to the measurement. One step from extreme P, Q and R is graded against the exact update: gain
        // (P + Q)/(P + Q + R), estimate (x·R + z·(P + Q))/(P + Q + R), covariance (P + Q)·R/(P + Q + R).
        public void KalmanFilter1D_PredictedCovariancePastMaxValue_MatchesTheExactUpdate()
        {
            var rng = new Random(2931);
            int graded = 0, overflowed = 0;
            for (int trial = 0; trial < 20000; trial++)
            {
                double p = rng.Next(10) == 0 ? 0 : Huge(rng);
                double q = rng.Next(10) == 0 ? 0 : Huge(rng);
                double r = rng.Next(4) == 0 ? Math.Pow(10, rng.NextDouble() * 600 - 300) : Huge(rng);
                if (double.IsInfinity(p) || double.IsInfinity(q) || double.IsInfinity(r)) continue;
                double x = Math.Pow(10, rng.NextDouble() * 616 - 308) * (rng.Next(2) == 0 ? -1 : 1);
                double z = Math.Pow(10, rng.NextDouble() * 616 - 308) * (rng.Next(2) == 0 ? -1 : 1);
                if (double.IsInfinity(x) || double.IsInfinity(z) || r == 0) continue;
                if (double.IsInfinity(p + q)) overflowed++;
                var k = new KalmanFilter1D(q, r, x, p);
                double got = k.Update(z);
                Q pq = Q.From(p) + Q.From(q), sum = pq + Q.From(r);
                double gain = Round(pq / sum), cov = Round(pq * Q.From(r) / sum);
                double est = Round((Q.From(x) * Q.From(r) + Q.From(z) * pq) / sum);
                est = Math.Max(Math.Min(x, z), Math.Min(Math.Max(x, z), est));
                string at = string.Format(CultureInfo.InvariantCulture, "P {0:R} Q {1:R} R {2:R} x {3:R} z {4:R}", p, q, r, x, z);
                Check.True(Near(gain, k.LastGain), at + ": gain " + k.LastGain.ToString("R", CultureInfo.InvariantCulture) + " vs " + gain.ToString("R", CultureInfo.InvariantCulture));
                Check.True(Near(cov, k.ErrorCovariance), at + ": covariance " + k.ErrorCovariance.ToString("R", CultureInfo.InvariantCulture) + " vs " + cov.ToString("R", CultureInfo.InvariantCulture));
                // The two weighted terms can nearly cancel, so the estimate is held to ulps of the larger term.
                double terms = Math.Abs(Round(Q.From(x) * Q.From(r) / sum)) + Math.Abs(Round(Q.From(z) * pq / sum));
                Check.True(Near(est, got) || Math.Abs(got - est) <= 4 * 2.220446049250313e-16 * terms, at + ": estimate " + got.ToString("R", CultureInfo.InvariantCulture) + " vs " + est.ToString("R", CultureInfo.InvariantCulture));
                graded++;
            }
            Check.True(graded > 15000 && overflowed > 1500, graded + " graded, " + overflowed + " overflowed");
        }

        // Halved, R/2 is inexact for a normal R below 2^-1021 with an odd last bit, so the estimate is halved instead: P
        // and Q 2^1023, estimate 1.5·2^1023 and R (1.5·2^52 + 1)·2^-1074 keep 0.75·R exactly rounded, not 1.5·round(R/2).
        public void KalmanFilter1D_Halved_TinyOddMeasurementNoise_RoundsOnce()
        {
            double two1023 = Math.Pow(2, 1023), r = 6755399441055745 * Math.Pow(2, -1074);
            var k = new KalmanFilter1D(two1023, r, 1.5 * two1023, two1023);
            double got = k.Update(0);
            Q pq = Q.From(two1023) + Q.From(two1023);
            Check.Equal(Round(Q.From(1.5 * two1023) * Q.From(r) / (pq + Q.From(r))), got);
            Check.Equal(5066549580791809 * Math.Pow(2, -1074), got);
            Check.Equal(1.0, k.LastGain);
        }

        // From 1.8e298 up to double.MaxValue, half of them above 0.3·double.MaxValue so that P + Q overflows often.
        private static double Huge(Random rng) =>
            rng.Next(2) == 0 ? double.MaxValue * (0.3 + 0.7 * rng.NextDouble()) : Math.Min(double.MaxValue, Math.Pow(10, 298.25 + rng.NextDouble() * 10));

        private static bool Near(double expected, double got) =>
            expected == got || (Math.Sign(expected) == Math.Sign(got) && Ulps(expected, got) <= 4) || (Math.Abs(expected) < 1e-300 && Math.Abs(got - expected) < 1e-310);

        // The reviewer's cases: P 1.5e308, Q 1.5e308, R 1e308 gives gain, estimate and covariance 0.75, 0.75 and 7.5e307, not
        // 1, 1 and 1e308; Q 1e308 with R 1.7e308 stayed at gain 1 for good, where it runs exactly as the same filter at
        // half scale (whose P + Q never overflows) and settles at the closed-form 0.52731.
        public void KalmanFilter1D_ReviewCases()
        {
            var k = new KalmanFilter1D(1.5e308, 1e308, 0, 1.5e308);
            Check.Equal(0.75, k.Update(1));
            Check.Equal(0.75, k.LastGain);
            Check.Equal(7.5e307, k.ErrorCovariance);
            var big = new KalmanFilter1D(1e308, 1.7e308);
            var half = new KalmanFilter1D(0.5e308, 0.85e308);
            for (int i = 0; i < 100; i++)
            {
                double z = Math.Sin(i) * 1e300;
                Check.Equal(half.Update(z), big.Update(z));
                Check.Equal(half.LastGain, big.LastGain);
                Check.Equal(half.ErrorCovariance * 2, big.ErrorCovariance);
            }
            Check.True(Math.Abs(big.LastGain - 0.5273082378687612) < 1e-14, big.LastGain.ToString("R", CultureInfo.InvariantCulture));
        }
    }
}
