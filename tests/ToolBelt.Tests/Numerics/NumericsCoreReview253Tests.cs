using System;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using ToolBelt.Numerics;
using ToolBelt.Tests.Framework;
using Vector2 = ToolBelt.Numerics.Vector2;

namespace ToolBelt.Tests.Numerics
{
    // Regressions from review round 253 (numerics core, nineteenth pass): each test failed before its fix.
    public sealed class NumericsCoreReview253Tests
    {
        // ---------- Vector2.Dot and Cross near double.MaxValue ----------

        private static void Split(double x, out BigInteger m, out int e)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int be = (int)((bits >> 52) & 0x7FF);
            long f = bits & 0xFFFFFFFFFFFFFL;
            if (be == 0) be = 1; else f |= 1L << 52;
            m = bits < 0 ? -(BigInteger)f : f; e = be - 1075;
        }

        // a·b + c·d exactly, as S·2^E.
        private static (BigInteger S, int E) Exact(double a, double b, double c, double d)
        {
            Split(a, out var ma, out int ea); Split(b, out var mb, out int eb);
            Split(c, out var mc, out int ec); Split(d, out var md, out int ed);
            int e = Math.Min(ea + eb, ec + ed);
            return (ma * mb * BigInteger.Pow(2, ea + eb - e) + mc * md * BigInteger.Pow(2, ec + ed - e), e);
        }

        // The result is ∞ past the range, finite well inside it, and within 2 ulps of the exact sum.
        private static void CheckSum(double got, double a, double b, double c, double d, string what)
        {
            var (s, e) = Exact(a, b, c, d);
            Check.False(double.IsNaN(got), what + " is NaN");
            if (s.IsZero) { Check.Equal(0.0, got, what); return; }
            long bitLength = (long)Math.Ceiling(BigInteger.Log(BigInteger.Abs(s), 2) + 1e-9);
            long top = bitLength + e;   // |exact| < 2^top
            if (top > 1025) { Check.Equal(s.Sign > 0 ? double.PositiveInfinity : double.NegativeInfinity, got, what); return; }
            if (top < 1023) Check.False(double.IsInfinity(got), what + " overflowed");
            if (double.IsInfinity(got)) return;   // at the edge of the range either answer can be right
            Split(got, out var mg, out int eg);
            int lo = Math.Min(e, eg);
            BigInteger diff = BigInteger.Abs(mg * BigInteger.Pow(2, eg - lo) - s * BigInteger.Pow(2, e - lo));
            BigInteger ulp = BigInteger.Pow(2, Math.Max(eg, -1074) - lo);
            Check.True(diff <= 2 * ulp, what + ": off by " + diff / ulp + " ulps");
        }

        // Scaled by 2^-512, Dekker's split rounded a factor near MaxValue up to 2^512, whose square overflowed, so the
        // error term was ∞ − ∞: (M, M)×(M, M) was NaN for 0.
        public void Vector2_FactorsNearMaxValue_AreNotNaN()
        {
            double m = double.MaxValue;
            Check.Equal(0.0, new Vector2(m, m).Cross(new Vector2(m, m)));
            Check.Equal(0.0, new Vector2(m, m).Dot(new Vector2(m, -m)));
            Check.Equal(double.PositiveInfinity, new Vector2(m, -m).Dot(new Vector2(m, BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(m) - 1))));

