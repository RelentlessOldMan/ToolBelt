using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Numerics;
using System.Reflection;
using ToolBelt.Objects;
using ToolBelt.Tests.Framework;
#if NETCOREAPP
using System.Collections.Immutable;
using System.Runtime.InteropServices;
#endif

namespace ToolBelt.Tests.Objects
{
    // Round 289 (objects, functional, grids, graphs, intervals, eighteenth pass): each failed on the code before its fix.
    public sealed class ObjectsReview289Tests
    {
        // ObjectMembers is internal: its KeyText is the text PropertyDiff writes for a key.
        private static readonly Type Members = typeof(DeepEquals).Assembly.GetType("ToolBelt.Objects.ObjectMembers", throwOnError: true)!;
        private static string KeyText(object? key) => (string)Members.GetMethod("KeyText")!.Invoke(null, new[] { key })!;

        public struct Pt { public int X { get; set; } }

        public sealed class ReadOnlyHolder
        {
            public ReadOnlyDictionary<string, int> RO { get; } = new ReadOnlyDictionary<string, int>(new Dictionary<string, int> { ["a"] = 1 });
            public ReadOnlyDictionary<object, int> ROO { get; } = new ReadOnlyDictionary<object, int>(new Dictionary<object, int> { [1] = 1 });
            public ReadOnlyDictionary<string, Pt> ROP { get; } = new ReadOnlyDictionary<string, Pt>(new Dictionary<string, Pt> { ["a"] = new Pt { X = 1 } });
#if NETCOREAPP
            public ImmutableDictionary<string, int> Imm { get; } = ImmutableDictionary<string, int>.Empty.Add("a", 1);
#endif
        }

        // ---------- PropertyPath.Set into a read-only dictionary ----------

        // A ReadOnlyDictionary (or an ImmutableDictionary) is a non-generic IDictionary that throws NotSupportedException
        // on a write; Set let it out bare, with no ParamName, where a read-only list is an ArgumentException naming the path.
        public void Set_ReadOnlyDictionary_IsArgumentException()
        {
            var h = new ReadOnlyHolder();
            foreach (string path in new[] { "RO[a]", "RO[b]", "ROO[1]" })
            {
                var ex = Check.Throws<ArgumentException>(() => PropertyPath.Set(h, path, 2));
                Check.Equal("path", ex.ParamName, path);
                Check.True(ex.Message.Contains("read-only dictionary"), path + ": " + ex.Message);
            }
            var ex2 = Check.Throws<ArgumentException>(() => PropertyPath.Set(h, "ROP[a].X", 5));
            Check.Equal("path", ex2.ParamName, "write-back");
            Check.Equal(1, h.RO["a"], "unchanged");
            Check.False(h.RO.ContainsKey("b"), "no key added");
            Check.Equal(1, h.ROP["a"].X, "unchanged struct");
#if NETCOREAPP
            Check.Equal("path", Check.Throws<ArgumentException>(() => PropertyPath.Set(h, "Imm[a]", 2)).ParamName, "immutable");
            Check.Equal(1, h.Imm["a"], "immutable unchanged");
#endif
        }

        // ---------- PropertyPath reads back the keys PropertyDiff writes for Complex and NFloat ----------

        public sealed class ComplexHolder
        {
            public Dictionary<Complex, int> C { get; set; } = new Dictionary<Complex, int>();
            public Dictionary<object, int> O { get; set; } = new Dictionary<object, int>();
        }

        private static double Part(Random rng)
        {
            switch (rng.Next(8))
            {
                case 0: return double.NaN;
                case 1: return double.NegativeInfinity;
                case 2: return double.PositiveInfinity;
                case 3: return -0.0;
                case 4: return rng.Next(-5, 5);
                case 5: return double.Epsilon * rng.Next(1, 1000);
                case 6: return BitConverter.Int64BitsToDouble(((long)rng.Next() << 32) | (uint)rng.Next());
                default: return 0.1 * rng.Next(1, 100);
            }
        }

        private static bool Neg0(double x) => x == 0 && double.IsNegativeInfinity(1 / x);
        private static bool SameParts(Complex a, Complex b) => a.Real.Equals(b.Real) && a.Imaginary.Equals(b.Imaginary)
            && Neg0(a.Real) == Neg0(b.Real) && Neg0(a.Imaginary) == Neg0(b.Imaginary);

