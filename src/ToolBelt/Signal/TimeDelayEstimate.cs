// ToolBelt drop-in — self-contained; depends on ToolBelt.Signal.Fft.
using System;
using System.Collections.Generic;
using System.Numerics;

namespace ToolBelt.Signal
{
    /// <summary>
    /// Estimates the lag (in samples) that best aligns two signals — the core of arrival-time and
    /// echo-delay measurement. Plain cross-correlation for clean signals; GCC-PHAT when a sharp,
    /// noise-robust peak matters more than amplitude fidelity.
    /// </summary>
    public static class TimeDelayEstimate
    {
        /// <summary>
        /// The integer lag k (in samples) maximizing the cross-correlation of <paramref name="reference"/>
        /// and <paramref name="delayed"/>. A positive result means <paramref name="delayed"/> lags
        /// <paramref name="reference"/> by k samples.
        /// </summary>
        public static int CrossCorrelationLag(double[] reference, double[] delayed)
        {
            var (lag, _) = CrossCorrelationPeak(reference, delayed);
            return lag;
        }

        /// <summary>The lag and the correlation value at that lag. Lags tied at the peak go to the one nearest zero, and a tie between −k and +k to −k. The value is the exact correlation at the lag, rounded once. Lags within the FFT's rounding of the peak are summed again directly; when very many are (a long signal nearly constant, but not exactly on a coarse binary grid as small integers are), that takes up to about 20 times as long as for noise, and past a budget of about 64·m·log₂ m terms (m the FFT length) only half of it goes to the lags highest in the FFT and half to those nearest zero, so a tie or a near-tie beyond both can be missed.</summary>
        public static (int Lag, double Value) CrossCorrelationPeak(double[] reference, double[] delayed)
        {
            if (reference is null) throw new ArgumentNullException(nameof(reference));
            if (delayed is null) throw new ArgumentNullException(nameof(delayed));
            if (reference.Length == 0) throw new ArgumentException("Both signals must be non-empty.", nameof(reference));
            if (delayed.Length == 0) throw new ArgumentException("Both signals must be non-empty.", nameof(delayed));
            CheckFinite(reference, nameof(reference));
            CheckFinite(delayed, nameof(delayed));

            // Linear cross-correlation via circular convolution with padding.
            int m = PaddedLength((long)reference.Length + delayed.Length - 1, nameof(delayed));

            // Each input is scaled to a peak of 1 first: the products overflowed (NaN, so lag 0 with value −∞) from about
            // 1e154 and underflowed (every lag 0, so lag 0) below about 1e-165. The value is scaled back at the end.
            double sa = MaxAbs(reference), sb = MaxAbs(delayed);
            var fa = Fft.Forward(Pad(reference, m, sa, true));
            var fb = Fft.Forward(Pad(delayed, m, sb, true));
            var prod = new Complex[m];
            // conj(A)·B places lag k = sum_l delayed[l+k]·reference[l], so a right-shifted (later)
            // delayed copy peaks at a positive lag — the intuitive sign.
            for (int i = 0; i < m; i++) prod[i] = Complex.Conjugate(fa[i]) * fb[i];
            var corr = Fft.Inverse(prod);

            var (lag, value) = FindPeak(corr, reference.Length - 1, delayed.Length - 1);
            bool raw;
            (lag, value, raw) = Refine(corr, reference, delayed, sa, sb, lag, value);
            if (raw) return (lag, value);
            // value·sa·sb exactly (the scales are powers of two): value·sa overflowed for a 1e308 reference against a 1e-300 copy
            // (∞ for 1e9). A subnormal result rounded the scaled sum and then again on the subnormal grid (([2ε], [1.5]) gave 4ε,
            // where ([1.5], [2ε]) gave the exact 3ε), so it is the exact correlation at the lag, rounded once.
            if (value == 0 || double.IsNaN(value) || double.IsInfinity(value)) return (lag, value * sa * sb);
            var p = Decompose(new[] { value, sa, sb });
            double result = ToDouble(new BigInteger(p[0].Mantissa) * p[1].Mantissa * p[2].Mantissa, p[0].Exponent + p[1].Exponent + p[2].Exponent);
            if (Math.Abs(result) < 2.2250738585072014e-308) result = ExactRounded(reference, delayed, lag);
            return (lag, result);
        }

