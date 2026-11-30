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
        public static double[] Apply(IReadOnlyList<double> signal, int windowSize)
        {
            if (signal is null) throw new ArgumentNullException(nameof(signal));
            if (windowSize < 1) throw new ArgumentOutOfRangeException(nameof(windowSize), windowSize, "Window size must be at least 1.");
            if ((windowSize & 1) == 0) throw new ArgumentException("Window size must be odd.", nameof(windowSize));

            int n = signal.Count;
            // Past Array.MaxLength the result threw OutOfMemoryException ("array dimensions exceeded").
            if (n > 0x7FFFFFC7) throw new ArgumentException($"The signal has {n} samples, more than an array holds.", nameof(signal));
            var result = new double[n];
            // Read once: a list whose values changed between reads left a leaving sample that was never in the window, and
            // Array.Copy threw with ParamName "length".
            var samples = new double[n];
            for (int i = 0; i < n; i++) samples[i] = signal[i];
            int half = windowSize / 2;
            // The window is kept sorted as it slides, one binary-searched removal and insertion per sample: re-sorting it for
            // every sample was O(n·w·log w), 16 s for 20000 samples with a 20001-sample window. NaN is never stored (a sort
            // put it first, so it acted as −∞).
            var window = new double[Math.Min(windowSize, n)];               // a window never holds more than the record
            int count = 0;
            for (int j = 0; j < n && j <= half; j++) Insert(window, ref count, samples[j]);

            for (int i = 0; i < n; i++)
            {
                if (i > 0)
                {
                    long leaving = (long)i - half - 1, entering = (long)i + half;
                    if (leaving >= 0) Remove(window, ref count, samples[(int)leaving]);
                    if (entering < n) Insert(window, ref count, samples[(int)entering]);
                }
                if (count == 0) { result[i] = double.NaN; continue; }
                int mid = count / 2;
                result[i] = count % 2 != 0 ? window[mid] : Midpoint(window[mid - 1], window[mid]);
            }
            return result;
        }

        private static void Insert(double[] window, ref int count, double x)
        {
            if (double.IsNaN(x)) return;
            int at = LowerBound(window, count, x);
            Array.Copy(window, at, window, at + 1, count - at);
            window[at] = x;
            count++;
        }

        private static void Remove(double[] window, ref int count, double x)
        {
            if (double.IsNaN(x)) return;
            int at = LowerBound(window, count, x);                         // x is there: it went in when it entered
            Array.Copy(window, at + 1, window, at, count - at - 1);
            count--;
        }

        // The first index whose value is not below x, with −0 ordered before +0: equal under <, a leaving −0 could remove
        // a +0 that was still in the window (or the reverse), and a later median had the wrong sign.
        private static int LowerBound(double[] window, int count, double x)
        {
            int lo = 0, hi = count;
            bool negativeZero = x == 0 && BitConverter.DoubleToInt64Bits(x) < 0;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                double w = window[mid];
                if (w < x || (w == 0 && x == 0 && !negativeZero && BitConverter.DoubleToInt64Bits(w) < 0)) lo = mid + 1; else hi = mid;
            }
            return lo;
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
