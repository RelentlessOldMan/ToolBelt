// ToolBelt drop-in — also copy Intervals/Interval.cs.
using System;
using System.Collections.Generic;

namespace ToolBelt.Intervals
{
    /// <summary>
    /// A map from non-overlapping half-open key ranges to values. Assigning a range splits any ranges it
    /// partially covers, replaces any it fully covers, and coalesces neighbors that end up adjacent with an
    /// equal value. After any sequence of assignments the map is always a minimal, non-overlapping,
    /// coalesced cover — the invariant that hand-rolled "sorted list of bands" code usually gets wrong at
    /// the seams. Ideal for calibration bands, tier tables and piecewise-constant settings. Set and Remove find
    /// the affected segments by binary search and touch only those and their neighbors; the segments are kept in a
    /// balanced tree by position, so a Set, Remove or TryGet costs O(log n) expected plus the segments it removes,
    /// whatever the order of assignments (a shifted list, then blocks renumbered on every change, were quadratic). If the
    /// key comparison or the value comparer throws, the map is left as it was. Changing the map while enumerating
    /// <see cref="Segments"/> throws InvalidOperationException.
    /// </summary>
    public sealed class RangeMap<TKey, TValue> where TKey : IComparable<TKey>
    {
        private readonly EntryTree _entries = new EntryTree(); // sorted by Start, disjoint, coalesced
        private readonly IEqualityComparer<TValue> _valueComparer;

        private struct Entry
        {
            public TKey Start;
            public TKey End;
            public TValue Value;
        }

        public RangeMap(IEqualityComparer<TValue>? valueComparer = null)
        {
            _valueComparer = valueComparer ?? EqualityComparer<TValue>.Default;
        }

        /// <summary>The current segments in ascending order.</summary>
        public IEnumerable<KeyValuePair<Interval<TKey>, TValue>> Segments
        {
            get
            {
                foreach (var e in _entries)
                    yield return new KeyValuePair<Interval<TKey>, TValue>(new Interval<TKey>(e.Start, e.End), e.Value);
            }
        }

        public int SegmentCount => _entries.Count;

        /// <summary>Assigns <paramref name="value"/> across [start, end). An empty range is a no-op.</summary>
        public void Set(TKey start, TKey end, TValue value)
        {
            CheckNotNaN(start, end);
            if (Cmp(start, end) > 0)
                throw new ArgumentException($"Range start '{start}' must not be greater than end '{end}'.", nameof(start));
            if (Cmp(start, end) == 0) return; // empty

            var entry = new Entry { Start = start, End = end, Value = value };
            int at = Replace(start, end, entry, out int first, out List<Entry> removed, out int added);
            // Only the new segment's neighbors can have become mergeable with it. Both are decided before either merge, and
            // a comparer that throws undoes the replace: the map was left changed but not coalesced.
            bool mergeNext, mergePrev;
            try
            {
                mergeNext = at + 1 < _entries.Count && Mergeable(entry, _entries[at + 1]);
                mergePrev = at > 0 && Mergeable(_entries[at - 1], entry);
            }
            catch
            {
                _entries.RemoveRange(first, added);
                _entries.InsertRange(first, removed);
                throw;
            }
            if (mergeNext)
            {
                entry.End = _entries[at + 1].End;
                _entries[at] = entry;
                _entries.RemoveAt(at + 1);
            }
            if (mergePrev)
            {
                var prev = _entries[at - 1];
                prev.End = entry.End;
                _entries[at - 1] = prev;
                _entries.RemoveAt(at);
            }
        }

        /// <summary>Clears any assignment across [start, end), splitting partially covered ranges.</summary>
        public void Remove(TKey start, TKey end)
        {
            CheckNotNaN(start, end);
            if (Cmp(start, end) > 0)
                throw new ArgumentException($"Range start '{start}' must not be greater than end '{end}'.", nameof(start));
            if (Cmp(start, end) == 0) return;

            Replace(start, end, null, out _, out _, out _);
        }