            var rng = new Random(253);
            for (int t = 0; t < 20000; t++)
            {
                double Near() => (rng.Next(2) == 0 ? 1 : -1) * BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(m) - rng.Next(0, 1 << rng.Next(1, 30)));
                double Ulps(double x) => BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(x) - rng.Next(0, 8));
                double a = Near(), b = Near(), c = rng.Next(2) == 0 ? -Ulps(a) : Near(), d = rng.Next(2) == 0 ? Ulps(b) : Near();
                var u = new Vector2(a, c);
                CheckSum(u.Dot(new Vector2(b, d)), a, b, c, d, $"({a:R}, {c:R})·({b:R}, {d:R})");
                CheckSum(u.Cross(new Vector2(d, b)), a, b, -c, d, $"({a:R}, {c:R})×({d:R}, {b:R})");
            }
        }

        // The exact a·b + c·d rounded once to the nearest double.
        private static double Rounded(double a, double b, double c, double d)
        {
            var (s, e) = Exact(a, b, c, d);
            if (s.IsZero) return 0;
            // Through decimal text would lose ties; use the bits: scale to 64+ significant bits and let a sticky bit decide.
            int sign = s.Sign; s = BigInteger.Abs(s);
            int len = (int)Math.Ceiling(BigInteger.Log(s, 2) + 1e-9);
            if (BigInteger.Pow(2, len - 1) > s) len--; else if (BigInteger.Pow(2, len) <= s) len++;
            long lsb = Math.Max((long)e + len - 53, -1074);
            if (lsb > 971) return sign * double.PositiveInfinity;
            BigInteger kept;
            if (lsb > e)
            {
                BigInteger unit = BigInteger.Pow(2, (int)(lsb - e));
                kept = BigInteger.DivRem(s, unit, out BigInteger rem);
                int cmp = (2 * rem).CompareTo(unit);
                if (cmp > 0 || (cmp == 0 && !kept.IsEven)) kept++;
            }
            else kept = s * BigInteger.Pow(2, (int)(e - lsb));
            double r = (double)kept * Math.Pow(2, Math.Max(lsb, -1022)) * Math.Pow(2, Math.Min(lsb + 1022, 0));
            return sign < 0 ? -r : r;
        }

        // Plain a·b + c·d rounded each product first, so cancellation left only their rounding errors: (1 + ε, 1)×(1, 1 − ε)
        // is −ε² and was 0 (Cross lost its sign), and a dot product near 1.7e308 was 0 for −1.6e292.
        public void Vector2_Cancellation_IsRoundedOnce()
        {
            double eps = Math.Pow(2, -52);
            double c0 = new Vector2(1 + eps, 1).Cross(new Vector2(1, 1 - eps));
            Check.True(c0 < 0, "cross sign " + c0.ToString("R", CultureInfo.InvariantCulture));
            Check.Equal(Rounded(-0.9558386064394556, -1.7976931348622185E+308, -3.0501699466471836E+244, 5.6334713504120614E+63),
                new Vector2(-0.9558386064394556, -3.0501699466471836E+244).Dot(new Vector2(-1.7976931348622185E+308, 5.6334713504120614E+63)));

            // Exact ties round to even: 3·2^-1075 − 2^-1074 = 2^-1075 is midway between 0 and 2^-1074, and 5·2^-1075 − 2^-1074
            // midway between 2^-1074 and 2^-1073.
            double t537 = Math.Pow(2, -537), t538 = Math.Pow(2, -538);
            Check.Equal(0L, BitConverter.DoubleToInt64Bits(new Vector2(3 * t537, t537).Dot(new Vector2(t538, -t537))));
            Check.Equal(long.MinValue, BitConverter.DoubleToInt64Bits(new Vector2(-3 * t537, t537).Dot(new Vector2(t538, t537))));
            Check.Equal(2 * double.Epsilon, new Vector2(5 * t537, t537).Dot(new Vector2(t538, -t537)));

            var rng = new Random(2534);
            for (int t = 0; t < 40000; t++)
            {
                double Any() => (rng.Next(2) == 0 ? 1 : -1) * (rng.NextDouble() + 0.5) * Math.Pow(2, rng.Next(-1074, 1000));
                double a = Any(), b = Any(), c, d;
                if (rng.Next(2) == 0)
                {
                    // Products close in size and opposite in sign: c·d ≈ −a·b to a few bits.
                    c = -a * Math.Pow(2, rng.Next(-20, 21)) * (1 + rng.Next(-8, 9) * eps);
                    d = b / Math.Pow(2, rng.Next(-20, 21)) * (1 + rng.Next(-8, 9) * eps);
                    if (double.IsInfinity(c) || double.IsInfinity(d) || c == 0 || d == 0) continue;
                }
                else { c = Any(); d = Any(); }
                double want = Rounded(a, b, c, d);
                var u = new Vector2(a, c);
                double dot = u.Dot(new Vector2(b, d));
                double cross = u.Cross(new Vector2(d, b));
                double crossWant = Rounded(a, b, -c, d);
                if (double.IsInfinity(want) || Math.Abs(want) > 1e307) continue;   // overflow handling is tested above
                string what = $"({a:R}, {c:R}), ({b:R}, {d:R})";
                Check.True(Math.Sign(dot) == Math.Sign(want), "dot sign " + what);
                Check.True(Math.Sign(cross) == Math.Sign(crossWant), "cross sign " + what);
                Check.True(UlpsApart(dot, want) <= 4, "dot " + what + $": {dot:R} vs {want:R}");
                if (Math.Max(Math.Abs(a * b), Math.Abs(c * d)) < 1.0020841800044864E-292)   // products near subnormal: exact
                {
                    Check.Equal(BitConverter.DoubleToInt64Bits(want), BitConverter.DoubleToInt64Bits(dot), "dot bits " + what);
                    Check.Equal(BitConverter.DoubleToInt64Bits(crossWant), BitConverter.DoubleToInt64Bits(cross), "cross bits " + what);
                }
                Check.True(UlpsApart(cross, crossWant) <= 4, "cross " + what + $": {cross:R} vs {crossWant:R}");
            }
        }

        private static long UlpsApart(double x, double y)
        {
            long bx = BitConverter.DoubleToInt64Bits(x), by = BitConverter.DoubleToInt64Bits(y);
            if (bx < 0) bx = long.MinValue - bx;
            if (by < 0) by = long.MinValue - by;
            return Math.Abs(bx - by);
        }

        // ---------- LinearAlgebra.Solve ----------

        // Only rows past 2^±960 were scaled, so diag(4e149, 1.3e154) kept pivots near 2^512, which Solve's bands (made for
        // pivots near 1) did not allow for: a component 2^-584 of the scaled b divided by one underflowed to 0.
        public void Solve_PivotsFarFromOne_KeepSmallComponents()
        {
            var x = LinearAlgebra.Solve(new[,] { { 4.0917382598701773E+149, 0 }, { 0, 1.3407807929942597E+154 } },
                new[] { 1.6070850548726717E+308, -2.336284856715041E+74 });
            Check.Equal(1.6070850548726717E+308 / 4.0917382598701773E+149, x[0]);
            Check.Equal(-2.336284856715041E+74 / 1.3407807929942597E+154, x[1]);

            // Power-of-two diagonals, so each component is an exact quotient (or out of range).
            var rng = new Random(2533);
            for (int t = 0; t < 3000; t++)
            {
                int n = rng.Next(1, 5);
                int baseExp = rng.Next(-1000, 1000);
                var a = new double[n, n];
                var b = new double[n];
                for (int i = 0; i < n; i++)
                {
                    a[i, i] = (rng.Next(2) == 0 ? 1 : -1) * Math.Pow(2, Math.Max(-1022, Math.Min(1023, baseExp + rng.Next(-40, 41))));
                    b[i] = (rng.NextDouble() + 0.5) * Math.Pow(10, rng.Next(-300, 308)) * (rng.Next(2) == 0 ? 1 : -1);
                }
                x = LinearAlgebra.Solve(a, b);
                for (int i = 0; i < n; i++)
                {
                    double want = b[i] / a[i, i];
                    if (double.IsInfinity(want) || Math.Abs(want) < 2.2250738585072014E-308) continue;   // out of range
                    Check.Equal(want, x[i], $"trial {t}: {b[i]:R} / {a[i, i]:R}");
                }
            }
        }

        // ---------- WeightedAverage of zeros ----------

        // Σ v·w / Σ w is −0 when every weighted value is −0 (as Means.Arithmetic gives); +0 was returned.
        public void WeightedAverage_NegativeZeros_StayNegative()
        {
            static bool Negative(double z) => z == 0 && BitConverter.DoubleToInt64Bits(z) < 0;
            Check.True(Negative(WeightedAverage.Compute(new[] { -0.0 }, new[] { 1.0 })));
            Check.True(Negative(WeightedAverage.Compute(new[] { -0.0, -0.0 }, new[] { 1.0, 1e300 })));
            Check.True(Negative(WeightedAverage.Compute(new[] { -0.0, 5.0 }, new[] { 1.0, 0.0 })));
            Check.False(Negative(WeightedAverage.Compute(new[] { -0.0, 0.0 }, new[] { 1.0, 1.0 })));
            Check.False(Negative(WeightedAverage.Compute(new[] { 0.0 }, new[] { 1.0 })));
        }

        // ---------- Rounding reads values the way they print ----------

        // The shortest decimal was found with ties rounded half up, where .NET Core prints the even digit:
        // 170427852076545.625 prints …545.62 and was read as …545.63.
        public void RoundToMultiple_TiedShortestDecimal_IsReadAsItPrints()
        {
            Check.Equal(3749412745684003.5, Rounding.RoundToMultiple(3822944187525605, 170427852076545.62));
            Check.Equal(1836631653682384.0, Rounding.RoundToMultiple(1836631653682384.25, 0.5));
            Check.Equal(-1836631653682384.0, Rounding.RoundToMultiple(-1836631653682384.25, 0.5));
        }

        private static (BigInteger Digits, int Exponent) Normalized(BigInteger d, int q)
        {
            while (!d.IsZero && d % 10 == 0) { d /= 10; q++; }
            return (d, q);
        }

        // EngineeringNotation and Uncertainty keep their own copies of Shortest, with the same half-up ties.
        public void Format_TiedShortestDecimal_PrintsAsNetCore()
        {
            Check.True(EngineeringNotation.Format(1836631653682384.25, 17).StartsWith("1.8366316536823842 ", StringComparison.Ordinal),
                EngineeringNotation.Format(1836631653682384.25, 17));
            string u = Uncertainty.Format(170427852076545.625, 0.01);
            Check.True(u.StartsWith("(1.70427852076545620 ", StringComparison.Ordinal), u);
        }

        // .NET Core's "R" is the shortest round-trip decimal with ties to even; each copy of Shortest must give the same
        // decimal. (.NET Framework's "R" is not shortest, so there the reference is not available.)
        public void Shortest_MatchesHowNetCorePrints()
        {
            foreach (var type in new[] { typeof(Rounding), typeof(EngineeringNotation), typeof(Uncertainty) })
                ShortestMatches(type);
        }

        private static void ShortestMatches(Type type)
        {
            if (RuntimeInformation.FrameworkDescription.StartsWith(".NET Framework", StringComparison.Ordinal)) return;
            var shortest = type.GetMethod("Shortest", BindingFlags.NonPublic | BindingFlags.Static);
            Check.NotNull(shortest, type.Name + " reads values by Shortest");
            var rng = new Random(2531);
            for (int t = 0; t < 40000; t++)
            {
                double x = t % 2 == 0
                    ? (double)((1L << 49) + (long)(rng.NextDouble() * ((1L << 53) - (1L << 49)))) / (1 << rng.Next(1, 6))
                    : BitConverter.Int64BitsToDouble((long)(rng.NextDouble() * 0x7FEFFFFFFFFFFFFFL));
                if (!(x > 0) || double.IsInfinity(x)) continue;
                var (d, q) = ((BigInteger, int))shortest!.Invoke(null, new object[] { x })!;
                string r = x.ToString("R", CultureInfo.InvariantCulture);
                int ePos = r.IndexOf('E');
                int exp = ePos < 0 ? 0 : int.Parse(r.Substring(ePos + 1), CultureInfo.InvariantCulture);
                string mant = ePos < 0 ? r : r.Substring(0, ePos);
                int dot = mant.IndexOf('.');
                if (dot >= 0) { exp -= mant.Length - dot - 1; mant = mant.Remove(dot, 1); }
                var want = Normalized(BigInteger.Parse(mant, CultureInfo.InvariantCulture), exp);
                Check.Equal(want, Normalized(d, q), type.Name + ": " + x.ToString("R", CultureInfo.InvariantCulture));
            }
        }
    }
}
