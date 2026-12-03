using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Reflection;
using ToolBelt.Graphs;
using ToolBelt.Objects;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Objects
{
    // Round 288 (objects, functional, grids, graphs, intervals, seventeenth pass): each failed on the code before its fix.
    public sealed class ObjectsReview288Tests
    {
        private static ObjectComparisonOptions Tol(double t) => new ObjectComparisonOptions { FloatTolerance = t };

        // ObjectMembers is internal: its KeyText is the text PropertyDiff writes for a key.
        private static readonly Type Members = typeof(DeepEquals).Assembly.GetType("ToolBelt.Objects.ObjectMembers", throwOnError: true)!;
        private static string KeyText(object? key) => (string)Members.GetMethod("KeyText")!.Invoke(null, new[] { key })!;

        public enum Colour { Red, Green }

        public sealed class Holder
        {
            public Dictionary<object, int> D { get; set; } = new Dictionary<object, int>();
            public Hashtable H { get; set; } = new Hashtable();
            public Dictionary<IComparable, int> C { get; set; } = new Dictionary<IComparable, int>();
            public Dictionary<IFormattable, int> F { get; set; } = new Dictionary<IFormattable, int>();
        }

        // ---------- PropertyPath: an object-keyed token names the key written as it ----------

        // Keys of different types whose texts differ, but which the token parsed as each type made equal: "1" read as a
        // TimeSpan is a day and as a decimal is 1, "1.5" read as a DateTime is the 5th of January, and a UTC DateTime's
        // text read as a DateTimeOffset is the same instant. Each path threw "names more than one key".
        public void PropertyPath_ObjectKeyed_NamesTheKeyWrittenAsTheToken()
        {
            var h = new Holder();
            h.D[1] = 1; h.D[TimeSpan.FromDays(1)] = 2; h.D[1.0m] = 3;
            h.D[1.5] = 4; h.D[DateTime.Parse("1.5", CultureInfo.InvariantCulture)] = 5;
            var utc = new DateTime(2026, 12, 3, 4, 5, 6, DateTimeKind.Utc);
            h.D[utc] = 6; h.D[new DateTimeOffset(utc)] = 7;
            foreach (var kv in h.D.ToList())
            {
                string path = "D[" + KeyText(kv.Key) + "]";
                Check.Equal(kv.Value, PropertyPath.Get(h, path), path);
                PropertyPath.Set(h, path, kv.Value + 10);
            }
            Check.Equal(7, h.D.Count, "no keys added");
            // Written as the token, case and all.
            var c = new Holder();
            c.D["a"] = 1; c.D[Colour.Green] = 2;
            Check.Equal(1, PropertyPath.Get(c, "D[a]"), "a");
            Check.False(PropertyPath.TryGet(c, "D[A]", out _), "A is no key");
            Check.False(PropertyPath.TryGet(c, "D[green]", out _), "green is no key");
            Check.Equal(11, h.D[1], "int"); Check.Equal(12, h.D[TimeSpan.FromDays(1)], "TimeSpan");
            Check.Equal(16, h.D[utc], "DateTime"); Check.Equal(17, h.D[new DateTimeOffset(utc)], "DateTimeOffset");
        }

        // An enum value with no name is written as its number ("D[42]"), which the old rule skipped for an enum key:
        // Get threw and Set added the string key "42".
        public void PropertyPath_ObjectKeyed_UndefinedEnumKeys()
        {
            var h = new Holder();
            h.D[(Colour)42] = 1; h.D[(Colour)(-3)] = 2; h.D[Colour.Green] = 3;
            var other = new Holder();
            other.D[(Colour)42] = 5; other.D[(Colour)(-3)] = 6; other.D[Colour.Green] = 7;
            var diffs = PropertyDiff.Compare(h, other);
            Check.Equal(3, diffs.Count, "differences");
            foreach (var d in diffs)
            {
                Check.Equal(d.OldValue, PropertyPath.Get(h, d.Path), d.Path);
                PropertyPath.Set(h, d.Path, d.NewValue);
            }
            Check.Equal(3, h.D.Count, "no keys added");
            Check.Equal(0, PropertyDiff.Compare(h, other).Count, "applied");
        }

        // The int 1 and the string "1" are both written "[1]": Get returned the string key's value without a word.
        public void PropertyPath_ObjectKeyed_StringAndIntWrittenAlikeIsError()
        {
            var h = new Holder();
            h.D[1] = 10; h.D["1"] = 20;
            var ex = Check.Throws<ArgumentException>(() => PropertyPath.Get(h, "D[1]"));
            Check.Equal("path", ex.ParamName, "ParamName");
            Check.False(PropertyPath.TryGet(h, "D[1]", out _), "TryGet");
            ex = Check.Throws<ArgumentException>(() => PropertyPath.Set(h, "D[1]", 3));
            Check.Equal("path", ex.ParamName, "ParamName on Set");
            Check.Equal(10, h.D[1], "unchanged"); Check.Equal(20, h.D["1"], "unchanged");
            h.H[2] = 1; h.H["2"] = 2;
            Check.Throws<ArgumentException>(() => PropertyPath.Set(h, "H[2]", 3));
        }

        // A dictionary keyed by an interface holds keys of many types too; its paths did not read back.
        public void PropertyPath_InterfaceKeyed_ReadsBack()
        {
            var h = new Holder();
            h.C[1] = 1; h.C[2.5] = 2; h.C["s"] = 3; h.C[Colour.Green] = 4; h.C[TimeSpan.FromDays(1)] = 5;
            h.F[1] = 1; h.F[2.5] = 2; h.F[(Colour)42] = 4;
            var a = new Holder(); var b = new Holder();
            foreach (var kv in h.C) { a.C[kv.Key] = kv.Value; b.C[kv.Key] = kv.Value + 100; }
            foreach (var kv in h.F) { a.F[kv.Key] = kv.Value; b.F[kv.Key] = kv.Value + 100; }
            var diffs = PropertyDiff.Compare(a, b);
            Check.Equal(8, diffs.Count, "differences");
            foreach (var d in diffs)
            {
                Check.Equal(d.OldValue, PropertyPath.Get(a, d.Path), d.Path);
                PropertyPath.Set(a, d.Path, d.NewValue);
            }
            Check.Equal(0, PropertyDiff.Compare(a, b).Count, "applied");
            PropertyPath.Set(a, "C[zz]", 9);
            Check.Equal(9, a.C["zz"], "a new string key");
            var ex = Check.Throws<ArgumentException>(() => PropertyPath.Set(a, "F[zz]", 9));
            Check.Equal("path", ex.ParamName, "a string is no IFormattable key");
            Check.Equal(3, a.F.Count, "no keys added");
        }

        // Paths PropertyDiff writes for random keys of many types, some written alike, against a model: a path reads back the
        // one key written as it, and is an error when two are.
        public void PropertyPath_ObjectKeyed_MatchesATextModel()
        {
            var rng = new Random(2881);
            object Pick()
            {
                int n = rng.Next(4);
                switch (rng.Next(12))
                {
                    case 0: return n;
                    case 1: return (long)n;
                    case 2: return (double)n + 0.5;
                    case 3: return (decimal)n;
                    case 4: return n.ToString(CultureInfo.InvariantCulture);
                    case 5: return TimeSpan.FromDays(n);
                    case 6: return (Colour)n;
                    case 7: return (short)n;
                    case 8: return n + 0.5f;
                    case 9: return new DateTime(2026, 1, n + 1, 0, 0, 0, DateTimeKind.Utc);
                    case 10: return new DateTimeOffset(2026, 1, n + 1, 0, 0, 0, TimeSpan.Zero);
                    default: return (n, "x");
                }
            }
            for (int trial = 0; trial < 400; trial++)
            {
                var h = new Holder();
                int count = rng.Next(1, 8);
                for (int i = 0; i < count; i++) h.D[Pick()] = i;
                foreach (var kv in h.D.ToList())
                {
                    string text = KeyText(kv.Key);
                    int alike = h.D.Keys.Count(k => KeyText(k) == text);
                    string path = "D[" + text + "]";
                    if (alike == 1) Check.Equal(kv.Value, PropertyPath.Get(h, path), path);
                    else Check.False(PropertyPath.TryGet(h, path, out _), path + " is written alike " + alike + " times");
                }
            }
        }

        // PropertyPath keeps a private copy of PropertyDiff's key text; the two must agree.
        public void PropertyPath_KeyText_AgreesWithObjectMembers()
        {
            MethodInfo mine = typeof(PropertyPath).GetNestedTypes(BindingFlags.NonPublic)
                .Select(t => t.GetMethod("KeyText", BindingFlags.NonPublic | BindingFlags.Static)).First(m => m != null)!;
            MethodInfo theirs = Members.GetMethod("RawKeyText", BindingFlags.NonPublic | BindingFlags.Static)!;
            var keys = new object?[]
            {
                null, 1, -0.0, 0.1, double.NaN, double.PositiveInfinity, 1e-320, 0.1f, -0.0f, float.NaN, 1.5m, "s", 'c', true,
                Colour.Green, (Colour)42, new DateTime(2026, 12, 3, 4, 5, 6, 7, DateTimeKind.Local), DateTimeOffset.MinValue,
                TimeSpan.FromTicks(-1), (1.5, "x", (2, 0.1f)), (-0.0, new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)), Tuple.Create(1, 2.5), Guid.Empty, new Version(1, 2), (1, 2, 3, 4, 5, 6, 7, 8, 9),
            };
            foreach (object? k in keys)
                Check.Equal((string)theirs.Invoke(null, new[] { k })!, (string)mine.Invoke(null, new[] { k })!, k?.GetType().Name ?? "null");
        }

        // ---------- PropertyPath.Set: a settable holder takes the box back without a second read ----------

        public struct Pt { public int X { get; set; } }

        public sealed class Boxes
        {
            private object _held = new Pt { X = 1 };
            public int Reads;
            public object Settable { get { Reads++; return _held; } set => _held = value; }
            public CountingList List { get; } = new CountingList { new Pt { X = 1 } };
        }

        public sealed class CountingList : IList
        {
            private readonly ArrayList _l = new ArrayList();
            public int Reads;
            public object? this[int index] { get { Reads++; return _l[index]; } set => _l[index] = value; }
            public bool IsFixedSize => false;
            public bool IsReadOnly => false;
            public int Count => _l.Count;
            public bool IsSynchronized => false;
            public object SyncRoot => this;
            public int Add(object? value) => _l.Add(value);
            public void Clear() => _l.Clear();
            public bool Contains(object? value) => _l.Contains(value);
            public void CopyTo(Array array, int index) => _l.CopyTo(array, index);
            public IEnumerator GetEnumerator() => _l.GetEnumerator();
            public int IndexOf(object? value) => _l.IndexOf(value);
            public void Insert(int index, object? value) => _l.Insert(index, value);
            public void Remove(object? value) => _l.Remove(value);
            public void RemoveAt(int index) => _l.RemoveAt(index);
        }

        // To tell whether a box it changed was the one its holder kept, Set read the holder's getter a second time, even
        // when the holder could simply be given the box back: user code ran twice.
        public void Set_SettableHolder_ReadsOnce()
        {
            var b = new Boxes();
            PropertyPath.Set(b, "Settable.X", 5);
            Check.Equal(1, b.Reads, "the getter read once");
            Check.Equal(5, ((Pt)b.Settable).X, "changed");
            PropertyPath.Set(b, "List[0].X", 6);
            Check.Equal(1, b.List.Reads, "the indexer read once");
            Check.Equal(6, ((Pt)b.List[0]!).X, "changed in the list");
        }

        // ---------- DeepEquals: Vector<T>, and NaN components without a tolerance ----------

#if NETCOREAPP
        // (Vector<T> is not among .NET Framework 4.8's references here.)
        // Vector<float> and Vector<double> keep their components in private fields: they were leaves, compared exactly.
        public void DeepEquals_GenericVectors_TakeTheTolerance()
        {
            var t = Tol(1e-3);
            float[] fa = Enumerable.Range(0, Vector<float>.Count).Select(i => (float)i).ToArray();
            float[] fb = fa.Select(x => x + 1e-5f).ToArray();
            Check.True(DeepEquals.Equals(new Vector<float>(fa), new Vector<float>(fb), t), "Vector<float>");
            Check.False(DeepEquals.Equals(new Vector<float>(fa), new Vector<float>(fb)), "exact");
            fb[Vector<float>.Count - 1] += 0.1f;
            Check.False(DeepEquals.Equals(new Vector<float>(fa), new Vector<float>(fb), t), "the last component past it");
            double[] da = Enumerable.Range(0, Vector<double>.Count).Select(i => i + 0.5).ToArray();
            double[] db = da.Select(x => x + 1e-6).ToArray();
            Check.True(DeepEquals.Equals(new Vector<double>(da), new Vector<double>(db), t), "Vector<double>");
            Check.True(DeepEquals.Equals(new[] { new Vector<double>(da) }, new[] { new Vector<double>(db) }, t), "in an array");
            da[0] = double.NaN; db[0] = double.NaN;
            Check.True(DeepEquals.Equals(new Vector<double>(da), new Vector<double>(db), t), "NaN and NaN");
        }
#endif

        // Without a tolerance, .NET Framework's Vector2 and Complex compare with ==, so a NaN component made them differ there
        // and not on .NET Core.
        public void DeepEquals_NaNComponents_EqualOnEveryFramework()
        {
            Check.True(DeepEquals.Equals(new Vector2(float.NaN, 1), new Vector2(float.NaN, 1)), "Vector2");
            Check.True(DeepEquals.Equals(new Vector4(1, 2, 3, float.NaN), new Vector4(1, 2, 3, float.NaN)), "Vector4");
            Check.True(DeepEquals.Equals(new Complex(double.NaN, 0), new Complex(double.NaN, 0)), "Complex");
            Check.True(DeepEquals.Equals(new[] { new Complex(0, double.NaN) }, new[] { new Complex(0, double.NaN) }), "in an array");
            Check.False(DeepEquals.Equals(new Vector2(float.NaN, 1), new Vector2(float.NaN, 2)), "another component differs");
            Check.False(DeepEquals.Equals(new Complex(double.NaN, 0), new Complex(0, 0)), "NaN and 0");
        }

        // ---------- MinimumSpanningTree: an exact total ----------

        private static Graph<int> Path(params double[] weights)
        {
            var g = new Graph<int>(directed: false);
            for (int i = 0; i < weights.Length; i++) g.AddEdge(i, i + 1, weights[i]);
            return g;
        }

        // The weights were summed in ascending order: -1e308 + 3 lost the 3, and 1e308 brought the total back to 0.
        public void MinimumSpanningTree_TotalWeight_IsExact()
        {
            Check.Equal(3.0, MinimumSpanningTree.Kruskal(Path(1e308, -1e308, 3)).TotalWeight, "cancelling weights");
            Check.Equal(1.0, MinimumSpanningTree.Kruskal(Path(1e16, 1, -1e16)).TotalWeight, "1e16, 1, -1e16");
            Check.Equal(double.MaxValue, MinimumSpanningTree.Kruskal(Path(double.MaxValue, double.MaxValue, -double.MaxValue)).TotalWeight, "past the range on the way");
            Check.Equal(double.PositiveInfinity, MinimumSpanningTree.Kruskal(Path(double.MaxValue, double.MaxValue)).TotalWeight, "past the range");
            Check.Equal(double.Epsilon, MinimumSpanningTree.Kruskal(Path(1, double.Epsilon, -1)).TotalWeight, "a subnormal left");
            Check.Equal(double.NegativeInfinity, MinimumSpanningTree.Kruskal(Path(1, double.NegativeInfinity, -1e308)).TotalWeight, "-∞");
            Check.Equal(double.NegativeInfinity, MinimumSpanningTree.Kruskal(Path(double.NegativeInfinity, 1e308, 1e308)).TotalWeight, "-∞ beside large weights");
            Check.Equal(0.0, MinimumSpanningTree.Kruskal(Path()).TotalWeight, "no edges");
            Check.Equal(9007199254740992.0, MinimumSpanningTree.Kruskal(Path(9007199254740992.0, 1)).TotalWeight, "a tie to even, down");
            Check.Equal(9007199254740996.0, MinimumSpanningTree.Kruskal(Path(9007199254740994.0, 1)).TotalWeight, "a tie to even, up");
            Check.Equal(9007199254740994.0, MinimumSpanningTree.Kruskal(Path(9007199254740992.0, 1, 0.5)).TotalWeight, "past the tie");
        }

        // Against an exact BigInteger sum of integer weights over many magnitudes, rounded to the nearest double here: the
        // BCL's BigInteger-to-double conversion truncates, so the nearer of it and its neighbours is taken (ties to even).
        public void MinimumSpanningTree_TotalWeight_MatchesBigIntegerSum()
        {
            var rng = new Random(2882);
            for (int trial = 0; trial < 2000; trial++)
            {
                int n = rng.Next(1, 12);
                var w = new double[n];
                for (int i = 0; i < n; i++)
                    w[i] = Math.Round((rng.NextDouble() - 0.5) * Math.Pow(2, 53)) * Math.Pow(2, rng.Next(0, 40));
                BigInteger exact = BigInteger.Zero;
                foreach (double x in w) exact += new BigInteger(x);
                Check.Equal(Nearest(exact), MinimumSpanningTree.Kruskal(Path(w)).TotalWeight, string.Join(", ", w));
            }
        }

        private static double Nearest(BigInteger exact)
        {
            double c = (double)exact;
            long bits = BitConverter.DoubleToInt64Bits(c);
            double best = c;
            foreach (double d in new[] { BitConverter.Int64BitsToDouble(bits - 1), BitConverter.Int64BitsToDouble(bits + 1) })
            {
                if (double.IsNaN(d) || double.IsInfinity(d) || Math.Sign(d) * Math.Sign(c) < 0) continue;
                int cmp = BigInteger.Abs(exact - new BigInteger(d)).CompareTo(BigInteger.Abs(exact - new BigInteger(best)));
                if (cmp < 0 || (cmp == 0 && (BitConverter.DoubleToInt64Bits(d) & 1) == 0)) best = d;
            }
            return best;
        }
    }
}
