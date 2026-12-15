// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;

namespace ToolBelt.Visualization
{
    /// <summary>A computed set of axis ticks: positions, their labels, and the spacing between them.</summary>
    public sealed class TickSet
    {
        internal TickSet(IReadOnlyList<double> values, IReadOnlyList<string> labels, double step, double min, double max)
        {
            Values = values;
            Labels = labels;
            Step = step;
            Min = min;
            Max = max;
        }

        /// <summary>Tick positions in data units, ascending.</summary>
        public IReadOnlyList<double> Values { get; }

        /// <summary>A label per tick, formatted to the precision the spacing warrants.</summary>
        public IReadOnlyList<string> Labels { get; }

        /// <summary>The spacing between ticks (for log ticks, the decade factor, i.e. 10).</summary>
        public double Step { get; }

        /// <summary>The suggested axis range: for loose labelling the outermost ticks, widened to the data where an end tick stands within a billionth of a step inside it; else the data range.</summary>
        public double Min { get; }

        /// <summary>See <see cref="Min"/>.</summary>
        public double Max { get; }

        public int Count => Values.Count;
    }

    /// <summary>
    /// "Nice" axis ticks: round steps of 1, 2 or 5 × 10ⁿ for linear axes, whole decades for log axes, and
    /// clock-friendly steps (1/2/5/10/15/30 s, 1/2/5/10/15/30 min, 1/2/3/6/12 h …) for time axes, each with
    /// matching labels. The linear and time pickers choose the smallest nice step whose tick count does not
    /// exceed <c>maxTicks</c>, so the bound is guaranteed (unlike the classic loose heuristics) — with one
    /// unavoidable exception: ticks sit on multiples of the step, so a loose range straddling zero needs at least
    /// three (−s, 0, s) even when <c>maxTicks</c> is 2 (it must be 2 to 10,000). With
    /// <c>loose</c> labelling the ticks bracket the data and <see cref="TickSet.Min"/>/<see cref="TickSet.Max"/>
    /// give the rounded axis range (a tick within a billionth of a step inside an end stands for it, so an end computed
    /// as 0.1 + 0.2 still ends on 0.3; Min/Max then still take in the data); otherwise only ticks inside the data range
    /// are returned. A flat range
    /// (<c>min == max</c>) has no inside, so it is first opened around its value (by 10% each side; at 0, [−1, 1], or [0, 1] for two ticks):
    /// its ticks, tight or loose, lie in that opened range, which <see cref="TickSet.Min"/>/<see cref="TickSet.Max"/>
    /// give, so an axis drawn from them still has width.
    /// </summary>
    public static class AxisTicks
    {
        /// <summary>Linear ticks over [<paramref name="min"/>, <paramref name="max"/>].</summary>
        public static TickSet Linear(double min, double max, int maxTicks = 6, bool loose = true)
        {
            double givenMin = Math.Min(min, max), givenMax = Math.Max(min, max);
            bool opened = Normalize(ref min, ref max, maxTicks);
            // A flat range has no inside to keep: its ticks lie in the opened range, which is the tight range too
            // (Linear(4e-300, 4e-300, 6, false), opened past the subnormal guard, came back flat with one tick).
            if (givenMin == givenMax) { givenMin = min; givenMax = max; }
            // max − min overflowed for ±1e308, but dividing first lost a span of a few ulps at 1e15 (1e15 + 8.125 to
            // 1e15 + 8.25 gave 0): Log10(0) cast to int.MinValue and the search walked 2³¹ steps, then indexed out of range.
            double raw = double.IsInfinity(max - min) ? max / (maxTicks - 1) - min / (maxTicks - 1) : (max - min) / (maxTicks - 1);
            // The step is digit × 10^exponent and each tick is parsed from its exact decimal (k·digit)E(exponent):
            // rounding k·step to at most 15 decimals collapsed every tick of [1.6e-19, 1.7e-19] onto 0.
            // With two ticks the division doesn't halve the span, so ±1e308 still overflowed: Log10(∞) cast to int.MinValue,
            // every candidate parsed to 0 and the search walked all 2³¹ steps (4 minutes) before indexing out of range.
            double logRaw = double.IsInfinity(raw) ? Math.Log10(max / 2 - min / 2) + Math.Log10(2.0 / (maxTicks - 1)) : Math.Log10(raw);
            // A tight axis counts only the ticks inside the range, so a step below span / (maxTicks − 1) can fit: starting
            // at that magnitude, Linear(0.03, 0.13, 2, false) took step 0.1 (one tick) over 0.05 (0.05 and 0.1). A decade
            // lower reaches span / (maxTicks + 1), below which no step fits. A loose axis starts there too: at two ticks a
            // step below the span can already reach the largest magnitude, so Linear(−0.5, 0.5, 2) started at 1 and gave
            // −1, 0, 1 where 0.5 gives −0.5, 0, 0.5 (as ±0.49 did).
            int exponent0 = (int)Math.Floor(logRaw) - 1;
            double step = 0;
            int digit = 1, exponent = exponent0;
            // Walk 1, 2, 5, 10, 20, 50 … × magnitude until the ticks fit. Once the step reaches the largest magnitude
            // on the axis the count is at its true floor — 2, or 3 when the range straddles zero (−s, 0, s) — and no
            // larger step can do better, so stop there. (Merely spanning the range is not enough: a step just wider
            // than the range can still put a grid line inside it.) Loose only: a tight axis drops −s and s once the step
            // passes the range, so Linear(−1, 1, 2, false) stopped at step 1 with three ticks where step 2 has one.
            double reach = Math.Max(Math.Abs(min), Math.Abs(max));
            bool overflowed = false;
            for (int i = 0; ; i++)
            {
                int d = NiceMultipliers[i % 3], e = exponent0 + i / 3;
                double candidate = Decimal(d, e);
                if (double.IsInfinity(candidate)) { overflowed = true; break; } // only near double.MaxValue: keep the last finite step
                step = candidate; digit = d; exponent = e;
                // A tight axis keeps only the ticks inside the range, so only those count: counting the bracketing ones
                // chose step 10 for Linear(3.4, 6.68, 2, false), which has no tick inside, over step 2 (4 and 6).
                // Counted as emitted, at each tick's exact decimal: the quotient min / step is off by more than a 1e-9 slack
                // once it passes about 1e7, so a data end on a tick fell outside it (a whole extra loose step below
                // 2262700.476, and a coarser step than fitted: Linear(−85.88, −85.87999994163204, 11, false) took 1e-8).
                long count = CountTicks(min, max, candidate, loose, k => Decimal(k * d, e));
                if (count <= maxTicks || (loose && candidate >= reach && count != long.MaxValue))
                    break;
            }

            int decimals = DecimalsFor(step);
            var values = new List<double>();
            var multiples = new List<long>();
            int dg = digit, ex = exponent;
            if (TickRange(min, max, step, loose, k => Decimal(k * dg, ex), out long first, out long last))
                for (long k = first; k <= last; k++)
                {
                    double v = Decimal(k * digit, exponent);
                    if (double.IsInfinity(v)) continue; // a loose tick past double.MaxValue
                    values.Add(v);
                    multiples.Add(k * digit);
                }
            // The search ran out of finite steps with the tight count still over the bound (Linear(−1.5e308, 1.5e308, 2,
            // false) kept −1e308, 0 and 1e308): only 0 is a finite multiple of the next step, so 0 alone is kept, and a
            // range without it falls to its ends below.
            if (overflowed && !loose && values.Count > maxTicks)
                for (int i = values.Count - 1; i >= 0; i--)
                    if (multiples[i] != 0) { values.RemoveAt(i); multiples.RemoveAt(i); }
            var labels = new List<string>(values.Count);
            // One format for the whole axis, from its largest magnitude: per tick, 0..1.2e7 read 0|5000000|1E+7|1.5E+7.
            double axisMag = values.Count == 0 ? 0 : Math.Max(Math.Abs(values[0]), Math.Abs(values[values.Count - 1]));
            for (int i = 0; i < values.Count; i++)
                labels.Add(FormatLinear(values[i], step, decimals, axisMag, multiples[i], exponent));
            // A range a few ulps wide has no tick inside at any step (Linear(253583.40202531937, 253583.40202531934, 6,
            // false) came back empty, an unlabelled axis): its ends are the ticks, as for an opened range.
            if (!loose && (opened || values.Count == 0)) return Within(values, labels, step, givenMin, givenMax);
            return loose
                ? new TickSet(values, labels, step, Math.Min(values[0], min), Math.Max(values[values.Count - 1], max))
                : new TickSet(values, labels, step, min, max);
        }

