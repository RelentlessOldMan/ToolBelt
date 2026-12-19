// ToolBelt drop-in — fully self-contained (BCL only).
using System;

namespace ToolBelt.Signal
{
    /// <summary>
    /// The Hampel filter: a sliding-window outlier detector that replaces spikes exceeding a robust
    /// threshold (median ± k·MAD) with the local median. Far gentler on real edges than a plain median
    /// filter because it only touches points that genuinely look like outliers.
    /// </summary>
    public static class Hampel
    {
        // Scale factor making the MAD a consistent estimator of the standard deviation for Gaussian data.
        private const double MadToSigma = 1.4826;

        /// <summary>
        /// Returns a copy of <paramref name="samples"/> with outliers replaced. A point is an outlier when
        /// it lies more than <paramref name="nSigmas"/> robust standard deviations from the median of the
        /// window spanning ±<paramref name="halfWindow"/> samples around it. NaN samples (dropouts) are left out of the
        /// window statistics and replaced by the median too; a window with no other values leaves them NaN.
        /// </summary>
        /// <remarks>
        /// The median of an even count is the mean of the middle two rounded to a double, and the deviations and their MAD
        /// are taken from it, so a sample whose verdict hangs on the last bit follows that rounding: [1, 1 + 3·2^-52] at
        /// <paramref name="nSigmas"/> 0.5 replaces only the first (by the exact midpoint both lie 1.5·2^-52 from it).
        /// </remarks>
        public static double[] Filter(double[] samples, int halfWindow, double nSigmas = 3.0)
            => Run(samples, halfWindow, nSigmas, out _);

        /// <summary>The number of samples the filter would replace, without modifying the input.</summary>
        public static int CountOutliers(double[] samples, int halfWindow, double nSigmas = 3.0)
        {
            Run(samples, halfWindow, nSigmas, out int replaced);
            return replaced;
        }

        private const double Tiny = 3.054936363499605e-151;   // 2^-500

        private static double[] Run(double[] samples, int halfWindow, double nSigmas, out int replaced)
        {
            if (samples is null) throw new ArgumentNullException(nameof(samples));
            if (halfWindow < 1) throw new ArgumentOutOfRangeException(nameof(halfWindow), halfWindow, "Half-window must be at least 1.");
            // ∞ made the threshold ∞·0 = NaN in a constant window, so a point the documented rule flags was kept.
            if (!(nSigmas >= 0) || double.IsInfinity(nSigmas)) throw new ArgumentOutOfRangeException(nameof(nSigmas), nSigmas, "nSigmas must be non-negative and finite.");

            int n = samples.Length;
            var result = (double[])samples.Clone();
            replaced = 0;
            // Outputs are made in blocks of at least a window (so ranking a block's span costs O(log w) an output); the MAD is
            // read from the window by binary search.
            long block = Math.Max(2L * halfWindow + 1, 1024);
            var window = new RankWindow(samples, (int)Math.Min(n, block + 2L * halfWindow));
            for (long s = 0; s < n; s += block)
            {
                int first = (int)s, last = (int)Math.Min(n, s + block);        // outputs [first, last)
                window.Load((int)Math.Max(0, s - halfWindow), (int)Math.Min(n, last + (long)halfWindow));
                for (long j = Math.Max(0, s - halfWindow); j <= Math.Min(n - 1, s + halfWindow); j++) window.Add((int)j);
                for (int i = first; i < last; i++)
                {
                    if (i > first)
                    {
                        long leaving = (long)i - halfWindow - 1, entering = (long)i + halfWindow;
                        if (leaving >= 0) window.Remove((int)leaving);
                        if (entering < n) window.Add((int)entering);
                    }
                    int count = window.Count;
                    if (count == 0) continue;

                    // On the subnormal grid the medians and the threshold rounded (2.9652ε to 3ε), so [−2, −2, 0, 3, 0, 0, 2]·ε
                    // missed the outlier it has at scale 1. A window of tiny values is worked on scaled by 2^600 (exact). Decided
                    // per window: decided over the record, one ordinary sample anywhere put every tiny window back at scale 1.
                    // Decided by the window's largest value alone, one ordinary sample among subnormal ones did the same
                    // ([−4, 2^-400/ε, −4, 4, −2]·ε kept an outlier), so a window holding any value near the subnormal range is
                    // scaled up too (its median or MAD can round there, even to 0), by as much as its largest value allows.
                    // Otherwise every nonzero deviation is at least 2^-1021, so a threshold rounded below 2^-1022 cannot matter.
                    // The scale is always 2^600: kept below 2^1000/largest, a window holding values from 2^399 up beside tiny
                    // ones was scaled too little or not at all ([2^1000, −2ε, −2ε, 0, 3ε, 0, 0, 2ε, −2^1000] kept the 3ε). Values
                    // that overflow to ∞ stay above the rest, so with the median and MAD below 2^1021 the ranks, the MAD and the
                    // decision for a sample that stays finite all hold; otherwise the window is worked at scale 1, where the
                    // median, the MAD or the sample (at least 2^424, far past any threshold tiny values could move) is too large
                    // for tiny values to matter.
                    window.Scaled = false;
                    double largest = Largest(window, count);
                    double up = largest > 0 && (largest < Tiny || SmallestNonzero(window, count) < Near) ? Up : 1;
                    window.Scaled = up != 1;

                    double median = Median(window, count);
                    double mad = Mad(window, count, median);
                    if (up != 1 && !(Math.Abs(median) <= Limit && mad <= Limit
                        && (!double.IsInfinity(ScaleUp(samples[i])) || double.IsInfinity(samples[i]))))
                    {
                        window.Scaled = false;
                        up = 1;
                        median = Median(window, count);
                        mad = Mad(window, count, median);
                    }
                    // When the window is essentially constant, sigma collapses to 0 and the threshold with
                    // it — so any point that differs from the median is (correctly) flagged as an outlier.
                    // A NaN whose median is NaN too (a window of −∞ and +∞) is left as it is, and not counted: CountOutliers
                    // reported a replacement that changed nothing.
                    if (double.IsNaN(samples[i]) ? !double.IsNaN(median) : Outlier(up == 1 ? samples[i] : ScaleUp(samples[i]), median, mad, nSigmas))
                    {
                        result[i] = up == 1 ? median : median / up;
                        replaced++;
                    }
                }
            }
            return result;
        }