        /// <summary>
        /// GCC-PHAT lag: cross-correlation with the magnitude whitened away, leaving only phase. Far
        /// sharper and more robust than plain correlation for reverberant or coloured signals. Requires
        /// the two signals to be the same length. Frequencies whose cross-power is below <paramref name="epsilon"/> times the
        /// strongest one are left out rather than whitened (their phase is noise), so the result does not depend on scale.
        /// </summary>
        public static int GccPhat(double[] a, double[] b, double epsilon = 1e-12)
        {
            if (a is null) throw new ArgumentNullException(nameof(a));
            if (b is null) throw new ArgumentNullException(nameof(b));
            if (a.Length != b.Length) throw new ArgumentException("GCC-PHAT requires equal-length signals.", nameof(b));
            if (a.Length == 0) throw new ArgumentException("Signals must be non-empty.", nameof(a));
            if (!(epsilon >= 0 && epsilon < 1)) throw new ArgumentOutOfRangeException(nameof(epsilon), epsilon, "Epsilon is a relative threshold in [0, 1).");
            CheckFinite(a, nameof(a));
            CheckFinite(b, nameof(b));

            int len = a.Length;
            int m = PaddedLength(2L * len, nameof(a));

            var fa = Fft.Forward(Pad(a, m, MaxAbs(a), false));                 // scaled, as above: PHAT itself is scale-free
            var fb = Fft.Forward(Pad(b, m, MaxAbs(b), false));
            var cross = new Complex[m];
            double peak = 0;
            for (int i = 0; i < m; i++)
            {
                cross[i] = Complex.Conjugate(fa[i]) * fb[i]; // positive lag => b is a later copy of a
                peak = Math.Max(peak, cross[i].Magnitude);
            }
            double threshold = epsilon * peak;
            for (int i = 0; i < m; i++)
            {
                double mag = cross[i].Magnitude;
                cross[i] = mag == 0 || mag < threshold ? Complex.Zero : cross[i] / mag;
            }
            var corr = Fft.Inverse(cross);

            // Peak search over lags [-(len-1), len-1], stored circularly.
            return FindPeak(corr, len - 1, len - 1).Lag;
        }

        private static void CheckFinite(double[] x, string name)
        {
            for (int i = 0; i < x.Length; i++)
                if (double.IsNaN(x[i]) || double.IsInfinity(x[i])) throw new ArgumentException($"{name}[{i}] is {x[i]}; samples must be finite.", name);
        }

        // The power of two at or above `length`, which must stay a usable array size.
        private static int PaddedLength(long length, string paramName)
        {
            if (length > 1 << 30) throw new ArgumentException("The signals are too long to correlate (the padded transform would exceed 2^30 points).", paramName);
            int m = 1;
            while (m < length) m <<= 1;
            return m;
        }

        // A power of two at or above the peak, so dividing by it is exact: dividing by the peak itself rounded, and an exact
        // tie between two lags went to the far one once a peak was past 1e140 or under 1e-140 (2^497, 2^-608).
        private static double MaxAbs(double[] x)
        {
            double max = 0;
            foreach (double v in x) max = Math.Max(max, Math.Abs(v));
            if (max == 0) return 1;
            double p = 1;
            while (p < max && p < 8.98846567431158E307) p *= 2;              // 2^1023 at most
            while (p / 2 >= max) p /= 2;
            return p;
        }

        // With flush, samples under 2^-600 of the scale are padded as 0: the FFT only picks the lags to sum again, within a
        // tolerance of at least 1e-12 (the norms are at least 1/4), and they move any lag's value by under n·2^-600. Kept, a
        // decaying tail was subnormal through most of the FFT's passes, 4.3 times as long as with the tail cut to 0 (R374-1,
        // round 390). PHAT keeps them: it divides each bin by its magnitude, so a bin of only tiny terms is not negligible.
        private static double[] Pad(double[] x, int length, double scale, bool flush)
        {
            var padded = new double[length];
            double tiny = flush ? scale * 2.409919865102884E-181 : 0;      // 2^-600
            for (int i = 0; i < x.Length; i++) padded[i] = Math.Abs(x[i]) < tiny ? 0 : x[i] / scale;
            return padded;
        }

