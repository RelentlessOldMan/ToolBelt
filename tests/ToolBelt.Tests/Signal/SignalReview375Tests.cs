using System;
using System.Diagnostics;
using System.Numerics;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 375 (Signal analysis, thirty-seventh pass). Each test failed before its fix, or guards a new
    // path against an exact reference.
    public sealed class SignalReview375Tests
    {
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

        // num/den units of 2^-1074 (den > 0) rounded once to the nearest double, ties to even: to whole units of 2^p, p the
        // larger of 0 and the leading bit's place less 52.
        private static double Nearest(BigInteger num, BigInteger den)
        {
            if (num.IsZero) return 0;
            BigInteger n = BigInteger.Abs(num);
            int lead = (int)(BigInteger.Log(n, 2) - BigInteger.Log(den, 2)) + 2;   // a little above floor(log2(n/den))
            while (lead > 0 ? n < den << lead : (n << -lead) < den) lead--;          // now 2^lead ≤ n/den
            int p = Math.Max(0, lead - 52);
            BigInteger unit = den << p, q = BigInteger.DivRem(n, unit, out BigInteger rem);
            int cmp = (rem * 2).CompareTo(unit);
            if (cmp > 0 || (cmp == 0 && !q.IsEven)) q++;
            double r = Scale((double)q, p - 1074);
            return num.Sign < 0 ? -r : r;
        }

        // m·2^e for a whole m < 2^54 that is exact there.
        private static double Scale(double m, int e)
        {
            while (e > 1000) { m *= Math.Pow(2, 1000); e -= 1000; }
            while (e < -1000) { m *= Math.Pow(2, -1000); e += 1000; }   // exact: the result is on the double grid
            return m * Math.Pow(2, e);
        }

        private static void Same(double got, double want, string what)
        {
            if (BitConverter.DoubleToInt64Bits(got) != BitConverter.DoubleToInt64Bits(want))
                throw new CheckFailedException(what + ": " + got.ToString("R") + " for " + want.ToString("R"));
        }

        // a + (b − a)·w/t exactly, rounded once: [a·(t − w) + b·w]/t in units.
        // An exact 0 is −0 only between two −0 samples, as a sum.
        private static double Interpolate(double a, double b, BigInteger w, BigInteger t)
        {
            BigInteger num = Units(a) * (t - w) + Units(b) * w;
            return num.IsZero ? (a == 0 && b == 0 ? a + b : 0.0) : Nearest(num, t);
        }

        // ---------- Resample rounds once ----------

        // Output i of Linear is at i·(L − 1)/(N − 1) input samples, rounded once.
        private static double[] LinearReference(double[] x, int length)
        {
            var r = new double[length];
            for (int i = 0; i < length; i++)
            {
                if (x.Length == 1 || length == 1) { r[i] = x[0]; continue; }
                long num = (long)i * (x.Length - 1), den = length - 1, lo = num / den, w = num - lo * den;
                r[i] = lo >= x.Length - 1 ? x[x.Length - 1] : w == 0 ? x[lo] : Interpolate(x[lo], x[lo + 1], w, den);
            }
            return r;
        }

        // Output i of ToRate is at i·s/t input samples, the rates as integers over a common power of two.
        private static double[] ToRateReference(double[] x, double s, double t, int length)
        {
            var (ms, es) = Decompose(s);
            var (mt, et) = Decompose(t);
            int f = Math.Min(es, et);
            BigInteger bs = new BigInteger(ms) << (es - f), bt = new BigInteger(mt) << (et - f);
            var r = new double[length];
            for (int i = 0; i < length; i++)
            {
                BigInteger lo = BigInteger.DivRem(i * bs, bt, out BigInteger w);
                r[i] = lo >= x.Length - 1 ? x[x.Length - 1] : w.IsZero ? x[(int)lo] : Interpolate(x[(int)lo], x[(int)lo + 1], w, bt);
            }
            return r;
        }

        private static double Draw(Random rng)
        {
            switch (rng.Next(9))
            {
                case 0: return rng.Next(-5, 6);
                case 1: return (rng.NextDouble() - 0.5) * Math.Pow(2, rng.Next(-60, 60));
                case 2: return (rng.NextDouble() - 0.5) * Math.Pow(2, rng.Next(-1074, -1000));
                case 3: return (rng.NextDouble() - 0.5) * double.MaxValue;
                case 4: return BitConverter.Int64BitsToDouble(rng.Next(1, 1 << 20)) * (rng.Next(2) == 0 ? 1 : -1);
                case 5: return 0.1 * rng.Next(-9, 10);
                case 6: return rng.NextDouble() * Math.Pow(2, rng.Next(-1022, 1023)) * (rng.Next(2) == 0 ? 1 : -1);
                case 7: return -0.0;
                default: return 1 + rng.Next(4) * Math.Pow(2, -52);
            }
        }

        // A record whose neighbours often nearly cancel between them, ties and zero crossings included.
        private static double[] Record(Random rng, int n)
        {
            var x = new double[n];
            for (int i = 0; i < n; i++)
            {
                x[i] = Draw(rng);
                if (i > 0 && rng.Next(3) == 0) x[i] = -x[i - 1] * (rng.Next(1, 8) / (double)rng.Next(1, 8));
                if (i > 0 && rng.Next(5) == 0)
                    x[i] = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(x[i - 1]) + rng.Next(-3, 4));
                if (double.IsNaN(x[i]) || double.IsInfinity(x[i])) x[i] = 1;
            }
            return x;
        }

        // a + (b − a)·t rounded f, the product and the sum: an ulp off for about one output in five, and near a zero crossing
        // off by more than the value (round 374, R374-1).
        public void Linear_RoundsOnce()
        {
            Same(Resample.Linear(new[] { 0.1, -0.5 }, 7)[1], Interpolate(0.1, -0.5, 1, 6), "Linear([0.1, −0.5], 7)[1]");
            Check.True(Math.Abs(Resample.Linear(new[] { 0.1, -0.5 }, 7)[1] - 4.6259292692714852E-18) < 1E-33, "near 4.63e-18");
            double[] four = Resample.Linear(new[] { 1.0, -1 }, 4);
            Same(four[1], 1.0 / 3, "[1, −1] to 4, point 1");
            Same(four[2], -1.0 / 3, "[1, −1] to 4, point 2");
            var rng = new Random(3751);
            for (int trial = 0; trial < 4000; trial++)
            {
                double[] x = Record(rng, 2 + rng.Next(6));
                int length = 2 + rng.Next(rng.Next(2) == 0 ? 12 : 200);
                double[] got = Resample.Linear(x, length), want = LinearReference(x, length);
                for (int k = 0; k < length; k++) Same(got[k], want[k], "trial " + trial + ", point " + k);
            }
        }

        public void ToRate_RoundsOnce()
        {
            var rng = new Random(3752);
            double[] rates = { 1, 3, 7, 23, 44100, 48000, 0.1, 0.3, 1e-300, 1e300, 4.9406564584124654E-324, double.MaxValue };
            for (int trial = 0; trial < 4000; trial++)
            {
                double[] x = Record(rng, 2 + rng.Next(6));
                double s, t;
                if (rng.Next(2) == 0) { s = rates[rng.Next(rates.Length)]; t = s * (rng.Next(1, 40) / (double)rng.Next(1, 40)); }
                else { s = Math.Exp(rng.NextDouble() * 20 - 10); t = s * Math.Exp(rng.NextDouble() * 5 - 1); }
                if (!(t > 0) || double.IsInfinity(t)) continue;
                double[] got;
                try { got = Resample.ToRate(x, s, t); }
                catch (ArgumentOutOfRangeException) { continue; }
                double[] want = ToRateReference(x, s, t, got.Length);
                for (int k = 0; k < got.Length; k++) Same(got[k], want[k], "trial " + trial + " (" + s.ToString("R") + " to " + t.ToString("R") + "), point " + k);
            }
        }

        // Records on a grid (NextDouble's 2^-53) at 44100 to 48000 Hz land exactly between two doubles about one output in
        // 18, by a fraction like 41/80 that is not exact in binary: each must go to even.
        public void ToRate_ExactTies_GoToEven()
        {
            var rng = new Random(3753);
            foreach (var (s, t) in new[] { (44100.0, 48000.0), (48000.0, 44100.0), (8000.0, 44100.0), (3.0, 7.0), (0.3, 1.0), (1.0, 80.0) })
            {
                var x = new double[400];
                for (int i = 0; i < x.Length; i++) x[i] = rng.NextDouble() - 0.5;
                double[] got = Resample.ToRate(x, s, t), want = ToRateReference(x, s, t, got.Length);
                for (int k = 0; k < got.Length; k++) Same(got[k], want[k], s + " to " + t + " Hz, point " + k);
            }
            for (int length = 3; length < 200; length += 7)
            {
                var x = new double[1 + rng.Next(20)];
                for (int i = 0; i < x.Length; i++) x[i] = (rng.NextDouble() - 0.5) * Math.Pow(2, rng.Next(-8, 8));
                double[] got = Resample.Linear(x, length), want = LinearReference(x, length);
                for (int k = 0; k < length; k++) Same(got[k], want[k], "Linear to " + length + ", point " + k);
            }
        }

        // Results a quarter of 2^-1074 from 0, by a product that rounds to cancel the first end exactly, come out as a zero
        // of the value's sign: Linear at 3/4 between a = (1 ∓ 3D)/4 units and a + D, for odd D near 2^53.
        public void Linear_CancellingToAQuarterUnit_KeepsTheSign()
        {
            int checkedZeros = 0;
            for (long d = (1L << 53) - 4001; d < (1L << 53) + 4001; d += 2)
                foreach (int side in new[] { 1, -1 })
                    foreach (long sd in new[] { d, -d })
                    {
                        if (((3 * sd - side) & 3) != 0) continue;            // A = −(3D − side)/4 must be whole
                        long a = -(3 * sd - side) / 4, b = a + sd;
                        if (Math.Abs(a) >= 1L << 53 || Math.Abs(b) >= 1L << 53) continue;
                        double x0 = a * double.Epsilon, x1 = b * double.Epsilon;
                        double[] x = { x0, x1 };
                        double got = Resample.Linear(x, 5)[3], want = LinearReference(x, 5)[3];
                        Same(got, want, a + ", " + b + " units at 3/4");
                        Same(Resample.ToRate(x, 1, 4)[3], want, a + ", " + b + " units, 1 to 4 Hz, point 3");
                        if (want == 0) checkedZeros++;
                    }
            Check.True(checkedZeros > 1000, "signed zeros checked: " + checkedZeros);
        }

        // A tie between two doubles, and results on the subnormal grid, near 2^-1022 and near double.MaxValue.
        public void Resample_EdgesOfTheRange_RoundOnce()
        {
            double one = 1, next = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(1.0) + 1);
            Same(Resample.Linear(new[] { one, next }, 3)[1], one, "a tie goes to even");
            double odd = next, odd2 = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(1.0) + 2);
            Same(Resample.Linear(new[] { odd, odd2 }, 3)[1], odd2, "a tie goes to even, up");
            double e = double.Epsilon, min = 2.2250738585072014E-308;
            var cases = new[]
            {
                new[] { e, 2 * e }, new[] { -e, 2 * e }, new[] { min, -min }, new[] { min - e, min + e }, new[] { 3 * e, -min },
                new[] { double.MaxValue, -double.MaxValue }, new[] { double.MaxValue, double.MaxValue * 0.5 },
                new[] { double.MaxValue, e }, new[] { -e, double.MaxValue }, new[] { 1e-300, -1e-310 },
            };
            foreach (var x in cases)
                for (int length = 3; length < 40; length++)
                {
                    double[] got = Resample.Linear(x, length), want = LinearReference(x, length);
                    for (int k = 0; k < length; k++) Same(got[k], want[k], x[0].ToString("R") + ", " + x[1].ToString("R") + " to " + length + ", point " + k);
                    got = Resample.ToRate(x, 7, length);
                    want = ToRateReference(x, 7, length, got.Length);
                    for (int k = 0; k < got.Length; k++) Same(got[k], want[k], x[0].ToString("R") + ", " + x[1].ToString("R") + " 7 to " + length + " Hz, point " + k);
                }
        }
    }
}
