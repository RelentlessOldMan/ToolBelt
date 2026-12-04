// ToolBelt drop-in — also copy Numerics/Distributions.cs (accurate t / chi-square / F / normal tails).
using System;
using System.Collections.Generic;
using System.Globalization;

namespace ToolBelt.Numerics
{
    /// <summary>The outcome of a hypothesis test: the test statistic, its p-value, and degrees of freedom where applicable.</summary>
    public readonly struct TestResult
    {
        public TestResult(double statistic, double pValue, double degreesOfFreedom)
            : this(statistic, pValue, degreesOfFreedom, double.NaN)
        {
        }

        /// <summary>For tests with two degrees-of-freedom parameters (the F-test: numerator, then denominator).</summary>
        public TestResult(double statistic, double pValue, double degreesOfFreedom, double degreesOfFreedom2)
        {
            Statistic = statistic;
            PValue = pValue;
            DegreesOfFreedom = degreesOfFreedom;
            DegreesOfFreedom2 = degreesOfFreedom2;
        }

        /// <summary>The test statistic (t, chi-square, F, D, or U depending on the test).</summary>
        public double Statistic { get; }

        /// <summary>The p-value. Two-sided for the t, F (variance ratio) and Mann-Whitney tests; upper-tail for chi-square; the KS tail probability for KS.</summary>
        public double PValue { get; }

        /// <summary>Degrees of freedom where the test defines them (NaN for KS and Mann-Whitney); the numerator df for F.</summary>
        public double DegreesOfFreedom { get; }

        /// <summary>The second degrees-of-freedom parameter (denominator df for F); NaN for single-df tests.</summary>
        public double DegreesOfFreedom2 { get; }

        /// <summary>
        /// The decision at significance level <paramref name="alpha"/>: true when p &lt; α, i.e. the null hypothesis is
        /// rejected. Choose α before looking at the data.
        /// </summary>
        public bool IsSignificant(double alpha = 0.05)
        {
            if (!(alpha > 0 && alpha < 1)) throw new ArgumentOutOfRangeException(nameof(alpha), alpha, "Alpha must be in (0, 1).");
            return PValue < alpha;
        }

        public override string ToString() => double.IsNaN(DegreesOfFreedom2)
            ? string.Format(CultureInfo.InvariantCulture, "statistic={0:0.######}, p={1:0.######}, df={2:0.###}", Statistic, PValue, DegreesOfFreedom)
            : string.Format(CultureInfo.InvariantCulture, "statistic={0:0.######}, p={1:0.######}, df=({2:0.###}, {3:0.###})",
                Statistic, PValue, DegreesOfFreedom, DegreesOfFreedom2);
    }

    /// <summary>
    /// Classical significance tests built on <see cref="SpecialFunctions"/>-style primitives (duplicated
    /// privately here so the file stands alone): Student's t (one-sample, paired, and two-sample with Welch
    /// or pooled variance), Pearson's chi-square (goodness-of-fit and independence), Kolmogorov-Smirnov
    /// (one- and two-sample), the Mann-Whitney U rank-sum test, and the F-test for equal variances. Each returns a
    /// <see cref="TestResult"/> with the statistic, degrees of freedom, p-value and an <c>IsSignificant(α)</c> decision.
    /// p-values are exact up to the usual numerical tolerances for the t and chi-square tests; the KS and
    /// Mann-Whitney p-values use the standard asymptotic approximations (document-worthy for very small n).
    /// </summary>
    public static class HypothesisTests
    {
#if NETSTANDARD2_0
        // .NET Framework caps an array of elements wider than a byte at 0x7FEFFFFF; Array.MaxLength (0x7FFFFFC7) is .NET's.
        // A length between passed the check there and threw OutOfMemoryException.
        private static readonly int ArrayMaxLength = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription
            .StartsWith(".NET Framework", StringComparison.Ordinal) ? 0x7FEFFFFF : 0x7FFFFFC7;
#else
        private const int ArrayMaxLength = 0x7FFFFFC7;   // Array.MaxLength
#endif

        // ---------- Student's t ----------

        /// <summary>One-sample t-test of the sample mean against <paramref name="populationMean"/> (two-sided).</summary>
        public static TestResult OneSampleT(IReadOnlyList<double> sample, double populationMean)
        {
            RequireCount(sample, 2, nameof(sample));
            if (double.IsNaN(populationMean) || double.IsInfinity(populationMean))
                throw new ArgumentOutOfRangeException(nameof(populationMean), populationMean, "Population mean must be finite.");
            // Data all below 2^-900 are scaled up by 2^600 (exact; t is scale-free): the spread came back rounded to a
            // subnormal and its standard error rounded again (t was ∞ for [0, ε, 0, ε], not 1.73).
            if (MaxAbs(sample, Math.Abs(populationMean)) < TinyData)
            {
                sample = Scaled(sample);
                populationMean *= Upscale;
            }
            var (mean, sd, n) = MeanVariance(sample, nameof(sample));
            if (double.IsInfinity(sd))
            {
                // A spread past double.MaxValue (data near ±1.7e308) came back ∞ and t = 0: scaled down as above.
                sample = Scaled(sample, Downscale);
                populationMean *= Downscale;
                (mean, sd, n) = MeanVariance(sample, nameof(sample));
            }
            double df = n - 1;
            if (sd == 0)
                return mean == populationMean
                    ? new TestResult(0, 1, df)
                    : new TestResult(mean > populationMean ? double.PositiveInfinity : double.NegativeInfinity, 0, df);
            double t = Ratio(sample, null, populationMean, sd / Math.Sqrt(n));
            return new TestResult(t, TwoSidedTP(t, df), df);
        }