        // The correlation array holds lag L at index L for L>=0 and lag L at index m+L for L<0.
        // Valid lags span [-maxNegative, maxPositive] = [-(reference-1), delayed-1]. Ties (all-zero input, say) go to the
        // lag nearest zero.
        // The FFT's rounding broke exact ties against the documented "nearest zero" rule ([−1] against
        // [−1, −1, 1, 2, 1, 2, −1] gave lag 1 at 1.0000000000000002 though lags 0 and 1 are both 1). Lags within the FFT's
        // error of the peak are summed directly and compared again. Past 64 such lags the FFT's pick stood, so a template
        // against a periodic train (or [1] against 200 ones) gave a lag among the ties by rounding noise ((7, 1.0000000000000002)
        // for (0, 1)): every near-tie is summed while the sums' total length stays within a budget. Past it the near-tie
        // nearest zero was taken, and the FFT's error bound, from the whole signals' norms, is wide: ones(1000) against
        // ones(100000) whose last 1000 samples are 1 + 2^-40 gave (0, 1000) for (99000, 1000.0000000009095), and a loud
        // stretch anywhere widened it further (round 367). Past the budget half of it goes to the near-ties highest in the
        // FFT and half to those nearest zero, so the peak is missed only when more lags than half the budget holds sit
        // within the FFT's actual rounding of it, and a tie only when it lies beyond both halves.
        // Where no product or sum can overflow or underflow the sums are of the samples themselves (raw: the value needs no
        // scaling back; dividing by the peaks first rounded the 14 of an integer correlation to 13.999999999999998).
        private static (int Lag, double Value, bool Raw) Refine(Complex[] corr, double[] reference, double[] delayed, double sa, double sb, int lag, double value)
        {
            // corr is of the scaled samples, so the tolerance is too.
            double norms = Math.Sqrt(SumSquares(reference, sa)) * Math.Sqrt(SumSquares(delayed, sb));
            double tolerance = 1e-12 * norms * Math.Max(1, Math.Log(corr.Length, 2));
            int m = corr.Length;
            var candidates = new List<int>();
            // The budget is in terms summed. 16·m·log m made ones(2000) against ones(4000) with one sample at 1 + 2^-30 take
            // the near-tie nearest zero, (0, 2000) for (1001, 2000.0000000009313) (round 367).
            long work = 0, budget = Math.Max(64L * Math.Min(reference.Length, delayed.Length), 64L * m * (long)Math.Max(1, Math.Log(m, 2)));
            for (int k = -(reference.Length - 1); k <= delayed.Length - 1; k++)
            {
                if (corr[k >= 0 ? k : m + k].Real < value - tolerance) continue;
                candidates.Add(k);
                work += Length(reference, delayed, k);
            }
            if (work > budget) candidates = Highest(corr, candidates, reference, delayed, budget);
            bool any = candidates.Count > 0;
            const double Low = 1e-140, High = 1e140;
            double peakA = sa, peakB = sb;
            bool raw = sa > Low && sa < High && sb > Low && sb < High;
            if (raw) sa = sb = 1;
            if (!any) return (lag, value, false);
            // The scaled sums lost the products far below the scales' product: [1e200, 1e-200] against [-1e200, 1e-200] peaks
            // at lag 1 with 1e200·1e-200 = 1, which scaled by 1/(sa·sb) was 1e-400, and 0 came back. A sum whose rounding bound
            // is not small beside it is redone exactly. The value is the exact correlation rounded once: a plain sum within
            // 1e-12 of it stood, an ulp or two off one time in twenty, so the lag's sum is redone compensated and kept when
            // that is certain.
            (int, double, bool) Finish(int k, (double Sum, double Bound) s)
            {
                if (s.Bound <= Math.Abs(s.Sum) * 1e-12 && TryRounded(reference, delayed, sa, sb, k, raw, out double rounded)) return (k, rounded, raw);
                return (k, ExactRounded(reference, delayed, k), true);
            }
            int bestLag = 0;
            double best = double.NegativeInfinity, bestBound = 0;
            bool grid = OnGrid(reference, delayed, sa, sb);
            // Off the grid the direct sums leave out samples under 2^-600 of their signal's peak, each product then under
            // 2^-600 of the peaks' product, and widen their bounds by as much a term: subnormal products made a decaying
            // tail's direct sum 27 times as long as with the tail cut to 0 (R374-1, round 390). The exact sums keep them.
            double[] ra = reference, da = delayed;
            double slack = 0;
            if (!grid)
            {
                ra = Flushed(reference, peakA * 2.409919865102884E-181);   // 2^-600
                da = Flushed(delayed, peakB * 2.409919865102884E-181);
                if (ra != reference || da != delayed) slack = Math.Max(peakA * 2.409919865102884E-181 / sa * (peakB / sb), double.Epsilon);
            }
            var sums = new (double Sum, double Bound)[candidates.Count];
            for (int i = 0; i < candidates.Count; i++)
            {
                int k = candidates[i];
                sums[i] = Direct(ra, da, sa, sb, k);
                sums[i].Bound += 2 * slack * Length(reference, delayed, k);
                if (grid) sums[i].Bound = 0;
                if (sums[i].Sum > best || (sums[i].Sum == best && Math.Abs(k) < Math.Abs(bestLag))) { best = sums[i].Sum; bestBound = sums[i].Bound; bestLag = k; }
            }
            // The direct sums round as well, so they broke exact ties too ([-2, 0, -1, -2, 2, 2] against
            // [-2e100, -2e100, -1e100, 2e100] gave lag -2, though lags -1 and -2 are equal): the sums within their rounding
            // bounds of the best are summed again with error-free products and sums, whose bound is about 2^-106 of the
            // terms (0 where every term and partial sum is exact, as for integers), and those still within it of the best
            // are compared exactly while their length stays within the budget. Compared in BigInteger with only the
            // direct sums before them, a budget of 64·n terms left ties among 100 values repeated 100 times to the direct
            // sums' rounding (lag 5, not 0) (round 367).
            var close = Close(candidates, sums, best, bestBound);
            if (close.Count < 2) return Finish(bestLag, (best, bestBound));
            var fine = new (double Hi, double Lo, double Bound)[close.Count];
            int top = -1;
            for (int c = 0; c < close.Count; c++)
            {
                int k = candidates[close[c]];
                double hi, lo, bound;
                if (grid) (hi, lo, bound) = (sums[close[c]].Sum, 0, 0);
                else if (!TryCompensated(reference, delayed, sa, sb, k, out hi, out lo, out bound))
                {
                    var d = sums[close[c]];
                    (hi, lo, bound) = (d.Sum, 0, d.Bound);
                }
                // Normalised so that Hi then Lo orders the pairs: TryCompensated's Lo may be many ulps of Hi, and 0.1 with
                // ulp noise compared by Hi first picked lag 18504 over lag 30646, 429 sample ulps larger (round 371).
                double whole = hi + lo;
                if (!double.IsInfinity(whole)) { double back = whole - hi; (hi, lo) = (whole, (hi - (whole - back)) + (lo - back)); }
                fine[c] = (hi, lo, bound);
                if (top < 0 || Greater(fine[c], fine[top]) || (Same(fine[c], fine[top]) && Math.Abs(k) < Math.Abs(candidates[close[top]]))) top = c;
            }
            var tied = new List<int>();
            bool settled = true;
            long exactWork = 0;
            for (int c = 0; c < close.Count; c++)
            {
                var f = fine[c];
                var t = fine[top];
                // Kept when it may be as large: the margin covers the comparison's own rounding.
                double gapHi = f.Hi - t.Hi;
                double margin = 2 * (f.Bound + t.Bound) + 4.5e-16 * (Math.Abs(gapHi) + Math.Abs(f.Lo) + Math.Abs(t.Lo)) + 4 * double.Epsilon;
                if (gapHi + (f.Lo - t.Lo) < -margin) continue;
                tied.Add(close[c]);
                if (f.Bound != 0) settled = false;
                int k = candidates[close[c]];
                exactWork += Length(reference, delayed, k);
            }
            // Every one exact: the top is the peak, ties gone to the lag nearest zero.
            if (settled || tied.Count < 2) return Finish(candidates[close[top]], (fine[top].Hi + fine[top].Lo, fine[top].Bound));
            // Exact terms cost several flops each, so their budget is about one FFT's worth of terms: in BigInteger, ones(640)
            // against ones(524288) compared 3.3e8 exact terms and took 30 s.
            long exactBudget = Math.Max(64L * Math.Min(reference.Length, delayed.Length), 16L * m * (long)Math.Max(1, Math.Log(m, 2)));
            if (exactWork > exactBudget) return Finish(candidates[close[top]], (fine[top].Hi + fine[top].Lo, fine[top].Bound));
            var digits = new long[AccumulatorDigits];
            var bestDigits = new long[AccumulatorDigits];
            int pick = -1;
            bool pickNegative = false;
            foreach (int i in tied)
            {
                bool negative = ExactDigits(reference, delayed, candidates[i], digits);
                int order = pick < 0 ? 1 : Compare(digits, negative, bestDigits, pickNegative);
                if (order > 0 || (order == 0 && Math.Abs(candidates[i]) < Math.Abs(candidates[pick])))
                {
                    pick = i;
                    pickNegative = negative;
                    Array.Copy(digits, bestDigits, digits.Length);
                }
                Array.Clear(digits, 0, digits.Length);
            }
            double exact = Round(bestDigits);
            return (candidates[pick], pickNegative ? -exact : exact, true);
        }

