using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using ToolBelt.Runtime;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Runtime
{
    // Regressions from review round 358 (the R294-1 sweep): .NET Framework caps an array of elements wider than a byte at
    // 0x7FEFFFFF, below Array.MaxLength (0x7FFFFFC7), so a length between passed the checks there and threw
    // OutOfMemoryException; some lengths had no check at all and threw it on .NET too. Each test failed before its fix.
    // The Framework tests return at once on .NET, which allows those lengths (they would allocate there).
    public sealed class RuntimeReview358Tests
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


        public void Rent_FrameworkLength()
        {
            if (!OnFramework) return;
            Check.Equal("length", Param(() => ArrayPoolScope.Rent<double>(Past)));
        }

        public void Rent_PastArrayMaxLength()
        {
            Check.Equal("length", Param(() => ArrayPoolScope.Rent<double>(int.MaxValue)));
            Check.Equal("length", Param(() => ArrayPoolScope.Rent<byte>(int.MaxValue)));
        }
    }
}
