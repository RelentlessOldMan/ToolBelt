using System;
using System.Globalization;
using System.Linq;
using ToolBelt.Collections;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Collections
{
    /// <summary>Round 306 review regressions (collections, eighteenth pass): each failed on the code before its fix.</summary>
    public sealed class CollectionsReview306Tests
    {
        // With a NaN or ±∞ in a group, Sum and Mean came from a plain running sum, so they hung on the order:
        // {1e308, 1e308, −∞} overflowed to +∞ before the −∞ and gave NaN, where {−∞, 1e308, 1e308} gave −∞. Graded over
        // random groups of huge finite values with infinities and NaNs mixed in, each summarized in several orders,
        // against the sum IEEE arithmetic gives the exact values (the finite part is finite, so only the non-finite ones
        // decide it).
        public void Summarize_NonFiniteGroup_SumAndMeanDoNotDependOnOrder()
        {
            var rng = new Random(306);
            double[] pool = { 1e308, -1e308, double.MaxValue, -double.MaxValue, 1.0, double.PositiveInfinity, double.NegativeInfinity, double.NaN };
            for (int trial = 0; trial < 2000; trial++)
            {
                double[] values = Enumerable.Range(0, rng.Next(1, 7)).Select(_ => pool[rng.Next(pool.Length)]).ToArray();
                bool nan = values.Any(double.IsNaN), pos = values.Any(double.IsPositiveInfinity), neg = values.Any(double.IsNegativeInfinity);
                if (!nan && !pos && !neg) continue;
                double expected = nan || (pos && neg) ? double.NaN : pos ? double.PositiveInfinity : double.NegativeInfinity;
                for (int order = 0; order < 4; order++)
                {
                    double[] shuffled = values.OrderBy(_ => rng.Next()).ToArray();
                    GroupSummary<int> s = Aggregation.Summarize(shuffled, _ => 0, v => v).Single();
                    string label = string.Join(", ", shuffled.Select(Show));
                    Check.True(expected.Equals(s.Sum), "Sum of {" + label + "} was " + Show(s.Sum));
                    Check.True(expected.Equals(s.Mean), "Mean of {" + label + "} was " + Show(s.Mean));
                }
            }
        }

        private static string Show(double v) => v.ToString("R", CultureInfo.InvariantCulture);
    }
}
