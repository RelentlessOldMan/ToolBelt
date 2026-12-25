using System;
using System.Numerics;
using System.Reflection;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 386 (Signal analysis, forty-eighth pass): plain Math.Round on .NET Framework, which
    // gives 0 for 0.5000000000000001 (R374-3), and FIR taps next to a sinc zero.
    public sealed class SignalReview386Tests
    {
        // sinc(c·m) for a double c > 0 and a whole m, from c·m reduced exactly in integers: sin(π·c·m) = ±sin(π·r) for the
        // remainder r off the nearest whole number. Sinc is even, so it works with |m|.
        private static double SincRef(double c, int m)
        {
            if (m == 0) return 1;
            m = Math.Abs(m);
            long bits = BitConverter.DoubleToInt64Bits(c);
            int e = (int)((bits >> 52) & 0x7FF);
            long mant = (bits & 0xFFFFFFFFFFFFFL) | (1L << 52);
            int shift = 1075 - e;                                        // c = mant·2^-shift
            var product = new BigInteger(mant) * m;
            var one = BigInteger.One << shift;
            var k = BigInteger.Divide(product + (one >> 1), one);        // nearest whole number (product > 0)
            double r = (double)(product - k * one) * Math.Pow(2, -shift);
            double s = Math.Sin(Math.PI * r) / (Math.PI * (c * m));
            return k.IsEven ? s : -s;
        }

        // R386-1: a tap next to a sinc zero (the cutoff times its offset near a whole number) took sin(π·c·m) with π·c·m
        // rounded: next to the zero most of the small sine was the rounding, and LowPass(5, 0.25000000000000006, 1)'s end
        // taps were 10% off (-1.1554e-17 for -1.0526e-17). Graded against sinc reduced exactly, over random cutoffs within
        // a few ulps of k/m.
        public void FirLowPass_TapsNextToASincZero_AreAccurate()
        {
            var random = new Random(3861);
            for (int trial = 0; trial < 2000; trial++)
            {
                int m = random.Next(1, 40), half = m + random.Next(0, 4);
                int k = random.Next(1, m * 2);                           // c = k/m under 2 … kept under 1 below
                double c = (double)k / m;
                if (!(c < 1)) continue;
                c = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(c) + random.Next(-6, 7));
                var f = FirFilter.LowPass(2 * half + 1, c * 0.5, 1, FirWindow.Rectangular);
                double centre = f.Taps[half];
                for (int n = 0; n <= 2 * half; n++)
                {
                    double expected = SincRef(c, n - half), actual = f.Taps[n] / centre;
                    if (!(Math.Abs(actual - expected) <= 1e-15 * Math.Abs(expected)))
                        throw new CheckFailedException("c = " + c.ToString("R") + ", m = " + (n - half) + ": " + actual.ToString("R") + " for " + expected.ToString("R"));
                }
            }
        }

        // c·m as k + r for c > 0 and m ≥ 0, k the nearest whole number, from the exact product in integers.
        private static double Remainder(BigInteger product, int shift, out BigInteger k)
        {
            var one = BigInteger.One << shift;
            k = BigInteger.Divide(product + (one >> 1), one);
            return (double)(product - k * one) * Math.Pow(2, -shift);
        }

        private static BigInteger Scaled(double v, int shift)          // v·2^shift, exact (v > 0, shift ≥ v's own)
        {
            long bits = BitConverter.DoubleToInt64Bits(v);
            int e = (int)((bits >> 52) & 0x7FF);
            return new BigInteger((bits & 0xFFFFFFFFFFFFFL) | (1L << 52)) << (shift - (1075 - e));
        }

        // R386-1, the band route: a band-pass tap is cos(π·m·(lo + hi)/2)·sinc(m·(hi − lo)/2), and the sinc took
        // m·(hi − lo)/2 rounded. Graded against both reduced exactly, over random bands whose width times m/2 is within a few ulps of a whole number.
        public void FirBandPass_TapsNextToASincZero_AreAccurate()
        {
            var random = new Random(3862);
            int checkedTaps = 0;
            for (int trial = 0; trial < 2000; trial++)
            {
                int m = random.Next(2, 40), half = m + random.Next(0, 4);
                int j = random.Next(1, m);
                double target = 2.0 * j / m;
                double lo = random.NextDouble() * (1 - target);
                double hi = lo + target;
                if (!(lo > 0 && hi < 1)) continue;
                hi = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(hi) + random.Next(-6, 7));
                var f = FirFilter.BandPass(2 * half + 1, lo, hi, 2, FirWindow.Rectangular);
                double centre = f.Taps[half], width = hi - lo;
                int shift = Math.Max(1075 - (int)((BitConverter.DoubleToInt64Bits(lo) >> 52) & 0x7FF), 1075 - (int)((BitConverter.DoubleToInt64Bits(hi) >> 52) & 0x7FF));
                for (int n = 0; n <= 2 * half; n++)
                {
                    int a = Math.Abs(n - half);
                    double expected = 1;
                    if (a != 0)
                    {
                        // cos(π·x) = sin(π·(x + 1/2)), x = a·(lo + hi)/2: the remainder off a whole number, exact before it is
                        // rounded, so a cosine near its zero keeps its digits
                        double r = Remainder((Scaled(lo, shift) + Scaled(hi, shift)) * a + (BigInteger.One << shift), shift + 1, out BigInteger k);
                        double cos = Math.Sin(Math.PI * r);
                        expected = (k.IsEven ? cos : -cos) * SincRef(width * 0.5, a);
                    }
                    double actual = f.Taps[n] / centre;
                    if (!(Math.Abs(actual - expected) <= 3e-15 * Math.Abs(expected)))
                        throw new CheckFailedException("lo = " + lo.ToString("R") + ", hi = " + hi.ToString("R") + ", m = " + (n - half) + ": " + actual.ToString("R") + " for " + expected.ToString("R"));
                    checkedTaps++;
                }
            }
            Check.True(checkedTaps > 20000);
        }

        // R374-3: Spectrum's subnormal amplitude rounded |z|/divisor with plain Math.Round, which on .NET Framework gives 0
        // for 0.5000000000000001: one unit of 2^-1074 over 1.9999999999999996 came out 0 instead of 2^-1074. Reached
        // through the private method (from the public API it needs a 2^27-bin spectrum).
        public void Spectrum_SubnormalAmplitude_JustOverHalfAUnit_RoundsUp()
        {
            var method = typeof(Spectrum).GetMethod("SubnormalAmplitude", BindingFlags.NonPublic | BindingFlags.Static)!;
            double divisor = 1.9999999999999996;
            double re = 2.0501330894674953E-143;                         // 2^-474: one unit, 2^600 up
            Check.Equal(0.5000000000000001, 1 / divisor);
            Check.Equal(double.Epsilon, (double)method.Invoke(null, new object[] { re, 0.0, divisor, 1 / divisor })!);
            Check.Equal(double.Epsilon, (double)method.Invoke(null, new object[] { 0.0, -re, divisor, 1 / divisor })!);
        }
    }
}
