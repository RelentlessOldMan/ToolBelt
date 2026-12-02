using System;
using System.Diagnostics;
using ToolBelt.Numerics;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Numerics
{
    // Regressions from review round 271 (numerics core, twenty-second pass): each test failed before its fix.
    public sealed class NumericsCoreReview271Tests
    {
        // ---------- LinearAlgebra: exactly singular matrices ----------

        // The rounding bound let a few exactly singular matrices through (row 4 = 3·row 1 + 2·row 2 here: x0 ≈ −1.4e15,
        // and round 162's test allowed 1 in 500). A pivot near the bound is now settled exactly, so none is solved.
        public void LinearAlgebra_ExactlySingular_IsAlwaysRejected()
        {
            var s = new double[,] { { 4, -5, -2, -8 }, { -6, -2, 1, 4 }, { 5, -4, -2, 8 }, { 0, -19, -4, -16 } };
            Check.Throws<InvalidOperationException>(() => LinearAlgebra.Solve(s, new[] { 1.0, 1, 1, 1 }));
            Check.Throws<InvalidOperationException>(() => LinearAlgebra.Inverse(s));
            // Every row order, so the exact elimination meets a zero leading entry and must swap rows.
            foreach (int[] order in Permutations(4))
            {
                var p = new double[4, 4];
                for (int i = 0; i < 4; i++) for (int j = 0; j < 4; j++) p[i, j] = s[order[i], j];
                Check.Throws<InvalidOperationException>(() => LinearAlgebra.Solve(p, new[] { 1.0, 1, 1, 1 }));
            }

            var rng = new DeterministicRandom(2711);
            int accepted = 0;
            string first = "";
            for (int t = 0; t < 30000; t++)
            {
                int n = 2 + rng.Next(5);
                double[,] a = RankDeficient(rng, n, 1 + rng.Next(n - 1));
                bool scaled = rng.Next(2) == 0;
                if (scaled)
                {
                    // Rows and columns scaled by powers of two (exact): still singular.
                    for (int i = 0; i < n; i++) { int e = rng.Next(600) - 300; for (int j = 0; j < n; j++) a[i, j] = a[i, j] * Math.Pow(2, e); }
                    for (int j = 0; j < n; j++) { int e = rng.Next(600) - 300; for (int i = 0; i < n; i++) a[i, j] = a[i, j] * Math.Pow(2, e); }
                }
                bool solved = Accepts(() => LinearAlgebra.Solve(a, new double[n])), inverted = Accepts(() => LinearAlgebra.Inverse(a));
                if (solved || inverted) { if (accepted++ == 0) first = $"trial {t} (n {n}, scaled {scaled})"; }
            }
            Check.Equal(0, accepted, "accepted, the first " + first);
        }

        // Guards: the exact check is affordable at its size limit, and a non-singular ill-conditioned matrix still solves.
        public void LinearAlgebra_ExactCheck_IsQuickAndLeavesRegularMatricesAlone()
        {
            var rng = new DeterministicRandom(2712);
            double[,] big = RankDeficient(rng, 100, 99);
            var clock = Stopwatch.StartNew();
            Check.Throws<InvalidOperationException>(() => LinearAlgebra.Solve(big, new double[100]));
            Check.True(clock.Elapsed.TotalSeconds < 20, "100 × 100 took " + clock.Elapsed.TotalSeconds + " s");

            int n = 10;
            var h = new double[n, n];
            for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) h[i, j] = 1.0 / (i + j + 1);
            double[] x = LinearAlgebra.Solve(h, LinearAlgebra.Multiply(h, new double[] { 1, 1, 1, 1, 1, 1, 1, 1, 1, 1 }));
            foreach (double v in x) Check.True(Math.Abs(v - 1) < 1e-2, "Hilbert 10: " + v);
        }

        // The rounding bound added the pivot row's own bound, not its computed entries, so it about doubled each step and
        // outgrew every real pivot: 18 of 20 random 100 × 100 matrices (condition in the hundreds) were refused as singular.
        public void LinearAlgebra_LargeRandomRegular_Solves()
        {
            var rng = new DeterministicRandom(2714);
            foreach (int n in new[] { 60, 100, 128, 200 })
                for (int t = 0; t < 4; t++)
                {
                    var a = new double[n, n];
                    for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) a[i, j] = t % 2 == 0 ? 1 + rng.NextDouble() : rng.NextDouble() * 2 - 1;
                    var b = new double[n];
                    for (int i = 0; i < n; i++) b[i] = rng.NextDouble() * 2 - 1;
                    double[] x;
                    try { x = LinearAlgebra.Solve(a, b); }
                    catch (InvalidOperationException) { Check.True(false, $"n {n}, trial {t}: refused as singular"); return; }
                    double worst = 0;
                    for (int i = 0; i < n; i++)
                    {
                        double r = -b[i], scale = Math.Abs(b[i]);
                        for (int j = 0; j < n; j++) { r += a[i, j] * x[j]; scale += Math.Abs(a[i, j] * x[j]); }
                        worst = Math.Max(worst, Math.Abs(r) / scale);
                    }
                    Check.True(worst < 1e-12, $"n {n}, trial {t}: residual {worst:R}");
                }
        }

        // Rank r: the first r rows random small integers, the rest small integer combinations of them, rows shuffled.
        private static double[,] RankDeficient(DeterministicRandom rng, int n, int r)
        {
            var a = new double[n, n];
            for (int i = 0; i < r; i++) for (int j = 0; j < n; j++) a[i, j] = rng.Next(19) - 9;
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

        private static System.Collections.Generic.IEnumerable<int[]> Permutations(int n)
        {
            if (n == 1) { yield return new[] { 0 }; yield break; }
            foreach (int[] rest in Permutations(n - 1))
                for (int at = 0; at < n; at++)
                {
                    var p = new int[n];
                    for (int i = 0, k = 0; i < n; i++) p[i] = i == at ? n - 1 : rest[k++];
                    yield return p;
                }
        }

        // ---------- EngineeringNotation: values that round past double.MaxValue ----------

        // Format(1.7e308, 1) rounded to "2E+308", which Parse rejects, though the class promises a round trip at the
        // chosen precision. Rounding past MaxValue now cuts the digits instead, so every output parses.
        public void EngineeringNotation_NearMaxValue_FormatsTextThatParses()
        {
            Check.Equal("1E+308", EngineeringNotation.Format(1.7162992172590007E+308, 1));
            Check.Equal("-1.7E+308", EngineeringNotation.Format(-double.MaxValue, 2));
            Check.Equal("1.7E+308", EngineeringNotation.Format(1.75e308, 2));
            Check.Equal("1.6E+308", EngineeringNotation.Format(1.55e308, 2));
            Check.Equal("1.7976931348623157E+308", EngineeringNotation.Format(double.MaxValue, 17));

            var rng = new DeterministicRandom(2713);
            for (int t = 0; t < 40000; t++)
            {
                double v = (1 - rng.NextDouble() * 0.5) * double.MaxValue;
                if (rng.Next(4) == 0) v = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(double.MaxValue) - rng.Next(1000000));
                if (rng.Next(2) == 0) v = -v;
                int digits = 1 + rng.Next(17);
                string text = EngineeringNotation.Format(v, digits);
                Check.True(EngineeringNotation.TryParse(text, out double back), $"{v:R} at {digits}: \"{text}\" does not parse");
                // Within one unit of the last digit kept (rounded, or cut where rounding passed MaxValue).
                double unit = Math.Pow(10, 308 - digits + 1);
                Check.True(Math.Abs(back - v) <= unit, $"{v:R} at {digits}: \"{text}\" reads back {back:R}");
                Check.True(Math.Sign(back) == Math.Sign(v), $"{v:R}: sign");
            }
        }

        private static bool Accepts(Action f)
        {
            try { f(); return true; }
            catch (InvalidOperationException) { return false; }
        }
    }
}