        // Within 53 bits of the subnormal range: below it the median of two values or a deviation can round on the subnormal
        // grid, losing bits (even to 0) that it keeps at scale 2^600 (elsewhere it rounds only to its own 53 bits).
        private const double Near = 2.004168360008973e-292;   // 2^-969

        // The smallest nonzero |value| in the window (∞ if none): the values nearest 0 sit either side of it.
        private static double SmallestNonzero(RankWindow sorted, int count)
        {
            int lo = 0, hi = count;
            while (lo < hi) { int m = lo + (hi - lo) / 2; if (sorted[m] < 0) lo = m + 1; else hi = m; }
            double smallest = lo > 0 ? -sorted[lo - 1] : double.PositiveInfinity;
            hi = count;
            while (lo < hi) { int m = lo + (hi - lo) / 2; if (sorted[m] <= 0) lo = m + 1; else hi = m; }
            return lo < count ? Math.Min(smallest, sorted[lo]) : smallest;
        }

        private const double Up = 4.149515568880993e180;                   // 2^600

        // x·2^600, exactly as the product rounds (∞ past double.MaxValue). A subnormal times 2^600 was a microcode assist on
        // every read of a tiny window, 2 times as long as the same record 2^80 up (round 378): it is built from its mantissa,
        // an integer times 2^-474.
        private static double ScaleUp(double x)
        {
            if (!(Math.Abs(x) < 2.2250738585072014E-308)) return x * Up;                // 2^-1022
            long bits = BitConverter.DoubleToInt64Bits(x);
            double mantissa = bits & 0xFFFFFFFFFFFFFL;
            return (bits < 0 ? -mantissa : mantissa) * 2.0501330894674953E-143;       // 2^-474
        }
        private const double Limit = 2.247116418577895e307;                // 2^1021

        private static double Median(RankWindow sorted, int count)
        {
            int mid = count / 2;
            return count % 2 != 0 ? sorted[mid] : Midpoint(sorted[mid - 1], sorted[mid]);
        }