        // The number of terms in the sum at lag k.
        private static long Length(double[] reference, double[] delayed, int k)
            => Math.Min(reference.Length, delayed.Length - k) - Math.Max(0, -k);

        // The candidates whose sums' total length fits the budget, in order of lag: half of it the highest in the FFT, the
        // rest those nearest zero. Taken highest first only, exact ties at more lags than the budget holds went by the
        // FFT's rounding (ones(50000) against ones(100000) gave lag 3); taken nearest zero first only, a bump a little
        // above the rest far from zero was lost (round 367).
        private static List<int> Highest(Complex[] corr, List<int> candidates, double[] reference, double[] delayed, long budget)
        {
            int m = corr.Length;
            var order = candidates.ToArray();
            var keys = new double[order.Length];
            for (int i = 0; i < order.Length; i++) keys[i] = -corr[order[i] >= 0 ? order[i] : m + order[i]].Real;
            Array.Sort(keys, order);
            var nearest = Comparer<int>.Create((x, y) => Math.Abs(x) != Math.Abs(y) ? Math.Abs(x).CompareTo(Math.Abs(y)) : x.CompareTo(y));
            // Array.Sort is not stable; equal values are put in order of |k| (−k before +k) here.
            for (int i = 0; i < order.Length;)
            {
                int j = i;
                while (j < order.Length && keys[j] == keys[i]) j++;
                Array.Sort(order, i, j - i, nearest);
                i = j;
            }
            var kept = new List<int>();
            long work = 0;
            int taken = 0;
            for (; taken < order.Length; taken++)
            {
                long n = Length(reference, delayed, order[taken]);
                if (kept.Count > 0 && work + n > budget / 2) break;
                kept.Add(order[taken]);
                work += n;
            }
            var rest = new int[order.Length - taken];
            Array.Copy(order, taken, rest, 0, rest.Length);
            Array.Sort(rest, nearest);
            foreach (int k in rest)
            {
                long n = Length(reference, delayed, k);
                if (work + n > budget) break;
                kept.Add(k);
                work += n;
            }
            kept.Sort();
            return kept;
        }

