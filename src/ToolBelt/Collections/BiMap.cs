// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;

namespace ToolBelt.Collections
{
    /// <summary>
    /// A bidirectional one-to-one map: every key maps to a unique value and vice versa, so you can look
    /// up in either direction in O(1). Adding a key or value that already exists throws, preserving the
    /// bijection. Not thread-safe.
    /// </summary>
    public sealed class BiMap<TKey, TValue>
        where TKey : notnull
        where TValue : notnull
    {
        // .NET Framework hashes a double or float NaN by its bits and a decimal by its scale, so equal keys (NaNs with
        // other payloads, 1.0m and 1.00m) fell into separate buckets: one key counted twice. Keys of those types hash
        // by value, and so do such values inside a tuple or an object key; everything else uses the default comparer.
        private static class ValueKeys
        {
            public static IEqualityComparer<TK> For<TK>()
            {
#if NETSTANDARD2_0
                object? c = typeof(TK) == typeof(double) ? DoubleKeys.Instance
                    : typeof(TK) == typeof(float) ? SingleKeys.Instance
                    : typeof(TK) == typeof(decimal) ? DecimalKeys.Instance
                    : typeof(TK) == typeof(double?) ? new NullableKeys<double>(DoubleKeys.Instance)
                    : typeof(TK) == typeof(float?) ? new NullableKeys<float>(SingleKeys.Instance)
                    : typeof(TK) == typeof(decimal?) ? new NullableKeys<decimal>(DecimalKeys.Instance)
                    : IsTuple(typeof(TK)) || (!typeof(TK).IsValueType && !typeof(TK).IsSealed) ? new DeepKeys<TK>()
                    : (object?)null;
                if (c is not null) return (IEqualityComparer<TK>)c;
#endif
                return EqualityComparer<TK>.Default;
            }
#if NETSTANDARD2_0

            private sealed class DoubleKeys : IEqualityComparer<double>
            {
                public static readonly DoubleKeys Instance = new DoubleKeys();
                public bool Equals(double x, double y) => x.Equals(y);
                public int GetHashCode(double v) => double.IsNaN(v) ? -1 : v.GetHashCode();
            }

            private sealed class SingleKeys : IEqualityComparer<float>
            {
                public static readonly SingleKeys Instance = new SingleKeys();
                public bool Equals(float x, float y) => x.Equals(y);
                public int GetHashCode(float v) => float.IsNaN(v) ? -1 : v.GetHashCode();
            }

            private sealed class DecimalKeys : IEqualityComparer<decimal>
            {
                public static readonly DecimalKeys Instance = new DecimalKeys();
                public bool Equals(decimal x, decimal y) => x == y;
                // Not through double: the conversion can round 1.0m and 1.00m-style pairs apart (the Framework's own bug).
                // Dividing by one drops trailing zeros, so equal nonzero decimals have one representation.
                public int GetHashCode(decimal v)
                {
                    if (v == 0) return 0;   // 0m and -0m
                    int[] b = decimal.GetBits(v / 1.000000000000000000000000000000000m);
                    return unchecked(b[0] ^ (b[1] * 31) ^ (b[2] * 961) ^ b[3]);
                }
            }

            private sealed class NullableKeys<TV> : IEqualityComparer<TV?> where TV : struct
            {
                private readonly IEqualityComparer<TV> _inner;
                public NullableKeys(IEqualityComparer<TV> inner) => _inner = inner;
                public bool Equals(TV? x, TV? y) => x.HasValue ? y.HasValue && _inner.Equals(x.Value, y.Value) : !y.HasValue;
                public int GetHashCode(TV? v) => v.HasValue ? _inner.GetHashCode(v.Value) : 0;
            }

            // Tuples (System.ValueTuple and System.Tuple, nested too) and keys of a type that can hold a boxed value
            // (object, an interface, an unsealed class) hashed a NaN inside them by its bits as well: (NaN, 1) and
            // (NaN with another payload, 1) are Equals but counted twice, and SequenceComparer gave them different hashes.
            // Equality stays the default; the hash walks tuples and hashes doubles, floats and decimals by value.
            private sealed class DeepKeys<TV> : IEqualityComparer<TV>
            {
                private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, Func<object, object?>[]?> Members =
                    new System.Collections.Concurrent.ConcurrentDictionary<Type, Func<object, object?>[]?>();

                public bool Equals(TV x, TV y) => EqualityComparer<TV>.Default.Equals(x, y);
                public int GetHashCode(TV v) => Hash(v);

                private static int Hash(object? o)
                {
                    if (o is null) return 0;
                    if (o is double d) return DoubleKeys.Instance.GetHashCode(d);
                    if (o is float f) return SingleKeys.Instance.GetHashCode(f);
                    if (o is decimal m) return DecimalKeys.Instance.GetHashCode(m);
                    Func<object, object?>[]? items = Members.GetOrAdd(o.GetType(), TupleItems);
                    if (items is null) return o.GetHashCode();
                    int h = 17;
                    foreach (Func<object, object?> item in items)
                        h = unchecked(h * 31 + Hash(item(o)));
                    return h;
                }

                // The items of a tuple type, in a fixed order; null for any other type.
                private static Func<object, object?>[]? TupleItems(Type t)
                {
                    if (!IsTuple(t)) return null;
                    var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance;
                    System.Reflection.MemberInfo[] members = t.IsValueType ? t.GetFields(flags) : (System.Reflection.MemberInfo[])t.GetProperties(flags);
                    Array.Sort(members, (a, b) => string.CompareOrdinal(a.Name, b.Name));
                    var items = new Func<object, object?>[members.Length];
                    for (int i = 0; i < members.Length; i++)
                        items[i] = members[i] is System.Reflection.FieldInfo field
                            ? (Func<object, object?>)field.GetValue
                            : ((System.Reflection.PropertyInfo)members[i]).GetValue;
                    return items;
                }
            }

            private static bool IsTuple(Type t)
            {
                if (!t.IsGenericType) return false;
                string? name = t.GetGenericTypeDefinition().FullName;
                return name is not null && (name.StartsWith("System.ValueTuple`", StringComparison.Ordinal)
                    || name.StartsWith("System.Tuple`", StringComparison.Ordinal));
            }
#endif
        }

        // Each side hashes the item a change works on once: when the second side threw, the undo hashed the first side's
        // item again, and a hash that threw then too (a disposed object, or a change refused from inside it) left a
        // one-sided pair, and later one value with two keys.
        private readonly HashOnce<TKey> _keys = new HashOnce<TKey>(ValueKeys.For<TKey>());
        private readonly HashOnce<TValue> _values = new HashOnce<TValue>(ValueKeys.For<TValue>());
        private readonly Dictionary<TKey, TValue> _forward;
        private readonly Dictionary<TValue, TKey> _backward;

        public BiMap()
        {
            _forward = new Dictionary<TKey, TValue>(_keys);
            _backward = new Dictionary<TValue, TKey>(_values);
        }

        // Remembers the hash of the one item pinned (by reference; a value type is hashed each time, as before) and
        // treats it as equal to itself without asking. Once sealed, after a change's lookups, the pinned item is compared
        // by reference alone, so the change itself (inserts, removes and their undo) runs no key's or value's code: an
        // Equals among colliding entries that threw during the second side's remove, and again in the undo, left a
        // one-sided pair (round 235).
        private sealed class HashOnce<T> : IEqualityComparer<T>
        {
            private static readonly bool ByReference = !typeof(T).IsValueType;
            private readonly IEqualityComparer<T> _inner;
            private object? _item;
            private int _hash;
            private bool _hashed;
            private bool _sealed;

            public HashOnce(IEqualityComparer<T> inner) => _inner = inner;

            public void Pin(T item)
            {
                _item = ByReference ? item : null;
                _hashed = false;
                _sealed = false;
            }

            // Pins the stored instance a lookup found in place of the one it was looked up by, keeping the hash: the
            // dictionary matched the entry on that hash, so it is the entry's own.
            public void Repin(T stored)
            {
                if (_item != null) _item = stored;
            }

            public void Seal() => _sealed = _item != null && _hashed;

            // Lifts the seal for a read made from inside a change (a value type's hash that reads the map), which must
            // match an equal copy of the pinned item as any other read would; returns what Reseal puts back.
            public bool Unseal()
            {
                bool was = _sealed;
                _sealed = false;
                return was;
            }

            public void Reseal(bool was) => _sealed = was;

            public void Unpin()
            {
                _item = null;
                _sealed = false;
            }

            private bool IsPinned(T x) => _item != null && ReferenceEquals(x, _item);

            public bool Equals(T? x, T? y)
            {
                if (_sealed && (IsPinned(x!) || IsPinned(y!))) return ReferenceEquals(x, y);
                return (IsPinned(x!) && IsPinned(y!)) || _inner.Equals(x!, y!);
            }

            public int GetHashCode(T obj)
            {
                if (!IsPinned(obj)) return _inner.GetHashCode(obj!);
                if (!_hashed)
                {
                    _hash = _inner.GetHashCode(obj!);
                    _hashed = true;
                }
                return _hash;
            }
        }

        private void Pin(TKey key, TValue value)
        {
            _keys.Pin(key);
            _values.Pin(value);
        }

        private void EndChange()
        {
            _keys.Unpin();
            _values.Unpin();
            _changing = false;
        }

        // Lookups set the mark too, keeping what it held (round 232): an Equals that removed the pair during one left the
        // lookup holding the removed slot (TryGetByKey returned true with a null value, the map empty). A lookup made
        // from inside a change lifts the seal while it runs: sealed, it missed an equal copy of the pinned item (round 237).
        private bool Find<TK, TV>(Dictionary<TK, TV> map, TK item, out TV found) where TK : notnull
        {
            bool was = _changing, keys = _keys.Unseal(), values = _values.Unseal();
            _changing = true;
            try { return map.TryGetValue(item, out found!); }
            finally
            {
                _changing = was;
                _keys.Reseal(keys);
                _values.Reseal(values);
            }
        }

        // Set while a change runs a key's or a value's GetHashCode or Equals. A change made from there (re-entrantly)
        // is refused: the outer call went on from what it had looked up, so it overwrote or half undid the inner one (a
        // value's hash that added it under another key left one value with two keys). Reads from there are fine.
        // Lookups set it too, keeping what it held (round 232): an Equals that changed the collection during one left the
        // lookup holding a removed entry (a NullReferenceException, or a hit with the removed value).
        private bool _changing;

        private void ThrowIfChanging()
        {
            if (_changing) throw new InvalidOperationException("A key's GetHashCode or Equals tried to change the collection while it was being changed or searched.");
        }

        private void BeginChange()
        {
            ThrowIfChanging();
            _changing = true;
        }

        public int Count => _forward.Count;

        public IReadOnlyCollection<TKey> Keys => _forward.Keys;

        /// <summary>The values, in the same order as <see cref="Keys"/> (the i-th value is the i-th key's).</summary>
        public IReadOnlyCollection<TValue> Values => _forward.Values;   // the other map's keys drifted out of step after removals

        /// <summary>Adds a key/value pair. Throws if either side is already present.</summary>
        public void Add(TKey key, TValue value)
        {
            if (key is null) throw new ArgumentNullException(nameof(key));
            if (value is null) throw new ArgumentNullException(nameof(value));
            BeginChange();
            Pin(key, value);
            try { AddCore(key, value); }
            finally { EndChange(); }
        }

        private void AddCore(TKey key, TValue value)
        {
            if (_forward.ContainsKey(key))
                throw new ArgumentException($"Key '{key}' is already present.", nameof(key));
            if (_backward.ContainsKey(value))
                throw new ArgumentException($"Value '{value}' is already present.", nameof(value));

            _keys.Seal();
            _values.Seal();
            _forward[key] = value;
            try { _backward[value] = key; }
            catch { _forward.Remove(key); throw; } // a value whose hash throws must not leave a one-sided pair
        }

        public TValue GetByKey(TKey key)
        {
            if (key is null) throw new ArgumentNullException(nameof(key));
            return Find(_forward, key, out var value) ? value : throw new KeyNotFoundException($"Key '{key}' was not found.");
        }

        public TKey GetByValue(TValue value)
        {
            if (value is null) throw new ArgumentNullException(nameof(value));
            return Find(_backward, value, out var key) ? key : throw new KeyNotFoundException($"Value '{value}' was not found.");
        }

        public bool TryGetByKey(TKey key, out TValue value)
        {
            if (key is null) throw new ArgumentNullException(nameof(key));
            return Find(_forward, key, out value);
        }

        public bool TryGetByValue(TValue value, out TKey key)
        {
            if (value is null) throw new ArgumentNullException(nameof(value));
            return Find(_backward, value, out key);
        }

        public bool ContainsKey(TKey key)
        {
            if (key is null) throw new ArgumentNullException(nameof(key));
            return Find(_forward, key, out _);
        }

        public bool ContainsValue(TValue value)
        {
            if (value is null) throw new ArgumentNullException(nameof(value));
            return Find(_backward, value, out _);
        }

        public bool RemoveByKey(TKey key)
        {
            if (key is null) throw new ArgumentNullException(nameof(key));
            BeginChange();
            _keys.Pin(key);
            try { return RemoveByKeyCore(key); }
            finally { EndChange(); }
        }

        private bool RemoveByKeyCore(TKey key)
        {
            if (!_forward.TryGetValue(key, out var value)) return false;
            _values.Pin(value);
            // The stored key, not the one passed: an undo that put the caller's equal instance back left the two sides
            // holding different instances (round 235).
            if (!_backward.TryGetValue(value, out var stored)) { _forward.Remove(key); return true; }   // sides already apart
            _keys.Repin(stored);
            return RemovePair(stored, value);
        }

        public bool RemoveByValue(TValue value)
        {
            if (value is null) throw new ArgumentNullException(nameof(value));
            BeginChange();
            _values.Pin(value);
            try { return RemoveByValueCore(value); }
            finally { EndChange(); }
        }

        private bool RemoveByValueCore(TValue value)
        {
            if (!_backward.TryGetValue(value, out var key)) return false;
            _keys.Pin(key);
            if (!_forward.TryGetValue(key, out var stored)) { _backward.Remove(value); return true; }   // sides already apart
            _values.Repin(stored);
            return RemovePair(key, stored);
        }

        // Every lookup is done and both stored instances are pinned with their hashes, so neither remove runs a key's or
        // a value's code. The undo stays for a value type (hashed and compared each time) whose code throws: a value whose
        // hash throws on a later call (a disposed object) left a one-sided pair, and that value could never be added again.
        private bool RemovePair(TKey key, TValue value)
        {
            _keys.Seal();
            _values.Seal();
            _backward.Remove(value);
            try { _forward.Remove(key); }
            catch { _backward[value] = key; throw; }
            return true;
        }

        public void Clear()
        {
            ThrowIfChanging();
            _forward.Clear();
            _backward.Clear();
        }
    }
}
