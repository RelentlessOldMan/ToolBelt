using System;
using System.Globalization;
using System.Numerics;
using ToolBelt.Numerics;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Numerics
{
    // Regressions from review round 330 (numerics core, twenty-fourth pass): each test failed before its fix.
    public sealed class NumericsCoreReview330Tests
    {
        // ---------- UnitConvert.TryParse: the number read exactly ----------

        // .NET Framework's double.TryParse is not correctly rounded, and TryParse used it as is: "5.39205e252 m" came back
        // an ulp low there and "22239411142300540e-334 m", a subnormal, about 1,000 ulps off. Graded against the nearest
        // double found exactly, by stepping from the framework's parse.
        public void UnitConvert_TryParse_IsCorrectlyRounded()
        {
            foreach (string text in new[] { "5.39205e252", "22239411142300540e-334", "-5.39205e252", "4.9406564584124654e-324",
                         "2.4703282292062328e-324", "1.7976931348623157e308", "2.2250738585072011e-308" })
            {
                Check.True(UnitConvert.TryParse(text + " m", out double v, out string unit), text);
                Check.Equal("m", unit);
                Check.Equal(BitConverter.DoubleToInt64Bits(Nearest(text)), BitConverter.DoubleToInt64Bits(v), text);
            }
            // Past the 800 digits kept: 1 + 2^-53 exactly is a tie (to 1), and a 1 far past it breaks it upward.
            string half = "1.00000000000000011102230246251565404236316680908203125";
            foreach (string text in new[] { half, half + new string('0', 900) + "1", half + new string('0', 900), "0." + new string('0', 900) + "5e905" })
            {
                Check.True(UnitConvert.TryParse(text + " g", out double v, out _), text.Length.ToString(CultureInfo.InvariantCulture));
                Check.Equal(BitConverter.DoubleToInt64Bits(Nearest(text)), BitConverter.DoubleToInt64Bits(v), text.Length.ToString(CultureInfo.InvariantCulture));
            }
            // MaxValue plus half its ulp, exactly (a tie, to even: ∞), a hair above it and a hair below.
            string overflow = "179769313486231580793728971405303415079934132710037826936173778980444968292764750946649017977587207096330286416692887910946555547851940402630657488671505820681908902000708383676273854845817711531764475730270069855571366959622842914819860834936475292719074168444365510704342711559699508093042880177904174497792";
            Check.False(UnitConvert.TryParse(overflow + " m", out _, out _), "the overflow tie");
            Check.False(UnitConvert.TryParse("1.797693134862315807937289714053034150799341328e308 m", out _, out _), "past the tie");
            Check.Equal(double.MaxValue, UnitConvert.TryParse("1.797693134862315807937289714053034150799341327e308 m", out double below, out _) ? below : 0);
            Check.Equal(1.0000000000000002, UnitConvert.TryParse(half + new string('0', 900) + "1 g", out double up, out _) ? up : 0);
            var rng = new Random(3301);
            int graded = 0;
            for (int trial = 0; trial < 100000; trial++)
            {
                int digits = 1 + rng.Next(trial % 50 == 0 ? 60 : 20);
                var sb = new System.Text.StringBuilder();
                if (rng.Next(4) == 0) sb.Append(rng.Next(2) == 0 ? '-' : '+');
                int start = sb.Length;
                sb.Append((char)('1' + rng.Next(9)));
                for (int k = 1; k < digits; k++) sb.Append((char)('0' + rng.Next(10)));
                int pointAt = rng.Next(digits + 1);
                if (pointAt < digits && rng.Next(2) == 0) sb.Insert(start + pointAt, '.');
                int e = rng.Next(3) switch { 0 => rng.Next(-345, -300), 1 => rng.Next(280, 310), _ => rng.Next(-30, 30) };
                sb.Append('e').Append(e.ToString(CultureInfo.InvariantCulture));
                string text = sb.ToString();
                double want = Nearest(text);
                bool ok = UnitConvert.TryParse(text + " km", out double got, out _);
                if (double.IsInfinity(want)) { Check.False(ok, text); continue; }
                Check.True(ok, text);
                Check.Equal(BitConverter.DoubleToInt64Bits(want), BitConverter.DoubleToInt64Bits(got), text);
                graded++;
            }
            Check.True(graded > 80000, "graded " + graded);
        }

        // The double nearest a decimal (ties to even; ∞ from MaxValue plus half its ulp), stepping from double.Parse.
        private static double Nearest(string text)
        {
            bool negative = text[0] == '-';
            string t = text.TrimStart('+', '-');
            int ePos = t.IndexOfAny(new[] { 'e', 'E' });
            int exp = ePos < 0 ? 0 : int.Parse(t.Substring(ePos + 1), CultureInfo.InvariantCulture);
            string mant = ePos < 0 ? t : t.Substring(0, ePos);
            int point = mant.IndexOf('.');
            if (point >= 0) { exp -= mant.Length - point - 1; mant = mant.Remove(point, 1); }
            BigInteger n = BigInteger.Parse(mant, CultureInfo.InvariantCulture), d = BigInteger.One;
            if (exp >= 0) n *= BigInteger.Pow(10, exp); else d = BigInteger.Pow(10, -exp);
            BigInteger overflow = (BigInteger.One << 1024) - (BigInteger.One << 970);
            if (n >= overflow * d) return negative ? double.NegativeInfinity : double.PositiveInfinity;
            double guess = Math.Abs(double.Parse(t, NumberStyles.Float, CultureInfo.InvariantCulture));
            if (double.IsInfinity(guess)) guess = double.MaxValue;
            while (true)
            {
                BigInteger here = Distance(n, d, guess);
                if (guess < double.MaxValue)
                {
                    double up = Step(guess, 1);
                    int c = here.CompareTo(Distance(n, d, up));
                    if (c > 0 || (c == 0 && Odd(guess))) { guess = up; continue; }
                }
                if (guess > 0)
                {
                    double down = Step(guess, -1);
                    int c = here.CompareTo(Distance(n, d, down));
                    if (c > 0 || (c == 0 && Odd(guess))) { guess = down; continue; }
                }
                break;
            }
            return negative ? -guess : guess;
        }

        private static bool Odd(double v) => (BitConverter.DoubleToInt64Bits(v) & 1) == 1;

        private static double Step(double v, int by) => BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(v) + by);

        // |n/d − v|·d·2^1074, exact.
        private static BigInteger Distance(BigInteger n, BigInteger d, double v) => BigInteger.Abs((n << 1074) - Scaled(v) * d);

        // A finite double ≥ 0 times 2^1074, an integer.
        private static BigInteger Scaled(double v)
        {
            long bits = BitConverter.DoubleToInt64Bits(v);
            int ex = (int)((bits >> 52) & 0x7FF);
            long m = bits & 0xFFFFFFFFFFFFFL;
            if (ex == 0) ex = 1; else m |= 1L << 52;
            return new BigInteger(m) << (ex - 1);
        }

        private static BigInteger Signed(double v) => v < 0 ? -Scaled(-v) : Scaled(v);

        // ---------- ToleranceCheck: distances that round to the same double ----------

        // 1e17 − 0 and 1e17 − (−1) are both 1e17 in doubles, and the first sample won the tie: {0, −1} below [1e17, 2e17]
        // reported index 0, though −1 is further out. Graded against exact distances.
        public void ToleranceCheck_RoundingTies_PickTheFurthest()
        {
            Check.Equal(1, ToleranceCheck.Evaluate(new double[] { 0, -1 }, 1e17, 2e17).WorstViolationIndex);
            Check.Equal(1, ToleranceCheck.Evaluate(new double[] { 0, 1 }, -2e17, -1e17).WorstViolationIndex);
            Check.Equal(1, ToleranceCheck.Evaluate(new double[] { 2e17 + 16, 2e17 + 32, 1e17 - 8 }, 1e17, 2e17).WorstViolationIndex);
            // Both distances overflow, and their halves round to the same 2^1023: the halves' rounding decides.
            double far = Math.Pow(2, 971), further = Math.Pow(2, 971) + Math.Pow(2, 919);
            Check.Equal(1, ToleranceCheck.Evaluate(new[] { -far, -further }, double.MaxValue, double.MaxValue).WorstViolationIndex);
            Check.Equal(1, ToleranceCheck.Evaluate(new[] { far, further }, -double.MaxValue, -double.MaxValue).WorstViolationIndex);
            var rng = new Random(3302);
            int ties = 0;
            for (int trial = 0; trial < 100000; trial++)
            {
                double scale = Math.Pow(2, rng.Next(-1000, 1000));
                double lower = (rng.NextDouble() - 0.5) * scale, upper = lower + rng.NextDouble() * scale;
                var xs = new double[2 + rng.Next(6)];
                for (int i = 0; i < xs.Length; i++)
                {
                    double edge = rng.Next(2) == 0 ? lower : upper;
                    // Near 0 against limits far from it: the distances' spacing is far coarser than the samples', so
                    // they round to the same double.
                    int pick = rng.Next(4);
                    xs[i] = pick == 0 ? (rng.NextDouble() - 0.5) * 3 * scale
                        : pick == 1 ? (rng.NextDouble() - 0.5) * scale * Math.Pow(2, -rng.Next(45, 60))
                        : edge + (rng.NextDouble() - 0.5) * scale * Math.Pow(2, -rng.Next(80));
                }
                int want = -1;
                BigInteger best = BigInteger.Zero, lo = Signed(lower), hi = Signed(upper);
                double bestRounded = 0;
                bool tie = false;
                for (int i = 0; i < xs.Length; i++)
                {
                    BigInteger x = Signed(xs[i]);
                    BigInteger dist = x < lo ? lo - x : x > hi ? x - hi : BigInteger.Zero;
                    double rounded = xs[i] < lower ? lower - xs[i] : xs[i] > upper ? xs[i] - upper : 0;
                    if (dist > best) { tie |= want >= 0 && rounded == bestRounded; best = dist; want = i; bestRounded = rounded; }
                    else if (dist > 0 && rounded == bestRounded) tie = true;
                }
                if (tie) ties++;
                var r = ToleranceCheck.Evaluate(xs, lower, upper);
                Check.Equal(want, r.WorstViolationIndex, string.Join(", ", Array.ConvertAll(xs, v => v.ToString("R", CultureInfo.InvariantCulture)))
                    + " in [" + lower.ToString("R", CultureInfo.InvariantCulture) + ", " + upper.ToString("R", CultureInfo.InvariantCulture) + "]");
            }
            Check.True(ties > 1000, "too few rounding ties: " + ties);
        }

        // ---------- Integration.AdaptiveSimpson: reversed bounds ----------

        // The check that accepts a piece at the depth limit once its points stop being distinct doubles tested
        // "a < left < mid < right < b", never true for reversed bounds: every such piece was accepted and its error
        // counted, so (x => 1/x, 1, 1e-20) threw where (x => 1/x, 1e-20, 1) gave 46.05.
        public void AdaptiveSimpson_ReversedBounds_NegateTheForwardIntegral()
        {
            var cases = new (Func<double, double> F, double A, double B)[]
            {
                (x => 1 / x, 1e-20, 1),
                (x => 1 / Math.Sqrt(x), 1e-30, 4),
                (x => x < 0.3 ? 0 : 1, 0, 1),
                (x => 1 / (x * x), 1e-6, 1),
            };
            foreach (var (f, a, b) in cases)
            {
                double forward = Integration.AdaptiveSimpson(f, a, b);
                double backward = Integration.AdaptiveSimpson(f, b, a);
                Check.True(Math.Abs(forward + backward) <= 1e-9 * Math.Max(1, Math.Abs(forward)), $"[{a}, {b}]: {forward} and {backward}");
            }
            Check.True(Math.Abs(Integration.AdaptiveSimpson(x => 1 / x, 1, 1e-20) + 20 * Math.Log(10)) < 1e-8);
        }
    }
}
