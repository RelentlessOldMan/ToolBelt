using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using ToolBelt.Diagnostics;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Diagnostics
{
    // Regressions from review round 358 (the R294-1 sweep): .NET Framework caps an array of elements wider than a byte at
    // 0x7FEFFFFF, below Array.MaxLength (0x7FFFFFC7), so a length between passed the checks there and threw
    // OutOfMemoryException; some lengths had no check at all and threw it on .NET too. Each test failed before its fix.
    // The Framework tests return at once on .NET, which allows those lengths (they would allocate there).
    public sealed class DiagnosticsReview358Tests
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


        public void Benchmark_MaxIterationsIsTheRuntimes()
        {
            Check.Equal(OnFramework ? 0x7FEFFFFF : 0x7FFFFFC7, Benchmark.MaxIterations);
        }

        public void Benchmark_FrameworkIterations()
        {
            if (!OnFramework) return;
            Check.Equal("iterations", Param(() => Benchmark.Run("x", () => { }, Past, 0)));
            Check.Equal("iterations", Param(() => Benchmark.Compare(new[] { ("x", (Action)(() => { })) }, Past, 0)));
        }
    }
}