        /// <summary>Paired t-test on the per-element differences of two equal-length samples (two-sided).</summary>
        public static TestResult PairedT(IReadOnlyList<double> first, IReadOnlyList<double> second)
        {
            RequireCount(first, 2, nameof(first));
            if (second is null) throw new ArgumentNullException(nameof(second));
            if (first.Count != second.Count)
                throw new ArgumentException("Paired samples must have the same length.", nameof(second));
            // Each sample checked under its own name: the differences' checks named "sample", which the caller never saw.
            RequireCount(second, 2, nameof(second));
            RequireFinite(first, nameof(first));
            RequireFinite(second, nameof(second));
            var diffs = new double[first.Count];
            bool overflow = false;
            for (int i = 0; i < diffs.Length; i++) overflow |= double.IsInfinity(diffs[i] = first[i] - second[i]);
            // Finite values of opposite sign near 1e308 have an infinite difference; t is scale-free, so use the halves.
            if (overflow)
                for (int i = 0; i < diffs.Length; i++) diffs[i] = first[i] / 2 - second[i] / 2;
            return OneSampleT(diffs, 0);
        }

        /// <summary>
        /// Two-sample t-test of equal means (two-sided). Defaults to Welch's unequal-variance test; pass
        /// <paramref name="equalVariance"/> = true for the pooled-variance (Student) form.
        /// </summary>
        public static TestResult TwoSampleT(IReadOnlyList<double> a, IReadOnlyList<double> b, bool equalVariance = false)
        {
            RequireCount(a, 2, nameof(a));
            RequireCount(b, 2, nameof(b));
            if (MaxAbs(b, MaxAbs(a, 0)) < TinyData) { a = Scaled(a); b = Scaled(b); }    // as OneSampleT (t, df scale-free)
            var (ma, sda, na) = MeanVariance(a, nameof(a));
            var (mb, sdb, nb) = MeanVariance(b, nameof(b));
            if (double.IsInfinity(sda) || double.IsInfinity(sdb))
            {
                // A spread past double.MaxValue came back ∞: Welch's df was NaN and threw, and the pooled t was 0. Both
                // scaled down together (t and df are scale-free; what values below 2^-474 lose is nothing beside it).
                a = Scaled(a, Downscale);
                b = Scaled(b, Downscale);
                (ma, sda, na) = MeanVariance(a, nameof(a));
                (mb, sdb, nb) = MeanVariance(b, nameof(b));
            }

            // Variances are formed relative to the larger spread m: squared outright they under- or overflowed for data
            // near 1e±160 (a zero pooled variance read as an infinite t; Welch's df went to NaN).
            double t, df;
            if (equalVariance)
            {
                double m = Pow2Scale(Math.Max(sda, sdb)), ra = sda / m, rb = sdb / m;
                // In double: na + nb − 2 overflowed int past 2^31 values in all (df −2,094,967,298).
                double pooled = ((na - 1.0) * ra * ra + (nb - 1.0) * rb * rb) / ((double)na + nb - 2);
                double se = Math.Sqrt(pooled * (1.0 / na + 1.0 / nb)) * m;
                df = (double)na + nb - 2;
                t = se == 0 ? SignedInfinity(ma - mb) : Ratio(a, b, 0, se);
            }
            else
            {
                double sea = sda / Math.Sqrt(na), seb = sdb / Math.Sqrt(nb);
                double m = Pow2Scale(Math.Max(sea, seb)), ra = sea / m, rb = seb / m;
                double sa = ra * ra, sb = rb * rb;
                double se = Math.Sqrt(sa + sb) * m;
                // Welch-Satterthwaite degrees of freedom (NaN when both spreads are zero).
                df = (sa + sb) * (sa + sb) / (sa * sa / (na - 1) + sb * sb / (nb - 1));
                t = se == 0 ? SignedInfinity(ma - mb) : Ratio(a, b, 0, se);
            }

            if (double.IsInfinity(t)) return new TestResult(t, 0, df);
            if (double.IsNaN(t)) return new TestResult(0, 1, df); // both variances zero and means equal
            return new TestResult(t, TwoSidedTP(t, df), df);
        }

        // ---------- F-test for equal variances ----------

