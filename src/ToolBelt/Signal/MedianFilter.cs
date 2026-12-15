// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;

namespace ToolBelt.Signal
{
    /// <summary>
    /// Sliding-window median filter — rank-order smoothing that removes impulsive (spike) noise while
    /// preserving edges, where a linear smoother would blur them. At the ends the window shrinks to the
    /// samples available (MATLAB's <c>medfilt1</c> 'truncate'); an even count there takes the mean of the middle pair.
    /// NaN samples (dropouts) are left out of each window, as in <see cref="Hampel"/>; a window of nothing but NaN gives NaN.
    /// </summary>
    public static class MedianFilter
    {
#if NETSTANDARD2_0
        // .NET Framework caps an array of elements wider than a byte at 0x7FEFFFFF; Array.MaxLength (0x7FFFFFC7) is .NET's.
        // A length between passed the check there and threw OutOfMemoryException.
        private static readonly int ArrayMaxLength = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription
            .StartsWith(".NET Framework", StringComparison.Ordinal) ? 0x7FEFFFFF : 0x7FFFFFC7;
#else
        private const int ArrayMaxLength = 0x7FFFFFC7;   // Array.MaxLength
#endif

        public static double[] Apply(IReadOnlyList<double> signal, int windowSize)
        {
            if (signal is null) throw new ArgumentNullException(nameof(signal));
            if (windowSize < 1) throw new ArgumentOutOfRangeException(nameof(windowSize), windowSize, "Window size must be at least 1.");
            if ((windowSize & 1) == 0) throw new ArgumentException("Window size must be odd.", nameof(windowSize));

            int n = signal.Count;
            // Past Array.MaxLength the result threw OutOfMemoryException ("array dimensions exceeded").
            if (n > ArrayMaxLength) throw new ArgumentException($"The signal has {n} samples, more than Array.MaxLength (0x7FFFFFC7; 0x7FEFFFFF on .NET Framework) holds.", nameof(signal));
            var result = new double[n];
            // Read once: a list whose values changed between reads left a leaving sample that was never in the window, and
            // Array.Copy threw with ParamName "length".
            var samples = new double[n];
            for (int i = 0; i < n; i++) samples[i] = signal[i];
            int half = windowSize / 2;
            // Outputs are made in blocks of at least a window (so ranking a block's span costs O(log w) an output).
            long block = Math.Max(windowSize, 1024);
            var window = new RankWindow(samples, (int)Math.Min(n, block + 2L * half));
            for (long s = 0; s < n; s += block)
            {
                int first = (int)s, last = (int)Math.Min(n, s + block);        // outputs [first, last)
                window.Load((int)Math.Max(0, s - half), (int)Math.Min(n, last + (long)half));
                for (long j = Math.Max(0, s - half); j <= Math.Min(n - 1, s + half); j++) window.Add((int)j);
                for (int i = first; i < last; i++)
                {
                    if (i > first)
                    {
                        long leaving = (long)i - half - 1, entering = (long)i + half;
                        if (leaving >= 0) window.Remove((int)leaving);
                        if (entering < n) window.Add((int)entering);
                    }
                    int count = window.Count;
                    if (count == 0) { result[i] = double.NaN; continue; }
                    int mid = count / 2;
                    result[i] = count % 2 != 0 ? window[mid] : Midpoint(window[mid - 1], window[mid]);
                }
            }
            return result;
        }

        // The samples around a block of outputs, ranked once by sorting, with a Fenwick tree counting which of them are in the
        // window: each slide and each order statistic is O(log w), so a run is O(n log w) in O(w) memory. A sorted array
        // moved O(w) values per slide, O(n·w): 15 s for 400,000 samples with a window of 200,001. Ranks order −0 before +0,
        // and a sample leaves by its index, so a leaving −0 never takes out a +0. NaN is never ranked.
        private sealed class RankWindow
        {
            private readonly double[] _samples;
            private readonly long[] _keys;
            private readonly int[] _order, _rank, _tree;
            private int _start, _size, _top;

            public RankWindow(double[] samples, int span)
            {
                _samples = samples;
                _keys = new long[span];
                _order = new int[span];
                _rank = new int[span];
                _tree = new int[span + 1];
            }

            public int Count { get; private set; }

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
                for (int r = 0; r < m; r++) _rank[_order[r]] = r;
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
                    return _samples[_start + _order[pos]];
                }
            }
        }

        // 0.5·(a + b) overflowed for two values near double.MaxValue; −∞ and +∞ give NaN either way.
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
    }
}