        /// <summary>
        /// Decade ticks (…, 0.1, 1, 10, 100, …) for a log axis over a strictly positive range. Loose labelling
        /// rounds out to whole decades. A tight range that holds fewer than two decades (e.g. [2, 8]) gets
        /// <see cref="Linear"/> ticks inside it instead, so the axis is never unlabelled (a flat range, which has no
        /// inside, gets those of the opened range, as <see cref="AxisTicks"/> describes).
        /// </summary>
        public static TickSet Log10(double min, double max, bool loose = true)
        {
            if (double.IsNaN(min) || double.IsNaN(max) || double.IsInfinity(min) || double.IsInfinity(max))
                throw new ArgumentOutOfRangeException(nameof(min), "Range must be finite.");
            if (!(min > 0) || !(max > 0)) throw new ArgumentOutOfRangeException(nameof(min), "A log axis needs a strictly positive range.");
            if (min > max) (min, max) = (max, min);
            // Decades stay representable: 10^-324 is 0 and 10^309 is ∞ (a log frame rejects both), so the loose range
            // ends at the data there instead.
            int lo = Math.Max(-323, (int)Math.Floor(Math.Log10(min) + 1e-9));
            int hi = Math.Min(308, (int)Math.Ceiling(Math.Log10(max) - 1e-9));
            // Log10 of a subnormal is off by far more than the slack (Log10(1e-320) = −320.0000049), which added a decade
            // below the data, and the slack itself moved data a hair past a decade onto it (0.9999999999 gave a first tick
            // of 1, above the data): checked against the decades themselves, outward and then inward.
            while (lo > -323 && Decimal(1, lo) > min) lo--;
            while (hi < 308 && Decimal(1, hi) < max) hi++;
            if (lo < hi && Decimal(1, lo + 1) <= min) lo++;
            if (hi > lo && Decimal(1, hi - 1) >= max) hi--;
            if (hi == lo) { if (hi < 308) hi++; else lo--; }
            var values = new List<double>();
            var labels = new List<string>();
            for (int e = lo; e <= hi; e++)
            {
                double v = Decimal(1, e); // correctly rounded: Math.Pow(10, −320) is off on .NET Framework
                // Exactly inside: a slack of 1e-9 kept 1e-163 for a range starting at 1.0000000000000001e-163.
                if (!loose && (v < min || v > max)) continue;
                values.Add(v);
                labels.Add(e >= -3 && e <= 5
                    ? v.ToString("0.###", CultureInfo.InvariantCulture)
                    : "1e" + e.ToString(CultureInfo.InvariantCulture));
            }
            if (!loose && values.Count < 2)
            {
                TickSet linear = Linear(min, max, 6, loose: false); // no decade inside [2, 8] left the axis with no ticks
                // A flat range under ~1e-300 opens across or onto 0 ([ε, ε] became [0, 2e-300]), which no log axis can
                // draw: it opens to its decades instead.
                return linear.Min > 0 ? linear : Log10(min, max, loose: true);
            }
            return loose
                ? new TickSet(values, labels, 10, Math.Min(Decimal(1, lo), min), Math.Max(Decimal(1, hi), max))
                : new TickSet(values, labels, 10, min, max);
        }