        // Replaces the segments overlapping [start, end) with the parts of them outside it, plus inserted (if any)
        // between those parts. Returns the index of inserted; first, removed and added describe the change, to undo it.
        // Every comparison is made before the list changes.
        private int Replace(TKey start, TKey end, Entry? inserted, out int first, out List<Entry> removed, out int added)
        {
            // i: first segment ending after start; j: first segment starting at or after end. [i, j) overlap.
            int i = _entries.CountWhile(e => Cmp(e.End, start) <= 0);
            int j = _entries.CountWhile(e => Cmp(e.Start, end) < 0);

            var pieces = new List<Entry>(3);
            if (i < j && Cmp(_entries[i].Start, start) < 0)
                pieces.Add(new Entry { Start = _entries[i].Start, End = start, Value = _entries[i].Value });
            int at = i + pieces.Count;
            if (inserted.HasValue) pieces.Add(inserted.Value);
            if (i < j && Cmp(_entries[j - 1].End, end) > 0)
                pieces.Add(new Entry { Start = end, End = _entries[j - 1].End, Value = _entries[j - 1].Value });

            removed = _entries.GetRange(i, j - i);
            _entries.RemoveRange(i, j - i);
            _entries.InsertRange(i, pieces);
            first = i;
            added = pieces.Count;
            return at;
        }

        /// <summary>Gets the value assigned at <paramref name="key"/>, if any.</summary>
        public bool TryGet(TKey key, out TValue value)
        {
            // The last segment whose Start <= key.
            int found = _entries.CountWhile(e => Cmp(e.Start, key) <= 0) - 1;
            if (found >= 0 && Cmp(key, _entries[found].End) < 0)
            {
                value = _entries[found].Value;
                return true;
            }
            value = default!;
            return false;
        }

        public bool ContainsKey(TKey key) => TryGet(key, out _);

        // An indexed list kept as an AVL tree ordered by position, each node holding its subtree's size and height, so
        // reading, inserting or removing at an index costs O(log n) whatever the keys: the height stays below 1.45 log2 n,
        // so the recursion in Split and Join stays shallow. Blocks of 256 entries renumbered on every change made n changes
        // cost O(n^2 / 256), and a treap whose priorities came from a fixed sequence could be chained n deep by keys chosen
        // to follow that sequence (quadratic, then a stack overflow).
        private sealed class EntryTree : IEnumerable<Entry>
        {
            private sealed class Node
            {
                public Entry Value;
                public int Size = 1, Height = 1;
                public Node? Left, Right;

                public Node(Entry value) => Value = value;
            }

            private Node? _root;
            private int _version; // bumped by every change so an enumerator can detect one (wraps: a checked build threw at 2^31)

            public int Count => Size(_root);

            public Entry this[int index]
            {
                get => Find(index).Value;
                set { Find(index).Value = value; unchecked { _version++; } }
            }

            private Node Find(int index)
            {
                if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
                Node n = _root!;
                while (true)
                {
                    int left = Size(n.Left);
                    if (index < left) n = n.Left!;
                    else if (index == left) return n;
                    else
                    {
                        index -= left + 1;
                        n = n.Right!;
                    }
                }
            }

            // The number of leading entries before holds for, found down one path of the tree: before must hold for a
            // prefix of the entries and not after it (a binary search by index read O(log n) nodes per step).
            public int CountWhile(Func<Entry, bool> before)
            {
                int count = 0;
                for (Node? n = _root; n != null;)
                {
                    if (before(n.Value))
                    {
                        count += Size(n.Left) + 1;
                        n = n.Right;
                    }
                    else n = n.Left;
                }
                return count;
            }

            public List<Entry> GetRange(int index, int count)
            {
                if (index < 0 || count < 0 || count > Count - index) throw new ArgumentOutOfRangeException(nameof(index));
                var result = new List<Entry>(count);
                for (int k = 0; k < count; k++) result.Add(Find(index + k).Value);
                return result;
            }

