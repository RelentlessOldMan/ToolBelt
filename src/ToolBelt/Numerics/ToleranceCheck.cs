// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;

namespace ToolBelt.Numerics
{
    /// <summary>The outcome of evaluating a series against tolerance limits.</summary>
    public sealed class ToleranceResult
    {
        internal ToleranceResult(bool pass, int violationCount, int firstViolationIndex, int worstViolationIndex, double worstDeviation)
        {
            Pass = pass;
            ViolationCount = violationCount;
            FirstViolationIndex = firstViolationIndex;
            WorstViolationIndex = worstViolationIndex;
            WorstDeviation = worstDeviation;
        }

        public bool Pass { get; }
        public int ViolationCount { get; }
        /// <summary>Index of the first out-of-limits sample, or -1 if none.</summary>
        public int FirstViolationIndex { get; }
        /// <summary>Index of the sample furthest outside the limits, or -1 if none.</summary>
        public int WorstViolationIndex { get; }
        /// <summary>How far the worst sample was outside its limit (0 if all pass). Infinite for a NaN or infinite sample,
        /// and for a distance past double.MaxValue (the worst index is still the furthest sample).</summary>
        public double WorstDeviation { get; }
    }

    /// <summary>
    /// Evaluates a series against lower/upper limits, reporting the count and location of violations and the
    /// worst deviation. Eliminates a mountain of ad-hoc comparison code and produces consistent, reportable
    /// output. A NaN sample is a violation with infinite deviation (it is not within any limits); the limits
    /// must not be NaN (pass ±infinity for a one-sided check). Among deviations past the double range, the worst is
    /// still the sample furthest out; NaN and infinite samples tie, and the first of them wins.
    /// </summary>
    public static class ToleranceCheck
    {
        public static ToleranceResult Evaluate(IReadOnlyList<double> series, double lowerLimit, double upperLimit)
        {
            if (series is null) throw new ArgumentNullException(nameof(series));
            if (double.IsNaN(lowerLimit)) throw new ArgumentOutOfRangeException(nameof(lowerLimit), lowerLimit, "Limit is NaN.");
            if (double.IsNaN(upperLimit)) throw new ArgumentOutOfRangeException(nameof(upperLimit), upperLimit, "Limit is NaN.");
            if (lowerLimit > upperLimit) throw new ArgumentException("lowerLimit must not exceed upperLimit.", nameof(lowerLimit));

            int count = 0, first = -1, worstIndex = -1;
            double worstDeviation = 0, worstHalf = 0, worstError = 0;
            for (int i = 0; i < series.Count; i++)
            {
                double v = series[i];
                double error = 0;
                double deviation = double.IsNaN(v) ? double.PositiveInfinity
                    : v < lowerLimit ? Difference(lowerLimit, v, out error) : (v > upperLimit ? Difference(v, upperLimit, out error) : 0);
                if (deviation > 0)
                {
                    count++;
                    if (first < 0) first = i;
                    // Distances past double.MaxValue overflow to ∞ and tied with the first one; halves decide those. Past an
                    // infinite limit (both +∞, or both −∞) every distance is ∞ and so was every half, so the first sample was
                    // reported as the worst: the sample itself decides there.
                    // Distances that round to the same double tied too ({0, −1} past [1e17, 2e17] reported 0): the rounding
                    // error of each difference, exact while it does not overflow, decides those.
                    double halfError = 0;
                    double half = double.IsNaN(v) ? double.PositiveInfinity
                        : v < lowerLimit ? (double.IsInfinity(lowerLimit) ? -0.5 * v : Difference(0.5 * lowerLimit, 0.5 * v, out halfError))
                        : double.IsInfinity(upperLimit) ? 0.5 * v : Difference(0.5 * v, 0.5 * upperLimit, out halfError);
                    if (double.IsInfinity(deviation)) error = halfError;
                    if (deviation > worstDeviation
                        || (double.IsInfinity(deviation) && (half > worstHalf || (half == worstHalf && error > worstError)))
                        || (deviation == worstDeviation && !double.IsInfinity(deviation) && error > worstError))
                    { worstDeviation = deviation; worstHalf = half; worstError = error; worstIndex = i; }
                }
            }
            return new ToleranceResult(count == 0, count, first, worstIndex, worstDeviation);
        }

        // a − b rounded, with the part the rounding lost (Knuth's two-sum, exact while nothing overflows; an overflowing
        // distance takes its halves' error instead, and an infinite operand gives 0).
        private static double Difference(double a, double b, out double error)
        {
            double d = a - b;
            if (double.IsInfinity(a) || double.IsInfinity(b)) { error = 0; return d; }
            double bb = d - a;
            error = (a - (d - bb)) + (-b - bb);
            return d;
        }
    }
}