        /// <summary>
        /// Ticks for a time axis given in seconds, on clock-friendly steps, labelled <c>s.fff</c>-style for
        /// sub-minute spans, <c>m:ss</c> under an hour and <c>h:mm:ss</c> beyond (hours are not wrapped at 24).
        /// </summary>
        public static TickSet Time(double minSeconds, double maxSeconds, int maxTicks = 6, bool loose = true)
        {
            double givenMin = minSeconds, givenMax = maxSeconds;
            Normalize(ref minSeconds, ref maxSeconds, maxTicks);
            double step = double.NaN;
            // As Linear: once the step reaches the largest magnitude no larger one has fewer loose ticks, so stop there
            // (Time(−1, 1, 2) fell through to day-wide ticks); a tight axis goes on to a step with fewer inside.
            double reach = Math.Max(Math.Abs(minSeconds), Math.Abs(maxSeconds));
            // Below a second the table is the 1-2-5 decimal series, which Linear continues past its 1 ms end:
            // [0.0001, 0.0002] got no tight ticks at all, and a loose [0, 0.001] axis.
            TickSet linear = Linear(givenMin, givenMax, maxTicks, loose);   // the caller's range: Linear opens it as it needs
            double fine = linear.Step;
            // Past 15 decimals the seconds labels and the rounding to them can't follow ([1.6e-19, 1.7e-19] came out as six
            // ticks at 0, all "0.000000000000000s"), so the linear ticks are used with their own labels.
            // Under a minute the labels are s.fff with one format, which keeps 15 significant digits: from 16 the ticks of
            // [10, 10 + 5e-14] all read "10.00000000000000s".
            if (fine < 1e-15 || (fine < TimeSteps[0] && reach < 60 && Math.Floor(Math.Log10(reach)) + 1 + DecimalsFor(fine) > 15))
            {
                var suffixed = new List<string>(linear.Labels.Count);
                foreach (string l in linear.Labels) suffixed.Add(l + "s");
                return new TickSet(linear.Values, suffixed, linear.Step, linear.Min, linear.Max);
            }
            if (fine < TimeSteps[0]) step = fine;
            else foreach (double candidate in TimeSteps)
            {
                int places = candidate >= 1 ? 0 : DecimalsFor(candidate);
                if (CountTicks(minSeconds, maxSeconds, candidate, loose, k => Clean(k * candidate, places)) <= maxTicks || (loose && candidate >= reach)) { step = candidate; break; }
            }
            if (double.IsNaN(step))
            {
                // Beyond the table (multi-day spans): fall back to whole multiples of a day on a nice 1-2-5 scale.
                TickSet days = Linear(minSeconds / 86400, maxSeconds / 86400, maxTicks, loose);
                step = Math.Max(1, days.Step) * 86400;
            }

            int decimals = step >= 1 ? 0 : DecimalsFor(step);
            // Near double.MaxValue k·step overflowed to ∞ (Time(0, MaxValue) threw from FormatTime, naming "seconds"),
            // and a multiple past 2^62 would not fit the long: the linear ticks, in seconds, are used there.
            // The ticks as emitted, as Linear's: Time(9866.4, 9866.400905337758, 10) started a whole step below 9866.4, and
            // a tight axis kept a tick at 0 for [9.46e-13, 4.5].
            bool stepped = TickRange(minSeconds, maxSeconds, step, loose, k => Clean(k * step, decimals), out long first, out long last);
            double firstMultiple = first, lastMultiple = last;
            // A day step past double.MaxValue (Time(0, 1.73e308, 2)) made 0 · ∞ = NaN, which got past an ∞-only test and
            // threw from FormatTime naming "seconds".
            if (!stepped || !(Math.Abs(firstMultiple * step) <= double.MaxValue) || !(Math.Abs(lastMultiple * step) <= double.MaxValue))
            {
                var suffixed = new List<string>(linear.Labels.Count);
                foreach (string l in linear.Labels) suffixed.Add(l + "s");
                return new TickSet(linear.Values, suffixed, linear.Step, linear.Min, linear.Max);
            }
            var values = new List<double>();
            for (long k = first; k <= last; k++) values.Add(Clean(k * step, decimals));
            // No tick inside a range a few ulps wide: the linear ticks, which are then its ends (it was unlabelled). And
            // the day steps were counted in days, not as the seconds ticks round, so Time(−5.82926823563374e24,
            // −5.829268235633367e24, 4, false) had five: the linear ticks keep to maxTicks.
            // Past a minute a sub-millisecond step's multiples need more digits than a double holds, and a loose set rounded
            // so could come out past maxTicks where Linear's fit (Time(12697535.9837974, 12697535.983797422, 6) had 7): the
            // linear ticks.
            if ((!loose && values.Count == 0) || (values.Count > maxTicks && (!loose || linear.Count < values.Count)))
            {
                var suffixed = new List<string>(linear.Labels.Count);
                foreach (string l in linear.Labels) suffixed.Add(l + "s");
                return new TickSet(linear.Values, suffixed, linear.Step, linear.Min, linear.Max);
            }
            // Label format follows the largest magnitude on the axis.
            double span = Math.Max(Math.Abs(minSeconds), Math.Abs(maxSeconds));
            if (values.Count > 0)
                span = Math.Max(span, Math.Max(Math.Abs(values[0]), Math.Abs(values[values.Count - 1])));
            var labels = new List<string>(values.Count);
            // The whole axis in exponent form once its largest magnitude reaches 2^53 s: chosen per tick, ticks either side
            // of it mixed the forms (Time(9.007e15, 9.0074e15) read "2501904000000:00:00 | … | 9.0072e+15s").
            bool exponent = span >= 9007199254740992.0;
            foreach (double v in values) labels.Add(exponent ? ExponentSeconds(v, step) : FormatTime(v, span, decimals));
            // Ticks that read as one: Clean rounded two multiples onto one value (Time(430710.859603058, 430710.85960305826, 8)
            // gave a tick twice), or distinct ones were labelled alike. The linear ticks label to the step's digits.
            for (int i = 1; i < labels.Count; i++)
                if (labels[i] == labels[i - 1])
                {
                    var suffixed = new List<string>(linear.Labels.Count);
                    foreach (string l in linear.Labels) suffixed.Add(l + "s");
                    return new TickSet(linear.Values, suffixed, linear.Step, linear.Min, linear.Max);
                }
            return loose
                // Clamped as Linear's: the 1e-9 slack dropped a bracketing tick (Time(−3.5e-8, 8054.7, 10) gave Min 0).
                ? new TickSet(values, labels, step, Math.Min(values[0], minSeconds), Math.Max(values[values.Count - 1], maxSeconds))
                : new TickSet(values, labels, step, minSeconds, maxSeconds);
        }

