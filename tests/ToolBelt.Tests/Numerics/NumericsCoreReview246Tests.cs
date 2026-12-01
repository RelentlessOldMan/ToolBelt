using System;
using System.Linq;
using System.Numerics;
using ToolBelt.Numerics;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Numerics
{
    // Regressions from review round 246 (numerics core, eighteenth pass). The reference is the exact rational mean: a
    // result is right when it is the double nearest to it, checked by comparing against the midpoints to its neighbours.
    public sealed class NumericsCoreReview246Tests
    {
        private static void Split(double x, out BigInteger m, out int e)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int be = (int)((bits >> 52) & 0x7FF);
            long mm = bits & 0xFFFFFFFFFFFFFL;
            if (be == 0) be = 1; else mm |= 1L << 52;
            e = be - 1075;
            m = bits < 0 ? -mm : mm;
        }

        // x as num / 2^-shift with a common shift of 1100 + 1100 (enough for any product of two doubles).
        private static BigInteger Fixed(double x, int shift)
        {
            Split(x, out var m, out int e);
            return e + shift >= 0 ? m << (e + shift) : m >> -(e + shift); // never truncates for shift ≥ 1074
        }

        // a·2^k for k ≥ -1022 (Math.ScaleB is not in .NET Framework).
        private static double Sc(double a, int k) => a * BitConverter.Int64BitsToDouble((long)(k + 1023) << 52);

        private static double Next(double x, int dir)
        {
            if (x == 0) return dir > 0 ? double.Epsilon : -double.Epsilon;
            long b = BitConverter.DoubleToInt64Bits(x);
            return BitConverter.Int64BitsToDouble((x > 0) == (dir > 0) ? b + 1 : b - 1);
        }

        // True when r is a nearest double to num/den (num at fixed point 2^-2200, den at 2^-1100).
        private static bool Nearest(double r, BigInteger num, BigInteger den)
        {
            if (double.IsNaN(r) || double.IsInfinity(r)) return false;
            // Compare 2·num·2^1100 with (r + neighbour)·den at 2^-2200 scale: |exact - r| ≤ half the gap on each side.
            BigInteger lhs = num * 2;
            foreach (int dir in new[] { -1, 1 })
            {
                double nb = Next(r, dir);
                if (double.IsInfinity(nb)) continue;
                BigInteger mid = (Fixed(r, 1100) + Fixed(nb, 1100)) * den; // 2·midpoint at 2^-2200
                if (dir > 0 && lhs > mid) return false;
                if (dir < 0 && lhs < mid) return false;
            }
            return true;
        }

        // Strict: the nearest double. Otherwise within one ulp, which the fast path keeps for general inputs.
        private static void CheckWeighted(double[] v, double[] w, string what, bool strict = true)
        {
            BigInteger num = 0, den = 0;
            for (int i = 0; i < v.Length; i++)
            {
                if (w[i] == 0) continue;
                num += Fixed(v[i], 1100) * Fixed(w[i], 1100);
                den += Fixed(w[i], 1100);
            }
            double r = WeightedAverage.Compute(v, w);
            bool ok = Nearest(r, num, den)
                || (!strict && !double.IsInfinity(r) && (Nearest(Next(r, -1), num, den) || Nearest(Next(r, 1), num, den)));
            Check.True(ok, $"{what}: got {r:R}");
        }

        private static void CheckMoving(MovingAverage ma, double[] window, string what)
        {
            BigInteger num = 0;
            foreach (double x in window) num += Fixed(x, 1100) * Fixed(1, 1100);
            BigInteger den = Fixed(window.Length, 1100);
            double r = ma.Average;
            Check.True(Nearest(r, num, den), $"{what}: got {r:R}");
        }

        // ---- MovingAverage ----

        public void MovingAverage_ConstantWindow_IsTheValue()
        {
            // The sum and the quotient were each rounded: {0.1, 0.1, 0.1} gave 0.10000000000000002.
            var ma = new MovingAverage(3);
            for (int i = 0; i < 3; i++) ma.Add(0.1);
            Check.Equal(0.1, ma.Average);
            var ma7 = new MovingAverage(7);
            for (int i = 0; i < 20; i++) ma7.Add(1.1);
            Check.Equal(1.1, ma7.Average);
        }

        public void MovingAverage_JustPastAHalf_RoundsUp()
        {
            // With Q = 2^53 - 4: (3Q·2^52 + 3·2^51 + 1) / 3 = Q·2^52 + 2^51 + 1/3 is just above half-way between Q·2^52 and the
            // next double, and the sum's partials are exactly 3Q·2^52 and 3·2^51 + 1: only the remainder of the exact
            // division tells it from a tie (which goes to the even Q).
            var ma = new MovingAverage(3);
            foreach (double x in new[] { Sc(27021597764222964, 52), 6755399441055745, 0 }) ma.Add(x);
            Check.Equal(Sc(9007199254740989, 52), ma.Average);
            ma.Add(Sc(1, -200)); // {3·2^51 + 1, 0, 2^-200}: the quotient's own bits decide it
            Check.Equal((6755399441055745 + Sc(1, -200)) / 3, ma.Average);
            ma.Add(Sc(-3, -53));
            ma.Add(-24577); // {2^-200, -3·2^-53, -24577}
            Check.True(Nearest(ma.Average, Fixed(Sc(1, -200), 1100) * Fixed(1, 1100) - Fixed(Sc(3, -53), 1100) * Fixed(1, 1100)
                - Fixed(24577, 1100) * Fixed(1, 1100), Fixed(3, 1100)), "three scales");
        }

        public void MovingAverage_Average_IsCorrectlyRounded_Randomized()
        {
            var rng = new Random(246);
            for (int trial = 0; trial < 3000; trial++)
            {
                int size = rng.Next(1, 9);
                var ma = new MovingAverage(size);
                var all = new System.Collections.Generic.List<double>();
                int n = rng.Next(1, 25);
                double same = Math.Round(rng.NextDouble() * 10, rng.Next(0, 4));
                for (int i = 0; i < n; i++)
                {
                    double x;
                    switch (rng.Next(5))
                    {
                        case 0: x = same; break;
                        case 1: x = (rng.NextDouble() - 0.5) * Math.Pow(10, rng.Next(-300, 300)); break;
                        case 2: x = (rng.NextDouble() - 0.5) * 1.7e308; break;
                        case 3: x = (rng.NextDouble() - 0.5) * 1e-310; break;
                        default: x = Math.Round(rng.NextDouble() * 10, 1); break;
                    }
                    ma.Add(x);
                    all.Add(x);
                }
                var window = all.Skip(Math.Max(0, all.Count - size)).ToArray();
                CheckMoving(ma, window, $"trial {trial} [{string.Join(", ", window.Select(d => d.ToString("R")))}]");
            }
        }

        // ---- WeightedAverage ----

        public void WeightedAverage_OverflowingDeviations_AreExact()
        {
            // Deviations v − r overflowed, and the plain-sum fallback carried no rounding errors:
            // -4.5409562239359734E+306 against -4.54095622393597E+306.
            CheckWeighted(new[] { -1.14e308, 1.59e308 }, new[] { 1e-300, 7.3e-301 }, "overflowing deviations");
            CheckWeighted(new[] { -1.1400259066624251E+308, 1.593215620357978E+308 }, new[] { 2.109741265218742E-308, 1.4093261204198854E-308 },
                "reviewer's 5 ulps");
            CheckWeighted(new[] { -1.7e308, 1.7e308, 3.3e307 }, new[] { 3, 2.9999999999999996, 1e-5 }, "near MaxValue");
        }

        public void WeightedAverage_SubnormalProducts_AreExact()
        {
            // Values ≥ 1 with tiny weights went subnormal and lost their error terms.
            CheckWeighted(new[] { 1.7, 3.3, 2.9 }, new[] { 1e-320, 3e-321, 7e-322 }, "subnormal weights");
            CheckWeighted(new[] { 1.0000000000000002, 5.5 }, new[] { 1, 1e-310 }, "one tiny weight");
            CheckWeighted(new[] { 3e-310, -1e-311 }, new[] { 1e300, 1 }, "subnormal mean");
            // Reviewer's case: 2 subnormal ulps off.
            CheckWeighted(new[] { -109869.86989369144, -1.809199620309719E-308, -109869.86989369166, -1.3210377045207105E-308 },
                new[] { 1.3178715085846253E-308, 1.007344853203751E+308, 6.813192364155296E-09, 0 }, "subnormal error terms");
            CheckWeighted(new[] { 1.424884678993785E-309, -1.6512625627924E-310, 7.729810267095365E-308 },
                new[] { 7.223420928802071E-172, 1.4665903390695295E-80, 5.144579804104091E-81 }, "mean below the normal range");
            // Worked exactly, a mean just past a half-way point rounds up: 2^-970·(1 + 2^-53) + 2^-1074/3.
            Check.Equal(Sc(1 + Sc(1, -52), -970),
                WeightedAverage.Compute(new[] { Sc(3, -970), Sc(1.5, -1022), double.Epsilon }, new[] { 1.0, 1, 1 }));
        }

        public void WeightedAverage_IsCorrectlyRounded_Randomized()
        {
            var rng = new Random(2461);
            for (int trial = 0; trial < 3000; trial++)
            {
                int n = rng.Next(1, 7);
                var v = new double[n];
                var w = new double[n];
                int vs = rng.Next(-320, 309), ws = rng.Next(-323, 309);
                for (int i = 0; i < n; i++)
                {
                    v[i] = (rng.NextDouble() - 0.5) * 3.4 * Math.Pow(10, Math.Min(307, vs - rng.Next(0, 3)));
                    w[i] = rng.Next(4) == 0 ? rng.Next(1, 5) : rng.NextDouble() * Math.Pow(10, Math.Min(307, ws - rng.Next(0, 20)));
                }
                if (w.All(x => x == 0)) w[0] = 1;
                CheckWeighted(v, w, strict: false, what: $"trial {trial} v=[{string.Join(", ", v.Select(d => d.ToString("R")))}] w=[{string.Join(", ", w.Select(d => d.ToString("R")))}]");
            }
        }

        // ---- LinearAlgebra.Solve ----

        public void Solve_SmallComponentsBesideHugeOnes_AreKept()
        {
            // One common exponent for all of b underflowed components far below the largest.
            var x = LinearAlgebra.Solve(new double[,] { { 1, 0 }, { 0, 1 } }, new[] { 1e308, 1e-308 });
            Check.Equal(1e308, x[0]);
            Check.Equal(1e-308, x[1]);
            x = LinearAlgebra.Solve(new double[,] { { 1e-308, 0 }, { 0, 1 } }, new[] { 1e308, 1 });
            Check.Equal(double.PositiveInfinity, x[0]);
            Check.Equal(1.0, x[1]);
            x = LinearAlgebra.Solve(new double[,] { { 1, 1 }, { 0, 1 } }, new[] { 1e300, 1e-300 });
            Check.Equal(1e300, x[0]);
            Check.Equal(1e-300, x[1]);
            x = LinearAlgebra.Solve(new double[,] { { 2, 0, 0 }, { 0, 4, 0 }, { 0, 0, 8 } }, new[] { 1e-320, 1e300, 3e-200 });
            Check.Equal(5e-321, x[0]);
            Check.Equal(2.5e299, x[1]);
            Check.Equal(3e-200 / 8, x[2]);
            x = LinearAlgebra.Solve(new double[,] { { 1, 0 }, { 0, 1 } }, new[] { 0.0, 0.0 });
            Check.Equal(0.0, x[0]);
            Check.Equal(0.0, x[1]);
        }

        public void Solve_NonFiniteRightHandSide_Throws()
        {
            // One NaN or ∞ in b gave NaN for every component.
            foreach (double bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            {
                var ex = Check.Throws<ArgumentException>(() => LinearAlgebra.Solve(new double[,] { { 1, 0 }, { 0, 1 } }, new[] { 1, bad }));
                Check.Equal("b", ex.ParamName);
            }
        }

        // ---- LookupTable, MinMaxScaler: stepping from the nearer end ----

        private static double Ulp(double r) => Math.Abs(Next(r, 1) - r);

        // |r − (y0 + (y1 − y0)(x − x0)/(x1 − x0))| ≤ 4 ulps of r plus 4 eps of the distance from the nearer end's value.
        private static void CheckLerp(double r, double x0, double y0, double x1, double y1, double x, string what)
        {
            BigInteger d = Fixed(x1, 1100) - Fixed(x0, 1100);
            BigInteger num = Fixed(y0, 1100) * d + (Fixed(y1, 1100) - Fixed(y0, 1100)) * (Fixed(x, 1100) - Fixed(x0, 1100));
            if (d.Sign < 0) { d = -d; num = -num; }
            double near = Math.Abs(x - x1) < Math.Abs(x - x0) ? y1 : y0;
            double tol = 4 * Ulp(r) + 8.9e-16 * Math.Abs(r - near);
            Check.False(double.IsNaN(r) || double.IsInfinity(r), $"{what}: got {r:R}");
            if (double.IsInfinity(tol)) return;
            BigInteger err = BigInteger.Abs(Fixed(r, 1100) * d - num);
            Check.True(err <= Fixed(tol, 1100) * d, $"{what}: got {r:R}");
        }

        public void LookupTable_NearTheFarKnot_IsAccurate()
        {
            // From x0 the step cancelled against y0: +2.67e95 for -4.448504093468365e-93.
            double a = -3.6978567901268077e226, b = 4.6427904875759814e-203, y0 = 2.3591820114442974e111, y1 = -4.448504093468365e-93;
            var t = new LookupTable(new[] { a, b }, new[] { y0, y1 }, Extrapolation.Linear);
            double x = -4.677466102037657e-38;
            CheckLerp(t.Interpolate(x), a, y0, b, y1, x, "interpolate");
            // InverseLookup was 14033 ulps off.
            var inv = new LookupTable(new[] { -1.527224826421436e171, 1 }, new[] { -1.0369664049927482e-265, 2.7614530837436463e-232 });
            double g = inv.InverseLookup(2.7612535310730595e-232);
            Check.True(Math.Abs(g - -1.1036283560020624e167) <= 4 * Ulp(g), $"inverse: got {g:R}");
        }

        private static double Wide(Random rng) => (rng.NextDouble() - 0.5) * Math.Pow(10, rng.Next(-300, 300));

        public void LookupTable_Interpolate_StepsFromTheNearerKnot_Randomized()
        {
            var rng = new Random(2462);
            for (int trial = 0; trial < 4000; trial++)
            {
                double x0 = Wide(rng), x1 = Wide(rng), y0 = Wide(rng), y1 = Wide(rng);
                if (x0 == x1) continue;
                if (x0 > x1) { double s = x0; x0 = x1; x1 = s; }
                double x;
                switch (rng.Next(4))
                {
                    case 0: x = x0 + (x1 - x0) * rng.NextDouble(); break;
                    case 1: x = x1; for (int i = rng.Next(1, 50); i > 0; i--) x = Next(x, rng.Next(2) == 0 ? -1 : 1); break;
                    case 2: x = x0; for (int i = rng.Next(1, 50); i > 0; i--) x = Next(x, rng.Next(2) == 0 ? -1 : 1); break;
                    default: x = Wide(rng); break;
                }
                if (double.IsNaN(x) || double.IsInfinity(x)) continue;
                var t = new LookupTable(new[] { x0, x1 }, new[] { y0, y1 }, Extrapolation.Linear);
                double r = t.Interpolate(x);
                if (double.IsInfinity(r)) continue; // a true overflow when extrapolating far
                CheckLerp(r, x0, y0, x1, y1, x, $"trial {trial}: x=[{x0:R}, {x1:R}] y=[{y0:R}, {y1:R}] at {x:R}");
            }
        }

        public void MinMaxScaler_NearDataMax_IsAccurate()
        {
            // t rounded to 1 near dataMax, so the deviation was lost: 0 for -3.3227138810583546e291, and newMax itself
            // for -2.2280534691050806e259 just past dataMax.
            double r = MinMaxScaler.Scale(3.2126316405469643e-190, -8.081028934225126e-171, 4.026020815641844e-187, -6.674677435471623e307, 3.7170027774933233e-236);
            CheckLerp(r, -8.081028934225126e-171, -6.674677435471623e307, 4.026020815641844e-187, 3.7170027774933233e-236, 3.2126316405469643e-190, "inside");
            r = MinMaxScaler.Scale(-1.278855774773114e-285, -6044592.4589746855, -6.274294416991922e-35, 2.1464844176059163e300, 5.890174886892095e-259);
            CheckLerp(r, -6044592.4589746855, 2.1464844176059163e300, -6.274294416991922e-35, 5.890174886892095e-259, -1.278855774773114e-285, "outside");
            var rng = new Random(2463);
            for (int trial = 0; trial < 4000; trial++)
            {
                double lo = Wide(rng), hi = Wide(rng), a = Wide(rng), b = Wide(rng);
                if (lo == hi) continue;
                if (lo > hi) { double s = lo; lo = hi; hi = s; }
                double v = rng.Next(2) == 0 ? hi : lo;
                for (int i = rng.Next(1, 50); i > 0; i--) v = Next(v, rng.Next(2) == 0 ? -1 : 1);
                if (rng.Next(3) == 0) v = lo + (hi - lo) * rng.NextDouble();
                if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                r = MinMaxScaler.Scale(v, lo, hi, a, b);
                if (double.IsInfinity(r)) continue;
                CheckLerp(r, lo, a, hi, b, v, $"trial {trial}: {v:R} of [{lo:R}, {hi:R}] onto [{a:R}, {b:R}]");
            }
        }
    }
}
