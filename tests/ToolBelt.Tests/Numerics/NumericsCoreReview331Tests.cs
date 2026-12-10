using System;
using System.Globalization;
using ToolBelt.Numerics;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Numerics
{
    // Regressions from review round 331 (numerics core, twenty-fifth pass): each test failed before its fix.
    public sealed class NumericsCoreReview331Tests
    {
        // ---------- Differentiation: a difference that overflows though the slope does not ----------

        // f(x + h) − f(x − h) overflowed for values near ±MaxValue of opposite sign, though the slope is in range:
        // Derivative(x => 1e303·(x − 1e10), 1e10) gave ∞ for 1e303, and RichardsonDerivative(x => 1e300·x, 0, h: 1e8) −∞
        // for 1e300. Graded over random straight lines, whose slope every difference gives.
        public void Derivative_DifferenceOverflows_SlopeIsFinite()
        {
            Close(1e303, Differentiation.Derivative(x => 1e303 * (x - 1e10), 1e10), "Derivative, 1e303");
            Close(1e300, Differentiation.Derivative(x => 1e300 * x, 0, h: 1e8), "Derivative, 1e300");
            Close(1e300, Differentiation.RichardsonDerivative(x => 1e300 * x, 0, h: 1e8), "Richardson, 1e300");
            // The extrapolation (4·d2 − d1) / 3 overflowed for slopes past a quarter of MaxValue.
            Close(1e308, Differentiation.RichardsonDerivative(x => 1e308 * x, 0, h: 1), "Richardson, 1e308");
            Close(-1.5e308, Differentiation.RichardsonDerivative(x => -1.5e308 * x, 0, h: 0.5), "Richardson, -1.5e308");
            // One-sided, past MaxValue: the difference toward zero overflows.
            Close(1.5, Differentiation.RichardsonDerivative(x => 1.5 * (x - 1.1e308), 1.7e308, h: 1.2e308), "one-sided");
            // The half step's difference alone overflowing needs a curve: a straight line through f(x ± h) in range keeps
            // f(x ± h/2) under half of it. Scaling f by 2^-10 must scale the estimate exactly, both centred and one-sided.
            const double M = double.MaxValue;
            Func<double, double> centred = x => 0.9 * M * Math.Tanh(x), oneSided = x => 0.9 * M * Math.Tanh((x - 1.4e308) / 1e307);
            Check.Equal(Differentiation.RichardsonDerivative(x => centred(x) / 1024, 0, h: 10) * 1024, Differentiation.RichardsonDerivative(centred, 0, h: 10));
            Check.Equal(Differentiation.RichardsonDerivative(x => oneSided(x) / 1024, 1.7e308, h: 1.2e308) * 1024,
                Differentiation.RichardsonDerivative(oneSided, 1.7e308, h: 1.2e308));
            var rng = new Random(3311);
            int graded = 0;
            for (int trial = 0; trial < 20000; trial++)
            {
                double slope = (rng.Next(2) == 0 ? 1 : -1) * (1 + rng.NextDouble()) * Math.Pow(2, rng.Next(-60, 1023));
                // f(c ± h) near ±MaxValue·u for u in (0.5, 1): the difference overflows, f does not.
                double h = double.MaxValue * (0.5 + 0.49 * rng.NextDouble()) / Math.Abs(slope);
                if (double.IsInfinity(h) || h > 1e300) continue;
                double c = (rng.NextDouble() - 0.5) * h * Math.Pow(2, -rng.Next(1, 40));
                Func<double, double> f = x => slope * (x - c);
                double at = c + (rng.NextDouble() - 0.5) * h * 1e-6;
                if (double.IsInfinity(f(at + h)) || double.IsInfinity(f(at - h))) continue;
                Close(slope, Differentiation.Derivative(f, at, h), "Derivative " + slope.ToString("R", CultureInfo.InvariantCulture));
                Close(slope, Differentiation.RichardsonDerivative(f, at, h), "Richardson " + slope.ToString("R", CultureInfo.InvariantCulture));
                graded++;
            }
            Check.True(graded > 15000, "graded " + graded);
        }

        private static void Close(double expected, double actual, string what) =>
            Check.True(Math.Abs(actual - expected) <= 1e-9 * Math.Abs(expected), $"{what}: {actual.ToString("R", CultureInfo.InvariantCulture)}");

        // ---------- The exponent read before the digits' own shift ----------

        // Round 330's exact read saturated the exponent at 1e6 before taking off the fraction's digits, so a fraction of a
        // million digits read "0." + 1,000,000 zeros + "1e1000005" as 0.1, not 1e4, and "1" + 1,200,000 zeros +
        // "e-1500000" (1e-300000, which rounds to 0) was refused as an overflow. EngineeringNotation had the same cap.
        public void LongDecimals_ExponentAndDigits_Balance()
        {
            string tenThousand = "0." + new string('0', 1_000_000) + "1e1000005";
            string tiny = "1" + new string('0', 1_200_000) + "e-1500000";
            string huge = "0." + new string('0', 1_200_000) + "1e1200310";
            Check.True(UnitConvert.TryParse(tenThousand + " m", out double v, out _), "UnitConvert 1e4");
            Check.Equal(1e4, v);
            Check.True(UnitConvert.TryParse(tiny + " m", out v, out _), "UnitConvert tiny");
            Check.Equal(0.0, v);
            Check.False(UnitConvert.TryParse(huge + " m", out v, out _), "UnitConvert 1e310");
            Check.Equal(0.0, v);
            Check.True(EngineeringNotation.TryParse(tenThousand, out v), "EngineeringNotation 1e4");
            Check.Equal(1e4, v);
            Check.True(EngineeringNotation.TryParse(tenThousand + " k", out v), "EngineeringNotation 1e4 k");
            Check.Equal(1e7, v);
            Check.True(EngineeringNotation.TryParse(tiny, out v), "EngineeringNotation tiny");
            Check.Equal(0.0, v);
            Check.True(EngineeringNotation.TryParse(tiny + " k", out v), "EngineeringNotation tiny k");
            Check.Equal(0.0, v);
            Check.False(EngineeringNotation.TryParse(huge, out v), "EngineeringNotation 1e310");
            Check.Equal(0.0, v);
        }

        // Neither parser asks double.TryParse to check the text now, so their own grammar must refuse what it refused.
        public void Parsers_Grammar_MatchesDoubleParse()
        {
            string[] refused = { ".", "+", "-", "e5", ".e5", "1e", "1e+", "1E-", "1.2.3", "1-2", "1+2", "1e5e3", "1e5.3", "1e-5.3", "1e-5e3", "1..2", "--1", "+-1" };
            string[] taken = { ".5", "5.", "+5e-0", "-0.5E+3", "007", "1e0005", "0.000e9" };
            foreach (string t in refused)
            {
                Check.False(UnitConvert.TryParse(t + " m", out double v, out _), "UnitConvert " + t);
                Check.Equal(0.0, v);
                Check.False(EngineeringNotation.TryParse(t, out v), "EngineeringNotation " + t);
                Check.Equal(0.0, v);
                Check.False(EngineeringNotation.TryParse(t + " k", out v), "EngineeringNotation " + t + " k");
                Check.False(double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out _), "double " + t);
            }
            foreach (string t in taken)
            {
                double want = double.Parse(t, NumberStyles.Float, CultureInfo.InvariantCulture);
                Check.True(UnitConvert.TryParse(t + " m", out double v, out _), "UnitConvert " + t);
                Check.Equal(want, v);
                Check.True(EngineeringNotation.TryParse(t, out v), "EngineeringNotation " + t);
                Check.Equal(want, v);
            }
            foreach (string t in new[] { "NaN k", "Infinity k", "Infinity m" }) Check.False(EngineeringNotation.TryParse(t, out _), t);
        }
    }
}
