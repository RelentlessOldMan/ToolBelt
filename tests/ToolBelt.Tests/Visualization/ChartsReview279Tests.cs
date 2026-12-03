using System;
using System.Linq;
using ToolBelt.Visualization;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Visualization
{
    // Regressions from review round 279 (charts, twenty-third pass): each test failed before its fix.
    public sealed class ChartsReview279Tests
    {
        // ---------- AxisTicks.Time: one label form per axis ----------

        // The form was chosen per tick, so ticks either side of 2^53 s mixed h:mm:ss and exponent seconds on one axis:
        // Time(9.007e15, 9.0074e15) read "2501904000000:00:00 | 2501952000000:00:00 | 9.0072e+15s | …". An axis whose
        // largest magnitude reaches 2^53 s is labelled in exponent form throughout, as the comment says.
        public void Time_AxisAcross2To53_UsesOneLabelForm()
        {
            foreach ((double lo, double hi) in new[] { (9.007e15, 9.0074e15), (9007199254740000.0, 9007199254741000.0), (-9.0074e15, -9.007e15), (-1e16, 1e16), (0.0, 1e16) })
                OneForm(lo, hi, 6, $"Time({lo:R}, {hi:R})");

            // A tick at 0 reads "0s" (exponent form had no digits for it: Log10(0) is -infinity, which an overflow-checked
            // build refuses to convert).
            foreach ((double lo, double hi) in new[] { (-1e16, 1e16), (-3e20, 2e20), (0.0, 1e16) })
            {
                TickSet z = AxisTicks.Time(lo, hi, 6);
                int at = z.Values.ToList().IndexOf(0);
                Check.True(at >= 0, $"Time({lo:R}, {hi:R}) has a tick at 0: " + string.Join(" | ", z.Labels));
                Check.Equal("0s", z.Labels[at], $"Time({lo:R}, {hi:R})");
            }

            var rng = new Random(2791);
            for (int t = 0; t < 4000; t++)
            {
                double centre = 9007199254740992.0 * Math.Pow(2, rng.NextDouble() * 2 - 1) * (rng.Next(2) == 0 ? 1 : -1);
                double width = Math.Pow(10, 2 + rng.NextDouble() * 15);
                double lo = centre - width * rng.NextDouble(), hi = lo + width;
                if (rng.Next(6) == 0) lo = rng.Next(2) == 0 ? 0 : -hi;
                OneForm(lo, hi, 2 + rng.Next(9), $"trial {t}: Time({lo:R}, {hi:R})");
            }
        }

        private static void OneForm(double lo, double hi, int maxTicks, string what)
        {
            TickSet ts = AxisTicks.Time(lo, hi, maxTicks);
            string all = string.Join(" | ", ts.Labels);
            bool big = Math.Max(Math.Abs(lo), Math.Abs(hi)) >= 9007199254740992.0
                || ts.Values.Any(v => Math.Abs(v) >= 9007199254740992.0);
            int colon = ts.Labels.Count(l => l.Contains(':'));
            Check.True(colon == 0 || colon == ts.Count, what + ": mixed forms " + all);
            if (big) Check.Equal(0, colon, what + ": h:mm:ss on an axis past 2^53 s, " + all);
        }

        // ---------- TimingSignal.Clock: the cycle cap ----------

        // The cap tested the rounded count, so a window a hair over 100,000 periods, where (end − start) / period rounds
        // down onto 100,000, drew 100,001 cycles since round 277 kept the last edge. The cap holds on the edges drawn now.
        public void Clock_PastTheCycleCap_Throws()
        {
            var rng = new Random(2792);
            int found = 0;
            for (int t = 0; t < 200000 && found < 20; t++)
            {
                double period = Math.Round(0.01 + rng.NextDouble() * 5, rng.Next(1, 6));
                double start = Math.Round((rng.NextDouble() - 0.5) * 100, rng.Next(0, 4));
                double end = start + 100_000 * period;
                end = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(end) + rng.Next(4));
                if (Math.Ceiling((end - start) / period) != 100_000) continue;
                int edges = 0;
                while (start + edges * period < end) edges++;
                if (edges <= 100_000) continue;
                found++;
                var e = Check.Throws<ArgumentException>(() => TimingSignal.Clock("c", period, start, end));
                Check.Equal("period", e.ParamName, $"period {period:R}, {start:R} to {end:R}");
            }
            Check.True(found > 0, "no window a hair over 100,000 periods was found");
            // Exactly 100,000 cycles still draw.
            Check.Equal(100_000, TimingSignal.Clock("c", 1, 0, 100_000).Changes.Count(c => c.Value == "1"));
        }
    }
}