            public void InsertRange(int index, List<Entry> items)
            {
                if (items.Count == 0) return;
                if ((uint)index > (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
                Split(_root, index, out Node? left, out Node? right);
                foreach (Entry e in items) left = Join(left, new Node(e), null);
                _root = Merge(left, right);
                unchecked { _version++; }
            }

            public void RemoveAt(int index) => RemoveRange(index, 1);

            public void RemoveRange(int index, int count)
            {
                if (count == 0) return;
                if (index < 0 || count < 0 || count > Count - index) throw new ArgumentOutOfRangeException(nameof(index));
                Split(_root, index, out Node? left, out Node? rest);
                Split(rest, count, out _, out Node? right);
                _root = Merge(left, right);
                unchecked { _version++; }
            }

            private static int Size(Node? n) => n == null ? 0 : n.Size;

            private static int Height(Node? n) => n == null ? 0 : n.Height;

            private static Node Update(Node n)
            {
                n.Size = 1 + Size(n.Left) + Size(n.Right);
                n.Height = 1 + Math.Max(Height(n.Left), Height(n.Right));
                return n;
            }

            private static Node Make(Node? left, Node middle, Node? right)
            {
                middle.Left = left;
                middle.Right = right;
                return Update(middle);
            }

            private static Node RotateLeft(Node n)
            {
                Node r = n.Right!;
                n.Right = r.Left;
                r.Left = Update(n);
                return Update(r);
            }

            private static Node RotateRight(Node n)
            {
                Node l = n.Left!;
                n.Left = l.Right;
                l.Right = Update(n);
                return Update(l);
            }

            // left's nodes, then middle, then right's, balanced: the taller side is walked down its inner spine to a
            // subtree as tall as the other side, joined there and rebalanced on the way back (Blelloch, Ferizovic and Sun,
            // "Just Join for Parallel Ordered Sets"). Costs O(|height difference| + 1).
            private static Node Join(Node? left, Node middle, Node? right)
            {
                if (Height(left) > Height(right) + 1) return JoinRight(left!, middle, right);
                if (Height(right) > Height(left) + 1) return JoinLeft(left, middle, right!);
                return Make(left, middle, right);
            }

            // left is more than one taller than right.
            private static Node JoinRight(Node left, Node middle, Node? right)
            {
                Node? inner = left.Right;
                if (Height(inner) <= Height(right) + 1)
                {
                    Node joined = Make(inner, middle, right);
                    if (Height(joined) <= Height(left.Left) + 1) return Make(left.Left, left, joined);
                    left.Right = RotateRight(joined);
                    return RotateLeft(Update(left));
                }
                left.Right = JoinRight(inner!, middle, right);
                Update(left);
                return Height(left.Right) <= Height(left.Left) + 1 ? left : RotateLeft(left);
            }

            // right is more than one taller than left.
            private static Node JoinLeft(Node? left, Node middle, Node right)
            {
                Node? inner = right.Left;
                if (Height(inner) <= Height(left) + 1)
                {
                    Node joined = Make(left, middle, inner);
                    if (Height(joined) <= Height(right.Right) + 1) return Make(joined, right, right.Right);
                    right.Left = RotateLeft(joined);
                    return RotateRight(Update(right));
                }
                right.Left = JoinLeft(left, middle, inner!);
                Update(right);
                return Height(right.Left) <= Height(right.Right) + 1 ? right : RotateRight(right);
            }

            // The first k nodes of n into left, the rest into right.
            private static void Split(Node? n, int k, out Node? left, out Node? right)
            {
                if (n == null)
                {
                    left = right = null;
                    return;
                }
                Node? l = n.Left, r = n.Right;
                if (Size(l) < k)
                {
                    Split(r, k - Size(l) - 1, out Node? rest, out right);
                    left = Join(l, n, rest);
                }
                else
                {
                    Split(l, k, out left, out Node? rest);
                    right = Join(rest, n, r);
                }
            }

            // a's nodes then b's.
            private static Node? Merge(Node? a, Node? b)
            {
                if (a == null) return b;
                if (b == null) return a;
                Split(a, a.Size - 1, out Node? rest, out Node? last);
                return Join(rest, last!, b);
            }

            public IEnumerator<Entry> GetEnumerator()
            {
                int version = _version;
                var stack = new Stack<Node>();
                Node? n = _root;
                while (n != null || stack.Count > 0)
                {
                    for (; n != null; n = n.Left) stack.Push(n);
                    n = stack.Pop();
                    yield return n.Value;
                    if (version != _version) throw new InvalidOperationException("The map was changed while its segments were enumerated.");
                    n = n.Right;
                }
            }

            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        }

        // True when segment a ends where b starts and they hold equal values.
        private bool Mergeable(Entry a, Entry b) => Cmp(a.End, b.Start) == 0 && _valueComparer.Equals(a.Value, b.Value);

        private static int Cmp(TKey a, TKey b) => Interval<TKey>.Compare(a, b);

        // NaN sorts below every number: a range from NaN covered everything below its end.
        private static void CheckNotNaN(TKey start, TKey end)
        {
            if (Interval<TKey>.IsNaN(start)) throw new ArgumentException("Range start must not be NaN.", nameof(start));
            if (Interval<TKey>.IsNaN(end)) throw new ArgumentException("Range end must not be NaN.", nameof(end));
        }
    }
}