        /// <summary>Formats a number of seconds the way <see cref="Time"/> labels it (<c>m:ss</c>, <c>h:mm:ss</c>, or seconds).</summary>
        public static string FormatTime(double seconds, double span, int decimals = 0)
        {
            if (decimals < 0 || decimals > 15) throw new ArgumentOutOfRangeException(nameof(decimals), decimals, "Decimals must be in [0, 15].");
            // NaN printed "NaNs" and ∞ "Infinitys".
            if (double.IsNaN(seconds) || double.IsInfinity(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds), seconds, "Seconds must be finite.");
            // A NaN span chose h:mm:ss without a word (it fails both span tests); an infinite one is a long span.
            if (double.IsNaN(span)) throw new ArgumentOutOfRangeException(nameof(span), span, "Span must not be NaN.");
            // h:mm:ss ran to 300 digits for 1e300 s. From 2^53 s (285 million years) whole seconds are not exact, so the
            // digits after the hours were rounding noise: exponent-form seconds from there.
            if (Math.Abs(seconds) >= 9007199254740992.0) return ExponentForm(seconds) + "s";
            // Rounded before splitting: the fraction rounded on its own carried into the seconds (65.9996 printed
            // "1:051.000"), and a fraction just below zero printed "1:06-.000". Rounded once, exactly, in units of
            // 10^−decimals: scaled by 10^decimals first, 23.6499999999999986 landed on 236.5 and printed "23.7s".
            BigInteger units = Thousandths(seconds, decimals - 3);
            BigInteger wholeUnits = BigInteger.DivRem(units, BigInteger.Pow(10, decimals), out BigInteger fracUnits);
            string fraction = decimals == 0 ? "" : "." + fracUnits.ToString(CultureInfo.InvariantCulture).PadLeft(decimals, '0');
            string sign = seconds < 0 && units > 0 ? "-" : "";
            if (span < 60)
                return sign + wholeUnits.ToString(CultureInfo.InvariantCulture) + fraction + "s";
            // In doubles: a long wrapped past 9.2e18 s. The divisions are exact (multiples of 60 below 2^53).
            double whole = (double)wholeUnits;
            double s = whole % 60, minutes = (whole - s) / 60, m = minutes % 60, h = (minutes - m) / 60;
            string secs = s.ToString("00", CultureInfo.InvariantCulture) + fraction;
            return span < 3600
                ? sign + minutes.ToString("0", CultureInfo.InvariantCulture) + ":" + secs
                : sign + h.ToString("0", CultureInfo.InvariantCulture) + ":" + m.ToString("00", CultureInfo.InvariantCulture) + ":" + secs;
        }