        /// <summary>
        /// Two-sided F-test that two normal populations have equal variances: F = s²(a)/s²(b) with (n_a − 1, n_b − 1)
        /// degrees of freedom; p = 2·min(P(F′ ≤ F), P(F′ ≥ F)). Very sensitive to non-normality — for skewed or
        /// heavy-tailed data a significant result may reflect the shape rather than the spread.
        /// </summary>
        public static TestResult FTestEqualVariances(IReadOnlyList<double> a, IReadOnlyList<double> b)
        {
            RequireCount(a, 2, nameof(a));
            RequireCount(b, 2, nameof(b));
            if (MaxAbs(b, MaxAbs(a, 0)) < TinyData) { a = Scaled(a); b = Scaled(b); }    // as OneSampleT (F is scale-free)
            var (_, sda, na) = MeanVariance(a, nameof(a));
            var (_, sdb, nb) = MeanVariance(b, nameof(b));
            // A spread past double.MaxValue came back ∞ (F = ∞ or 0, p = 0): that sample's spread is taken scaled down,
            // and the scale carried in the logarithm.
            double lnScale = 0;
            if (double.IsInfinity(sda)) { sda = MeanVariance(Scaled(a, Downscale), nameof(a)).sd; lnScale -= LnDownscale; }
            if (double.IsInfinity(sdb)) { sdb = MeanVariance(Scaled(b, Downscale), nameof(b)).sd; lnScale += LnDownscale; }
            double d1 = na - 1, d2 = nb - 1;
            if (sdb == 0)
                return sda == 0 ? new TestResult(double.NaN, 1, d1, d2) : new TestResult(double.PositiveInfinity, 0, d1, d2);
            if (sda == 0) return new TestResult(0, 0, d1, d2);
            double ratio = sda / sdb, f = ratio * ratio;
            double lnr = Math.Log(sda) - Math.Log(sdb) + lnScale, lnw = 2 * lnr + Math.Log(d1) - Math.Log(d2);
            if (lnScale != 0) f = Math.Exp(2 * lnr);

            // Each tail from its own incomplete-beta argument, so tiny p-values keep their precision. Far in a tail the
            // statistic itself under- or overflowed (F = 0 or ∞ for spreads 1e-170 apart: p = 0, not 1.3e-170) or was
            // subnormal: there the tail is the one at a representable point, scaled by its leading power.
            double lower, upper;
            if (lnw < LnFarTail)
            {
                lower = FarLowerTail(lnr, d1, d2);
                upper = 1;
            }
            else if (-lnw < LnFarTail)
            {
                lower = 1;
                upper = FarLowerTail(-lnr, d2, d1);
            }
            else
            {
                lower = Distributions.FCdf(f, d1, d2);
                upper = Distributions.FSurvival(f, d1, d2);
            }
            double p = Math.Min(1, 2 * Math.Min(lower, upper));
            return new TestResult(f, p, d1, d2);
        }

        // For d1·F/d2 below 1e-200, P(F′ ≤ F) = c·x^(d1/2)·(1 + O(x)) with x = d1·F/(d1·F + d2): the tail at
        // F₀ = 1e-200·d2/d1 times (F/F₀)^(d1/2), to within about 1e-200 relative. lnRatio is ln(s_a/s_b) = ln(F)/2.
        private const double LnFarTail = -460.51701859880914;   // ln 1e-200

        private static double FarLowerTail(double lnRatio, double d1, double d2)
        {
            double f0 = 1e-200 * d2 / d1;
            return Distributions.FCdf(f0, d1, d2) * Math.Exp(d1 * (lnRatio - 0.5 * Math.Log(f0)));
        }

        // ---------- Pearson's chi-square ----------

        /// <summary>
        /// Chi-square goodness-of-fit test (upper-tail p). df = categories - 1. Observed counts must be finite and
        /// non-negative, expected counts finite and positive, and the two must have the same total (to 1e-8 relative) —
        /// scale the expected proportions to the observed total first.
        /// </summary>
        public static TestResult ChiSquareGoodnessOfFit(IReadOnlyList<double> observed, IReadOnlyList<double> expected)
        {
            if (observed is null) throw new ArgumentNullException(nameof(observed));
            if (expected is null) throw new ArgumentNullException(nameof(expected));
            if (observed.Count != expected.Count)
                throw new ArgumentException("Observed and expected must have the same length.", nameof(expected));
            if (observed.Count < 2)
                throw new ArgumentException("Need at least two categories.", nameof(observed));

            double chi2 = 0, totalObserved = 0, totalExpected = 0;
            for (int i = 0; i < observed.Count; i++)
            {
                double o = observed[i], e = expected[i];
                if (!(o >= 0) || double.IsInfinity(o))
                    throw new ArgumentException($"Observed count at index {i} must be finite and non-negative.", nameof(observed));
                if (!(e > 0) || double.IsInfinity(e))
                    throw new ArgumentException($"Expected count at index {i} must be finite and positive.", nameof(expected));
                double d = o - e;
                chi2 += d * (d / e);   // d·d overflowed to ∞ for differences near 1e308 (and underflowed near 1e-162)
                totalObserved += o;
                totalExpected += e;
            }
            // A total past double.MaxValue compared ∞ with ∞ (or with a finite total), and the check let mismatched counts
            // through: both are summed again scaled down by a power of two (exact) then.
            if (double.IsInfinity(totalObserved) || double.IsInfinity(totalExpected))
            {
                double down = Math.Pow(2, -Math.Ceiling(Math.Log(observed.Count, 2)));
                totalObserved = totalExpected = 0;
                for (int i = 0; i < observed.Count; i++) { totalObserved += observed[i] * down; totalExpected += expected[i] * down; }
            }
            if (Math.Abs(totalObserved - totalExpected) > 1e-8 * Math.Max(totalObserved, totalExpected))
                throw new ArgumentException(
                    $"Observed total {totalObserved:R} and expected total {totalExpected:R} differ; scale the expected counts to the observed total.",
                    nameof(expected));
            double df = observed.Count - 1;
            return new TestResult(chi2, ChiSquareUpperP(chi2, df), df);
        }

