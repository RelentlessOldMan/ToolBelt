using System;
using System.Numerics;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    /// <summary>Regressions from review round 329 (signal analysis, twentieth pass): each test failed before its fix.</summary>
    public sealed class SignalReview329Tests
    {
        // Past the three points the height's correction, ¼·(left − right)·offset, overflowed though the height did not:
        // (1.87e307, 3.97e307, 6.18e307) gave −∞ for −1.69e308. Graded against the exact vertex height,
        // c − (l − r)² / (8·(l − 2c + r)), in integers (doubles this large are integers), over random triples near the top of
        // the range, many of them with the vertex outside the three points.
        public void Parabolic_HeightInRange_IsFiniteAndClose()
        {
            var (o0, p0) = PeakInterpolation.Parabolic(1.866254909201313E+307, 3.966736266125595E+307, 6.178713684850991E+307);
            Check.True(!double.IsInfinity(p0) && p0 < -1.68e308 && p0 > -1.69e308, "reviewer's triple: " + p0);
            Check.True(o0 < -19 && o0 > -20, "reviewer's offset: " + o0);
            var rng = new Random(3291);
            int graded = 0, outside = 0;
            for (int trial = 0; trial < 200000; trial++)
            {
                double l = Big(rng), r = Big(rng);
                double c = rng.Next(2) == 0 ? Big(rng) : l / 2 + r / 2 + (rng.NextDouble() - 0.5) * Math.Pow(2, -rng.Next(1, 30)) * double.MaxValue;
                if (Math.Abs(c) < 1e300 || double.IsInfinity(c)) continue;
                BigInteger L = new BigInteger(l), C = new BigInteger(c), R = new BigInteger(r);
                BigInteger d8 = 8 * (L - 2 * C + R), diff2 = (L - R) * (L - R);
                if (d8.IsZero) continue;
                BigInteger num = C * d8 - diff2;   // exact height · d8
                var (offset, peak) = PeakInterpolation.Parabolic(l, c, r);
                // Only heights clearly inside the range are graded.
                if (BigInteger.Abs(num) * 1_000_000_000 >= BigInteger.Abs(d8) * new BigInteger(double.MaxValue) * 999_999_999) continue;
                graded++;
                if (Math.Abs(offset) > 1) outside++;
                Check.True(!double.IsInfinity(peak) && !double.IsNaN(peak), $"({l:R}, {c:R}, {r:R}) gave {peak:R}");
                // Within 1e-12 of the larger of the two terms, the rounding of c − correction.
                BigInteger err = BigInteger.Abs(new BigInteger(peak) * d8 - num) * 1_000_000_000_000;
                Check.True(err <= BigInteger.Abs(C * d8) + diff2, $"({l:R}, {c:R}, {r:R}) gave {peak:R}");
            }
            Check.True(graded > 50000 && outside > 5000, $"graded {graded}, outside {outside}");
        }

        private static double Big(Random rng) => (rng.Next(2) == 0 ? -1 : 1) * double.MaxValue * Math.Pow(2, -rng.Next(0, 8)) * rng.NextDouble();
    }
}
