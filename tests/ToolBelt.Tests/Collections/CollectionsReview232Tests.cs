using System;
using System.Linq;
using ToolBelt.Collections;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Collections
{
    // Round 232 (collections, fifteenth pass): each regression failed on the code before its fix, but the guards.
    public sealed class CollectionsReview232Tests
    {
        // A key that runs an action once, on its n-th GetHashCode or its n-th Equals after it is armed. Keys with one name
        // are equal; the hash is the name's first character unless given.
        private sealed class Hook
        {
            public readonly string Name;
            private readonly int _hash;
            private int _hashCalls, _hashOn, _equalsCalls, _equalsOn;
            private Action? _onHash, _onEquals;

            public Hook(string name, int hash = -1)
            {
                Name = name;
                _hash = hash < 0 ? name[0] : hash;
            }

            public void OnHash(int call, Action action)
            {
                _hashCalls = 0;
                _hashOn = call;
                _onHash = action;
            }

            public void OnEquals(int call, Action action)
            {
                _equalsCalls = 0;
                _equalsOn = call;
                _onEquals = action;
            }

            public void Disarm()
            {
                _onHash = null;
                _onEquals = null;
            }

            public override int GetHashCode()
            {
                if (_onHash != null && ++_hashCalls == _hashOn)
                {
                    Action a = _onHash;
                    _onHash = null;
                    a();
                }
                return _hash;
            }

            public override bool Equals(object? obj)
            {
                if (_onEquals != null && ++_equalsCalls == _equalsOn)
                {
                    Action a = _onEquals;
                    _onEquals = null;
                    a();
                }
                return obj is Hook h && h.Name == Name;
            }

            public override string ToString() => Name;
        }

        private static Action Disposed => () => throw new ObjectDisposedException("key");

        // ---------------- Changes from a lookup's Equals ----------------

        // TryGet moves the entry it finds; a stored key's Equals that evicted it first had TryGet move a node no longer on
        // the list: ArgumentNullException for a "node" the caller never passed.
        public void LruCache_TryGetWhoseEqualsEvictsTheEntry_IsRefused()
        {
            var cache = new LruCache<Hook, int>(1);
            var a = new Hook("a");
            cache.Set(a, 1);
            a.OnEquals(1, () => cache.Set(new Hook("b"), 2));
            Check.Throws<InvalidOperationException>(() => cache.TryGet(new Hook("a"), out _));
            Check.Equal(1, cache.Count);
            Check.Equal(a, cache.Keys.Single());
            Check.True(cache.Peek(a, out int v) && v == 1);
        }

        // Peek, the OrderedDictionary indexer and TryGetValue, TryGetPriority, GetValues: a stored key's Equals that removed
        // it left the lookup holding the removed entry, a NullReferenceException.
        public void LruCache_PeekWhoseEqualsRemovesTheEntry_IsRefused()
        {
            var cache = new LruCache<Hook, int>(2);
            var a = new Hook("a");
            cache.Set(a, 1);
            a.OnEquals(1, () => cache.Remove(a));
            Check.Throws<InvalidOperationException>(() => cache.Peek(new Hook("a"), out _));
            Check.True(cache.Peek(a, out int v) && v == 1);
        }

        public void OrderedDictionary_LookupsWhoseEqualsRemoveTheEntry_AreRefused()
        {
            var map = new OrderedDictionary<Hook, int>();
            var a = new Hook("a");
            map.Add(a, 1);
            a.OnEquals(1, () => map.Remove(a));
            Check.Throws<InvalidOperationException>(() => _ = map[new Hook("a")]);
            a.OnEquals(1, () => map.Remove(a));
            Check.Throws<InvalidOperationException>(() => map.TryGetValue(new Hook("a"), out _));
            a.Disarm();
            Check.Equal(1, map.Count);
            Check.Equal(1, map[a]);
        }

        public void IndexedPriorityQueue_TryGetPriorityWhoseEqualsDequeuesTheKey_IsRefused()
        {
            var q = new IndexedPriorityQueue<Hook, int>();
            var a = new Hook("a");
            q.Enqueue(a, 1);
            a.OnEquals(1, () => q.TryDequeueMin(out _, out _));
            Check.Throws<InvalidOperationException>(() => q.TryGetPriority(new Hook("a"), out _));
            Check.Equal(1, q.Count);
            Check.True(q.TryGetPriority(a, out int p) && p == 1);
        }

        public void MultiDictionary_GetValuesWhoseEqualsRemovesTheKey_IsRefused()
        {
            var md = new MultiDictionary<Hook, int>();
            var a = new Hook("a");
            md.Add(a, 1);
            a.OnEquals(1, () => md.RemoveAll(a));
            Check.Throws<InvalidOperationException>(() => md.GetValues(new Hook("a")));
            Check.Equal(1, md.Total);
            Check.Equal(1, md.GetValues(a).Single());
        }

        // The removed slot was read as a live one: 3 while Count and Total were 0.
        public void Counter_IndexerWhoseEqualsRemovesTheKey_IsRefused()
        {
            var c = new Counter<Hook>();
            var a = new Hook("a");
            c.Add(a, 3);
            a.OnEquals(1, () => c.Remove(a, 3));
            Check.Throws<InvalidOperationException>(() => _ = c[new Hook("a")]);
            Check.Equal(3L, c.Total);
            Check.Equal(3, c[a]);
        }

        // A hit with the removed slot's null value, while the map was empty.
        public void BiMap_TryGetByKeyWhoseEqualsRemovesThePair_IsRefused()
        {
            var map = new BiMap<Hook, string>();
            var a = new Hook("a");
            map.Add(a, "x");
            a.OnEquals(1, () => map.RemoveByKey(a));
            Check.Throws<InvalidOperationException>(() => map.TryGetByKey(new Hook("a"), out _));
            Check.Equal(1, map.Count);
            Check.Equal("x", map.GetByKey(a));
        }

        // UpdatePriority looked the key up outside the guard: an Equals that dequeued it gave a NullReferenceException.
        public void IndexedPriorityQueue_UpdatePriorityWhoseEqualsDequeuesTheKey_IsRefused()
        {
            var q = new IndexedPriorityQueue<Hook, int>();
            var a = new Hook("a");
            q.Enqueue(a, 1);
            a.OnEquals(1, () => q.TryDequeueMin(out _, out _));
            Check.Throws<InvalidOperationException>(() => q.UpdatePriority(new Hook("a"), 5));
            Check.Equal(1, q.Count);
            Check.True(q.TryGetPriority(a, out int p) && p == 1);
        }

        // Enqueue's duplicate check ran outside the guard: a colliding key's Equals that enqueued the new key made the insert
        // fail with the dictionary's own duplicate-key ArgumentException (ParamName null), the inner enqueue kept.
        public void IndexedPriorityQueue_EnqueueWhoseDuplicateCheckEnqueuesTheKey_IsRefused()
        {
            var q = new IndexedPriorityQueue<Hook, int>();
            var s = new Hook("s", 7);
            var k = new Hook("k", 7);
            q.Enqueue(s, 1);
            s.OnEquals(1, () => q.Enqueue(k, 2));
            Check.Throws<InvalidOperationException>(() => q.Enqueue(k, 3));
            Check.Equal(1, q.Count);
            Check.False(q.Contains(k));
            q.Enqueue(k, 3);
            Check.True(q.TryGetPriority(k, out int p) && p == 3);
        }

        // ---------------- Undo that hashed again ----------------

        // The new key went in first; when the evicted key's hash threw, the undo hashed the new key again, and when that
        // threw too, the key stayed in the map with no node: Count 2 at capacity 1, and the key failed every call.
        public void LruCache_SetWhoseEvictionAndUndoBothThrow_ChangesNothing()
        {
            var cache = new LruCache<Hook, int>(1);
            var a = new Hook("a");
            var b = new Hook("b");
            cache.Set(a, 1);
            a.OnHash(1, Disposed);
            b.OnHash(3, Disposed);
            Check.Throws<ObjectDisposedException>(() => cache.Set(b, 2));
            b.Disarm();
            Check.Equal(1, cache.Count);
            Check.Equal(a, cache.Keys.Single());
            Check.False(cache.ContainsKey(b));
            Check.True(cache.TryGet(a, out int v) && v == 1);
            cache.Set(b, 2);
            Check.Equal(b, cache.Keys.Single());
        }

        // Guard: an insert that throws after the eviction puts the evicted entry back.
        public void LruCache_SetWhoseInsertThrowsAfterTheEviction_KeepsTheEvictedEntry()
        {
            var cache = new LruCache<Hook, int>(1);
            var a = new Hook("a");
            var b = new Hook("b");
            cache.Set(a, 1);
            b.OnHash(2, Disposed);
            Check.Throws<ObjectDisposedException>(() => cache.Set(b, 2));
            Check.Equal(1, cache.Count);
            Check.Equal(a, cache.Keys.Single());
            Check.True(cache.Peek(a, out int v) && v == 1);
            Check.False(cache.ContainsKey(b));
        }

        // The value's insert threw, and the undo hashed the key again, which threw too: a one-sided pair (ContainsKey true,
        // ContainsValue false), after which a second key could take that value. Each side's item is now hashed once.
        public void BiMap_AddWhoseSecondHashesThrow_AddsThePair()
        {
            var map = new BiMap<Hook, Hook>();
            map.Add(new Hook("z"), new Hook("w"));   // an empty dictionary's lookup hashes nothing
            var k = new Hook("k");
            var v = new Hook("v");
            k.OnHash(3, Disposed);
            v.OnHash(2, Disposed);
            map.Add(k, v);
            k.Disarm();
            v.Disarm();
            Check.Equal(2, map.Count);
            Check.Equal(v, map.GetByKey(k));
            Check.Equal(k, map.GetByValue(v));
            Check.Throws<ArgumentException>(() => map.Add(new Hook("k3"), v));
        }

        // RemoveByKey: the key's second hash threw after the value's side was removed, and the undo's second hash of the
        // value threw too, leaving the key with no value behind it.
        public void BiMap_RemoveByKeyWhoseSecondHashesThrow_RemovesThePair()
        {
            var map = new BiMap<Hook, Hook>();
            var k = new Hook("k");
            var v = new Hook("v");
            map.Add(k, v);
            k.OnHash(2, Disposed);
            v.OnHash(2, Disposed);
            Check.True(map.RemoveByKey(k));
            k.Disarm();
            v.Disarm();
            Check.Equal(0, map.Count);
            Check.False(map.ContainsKey(k));
            Check.False(map.ContainsValue(v));
            map.Add(new Hook("k2"), v);
            Check.Equal(1, map.Count);
        }

        public void BiMap_RemoveByValueWhoseSecondHashesThrow_RemovesThePair()
        {
            var map = new BiMap<Hook, Hook>();
            var k = new Hook("k");
            var v = new Hook("v");
            map.Add(k, v);
            k.OnHash(2, Disposed);
            v.OnHash(2, Disposed);
            Check.True(map.RemoveByValue(v));
            k.Disarm();
            v.Disarm();
            Check.Equal(0, map.Count);
            Check.False(map.ContainsKey(k));
            Check.False(map.ContainsValue(v));
        }
    }
}