        // The candidates whose direct sums are within the two rounding bounds of the best.
        private static List<int> Close(List<int> candidates, (double Sum, double Bound)[] sums, double best, double bestBound)
        {
            var close = new List<int>();
            for (int i = 0; i < candidates.Count; i++)
                if (sums[i].Sum >= best - (bestBound + sums[i].Bound)) close.Add(i);
            return close;
        }

        private static bool Greater((double Hi, double Lo, double Bound) x, (double Hi, double Lo, double Bound) y)
            => x.Hi > y.Hi || (x.Hi == y.Hi && x.Lo > y.Lo);

        private static bool Same((double Hi, double Lo, double Bound) x, (double Hi, double Lo, double Bound) y)
            => x.Hi == y.Hi && x.Lo == y.Lo;

        // sum_l delayed[l + k]·reference[l] on the scaled samples, and a bound on its rounding error (each scaled sample
        // within an ulp or, below the normal range, the smallest subnormal; each product and partial sum within an ulp).
        // The bound holds for any order of addition, so four sums run side by side; a scale whose reciprocal is exact is
        // multiplied by, which rounds as dividing does (a tie at every lag, as for constant signals, summed every lag and
        // took 40 times as long as noise; round 367).
        private static (double Sum, double Bound) Direct(double[] reference, double[] delayed, double sa, double sb, int k)
        {
            double s0 = 0, s1 = 0, s2 = 0, s3 = 0, abs = 0;
            int from = Math.Max(0, -k), to = Math.Min(reference.Length, delayed.Length - k);
            int l = from;
            if (Exact(sa, out double ia) && Exact(sb, out double ib))
            {
                for (; l + 3 < to; l += 4)
                {
                    double p0 = reference[l] * ia * (delayed[l + k] * ib), p1 = reference[l + 1] * ia * (delayed[l + 1 + k] * ib);
                    double p2 = reference[l + 2] * ia * (delayed[l + 2 + k] * ib), p3 = reference[l + 3] * ia * (delayed[l + 3 + k] * ib);
                    s0 += p0; s1 += p1; s2 += p2; s3 += p3;
                    abs += (Math.Abs(p0) + Math.Abs(p1)) + (Math.Abs(p2) + Math.Abs(p3));
                }
            }
            for (; l < to; l++)
            {
                double p = reference[l] / sa * (delayed[l + k] / sb);
                s0 += p;
                abs += Math.Abs(p);
            }
            double n = to - from;
            return ((s0 + s1) + (s2 + s3), 2.3e-16 * (n + 4) * abs + 4 * (n + 1) * double.Epsilon);
        }

        // x with its samples under tiny in magnitude set to 0, or x itself when it has none.
        private static double[] Flushed(double[] x, double tiny)
        {
            double[]? flushed = null;
            for (int i = 0; i < x.Length; i++)
            {
                if (x[i] == 0 || !(Math.Abs(x[i]) < tiny)) continue;
                flushed ??= (double[])x.Clone();
                flushed[i] = 0;
            }
            return flushed ?? x;
        }

        // 1/scale, when it is exact (scale a power of two from 2^-1023 up): x·(1/scale) is then x/scale, rounded alike.
        private static bool Exact(double scale, out double inverse)
        {
            inverse = 1 / scale;
            return !double.IsInfinity(inverse) && inverse * scale == 1 && (BitConverter.DoubleToInt64Bits(scale) & 0xFFFFFFFFFFFFFL) == 0;
        }

        // sum_l delayed[l + k]·reference[l] on the scaled samples, rounded once, when that is certain in doubles. Fails
        // where TryCompensated does, and for a scaled sum below 2^-1000 unless raw (its grid is not the result's).
        private static bool TryRounded(double[] reference, double[] delayed, double sa, double sb, int k, bool raw, out double result)
        {
            result = 0;
            if (!TryCompensated(reference, delayed, sa, sb, k, out double s, out double c, out double bound)) return false;
            double w = s + c, u = w - s, d = (s - (w - u)) + (c - u);       // s + c = w + d exactly
            if (w == 0 || double.IsInfinity(w) || !(raw || Math.Abs(w) >= 9.3326361850321888E-302)) return false;   // 2^-1000
            long bits = BitConverter.DoubleToInt64Bits(w);
            double gap = Math.Min(Math.Abs(BitConverter.Int64BitsToDouble(bits + 1) - w), Math.Abs(w - BitConverter.Int64BitsToDouble(bits - 1)));
            if (!(Math.Abs(d) + bound < 0.5 * gap * (1 - 1.0 / (1 << 20)))) return false;
            result = w;
            return true;
        }

