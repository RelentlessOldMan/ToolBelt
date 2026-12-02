using System;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using ToolBelt.Numerics;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Numerics
{
    // Regressions from review round 260 (numerics core, twentieth pass): each test failed before its fix.
    public sealed class NumericsCoreReview260Tests
    {
        // ---------- EngineeringNotation.TryParse ----------

        // The words were left to double.TryParse, which on .NET Framework takes only "NaN", "Infinity" and "-Infinity".
        public void EngineeringNotation_NaNAndInfinityWords_ParseInAnyCase()
        {
            foreach (string t in new[] { "NaN", "nan", "NAN", "+NaN", "-NaN", " nAn " })
            {
                Check.True(EngineeringNotation.TryParse(t, out double v), t);
                Check.True(double.IsNaN(v), t);
            }
            foreach (string t in new[] { "Infinity", "infinity", "+Infinity", "INFINITY", " +infinity" })
            {
                Check.True(EngineeringNotation.TryParse(t, out double v), t);
                Check.Equal(double.PositiveInfinity, v, t);
            }
            foreach (string t in new[] { "-Infinity", "-infinity", "-INFINITY" })
            {
                Check.True(EngineeringNotation.TryParse(t, out double v), t);
                Check.Equal(double.NegativeInfinity, v, t);
            }
            foreach (string t in new[] { "NaN k", "Inf", "+-NaN", "Infinityk", "∞", "1e400", "--Infinity" })
                Check.False(EngineeringNotation.TryParse(t, out _), t);
        }

        // Every digit went to BigInteger, so a long text took time quadratic in its length; past 800 significant digits
        // only whether a non-zero digit was dropped matters, and that still decides a tie.
        public void EngineeringNotation_LongDigitStrings_ParseFastAndRoundExactly()
        {
            // 1 + 2^-53, halfway between 1 and the next double.
            const string Half = "1.00000000000000011102230246251565404236316680908203125";
            string zeros = new string('0', 900);
            Check.Equal(1.0, EngineeringNotation.Parse(Half + zeros), "a tie goes to even");
            Check.Equal(1.0 + Math.Pow(2, -52), EngineeringNotation.Parse(Half + zeros + "1"), "past a tie goes up");
            Check.Equal(1000 + Math.Pow(2, -43), EngineeringNotation.Parse(Half + zeros + "1 k"), "with a prefix");
            Check.Equal(1.0, EngineeringNotation.Parse("0." + new string('9', 2000)), "nines round up");
            Check.Equal(0.0, EngineeringNotation.Parse("0." + new string('0', 3000)), "all zeros");

            // Randomized against the nearest double found exactly: a decimal near a double, padded past 800 digits.
            var rng = new Random(260);
            for (int trial = 0; trial < 2000; trial++)
            {
                double d = BitConverter.Int64BitsToDouble((long)(rng.NextDouble() * 0x7FEFFFFFFFFFFFFFL));
                string r = d.ToString("E16", CultureInfo.InvariantCulture);
                int e = r.IndexOf('E');
                var sb = new StringBuilder(r.Substring(0, e));
                for (int k = rng.Next(780, 1200); k > 0; k--) sb.Append((char)('0' + (rng.Next(4) == 0 ? rng.Next(10) : 0)));
                if (rng.Next(3) == 0) sb.Append('1');
                string text = sb + r.Substring(e);
                Check.Equal(Nearest(sb.ToString(), int.Parse(r.Substring(e + 1), CultureInfo.InvariantCulture), d), EngineeringNotation.Parse(text), text.Substring(0, 30));
            }

            string longText = "0." + new string('7', 1_000_000);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            // A million sevens is 7/9 to far below any tie, and IEEE division rounds 7/9 correctly.
            Check.Equal(7.0 / 9, EngineeringNotation.Parse(longText));
            Check.Equal(7.0 / 9000, EngineeringNotation.Parse(longText + " m"));
            Check.True(sw.ElapsedMilliseconds < 1500, $"{sw.ElapsedMilliseconds} ms for a million digits");
        }

        // ---------- LinearAlgebra.Solve and Inverse with columns far apart ----------

        // Partial pivoting on the balanced matrix took a row that elimination had filled in over the row Balance matched to
        // the column, so a component came out of a cancellation: x1 solved to −0, not −5.2e50. Graded by each row's
        // residual, found exactly, against the size of what that row adds up.
        public void LinearAlgebra_ComponentsFarApart_DoNotUnderflow()
        {
            var a = new double[,]
            {
                { 0.22154734433700662, 1.3959020968497979E-73, 0 },
                { 0.3178428119597225, 0, -2.3947361729753062E-239 },
                { -0.5179237842177618, 21990232555520, 0 },
            };
            var b = new[] { -4.936513671963618E+63, -0.5029805700774215, 0.3569464727104392 };
            double[] x = LinearAlgebra.Solve(a, b);
            Check.True(Math.Abs(x[1] / -5.247951691594223E+50 - 1) < 1e-12, "x1 = " + x[1].ToString("R", CultureInfo.InvariantCulture));
            Residuals(a, x, b, "the reviewer's case");
            double[,] inv = LinearAlgebra.Inverse(a);
            Check.True(inv[1, 0] > 1e-13 && inv[1, 0] < 1.1e-13, "inverse[1, 0] = " + inv[1, 0].ToString("R", CultureInfo.InvariantCulture));
            InverseResiduals(a, inv, "the reviewer's case");

            var rng = new Random(2600);
            int solved = 0;
            for (int trial = 0; trial < 3000; trial++)
            {
                int n = rng.Next(2, 5);
                var m = new double[n, n];
                var rhs = new double[n];
                for (int i = 0; i < n; i++)
                {
                    for (int j = 0; j < n; j++) m[i, j] = rng.Next(3) == 0 ? 0 : Wide(rng);
                    rhs[i] = rng.Next(4) == 0 ? 0 : Wide(rng);
                }
                double[] sol;
                double[,] mi;
                try { sol = LinearAlgebra.Solve(m, rhs); mi = LinearAlgebra.Inverse(m); }
                catch (InvalidOperationException) { continue; }   // singular, or elimination overflowed
                bool finite = true;
                foreach (double v in sol) finite &= !double.IsInfinity(v);
                foreach (double v in mi) finite &= !double.IsInfinity(v);
                if (!finite) continue;                              // a solution past double.MaxValue
                Residuals(m, sol, rhs, "trial " + trial);
                InverseResiduals(m, mi, "trial " + trial);
                solved++;
            }
            Check.True(solved > 1000, $"only {solved} systems solved");
        }

        private static double Wide(Random rng)
            => (rng.Next(2) == 0 ? -1 : 1) * (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(-1000, 1000));

        // Each row's |A·x − b| within 1e-9 of Σ|a·x| + |b| (exactly), or of the subnormal spacing that x itself is rounded
        // to: a component rounded to a double carries a relative error of 2^-53, or 2^-1074 absolute below the normal range.
        private static void Residuals(double[,] a, double[] x, double[] b, string what)
        {
            int n = b.Length;
            for (int i = 0; i < n; i++)
            {
                BigInteger r = -U(b[i]) * Shift, size = BigInteger.Abs(U(b[i])) * Shift, slack = BigInteger.Zero;
                for (int j = 0; j < n; j++)
                {
                    BigInteger t = U(a[i, j]) * U(x[j]);
                    r += t;
                    size += BigInteger.Abs(t);
                    slack += BigInteger.Abs(U(a[i, j]));               // |a|·2^-1074 for a component below the normal range
                }
                Check.True(BigInteger.Abs(r) * 1_000_000_000 <= size + slack * Shift * 1_000_000_000,
                    $"{what}: row {i} residual {(double)r:R} of {(double)size:R} (units of 2^-2148)");
            }
        }

        private static void InverseResiduals(double[,] a, double[,] inv, string what)
        {
            int n = a.GetLength(0);
            var col = new double[n];
            var e = new double[n];
            for (int c = 0; c < n; c++)
            {
                for (int i = 0; i < n; i++) { col[i] = inv[i, c]; e[i] = i == c ? 1 : 0; }
                Residuals(a, col, e, what + ", inverse column " + c);
            }
        }

        private static readonly BigInteger Shift = BigInteger.One << 1074;

        // ---------- Shortest at powers of two (Rounding, EngineeringNotation, Uncertainty, Vector2) ----------

        // Only the nearest decimal of each length was tried, and just above a power of two the gap below is half the one
        // above, so the nearest could fall short below while the next one up read back: a digit too many.
        public void Shortest_AtPowersOfTwo_MatchesHowNetCorePrints()
        {
            const double X = -6.070840288205404E+82;
            Check.Equal(X, Rounding.RoundToSignificantDigits(X, 16), "16 digits already");
            Check.Equal(X, Rounding.RoundToMultiple(X, 1e67), "already a multiple");
            string f = EngineeringNotation.Format(X, 16);
            Check.Equal("-6.070840288205404E+82", f, "Format at 16 digits");
            if (RuntimeInformation.FrameworkDescription.StartsWith(".NET Framework", StringComparison.Ordinal)) return;
            foreach (var type in new[] { typeof(Rounding), typeof(EngineeringNotation), typeof(Uncertainty), typeof(ToolBelt.Numerics.Vector2) })
            {
                var shortest = type.GetMethod("Shortest", BindingFlags.NonPublic | BindingFlags.Static);
                Check.NotNull(shortest, type.Name + " has Shortest");
                for (int e = -1074; e <= 1023; e++)
                {
                    double x = e < -1022 ? BitConverter.Int64BitsToDouble(1L << (e + 1074)) : BitConverter.Int64BitsToDouble((long)(e + 1023) << 52);
                    var (d, q) = ((BigInteger, int))shortest!.Invoke(null, new object[] { x })!;
                    string r = x.ToString("R", CultureInfo.InvariantCulture);
                    int ePos = r.IndexOf('E');
                    int exp = ePos < 0 ? 0 : int.Parse(r.Substring(ePos + 1), CultureInfo.InvariantCulture);
                    string mant = ePos < 0 ? r : r.Substring(0, ePos);
                    int dot = mant.IndexOf('.');
                    if (dot >= 0) { exp -= mant.Length - dot - 1; mant = mant.Remove(dot, 1); }
                    Check.Equal(Normalized(BigInteger.Parse(mant, CultureInfo.InvariantCulture), exp), Normalized(d, q), type.Name + ": 2^" + e);
                }
            }
        }

        private static (BigInteger, int) Normalized(BigInteger d, int q)
        {
            while (!d.IsZero && d % 10 == 0) { d /= 10; q++; }
            return (d, q);
        }

        // mantissa·10^exp (mantissa "d.ddd…", positive) rounded to the nearest double, ties to even, chosen from d and its
        // neighbours by comparing exact midpoints (every double is a multiple of 2^-1074).
        private static double Nearest(string mantissa, int exp, double d)
        {
            string digits = mantissa.Replace(".", "");
            int k = digits.Length - 1 - exp;                      // value = N / 10^k
            BigInteger n = BigInteger.Parse(digits, CultureInfo.InvariantCulture), num, den;
            if (k >= 0) { num = n; den = BigInteger.Pow(10, k); } else { num = n * BigInteger.Pow(10, -k); den = BigInteger.One; }
            num <<= 1075;                                          // value in units of 2^-1075
            double lo = d, hi = d;
            for (int step = 0; step < 2; step++)
            {
                double down = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(lo) - 1);
                double up = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(hi) + 1);
                if (num < (Units(lo) + Units(down)) * den) lo = down;
                if (num > (Units(hi) + Units(up)) * den && !double.IsInfinity(up)) hi = up;
            }
            double best = lo;
            for (double c = lo; c <= hi; c = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(c) + 1))
            {
                BigInteger dc = BigInteger.Abs(num - Units(c) * 2 * den), db = BigInteger.Abs(num - Units(best) * 2 * den);
                if (dc < db || (dc == db && (BitConverter.DoubleToInt64Bits(c) & 1) == 0)) best = c;
            }
            return best;
        }

        private static BigInteger U(double x) => x < 0 ? -Units(-x) : Units(x);

        // x in units of 2^-1074
        private static BigInteger Units(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int be = (int)((bits >> 52) & 0x7FF);
            long m = bits & 0xFFFFFFFFFFFFFL;
            if (be == 0) be = 1; else m |= 1L << 52;
            return (BigInteger)m << (be - 1);
        }
    }
}
