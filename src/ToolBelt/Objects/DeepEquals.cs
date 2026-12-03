// ToolBelt drop-in — also copy Objects/ObjectMembers.cs.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;

namespace ToolBelt.Objects
{
    /// <summary>Options controlling structural equality and diffing.</summary>
    public sealed class ObjectComparisonOptions
    {
        /// <summary>Absolute tolerance for comparing two <see cref="double"/> or two <see cref="float"/> values, and the
        /// components of two System.Numerics vectors (Vector2, Vector3, Vector4, Vector&lt;float&gt; and Vector&lt;double&gt;) or
        /// Complex values, which compare by component even at 0 (a NaN component equals a NaN on every framework) (Matrix4x4, Matrix3x2 and Quaternion compare by their
        /// float fields, not their computed properties): the exact difference must be at most this. Default 0 (exact); an infinity accepts any two values but NaN and a number.
        /// Values of different types are never equal (a double and a float included), and decimals compare exactly.</summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is negative or NaN.</exception>
        public double FloatTolerance
        {
            get => _floatTolerance;
            // A NaN or negative tolerance meant exact, unsaid.
            set => _floatTolerance = value >= 0 ? value
                : throw new ArgumentOutOfRangeException(nameof(value), value, "The tolerance must be zero or more.");
        }

        private double _floatTolerance;

        /// <summary>Also compare public instance fields, not just properties. Default false.</summary>
        public bool IncludeFields { get; set; }
    }

    /// <summary>
    /// Structural (deep) equality over object graphs: descends public properties (optionally fields),
    /// compares collections and dictionaries by content, handles reference cycles, and supports a
    /// floating-point tolerance. The twin of a deep cloner — clone an object, assert deep-equal, mutate one
    /// member, assert not-equal, and the two features validate each other.
    /// <para>
    /// Sets (<see cref="ISet{T}"/>) compare as sets, using the first set's element comparer; multi-dimensional arrays
    /// must have the same shape; a struct's public fields are always compared, since many structs keep their value there
    /// (Quaternion, Matrix4x4, value tuples), and a struct with no readable members compares with its own Equals, as does a
    /// class with none that overrides Equals (one with only private state). A StringBuilder compares by its text and a
    /// Regex by its type, pattern, options and timeout. A
    /// <see cref="System.IO.FileSystemInfo"/> compares by type and full path (its Root, Parent and Directory getters
    /// return a new object every call, which no cycle check can end).
    /// Dictionaries are equal when each holds every key of the other, whichever argument comes first. A chain of getters
    /// that make a new object on every read (a struct's Perpendicular, a class's Reciprocal, a Ping whose Next is a new
    /// Pong whose Next is a new Ping) never meets the same object twice, so the walk follows such a chain only until its
    /// types have repeated three times along the path (or 4,096 made objects have been followed below its first), and
    /// assumes equal beyond. A pair first reached past such a chain is compared again if a shorter path reaches it. A getter whose value is not a leaf is
    /// called twice, and a lazy sequence (one with no count) enumerated twice, to tell made objects from stored ones.
    /// The walk uses an explicit stack, so a deep graph (a long linked list) cannot overflow the call stack. A property
    /// getter that throws propagates its own exception. A dictionary that implements only the generic interfaces
    /// (ExpandoObject) compares by key, as any dictionary does. Tasks, Lazy values, streams, wait handles, threads and
    /// delegates are compared with their own Equals, never read. A graph of more than 2,097,152 objects, or a lazy
    /// sequence of more than 4,194,304 items, throws <see cref="InvalidOperationException"/>: either is most likely
    /// built without end.
    /// </para>
    /// </summary>
    public static class DeepEquals
    {
        public static bool Equals(object? a, object? b, ObjectComparisonOptions? options = null)
        {
            var opt = options ?? new ObjectComparisonOptions();
            // Pairs already taken up are assumed equal: any difference reachable from them is found through their
            // first visit. That also ends cycles, through objects and collections alike.
            var seen = new Dictionary<(object, object), int>(ObjectMembers.ReferencePairComparer.Instance);
            var snapshots = new Dictionary<object, object>(ObjectMembers.ReferenceComparer.Instance);
            // Trail: what the path to the pair followed (ObjectMembers.Trail), to end chains of made objects.
            var work = new Stack<(object? A, object? B, ObjectMembers.Trail Trail)>();
            work.Push((a, b, ObjectMembers.Trail.Start));
            while (work.Count > 0)
            {
                var (x, y, trail) = work.Pop();
                if (!Step(x, y, trail, opt, seen, snapshots, work)) return false;
            }
            return true;
        }

