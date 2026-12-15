// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;

namespace ToolBelt.Collections
{
    /// <summary>
    /// Lazily enumerates fixed-size sliding windows over a list, advancing one element at a time
    /// (window i covers indices [i, i+size)). A source shorter than the window yields nothing. Each
    /// window is a fresh array the caller may keep. A list whose count changes during enumeration throws
    /// InvalidOperationException; a change that keeps the count (an item replaced) is not noticed.
    /// </summary>
    public static class SlidingWindow
    {
        // .NET Framework caps an array of elements wider than a byte at 0x7FEFFFFF (Array.MaxLength, 0x7FFFFFC7, is .NET's),
        // and whether T is one byte is not known here, so a length in between is tried. Its OutOfMemoryException there
        // (refused before anything is allocated) is the length limit, not memory.
        private static bool PastFrameworkLimit(int length) => length > 0x7FEFFFFF
            && System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription.StartsWith(".NET Framework", StringComparison.Ordinal);

        public static IEnumerable<T[]> Over<T>(IReadOnlyList<T> source, int size)
        {
            if (source is null) throw new ArgumentNullException(nameof(source));
            if (size <= 0) throw new ArgumentOutOfRangeException(nameof(size), size, "Window size must be positive.");
            // Past Array.MaxLength each window threw OutOfMemoryException (for a list at least that long).
            if (size > 0x7FFFFFC7) throw new ArgumentOutOfRangeException(nameof(size), size, "Window size must be at most Array.MaxLength (0x7FFFFFC7).");
            return Iterator(source, size);
        }

        private static IEnumerable<T[]> Iterator<T>(IReadOnlyList<T> source, int size)
        {
            int count = source.Count;
            int last = count - size;
            for (int start = 0; start <= last; start++)
            {
                // As Combinatorics.Combinations: a list that changed is an InvalidOperationException, not a bad "index".
                if (source.Count != count) throw new InvalidOperationException("The list changed during enumeration.");
                T[] window;
                try { window = new T[size]; }
                catch (OutOfMemoryException) when (PastFrameworkLimit(size))
                {
                    throw new ArgumentOutOfRangeException(nameof(size), size, "Window size is past .NET Framework's array limit (0x7FEFFFFF for this type).");
                }
                for (int j = 0; j < size; j++)
                    window[j] = source[start + j];
                yield return window;
            }
            // After the last window too: a list that grew then ended the enumeration as if nothing had changed.
            if (source.Count != count) throw new InvalidOperationException("The list changed during enumeration.");
        }
    }
}