        // The largest finite |value| in the window (0 if none). The infinities sit at the ends.
        private static double Largest(RankWindow sorted, int count)
        {
            int lo = 0, hi = count;
            while (lo < hi) { int m = lo + (hi - lo) / 2; if (double.IsNegativeInfinity(sorted[m])) lo = m + 1; else hi = m; }
            int bottom = lo;
            lo = bottom; hi = count;
            while (lo < hi) { int m = lo + (hi - lo) / 2; if (!double.IsPositiveInfinity(sorted[m])) lo = m + 1; else hi = m; }
            int top = lo - 1;
            if (top < bottom) return 0;
            return Math.Max(Math.Abs(sorted[bottom]), Math.Abs(sorted[top]));
        }

        // |x − median| > nσ·1.4826·MAD. Near double.MaxValue the threshold overflowed to ∞ (nothing flagged) or, with nσ = 0,
        // to 0·∞ = NaN; the deviation could overflow too. Then both sides are compared in quarters, which is exact there.
        private static bool Outlier(double x, double median, double mad, double nSigmas)
        {
            double deviation = Math.Abs(x - median);
            if (nSigmas == 0) return deviation > 0;                              // a threshold of 0 even where MAD is ∞
            double threshold = nSigmas * (MadToSigma * mad);
            if (!double.IsInfinity(deviation) && !double.IsInfinity(threshold) && !double.IsNaN(threshold)) return deviation > threshold;
            if (double.IsInfinity(x) || double.IsInfinity(median) || double.IsInfinity(mad)) return deviation > threshold;
            return Math.Abs(x / 4 - median / 4) > nSigmas * (MadToSigma * (mad / 4));
        }

        // MAD = median of |x − median| over the sorted window. The deviations of the values below the median grow leftward
        // from the middle and those above it rightward, so the middle rank of the two runs is found by binary search: merging
        // them outward was O(w) a sample, 292 s for 400000 samples with a half-window of 100000.
        // An infinite median made the deviations of the values equal to it ∞ − ∞ = NaN, so the MAD of [∞, ∞, 5, ∞, ∞] was NaN
        // and the 5, infinitely far from the median, was never flagged. A value equal to the median deviates by 0.
        // Every deviation from an infinite median is 0 (a value equal to it) or ∞, so the MAD is read from how many equal it.
        private static double Mad(RankWindow sorted, int count, double median)
        {
            if (double.IsInfinity(median))
            {
                // The values equal to +∞ are the top ones and those equal to −∞ the bottom ones: the first rank past −∞, or
                // at +∞, is found by binary search.
                int lo = 0, hi = count;
                while (lo < hi)
                {
                    int m = lo + (hi - lo) / 2;
                    if (median > 0 ? sorted[m] < median : sorted[m] == median) lo = m + 1; else hi = m;
                }
                int equal = median > 0 ? count - lo : lo;
                double Deviation(int k) => k < equal ? 0 : double.PositiveInfinity;
                return count % 2 != 0 ? Deviation(count / 2) : Midpoint(Deviation(count / 2 - 1), Deviation(count / 2));
            }
            double current = KthDeviation(sorted, count, median, count / 2);
            if (count % 2 != 0) return current;
            return Midpoint(KthDeviation(sorted, count, median, count / 2 - 1), current);   // 0.5·(a + b) overflowed near double.MaxValue
        }

        // The k-th smallest (from 0) of the deviations: the left run is |sorted[left − i] − median| for i = 0..left and the
        // right run |sorted[right + j] − median|, both ascending. Taking i from the left and k + 1 − i from the right, the
        // smallest i whose next left deviation is not below the last right one taken splits the k + 1 smallest.
        private static double KthDeviation(RankWindow sorted, int count, double median, int k)
        {
            int left = count / 2 - 1, right = count / 2;
            int a = left + 1, b = count - right;
            int lo = Math.Max(0, k + 1 - b), hi = Math.Min(k + 1, a);
            while (lo < hi)
            {
                int i = lo + (hi - lo) / 2, j = k + 1 - i;
                if (Math.Abs(sorted[left - i] - median) < Math.Abs(sorted[right + j - 1] - median)) lo = i + 1; else hi = i;
            }
            int fromLeft = lo, fromRight = k + 1 - lo;
            double last = double.NegativeInfinity;
            if (fromLeft > 0) last = Math.Abs(sorted[left - (fromLeft - 1)] - median);
            if (fromRight > 0) last = Math.Max(last, Math.Abs(sorted[right + fromRight - 1] - median));
            return last;
        }

