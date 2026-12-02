using System;
using System.Globalization;
using System.Numerics;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 228 (signal analysis, fourteenth pass): each failed on the code before its fix.
    public sealed class SignalReview228Tests
    {
        // A double as an exact fraction num * 2^exp.
        private static (BigInteger Num, int Exp) Exact(double v)
        {
            long bits = BitConverter.DoubleToInt64Bits(v);
            int exp = (int)((bits >> 52) & 0x7FF);
            long man = bits & 0xFFFFFFFFFFFFFL;
            if (exp == 0) exp = 1; else man |= 1L << 52;
            return (bits < 0 ? -man : man, exp - 1075);
        }

        // The neighbouring double towards +inf (dir 1) or -inf (dir -1); finite inputs only.
        private static double Step(double v, int dir)
        {
            if (v == 0) return dir > 0 ? double.Epsilon : -double.Epsilon;
            long bits = BitConverter.DoubleToInt64Bits(v);
            return BitConverter.Int64BitsToDouble((v > 0) == (dir > 0) ? bits + 1 : bits - 1);
        }

        // |r*q - num*2^e| scaled by 2^-low, exactly.
        private static BigInteger Distance(double r, BigInteger num, int e, long q, int low)
        {
            var (mr, er) = Exact(r);
            return BigInteger.Abs(mr * q * BigInteger.Pow(2, er - low) - num * BigInteger.Pow(2, e - low));
        }

        // Whether r is num*2^e/q to nearest (a tie may go either way). q > 0.
        private static bool IsNearest(double r, BigInteger num, int e, long q)
        {
            if (double.IsInfinity(r) || double.IsNaN(r)) return false;
            int low = Math.Min(e, -1100);
            BigInteger d = Distance(r, num, e, q, low);
            foreach (int dir in new[] { -1, 1 })
            {
                double n = Step(r, dir);
                if (double.IsInfinity(n)) continue;
                if (Distance(n, num, e, q, low) < d) return false;
            }
            return true;
        }

        // The sum of xs as num * 2^e, exactly.
        private static (BigInteger Num, int Exp) ExactSum(double[] xs)
        {
            BigInteger num = 0;
            foreach (double x in xs)
            {
                var (m, e) = Exact(x);
                num += m * BigInteger.Pow(2, e + 1074);
            }
            return (num, -1074);
        }

        // Near 2^970 the midpoint's scaled sum overflowed: three equal values of 9e291 had the median ∞.
        public void MedianFilter_HugeValues_HaveTheirMedian()
        {
            foreach (double m in MedianFilter.Apply(new[] { 9e291, 9e291, 9e291 }, 3)) Check.Equal(9e291, m);
            Check.Equal(9e291, MedianFilter.Apply(new[] { 9e291, double.NaN, 9e291 }, 3)[1]);
            var rng = new Random(2281);
            for (int t = 0; t < 2000; t++)
            {
                double a = Math.Pow(2, 960 + rng.NextDouble() * 63) * (rng.Next(2) == 0 ? 1 : -1);
                double b = Math.Pow(2, 960 + rng.NextDouble() * 63) * (rng.Next(4) == 0 ? -1 : 1);
                double m = MedianFilter.Apply(new[] { a, b }, 3)[0];
                var (n, e) = ExactSum(new[] { a, b });
                Check.True(IsNearest(m, n, e, 2), $"median of {a:R} and {b:R} was {m:R}");
            }
        }

        // Hampel's median and MAD used the same midpoint, so an outlier among huge values went unseen.
        public void Hampel_HugeValues_AreFilteredAsScaledOnesAre()
        {
            var rng = new Random(2282);
            for (int t = 0; t < 2000; t++)
            {
                double a = Math.Pow(2, 960 + rng.NextDouble() * 63), b = Math.Pow(2, 960 + rng.NextDouble() * 63);
                double m = Hampel.Filter(new[] { a, double.NaN, b, 1.0 }, 1)[1];
                var (n, e) = ExactSum(new[] { a, b });
                Check.True(IsNearest(m, n, e, 2), $"Hampel midpoint of {a:R} and {b:R} was {m:R}");
            }
            double[] huge = { 0, 1.2e292, 0, 1.2e292 }, small = { 0, 1.2, 0, 1.2 };
            double[] fh = Hampel.Filter(huge, 1, 0.5), fs = Hampel.Filter(small, 1, 0.5);
            for (int i = 0; i < huge.Length; i++)
                Check.Equal(fs[i] == small[i], fh[i] == huge[i], $"element {i}: {fh[i]:R}");
            double[] mad = { -6e291, -6e291, -6e291, 1e300, 6e291, 6e291, double.NaN };
            double[] fm = Hampel.Filter(mad, 3);
            Check.True(fm[3] != 1e300 && !double.IsInfinity(fm[3]) && !double.IsNaN(fm[3]), $"the 1e300 outlier became {fm[3]:R}");
        }

        // i·s / t rounded twice, so an output on an input point missed it (and took a NaN beside it).
        public void ToRate_OutputOnAnInputPoint_TakesItExactly()
        {
            var s = new double[20];
            for (int i = 0; i < s.Length; i++) s[i] = i;
            s[7] = double.NaN;
            double[] r = Resample.ToRate(s, 0.2, 0.1);
            for (int i = 0; i < r.Length; i++) Check.Equal(s[2 * i], r[i], $"output {i}");

            double rate = 3807.8757794945814;
            var ramp = new double[600];
            for (int i = 0; i < ramp.Length; i++) ramp[i] = i;
            Check.Equal(561.0, Resample.ToRate(ramp, rate, 2 * rate)[1122]);

            var rng = new Random(2283);
            for (int t = 0; t < 300; t++)
            {
                var x = new double[50 + rng.Next(200)];
                for (int i = 0; i < x.Length; i++) x[i] = rng.NextDouble() * 2 - 1;
                x[rng.Next(x.Length)] = double.NaN;
                double src = Math.Exp(rng.NextDouble() * 20 - 7);
                int k = rng.Next(7) - 3;
                double dst = src * Math.Pow(2, k);
                double[] y = Resample.ToRate(x, src, dst);
                int stride = k > 0 ? 1 << k : 1, jump = k < 0 ? 1 << -k : 1;
                for (int i = 0; i < y.Length; i += stride)
                {
                    int j = i / stride * jump;
                    if (j >= x.Length) break;
                    Check.Equal(x[j], y[i], $"{src:R} to {dst:R}, output {i}");
                }
            }
        }

        // The sum and the division each rounded, so a constant block drifted: [0.1 ×3] by 3 gave 0.10000000000000002.
        public void Decimate_ConstantBlocks_AreExact()
        {
            Check.Equal(0.1, Resample.Decimate(new[] { 0.1, 0.1, 0.1 }, 3)[0]);
            var rng = new Random(2284);
            for (int t = 0; t < 5000; t++)
            {
                double v = (rng.NextDouble() - 0.5) * Math.Pow(10, rng.Next(-300, 300));
                int f = 2 + rng.Next(30);
                var x = new double[f * 3];
                for (int i = 0; i < x.Length; i++) x[i] = v;
                foreach (double y in Resample.Decimate(x, f)) Check.Equal(v, y, $"{v:R} by {f}: {y:R}");
            }
        }

        // The overflow retry scaled by 2^-32 and lost the small member: [M, M, −M, −M, 1e-310] by 5 was 5e-4 off.
        public void Decimate_OverflowingBlock_IsTheCorrectlyRoundedMean()
        {
            double M = double.MaxValue;
            double r = Resample.Decimate(new[] { M, M, -M, -M, 1e-310 }, 5)[0];
            var (n0, e0) = ExactSum(new[] { 1e-310 });
            Check.True(IsNearest(r, n0, e0, 5), $"got {r:R}");
            // Ties go to even: M + 2^970 is halfway between M (odd) and 2^1024, and below M halfway to the even one below.
            double b970 = Math.Pow(2, 970), below = 1.7976931348623155E+308;
            Check.Equal(Math.Pow(2, 1022), Resample.Decimate(new[] { M, M, -M, b970 }, 4)[0]);
            Check.Equal(below / 8, Resample.Decimate(new[] { M, M, -M, -M, below, b970, 0, 0 }, 8)[0]);
            var rng = new Random(2285);
            for (int t = 0; t < 3000; t++)
            {
                int f = 3 + rng.Next(8);
                var x = new double[f];
                x[0] = M * (0.6 + 0.4 * rng.NextDouble());
                x[1] = M * (0.6 + 0.4 * rng.NextDouble());
                for (int i = 2; i < f; i++)
                {
                    int kind = rng.Next(3);
                    x[i] = kind == 0 ? -M * rng.NextDouble() : kind == 1 ? (rng.NextDouble() - 0.5) * Math.Pow(2, -1074 + rng.Next(200)) : (rng.NextDouble() - 0.5) * 1e300;
                }
                double y = Resample.Decimate(x, f)[0];
                var (n, e) = ExactSum(x);
                Check.True(IsNearest(y, n, e, f), $"mean of [{string.Join(", ", Array.ConvertAll(x, v => v.ToString("R", CultureInfo.InvariantCulture)))}] was {y:R}");
            }
        }

        // The rescue's scaled sum rounded too: [2^500, 1, −2^500] ∗ [2^500, 1, 2^500] gave 0 for 1.
        public void Convolve_CancellingHugeProducts_KeepTheSmallOne()
        {
            double b500 = Math.Pow(2, 500);
            Check.Equal(1.0, Convolution.Convolve(new[] { b500, 1, -b500 }, new[] { b500, 1, b500 })[2]);
            // A product that rounded (1 − 2^-60 to 1), then cancelled: −2^-60.
            double e30 = Math.Pow(2, -30);
            Check.Equal(-Math.Pow(2, -60), Convolution.Convolve(new[] { 1 + e30, -1 }, new[] { 1, 1 - e30 })[1]);
            // Exact products whose partial sum rounded (2^1100 + 2^1000), then cancelled: 2^1000.
            double b550 = Math.Pow(2, 550);
            Check.Equal(Math.Pow(2, 1000), Convolution.Convolve(new[] { b550, b500, -b550 }, new[] { b550, b500, b550 })[2]);
            // The same rounded product scaled near 2^-1020, where its error term underflows: −2^120.
            double b600 = Math.Pow(2, 600), t420 = Math.Pow(2, -420);
            Check.Equal(-Math.Pow(2, 120), Convolution.Convolve(new[] { (1 + e30) * b600, -t420 }, new[] { b600, (1 - e30) * t420 })[1]);
            var rng = new Random(2286);
            for (int t = 0; t < 3000; t++)
            {
                double big = Math.Pow(2, 300 + rng.Next(300)) * (1 + rng.NextDouble());
                double x = 0.5 + 1.5 * rng.NextDouble(), y = (rng.NextDouble() - 0.5) * Math.Pow(2, rng.Next(-40, 40));
                double r = Convolution.Convolve(new[] { big, x, -big }, new[] { big, y, big })[2];
                Check.Equal(x * y, r, $"big {big:R}, x {x:R}, y {y:R}");
            }
        }

        // angle % (2·Math.PI) reduced modulo the rounded 2π: 0.39 rad off at 1e16.
        public void Wrap_LargeAngles_AreReducedExactly()
        {
            var rng = new Random(2287);
            for (int t = 0; t < 2000; t++)
            {
                double small = (rng.NextDouble() * 2 - 1) * Math.PI;
                Check.Equal(small, PhaseUnwrap.Wrap(small));
            }
            Check.Equal(Math.PI, PhaseUnwrap.Wrap(Math.PI));
            Check.Equal(Math.PI, PhaseUnwrap.Wrap(-Math.PI));                 // the range is (−π, π]
            Check.True(double.IsNaN(PhaseUnwrap.Wrap(double.PositiveInfinity)));
            Check.True(double.IsNaN(PhaseUnwrap.Wrap(double.NaN)));
            // The remainder is just above −π and rounds to −Math.PI, which the range (−π, π] gives as Math.PI.
            Check.Equal(Math.PI, PhaseUnwrap.Wrap(91.106186954104));
            Check.Equal(Math.PI, PhaseUnwrap.Wrap(92133.48775182787));
            // 400-digit mpmath references, for runtimes whose trig is not accurate at huge arguments (.NET Framework's).
            var exact = new (double X, double W)[]
            {
                (1e16, 2.2474252491623665), (-4.6279663384188387E+76, -1.7993674047184451), (1e22, -1.020177392559087),
                (double.MaxValue, 3.136630678439006), (-3.3e150, 1.901518985557653), (123456789012345.6, -0.048073780852091505),
                (Math.Pow(2, 1000), -0.15988199027632277), (1e300, -2.1838724841522326),
            };
            foreach (var (x, w) in exact) Check.Equal(w, PhaseUnwrap.Wrap(x), $"Wrap({x:R})");
            if (Math.Sin(1e22) != -0.8522008497671888) return;                 // the trig reference below is not exact here
            for (int t = 0; t < 5000; t++)
            {
                double x = Math.Pow(10, rng.NextDouble() * 307) * (rng.Next(2) == 0 ? 1 : -1);
                if (Math.Abs(x) <= Math.PI) continue;
                double reference = Math.Atan2(Math.Sin(x), Math.Cos(x));
                if (Math.Abs(reference) > 3.14) continue;                     // near ±π either side is right
                double w = PhaseUnwrap.Wrap(x);
                Check.True(Math.Abs(w - reference) <= 1e-15 + 4e-16 * Math.Abs(reference), $"Wrap({x:R}) = {w:R}, reference {reference:R}");
            }
        }

        // 10^q was taken as two halves times 10^(r/per), three roundings: −20 dB of power gave 0.010000000000000002.
        public void FromDb_WholeDecades_AreExact()
        {
            Check.Equal(0.01, LevelConversions.DbToPower(-20));
            Check.Equal(0.01, LevelConversions.DbToAmplitude(-40));
            // .NET Framework's double.Parse is not correctly rounded ("1e-163" is an ulp off), so it is no reference there;
            // SignalReview262Tests grades every decade against exact arithmetic on both runtimes.
            if (typeof(object).Assembly.GetName().Name == "mscorlib") return;
            for (int q = -307; q <= 308; q++)
            {
                double expected = double.Parse("1e" + q.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
                Check.Equal(expected, LevelConversions.DbToPower(10.0 * q), $"{10 * q} dB of power");
                Check.Equal(expected, LevelConversions.DbToAmplitude(20.0 * q), $"{20 * q} dB of amplitude");
            }
        }
    }
}