        // Compares what can be decided at this pair and pushes the child pairs; false on a difference.
        private static bool Step(object? a, object? b, ObjectMembers.Trail trail, ObjectComparisonOptions opt,
            Dictionary<(object, object), int> seen, Dictionary<object, object> snapshots, Stack<(object?, object?, ObjectMembers.Trail)> work)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a is null || b is null) return false;
            if (trail.TooDeep) return true;
            a = ObjectMembers.Normalize(a, snapshots);
            b = ObjectMembers.Normalize(b, snapshots);
            if (a is null || b is null) return a is null && b is null;

            Type ta = a.GetType(), tb = b.GetType();
            if (ObjectMembers.IsLeaf(ta) || ObjectMembers.IsLeaf(tb))
                return LeafEquals(a, b, opt);

            // Boxes too: a boxed struct can reach itself through an object-typed member.
            if (!trail.TakeUp(seen, (a, b))) return true;
            if (seen.Count > ObjectMembers.MaxObjects) throw ObjectMembers.TooManyObjects();

            if (a is IDictionary da && b is IDictionary db)
            {
                if (da.Count != db.Count) return false;
                foreach (DictionaryEntry entry in da)
                {
                    if (!db.Contains(entry.Key)) return false;
                    { object? bv = db[entry.Key]; work.Push((entry.Value, bv, ObjectMembers.Trail.Pair(trail, entry.Value, ObjectMembers.Origin.Stable, bv, ObjectMembers.Origin.Stable))); }
                }
                // With different key comparers, a's keys can all be found in b while b holds a key a lacks.
                foreach (DictionaryEntry entry in db)
                    if (!da.Contains(entry.Key)) return false;
                return true;
            }

            bool? setsEqual = ObjectMembers.SetEquals(a, b);
            if (setsEqual.HasValue) return setsEqual.Value;
            if (!ObjectMembers.SameArrayShape(a, b)) return false;

            if (a is IEnumerable ea && b is IEnumerable eb)
            {
                var la = ObjectMembers.Items(ea, out ObjectMembers.Origin oa);
                var lb = ObjectMembers.Items(eb, out ObjectMembers.Origin ob);
                if (la.Count != lb.Count) return false;
                for (int i = la.Count - 1; i >= 0; i--)
                    work.Push((la[i], lb[i], ObjectMembers.Trail.Pair(trail, la[i], oa, lb[i], ob)));
                return true;
            }

            if (ta != tb) return false;

            // A struct's public fields are always read: Quaternion and Matrix4x4 keep their value there, and their
            // properties alone (IsIdentity) made every pair of quaternions equal.