        // From 2^53 s FormatTime keeps four significant digits, so distinct ticks read "5.028e+306s" twice: here the
        // digits follow the step, one more than it needs, in FormatTime's form.
        private static string ExponentSeconds(double v, double step)
        {
            // A zero tick on an axis past 2^53 s (its other ticks are whole numbers: the step is at least a second there).
            if (v == 0) return "0s";
            int digits = (int)Math.Floor(Math.Log10(Math.Abs(v))) - (int)Math.Floor(Math.Log10(step)) + 2;
            digits = Math.Max(4, Math.Min(17, digits));
            // From v's exact digits (a whole number from 2^53), rounded once, halves away from zero: .NET Framework's
            // ToString("E16") gave 15 significant digits padded with zeros, so ticks 10 s apart near 1e17 read alike there.
            string all = new BigInteger(Math.Abs(v)).ToString(CultureInfo.InvariantCulture);
            int exponent = all.Length - 1;
            all = all.PadRight(digits + 1, '0');
            BigInteger kept = BigInteger.Parse(all.Substring(0, digits), CultureInfo.InvariantCulture);
            if (all[digits] >= '5') kept += 1;
            string d = kept.ToString(CultureInfo.InvariantCulture);
            if (d.Length > digits) { exponent++; d = d.Substring(0, digits); }
            string mantissa = (d.Substring(0, 1) + "." + d.Substring(1)).TrimEnd('0').TrimEnd('.');
            return (v < 0 ? "-" : "") + mantissa + "e+" + exponent.ToString(CultureInfo.InvariantCulture) + "s";
        }