        /// <summary>
        /// Pearson's chi-square test of independence over an r×c contingency table (upper-tail p). df = (r-1)(c-1).
        /// No Yates continuity correction is applied, also for 2×2 tables (R's <c>chisq.test</c> and SciPy's
        /// <c>chi2_contingency</c> apply it to 2×2 by default, so their p-values are larger there). With small expected
        /// counts (below about 5) the chi-square approximation is poor; use an exact test.
        /// </summary>
        public static TestResult ChiSquareIndependence(double[,] contingency)
        {
            if (contingency is null) throw new ArgumentNullException(nameof(contingency));
            int r = contingency.GetLength(0), c = contingency.GetLength(1);
            if (r < 2 || c < 2) throw new ArgumentException("Contingency table must be at least 2×2.", nameof(contingency));

            var rowSum = new double[r];
            var colSum = new double[c];
            double total = 0;
            for (int i = 0; i < r; i++)
                for (int j = 0; j < c; j++)
                {
                    double v = contingency[i, j];
                    if (!(v >= 0) || double.IsInfinity(v))
                        throw new ArgumentException($"Count [{i}, {j}] must be finite and non-negative.", nameof(contingency));
                    rowSum[i] += v; colSum[j] += v; total += v;
                }
            if (total <= 0) throw new ArgumentException("Contingency table must contain positive counts.", nameof(contingency));
            // Zero marginals are found on the unscaled sums: scaled down, a row of subnormal counts beside huge ones became 0.
            for (int i = 0; i < r; i++)
                if (rowSum[i] == 0) throw new ArgumentException($"Row {i} is all zero (zero marginal).", nameof(contingency));
            for (int j = 0; j < c; j++)
                if (colSum[j] == 0) throw new ArgumentException($"Column {j} is all zero (zero marginal).", nameof(contingency));
            // χ² scales with the table (χ²(sT) = s·χ²(T)): counts whose sums overflow are summed scaled down by a power of
            // two (exact), and the statistic scaled back up.
            double scale = 1;
            if (double.IsInfinity(total))
            {
                scale = Math.Pow(2, -Math.Ceiling(Math.Log((double)r * c, 2)));
                Array.Clear(rowSum, 0, r); Array.Clear(colSum, 0, c); total = 0;
                for (int i = 0; i < r; i++)
                    for (int j = 0; j < c; j++)
                    {
                        double v = contingency[i, j] * scale;
                        rowSum[i] += v; colSum[j] += v; total += v;
                    }
            }

            double chi2 = 0;
            for (int i = 0; i < r; i++)
                for (int j = 0; j < c; j++)
                {
                    // A margin over the total first, and d·(d/e): rowSum·colSum overflowed for counts near 1e154 and d·d
                    // underflowed near 1e-162, so a valid table gave NaN.
                    double e = rowSum[i] * (colSum[j] / total);
                    double d = contingency[i, j] * scale - e;
                    if (d == 0) continue;      // also a row scaled to zero beside huge ones, whose e is 0 too
                    // An expected count that underflowed (subnormal margins: {{ε, 0}, {0, 1}} gave ∞ for χ² = 1) is not formed:
                    // d²/e = (d/row)·(d/col)·total.
                    chi2 += e < 1e-290 ? (d / rowSum[i]) * (d / colSum[j]) * total : d * (d / e);
                }
            chi2 /= scale;
            double df = (r - 1) * (c - 1);
            return new TestResult(chi2, ChiSquareUpperP(chi2, df), df);
        }

        // ---------- Kolmogorov-Smirnov ----------

        /// <summary>
        /// One-sample KS test comparing a sample to a reference CDF. Statistic is the KS distance D. The p-value is exact
        /// for up to 140 points (the Marsaglia–Tsang–Wang matrix form) and wherever it is below 1e-4 or D ≥ ½ (twice the
        /// exact one-sided Smirnov tail, at any size). Up to 1,000 points it is exact everywhere; up to 100,000
        /// it is exact while n·D^(3/2) &lt; 1.4 and otherwise Pelz and Good's expansion (good to about five digits there);
        /// past 100,000 points, above 1e-4, it is Stephens' approximation to the asymptotic Kolmogorov distribution, good
        /// to about three digits there.
        /// </summary>
        public static TestResult KolmogorovSmirnovOneSample(IReadOnlyList<double> sample, Func<double, double> cdf)
        {
            RequireCount(sample, 1, nameof(sample));
            if (cdf is null) throw new ArgumentNullException(nameof(cdf));

            var sorted = new double[sample.Count];
            for (int i = 0; i < sorted.Length; i++) sorted[i] = sample[i];
            Array.Sort(sorted);

            int n = sorted.Length;
            double d = 0;
            for (int i = 0; i < n; i++)
            {
                double f = cdf(sorted[i]);
                if (!(f >= 0 && f <= 1))
                    throw new ArgumentException($"The CDF returned {f:R} at {sorted[i]:R}; it must return a value in [0, 1].", nameof(cdf));
                double dPlus = (i + 1.0) / n - f;
                double dMinus = f - (double)i / n;
                if (dPlus > d) d = dPlus;
                if (dMinus > d) d = dMinus;
            }
            return new TestResult(d, KolmogorovSmirnovUpperP(n, d), double.NaN);
        }

