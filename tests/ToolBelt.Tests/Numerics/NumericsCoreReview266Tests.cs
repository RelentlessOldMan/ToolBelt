using System;
using System.Numerics;
using ToolBelt.Numerics;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Numerics
{
    // Regressions from review round 266 (numerics core, twenty-first pass): each test failed before its fix.
    public sealed class NumericsCoreReview266Tests
    {
        // ---------- UnitConvert ----------

        // Past 1e250 (and below 1e-250) the ratio was rounded to a double and multiplied, rounding twice.
        public void Convert_ExtremeMagnitudes_RoundOnce()
        {
            Check.Equal(3.6995235694104444E+261, UnitConvert.Convert(3.6995235694104446E+264, "m", "km"));
            // Exact ties in the subnormals go to even: 0.5, 1.5 and 2.5 times 2^-1074.
            Check.Equal(0.0, UnitConvert.Convert(512 * double.Epsilon, "B", "KiB"));
            Check.Equal(2 * double.Epsilon, UnitConvert.Convert(1536 * double.Epsilon, "B", "KiB"));
            Check.Equal(2 * double.Epsilon, UnitConvert.Convert(2560 * double.Epsilon, "B", "KiB"));
            var pairs = new (string From, string To, BigInteger Num, BigInteger Den)[]
            {
                ("m", "km", 1, 1000), ("mi", "ft", 5280, 1), ("oz", "lb", 28349523125, 453592370000),
                ("wk", "ns", BigInteger.Parse("604800000000000"), 1), ("KiB", "KB", 1024, 1000), ("in", "um", 25400, 1),
                ("ms", "h", 1, 3600000), ("deg", "grad", 400, 360), ("turn", "deg", 360, 1), ("grad", "turn", 1, 400),
            };
            var rng = new Random(266);
            foreach (var (from, to, num, den) in pairs)
                for (int trial = 0; trial < 300; trial++)
                {
                    // Magnitudes from the subnormals to MaxValue / 1e16, outside the old ±1e250 range, and inside it.
                    int e = trial % 3 == 0 ? -1074 + rng.Next(250) : trial % 3 == 1 ? 830 + rng.Next(140) : -800 + rng.Next(1600);
                    double v = (1 + rng.NextDouble()) * Math.Pow(2, e) * (rng.Next(2) == 0 ? 1 : -1);
                    if (v == 0) continue;
                    Exact(v, out BigInteger vn, out BigInteger vd);
                    Nearest(UnitConvert.Convert(v, from, to), vn * num, vd * den, from + "→" + to + " " + v.ToString("R"));
                }
        }

        // Temperatures went value ± 273.15 in doubles, with the double nearest 273.15 and a rounded 9/5 or 5/9 product:
        // 300 K was 26.850000000000023 °C, 29 K −244.14999999999998 °C, 96.57 °C 205.82599999999996 °F.
        public void Temperature_RoundsOnceWithTheScalesExactConstants()
        {
            Check.Equal(26.85, UnitConvert.Convert(300, "K", "C"));
            Check.Equal(-244.15, UnitConvert.Convert(29, "K", "C"));
            Check.Equal(205.826, UnitConvert.Convert(96.57, "C", "F"));
            // value·p/q + cn/cd, the scales' constants as exact decimals.
            var maps = new (string From, string To, int P, int Q, int Cn, int Cd)[]
            {
                ("C", "K", 1, 1, 27315, 100), ("K", "C", 1, 1, -27315, 100), ("C", "F", 9, 5, 32, 1),
                ("F", "C", 5, 9, -160, 9), ("F", "K", 5, 9, 229835, 900), ("K", "F", 9, 5, -229835, 500),
            };
            var rng = new Random(2661);
            foreach (var (from, to, p, q, cn, cd) in maps)
            {
                double zero = from == "K" ? 0 : from == "C" ? -273.15 : -459.67;
                for (int trial = 0; trial < 600; trial++)
                {
                    double v = (trial % 3) switch
                    {
                        0 => Math.Round(zero + rng.NextDouble() * 1000, rng.Next(4)),   // short decimals, as typed
                        1 => zero + rng.NextDouble() * Math.Pow(10, rng.Next(-3, 12)),
                        _ => rng.Next(-460, 5000),
                    };
                    if (!(v > zero)) continue;
                    Exact(v, out BigInteger vn, out BigInteger vd);
                    Nearest(UnitConvert.Convert(v, from, to), vn * p * cd + cn * q * vd, vd * q * cd, from + "→" + to + " " + v.ToString("R"));
                }
            }
        }

        // The double nearest absolute zero stands for it: −459.67 °F came back as a negative kelvin once rounded once.
        public void Temperature_AbsoluteZero_MapsToAbsoluteZero()
        {
            Check.Equal(0.0, UnitConvert.Convert(-459.67, "F", "K"));
            Check.Equal(0.0, UnitConvert.Convert(-273.15, "C", "K"));
            Check.Equal(-273.15, UnitConvert.Convert(-459.67, "F", "C"));
            Check.Equal(-459.67, UnitConvert.Convert(-273.15, "C", "F"));
            Check.Equal(-459.67, UnitConvert.Convert(0, "K", "F"));
            Check.Equal(-273.15, UnitConvert.Convert(0, "K", "C"));
            Check.True(UnitConvert.Convert(-459.66999999999996, "F", "K") > 0, "just above absolute zero");
        }

        // ---------- Differentiation ----------

        // When 2·dx overflowed, the quotient was halved after rounding: subnormal derivatives rounded twice.
        public void Sample_SpacingPastHalfMaxValue_RoundsOnce()
        {
            double y2 = 2.6 * Math.Pow(2, -51), dx = Math.Pow(2, 1023);
            Check.Equal(double.Epsilon, Differentiation.Sample(new[] { 0, 0, y2 }, dx)[1]);
            var rng = new Random(2662);
            for (int trial = 0; trial < 2000; trial++)
            {
                double t = (1 + rng.NextDouble()) * Math.Pow(2, -60 + rng.Next(30)) * (rng.Next(2) == 0 ? 1 : -1);
                double h = (1 + rng.NextDouble() * 0.999) * Math.Pow(2, 1023);
                double d = Differentiation.Sample(new[] { 0, rng.NextDouble(), t }, h)[1];
                Exact(t, out BigInteger tn, out BigInteger td);
                Exact(h, out BigInteger hn, out BigInteger hd);
                Nearest(d, tn * hd, td * hn * 2, t.ToString("R") + " / 2·" + h.ToString("R"));
            }
        }

        // A step over MaxValue / 2 overflowed the 2h width and RichardsonDerivative returned NaN. Since round 336 such a
        // width is taken, and x + h past the range steps toward zero instead; only a step that is not finite names h.
        public void RichardsonDerivative_StepOverflowingTheWidth_NamesTheStep()
        {
            Check.Equal(1.0, Differentiation.RichardsonDerivative(x => x, 0, 1e308));
            Check.Equal(1.0, Differentiation.RichardsonDerivative(x => x, 1, 9e307));
            Check.Equal(1.0, Differentiation.RichardsonDerivative(x => x, 0, 8e307));
            Check.Equal(1.0, Differentiation.RichardsonDerivative(x => x, 1e308, 1e308));
            Check.Equal("h", Check.Throws<ArgumentOutOfRangeException>(() => Differentiation.RichardsonDerivative(x => x, 0, double.PositiveInfinity)).ParamName);
        }

        // ---------- Integration.AdaptiveSimpson ----------

        // Past 50 levels a piece was accepted whatever its error: 1/x on [1e-20, 1] came to 6944.95, not 46.05.
        public void AdaptiveSimpson_SingularityPastFiftyLevels_MeetsTheTolerance()
        {
            Check.Close(Math.Log(1e20), Integration.AdaptiveSimpson(x => 1 / x, 1e-20, 1, 1e-8), 1e-7);
            Check.Close(2 - 2e-150, Integration.AdaptiveSimpson(x => 1 / Math.Sqrt(x), 1e-300, 1, 1e-8), 1e-7);
            Check.Close(10 * (1 - Math.Pow(1e-300, 0.1)), Integration.AdaptiveSimpson(x => Math.Pow(x, -0.9), 1e-300, 1, 1e-8), 1e-7);
            // A jump on a wide range is resolved past 50 levels too, to the tolerance.
            Check.Close(1e6 - 333333.3, Integration.AdaptiveSimpson(x => x < 333333.3 ? 0 : 1, 0, 1e6, 1e-10), 1e-9);
        }

        // An error that subdividing to the spacing of doubles cannot bring within the tolerance throws, as documented.
        public void AdaptiveSimpson_ErrorUnresolvedAtTheDoubleGrid_Throws()
        {
            // ±1e10 by the parity of each double's last bit, on a stretch of 4096 doubles from 1.
            double end = 1 + Math.Pow(2, -40);
            Func<double, double> f = x => x >= 1 && x < end ? ((BitConverter.DoubleToInt64Bits(x) & 1) == 0 ? 1e10 : -1e10) : 0;
            Check.Throws<InvalidOperationException>(() => Integration.AdaptiveSimpson(f, 0, 2, 1e-10));
            // And past the double range, where the integral is taken again scaled down (1e10 over 2^1006 overflows).
            double lo = Math.Pow(2, 1000), hi = lo * end;
            Func<double, double> g = x => x >= lo && x < hi ? ((BitConverter.DoubleToInt64Bits(x) & 1) == 0 ? 1e30 : -1e30) : 1e10;
            Check.Throws<InvalidOperationException>(() => Integration.AdaptiveSimpson(g, 0, Math.Pow(2, 1006), 1e-10));
        }

        // A jump split down to adjacent doubles is accepted there, its error within the round-off of the integral.
        public void AdaptiveSimpson_JumpAtTheDoubleGrid_IsAcceptedThere()
        {
            Check.Close(1e10, Integration.AdaptiveSimpson(x => x < 1 ? 0 : 1e10, 0, 2, 1e-10), 1e-4);
        }

        // ---------- helpers ----------

        private static void Exact(double value, out BigInteger n, out BigInteger d)
        {
            long bits = BitConverter.DoubleToInt64Bits(value);
            int exponent = (int)((bits >> 52) & 0x7FF);
            long mantissa = bits & 0xFFFFFFFFFFFFFL;
            if (exponent == 0) exponent = 1; else mantissa |= 1L << 52;
            n = bits < 0 ? -mantissa : mantissa;
            d = BigInteger.One;
            int e = exponent - 1075;
            if (e >= 0) n <<= e; else d <<= -e;
        }

        // r is the double nearest n / d: no neighbour of r is closer, and one as close (a tie) is odd.
        private static void Nearest(double r, BigInteger n, BigInteger d, string what)
        {
            Check.True(!double.IsNaN(r) && !double.IsInfinity(r), what + ": " + r.ToString("R"));
            if (d.Sign < 0) { n = -n; d = -d; }
            BigInteger Gap(double c)
            {
                Exact(c, out BigInteger cn, out BigInteger cd);
                return BigInteger.Abs(n * cd - cn * d) * (BigInteger.One << 1100) / cd; // |n/d − c|·d, scaled
            }
            BigInteger g = Gap(r);
            foreach (double c in new[] { Step(r, 1), Step(r, -1) })
                if (!double.IsInfinity(c))
                {
                    BigInteger gc = Gap(c);
                    Check.True(g < gc || g == gc && (BitConverter.DoubleToInt64Bits(r) & 1) == 0,
                        what + ": " + r.ToString("R") + " but " + c.ToString("R") + " is closer or a tie's even one");
                }
        }

        private static double Step(double r, int dir)
        {
            if (r == 0) return dir * double.Epsilon;
            long bits = BitConverter.DoubleToInt64Bits(r);
            return BitConverter.Int64BitsToDouble(bits + ((r > 0) == (dir > 0) ? 1 : -1));
        }
    }
}