        private static readonly int[] NiceMultipliers = { 1, 2, 5 };

        private const int MaxTickCount = 10000;

        private static readonly double[] TimeSteps =
        {
            0.001, 0.002, 0.005, 0.01, 0.02, 0.05, 0.1, 0.2, 0.5,
            1, 2, 5, 10, 15, 30,
            60, 120, 300, 600, 900, 1800,
            3600, 7200, 10800, 21600, 43200, 86400,
        };

        // True when the range was opened because it is too narrow to step.
        private static bool Normalize(ref double min, ref double max, int maxTicks)
        {
            if (maxTicks < 2) throw new ArgumentOutOfRangeException(nameof(maxTicks), maxTicks, "Need at least two ticks.");
            // int.MaxValue ticks built 2^31 ticks and labels (or ran out of memory).
            if (maxTicks > MaxTickCount) throw new ArgumentOutOfRangeException(nameof(maxTicks), maxTicks, $"At most {MaxTickCount} ticks.");
            if (double.IsNaN(min) || double.IsNaN(max) || double.IsInfinity(min) || double.IsInfinity(max))
                throw new ArgumentOutOfRangeException(nameof(min), "Range must be finite.");
            if (min > max) (min, max) = (max, min);
            if (min == max)
            {
                // A flat range still needs an axis: open it symmetrically around the value.
                double pad = min == 0 ? 1 : Math.Abs(min) * 0.1;
                // Two ticks: [−1, 1] needs three loose ticks (−1|0|1), past the bound the doc keeps for ranges straddling
                // zero, which [0, 0] does not. [0, 1] keeps the axis on the data.
                if (min == 0 && maxTicks == 2) { max = 1; return false; }
                // Near ±double.MaxValue one side overflowed to ∞, and the tick loop then never ended: pad the other side.
                if (double.IsInfinity(max + pad)) min -= 2 * pad;
                else if (double.IsInfinity(min - pad)) max += 2 * pad;
                else { min -= pad; max += pad; }
            }
            // A span this close to the subnormal range underflowed the step to 0, and the step search never ended
            // ([ε, ε], [−ε, ε]). Both ends are below ~1e-284 here, so the midpoint ± 1e-300 is representable. (From
            // 1e-250 this opened [1e-300, 2e-300], which steps fine.)
            if (max - min < 1e-300)
            {
                double mid = min / 2 + max / 2;
                // Kept on the data's side of zero: [1.9e-322, 2.47e-322] opened across it, and needed three loose ticks
                // (−s, 0, s) at maxTicks 2, past the bound the doc keeps for ranges that straddle zero.
                if (min >= 0 && mid < 1e-300) { min = 0; max = 2e-300; }
                else if (max <= 0 && mid > -1e-300) { min = -2e-300; max = 0; }
                else { min = mid - 1e-300; max = mid + 1e-300; }
                return true;
            }
            return false;
        }

        // In doubles: the long casts wrapped once |value / step| passed 9.2e18 (epoch nanoseconds read as seconds),
        // so a hopeless step "fitted". Past 2^52 steps the multiples are not even distinct, so count it as too many.
        // Loose: the ticks that bracket the range; tight: those inside it.
        private static long CountTicks(double min, double max, double step, bool loose, Func<long, double> value)
            => TickRange(min, max, step, loose, value, out long first, out long last) ? Math.Max(0, last - first + 1) : long.MaxValue;