        // P(D_n ≥ d) for the one-sample statistic. Stephens' asymptotic form alone was off by 10–20% at small n (0.0347
        // for SciPy's exact 0.0402 at n = 5) and lost all relative precision in the far tail.
        private static double KolmogorovSmirnovUpperP(int n, double d)
        {
            if (!(d > 0) || n * d <= 0.5) return 1;      // D ≥ 1/(2n) always
            if (d >= 1) return 0;
            // D⁺ ≥ d and D⁻ ≥ d together need D⁺ + D⁻ ≥ 2d, and D⁺ + D⁻ ≤ 1: for d > ½ the tails are disjoint and the
            // doubled one-sided tail is exact; below, their overlap is of order p⁴ and negligible once p < 1e-4. At any n:
            // past 100,000 points the tail was Stephens' form, 6% off at p = 5e-56 (n = 100,001). The sum is about n terms,
            // so past 100,000 it is taken only where Stephens' form (good to a few percent) puts the tail below 2e-4.
            double en = Math.Sqrt(n);
            double stephens = n > 100000 ? KolmogorovQ((en + 0.12 + 0.11 / en) * d) : 0;
            if (d >= 0.5 || stephens < 2e-4)
            {
                double s2 = 2 * SmirnovUpper(n, d);
                if (d >= 0.5 || s2 < 1e-4) return Math.Min(1, s2);
            }
            // The matrix form up to 1,000 points (here the tail is at least 1e-4, so nd² ≲ 5 and the matrix at most about
            // 150 wide) and, as in Simard and L'Ecuyer (2011), up to 100,000 while n·d^(3/2) < 1.4 (at most 117 wide);
            // Pelz–Good's expansion elsewhere, where its error (3e-4 relative at n = 149) has fallen below 1e-5. Stephens'
            // form was off by 2.7% at n = 200 (p = 2e-4) and 1.5% at n = 141 (p = ½), against an exact n = 140.
            if (n <= 1000 || n <= 100000 && n * d * Math.Sqrt(d) < 1.4) return Math.Max(0, Math.Min(1, 1 - KolmogorovCdfExact(n, d)));
            if (n <= 100000) return Math.Max(0, Math.Min(1, PelzGoodUpper(n, d)));
            return stephens;
        }

        // Pelz and Good's (1976) expansion of P(D_n ≥ d) to order n^(−3/2), with z = √n·d, in Simard and L'Ecuyer's form:
        // K₀ to K₃ are theta-function sums over odd m (in powers of q = e^(−π²/(8z²))) plus two sums over all k. Used here
        // only past 1,000 points where the tail is at least 1e-4, so 1 − ΣKᵢ loses nothing that matters.
        private static double PelzGoodUpper(int n, double d)
        {
            double z = Math.Sqrt(n) * d, z2 = z * z, z4 = z2 * z2, z6 = z4 * z2;
            double pi2 = Math.PI * Math.PI, pi4 = pi2 * pi2, pi6 = pi4 * pi2, root2Pi = Math.Sqrt(2 * Math.PI);
            double k1a = -z2, k1b = pi2 / 4;
            double k2a = 6 * z6 + 2 * z4, k2b = (2 * z4 - 5 * z2) * pi2 / 4, k2c = pi4 * (1 - 2 * z2) / 16;
            double k3a = -30 * z6 - 90 * z4 * z4, k3b = pi2 * (135 * z4 - 96 * z6) / 4, k3c = pi4 * (212 * z4 - 60 * z2) / 16, k3d = pi6 * (5 - 30 * z2) / 64;
            double q = Math.Exp(-pi2 / (8 * z2)), s0 = 0, s1 = 0, s2 = 0, s3 = 0;
            int kMax = (int)Math.Ceiling(16 * z / Math.PI);
            // Σ c(m)·q^(m²) over m = 2k − 1 by Horner's scheme: m² steps by 8(k − 1) between neighbours.
            for (int k = kMax; k >= 1; k--)
            {
                double m = 2 * k - 1, m2 = m * m, m4 = m2 * m2, step = Math.Pow(q, 8 * k);
                s0 = s0 * step + 1;
                s1 = s1 * step + (k1a + k1b * m2);
                s2 = s2 * step + (k2a + k2b * m2 + k2c * m4);
                s3 = s3 * step + (k3a + k3b * m2 + k3c * m4 + k3d * m4 * m2);
            }
            double c = q * root2Pi;
            s0 *= c / z;
            s1 *= c / (6 * z4);
            s2 *= c / (72 * z6 * z);
            s3 *= c / (6480 * z6 * z4);
            double r = Math.Exp(-pi2 / (2 * z2)), e2 = 0, e3 = 0;
            for (int k = kMax; k >= 1; k--)
            {
                double kk = (double)k * k, w = kk * Math.Pow(r, kk);
                e2 += w;
                e3 += (3 * z2 - pi2 * kk) * w;
            }
            s2 -= e2 * pi2 * root2Pi / (36 * z2 * z);
            s3 += e3 * pi2 * root2Pi / (216 * z6);
            double rootN = Math.Sqrt(n);
            return 1 - (s0 + s1 / rootN + s2 / n + s3 / (n * rootN));
        }

