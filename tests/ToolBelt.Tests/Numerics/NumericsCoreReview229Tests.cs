using System;
using System.Numerics;
using ToolBelt.Numerics;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Numerics
{
    /// <summary>
    /// Review round 229 (Numerics core, fourteenth pass): a cubic's exact double root split in two and its
    /// three close roots found as one, RunningStatistics' mean losing what cancelling samples leave, and MinMaxScaler.Scale
    /// taking infinite data bounds.
    /// </summary>
    public sealed class NumericsCoreReview229Tests
    {
        private static void Near(double expected, double actual, double tol, string what)
            => Check.True(Math.Abs(actual - expected) <= tol * Math.Max(1, Math.Abs(expected)), $"{what}: expected {expected:R}, got {actual:R}");

        // lead·(x − a)²(x − s), coefficients in ascending order; exact while they stay below 2^53.
        private static Polynomial DoubleRoot(long lead, long a, long s)
            => new Polynomial(-lead * a * a * s, lead * (a * a + 2 * a * s), -lead * (2 * a + s), lead);

        public void RealRoots_ExactDoubleRoot_IsOneRoot()
        {
            // The cubic discriminant rounded either side of its tolerance, so a double root came back as two:
            // 48(x − 10)²(x − 31/3) gave 9.9999987, 10.0000014, 10.333. It is decided exactly now, and each root rounded once.
            var cases = new (Polynomial P, double Double, double Simple)[]
            {
                (new Polynomial(-49600, 14720, -1456, 48), 10, 31.0 / 3),
                (DoubleRoot(1, 641, 649), 641, 649),
                (DoubleRoot(1, 85040, 86403), 85040, 86403),
                (DoubleRoot(1, -340, -341), -340, -341),
            };
            foreach (var (p, dbl, simple) in cases)
            {
                double[] r = p.RealRoots();
                Check.Equal(2, r.Length);
                Check.Equal(Math.Min(dbl, simple), r[0]);
                Check.Equal(Math.Max(dbl, simple), r[1]);
            }
            Check.Equal(1, new Polynomial(-27, 27, -9, 1).RealRoots().Length);       // (x − 3)³
            Check.Equal(3.0, new Polynomial(-27, 27, -9, 1).RealRoots()[0]);

            var rng = new Random(2291);
            int wrong = 0;
            for (int t = 0; t < 20000; t++)
            {
                long m = new long[] { 10, 1000, 100000 }[rng.Next(3)];
                long a = rng.Next(-(int)m, (int)m + 1), s = rng.Next(-(int)m, (int)m + 1);
                long lead = new long[] { 1, 3, 7, 48 }[rng.Next(4)];
                if (a == s || Math.Abs((double)lead * a * a * s) > 9e15 || Math.Abs((double)lead * (a * a + 2 * a * s)) > 9e15) continue;
                double[] r = DoubleRoot(lead, a, s).RealRoots();
                if (r.Length != 2 || r[0] != Math.Min(a, s) || r[1] != Math.Max(a, s)) wrong++;
            }
            Check.Equal(0, wrong);
        }

        public void RealRoots_CloseDistinctRoots_AreAllFound()
        {
            // Three exact integer roots, two of them adjacent: near 1e5 the cubic gave one or two of them
            // ((x + 50249)(x + 50248)(x + 50244) gave −50247). With a positive exact discriminant the three are bisected
            // between the turning points on the exact sign of the cubic, each rounded once.
            double[] r0 = Triple(-50249, -50248, -50244).RealRoots();
            Check.Equal(3, r0.Length);
            Check.Equal(-50249.0, r0[0]);
            Check.Equal(-50248.0, r0[1]);
            Check.Equal(-50244.0, r0[2]);

            // Two estimates near 202867 and 202868 both refined to 202868: the refined roots must come out distinct.
            double[] r1 = new Polynomial(-8348954223822940, 123464653331, -608600, 1).RealRoots();
            Check.Equal(3, r1.Length);
            Check.Equal(202865.0, r1[0]);
            Check.Equal(202867.0, r1[1]);
            Check.Equal(202868.0, r1[2]);

            // (x ∓ 1)(2^51x² − 2^51 − 1): a root at ±1 and one just inside 1 + 2^-52 of the same sign, with the turning
            // point between them rounding to ±1; the second root was lost. The expected roots are mpmath's.
            double k = Math.Pow(2, 51);
            double[] r2 = new Polynomial(k + 1, -(k + 1), -k, k).RealRoots();
            Check.Equal(3, r2.Length, string.Join(", ", r2));
            Check.Equal(-1.0000000000000002, r2[0]);
            Check.Equal(1.0, r2[1]);
            Check.Equal(1.0000000000000002, r2[2]);
            double[] r3 = new Polynomial(-(k + 1), -(k + 1), k, k).RealRoots();
            Check.Equal(3, r3.Length, string.Join(", ", r3));
            Check.Equal(-1.0000000000000002, r3[0]);
            Check.Equal(-1.0, r3[1]);
            Check.Equal(1.0000000000000002, r3[2]);

            var rng = new Random(2292);
            int wrong = 0;
            for (int t = 0; t < 20000; t++)
            {
                long m = new long[] { 10, 1000, 100000 }[rng.Next(3)];
                long a = rng.Next(-(int)m, (int)m), s = rng.Next(-(int)m, (int)m + 1);
                long b = a + 1;
                if (s == a || s == b || Math.Abs((double)a * b * s) > 9e15) continue;
                double[] r = Triple(a, b, s).RealRoots();
                double[] want = { a, b, s };
                Array.Sort(want);
                if (r.Length != 3) { wrong++; continue; }
                for (int i = 0; i < 3; i++)
                    if (Math.Abs(r[i] - want[i]) > 1e-9 * Math.Max(1, Math.Abs(want[i]))) wrong++;
            }
            Check.Equal(0, wrong);

            // Close roots from rounded coefficients: the stored cubic still has three real roots, 1e-5 apart.
            for (int t = 0; t < 5000; t++)
            {
                double c = (rng.NextDouble() + 0.5) * Math.Pow(10, rng.Next(-3, 4));
                double x1 = c, x2 = c * (1 + 1e-5), x3 = c * (rng.NextDouble() * 4 - 2);
                var p = new Polynomial(-x1 * x2 * x3, x1 * x2 + x1 * x3 + x2 * x3, -(x1 + x2 + x3), 1);
                double[] r = p.RealRoots();
                Check.Equal(3, r.Length, $"roots {x1:R}, {x2:R}, {x3:R}");
            }
        }

        public void RealRoots_RationalRoots_AreRoundedOnce()
        {
            // Roots p/q of exact integer cubics against p / (double)q, which IEEE division rounds once: a double root and its
            // simple root, three distinct roots, and a single real root next to a complex pair.
            var rng = new Random(2294);
            int wrong = 0;
            for (int t = 0; t < 20000; t++)
            {
                long q = new long[] { 3, 7, 11 }[rng.Next(3)];
                long p = rng.Next(-300000, 300001), r = rng.Next(-3000, 3001), k = rng.Next(1, 3000);
                if (p % q == 0) continue;
                // (qx − p)²(x − r): the double root p/q.
                var dbl = new Polynomial(-p * p * r, p * p + 2 * p * q * r, -(2 * p * q + q * q * r), q * q);
                double[] d = dbl.RealRoots();
                double[] wantD = { p / (double)q, r };
                Array.Sort(wantD);
                if (d.Length != 2 || d[0] != wantD[0] || d[1] != wantD[1]) wrong++;
                // (qx − p)(x − r)(x − r − 1): three distinct roots.
                long r1 = r + 1;
                var three = new Polynomial(-p * r * r1, q * r * r1 + p * (r + r1), -(q * (r + r1) + p), q);
                double[] s = three.RealRoots();
                double[] wantS = { p / (double)q, r, r1 };
                Array.Sort(wantS);
                if (s.Length != 3 || s[0] != wantS[0] || s[1] != wantS[1] || s[2] != wantS[2]) wrong++;
                // (qx − p)(x² + k): one real root.
                double[] o = new Polynomial(-p * k, q * k, -p, q).RealRoots();
                if (o.Length != 1 || o[0] != p / (double)q) wrong++;
            }
            Check.Equal(0, wrong);
        }

        private const double MaxValue = double.MaxValue;

        private static double Pow2(int k) => Math.Pow(2, k);

        // 2^-1000x³ − double.MaxValue·2^-1000x² − k·2^971·double.MaxValue·2^-1000x + 1: a root about k ulps of
        // double.MaxValue past it.
        private static double[] Past(double k)
        {
            double a = Pow2(-1000), b = -MaxValue * a;
            return new[] { 1.0, -k * Pow2(971) * -b, b, a };
        }

        public void RealRoots_ExtremeCoefficients_MatchMpmath()
        {
            // Turning points past the double range lost roots (1e-300x³ − 1e300x² + 1 gave 0 and ∞), a cubic with one real root
            // gave two (1e-306x³ − 6x² + 11x − 6 gave 0.917 too), and the roots beside an overflowing one were left unrefined.
            // The expected roots are mpmath's at 4000 bits, rounded once; a root past the overflow threshold is ±∞.
            var cases = new (double[] Coefficients, double[] Roots)[]
            {
                (new[] { 1, 0, -1e300, 1e-300 }, new[] { -1e-150, 1e-150, double.PositiveInfinity }),
                (new[] { -1, 0, 1e300, -1e-300 }, new[] { -1e-150, 1e-150, double.PositiveInfinity }),
                (new[] { 1, 0, -1, 1e-308 }, new[] { -1.0, 1.0, 1e308 }),
                (new[] { -1e-300, 0, 1, -1e-300 }, new[] { -1e-150, 1e-150, 9.999999999999999e299 }),
                (new[] { -6, 11, -6, 1e-306 }, new[] { 6e306 }),
                (new[] { -2e290, 2.9999999999999997e290, -1e290, 1e-20 }, new[] { 1.0000000000000004, 1.999999999999999, double.PositiveInfinity }),
                (new[] { 2e290, 3e290, 1e290, -1e-20 }, new[] { -1.9999999999999996, -1.0000000000000002, double.PositiveInfinity }),
                (new[] { 0, -1, 1, double.Epsilon }, new[] { double.NegativeInfinity, 0, 1.0 }),
                // An estimate of two roots for three: −1.04e-168 and 1.04e-168 came out as 0.
                (new[] { 9.555536445488937E-232, 0, -8.81745138849013E+104, -0.0006267215097913153 },
                    new[] { -1.4069169879658592E+108, -1.0410126324647493E-168, 1.0410126324647493E-168 }),
                // (x² − 1)(x ∓ double.MaxValue) scaled by 2^-30: the root at ±double.MaxValue is not an overflow.
                (new[] { MaxValue * Pow2(-30), -Pow2(-30), -MaxValue * Pow2(-30), Pow2(-30) }, new[] { -1.0, 1.0, MaxValue }),
                (new[] { -MaxValue * Pow2(-30), -Pow2(-30), MaxValue * Pow2(-30), Pow2(-30) }, new[] { -MaxValue, -1.0, 1.0 }),
                // A root half an ulp (k = 0.5) or 0.6 ulps past double.MaxValue: the first rounds to it, the second overflows.
                (Past(0.5), new[] { -9.979201547673598e+291, 5.972887158420602e-300, MaxValue }),
                (Past(0.6), new[] { -1.1975041857208316e+292, 4.9774059653505016e-300, double.PositiveInfinity }),
                // (2^100x − 3·2^-975)(x² + 1) and (2^100x − 2^-975)(x² + 1): roots at 1.5ε and 0.5ε, ties that round to even.
                (new[] { -3 * Pow2(-975), Pow2(100), -3 * Pow2(-975), Pow2(100) }, new[] { 2 * double.Epsilon }),
                (new[] { -Pow2(-975), Pow2(100), -Pow2(-975), Pow2(100) }, new[] { 0.0 }),
            };
            foreach (var (c, want) in cases)
            {
                double[] r = new Polynomial(c).RealRoots();
                Check.Equal(want.Length, r.Length, string.Join(", ", r));
                for (int i = 0; i < want.Length; i++) Check.Equal(want[i], r[i]);
            }
        }

        // (x − r1)(x − r2)(x − r3), exact while the coefficients stay below 2^53.
        private static Polynomial Triple(long r1, long r2, long r3)
            => new Polynomial(-r1 * r2 * r3, r1 * r2 + r1 * r3 + r2 * r3, -(r1 + r2 + r3), 1);
        public void RunningStatistics_Mean_KeepsWhatCancellingSamplesLeave()
        {
            // Welford's mean lost everything to cancellation, though Sum kept it.
            Check.Equal(61.0 / 3, Mean(1e308, 61, -1e308));
            Check.Equal(1e-300 / 3, Mean(1, 1e-300, -1));
            Check.Equal(0.0, Mean(1e308, -1e308));

            // Differential: the mean against the exact ratio, over samples mixing huge, ordinary and tiny magnitudes.
            var rng = new Random(2293);
            for (int t = 0; t < 3000; t++)
            {
                int n = rng.Next(1, 12);
                var x = new double[n];
                for (int i = 0; i < n; i++)
                {
                    double m = rng.NextDouble() * 2 - 1;
                    x[i] = m * Math.Pow(2, rng.Next(4) switch { 0 => rng.Next(900, 1024), 1 => rng.Next(-60, 60), 2 => rng.Next(-1074, -900), _ => rng.Next(-1022, 1024) });
                    if (rng.Next(4) == 0 && i > 0) x[i] = -x[rng.Next(i)];
                }
                double got = Mean(x);
                Check.True(IsNearest(got, x), $"trial {t}: {got:R} is not the rounded mean of [{string.Join(", ", Array.ConvertAll(x, v => v.ToString("R")))}]");
            }
        }

        private static double Mean(params double[] x)
        {
            var s = new RunningStatistics();
            s.PushRange(x);
            return s.Mean;
        }

        // x = m·2^e exactly.
        private static void Split(double x, out BigInteger m, out int e)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int be = (int)((bits >> 52) & 0x7FF);
            long f = bits & 0xFFFFFFFFFFFFFL;
            if (be == 0) be = 1; else f |= 1L << 52;
            e = be - 1075;
            m = bits < 0 ? -f : f;
        }

        // |r·n − Σx| in units of 2^-1074 (every double is a multiple of it).
        private static BigInteger Distance(double r, BigInteger sum, int n)
        {
            Split(r, out BigInteger m, out int e);
            return BigInteger.Abs(m * n * BigInteger.Pow(2, e + 1074) - sum);
        }

        private static double Next(double r, int dir)
        {
            if (r == 0) return dir * double.Epsilon;
            long bits = BitConverter.DoubleToInt64Bits(r);
            return BitConverter.Int64BitsToDouble((r > 0) == (dir > 0) ? bits + 1 : bits - 1);
        }

        // No double is nearer the exact mean than r.
        private static bool IsNearest(double r, double[] x)
        {
            if (double.IsNaN(r) || double.IsInfinity(r)) return false;
            BigInteger sum = BigInteger.Zero;
            foreach (double v in x)
            {
                Split(v, out BigInteger m, out int e);
                sum += m * BigInteger.Pow(2, e + 1074);
            }
            BigInteger d = Distance(r, sum, x.Length);
            foreach (int dir in new[] { -1, 1 })
            {
                double o = Next(r, dir);
                if (!double.IsInfinity(o) && Distance(o, sum, x.Length) < d) return false;
            }
            return true;
        }

        public void MinMaxScaler_InfiniteDataBounds_Throw()
        {
            // 5 of [−∞, 10] gave NaN and of [0, ∞] gave 0, where a NaN bound throws.
            Check.Equal("dataMin", Check.Throws<ArgumentOutOfRangeException>(() => MinMaxScaler.Scale(5, double.NegativeInfinity, 10, 0, 1)).ParamName);
            Check.Equal("dataMin", Check.Throws<ArgumentOutOfRangeException>(() => MinMaxScaler.Scale(5, double.PositiveInfinity, 10, 0, 1)).ParamName);
            Check.Equal("dataMax", Check.Throws<ArgumentOutOfRangeException>(() => MinMaxScaler.Scale(5, 0, double.PositiveInfinity, 0, 1)).ParamName);
            Check.Equal("dataMax", Check.Throws<ArgumentOutOfRangeException>(() => MinMaxScaler.Scale(5, 0, double.NegativeInfinity, 0, 1)).ParamName);
        }
    }
}