        // sum_l delayed[l + k]·reference[l] on the scaled samples as s + c, within bound (each product split exactly into a
        // double and its error, the products added with their errors kept, the errors summed plainly with a bound on their
        // rounding; the bound is 0 when every product and partial sum is exact). Products outside 2^-900 to 2^1000, where
        // the splits are not exact, fail, as does a sample the scaling flushed to 0.
        private static bool TryCompensated(double[] reference, double[] delayed, double sa, double sb, int k, out double s, out double c, out double bound)
        {
            s = c = bound = 0;
            double size = 0;
            int from = Math.Max(0, -k), to = Math.Min(reference.Length, delayed.Length - k);
            bool multiply = Exact(sa, out double ia) & Exact(sb, out double ib);
            for (int l = from; l < to; l++)
            {
                double x = multiply ? reference[l] * ia : reference[l] / sa, y = multiply ? delayed[l + k] * ib : delayed[l + k] / sb;
                if (x == 0 || y == 0)
                {
                    // A sample the scaling flushed to 0 lost its product ([1e200, 1e-200] against [−1e200, 1e-200] tied
                    // lags −1 and 1 at 0 with a bound of 0).
                    if ((x == 0 && reference[l] != 0) || (y == 0 && delayed[l + k] != 0)) return false;
                    continue;
                }
                double p = x * y, ap = Math.Abs(p);
                if (!(ap >= 1.1830521861667747E-271 && ap <= 1.0715086071862673E+301)) return false;   // 2^-900, 2^1000
#if NET
                double pe = Math.FusedMultiplyAdd(x, y, -p);                // x·y = p + pe exactly
#else
                const double Split = 134217729.0;                           // 2^27 + 1
                double t = Split * x, xh = t - (t - x), xl = x - xh;
                t = Split * y;
                double yh = t - (t - y), yl = y - yh;
                if (double.IsInfinity(xh) || double.IsInfinity(yh) || double.IsNaN(xh) || double.IsNaN(yh)) return false;
                double pe = ((xh * yh - p) + xh * yl + xl * yh) + xl * yl;  // x·y = p + pe exactly
#endif
                double sum = s + p, v = sum - s, se = (s - (sum - v)) + (p - v);   // s + p = sum + se exactly
                s = sum;
                c += se + pe;
                size += Math.Abs(se) + Math.Abs(pe);
            }
            if (double.IsInfinity(s) || double.IsNaN(s) || double.IsInfinity(c) || double.IsNaN(c)) return false;
            // c took two roundings a term, each under 2^-53 of the errors' total magnitude
            bound = size * (2.0 * (to - from) + 2) * 1.1102230246251565e-16;
            return true;
        }

        // Whether every product and partial sum of every lag's sum is exact on the scaled samples: each scaled sample is
        // exact and a multiple of 2^lo (lo its lowest set bit's place), so every product is a multiple of 2^(loA + loB),
        // and every partial sum is under n·2^(hiA + hiB + 2), within 53 bits of it. Constant signals and small integers
        // are; their direct sums then need no second pass (a tie at every lag took 30 times as long as noise; round 367).
        private static bool OnGrid(double[] reference, double[] delayed, double sa, double sb)
        {
            if (!Places(reference, sa, out int loA, out int hiA) || !Places(delayed, sb, out int loB, out int hiB)) return false;
            if (hiA == int.MinValue || hiB == int.MinValue) return true;    // all zeros: every sum is 0
            int n = Math.Min(reference.Length, delayed.Length), bits = 0;
            while ((1L << bits) < n) bits++;
            return loA + loB >= -1074 && hiA + hiB + 2 + bits <= 53 + loA + loB && hiA + hiB + 2 + bits <= 1023;
        }

        // The lowest and highest set bits' places over the samples divided by scale; false when a division rounds, or once
        // they span more than 51 places (OnGrid needs both spans' total within 51). For a power-of-two scale (2^shift) they
        // are the samples' own places less shift, read from the bits: dividing and multiplying back took two subnormal
        // operations a sample on a decaying tail, which also went on to its end after the span had failed (R374-1, round 390).
        private static bool Places(double[] x, double scale, out int lo, out int hi)
        {
            lo = int.MaxValue;
            hi = int.MinValue;
            var (scaleMan, scaleExp) = Decompose(scale);
            int shift = 0;
            bool power = scaleMan > 0 && (scaleMan & (scaleMan - 1)) == 0;
            if (power) for (shift = scaleExp; scaleMan > 1; scaleMan >>= 1) shift++;
            foreach (double v in x)
            {
                double w = v;
                if (!power)
                {
                    w = v / scale;
                    if (w * scale != v) return false;
                }
                if (w == 0) continue;
                var (man, exp) = Decompose(w);
                if (power) exp -= shift;
                long u = Math.Abs(man);
                int low = exp;
                while ((u & 1) == 0) { u >>= 1; low++; }
                int high = low;
                while (u > 1) { u >>= 1; high++; }
                if (power && (low < -1074 || high > 1023)) return false;   // v/scale would round or overflow
                lo = Math.Min(lo, low);
                hi = Math.Max(hi, high);
                if (hi - lo > 51) return false;
            }
            return true;
        }