        // The multiples k of the ticks value(k), found from the quotient and settled on the values themselves (value is
        // increasing in k). Loose: the ticks bracketing the range, a tick within a billionth of a step inside an end
        // standing for it (an end computed as 0.1 + 0.2 still ends on 0.3); tight: the ticks exactly inside it, as the doc
        // says (a slack kept 0 for [−9.53, −1.6e-11]). False when the multiples are too large to step.
        private static bool TickRange(double min, double max, double step, bool loose, Func<long, double> value, out long first, out long last)
        {
            first = 0; last = -1;
            double a = Math.Floor(min / step), b = Math.Ceiling(max / step);
            if (!(Math.Abs(a) < 4.5e15) || !(Math.Abs(b) < 4.5e15)) return false;
            first = (long)a; last = (long)b;
            int walk = 0;
            if (loose)
            {
                // Inside an end by more than the slack, measured on the difference, which is exact near the end: min + slack
                // rounded up past the slack, so Linear(1e15 − 0.25, 1e15 + 0.25, 2) (slack 0.2) gave the one tick 1e15.
                double slack = step * 1e-9;
                bool AboveMin(double v) => v > min && v - min > slack;
                bool BelowMax(double v) => v < max && max - v > slack;
                for (int pass = 0; pass < 2; pass++)
                {
                    // The last k whose tick is not above min (past the slack), and the first not below max.
                    while (AboveMin(value(first))) { first--; if (++walk > 64) return false; }
                    while (!AboveMin(value(first + 1))) { first++; if (++walk > 64) return false; }
                    while (BelowMax(value(last))) { last++; if (++walk > 64) return false; }
                    while (!BelowMax(value(last - 1))) { last--; if (++walk > 64) return false; }
                    // Both ends standing for one tick leave a range with nothing bracketing it (Linear(1e15 − 0.25,
                    // 1e15 + 0.25, 2) was the lone tick 1e15 at step 5e8): a range that is not flat takes the ticks
                    // outside it.
                    if (last > first || !(min < max)) break;
                    slack = 0;
                }
                if (last < first) last = first;
            }
            else
            {
                // The first k with value(k) >= min, and the last with value(k) <= max.
                while (value(first) < min) { first++; if (++walk > 64) return false; }
                while (value(first - 1) >= min) { first--; if (++walk > 64) return false; }
                while (value(last) > max) { last--; if (++walk > 64) return false; }
                while (value(last + 1) <= max) { last++; if (++walk > 64) return false; }
            }
            return true;
        }

        private static int DecimalsFor(double step)
        {
            int d = (int)Math.Ceiling(-Math.Log10(step) - 1e-9);
            return Math.Max(0, Math.Min(15, d));
        }

        // digits × 10^exponent, correctly rounded (parsed from its decimal; .NET Framework throws on overflow).
        private static double Decimal(long digits, int exponent)
        {
            try
            {
                return double.Parse(digits.ToString(CultureInfo.InvariantCulture) + "E" + exponent.ToString(CultureInfo.InvariantCulture),
                    NumberStyles.Float, CultureInfo.InvariantCulture);
            }
            catch (OverflowException)
            {
                return digits < 0 ? double.NegativeInfinity : double.PositiveInfinity;
            }
        }

        private static double Clean(double value, int decimals)
        {
            double v = RoundAt(value, decimals, MidpointRounding.ToEven);
            return v == 0 ? 0 : v; // no negative zero
        }

        // Math.Round(v, d) scales by 10^d, which is inexact once |v|·10^d passes 2^52: ticks at 1e15 + 0.5 came out
        // 1e15 + 0.375 and 1e12 + 0.0005 rounded to 1e12. Past that only the fraction (exact: v − trunc(v)) is rounded.
        // As "0.###e+0" writes x, rounded once, exactly ("1.235e+20"): the format rounds to 15 significant digits first, so
        // 1.2344999999999999e20 read "1.235e+20". A copy of TimingDiagram's, as each file stands alone.
        private static string ExponentForm(double x)
        {
            double a = Math.Abs(x);
            int p = (int)Math.Floor(Math.Log10(a));                              // a first guess: off for subnormals
            BigInteger t = Thousandths(a, -p);
            while (t >= 10000) { p++; t = Thousandths(a, -p); }
            while (t < 1000) { p--; t = Thousandths(a, -p); }
            int frac = (int)(t % 1000);
            string mantissa = (t / 1000).ToString(CultureInfo.InvariantCulture)
                + (frac == 0 ? "" : "." + frac.ToString("000", CultureInfo.InvariantCulture).TrimEnd('0'));
            return (x < 0 ? "-" : "") + mantissa + "e" + (p < 0 ? "-" : "+") + Math.Abs(p).ToString(CultureInfo.InvariantCulture);
        }