        // .NET 8's Complex.Parse read none of Complex's own text ("<1; 2>"), and .NET Framework printed "(1, 2)" with 15
        // digits, so a path to a Complex key never read back. Its text is "<re; im>" with each part written as a double.
        public void Complex_Keys_ReadBack()
        {
            var rng = new Random(2891);
            for (int trial = 0; trial < 2000; trial++)
            {
                var key = new Complex(Part(rng), Part(rng));
                var h = new ComplexHolder();
                h.C[key] = 7;
                string path = "C[" + KeyText(key) + "]";
                Check.Equal(7, PropertyPath.Get(h, path), path);
                PropertyPath.Set(h, path, 8);
                Check.Equal(1, h.C.Count, path + " adds no key");
                Check.Equal(8, h.C[key], path + " set");
                // .NET Framework's Complex.Equals(object) uses ==, so with a NaN part no object-keyed dictionary finds it.
                if (!((object)key).Equals(key)) continue;
                h.O[key] = 9;
                Check.Equal(9, PropertyPath.Get(h, "O[" + KeyText(key) + "]"), "object-keyed " + path);
            }
            Check.Equal("<1; 2>", KeyText(new Complex(1, 2)), "text");
            Check.Equal("<-0; 0.1>", KeyText(new Complex(-0.0, 0.1)), "parts as doubles");
            var made = new ComplexHolder();
            PropertyPath.Set(made, "C[<1.5; -2>]", 3);
            Check.True(SameParts(new Complex(1.5, -2), made.C.Keys.Single()), "a new key parses");
            foreach (string bad in new[] { "C[1]", "C[<1, 2>]", "C[(1, 2)]", "C[<1; 2]", "C[<; 2>]", "C[(1; 2>]" })
                Check.Equal("path", Check.Throws<ArgumentException>(() => PropertyPath.Set(made, bad, 1)).ParamName, bad);
        }

        // PropertyPath keeps a private copy of PropertyDiff's key text; the two must agree for Complex too.
        public void Complex_KeyText_AgreesWithObjectMembers()
        {
            MethodInfo mine = typeof(PropertyPath).GetNestedTypes(BindingFlags.NonPublic)
                .Select(t => t.GetMethod("KeyText", BindingFlags.NonPublic | BindingFlags.Static)).First(m => m != null)!;
            var rng = new Random(2893);
            for (int trial = 0; trial < 500; trial++)
            {
                object key = new Complex(Part(rng), Part(rng));
                Check.Equal(KeyText(key), (string)mine.Invoke(null, new[] { key })!, key.ToString()!);
            }
        }

#if NETCOREAPP
        public sealed class NumberHolder
        {
            public Dictionary<NFloat, int> N { get; set; } = new Dictionary<NFloat, int>();
            public Dictionary<Int128, int> I { get; set; } = new Dictionary<Int128, int>();
            public Dictionary<BigInteger, int> B { get; set; } = new Dictionary<BigInteger, int>();
        }

        // NFloat has Parse(string, NumberStyles, IFormatProvider), which was called with integer styles (only Half was given
        // floating ones), so "[1.5]" did not convert.
        public void NFloat_Keys_ReadBack()
        {
            var rng = new Random(2892);
            for (int trial = 0; trial < 2000; trial++)
            {
                var key = (NFloat)Part(rng);
                var h = new NumberHolder();
                h.N[key] = 4;
                string path = "N[" + KeyText(key) + "]";
                Check.Equal(4, PropertyPath.Get(h, path), path);
                PropertyPath.Set(h, path, 5);
                Check.Equal(1, h.N.Count, path + " adds no key");
                Check.Equal(5, h.N[key], path + " set");
            }
            var made = new NumberHolder();
            PropertyPath.Set(made, "N[1.5]", 1);
            Check.True(made.N.ContainsKey((NFloat)1.5), "1.5");
            // An integer type keeps integer styles: "1.0" is no Int128, "1e3" no BigInteger.
            Check.Throws<ArgumentException>(() => PropertyPath.Set(made, "I[1.0]", 1));
            Check.Throws<ArgumentException>(() => PropertyPath.Set(made, "B[1e3]", 1));
            Check.Equal(0, made.I.Count + made.B.Count, "no integer key added");
        }
#endif
    }
}