        // sum_l delayed[l + k]·reference[l] of the samples themselves, exactly, into digits (all 0 before): a fixed-point
        // accumulator of 32-bit digits spanning every product's bits (2^-2148 to 2^2048), each product added as three
        // pieces. Returns whether the sum is negative, and leaves its magnitude in digits, each in [0, 2^32).
        private static bool ExactDigits(double[] reference, double[] delayed, int k, long[] digits)
        {
            int from = Math.Max(0, -k), to = Math.Min(reference.Length, delayed.Length - k);
            int lo = AccumulatorDigits, hi = -1, pending = 0;
            for (int l = from; l < to; l++)
            {
                var (ma, xa) = Decompose(reference[l]);
                var (mb, xb) = Decompose(delayed[l + k]);
                if (ma == 0 || mb == 0) continue;
                bool negative = (ma < 0) != (mb < 0);
                long ua = Math.Abs(ma), ub = Math.Abs(mb);
                long ah = ua >> 26, al = ua & 0x3FFFFFF, bh = ub >> 26, bl = ub & 0x3FFFFFF; // each under 2^27
                int bit = xa + xb + 2148;
                lo = Math.Min(lo, bit >> 5);
                hi = Math.Max(hi, ((bit + 52) >> 5) + 2);
                AddAt(digits, ah * bh, bit + 52, negative);
                AddAt(digits, ah * bl + al * bh, bit + 26, negative);
                AddAt(digits, al * bl, bit, negative);
                // A digit takes under 2^34 a product; carried before it could pass 2^63.
                if (++pending == 1 << 24) { Carry(digits, lo, hi); pending = 0; }
            }
            if (hi < 0) return false;
            Carry(digits, lo, hi);                                          // the top digit keeps the sign
            bool negativeSum = digits[hi] < 0;
            if (negativeSum)
            {
                for (int i = lo; i <= hi; i++) digits[i] = -digits[i];
                Carry(digits, lo, hi);
            }
            for (; digits[hi] >> 32 != 0; hi++) { digits[hi + 1] += digits[hi] >> 32; digits[hi] &= 0xFFFFFFFFL; }
            return negativeSum;
        }

        private const int AccumulatorDigits = 136;                          // 4352 bits: products reach 2^4196 above 2^-2148

        // Adds (or takes away) v < 2^55 at the given bit of the accumulator.
        private static void AddAt(long[] digits, long v, int bit, bool negative)
        {
            int i = bit >> 5, shift = bit & 31;
            long low = (v & (0xFFFFFFFFL >> shift)) << shift, rest = v >> (32 - shift);
            long mid = rest & 0xFFFFFFFFL, top = rest >> 32;
            if (negative) { digits[i] -= low; digits[i + 1] -= mid; digits[i + 2] -= top; }
            else { digits[i] += low; digits[i + 1] += mid; digits[i + 2] += top; }
        }

        // Leaves digits lo..hi − 1 in [0, 2^32), digit hi holding the rest and the sign.
        private static void Carry(long[] digits, int lo, int hi)
        {
            for (int i = lo; i < hi; i++)
            {
                long c = digits[i] >> 32;
                digits[i] -= c << 32;
                digits[i + 1] += c;
            }
        }

        // The order of two exact sums, each a sign and a magnitude in digits (a 0 magnitude is never negative).
        private static int Compare(long[] x, bool xNegative, long[] y, bool yNegative)
        {
            if (xNegative != yNegative) return xNegative ? -1 : 1;
            int magnitude = 0;
            for (int i = x.Length - 1; i >= 0 && magnitude == 0; i--) magnitude = x[i].CompareTo(y[i]);
            return xNegative ? -magnitude : magnitude;
        }

