using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ToolBelt.Objects;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Objects
{
    // Round 287 (objects, functional, grids, graphs, intervals, sixteenth pass): each failed on the code before its fix.
    public sealed class ObjectsReview287Tests
    {
        private static ObjectComparisonOptions Tol(double t) => new ObjectComparisonOptions { FloatTolerance = t };

        // ---------- DeepEquals / PropertyDiff: the tolerance on System.Numerics values ----------

        // Vector2/3/4 and Complex are leaves (value types that format themselves), compared with their own Equals: a
        // tolerance never reached their components, so a difference of 1e-7 failed a tolerance of 1e-3.
        public void DeepEquals_NumericsVectors_TakeTheTolerance()
        {
            var t = Tol(1e-3);
            Check.True(DeepEquals.Equals(new Vector2(1, 2), new Vector2(1.0000001f, 2), t), "Vector2");
            Check.True(DeepEquals.Equals(new Vector3(1, 2, 3), new Vector3(1, 2.0001f, 3), t), "Vector3");
            Check.True(DeepEquals.Equals(new Vector4(1, 2, 3, 4), new Vector4(1, 2, 3, 4.0005f), t), "Vector4");
            Check.True(DeepEquals.Equals(new Complex(1, 2), new Complex(1, 2 + 1e-6), t), "Complex");
            Check.True(DeepEquals.Equals(new[] { new Vector3(1, 2, 3) }, new[] { new Vector3(1.0002f, 2, 3) }, t), "in an array");
            Check.Equal(0, PropertyDiff.Compare(new Holder { V = new Vector3(1, 2, 3) }, new Holder { V = new Vector3(1, 2, 3.0002f) }, t).Count, "PropertyDiff");
            // Past the tolerance, and exact without one, they still differ.
            Check.False(DeepEquals.Equals(new Vector3(1, 2, 3), new Vector3(1, 2.01f, 3), t), "past the tolerance");
            Check.False(DeepEquals.Equals(new Vector3(1, 2, 3), new Vector3(1, 2.0001f, 3)), "exact");
            Check.False(DeepEquals.Equals(new Vector2(float.NaN, 0), new Vector2(1, 0), Tol(double.PositiveInfinity)), "NaN and a number");
            Check.True(DeepEquals.Equals(new Vector2(float.NaN, 0), new Vector2(float.NaN, 0), t), "NaN and NaN");
        }

        // Each component against a model of the tolerance, over random pairs.
        public void DeepEquals_NumericsVectors_MatchAComponentModel()
        {
            var rng = new Random(2871);
            var opt = Tol(0.01);
            float Near(float x) => rng.Next(3) == 0 ? x : x + (float)((rng.NextDouble() - 0.5) * 0.04);
            bool Ok(float a, float b) => a.Equals(b) || Math.Abs((double)a - b) <= 0.01;
            for (int i = 0; i < 3000; i++)
            {
                var a = new Vector4((float)rng.NextDouble(), (float)rng.NextDouble(), (float)rng.NextDouble(), (float)rng.NextDouble());
                var b = new Vector4(Near(a.X), Near(a.Y), Near(a.Z), Near(a.W));
                bool want = Ok(a.X, b.X) && Ok(a.Y, b.Y) && Ok(a.Z, b.Z) && Ok(a.W, b.W);
                Check.Equal(want, DeepEquals.Equals(a, b, opt), a + " " + b);
                Check.Equal(Ok(a.X, b.X) && Ok(a.Y, b.Y), DeepEquals.Equals(new Vector2(a.X, a.Y), new Vector2(b.X, b.Y), opt), "Vector2");
            }
        }

        // Matrix4x4's IsIdentity and Translation, and Quaternion's IsIdentity, are computed from the fields and were compared
        // exactly beside them: a tolerance on the fields was undone, and one change to M41 was reported three times.
        public void DeepEquals_NumericsMatrices_TakeTheTolerance()
        {
            var t = Tol(1e-3);
            Matrix4x4 m = Matrix4x4.Identity, n = m;
            n.M41 = 1e-5f;
            Check.True(DeepEquals.Equals(m, n, t), "Matrix4x4 near the identity");
            m = Matrix4x4.CreateTranslation(1, 2, 3); n = m; n.M42 = 2.0001f;
            Check.True(DeepEquals.Equals(m, n, t), "Matrix4x4 translation");
            Check.True(DeepEquals.Equals(Quaternion.Identity, new Quaternion(0, 0, 1e-5f, 1), t), "Quaternion");
            var r = Matrix3x2.CreateTranslation(1, 2); var s = r; s.M31 = 1.0001f;
            Check.True(DeepEquals.Equals(r, s, t), "Matrix3x2");
            r = Matrix3x2.Identity; s = r; s.M31 = 1e-5f;
            Check.True(DeepEquals.Equals(r, s, t), "Matrix3x2 near the identity");
            Check.True(DeepEquals.Equals(new Plane(0, 1, 0, 2), new Plane(0, 1.0001f, 0, 2), t), "Plane");
            Check.False(DeepEquals.Equals(m, Matrix4x4.CreateTranslation(1, 2.1f, 3), t), "past the tolerance");
        }

        public void PropertyDiff_NumericsMatrix_OneChangeIsOneDifference()
        {
            var a = new Holder { M = Matrix4x4.Identity };
            var b = new Holder { M = Matrix4x4.Identity };
            var m = b.M; m.M41 = 5; b.M = m;
            var diffs = PropertyDiff.Compare(a, b);
            Check.Equal("M.M41", string.Join(", ", diffs.Select(d => d.Path)), "paths");
            Check.Equal(0, PropertyDiff.Compare(new Holder { M = Matrix4x4.Identity }, new Holder { M = Matrix4x4.CreateTranslation(1e-5f, 0, 0) }, Tol(1e-3)).Count, "within the tolerance");
            var q = PropertyDiff.Compare(new Holder { Q = Quaternion.Identity }, new Holder { Q = new Quaternion(0, 0, 0.5f, 1) });
            Check.Equal("Q.Z", string.Join(", ", q.Select(d => d.Path)), "Quaternion");
        }

        public sealed class Holder
        {
            public ObjectKeyed G { get; set; } = new ObjectKeyed();
            public ReadOnlyObjectKeyed RO { get; set; } = new ReadOnlyObjectKeyed(new Dictionary<object, int>());
            public Vector3 V { get; set; }
            public Matrix4x4 M { get; set; }
            public Quaternion Q { get; set; }
            public Dictionary<object, int> D { get; set; } = new Dictionary<object, int>();
            public Hashtable H { get; set; } = new Hashtable();
        }

        // ---------- PropertyPath.Set through a box the parent holds ----------

        public struct Pt { public int X { get; set; } public Inner In { get; set; } }
        public struct Inner { public int Y { get; set; } }

        public sealed class Boxes
        {
            private readonly object _held = new Pt { X = 1 };
            private Pt _pt = new Pt { X = 1 };
            public object Held => _held;                        // returns the box it holds
            public object Fresh => _pt;                         // a new box of its struct on every read
            public object FreshSettable { get => _pt; set => _pt = (Pt)value; }
            public Pt Direct => _pt;
            public object[] Array { get; } = { new Pt { X = 1 } };
            public int Reads;
            public object Counted { get { Reads++; return _held; } }
            public Pt CountedPt { get { Reads++; return _pt; } set => _pt = value; }
        }

        // Set wrote into the held box, then tried to write the box back through the get-only property and threw: the change
        // was made and the caller told it failed. A copy that cannot be written back still throws with nothing changed.
        public void Set_ThroughAHeldBox_SucceedsOnce()
        {
            var b = new Boxes();
            PropertyPath.Set(b, "Held.X", 5);
            Check.Equal(5, ((Pt)b.Held).X, "changed");
            PropertyPath.Set(b, "Held.In.Y", 7);
            Check.Equal(7, ((Pt)b.Held).In.Y, "nested struct in a held box");
            PropertyPath.Set(b, "Array[0].X", 6);
            Check.Equal(6, ((Pt)b.Array[0]).X, "array element");
            var ex = Check.Throws<ArgumentException>(() => PropertyPath.Set(b, "Fresh.X", 9));
            Check.Equal("path", ex.ParamName, "ParamName");
            Check.Equal(1, ((Pt)b.Fresh).X, "a copy is not changed");
            Check.Throws<ArgumentException>(() => PropertyPath.Set(b, "Direct.X", 9));
            Check.Equal(1, b.Direct.X, "a struct property is not changed");
            PropertyPath.Set(b, "FreshSettable.X", 8);
            Check.Equal(8, b.Direct.X, "a copy written back");
            int before = b.Reads;
            PropertyPath.Set(b, "Counted.X", 3);
            Check.Equal(before + 2, b.Reads, "the getter read once more, to see it holds the box");
            before = b.Reads;
            PropertyPath.Set(b, "CountedPt.X", 4);
            Check.Equal(before + 1, b.Reads, "a struct property is a copy, read once");
            Check.Equal(4, b.Direct.X, "written back");
        }

        // ---------- PropertyDiff paths into a dictionary keyed by object (R125-2) ----------

        // Dictionaries that implement only the generic interfaces, not IDictionary.
        public sealed class ObjectKeyed : IDictionary<object, int>
        {
            private readonly Dictionary<object, int> _d = new Dictionary<object, int>();
            public int this[object key] { get => _d[key]; set => _d[key] = value; }
            public ICollection<object> Keys => _d.Keys;
            public ICollection<int> Values => _d.Values;
            public int Count => _d.Count;
            public bool IsReadOnly => false;
            public void Add(object key, int value) => _d.Add(key, value);
            public void Add(KeyValuePair<object, int> item) => _d.Add(item.Key, item.Value);
            public void Clear() => _d.Clear();
            public bool Contains(KeyValuePair<object, int> item) => ((ICollection<KeyValuePair<object, int>>)_d).Contains(item);
            public bool ContainsKey(object key) => _d.ContainsKey(key);
            public void CopyTo(KeyValuePair<object, int>[] array, int i) => ((ICollection<KeyValuePair<object, int>>)_d).CopyTo(array, i);
            public IEnumerator<KeyValuePair<object, int>> GetEnumerator() => _d.GetEnumerator();
            public bool Remove(object key) => _d.Remove(key);
            public bool Remove(KeyValuePair<object, int> item) => ((ICollection<KeyValuePair<object, int>>)_d).Remove(item);
            public bool TryGetValue(object key, out int value) => _d.TryGetValue(key, out value);
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        public sealed class ReadOnlyObjectKeyed : IReadOnlyDictionary<object, int>
        {
            private readonly Dictionary<object, int> _d;
            public ReadOnlyObjectKeyed(Dictionary<object, int> d) => _d = d;
            public int this[object key] => _d[key];
            public IEnumerable<object> Keys => _d.Keys;
            public IEnumerable<int> Values => _d.Values;
            public int Count => _d.Count;
            public bool ContainsKey(object key) => _d.ContainsKey(key);
            public IEnumerator<KeyValuePair<object, int>> GetEnumerator() => _d.GetEnumerator();
            public bool TryGetValue(object key, out int value) => _d.TryGetValue(key, out value);
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        // The same through dictionaries that are only IDictionary<object, V> or IReadOnlyDictionary<object, V>.
        public void PropertyPath_GenericObjectKeyed_ReadAndWriteTypedKeys()
        {
            var h = new Holder();
            var ro = new Dictionary<object, int>();
            int v = 0;
            foreach (object k in Keys()) { h.G[k] = v; ro[k] = v + 100; v++; }
            h.RO = new ReadOnlyObjectKeyed(ro);
            v = 0;
            foreach (object k in Keys())
            {
                string path = "[" + (k is (int, string) ? "(3, x)" : k is DateTime d ? d.ToString("O") : Convert.ToString(k, System.Globalization.CultureInfo.InvariantCulture)) + "]";
                Check.Equal(v, PropertyPath.Get(h, "G" + path), "G" + path);
                Check.Equal(v + 100, PropertyPath.Get(h, "RO" + path), "RO" + path);
                PropertyPath.Set(h, "G" + path, v + 50);
                Check.Equal(v + 50, h.G[k], "set G" + path);
                v++;
            }
            Check.Equal(Keys().Length, h.G.Count, "no keys added");
            h.G[1L] = 7;
            Check.Throws<ArgumentException>(() => PropertyPath.Get(h, "G[1]"));
            Check.Throws<ArgumentException>(() => PropertyPath.Set(h, "G[1]", 3));
            Check.Equal(50, h.G[1], "unchanged");
        }

        public enum Colour { Red, Green }

        private static object[] Keys() => new object[]
        {
            1, 2L, 'c', true, 2.5, 1.5m, Colour.Green, new Guid("0f8fad5b-d9cb-469f-a165-70867728950e"),
            new DateTime(2026, 12, 3, 4, 5, 6, DateTimeKind.Utc), TimeSpan.FromMinutes(90), (3, "x"), "s",
        };

        // A path PropertyDiff wrote for a key that is not a string ("D[1]" for the int 1) did not read back through
        // PropertyPath: "1" looked up the string "1". It names the one key that reads back as the token now.
        public void PropertyDiff_ObjectKeyedPaths_ReadBack()
        {
            var a = new Holder(); var b = new Holder();
            int v = 0;
            foreach (object k in Keys()) { a.D[k] = v; a.H[k] = v; b.D[k] = v + 100; b.H[k] = v + 100; v++; }
            var diffs = PropertyDiff.Compare(a, b);
            Check.Equal(2 * Keys().Length, diffs.Count, "differences");
            foreach (var d in diffs)
            {
                Check.Equal(d.NewValue, PropertyPath.Get(b, d.Path), d.Path);
                Check.True(PropertyPath.TryGet(a, d.Path, out object? old) && Equals(old, d.OldValue), d.Path + " old");
                PropertyPath.Set(a, d.Path, d.NewValue);
            }
            Check.Equal(0, PropertyDiff.Compare(a, b).Count, "applied");
            Check.Equal(a.D.Count, Keys().Length, "no keys added");
            Check.Equal(a.H.Count, Keys().Length, "no keys added to the Hashtable");
        }

        // A token naming two keys (an int 1 and a long 1; since round 288 also the int 1 and the string "1") is an error,
        // and one naming none adds the string key, as before.
        public void PropertyPath_ObjectKeyed_StringFirstAmbiguousIsError()
        {
            var h = new Holder();
            h.D[1] = 10; h.D["1"] = 20;
            Check.Throws<ArgumentException>(() => PropertyPath.Get(h, "D[1]"));
            var g = new Holder();
            g.D[1] = 10; g.D[1L] = 11;
            var ex = Check.Throws<ArgumentException>(() => PropertyPath.Get(g, "D[1]"));
            Check.Equal("path", ex.ParamName, "ParamName");
            Check.False(PropertyPath.TryGet(g, "D[1]", out _), "TryGet");
            g.H[1] = 1; g.H[(short)1] = 2;
            Check.Throws<ArgumentException>(() => PropertyPath.Set(g, "H[1]", 3));
            var e = new Holder();
            e.D[1] = 10;
            PropertyPath.Set(e, "D[zz]", 5);
            Check.Equal(5, e.D["zz"], "a new string key");
            Check.False(PropertyPath.TryGet(e, "D[2]", out _), "no key 2");
            // An enum key is named by its name only: "[1]" is the int 1, not Colour.Green.
            var c = new Holder();
            c.D[1] = 10; c.D[Colour.Green] = 20;
            Check.Equal(10, PropertyPath.Get(c, "D[1]"), "the int");
            Check.Equal(20, PropertyPath.Get(c, "D[Green]"), "the enum");
        }
    }
}
