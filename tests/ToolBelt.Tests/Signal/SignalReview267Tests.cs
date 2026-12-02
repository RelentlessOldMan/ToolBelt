using System;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    /// <summary>Regressions from review round 267 (signal analysis, nineteenth pass): each test failed before its fix.</summary>
    public sealed class SignalReview267Tests
    {
        // The exact mean truncated its quotient with no sticky bit: a block cancelling to 2^-52 over a factor near 2^22
        // landed on a false tie and rounded to even, 1 ulp low (7.105811639894487E-23 for 7.105811639894488E-23).
        // The reference 2^-52 / c is one IEEE division, so correctly rounded.
        public void Decimate_BlockCancellingToATinySum_RoundsItsMeanOnce()
        {
            var rng = new Random(267);
            var factors = new[] { 3124831, 7879695 };
            foreach (int c in factors)
                Check.Equal(Math.Pow(2, -52) / c, Mean(c), "factor " + c);
            for (int trial = 0; trial < 12; trial++)
            {
                int c = (1 << 21) + rng.Next(1 << 23);
                Check.Equal(Math.Pow(2, -52) / c, Mean(c), "factor " + c);
            }
        }

        private static double Mean(int c)
        {
            var samples = new double[c];
            samples[0] = 1 + Math.Pow(2, -52);
            samples[1] = -1;
            double[] r = Resample.Decimate(samples, c);
            Check.Equal(1, r.Length);
            return r[0];
        }
    }
}