        // The magnitude in digits (each in [0, 2^32); the number they make times 2^-2148) rounded once to the nearest
        // double, ties to even, subnormals included.
        private static double Round(long[] digits)
        {
            int hi = digits.Length - 1;
            while (hi >= 0 && digits[hi] == 0) hi--;
            if (hi < 0) return 0;
            int top = 31;
            while ((digits[hi] >> top) == 0) top--;
            int lead = 32 * hi + top;                                       // the leading bit's position
            if (lead - 2148 > 1023) return double.PositiveInfinity;
            int ulp = Math.Max(lead - 52, 1074);                            // 2^-1074 sits at bit 1074
            int at = ulp >> 5, shift = ulp & 31;
            ulong m = ((ulong)Digit(digits, at) | (ulong)Digit(digits, at + 1) << 32) >> shift;
            if (shift > 0) m |= (ulong)Digit(digits, at + 2) << (64 - shift);
            m &= (1UL << 53) - 1;                                           // bits past the leading one are 0 already
            int half = ulp - 1, h = half >> 5;
            bool roundBit = ((digits[h] >> (half & 31)) & 1) != 0;
            bool sticky = (digits[h] & ((1L << (half & 31)) - 1)) != 0;
            for (int i = 0; i < h && !sticky; i++) sticky = digits[i] != 0;
            if (roundBit && (sticky || (m & 1) != 0)) m++;
            int e = ulp - 2148;                                             // −1074 to 971: m·2^e is exact, or ∞ past the range
            long scale = e >= -1022 ? (long)(e + 1023) << 52 : 1L << (e + 1074);
            return m * BitConverter.Int64BitsToDouble(scale);
        }

        private static long Digit(long[] digits, int i) => i < digits.Length ? digits[i] : 0;

        // x as an integer mantissa times a power of two (zero has mantissa 0).
        private static (long Mantissa, int Exponent) Decompose(double x)
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            int exp = (int)((bits >> 52) & 0x7FF);
            long man = bits & 0xFFFFFFFFFFFFFL;
            if (exp == 0) exp = 1; else man |= 1L << 52;
            return (bits < 0 ? -man : man, exp - 1075);
        }

        // Each sample as an integer mantissa times a power of two (zero has mantissa 0).
        private static (long Mantissa, int Exponent)[] Decompose(double[] x)
        {
            var r = new (long, int)[x.Length];
            for (int i = 0; i < x.Length; i++)
            {
                long bits = BitConverter.DoubleToInt64Bits(x[i]);
                int exp = (int)((bits >> 52) & 0x7FF);
                long man = bits & 0xFFFFFFFFFFFFFL;
                if (exp == 0) exp = 1; else man |= 1L << 52;
                r[i] = (bits < 0 ? -man : man, exp - 1075);
            }
            return r;
        }

        // m·2^e rounded once to the nearest double (ties to even), subnormals included.
        private static double ToDouble(BigInteger m, int e)
        {
            if (m.IsZero) return 0;
            bool negative = m.Sign < 0;
            if (negative) m = -m;
            byte[] bytes = m.ToByteArray();
            int bits = (bytes.Length - 1) * 8;
            for (int t = bytes[bytes.Length - 1]; t != 0; t >>= 1) bits++;
            int top = bits + e - 1;                                         // the exponent of the leading bit
            if (top > 1023) return negative ? double.NegativeInfinity : double.PositiveInfinity;
            int ulp = Math.Max(top - 52, -1074), shift = ulp - e;
            BigInteger q;
            if (shift <= 0) q = m << -shift;
            else
            {
                q = m >> shift;
                BigInteger rem = m - (q << shift), half = BigInteger.One << (shift - 1);
                if (rem > half || (rem == half && !q.IsEven)) q++;
            }
            double r = (double)q * Math.Pow(2, ulp);                        // q ≤ 2^53: exact, or ∞ past the range
            return negative ? -r : r;
        }

        // The exact correlation at lag k, rounded once: summed in the fixed-point digits, not in BigInteger, whose shifted
        // product per term made a decaying tail (products under 2^-900, which TryCompensated leaves) 1.9 times as long as
        // the same record with the tail cut to 0 (R374-1, round 390).
        private static double ExactRounded(double[] reference, double[] delayed, int k)
        {
            var digits = new long[AccumulatorDigits];
            bool negative = ExactDigits(reference, delayed, k, digits);
            double exact = Round(digits);
            return negative ? -exact : exact;
        }

        // Samples under 2^-500 of the scale are left out: their squares, under 2^-1000, only set the tolerance, whose sum
        // is at least 1/4, and each was two subnormal operations (34 times as long on a decaying tail; round 390).
        private static double SumSquares(double[] x, double scale)
        {
            double sum = 0, tiny = scale * 3.054936363499605E-151;          // 2^-500
            foreach (double v in x) { if (Math.Abs(v) < tiny) continue; double s = v / scale; sum += s * s; }
            return sum;
        }

        private static (int Lag, double Value) FindPeak(Complex[] corr, int maxNegative, int maxPositive)
        {
            int m = corr.Length;
            int bestLag = 0;
            double best = double.NegativeInfinity;
            for (int lag = -maxNegative; lag <= maxPositive; lag++)
            {
                int idx = lag >= 0 ? lag : m + lag;
                double v = corr[idx].Real;
                if (v > best || (v == best && Math.Abs(lag) < Math.Abs(bestLag))) { best = v; bestLag = lag; }
            }
            return (bestLag, best);
        }
    }
}