        // Exact one-sided tail P(D⁺_n ≥ d) = d Σ_{j ≤ n(1−d)} C(n, j)(1 − d − j/n)^(n−j)(d + j/n)^(j−1) (Birnbaum–Tingey),
        // every term positive and summed in logs.
        private static double SmirnovUpper(int n, double d)
        {
            // ln C(n, j) summed with Neumaier's compensation, and 1 − d − j/n formed from the whole count n − j: a plain
            // running sum of 100,000 logarithms put 5e-10 relative error in the tail.
            // The terms rise to one peak (near j = n/2 in the tail) and fall: the sum stops once they are past it and 60 nats
            // (1e-26) below it, which skips the last sixth or so of the terms.
            double sum = 0, lnC = 0, lnCarry = 0, nd = n * d, peak = double.NegativeInfinity, last = double.NegativeInfinity;
            int jMax = (int)Math.Floor(n * (1 - d));
            for (int j = 0; j <= jMax; j++)
            {
                if (j > 0)
                {
                    double step = Math.Log((double)(n - j + 1) / j), next = lnC + step;
                    lnCarry += Math.Abs(lnC) >= Math.Abs(step) ? (lnC - next) + step : (step - next) + lnC;
                    lnC = next;
                }
                double a = ((n - j) - nd) / n, b = (nd + j) / n;
                if (!(a > 0)) break;
                double lnTerm = (lnC + lnCarry) + (n - j) * Math.Log(a) + (j - 1) * Math.Log(b);
                sum += Math.Exp(lnTerm);
                if (lnTerm < last && lnTerm < peak - 60) break;
                peak = Math.Max(peak, lnTerm);
                last = lnTerm;
            }
            return Math.Min(1, d * sum);
        }

        // Marsaglia, Tsang and Wang (2003): P(D_n < d) = n!/nⁿ · (Hⁿ)_kk for an m × m matrix H, m = 2k − 1, k = ⌊nd⌋ + 1,
        // with powers of ten carried aside so neither the power nor n!/nⁿ overflows.
        private static double KolmogorovCdfExact(int n, double d)
        {
            int k = (int)(n * d) + 1, m = 2 * k - 1;
            double h = k - n * d;
            var hm = new double[m * m];
            for (int i = 0; i < m; i++)
                for (int j = 0; j < m; j++) hm[i * m + j] = i - j + 1 >= 0 ? 1 : 0;
            for (int i = 0; i < m; i++)
            {
                hm[i * m] -= Math.Pow(h, i + 1);
                hm[(m - 1) * m + i] -= Math.Pow(h, m - i);
            }
            if (2 * h - 1 > 0) hm[(m - 1) * m] += Math.Pow(2 * h - 1, m);
            for (int i = 0; i < m; i++)
                for (int j = 0; j < m; j++)
                    for (int g = 1; g <= i - j + 1; g++) hm[i * m + j] /= g;
            var q = MatrixPower(hm, m, n, out int e10);
            double s = q[(k - 1) * m + k - 1];
            for (int i = 1; i <= n; i++)
            {
                s = s * i / n;
                if (s < 1e-140) { s *= 1e140; e10 -= 140; }
            }
            return s * Math.Pow(10, e10);
        }

        private static double[] MatrixPower(double[] a, int m, int power, out int e10)
        {
            if (power == 1) { e10 = 0; return (double[])a.Clone(); }
            var half = MatrixPower(a, m, power / 2, out int eHalf);
            var r = MatrixMultiply(half, half, m);
            e10 = 2 * eHalf;
            if (power % 2 == 1) r = MatrixMultiply(a, r, m);
            if (r[(m / 2) * m + m / 2] > 1e140)
            {
                for (int i = 0; i < r.Length; i++) r[i] *= 1e-140;
                e10 += 140;
            }
            return r;
        }

        private static double[] MatrixMultiply(double[] a, double[] b, int m)
        {
            var c = new double[m * m];
            for (int i = 0; i < m; i++)
                for (int l = 0; l < m; l++)
                {
                    double ail = a[i * m + l];
                    if (ail == 0) continue;
                    for (int j = 0; j < m; j++) c[i * m + j] += ail * b[l * m + j];
                }
            return c;
        }

        /// <summary>Two-sample KS test comparing the empirical CDFs of two samples. Statistic is the KS distance D; the p-value is Stephens' asymptotic approximation.</summary>
        public static TestResult KolmogorovSmirnovTwoSample(IReadOnlyList<double> a, IReadOnlyList<double> b)
        {
            RequireCount(a, 1, nameof(a));
            RequireCount(b, 1, nameof(b));

            var sa = ToSortedArray(a);
            var sb = ToSortedArray(b);
            int na = sa.Length, nb = sb.Length;
            int i = 0, j = 0;
            double d = 0;
            // Advance both empirical CDFs past every point equal to the current value before measuring the
            // gap — otherwise cross-sample ties create spurious transient gaps (identical samples would
            // report D > 0).
            while (i < na && j < nb)
            {
                double x = Math.Min(sa[i], sb[j]);
                while (i < na && sa[i] == x) i++;
                while (j < nb && sb[j] == x) j++;
                double gap = Math.Abs((double)i / na - (double)j / nb);
                if (gap > d) d = gap;
            }
            double en = Math.Sqrt((double)na * nb / ((double)na + nb));
            return new TestResult(d, KolmogorovQ((en + 0.12 + 0.11 / en) * d), double.NaN);
        }

        // ---------- Mann-Whitney U ----------

