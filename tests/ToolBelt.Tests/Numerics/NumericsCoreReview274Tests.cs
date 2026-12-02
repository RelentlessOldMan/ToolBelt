using System;
using System.Diagnostics;
using ToolBelt.Numerics;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Numerics
{
    // Regressions from review round 274 (numerics core, twenty-third pass): each test failed before its fix.
    public sealed class NumericsCoreReview274Tests
    {
        // ---------- LinearAlgebra: exactly singular matrices the rounding bound passes ----------

        // Round 271 settled singularity exactly only when a pivot came within 2^20 of its rounding bound, but that bound
        // does not bound how far a singular matrix's last pivot can sit from zero: this 5 × 5 (determinant 0) solved to
        // x ≈ 6e16, and the 4 × 4 below, whose small entries balancing took into subnormals, to an answer with A·x off by
        // 7e80. Every matrix up to 256 × 256 is now settled exactly.
        public void LinearAlgebra_SingularPastTheBound_IsRejected()
        {
            var five = new double[,]
            {
                { 0, 2.384185791015625E-07, -2.25, 0.25, 0 },
                { 640, 0.125, -458752, 131072, 0 },
                { -393216, 128, 67108864, 0, 0 },
                { -0.21875, 3.0517578125E-05, 80, -16, 0 },
                { 0, 0, -9663676416, -536870912, 34359738368 },
            };
            var four = new double[,]
            {
                { 2.3016027711769748E+149, -2.3384026197294447E+50, 1.0984928036926691E+58, 0 },
                { 3.091630018413807E+172, -1.130782121458166E+74, 5.691412770192566E+81, -5.4394728982320414E+85 },
                { -1.8170968107390172E+135, 1.6615349947311448E+36, -1.3380447119118374E+44, 0 },
                { 1.1493716556494166E+54, -1.7516230804060213E-45, -9.4039548065783E-38, 0 },
            };
            foreach (double[,] a in new[] { five, four })
            {
                int n = a.GetLength(0);
                Check.Throws<InvalidOperationException>(() => LinearAlgebra.Solve(a, Ones(n)));
                Check.Throws<InvalidOperationException>(() => LinearAlgebra.Inverse(a));
            }

            // Rank-deficient integer matrices, rows and columns scaled by powers of two (exact), rows shuffled.
            var rng = new DeterministicRandom(2741);
            int accepted = 0;
            string first = "";
            for (int t = 0; t < 60000; t++)
            {
                int n = 2 + rng.Next(5);
                double[,] a = RankDeficient(rng, n, 1 + rng.Next(n - 1));
                int spread = rng.Next(2) == 0 ? 40 : 600;
                for (int i = 0; i < n; i++) { int e = rng.Next(spread) - spread / 2; for (int j = 0; j < n; j++) a[i, j] *= Math.Pow(2, e); }
                for (int j = 0; j < n; j++) { int e = rng.Next(spread) - spread / 2; for (int i = 0; i < n; i++) a[i, j] *= Math.Pow(2, e); }
                if (Accepts(() => LinearAlgebra.Solve(a, new double[n])) && accepted++ == 0) first = $"trial {t} (n {n}, spread {spread})";
            }
            Check.Equal(0, accepted, "accepted, the first " + first);
        }

        // The exact check now runs on every matrix up to 256 × 256: it stays cheap on regular ones, refuses a singular one at
        // the size limit in reasonable time, and still solves a regular matrix whose determinant is a multiple of the
        // first primes tried.
        public void LinearAlgebra_ExactCheck_IsQuickAtItsLimits()
        {
            var rng = new DeterministicRandom(2742);
            var clock = Stopwatch.StartNew();
            double[,] small = RankDeficient(rng, 256, 255, 1);
            Check.Throws<InvalidOperationException>(() => LinearAlgebra.Solve(small, new double[256]));
            Check.True(clock.Elapsed.TotalSeconds < 20, "singular 256 × 256 took " + clock.Elapsed.TotalSeconds + " s");

            clock.Restart();
            for (int t = 0; t < 4; t++)
            {
                var a = new double[256, 256];
                for (int i = 0; i < 256; i++) for (int j = 0; j < 256; j++) a[i, j] = rng.NextDouble() * 2 - 1;
                double[] x = LinearAlgebra.Solve(a, Ones(256));
                Check.Equal(256, x.Length);
            }
            Check.True(clock.Elapsed.TotalSeconds < 10, "four regular 256 × 256 solves took " + clock.Elapsed.TotalSeconds + " s");

            // det = 2147483647 · 2147483629 · 2147483587, the first three primes tried: regular, and still solved.
            var d = new double[,] { { 2147483647, 0, 0 }, { 0, 2147483629, 0 }, { 0, 0, 2147483587 } };
            double[] y = LinearAlgebra.Solve(d, new double[] { 2147483647, 2147483629, 2147483587 });
            Check.Equal("1,1,1", string.Join(",", y));
            Check.Equal(3, LinearAlgebra.Inverse(d).GetLength(0));
            // det = 4 · 2147483647 with entries under 256: zero modulo the first prime, so the proof needs Hadamard's bound
            // in full (√n per row and each row's top bit) to go on to a second prime.
            var f = new double[,] { { 251, 242, -226, 8 }, { 137, -159, 141, -199 }, { 183, 137, -233, -201 }, { 145, -249, -157, 209 } };
            Check.Equal(4, LinearAlgebra.Solve(f, Ones(4)).Length);
            Check.Equal(4, LinearAlgebra.Inverse(f).GetLength(0));
        }

        private static double[] Ones(int n)
        {
            var b = new double[n];
            for (int i = 0; i < n; i++) b[i] = 1;
            return b;
        }

        // Rank r: the first r rows random integers in [−range, range], the rest small integer combinations, rows shuffled.
        private static double[,] RankDeficient(DeterministicRandom rng, int n, int r, int range = 9)
        {
            var a = new double[n, n];
            for (int i = 0; i < r; i++) for (int j = 0; j < n; j++) a[i, j] = rng.Next(2 * range + 1) - range;
            for (int i = r; i < n; i++)
                for (int k = 0; k < r; k++)
                {
                    int w = rng.Next(7) - 3;
                    for (int j = 0; j < n; j++) a[i, j] += w * a[k, j];
                }
            for (int i = n - 1; i > 0; i--)
            {
                int k = rng.Next(i + 1);
                for (int j = 0; j < n; j++) (a[i, j], a[k, j]) = (a[k, j], a[i, j]);
            }
            return a;
        }

        private static bool Accepts(Action f)
        {
            try { f(); return true; }
            catch (InvalidOperationException) { return false; }
        }
    }
}
