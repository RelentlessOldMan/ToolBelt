using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using ToolBelt.Numerics;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Numerics
{
    // Regressions from review round 358 (the R294-1 sweep): .NET Framework caps an array of elements wider than a byte at
    // 0x7FEFFFFF, below Array.MaxLength (0x7FFFFFC7), so a length between passed the checks there and threw
    // OutOfMemoryException; some lengths had no check at all and threw it on .NET too. Each test failed before its fix.
    // The Framework tests return at once on .NET, which allows those lengths (they would allocate there).
    public sealed class NumericsReview358Tests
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


        public void Histogram_FrameworkBinCount()
        {
            if (!OnFramework) return;
            Check.Equal("binCount", Param(() => new Histogram(0, 1, Past)));
        }

        public void MovingAverage_FrameworkWindowSize()
        {
            if (!OnFramework) return;
            Check.Equal("windowSize", Param(() => new MovingAverage(Past)));
        }

        public void ToGrid_FrameworkColumns()
        {
            if (!OnFramework) return;
            Check.Equal("columns", Param(() => ScatteredInterpolation.ToGrid(new[] { (0.0, 0.0, 1.0) }, 0, 1, Past, 0, 1, 1)));
        }

        public void ToGrid_FrameworkRows()
        {
            if (!OnFramework) return;
            Check.Equal("rows", Param(() => ScatteredInterpolation.ToGrid(new[] { (0.0, 0.0, 1.0) }, 0, 1, 1, 0, 1, Past)));
        }

        public void PolynomialFit_FrameworkPointCount()
        {
            if (!OnFramework) return;
            Check.Equal("x", Param(() => Polynomial.Fit(new Virtual<double>(Past), new Virtual<double>(Past), 0)));
        }

        public void SampleWithoutReplacement_FrameworkSource()
        {
            if (!OnFramework) return;
            Check.Equal("source", Param(() => new Random(1).SampleWithoutReplacement(new Virtual<double>(Past), 1)));
        }

        public void SampleWithoutReplacement_PastArrayMaxLength()
        {
            Check.Equal("source", Param(() => new Random(1).SampleWithoutReplacement(new Virtual<double>(int.MaxValue), 1)));
            Check.Equal("source", Param(() => new Random(1).SampleWithoutReplacement(new Virtual<byte>(int.MaxValue), 1)));
        }
    }
}