        /// <summary>
        /// Mann-Whitney U rank-sum test for a difference in distribution (two-sided). The statistic is the
        /// smaller of the two U values; the p-value uses the normal approximation with a tie correction and
        /// a continuity correction (best for moderate-to-large samples).
        /// </summary>
        public static TestResult MannWhitneyU(IReadOnlyList<double> a, IReadOnlyList<double> b)
        {
            RequireCount(a, 1, nameof(a));
            RequireCount(b, 1, nameof(b));
            // The ranks are one array: past Array.MaxLength values in all, na + nb overflowed int (OverflowException).
            if ((long)a.Count + b.Count > ArrayMaxLength)
                throw new ArgumentException("The two samples hold more than Array.MaxLength (0x7FFFFFC7; 0x7FEFFFFF on .NET Framework) values together.", nameof(b));
            int na = a.Count, nb = b.Count, total = na + nb;

            // Merge, sort by value, assign average (mid) ranks to ties.
            var values = new double[total];
            var fromA = new bool[total];
            for (int k = 0; k < na; k++) { values[k] = a[k]; fromA[k] = true; }
            for (int k = 0; k < nb; k++) { values[na + k] = b[k]; fromA[na + k] = false; }
            int[] order = new int[total];
            for (int k = 0; k < total; k++) order[k] = k;
            Array.Sort(order, (x, y) => values[x].CompareTo(values[y]));

            var ranks = new double[total];
            double tieTerm = 0;
            int p = 0;
            while (p < total)
            {
                int q = p;
                while (q + 1 < total && values[order[q + 1]] == values[order[p]]) q++;
                double avgRank = (p + q) / 2.0 + 1; // 1-based average of positions p..q
                for (int k = p; k <= q; k++) ranks[order[k]] = avgRank;
                // (t³ − t) / (N³ − N), formed as a product of ratios: summed as t³ − t and divided after, every value tied
                // at N = 2,000,013 left the variance factor at a rounding-sized negative and the p-value NaN.
                double t = q - p + 1;
                tieTerm += t / total * ((t - 1) / (total - 1.0)) * (t + 1);
                p = q + 1;
            }

            double rankSumA = 0;
            for (int k = 0; k < total; k++) if (fromA[k]) rankSumA += ranks[k];

            double u1 = rankSumA - (double)na * (na + 1) / 2.0;
            double u2 = (double)na * nb - u1;
            double u = Math.Min(u1, u2);

            double meanU = (double)na * nb / 2.0;
            double sd = Math.Sqrt((double)na * nb / 12.0 * Math.Max(0, (total + 1) - tieTerm));
            if (sd == 0) return new TestResult(u, 1, double.NaN);

            double z = (Math.Abs(u1 - meanU) - 0.5) / sd; // continuity-corrected
            if (z < 0) z = 0;
            double pValue = 2 * Distributions.NormalSurvival(z);                // direct tail: tiny p-values keep their precision
            if (pValue > 1) pValue = 1;
            if (pValue < 0) pValue = 0;
            return new TestResult(u, pValue, double.NaN);
        }

        // ---------- shared helpers ----------

        // Mean and sample standard deviation of finite data, in units of the largest magnitude p (a power of two, so
        // normal-range data give the same bits; unscaled, the sum of deviations overflowed for data near 1e308 and the
        // mean came out NaN). The mean is taken about the first value, so a constant sample has exactly that mean and
        // exactly zero spread (summing 0.1 three times and dividing by 3 does not give 0.1, and the leftover crumbs read
        // as a real, vanishingly small variance — an enormous t). The deviations are squared relative to the largest,
        // so data near 1e±160 neither underflow to a zero spread nor overflow.
        private static (double mean, double sd, int n) MeanVariance(IReadOnlyList<double> x, string name)
        {
            int n = x.Count;
            RequireFinite(x, name);
            double big = 0;
            for (int i = 0; i < n; i++) big = Math.Max(big, Math.Abs(x[i]));
            double p = Pow2Scale(big), x0 = x[0] / p, shift = 0;
            for (int i = 0; i < n; i++) shift += x[i] / p - x0;
            double mean = x0 + shift / n;
            double max = 0;
            for (int i = 0; i < n; i++) max = Math.Max(max, Math.Abs(x[i] / p - mean));
            // The corrected two-pass sum Σd² − (Σd)²/n: the mean is rounded to an ulp of the data's offset, and that error,
            // squared, stayed in Σd² (sd 3e-11 relative off for data on 1e6 with a spread of 1e-5).
            double s = Pow2Scale(max), ss = 0, sd = 0;
            for (int i = 0; i < n; i++) { double d = (x[i] / p - mean) / s; ss += d * d; sd += d; }
            ss = Math.Max(0, ss - sd * sd / n);
            return (mean * p, Math.Sqrt(ss / (n - 1)) * s * p, n);
        }

        private static void RequireFinite(IReadOnlyList<double> x, string name)
        {
            for (int i = 0; i < x.Count; i++)
                if (double.IsInfinity(x[i])) throw new ArgumentException($"Value [{i}] is not finite.", name);
        }

        // (mean(a) − mean(b))/se, or (mean(a) − mu)/se without b. The difference is summed about one shared pivot in units of
        // the largest magnitude p: formed from two separately rounded means of offset data it kept only their rounding (t
        // 1e-8 relative off for nearly equal means), and outright it overflowed for means of opposite sign near 1e308.
        private static double Ratio(IReadOnlyList<double> a, IReadOnlyList<double>? b, double mu, double se)
        {
            double big = Math.Abs(mu);
            for (int i = 0; i < a.Count; i++) big = Math.Max(big, Math.Abs(a[i]));
            if (b != null) for (int i = 0; i < b.Count; i++) big = Math.Max(big, Math.Abs(b[i]));
            double p = Pow2Scale(big), c = (b == null ? mu : a[0]) / p, sa = 0, sb = 0;
            for (int i = 0; i < a.Count; i++) sa += a[i] / p - c;
            double d = sa / a.Count;
            if (b != null)
            {
                // Each sample about its own first value, the four parts summed compensated: one offset a[0] for both was
                // lost beside b's far larger values ({1, 2, 3} against {±1e300} gave half the t).
                double cb = b[0] / p;
                for (int i = 0; i < b.Count; i++) sb += b[i] / p - cb;
                d = CompensatedSum(c, -cb, d, -(sb / b.Count));
            }
            double r = d * p;
            if (double.IsInfinity(r)) return d / (se / p);
            return Math.Abs(r) < 2.2250738585072014E-308 ? d * (p / se) : r / se;      // a subnormal difference keeps its digits
        }