            // Matrix4x4's IsIdentity and Translation are computed from its fields; compared exactly, they undid the tolerance.
            bool props = !ObjectMembers.ValueIsFields(ta);
            var ma = new List<(string Name, object? Value, ObjectMembers.Origin Origin)>(ObjectMembers.Read(a, opt.IncludeFields || ta.IsValueType, props));
            var mb = new List<(string Name, object? Value, ObjectMembers.Origin Origin)>(ObjectMembers.Read(b, opt.IncludeFields || ta.IsValueType, props));
            // A class with no readable members was always equal: Money(1) and Money(2), whose Equals says they differ.
            if (ma.Count == 0 && (ta.IsValueType || ObjectMembers.OverridesEquals(ta))) return ObjectMembers.ValueEquals(a, b);
            for (int i = ma.Count - 1; i >= 0; i--)
                work.Push((ma[i].Value, mb[i].Value, ObjectMembers.Trail.Pair(trail, ma[i].Value, ma[i].Origin, mb[i].Value, mb[i].Origin)));
            return true;
        }

        internal static bool LeafEquals(object a, object b, ObjectComparisonOptions opt)
        {
            // FileSystemInfo does not override Equals: two instances for one path were never equal.
            if (a is System.IO.FileSystemInfo fsa && b is System.IO.FileSystemInfo fsb)
                return a.GetType() == b.GetType() && string.Equals(fsa.FullName, fsb.FullName, StringComparison.Ordinal);
            // Neither overrides Equals, and their text is in no property.
            if (a is System.Text.StringBuilder sba && b is System.Text.StringBuilder sbb)
                return string.Equals(sba.ToString(), sbb.ToString(), StringComparison.Ordinal);
            if (a is System.Text.RegularExpressions.Regex ra && b is System.Text.RegularExpressions.Regex rb)
                return a.GetType() == b.GetType() && string.Equals(ra.ToString(), rb.ToString(), StringComparison.Ordinal)
                    && ra.Options == rb.Options && ra.MatchTimeout == rb.MatchTimeout;
            if (opt.FloatTolerance > 0)
            {
                // Equals first: infinities and NaN equal themselves, but their difference is NaN.
                if (a is double da && b is double db) return da.Equals(db) || Within(da, db, opt.FloatTolerance);
                // In double: float.MaxValue - -float.MaxValue overflows a float.
                if (a is float fa && b is float fb) return fa.Equals(fb) || Within(fa, fb, opt.FloatTolerance);
            }
            // Leaves made of floats or doubles take the tolerance by component (they were compared exactly), and compare by
            // each component's Equals without one: .NET Framework's Vector2 and Complex use ==, so NaN differed from NaN.
            if (a.GetType() == b.GetType() && IsNumericsVector(a.GetType()))
            {
                foreach (FieldInfo f in a.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
                    if (!Near((float)f.GetValue(a)!, (float)f.GetValue(b)!, opt)) return false;
                return true;
            }
            if (a.GetType() == b.GetType() && IsGenericVector(a.GetType()))
            {
                Type t = a.GetType();
                int count = (int)t.GetProperty("Count", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
                MethodInfo item = t.GetMethod("get_Item", new[] { typeof(int) })!;
                for (int i = 0; i < count; i++)
                {
                    object[] at = { i };
                    if (!Near(Convert.ToDouble(item.Invoke(a, at)!, System.Globalization.CultureInfo.InvariantCulture),
                              Convert.ToDouble(item.Invoke(b, at)!, System.Globalization.CultureInfo.InvariantCulture), opt)) return false;
                }
                return true;
            }
            if (a is System.Numerics.Complex ca && b is System.Numerics.Complex cb)
                return Near(ca.Real, cb.Real, opt) && Near(ca.Imaginary, cb.Imaginary, opt);
            return ObjectMembers.ValueEquals(a, b);
        }

        private static bool Near(double a, double b, ObjectComparisonOptions opt) => a.Equals(b) || Within(a, b, opt.FloatTolerance);

        // System.Numerics.Vector2, Vector3 and Vector4, whose public fields are floats. Named, not referenced: on
        // netstandard2.0 they come from a package, not the BCL.
        // System.Numerics.Vector<float> and Vector<double>, read by their indexer (their fields are private).
        private static bool IsGenericVector(Type type)
            => type.IsValueType && type.IsGenericType && type.GetGenericTypeDefinition().FullName == "System.Numerics.Vector`1"
            && (type.GetGenericArguments()[0] == typeof(float) || type.GetGenericArguments()[0] == typeof(double));

        private static bool IsNumericsVector(Type type)
            => type.IsValueType && type.Namespace == "System.Numerics" && !type.IsGenericType
            && (type.Name == "Vector2" || type.Name == "Vector3" || type.Name == "Vector4");

        // Whether the exact |a - b| is at most tol. The rounded difference can land on the tolerance from above (1e17 and
        // -3 within 1e17), so a tie is settled by the rounding error, which TwoSum gives exactly.
        private static bool Within(double a, double b, double tol)
        {
            double d = a - b, e = Math.Abs(d);
            if (e != tol || double.IsInfinity(e)) return e <= tol;
            double bb = d - a, err = (a - (d - bb)) + (-b - bb);
            return d > 0 ? err <= 0 : err >= 0;
        }
    }
}