        // The midpoint of two sorted values: halves first, so the sum can't overflow, except where both are tiny, where the
        // halves rounded on their own ([ε, ε] had the median 0, [3ε ×4] the median 4ε) and the sum is scaled by 2^54 instead.
        // Scaled wherever the scaled values fit, not only where both are tiny: a subnormal beside 2^-1000 lost its half's
        // rounding bit ((2^21 + 1)ε and 2^-1000 gave a midpoint one ulp low). Scaled, the sum rounds once, and when the
        // midpoint is subnormal the sum is exact, so only the scale-back rounds. Scaled by 2^53, not 2^54: each scaled value
        // fit, but two of them near 2^970 overflowed their sum ([6e291 ×3] had the median ∞), and below 2^1023 two sum
        // to at most double.MaxValue.
        private static double Midpoint(double a, double b)
        {
            if (double.IsInfinity(a) || double.IsInfinity(b)) return 0.5 * (a + b);
            const double Half = 9007199254740992.0, Up = 18014398509481984.0, Big = 9.9792015476736e291;   // 2^53, 2^54, 2^970
            if (Math.Abs(a) < Big && Math.Abs(b) < Big) return (a * Half + b * Half) / Up;
            return 0.5 * a + 0.5 * b;
        }

        // The samples around a block of outputs, ranked once by sorting, with a Fenwick tree counting which of them are in the
        // window: each slide and each order statistic is O(log w), so a run is O(n log w) in O(w) memory. A sorted array
        // moved O(w) values per slide, O(n·w): 15 s for 400,000 samples with a window of 200,001. Ranks order −0 before +0,
        // and a sample leaves by its index, so a leaving −0 never takes out a +0. NaN is never ranked.
        private sealed class RankWindow
        {
            private readonly double[] _samples;
            private readonly long[] _keys;
            private readonly double[] _value, _valueUp;
            private readonly int[] _order, _rank, _tree;
            private int _start, _size, _top;

            public RankWindow(double[] samples, int span)
            {
                _samples = samples;
                _keys = new long[span];
                _order = new int[span];
                _rank = new int[span];
                _tree = new int[span + 1];
                _value = new double[span];
                _valueUp = new double[span];
            }

            public int Count { get; private set; }

            // Whether values are read 2^600 up. Each is kept both ways, by rank: a multiply on every read made a subnormal one
            // an assist each time, even times 1.
            public bool Scaled { get; set; }

            // Ranks samples[start..end) and empties the window.
            public void Load(int start, int end)
            {
                _start = start;
                int m = 0;
                for (int i = start; i < end; i++)
                {
                    double x = _samples[i];
                    if (double.IsNaN(x)) { _rank[i - start] = -1; continue; }
                    long bits = BitConverter.DoubleToInt64Bits(x);
                    _keys[m] = bits >= 0 ? bits : bits ^ long.MaxValue;     // the doubles' order, −0 below +0
                    _order[m++] = i - start;
                }
                Array.Sort(_keys, _order, 0, m);
                for (int r = 0; r < m; r++)
                {
                    _rank[_order[r]] = r;
                    double x = _samples[start + _order[r]];
                    _value[r] = x;
                    _valueUp[r] = ScaleUp(x);
                }
                _size = m;
                Array.Clear(_tree, 0, m + 1);
                Count = 0;
                _top = 1;
                while (_top <= m / 2) _top *= 2;
            }

            public void Add(int index) => Update(index, 1);

            public void Remove(int index) => Update(index, -1);

            private void Update(int index, int delta)
            {
                int r = _rank[index - _start];
                if (r < 0) return;
                Count += delta;
                for (int p = r + 1; p <= _size; p += p & -p) _tree[p] += delta;
            }

            // The k-th smallest value in the window, from 0.
            public double this[int k]
            {
                get
                {
                    int pos = 0;
                    for (int step = _top; step > 0; step >>= 1)
                        if (pos + step <= _size && _tree[pos + step] <= k) { pos += step; k -= _tree[pos]; }
                    return Scaled ? _valueUp[pos] : _value[pos];
                }
            }
        }
    }
}