        // Neumaier's sum of four terms: exact to a rounding of the result when they cancel.
        private static double CompensatedSum(double w, double x, double y, double z)
        {
            double sum = w, carry = 0;
            foreach (double v in new[] { x, y, z })
            {
                double next = sum + v;
                carry += Math.Abs(sum) >= Math.Abs(v) ? (sum - next) + v : (v - next) + sum;
                sum = next;
            }
            return sum + carry;
        }

        // Samples entirely below TinyData are scaled up by Upscale (exact) before their moments: see OneSampleT.
        private static readonly double TinyData = Math.Pow(2, -900), Upscale = Math.Pow(2, 600);

        // A spread past double.MaxValue is taken again from the data scaled down by Downscale (exact above 2^-474).
        private static readonly double Downscale = Math.Pow(2, -600);
        private const double LnDownscale = -415.88830833596717;   // ln 2^-600

        private static double MaxAbs(IReadOnlyList<double> x, double start)
        {
            for (int i = 0; i < x.Count; i++) start = Math.Max(start, Math.Abs(x[i]));
            return start;
        }

        private static double[] Scaled(IReadOnlyList<double> x) => Scaled(x, Upscale);

        private static double[] Scaled(IReadOnlyList<double> x, double factor)
        {
            var s = new double[x.Count];
            for (int i = 0; i < s.Length; i++) s[i] = x[i] * factor;
            return s;
        }

        // The power of two at or below m (1 for 0): dividing by it is exact, so data in the normal range give the same
        // bits, while data near 1e±160 no longer over- or underflow when squared.
        private static double Pow2Scale(double m)
        {
            if (m == 0 || double.IsInfinity(m)) return 1;
            // At most 2^1023: the logarithm of a value near double.MaxValue rounds up to 1024, p was ∞ and p /= 2 never ended.
            double p = Math.Pow(2, Math.Min(1023, Math.Floor(Math.Log(m) / Math.Log(2))));
            // The logarithm can land a hair either side of an integer; settle on exactly the power at or below m.
            while (p > m) p /= 2;
            while (p * 2 <= m) p *= 2;
            return p;
        }

        private static double[] ToSortedArray(IReadOnlyList<double> x)
        {
            var arr = new double[x.Count];
            for (int i = 0; i < arr.Length; i++) arr[i] = x[i];
            Array.Sort(arr);
            return arr;
        }

        private static double SignedInfinity(double diff)
            => diff == 0 ? double.NaN : (diff > 0 ? double.PositiveInfinity : double.NegativeInfinity);

        private static void RequireCount(IReadOnlyList<double> x, int min, string name)
        {
            if (x is null) throw new ArgumentNullException(name);
            if (x.Count < min) throw new ArgumentException($"Need at least {min} value(s).", name);
            for (int i = 0; i < x.Count; i++)
                if (double.IsNaN(x[i])) throw new ArgumentException($"Value [{i}] is NaN.", name);
        }

        // Two-sided Student-t p-value P(|T| > |t|), from the directly computed tail (no 1 − x cancellation).
        private static double TwoSidedTP(double t, double df)
        {
            if (double.IsNaN(t)) return double.NaN;
            if (double.IsInfinity(t)) return 0;
            return Math.Min(1, 2 * Distributions.StudentTSurvival(Math.Abs(t), df));
        }

        // Chi-square upper-tail p-value Q(df/2, x/2), computed directly.
        private static double ChiSquareUpperP(double x, double df) => x <= 0 ? 1.0 : Distributions.ChiSquareSurvival(x, df);

        // Kolmogorov distribution tail Q_KS(λ) = 1 − K(λ). The alternating series 2Σ(−1)^(j−1)e^(−2j²λ²) converges fast
        // only for larger λ; for small λ use the theta-function form K(λ) = √(2π)/λ · Σ e^(−(2j−1)²π²/(8λ²)).
        private static double KolmogorovQ(double lambda)
        {
            if (double.IsNaN(lambda)) return double.NaN;
            if (lambda <= 0) return 1.0;
            if (lambda < 1.18)
            {
                double y = Math.Exp(-Math.PI * Math.PI / (8 * lambda * lambda));
                if (y == 0) return 1.0;
                // Σ_{j≥1} y^((2j−1)²): exponents 1, 9, 25, 49, … (converges in a few terms for λ < 1.18).
                double sum = 0;
                for (int j = 1; j <= 50; j++)
                {
                    double term = Math.Pow(y, (2 * j - 1) * (2 * j - 1));
                    sum += term;
                    if (term <= sum * 1e-17) break;
                }
                double k = Math.Sqrt(2 * Math.PI) / lambda * sum;
                return Math.Max(0, Math.Min(1, 1 - k));
            }
            double s = 0, sign = 1;
            for (int j = 1; j <= 100; j++)
            {
                double termA = Math.Exp(-2.0 * j * j * lambda * lambda);
                s += sign * termA;
                sign = -sign;
                if (termA < 1e-17) break;
            }
            return Math.Max(0, Math.Min(1, 2 * s));
        }
    }
}
