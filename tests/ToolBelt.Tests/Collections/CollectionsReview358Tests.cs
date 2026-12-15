using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using ToolBelt.Collections;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Collections
{
    // Regressions from review round 358 (the R294-1 sweep): .NET Framework caps an array of elements wider than a byte at
    // 0x7FEFFFFF, below Array.MaxLength (0x7FFFFFC7), so a length between passed the checks there and threw
    // OutOfMemoryException; some lengths had no check at all and threw it on .NET too. Each test failed before its fix.
    // The Framework tests return at once on .NET, which allows those lengths (they would allocate there).
    public sealed class CollectionsReview358Tests
    {
        private static bool OnFramework => RuntimeInformation.FrameworkDescription.StartsWith(".NET Framework", StringComparison.Ordinal);
        private const int Past = 0x7FF00000;   // above .NET Framework's 0x7FEFFFFF, below Array.MaxLength

        private static string? Param(Action action) => Check.Throws<ArgumentException>(action).ParamName;

        // A list that claims a length without holding it: the limits are checked before anything is allocated.
        private sealed class Virtual<T> : IReadOnlyList<T>
        {
            public Virtual(int count) { Count = count; }
            public int Count { get; }
            public T this[int index] => default!;
            public IEnumerator<T> GetEnumerator() { for (int i = 0; i < Count; i++) yield return default!; }
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        private static void First<T>(IEnumerable<T> e) { using (var it = e.GetEnumerator()) it.MoveNext(); }


        public void SlidingWindow_FrameworkSize()
        {
            if (!OnFramework) return;
            Check.Equal("size", Param(() => First(SlidingWindow.Over(new Virtual<double>(Past), Past))));
        }

        public void Combinations_FrameworkK()
        {
            if (!OnFramework) return;
            Check.Equal("k", Param(() => First(Combinatorics.Combinations(new Virtual<double>(Past), Past))));
        }

        public void Permutations_FrameworkItems()
        {
            if (!OnFramework) return;
            Check.Equal("items", Param(() => First(Combinatorics.Permutations(new Virtual<double>(Past)))));
        }

        public void SlidingWindow_PastArrayMaxLength()
        {
            foreach (int n in new[] { 0x7FFFFFC8, int.MaxValue })
                Check.Equal("size", Param(() => SlidingWindow.Over(new Virtual<byte>(n), n)));
        }

        public void Combinations_PastArrayMaxLength()
        {
            foreach (int n in new[] { 0x7FFFFFC8, int.MaxValue })
                Check.Equal("k", Param(() => Combinatorics.Combinations(new Virtual<byte>(n), n)));
        }

        public void Permutations_PastArrayMaxLength()
        {
            foreach (int n in new[] { 0x7FFFFFC8, int.MaxValue })
                Check.Equal("items", Param(() => Combinatorics.Permutations(new Virtual<byte>(n))));
        }
    }
}