        // |x| × 10^k to three decimals, halves away from zero, exactly: in thousandths.
        private static BigInteger Thousandths(double x, int k)
        {
            long bits = BitConverter.DoubleToInt64Bits(Math.Abs(x));
            int e = (int)((bits >> 52) & 0x7FF);
            long m = bits & 0xFFFFFFFFFFFFFL;
            if (e == 0) e = 1; else m |= 1L << 52;
            e -= 1075;                                                           // |x| = m × 2^e
            BigInteger num = m, den = BigInteger.One;
            if (e > 0) num <<= e; else den <<= -e;
            if (k + 3 > 0) num *= BigInteger.Pow(10, k + 3); else den *= BigInteger.Pow(10, -(k + 3));
            BigInteger q = BigInteger.DivRem(num, den, out BigInteger r);
            return (r << 1) >= den ? q + 1 : q;
        }

        private static double RoundAt(double v, int decimals, MidpointRounding mode)
        {
            double a = Math.Abs(v);
            if (a >= 4503599627370496.0) return v; // 2^52: no fraction left
            if (a * Math.Pow(10, decimals) < 4503599627370496.0) return Math.Round(v, decimals, mode);
            double whole = Math.Truncate(v);
            return whole + Math.Round(v - whole, decimals, mode);
        }

        // The tick is multiple × 10^exponent, exactly.
        private static string FormatLinear(double value, double step, int decimals, double axisMag, long multiple, int exponent)
        {
            double mag = Math.Max(axisMag, step);
            if (mag >= 1e7 || step < 1e-5)
            {
                // From the tick's exact decimal: a custom format prints at most 15 significant digits, so the ticks of
                // [1, 1 + 4e-15] read 1E+0 five times (and the 12345670..12345680 ticks once all read "1.235E+7").
                if (multiple == 0) return "0";
                string digits = (multiple < 0 ? -multiple : multiple).ToString(CultureInfo.InvariantCulture);
                int scientific = exponent + digits.Length - 1;
                digits = digits.TrimEnd('0');
                string mantissa = digits.Length == 1 ? digits : digits.Substring(0, 1) + "." + digits.Substring(1);
                return (multiple < 0 ? "-" : "") + mantissa + "E" + (scientific < 0 ? "-" : "+")
                    + Math.Abs(scientific).ToString(CultureInfo.InvariantCulture);
            }
            return value.ToString(decimals == 0 ? "0" : "0." + new string('0', decimals), CultureInfo.InvariantCulture);
        }

        // The ticks inside [min, max] (an axis opened around a range too narrow to step), and the range itself; its ends
        // are the ticks when no step fits inside. The opened range was returned as the tight range, and Log10(1e-300,
        // 2e-300, loose: false) had ticks at ±1e-250 and none on the data.
        // The fewest significant digits that read back: "R" printed double.Epsilon as "5E-324" on .NET Core and
        // "4.94065645841247E-324" on .NET Framework.
        private static string Shortest(double v)
        {
            for (int p = 1; p < 17; p++)
            {
                string s = v.ToString("G" + p.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
                if (double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture) == v) return s;
            }
            return v.ToString("G17", CultureInfo.InvariantCulture);
        }

        private static TickSet Within(List<double> values, List<string> labels, double step, double min, double max)
        {
            var v = new List<double>();
            var l = new List<string>();
            for (int i = 0; i < values.Count; i++)
                if (values[i] >= min && values[i] <= max) { v.Add(values[i]); l.Add(labels[i]); }
            if (v.Count < 2)
            {
                v.Clear(); l.Clear();
                v.Add(min); l.Add(Shortest(min));
                if (max != min) { v.Add(max); l.Add(Shortest(max)); }
            }
            return new TickSet(v, l, step, min, max);
        }
    }
}
