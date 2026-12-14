using System;
using ToolBelt.Numerics;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Numerics
{
    // Regressions from review round 343 (numerics core, thirty-seventh pass).
    public sealed class NumericsCoreReview343Tests
    {
        // ---------- Polynomial.RealRoots: what the doc now says ----------

        // The doc said "the real roots", but a cubic that passes within round-off of a turning point without crossing also
        // reports it (a double root the coefficients' rounding pushed over), and a root beyond the double range is ±∞.
        // A doc-only fix: this pins the documented behaviour.
        public void Polynomial_RealRoots_ReportsNearDoubleRootAndInfiniteRoots()
        {
            // 0.0034749291965467137 + 1.236318901716971x + 109.96516277894094x² + 0.0024602162004699773x³: one real root by
            // the exact discriminant, but the cubic is about 4e-19 at its turning point near −0.00562, a double root to the
            // coefficients' precision.
            double[] roots = new Polynomial(0.0034749291965467137, 1.236318901716971, 109.96516277894094, 0.0024602162004699773).RealRoots();
            Check.Equal(2, roots.Length);
            Check.Equal(-44697.346151184924, roots[0]);
            Check.Equal(-0.005621412744292804, roots[1]);
            // (x − 0.1)²(x − 2) built in doubles: the comment's case.
            double[] built = new Polynomial(-0.1 * 0.1 * 2, 0.1 * 0.1 + 2 * 2 * 0.1, -(2 * 0.1 + 2), 1).RealRoots();
            Check.True(Array.IndexOf(built, 0.1) >= 0 || Array.IndexOf(built, 0.09999999999999999) >= 0 || Array.IndexOf(built, 0.10000000000000002) >= 0,
                "the double root near 0.1 is reported");
            // Roots beyond the double range: 1e-300x − 1e300 has its root at 1e600; 1e-300x² − 1e300x has 0 and 1e600.
            Check.Equal(double.PositiveInfinity, new Polynomial(-1e300, 1e-300).RealRoots()[0]);
            double[] quad = new Polynomial(0, -1e300, 1e-300).RealRoots();
            Check.Equal(2, quad.Length);
            Check.Equal(0.0, quad[0]);
            Check.Equal(double.PositiveInfinity, quad[1]);
            double[] neg = new Polynomial(0, 1e300, 1e-300).RealRoots();
            Check.Equal(double.NegativeInfinity, neg[0]);
        }
    }
}
