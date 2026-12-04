// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace ToolBelt.Quality
{
    /// <summary>The usual verdict on a measurement system, from the gauge's share of the study variation.</summary>
    public enum GaugeAcceptability
    {
        /// <summary>Gauge R&amp;R under 10% of the study variation.</summary>
        Acceptable,
        /// <summary>10–30%: may be acceptable depending on the application and the cost of the gauge.</summary>
        Marginal,
        /// <summary>Over 30%: the gauge cannot tell parts apart well enough.</summary>
        Unacceptable,
    }

    /// <summary>One row of the gauge study's two-way ANOVA table. <see cref="F"/> and <see cref="P"/> are NaN where no test applies.</summary>
    public sealed class GaugeAnovaRow
    {
        internal GaugeAnovaRow(string source, int df, double ss, double f, double p)
        {
            Source = source;
            DegreesOfFreedom = df;
            SumOfSquares = ss;
            MeanSquare = df > 0 ? ss / df : double.NaN;
            F = f;
            P = p;
        }

        public string Source { get; }
        public int DegreesOfFreedom { get; }
        public double SumOfSquares { get; }
        public double MeanSquare { get; }
        public double F { get; }
        public double P { get; }

        public override string ToString() => string.Format(CultureInfo.InvariantCulture, "{0,-16} {1,4} {2,12:G6} {3,12:G6} {4,9:G4} {5,8:G3}",
            Source, DegreesOfFreedom, SumOfSquares, MeanSquare, F, P);
    }

    /// <summary>One variance component of a gauge study, with the standard ways of expressing it.</summary>
    public sealed class GaugeComponent
    {
        // variance and totalVariance are in units of scale² (the study works scaled so its squares neither under- nor overflow).
        internal GaugeComponent(string name, double variance, double totalVariance, double multiplier, double? tolerance, double scale)
        {
            Name = name;
            Variance = variance * scale * scale;
            StdDev = Math.Sqrt(variance) * scale;
            StudyVariation = multiplier * StdDev;
            PercentContribution = 100 * variance / totalVariance;
            PercentStudyVariation = 100 * Math.Sqrt(variance) / Math.Sqrt(totalVariance);
            PercentTolerance = tolerance.HasValue ? 100 * StudyVariation / tolerance.Value : double.NaN;
        }

        public string Name { get; }

        /// <summary>The estimated variance component (σ²); negative ANOVA estimates are reported as 0.</summary>
        public double Variance { get; }

        public double StdDev { get; }

        /// <summary>StdDev × the study-variation multiplier (6 by default: the spread covering ~99.73% of readings).</summary>
        public double StudyVariation { get; }

        /// <summary>Share of the total <em>variance</em>, in percent; these add up to 100.</summary>
        public double PercentContribution { get; }

        /// <summary>Share of the total <em>standard deviation</em>, in percent (the figure the 10%/30% rules use); these do not add up to 100.</summary>
        public double PercentStudyVariation { get; }

        /// <summary>Study variation as a percentage of the tolerance width (NaN when no tolerance was given).</summary>
        public double PercentTolerance { get; }

        public override string ToString() => string.Format(CultureInfo.InvariantCulture, "{0,-16} {1,12:G6} {2,8:F2} {3,12:G6} {4,8:F2} {5,8:F2}",
            Name, Variance, PercentContribution, StudyVariation, PercentStudyVariation, PercentTolerance);
    }

    /// <summary>The outcome of <see cref="GaugeRR.Analyze(double[,,], double?, double, double)"/>.</summary>
    public sealed class GaugeRRResult
    {
        internal GaugeRRResult(IReadOnlyList<GaugeAnovaRow> anova, double interactionP, bool interactionRemoved,
            GaugeComponent grr, GaugeComponent repeat, GaugeComponent reprod, GaugeComponent op, GaugeComponent partOp,
            GaugeComponent part, GaugeComponent total, int ndc, double multiplier, double? tolerance)
        {
            Anova = anova;
            InteractionP = interactionP;
            InteractionRemoved = interactionRemoved;
            TotalGaugeRR = grr;
            Repeatability = repeat;
            Reproducibility = reprod;
            Operator = op;
            PartByOperator = partOp;
            PartToPart = part;
            TotalVariation = total;
            DistinctCategories = ndc;
            StudyVarianceMultiplier = multiplier;
            Tolerance = tolerance;
        }

        /// <summary>The ANOVA table actually used: with the Part × Operator row, or without it when the interaction was pooled into repeatability.</summary>
        public IReadOnlyList<GaugeAnovaRow> Anova { get; }

        /// <summary>P-value of the Part × Operator interaction in the full model.</summary>
        public double InteractionP { get; }

        /// <summary>True when the interaction was not significant and was pooled into the error term.</summary>
        public bool InteractionRemoved { get; }

        /// <summary>Repeatability + reproducibility: the measurement system's own variation.</summary>
        public GaugeComponent TotalGaugeRR { get; }

        /// <summary>Equipment variation: the same operator measuring the same part again.</summary>
        public GaugeComponent Repeatability { get; }

        /// <summary>Appraiser variation: operator + part × operator.</summary>
        public GaugeComponent Reproducibility { get; }

        public GaugeComponent Operator { get; }

        /// <summary>Operators measuring some parts differently from others (0 when the interaction was removed).</summary>
        public GaugeComponent PartByOperator { get; }

        /// <summary>The real differences between parts — what the gauge is supposed to see.</summary>
        public GaugeComponent PartToPart { get; }

        public GaugeComponent TotalVariation { get; }

        /// <summary>
        /// Number of distinct categories the gauge can resolve, ⌊1.41 × σ(part) / σ(gauge)⌋ (at least 1; int.MaxValue for a
        /// gauge with no variation). Five or more is the usual requirement.
        /// </summary>
        public int DistinctCategories { get; }

        public double StudyVarianceMultiplier { get; }

        public double? Tolerance { get; }

        /// <summary>The 10% / 30% verdict on <see cref="TotalGaugeRR"/>'s <see cref="GaugeComponent.PercentStudyVariation"/>.</summary>
        public GaugeAcceptability Acceptability
            => TotalGaugeRR.PercentStudyVariation < 10 ? GaugeAcceptability.Acceptable
             : TotalGaugeRR.PercentStudyVariation <= 30 ? GaugeAcceptability.Marginal
             : GaugeAcceptability.Unacceptable;

        public override string ToString()
        {
            var sb = new StringBuilder();
            sb.AppendLine("Source              DF           SS           MS         F        P");
            foreach (var row in Anova) sb.AppendLine(row.ToString());
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "Interaction p = {0:G3} ({1})", InteractionP, InteractionRemoved ? "removed" : "kept"));
            sb.AppendLine();
            sb.AppendLine("Source               Variance  %Contrib    StudyVar  %StudyVar %Tolerance");
            foreach (var c in new[] { TotalGaugeRR, Repeatability, Reproducibility, Operator, PartByOperator, PartToPart, TotalVariation })
                sb.AppendLine(c.ToString());
            sb.Append(string.Format(CultureInfo.InvariantCulture, "Distinct categories = {0}; {1}", DistinctCategories, Acceptability));
            return sb.ToString();
        }
    }

    /// <summary>
    /// Gauge repeatability &amp; reproducibility (crossed design, ANOVA method): every operator measures every part the same
    /// number of times, and the two-way ANOVA splits the observed variation into repeatability (the instrument),
    /// reproducibility (the operators) and part-to-part variation. A non-significant Part × Operator interaction is pooled
    /// into repeatability (p above <c>alphaToRemoveInteraction</c>, 0.05 by default; some guides, e.g. AIAG, use 0.25).
    /// This is the method Minitab's "Gage R&amp;R Study (Crossed)" uses, preferred over the older average-and-range method
    /// because it estimates the interaction.
    /// </summary>
    public static class GaugeRR
    {
        /// <summary>
        /// Analyses <paramref name="measurements"/>[part, operator, trial]: at least 2 parts, 2 operators and 2 trials,
        /// every cell filled, and not every reading identical (that throws: there is no variation to apportion).
        /// <paramref name="tolerance"/> (upper − lower specification limit) adds %Tolerance figures.
        /// </summary>
        public static GaugeRRResult Analyze(double[,,] measurements, double? tolerance = null, double studyVarianceMultiplier = 6, double alphaToRemoveInteraction = 0.05)
        {
            if (measurements is null) throw new ArgumentNullException(nameof(measurements));
            int p = measurements.GetLength(0), o = measurements.GetLength(1), r = measurements.GetLength(2);
            if (p < 2 || o < 2 || r < 2) throw new ArgumentException("A gauge study needs at least 2 parts, 2 operators and 2 trials.", nameof(measurements));
            if (tolerance.HasValue && !(tolerance.Value > 0 && !double.IsInfinity(tolerance.Value)))
                throw new ArgumentOutOfRangeException(nameof(tolerance), tolerance, "Tolerance must be positive and finite.");
            if (!(studyVarianceMultiplier > 0) || double.IsInfinity(studyVarianceMultiplier))
                throw new ArgumentOutOfRangeException(nameof(studyVarianceMultiplier), studyVarianceMultiplier, "The multiplier must be positive and finite.");
            if (!(alphaToRemoveInteraction >= 0 && alphaToRemoveInteraction <= 1))
                throw new ArgumentOutOfRangeException(nameof(alphaToRemoveInteraction), alphaToRemoveInteraction, "Alpha must be in [0, 1].");

            var cell = new double[p, o];
            var partMean = new double[p];
            var opMean = new double[o];
            double grand = 0, maxAbs = 0;
            for (int i = 0; i < p; i++)
                for (int j = 0; j < o; j++)
                    for (int k = 0; k < r; k++)
                    {
                        double v = measurements[i, j, k];
                        if (double.IsNaN(v) || double.IsInfinity(v)) throw new ArgumentException($"Measurement [{i}, {j}, {k}] is not finite.", nameof(measurements));
                        maxAbs = Math.Max(maxAbs, Math.Abs(v));
                    }
            // Work in units of the largest reading (a power of two, so normal-range data give the same bits): squared
            // outright, readings near 1e-160 underflowed to "no variation" and readings near 1e+160 overflowed to NaN.
            double s = Pow2Scale(maxAbs);
            // As offsets from the first reading c, as Anova does: summed outright, readings on a large offset (a 25.4 mm
            // part measured to 1e-5) lost their variation to cancellation between the means. The effects inside a part
            // (operator, interaction) are taken from offsets from that part's own first reading, and repeatability from
            // each cell's own first reading, with the two-pass correction: about the one c, a part near 1 with 1e-12 of
            // variation next to parts at 1000 had its repeatability and operator effect rounded (and floored) to zero.
            double c = measurements[0, 0, 0] / s, maxOffset = 0, ssRep = 0;
            var local = new double[p, o];     // cell mean about the part's own first reading
            var localMax = new double[p];
            for (int i = 0; i < p; i++)
            {
                double ci = measurements[i, 0, 0] / s;
                for (int j = 0; j < o; j++)
                {
                    double cij = measurements[i, j, 0] / s, sum = 0, lsum = 0, cellMax = 0;
                    for (int k = 0; k < r; k++)
                    {
                        double v = measurements[i, j, k] / s;
                        sum += v - c;
                        lsum += v - cij;
                        maxOffset = Math.Max(maxOffset, Math.Abs(v - c));
                        localMax[i] = Math.Max(localMax[i], Math.Abs(v - ci));
                        cellMax = Math.Max(cellMax, Math.Abs(v - cij));
                    }
                    double lmean = lsum / r, ss = 0, se = 0;
                    for (int k = 0; k < r; k++) { double e = measurements[i, j, k] / s - cij - lmean; ss += e * e; se += e; }
                    ss = Math.Max(0, ss - se * se / r);
                    // Sums of squares at rounding level are zero (identical readings of 0.1 leave ~1e-34 of round-off), so
                    // they cannot produce F ratios or variance shares out of noise; each cell's floor follows its own spread.
                    if (ss > r * Sq(1e-14 * cellMax)) ssRep += ss;
                    double lo = 0;
                    for (int k = 0; k < r; k++) lo += measurements[i, j, k] / s - ci;
                    local[i, j] = lo / r;
                    cell[i, j] = sum / r;
                    partMean[i] += cell[i, j] / o;
                    grand += cell[i, j] / (p * o);
                }
            }

            double ssPart = 0, ssOp = 0, ssInt = 0;
            for (int i = 0; i < p; i++) ssPart += Sq(partMean[i] - grand);
            ssPart *= o * r;
            // Operator effects as means of within-part differences, which are small numbers carried at full precision.
            var localPart = new double[p];
            for (int i = 0; i < p; i++)
            {
                for (int j = 0; j < o; j++) localPart[i] += local[i, j] / o;
                for (int j = 0; j < o; j++) opMean[j] += (local[i, j] - localPart[i]) / p;
            }
            double opSum = 0;
            for (int j = 0; j < o; j++) { ssOp += Sq(opMean[j]); opSum += opMean[j]; }
            ssOp = Math.Max(0, ssOp - opSum * opSum / o) * p * r;
            for (int i = 0; i < p; i++)
                for (int j = 0; j < o; j++)
                    ssInt += Sq(local[i, j] - localPart[i] - opMean[j]);
            ssInt *= r;
            // The part sum is built from the offsets from c, so its round-off scales with the largest offset; the operator
            // and interaction sums from the offsets inside each part, so theirs with each part's own spread.
            double floor = p * o * r * Sq(1e-14 * maxOffset), withinFloor = 0;
            for (int i = 0; i < p; i++) withinFloor += o * r * Sq(1e-14 * localMax[i]);
            if (ssPart <= floor) ssPart = 0;
            if (ssOp <= withinFloor) ssOp = 0;
            if (ssInt <= withinFloor) ssInt = 0;
            double ssTotal = ssPart + ssOp + ssInt + ssRep;
            if (ssTotal == 0)
                throw new ArgumentException("Every measurement is the same: the study has no variation to apportion.", nameof(measurements));

            int dfPart = p - 1, dfOp = o - 1, dfInt = (p - 1) * (o - 1), dfRep = p * o * (r - 1);
            double msPart = ssPart / dfPart, msOp = ssOp / dfOp, msInt = ssInt / dfInt, msRep = ssRep / dfRep;

            var (fInt, pInt) = FTest(msInt, msRep, dfInt, dfRep);
            bool removed = !(pInt <= alphaToRemoveInteraction);       // NaN (no variation at all) counts as "no evidence"

            List<GaugeAnovaRow> table;
            double vRepeat, vOp, vInt, vPart;
            if (!removed)
            {
                var (fP, pP) = FTest(msPart, msInt, dfPart, dfInt);
                var (fO, pO) = FTest(msOp, msInt, dfOp, dfInt);
                table = new List<GaugeAnovaRow>
                {
                    new GaugeAnovaRow("Part", dfPart, Unscale(ssPart, s), fP, pP),
                    new GaugeAnovaRow("Operator", dfOp, Unscale(ssOp, s), fO, pO),
                    new GaugeAnovaRow("Part * Operator", dfInt, Unscale(ssInt, s), fInt, pInt),
                    new GaugeAnovaRow("Repeatability", dfRep, Unscale(ssRep, s), double.NaN, double.NaN),
                };
                vRepeat = msRep;
                vInt = Math.Max(0, (msInt - msRep) / r);
                vOp = Math.Max(0, (msOp - msInt) / (p * r));
                vPart = Math.Max(0, (msPart - msInt) / (o * r));
            }
            else
            {
                int dfPooled = dfInt + dfRep;
                double msPooled = (ssInt + ssRep) / dfPooled;
                var (fP, pP) = FTest(msPart, msPooled, dfPart, dfPooled);
                var (fO, pO) = FTest(msOp, msPooled, dfOp, dfPooled);
                table = new List<GaugeAnovaRow>
                {
                    new GaugeAnovaRow("Part", dfPart, Unscale(ssPart, s), fP, pP),
                    new GaugeAnovaRow("Operator", dfOp, Unscale(ssOp, s), fO, pO),
                    new GaugeAnovaRow("Repeatability", dfPooled, Unscale(ssInt + ssRep, s), double.NaN, double.NaN),
                };
                vRepeat = msPooled;
                vInt = 0;
                vOp = Math.Max(0, (msOp - msPooled) / (p * r));
                vPart = Math.Max(0, (msPart - msPooled) / (o * r));
            }
            table.Add(new GaugeAnovaRow("Total", p * o * r - 1, Unscale(ssTotal, s), double.NaN, double.NaN));

            double vReprod = vOp + vInt, vGrr = vRepeat + vReprod, vTotal = vGrr + vPart;
            double m = studyVarianceMultiplier;
            GaugeComponent C(string name, double v) => new GaugeComponent(name, v, vTotal, m, tolerance, s);

            int ndc;
            if (vGrr == 0) ndc = int.MaxValue;
            else
            {
                double raw = Math.Floor(1.41 * Math.Sqrt(vPart) / Math.Sqrt(vGrr));
                ndc = raw >= int.MaxValue ? int.MaxValue : Math.Max(1, (int)raw);
            }

            return new GaugeRRResult(table, pInt, removed,
                C("Total Gauge R&R", vGrr), C("Repeatability", vRepeat), C("Reproducibility", vReprod), C("Operator", vOp),
                C("Part * Operator", vInt), C("Part-to-Part", vPart), C("Total Variation", vTotal), ndc, m, tolerance);
        }

        /// <summary>
        /// Analyses long-format records (one row per reading). Parts and operators may be any keys; the design must be
        /// balanced — every part measured by every operator the same number of times (at least twice).
        /// </summary>
        public static GaugeRRResult Analyze<TPart, TOperator>(IEnumerable<(TPart Part, TOperator Operator, double Value)> measurements,
            double? tolerance = null, double studyVarianceMultiplier = 6, double alphaToRemoveInteraction = 0.05)
            where TPart : notnull where TOperator : notnull
        {
            if (measurements is null) throw new ArgumentNullException(nameof(measurements));
            var parts = new Dictionary<TPart, int>();
            var ops = new Dictionary<TOperator, int>();
            var cells = new Dictionary<(int, int), List<double>>();
            foreach (var (part, op, value) in measurements)
            {
                if (part is null || op is null) throw new ArgumentException("Part and operator keys must not be null.", nameof(measurements));
                if (!parts.TryGetValue(part, out int pi)) parts[part] = pi = parts.Count;
                if (!ops.TryGetValue(op, out int oi)) ops[op] = oi = ops.Count;
                if (!cells.TryGetValue((pi, oi), out var list)) cells[(pi, oi)] = list = new List<double>();
                list.Add(value);
            }
            if (parts.Count == 0) throw new ArgumentException("No measurements.", nameof(measurements));
            int trials = cells.Values.First().Count;
            // As long: 65,536 parts by 65,538 operators wrapped the int product, and an unbalanced design passed.
            if (cells.Count != (long)parts.Count * ops.Count || cells.Values.Any(c => c.Count != trials))
                throw new ArgumentException("The study must be balanced: every operator measures every part the same number of times.", nameof(measurements));

            var data = new double[parts.Count, ops.Count, trials];
            foreach (var kv in cells)
                for (int k = 0; k < trials; k++) data[kv.Key.Item1, kv.Key.Item2, k] = kv.Value[k];
            return Analyze(data, tolerance, studyVarianceMultiplier, alphaToRemoveInteraction);
        }

        private static double Sq(double x) => x * x;

        private static (double F, double P) FTest(double numerator, double denominator, int df1, int df2)
        {
            if (denominator == 0) return numerator == 0 ? (double.NaN, double.NaN) : (double.PositiveInfinity, 0);
            double f = numerator / denominator;
            if (double.IsPositiveInfinity(f)) return (f, 0);
            // P(F > f) = 1 − I_y(df1/2, df2/2) with y = df1·f/(df1·f + df2), the complement computed directly.
            double num = df1 * f, den = num + df2;
            // df1·f + df2 overflows (the tail was 0 for f near 1e308): as Distributions' FMasses.
            if (double.IsInfinity(den)) return (f, FOverflowUpper(f, df1, df2));
            // y underflows under a huge df2: as Distributions' FMasses.
            if (num / den < 2.2250738585072014E-308 && !double.IsInfinity(den))
            {
                if (num < 1e-17) return (f, 0 - Expm1(Math.Min(0, df1 / 2.0 * (Math.Log(num) - Math.Log(den)) - LnAB(df1 / 2.0, df2 / 2.0))));
                GammaPQ(df1 / 2.0, num / 2 * (df2 / den), out _, out double gq);
                return (f, gq);
            }
            // y = df2/(df1·f + df2) below the normal range, where it keeps few digits: as Distributions' FMasses.
            if (df2 / den < 2.2250738585072014E-308) return (f, FOverflowUpper(f, df1, df2));
            BetaI(num / den, df2 / den, df1 / 2.0, df2 / 2.0, out _, out double upper);
            return (f, upper);
        }

        // df1·f + df2 overflowed: Distributions' FOverflowMasses, the upper tail only.
        private static double FOverflowUpper(double x, double d1, double d2)
        {
            double a = d1 / 2, b = d2 / 2, num = d1 * x;
            double r = double.IsInfinity(num) ? d2 / Math.Max(d1, x) / Math.Min(d1, x) : d2 / num;
            if (r >= 1e-280)
            {
                BetaI(1 / (1 + r), r / (1 + r), a, b, out _, out double up);
                return up;
            }
            double z = 0.5 * d2 / x, lnP, p;
            if (z < 1e-280)
            {
                lnP = Math.Min(0, b * (Math.Log(0.5 * d2) - Math.Log(x)) - LnGamma1p(b));
                p = Math.Exp(lnP);
            }
            else
            {
                GammaPQ(b, z, out p, out _);
                lnP = Math.Log(p);
            }
            if (p == 0) return 0;
            return Math.Min(1, Math.Exp(lnP + FarLnG(a, b)));
        }

        // ln( Γ(a + b)/(Γ(a)·aᵇ) ), as Distributions.
        private static double FarLnG(double a, double b)
        {
            if (a < 10) return (b < 1 ? LnGammaDiff(a, b) : LnGamma(a + b) - LnGamma(a)) - b * Math.Log(a);
            double t = b / a;
            return a * Log1pmx(t) + (b - 0.5) * Log1p(t) + StirlingCorrDiff(a, b);
        }

        // ln(a·B(a, b)), the logarithm the leading-term tails subtract. For a < 1 it is ~a, and as ln a + ln B(a, b) it
        // kept only eps·|ln a| absolutely: the complements 1 − yᵃ/(a·B) lost every digit at tiny shapes (FSurvival(1e-300,
        // 1e-100, 1e-20) was −2.8e-14, not 1e-80). There it is lnΓ(1 + a) − (lnΓ(b + a) − lnΓ(b)), each part to ~eps·a.
        private static double LnAB(double a, double b) =>
            a < 1 ? LnGamma1p(a) - LnGammaDiff(b, a) : Math.Log(a) + LnBeta(a, b);

        // lnΓ(b + a) − lnΓ(b) for 0 < a < 1 to a few eps·a absolutely (the two lnΓ values subtracted kept eps·|lnΓ(b)|):
        // by Stirling for b >= 10, else as the difference of LnGamma's Lanczos forms, A(b + a) − A(b) = −a·Σ Lᵢ/(c(c + a)).
        private static double LnGammaDiff(double b, double a)
        {
            // The corrections' difference is formed apart: added in order, the ~a terms vanished into StirlingCorr(b).
            if (b >= 10) return a * Math.Log(b) + b * Log1pmx(a / b) + (a - 0.5) * Log1p(a / b) + StirlingCorrDiff(b, a);
            if (b < 0.5) return LnGammaDiff(b + 1, a) - Log1p(a / b);      // Γ(z) = Γ(z + 1)/z on both sides
            double t = b + 6.5, bm1 = b - 1, sum = Lanczos[0], s = 0;
            for (int i = 1; i < Lanczos.Length; i++)
            {
                double c = bm1 + i;
                sum += Lanczos[i] / c;
                s += Lanczos[i] / (c * (c + a));
            }
            return a * Math.Log(t) + (b + a - 0.5) * Log1p(a / t) - a + Log1p(-a * s / sum);
        }

        // ---- special functions: the same code as Distributions.cs, duplicated privately (no leaf-to-leaf dependency) ----

        private const double LnSqrt2Pi = 0.91893853320467274178;

        private static readonly double[] Lanczos =
        {
            0.99999999999980993, 676.5203681218851, -1259.1392167224028,
            771.32342877765313, -176.61502916214059, 12.507343278686905,
            -0.13857109526572012, 9.9843695780195716e-6, 1.5056327351493116e-7,
        };

        // The power of two at or below m (1 for 0): dividing by it is exact.
        // A sum of squares back in the readings' units: zero stays zero (0 · s² was NaN once s² overflowed, for readings
        // near 1e308), and s is applied twice so a small sum is not lost to an s² that alone over- or underflows.
        private static double Unscale(double v, double s) => v == 0 ? 0 : v * s * s;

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

        private static double LnGamma(double x)
        {
            if (double.IsPositiveInfinity(x)) return x;
            if (x < 0.5)
            {
                // Γ(x) = Γ(x + 1)/x for 0 < x < ½; the reflection formula's π/sin(πx) overflows for x below ~1e-308.
                if (x > 0) return LnGamma(x + 1) - Math.Log(x);
                return Math.Log(Math.PI / Math.Abs(Math.Sin(Math.PI * (x - Math.Round(x))))) - LnGamma(1 - x); // reflection, sin(πx) reduced as SpecialFunctions.SinPi
            }
            // Near its zeros at 1 and 2 ln Γ is tiny, and the Lanczos sum, accurate only absolutely, kept ~1e-5 of it.
            if (x >= 0.8 && x <= 1.2) return LnGammaNearOne(x - 1);
            if (x >= 1.8 && x <= 2.2) return Math.Log(x - 1) + LnGammaNearOne(x - 2);   // x − 1 is exact
            double a = Lanczos[0];
            double t = x + 6.5;
            double xm1 = x - 1;
            for (int i = 1; i < Lanczos.Length; i++) a += Lanczos[i] / (xm1 + i);
            return LnSqrt2Pi + (xm1 + 0.5) * Math.Log(t) - t + Math.Log(a);
        }

        // ζ(2) … ζ(25), for the series of ln Γ(1 + z).
        private static readonly double[] Zeta =
        {
            1.6449340668482264, 1.2020569031595942, 1.0823232337111381, 1.03692775514337, 1.0173430619844492,
            1.0083492773819229, 1.0040773561979444, 1.0020083928260821, 1.000994575127818, 1.0004941886041194,
            1.000246086553308, 1.0001227133475785, 1.0000612481350588, 1.000030588236307, 1.0000152822594086,
            1.0000076371976379, 1.000003817293265, 1.0000019082127165, 1.0000009539620338, 1.0000004769329869,
            1.0000002384505027, 1.0000001192199259, 1.0000000596081891, 1.0000000298035034,
        };

        // ln Γ(1 + z) = −γz + Σₖ₌₂ ζ(k)(−z)ᵏ/k for |z| <= 0.2 (the terms fall by 5× each, 24 of them reach 1e-18 relative).
        private static double LnGammaNearOne(double z)
        {
            double w = -z, wk = w, sum = 0.57721566490153286 * w;
            for (int k = 2; k < Zeta.Length + 2; k++)
            {
                wk *= w;
                sum += Zeta[k - 2] * wk / k;
            }
            return sum;
        }

        private const double Tiny = 1e-300;
        private const double Eps = 1e-16;

        /// <summary>Regularized incomplete gamma P(a, x) and its complement Q(a, x), each computed directly.</summary>
        private static void GammaPQ(double a, double x, out double p, out double q)
        {
            if (x <= 0) { p = 0; q = 1; return; }
            if (double.IsPositiveInfinity(x)) { p = 1; q = 0; return; }
            if (a >= TemmeMinShape) { GammaTemme(a, x, out p, out q); return; }
            double lnPre = LnPrefix(a, x);
            if (x < a + 1)
            {
                if (a < 1e-300)
                {
                    // The series' 1/a overflows below ~5.6e-309 (P came out NaN at a = 5e-324); Q directly, P = 1 − Q.
                    q = SmallShapeQ(a, x);
                    p = 1 - q;
                    return;
                }
                double ap = a, sum = 1.0 / a, del = sum;
                for (int n = 0; n < 100000; n++)
                {
                    ap += 1;
                    del *= x / ap;
                    sum += del;
                    if (Math.Abs(del) < Math.Abs(sum) * Eps) break;
                }
                p = sum * Math.Exp(lnPre);
                if (p > 1) p = 1;
                q = 1 - p;
                // P from the series carries lnΓ(a)·eps through its prefix (690 eps at a = 1e-300); 1 − Q is exact to eps.
                if (a < 1 && p > 0.5) { q = SmallShapeQ(a, x); p = 1 - q; }
                return;
            }
            q = GammaFront(a, x) * GammaCf(a, x);
            if (q > 1) q = 1;
            p = 1 - q;
        }

        // A small shape puts P near 1, and 1 − P kept few of Q's digits (3e-8 relative at a = 5e-9). Directly:
        // Q = 1 − xᵃ/Γ(a + 1) − a·xᵃ/Γ(a + 1)·Σₙ₌₁ (−x)ⁿ/(n!(a + n)), the first difference by expm1.
        // lnΓ(1 + a) from a itself: a + 1 rounds away ~1e-16 of a, a relative 2e-8 of a shape near 5e-9. For x < a + 1.
        private static double SmallShapeQ(double a, double x)
        {
            double u = a * Math.Log(x) - (a <= 0.2 ? LnGammaNearOne(a) : LnGamma(a + 1)), term = 1, s = 0;
            for (int n = 1; n < 200; n++)
            {
                term *= -x / n;
                double t = term / (a + n);
                s += t;
                if (Math.Abs(t) <= Eps * Math.Abs(s)) break;
            }
            return -Expm1(u) - a * Math.Exp(u) * s;
        }

        // Continued fraction for Q(a, x) without its prefix x^a e^(−x)/Γ(a) (modified Lentz), for x >= a + 1.
        private static double GammaCf(double a, double x)
        {
            double b = x + 1 - a, c = 1 / Tiny, d = 1 / b, h = d;
            for (int i = 1; i < 100000; i++)
            {
                double an = -i * (i - a);
                b += 2;
                d = an * d + b; if (Math.Abs(d) < Tiny) d = Tiny;
                c = b + an / c; if (Math.Abs(c) < Tiny) c = Tiny;
                d = 1 / d;
                double del = d * c;
                h *= del;
                if (Math.Abs(del - 1) < Eps) break;
            }
            return h;
        }

        // e^(z²)·erfc(z) for z >= 0, without the underflow of erfc past z ≈ 27.
        private static double Erfcx(double z)
        {
            if (z < 1.5)
            {
                GammaPQ(0.5, z * z, out _, out double q);
                return Math.Exp(z * z) * q;
            }
            return z / 1.7724538509055160 * GammaCf(0.5, z * z); // erfc(z) = (z e^(−z²)/√π)·CF
        }

        // The series and continued fraction above need ~10·√a terms, so past a ≈ 1e8 (chi-square df 2e8) they hit their
        // iteration cap and return silently wrong values. From a = 1e7 up, Temme's uniform asymptotic expansion
        // (DLMF 8.12.7–8.12.10) is used instead, with two correction terms (truncation ~ 4e-3/a², under 1e-16 here):
        //   Q(a, x) = ½·erfc(η·√(a/2)) + e^(−aη²/2)/√(2πa) · (c₀(η) + c₁(η)/a),  ½η² = λ − 1 − ln λ,  λ = x/a,
        // and P by the mirror formula for η < 0, so the small tail is always computed directly. Measured against 40-digit
        // references for a from 1e5 to 1e9 out to ±30σ: below 1.3e-13 relative (the residue is the conditioning of x).
        private const double TemmeMinShape = 1e7;

        // Taylor coefficients of c₀(η) and c₁(η) at η = 0 (exact rationals from series reversion, rounded), used where the
        // closed forms below cancel.
        private static readonly double[] TemmeC0 =
        {
            -0.3333333333333333, 0.08333333333333333, -0.014814814814814815, 0.0011574074074074073, 0.0003527336860670194,
            -0.0001787551440329218, 3.919263178522438e-05, -2.185448510679992e-06, -1.85406221071516e-06,
            8.296711340953087e-07, -1.7665952736826078e-07, 6.707853543401498e-09, 1.0261809784240309e-08,
            -4.382036018453353e-09, 9.14769958223679e-10, -2.5514193994946248e-11,
        };

        private static readonly double[] TemmeC1 =
        {
            -0.001851851851851852, -0.003472222222222222, 0.0026455026455026454, -0.0009902263374485596,
            0.00020576131687242798, -4.018775720164609e-07, -1.8098550334489977e-05, 7.64916091608111e-06,
            -1.6120900894563446e-06, 4.647127802807434e-09, 1.378633446915721e-07, -5.752545603517705e-08,
            1.1951628599778148e-08, -1.7543241719747647e-11,
        };

        private static void GammaTemme(double a, double x, out double p, out double q)
        {
            double t = (x - a) / a, lm1 = t;            // λ − 1
            double y = -a * Log1pmx(t);                  // aη²/2 = a(λ − 1 − ln λ), cancellation-free
            double eta = Math.Sqrt(2 * y / a);
            if (t < 0) eta = -eta;
            double c0 = Math.Abs(eta) < 0.5 ? Horner(TemmeC0, eta) : 1 / lm1 - 1 / eta;
            double c1 = Math.Abs(eta) < 1 ? Horner(TemmeC1, eta)
                : 1 / (eta * eta * eta) - 1 / (lm1 * lm1 * lm1) - 1 / (lm1 * lm1) - 1 / (12 * lm1);
            double r = Math.Exp(-y) / Math.Sqrt(2 * Math.PI * a) * (c0 + c1 / a);
            GammaPQ(0.5, y, out _, out double erfcHalf);
            double half = 0.5 * erfcHalf;                // ½·erfc(|η|·√(a/2))
            if (eta >= 0) { q = half + r; p = 1 - q; }
            else { p = half - r; q = 1 - p; }
        }

        private static double Horner(double[] c, double x)
        {
            double r = 0;
            for (int i = c.Length - 1; i >= 0; i--) r = r * x + c[i];
            return r;
        }

        /// <summary>
        /// Regularized incomplete beta I_x(a, b) and its complement, given x and 1 − x separately (so the caller can
        /// supply 1 − x without cancellation). Each value is computed directly in its own small regime.
        /// </summary>
        private static void BetaI(double x, double oneMinusX, double a, double b, out double ix, out double ixc)
        {
            // Each value is formed in its own regime and the other as 1 − it, which can step just outside [0, 1]
            // (1.0000000000000155 at shapes near 1e-100): clamped, since a probability is reported.
            BetaICore(x, oneMinusX, a, b, out ix, out ixc);
            ix = Math.Min(1, Math.Max(0, ix));
            ixc = Math.Min(1, Math.Max(0, ixc));
        }

        private static void BetaICore(double x, double oneMinusX, double a, double b, out double ix, out double ixc)
        {
            if (x <= 0) { ix = 0; ixc = 1; return; }
            if (oneMinusX <= 0) { ix = 1; ixc = 0; return; }
            if (double.IsInfinity(a + b))
            {
                // a + b overflows only when the smaller shape is above ~1e292, so the spread about the mode a/(a + b),
                // ~1/√min(a, b), is far below a double's resolution there: I is a step. x < a/(a + b) is x·b < (1 − x)·a,
                // which cannot overflow; λ and the forms below overflowed to NaN (I_0.5(MaxValue, MaxValue)).
                double below = x * b, above = oneMinusX * a;
                ix = below < above ? 0 : below > above ? 1 : 0.5;
                ixc = 1 - ix;
                return;
            }
            if (Math.Min(a, b) > 100)
            {
                // Near the mode with both parameters large (TOMS 708's region for BASYM): λ = a − (a+b)x, formed on the
                // side where it cancels least; λ >= 0 is the lower side.
                double lambda = a > b ? (a + b) * oneMinusX - b : a - (a + b) * x;
                double limit = 0.03 * Math.Min(a, b);
                if (lambda >= 0 && lambda <= limit) { ix = Basym(a, b, lambda); ixc = 1 - ix; return; }
                if (lambda < 0 && -lambda <= limit) { ixc = Basym(b, a, -lambda); ix = 1 - ixc; return; }
                // Elsewhere TOMS 708's BFRAC, on the side of the mean where the tail is the smaller, as TOMS 708 does for
                // both parameters past 100. The Lentz fraction's rounding grows with the parameters: I at x = 0.0017,
                // a = 883, b = 558,023 was off by 2e-14 (1.4e-12 on its complement), and F's upper tail at d1 = 3989,
                // d2 = 2.4e6 by 5e-12; BFRAC holds 4e-15 there. BGRAT is not taken here either: at a = 644, b = 463,799 its
                // complement was off by 8e-14, and against 40-digit references it was the worse of the two nearly everywhere.
                if (lambda >= 0)
                {
                    ix = Math.Exp(BetaLnFront(x, oneMinusX, a, b)) * Bfrac(a, b, x, oneMinusX, lambda);
                    ixc = 1 - ix;
                }
                else
                {
                    ixc = Math.Exp(BetaLnFront(x, oneMinusX, a, b)) * Bfrac(b, a, oneMinusX, x, -lambda);
                    ix = 1 - ixc;
                }
                return;
            }
            // Which side of (a + 1)/(a + b + 2) x lies on, decided by whichever of x and 1 − x is the smaller: at
            // a = 1e20 both x and the split round to 1, and the upper branch returned a negative upper tail.
            if (x <= 0.5 ? x < (a + 1) / (a + b + 2) : oneMinusX > (b + 1) / (a + b + 2))
            {
                if (UseBgrat(a, b) && Bgrat(x, oneMinusX, a, b, out ix, out ixc)) return;
                double front = BetaFront(x, oneMinusX, a, b, a);
                ix = front == 0 ? 0 : front * BetaCf(x, oneMinusX, a, b);
                ixc = 1 - ix;
                if (a < 1) SmallShapeTail(oneMinusX, x, b, a, ref ixc, ref ix);
            }
            else
            {
                if (UseBgrat(b, a) && Bgrat(oneMinusX, x, b, a, out ixc, out ix)) return;
                double front = BetaFront(x, oneMinusX, a, b, b);
                ixc = front == 0 ? 0 : front * BetaCf(oneMinusX, x, b, a);
                ix = 1 - ixc;
                if (b < 1) SmallShapeTail(x, oneMinusX, a, b, ref ix, ref ixc);
            }
        }

        // I_x(a, b) for b < 1 above the split, where it is the small tail (a small b puts the mass near 1), so 1 − the
        // continued fraction's I_(1−x)(b, a) kept only its absolute accuracy: I_0.7(1, 1e-20) = 1.2e-20 came out 2e-14.
        // Directly, by
        //   I_x(a, b) = x^a (1 − x)^b / (a·B(a, b)) · Σₙ (a+b)ₙ/(a+1)ₙ · xⁿ,
        // whose terms are positive and fall by at least x each (b < 1). Where that is too slow (x near 1) the first n
        // terms are summed and the rest, I_x(a + n, b), comes from BGRAT at a + n >= 1000 (TOMS 708's BUP and BGRAT).
        // The thousands of terms are summed with compensation (Neumaier). The result replaces the pair only where it is
        // the small tail (below 0.25, where 1 − the big tail would lose 2 bits or more); nothing changes if BGRAT fails.
        private static void SmallShapeTail(double x, double oneMinusX, double a, double b, ref double small, ref double big)
        {
            double front = BetaFront(x, oneMinusX, a, b, a);
            // The terms fall below 1e-17 of the first after ~39/(−ln x) of them.
            bool direct = -LnOf(x, oneMinusX) * 4000 >= 40;
            int n = direct ? 4000 : (int)Math.Max(0, Math.Ceiling(1000 - a));
            double sum = 0, comp = 0, term = 1;
            for (int i = 0; i < n; i++)
            {
                double t = sum + term;
                comp += Math.Abs(sum) >= Math.Abs(term) ? (sum - t) + term : (term - t) + sum;
                sum = t;
                term *= (a + b + i) / (a + 1 + i) * x;
                if (direct && term <= 1e-17 * sum) break;
            }
            double value = front * (sum + comp);
            if (!direct)
            {
                if (!Bgrat(x, oneMinusX, a + n, b, out double rest, out _)) return;
                value += rest;
            }
            if (!(value < 0.25)) return;
            small = value;
            big = 1 - value;
        }

        // x^a (1 − x)^b / (B(a, b)·s), s being a or b. With p = min(a, b) below 1, 1/B(a, b) carries a factor p (lnΓ(p) =
        // lnΓ(1 + p) − ln p), applied outside the exponential as p/s <= 1: inside, the rounding of ln p (690 at p = 1e-300)
        // put up to ~250 eps on the tail, and at a = b = 5e-324 dividing by s after the exponential underflowed (I_x came
        // out 0, not ½). When the whole underflows the tail is 0 and the continued fraction is not formed.
        private static double BetaFront(double x, double oneMinusX, double a, double b, double s)
        {
            double p = Math.Min(a, b), ln = BetaLnFront(x, oneMinusX, a, b);
            if (p < 1) return Math.Exp(ln) * (p / s);
            return ln < -700 ? Math.Exp(ln - Math.Log(s)) : Math.Exp(ln) / s;
        }

        // ln( x^a (1 − x)^b / B(a, b) ). For a, b >= 10 the three terms are each ~(a + b) and cancel to a small number, so
        // with Stirling for ln B they are recombined as a·(ln(1 + e₁) − e₁) + b·(ln(1 + e₂) − e₂) + ½ln(ab/(a+b)) − ½ln 2π
        // − corr, where x = x₀(1 + e₁), 1 − x = y₀(1 + e₂) about the mode x₀ = a/(a+b) (a·e₁ + b·e₂ = 0 exactly), the
        // same decomposition as TOMS 708's BRCOMP. The direct form was off by ~1e-11 relative at a = b = 1e6.
        // For min(a, b) < 1 it is ln( x^a (1 − x)^b / (p·B(a, b)) ), p = min(a, b) (see BetaFront).
        private static double BetaLnFront(double x, double oneMinusX, double a, double b)
        {
            double p = Math.Min(a, b), q = Math.Max(a, b);
            if (q < 10) return a * LnOf(x, oneMinusX) + b * LnOf(oneMinusX, x) - (p < 1 ? LnPBeta(p, q) : LnBeta(a, b));
            if (p < 10)
            {
                // ln B = lnΓ(p) + lnΓ(q) − lnΓ(p+q), the last two by Stirling: corr + p − p·ln(p+q) + (q − ½)·ln(1 − p/(p+q)).
                // p·ln(p+q) cancels against p·ln x_p, x_p being the variable that carries p (FCdf(0.5, 5, 1e300): two
                // terms of ~1700 left 1e-13 relative), so they are merged as p·ln(x_p·(p+q)), the product formed first.
                bool aSmall = a <= b;
                double xp = aSmall ? x : oneMinusX;
                double lnXq = aSmall ? LnOf(oneMinusX, x) : LnOf(x, oneMinusX);
                double cq = StirlingCorr(q) - StirlingCorr(p + q);
                double lnGp = p < 1 ? LnGamma1p(p) : LnGamma(p);
                return p * Math.Log(xp * (p + q)) + q * lnXq - lnGp - cq - p - (q - 0.5) * Log1p(-p / (p + q));
            }
            double ab = a + b;
            // λ = a − (a+b)x = (a+b)(1 − x) − b, formed on the side where it cancels least (TOMS 708); e₁ = −λ/a, e₂ = λ/b.
            double lambda = a > b ? ab * oneMinusX - b : a - ab * x;
            // Far from the mode (|e| > 0.6) ln(1 + e) is taken as ln(x/x₀) directly, as BRCOMP does.
            double e1 = -lambda / a, e2 = lambda / b;
            double u = Math.Abs(e1) > 0.6 ? Math.Log(x / (a / ab)) - e1 : Log1pmx(e1);
            double v = Math.Abs(e2) > 0.6 ? Math.Log(oneMinusX / (b / ab)) - e2 : Log1pmx(e2);
            double corr = StirlingCorr(a) + StirlingCorr(b) - StirlingCorr(ab);
            return a * u + b * v + 0.5 * Math.Log(a / ab * b) - LnSqrt2Pi - corr;
        }

        // The continued fraction's relative error grows like 1e-17 × the larger parameter (its odd terms approach −1), so
        // at F's denominator df of 1e8–1e9 it is off by ~1e-8. There the large-parameter expansion takes over; measured
        // against 40-digit references it stays near 1e-14 while small² ≤ big (it diverges once small² ≫ big).
        private static bool UseBgrat(double big, double small) => big >= 1000 && small * small <= big;

        // Didonato & Morris' asymptotic expansion (TOMS 708, BGRAT) for I_x(a, b) with a large and b small:
        //   I_x(a, b) = R·(Q(b, z) + r·Σ dₙJₙ),  ν = a + (b − 1)/2,  z = −ν·ln x,  R = Γ(a+b)/(Γ(a)·ν^b),
        //   r = z^b·e^(−z)/Γ(b). The complement 1 − I is formed from its own pieces, P(b, z) − (R − 1)·Q − R·r·Σ, so
        // it stays accurate too (both callers have z ≳ b + 1, where P is not small). Returns false if it fails to
        // converge, and the caller falls back to the continued fraction.
        private static bool Bgrat(double x, double oneMinusX, double a, double b, out double ix, out double ixc)
        {
            ix = ixc = double.NaN;
            double bm1 = b - 1, nu = a + 0.5 * bm1;
            double lnx = oneMinusX > 0.375 ? Math.Log(x) : Log1p(-oneMinusX);
            double z = -nu * lnx;
            if (!(z > 0)) return false;
            // ln R = lnΓ(a+b) − lnΓ(a) − b·ln ν, from Stirling with the a·ln a pieces cancelled analytically (a >= 1000).
            double lnR = (a + b - 0.5) * Log1p(b / a) - b - b * Log1p(bm1 / (2 * a)) + StirlingCorr(a + b) - StirlingCorr(a);
            double rr = Math.Exp(lnR), rm1 = Expm1(lnR);
            GammaPQ(b, z, out double p, out double q);
            double r = GammaFront(b, z);
            double sum = 0;
            if (r > 0)
            {
                double v = 0.25 / (nu * nu), t2 = 0.25 * lnx * lnx;
                double j = q / r, t = 1, cn = 1, scale = j;
                var c = new double[30];
                var d = new double[30];
                int n2 = 0;
                bool converged = false;
                for (int n = 1; n <= 30; n++)
                {
                    double bp2n = b + n2;
                    j = (bp2n * (bp2n + 1) * j + (z + bp2n + 1) * t) * v;
                    n2 += 2;
                    t *= t2;
                    cn /= n2 * (n2 + 1.0);
                    c[n - 1] = cn;
                    double s = 0, coef = b - n;
                    for (int i = 1; i < n; i++) { s += coef * c[i - 1] * d[n - i - 1]; coef += b; }
                    d[n - 1] = bm1 * cn + s / n;
                    double dj = d[n - 1] * j;
                    sum += dj;
                    if (double.IsNaN(sum) || scale + sum <= 0) return false;
                    if (Math.Abs(dj) <= 1e-17 * (scale + sum)) { converged = true; break; }
                }
                if (!converged) return false;
            }
            ix = rr * (q + r * sum);
            ixc = p - rm1 * q - rr * r * sum;
            return ix >= 0 && ixc >= 0;
        }

        // Didonato & Morris' asymptotic expansion (TOMS 708, BASYM) for I_x(a, b) with a and b both large and x at or
        // below the mode, λ = a − (a+b)x in [0, 0.03·min(a, b)]. The continued fraction's rounding error grows with the
        // parameters there (2.6e-13 at I_½(1e6, 1e6), worse beyond); this is exact at the mode and otherwise within the
        // conditioning of x (measured to 1e9 against 40-digit quadrature).
        private static double Basym(double a, double b, double lambda)
        {
            const double e0 = 1.1283791670955126, e1 = 0.35355339059327376; // 2/√π, 2^(−3/2)
            const int num = 20;
            var a0 = new double[num + 1];
            var b0 = new double[num + 1];
            var c = new double[num + 1];
            var d = new double[num + 1];
            double h, r0, r1, w0;
            if (a < b) { h = a / b; r0 = 1 / (h + 1); r1 = (b - a) / b; w0 = 1 / Math.Sqrt(a * (h + 1)); }
            else { h = b / a; r0 = 1 / (h + 1); r1 = (b - a) / a; w0 = 1 / Math.Sqrt(b * (h + 1)); }
            double f = -a * Log1pmx(-lambda / a) - b * Log1pmx(lambda / b);
            double t = Math.Exp(-f);
            if (t == 0) return 0;
            double z0 = Math.Sqrt(f), z = 0.5 * (z0 / e1), z2 = f + f;
            a0[0] = 2.0 / 3 * r1;
            c[0] = -0.5 * a0[0];
            d[0] = -c[0];
            double j0 = 0.5 / e0 * Erfcx(z0), j1 = e1;
            double sum = j0 + d[0] * w0 * j1;
            double s = 1, h2 = h * h, hn = 1, w = w0, znm1 = z, zn = z2;
            for (int n = 2; n <= num; n += 2)
            {
                hn *= h2;
                a0[n - 1] = 2 * r0 * (1 + h * hn) / (n + 2);
                int np1 = n + 1;
                s += hn;
                a0[np1 - 1] = 2 * r1 * s / (n + 3);
                for (int i = n; i <= np1; i++)
                {
                    double r = -0.5 * (i + 1);
                    b0[0] = r * a0[0];
                    for (int m = 2; m <= i; m++)
                    {
                        double bsum = 0;
                        for (int j = 1; j < m; j++) bsum += (j * r - (m - j)) * a0[j - 1] * b0[m - j - 1];
                        b0[m - 1] = r * a0[m - 1] + bsum / m;
                    }
                    c[i - 1] = b0[i - 1] / (i + 1);
                    double dsum = 0;
                    for (int j = 1; j < i; j++) dsum += d[i - j - 1] * c[j - 1];
                    d[i - 1] = -(dsum + c[i - 1]);
                }
                j0 = e1 * znm1 + (n - 1) * j0;
                j1 = e1 * zn + n * j1;
                znm1 *= z2;
                zn *= z2;
                w *= w0;
                double t0 = d[n - 1] * w * j0;
                w *= w0;
                double t1 = d[np1 - 1] * w * j1;
                sum += t0 + t1;
                if (Math.Abs(t0) + Math.Abs(t1) <= Eps * sum) break;
            }
            double u = Math.Exp(-(StirlingCorr(a) + StirlingCorr(b) - StirlingCorr(a + b)));
            return e0 * t * u * sum;
        }

        // TOMS 708's BFRAC: I_x(a, b) / (x^a (1 − x)^b / B(a, b)) by Didonato & Morris' continued fraction in λ = a − (a+b)x
        // >= 0, for a and b above 100. Its partial numerators and denominators stay positive, so it loses no digits to
        // cancellation as the parameters grow.
        private static double Bfrac(double a, double b, double x, double y, double lambda)
        {
            double c = lambda + 1, c0 = b / a, c1 = 1 / a + 1, yp1 = y + 1;
            double n = 0, p = 1, s = a + 1, an = 0, bn = 1, anp1 = 1, bnp1 = c / c1, r = c1 / c;
            while (n < 10000)
            {
                n += 1;
                // (b − n)·x first: n·(b − n) overflowed for b near MaxValue (F tails at a denominator df of 8.5e307 came out
                // NaN), where w itself is about n·a.
                double t = n / a, w = n * ((b - n) * x), e = a / s;
                double alpha = p * (p + c0) * e * e * (w * x);
                e = (t + 1) / (c1 + t + t);
                double beta = n + w / s + e * (c + n * yp1);
                p = t + 1;
                s += 2;
                t = alpha * an + beta * anp1; an = anp1; anp1 = t;
                t = alpha * bn + beta * bnp1; bn = bnp1; bnp1 = t;
                double r0 = r;
                r = anp1 / bnp1;
                if (Math.Abs(r - r0) <= 1e-16 * r) break;
                an /= bnp1;
                bn /= bnp1;
                anp1 = r;
                bnp1 = 1;
            }
            return r;
        }

        // Continued fraction for I_x(a, b) (modified Lentz).
        private static double BetaCf(double x, double oneMinusX, double a, double b)
        {
            double qab = a + b, qap = a + 1, qam = a - 1;
            // 1 − (a+b)x/(a+1) = ((a+1) − (a+b)x)/(a+1) = (1 − b + (a+b)(1 − x))/(a+1). Each form subtracts numbers as large
            // as its biggest term, so take the one whose terms are smaller: the second for x near 1 with a large, the first
            // for x small with b large (F's lower tail at a big denominator df, where the second lost 1e-8).
            double c = 1;
            double d = Math.Max(qap, qab * x) <= Math.Max(Math.Abs(1 - b), qab * oneMinusX)
                ? (qap - qab * x) / qap
                : (1 - b + qab * oneMinusX) / qap;
            if (Math.Abs(d) < Tiny) d = Tiny;
            d = 1 / d;
            double h = d;
            for (int m = 1; m <= 100000; m++)
            {
                int m2 = 2 * m;
                // Each term as a product of bounded ratios ((b − m)x and (a + b + m)x are at most ~a + m on this side of
                // the split): multiplied out first, m(b − m) and (a + m)(a + b + m) overflowed at shapes near 1e300 and
                // the fraction became NaN (I_5e-324(2, MaxValue); F's CDF at d1 = 1e10, d2 = 1e300).
                double aa = m / (a + m2) * ((b - m) * x / (qam + m2));
                d = 1 + aa * d; if (Math.Abs(d) < Tiny) d = Tiny;
                c = 1 + aa / c; if (Math.Abs(c) < Tiny) c = Tiny;
                d = 1 / d;
                h *= d * c;
                aa = -(a + m) / (a + m2) * ((qab + m) * x / (qap + m2));
                d = 1 + aa * d; if (Math.Abs(d) < Tiny) d = Tiny;
                c = 1 + aa / c; if (Math.Abs(c) < Tiny) c = Tiny;
                d = 1 / d;
                double del = d * c;
                h *= del;
                if (Math.Abs(del - 1) < Eps) break;
            }
            return h;
        }

        // log(1 + x) accurate to a few ulps everywhere (Goldberg): corrects for the rounding of 1 + x.
        private static double Log1p(double x)
        {
            if (double.IsPositiveInfinity(x)) return x;          // ln(∞)·∞/∞ would be NaN
            double u = 1 + x;
            return u == 1 ? x : Math.Log(u) * x / (u - 1);
        }

        // e^x − 1 accurate to a few ulps (Goldberg / Kahan).
        private static double Expm1(double x)
        {
            double u = Math.Exp(x);
            if (u == 1) return x;
            double um1 = u - 1;
            return um1 == -1 ? -1 : um1 * x / Math.Log(u);
        }

        // log(1 + t) − t without cancellation for small t (the "bd0" trick behind accurate gamma tails).
        private static double Log1pmx(double t)
        {
            if (Math.Abs(t) >= 0.5) return Log1p(t) - t;
            double term = t, sum = 0;
            for (int n = 2; n < 200; n++)
            {
                term *= -t;
                double add = term / n;
                sum += add;
                if (Math.Abs(add) <= 1e-17 * Math.Abs(sum)) break;
            }
            return sum;
        }

        // ln(y) given y and 1 − y (both supplied accurately): the log of a value near 1 goes through log1p.
        private static double LnOf(double y, double oneMinusY) => y < 0.5 ? Math.Log(y) : Log1p(-oneMinusY);

        // Stirling series correction: lnΓ(x) = (x − ½)ln x − x + ½ln 2π + StirlingCorr(x), for x ≥ 10.
        private static double StirlingCorr(double x)
        {
            double r = 1 / x, r2 = r * r;
            return r * (1.0 / 12 + r2 * (-1.0 / 360 + r2 * (1.0 / 1260 + r2 * (-1.0 / 1680 + r2 * (1.0 / 1188
                 + r2 * (-691.0 / 360360 + r2 * (1.0 / 156 + r2 * (-3617.0 / 122400))))))));
        }

        // StirlingCorr(x + a) − StirlingCorr(x) for a > 0 without the cancellation (the two corrections agree to ~a/x):
        // each rʸᵏ − rₓᵏ is (r_y − r_x)·Σ r_yʲ r_xᵏ⁻¹⁻ʲ, with r_y − r_x = −a/(x(x + a)).
        private static double StirlingCorrDiff(double x, double a)
        {
            double rx = 1 / x, ry = 1 / (x + a), sum = 0;
            for (int n = 0; n < StirlingCoefficients.Length; n++)
            {
                double g = 0, py = 1;
                for (int j = 0, k = 2 * n + 1; j < k; j++, py *= ry) g += py * Math.Pow(rx, k - 1 - j);
                sum += StirlingCoefficients[n] * g;
            }
            return -a / (x * (x + a)) * sum;
        }

        private static readonly double[] StirlingCoefficients =
            { 1.0 / 12, -1.0 / 360, 1.0 / 1260, -1.0 / 1680, 1.0 / 1188, -691.0 / 360360, 1.0 / 156, -3617.0 / 122400 };

        // ln B(a, b) without the catastrophic lnΓ(a+b) − lnΓ(a) − lnΓ(b) cancellation for large arguments
        // (the same decomposition R's lbeta uses).
        private static double LnBeta(double a, double b)
        {
            double p = Math.Min(a, b), q = Math.Max(a, b);
            if (p >= 10)
            {
                double corr = StirlingCorr(p) + StirlingCorr(q) - StirlingCorr(p + q);
                return -0.5 * Math.Log(q) + LnSqrt2Pi + corr + (p - 0.5) * Math.Log(p / (p + q)) + q * Log1p(-p / (p + q));
            }
            if (q >= 10)
            {
                double corr = StirlingCorr(q) - StirlingCorr(p + q);
                return LnGamma(p) + corr + p - p * Math.Log(p + q) + (q - 0.5) * Log1p(-p / (p + q));
            }
            return LnGamma(p) + LnGamma(q) - LnGamma(p + q);
        }

        // x^a e^(−x) / Γ(a). For a < 1 as a·x^a e^(−x)/Γ(a + 1): lnΓ(a) = lnΓ(a + 1) − ln a is ~690 at a = 1e-300, and its
        // rounding inside the exponential put up to ~250 eps on Q(a, x) for x >= a + 1 and on BGRAT's terms.
        private static double GammaFront(double a, double x) =>
            a < 1 ? a * Math.Exp(a * Math.Log(x) - x - LnGamma1p(a)) : Math.Exp(LnPrefix(a, x));

        // lnΓ(1 + a) for a >= 0, from a itself near 0 (1 + a rounds away a's low digits).
        private static double LnGamma1p(double a) => a <= 0.2 ? LnGammaNearOne(a) : LnGamma(1 + a);

        // ln( x^a e^(−x) / Γ(a) ), stable for large a where a·ln x, x and lnΓ(a) are huge and nearly cancel.
        private static double LnPrefix(double a, double x)
        {
            if (a < 10) return a * Math.Log(x) - x - LnGamma(a);
            // a·ln x − x − lnΓ(a) = a·(ln r − (r − 1)) + ½ln a − ½ln 2π − corr(a), r = x/a. Near r = 1 use the
            // cancellation-free log1p(t) − t series; far from it take ln r directly (1 + t would round away digits).
            double r = x / a;
            double core = r < 0.5 || r > 2 ? Math.Log(r) - (r - 1) : Log1pmx((x - a) / a);
            return a * core + 0.5 * Math.Log(a) - LnSqrt2Pi - StirlingCorr(a);
        }

        // ln(p·B(p, q)) for p < 1 and q < 10, with ln p left out of lnΓ(p) (and of lnΓ(q) when q < 1 too; see BetaFront).
        private static double LnPBeta(double p, double q)
        {
            if (q < 1) return LnGamma1p(p) + LnGamma1p(q) - LnGamma1p(p + q) + Log1p(p / q);
            return LnGamma1p(p) + LnGamma(q) - LnGamma(p + q);
        }
    }
}
