using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ToolBelt.Collections;
using ToolBelt.Intervals;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Collections
{
    // Round 235 (collections, sixteenth pass): each regression failed on the code before its fix. The version counters
    // fail only in the overflow-checked build (scripts/checked-build.sh), where the bare increment threw at 2^31.
    public sealed class CollectionsReview235Tests
    {
        private static void SetVersion(object target, int value)
        {
            FieldInfo field = target.GetType().GetField("_version", BindingFlags.NonPublic | BindingFlags.Instance)!;
            field.SetValue(target, value);
        }

        // ---------------- version counters past int ----------------

        public void BinaryHeap_VersionWrapsInsteadOfThrowing()
        {
            var heap = new BinaryHeap<int>();
            SetVersion(heap, int.MaxValue);
            heap.Push(2);
            heap.Push(1);
            Check.True(heap.TryPop(out int top) && top == 1);
            heap.Clear();
            Check.Equal(0, heap.Count);
        }

        public void TopN_VersionWrapsInsteadOfThrowing()
        {
            var top = new TopN<int>(1);
            SetVersion(top, int.MaxValue);
            top.Add(1);
            top.Add(5);
            Check.Equal(5, top.ToArray().Single());
        }

        // The checked build threw after the node was added, so the queue held a key its heap did not (Count 0,
        // Contains true).
        public void IndexedPriorityQueue_VersionWrapsInsteadOfThrowing()
        {
            var queue = new IndexedPriorityQueue<string, int>();
            SetVersion(queue, int.MaxValue);
            queue.Enqueue("a", 2);
            Check.Equal(1, queue.Count);
            queue.UpdatePriority("a", 1);
            Check.True(queue.TryDequeueMin(out string key, out int priority) && key == "a" && priority == 1);
            Check.True(!queue.Contains("a"));
        }

        public void RangeMap_VersionWrapsInsteadOfThrowing()
        {
            var map = new RangeMap<int, string>();
            object entries = typeof(RangeMap<int, string>).GetField("_entries", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(map)!;
            SetVersion(entries, int.MaxValue);
            map.Set(0, 10, "a");
            map.Set(5, 15, "b");
            map.Remove(0, 3);
            Check.Equal(2, map.Segments.Count());
        }

        // ---------------- BiMap ----------------

        // Equal by name, with an injectable fault on Equals. All share one hash unless given, so every lookup compares.
        private sealed class Item
        {
            public static Func<bool>? Fault;   // consulted on every Equals while set
            public readonly string Name, Tag;
            private readonly int _hash;

            public Item(string name, string tag = "", int hash = 1)
            {
                Name = name;
                Tag = tag;
                _hash = hash;
            }

            public override int GetHashCode() => _hash;

            public override bool Equals(object? obj)
            {
                if (Fault != null && Fault()) throw new InvalidOperationException("fault");
                return obj is Item other && other.Name == Name;
            }

            public override string ToString() => Name + "/" + Tag;
        }

        // Both sides hold the same instances, every key's value maps back to that key, and the counts agree.
        private static string? Inconsistency(BiMap<Item, Item> map)
        {
            var keys = map.Keys.ToList();
            var values = map.Values.ToList();
            if (keys.Count != map.Count || values.Count != map.Count) return "counts";
            for (int i = 0; i < keys.Count; i++)
            {
                if (!map.TryGetByKey(keys[i], out Item v) || !ReferenceEquals(v, values[i])) return $"forward {keys[i]}";
                if (!map.TryGetByValue(values[i], out Item k) || !ReferenceEquals(k, keys[i])) return $"backward {values[i]}";
            }
            return null;
        }

        // The undo put the caller's equal instance back, not the stored one: after a failed RemoveByKey the backward side
        // gave the probe while Keys still listed the stored key.
        public void BiMap_FailedRemove_KeepsTheStoredInstances()
        {
            for (int call = 1; call <= 6; call++)
                foreach (bool byKey in new[] { true, false })
                {
                    var stored = new Item("a", "stored");
                    var value = new Item("v", "stored", 2);
                    var map = new BiMap<Item, Item>();
                    map.Add(stored, value);
                    map.Add(new Item("b", "other"), new Item("w", "other", 2));
                    int calls = 0;
                    Item.Fault = () => ++calls == call;
                    try
                    {
                        if (byKey) map.RemoveByKey(new Item("a", "probe"));
                        else map.RemoveByValue(new Item("v", "probe", 2));
                    }
                    catch (InvalidOperationException) { }
                    finally { Item.Fault = null; }
                    Check.True(Inconsistency(map) == null, $"call {call}, {(byKey ? "by key" : "by value")}: {Inconsistency(map)}");
                    if (map.Count == 2)
                        Check.True(map.Keys.Any(k => ReferenceEquals(k, stored)) && map.Values.Any(v => ReferenceEquals(v, value)),
                            $"call {call}: the stored pair was replaced");
                    else
                        Check.True(!map.ContainsKey(stored) && !map.ContainsValue(value), $"call {call}: half removed");
                }
        }

        // Once its lookups are done a remove runs no key's or value's code: the one Equals is the probe against the stored
        // item. The second side's remove ran the stored item's Equals again, which could throw after the first side was
        // already gone.
        public void BiMap_Remove_RunsEqualsOnlyInItsLookup()
        {
            foreach (bool byKey in new[] { true, false })
            {
                var map = new BiMap<Item, Item>();
                map.Add(new Item("a"), new Item("v", "", 2));
                int calls = 0;
                Item.Fault = () => { calls++; return false; };
                try { Check.True(byKey ? map.RemoveByKey(new Item("a", "probe")) : map.RemoveByValue(new Item("v", "probe", 2))); }
                finally { Item.Fault = null; }
                Check.Equal(1, calls);   // was 2
                Check.Equal(0, map.Count);
            }
        }

        // Colliding entries whose Equals throws now and then: a remove whose second side threw, then threw again in the
        // undo's re-insert, left a one-sided pair (a key gone, its value still mapping to it), after which no key could
        // take that value. Every failed change now leaves the map as it was.
        public void BiMap_IntermittentEqualsFaults_NeverSplitAPair()
        {
            var rng = new Random(2351);
            int bad = 0, faults = 0;
            for (int trial = 0; trial < 300; trial++)
            {
                var map = new BiMap<Item, Item>();
                for (int op = 0; op < 40; op++)
                {
                    int n = rng.Next(8), kind = rng.Next(3);
                    Item.Fault = () => rng.Next(100) < 15;
                    try
                    {
                        if (kind == 0) map.Add(new Item("k" + n, "op" + op), new Item("v" + n, "op" + op, 2));
                        else if (kind == 1) map.RemoveByKey(new Item("k" + n, "probe"));
                        else map.RemoveByValue(new Item("v" + n, "probe", 2));
                    }
                    catch (InvalidOperationException) { faults++; }
                    catch (ArgumentException) { }
                    finally { Item.Fault = null; }
                    if (Inconsistency(map) != null) { bad++; break; }
                }
            }
            Check.True(faults > 100, $"faults {faults}");
            Check.Equal(0, bad);
        }
    }
}
