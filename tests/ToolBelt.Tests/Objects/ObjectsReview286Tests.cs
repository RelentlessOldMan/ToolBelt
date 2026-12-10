using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Linq;
using System.Reflection;
using ToolBelt.Intervals;
using ToolBelt.Objects;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Objects
{
    // Round 286 (objects, functional, grids, graphs, intervals, fifteenth pass): each failed on the code before its fix.
    public sealed class ObjectsReview286Tests
    {
        // ---------- TypeUtils.TryConvert: NULs before trailing white space ----------

        // Text to double and float trimmed any mix of NULs and white space from the end, so "1\0 " converted there while
        // decimal, the integers and the framework's parsers refuse it: they take NULs only after the trailing white space.
        public void TryConvert_NulBeforeTrailingWhiteSpace_IsRefused()
        {
            foreach (Type type in new[] { typeof(double), typeof(float), typeof(decimal), typeof(int), typeof(long) })
            {
                foreach (string text in new[] { "1\0 ", "1\0\t", "1 \0 ", "1\0\0\r\n", "-2.5e1\0 \0" })
                    Check.False(TypeUtils.TryConvert(text, type, out _), type.Name + " " + text.Replace("\0", "\\0"));
                foreach (string text in new[] { "1", "1\0", "1 \0", " 1\t\0\0", "1\n\r \0" })
                {
                    Check.True(TypeUtils.TryConvert(text, type, out object? r), type.Name + " " + text.Replace("\0", "\\0"));
                    Check.Equal(1.0, Convert.ToDouble(r, System.Globalization.CultureInfo.InvariantCulture), type.Name + " " + text.Replace("\0", "\\0"));
                }
            }
        }

        // ---------- TypeUtils.TryConvert: an exponent past 1e9 after a billion leading zeros ----------

        // The exponent was capped at 1e9 before the digits' shift was added, and a billion zeros after the point shift by
        // -1e9, so "0." + 1e9 zeros + "1e1000000500" (10^499, past double's range) read as 0.1. Needs 2 GB for the text.
        public void TryConvert_HugeExponentAfterManyZeros_IsOutOfRange()
        {
            string text;
            try { text = "0." + new string('0', 1_000_000_000) + "1e1000000500"; }
            catch (OutOfMemoryException) { return; } // a 32-bit process cannot hold the text
            Check.False(TypeUtils.TryConvert(text, typeof(double), out object? r), "past the range: " + r);
            text = null!;
            GC.Collect();
        }

        // ---------- RangeMap: keys chosen to follow the tree's balancing ----------

        // Keys in the order of a treap's fixed xorshift priorities, one per Set into a gap, chained the treap n deep: 20,000
        // Sets took 51 s (quadratic) and about 26,000 overflowed the stack. They cost what random keys cost now.
        public void RangeMap_KeysFollowingAPrioritySequence_StayFast()
        {
            double random = Insert(20_000, false, double.MaxValue), bound = 20 * random + 20, chosen = Insert(20_000, true, bound);
            Check.True(chosen < bound, $"20,000 random keys took {random:F1} ms and chosen keys {chosen:F1} ms or more");
        }

        // The same keys on a 256 KB stack, which a chain 12,000 deep overflowed.
        public void RangeMap_KeysFollowingAPrioritySequence_DoNotOverflowASmallStack()
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try { Insert(100_000, true, double.MaxValue); }
                catch (Exception ex) { failure = ex; }
            }, 256 * 1024);
            thread.Start();
            thread.Join();
            if (failure != null) throw failure;
        }

        // The tree behind the map, read by reflection, is an AVL tree after every pattern of change: each node's height and
        // size are right, its children's heights differ by at most one, and the whole is under 1.45 log2(n + 2) high. The
        // timing and stack tests cannot see a tree left a little out of balance.
        public void RangeMap_Tree_StaysBalanced()
        {
            var rng = new Random(2863);
            var patterns = new (string Name, Action<RangeMap<long, int>, int> Change)[]
            {
                ("ascending", (m, k) => m.Set(2L * k, 2L * k + 1, k)),
                ("descending", (m, k) => m.Set(-2L * k, -2L * k + 1, k)),
                ("random", (m, k) => { long a = 2L * rng.Next(1 << 20); m.Set(a, a + 1, k); }),
                ("churn", (m, k) =>
                {
                    long a = rng.Next(1 << 14);
                    if (rng.Next(3) == 0) m.Remove(a, a + rng.Next(1, 40));
                    else m.Set(a, a + rng.Next(1, 4), rng.Next(4));
                }),
                ("split", (m, k) => { if (k % 2 == 0) m.Set(0, 1L << 30, k); else m.Set(rng.Next(1 << 29), (1L << 29) + rng.Next(1 << 29), k); }),
            };
            foreach (var (name, change) in patterns)
            {
                var map = new RangeMap<long, int>();
                for (int k = 0; k < 6000; k++)
                {
                    change(map, k);
                    if (k % 500 == 499) CheckBalanced(map, name + " " + k);
                }
                // And the keys that chained a treap.
                uint seed = 2463534242;
                for (int k = 0; k < 3000; k++)
                {
                    seed ^= seed << 13;
                    seed ^= seed >> 17;
                    seed ^= seed << 5;
                    map.Set((1L << 40) + 2L * seed, (1L << 40) + 2L * seed + 1, k);
                }
                CheckBalanced(map, name + " then chosen keys");
            }
        }

        private static void CheckBalanced(RangeMap<long, int> map, string what)
        {
            const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            object tree = map.GetType().GetField("_entries", Any)!.GetValue(map)!;
            object? root = tree.GetType().GetField("_root", Any)!.GetValue(tree);
            (int Height, int Size) Walk(object? node)
            {
                if (node == null) return (0, 0);
                Type t = node.GetType();
                var (lh, ls) = Walk(t.GetField("Left", Any)!.GetValue(node));
                var (rh, rs) = Walk(t.GetField("Right", Any)!.GetValue(node));
                Check.True(Math.Abs(lh - rh) <= 1, what + ": children's heights " + lh + " and " + rh);
                int height = 1 + Math.Max(lh, rh), size = 1 + ls + rs;
                Check.Equal(height, (int)t.GetField("Height", Any)!.GetValue(node)!, what + ": stored height");
                Check.Equal(size, (int)t.GetField("Size", Any)!.GetValue(node)!, what + ": stored size");
                return (height, size);
            }
            var (h, n) = Walk(root);
            Check.Equal(map.SegmentCount, n, what + ": size");
            Check.True(h <= 1.45 * Math.Log(n + 2, 2), what + ": height " + h + " for " + n);
        }

        // The best of three runs of n Sets into gaps, keys following the treap's priorities or random; then half are
        // removed and every key read back. A run is cut off once it passes stop.
        private static double Insert(int n, bool chosen, double stop)
        {
            double best = double.MaxValue;
            for (int run = 0; run < 3 && best >= stop; run++)
            {
                var keys = new long[n];
                uint seed = 2463534242;
                var rng = new Random(2862 + run);
                for (int k = 0; k < n; k++)
                {
                    seed ^= seed << 13;
                    seed ^= seed >> 17;
                    seed ^= seed << 5;
                    keys[k] = chosen ? 2L * seed : 2L * (uint)rng.Next();
                }
                var map = new RangeMap<long, int>();
                var watch = Stopwatch.StartNew();
                bool cut = false;
                for (int k = 0; k < n && !cut; k++)
                {
                    map.Set(keys[k], keys[k] + 1, k);
                    cut = (k & 255) == 0 && watch.Elapsed.TotalMilliseconds >= stop;
                }
                watch.Stop();
                best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
                if (cut) continue;
                int distinct = keys.Distinct().Count();
                Check.Equal(distinct, map.SegmentCount, "segments");
                for (int k = 0; k < n; k += 2) map.Remove(keys[k], keys[k] + 1);
                var removed = new HashSet<long>();
                for (int k = 0; k < n; k += 2) removed.Add(keys[k]);
                for (int k = 0; k < n; k++)
                    Check.Equal(!removed.Contains(keys[k]), map.TryGet(keys[k], out _), "key " + k);
                Check.Equal(distinct - removed.Count, map.SegmentCount, "after removing");
            }
            return best;
        }

        // ---------- RangeMap: n changes cost O(n^2 / 256) ----------

        // The segments were kept in blocks of 256 to 512 whose starts were renumbered, and whose neighbours were rejoined,
        // on every change, so n changes cost O(n^2 / 256): 300,000 descending inserts took 6 s on .NET Framework. The time
        // for 32 times as many changes is judged against the time for the few (the best of three runs each, so the
        // machine's load cancels): about 47 times for O(n log n) here, and over 150 times for the old cost.
        public void RangeMap_ManyChanges_AreNotQuadratic()
        {
            // 32 times the changes: n log n is about 45 times the time, quadratic 1,024; 250 leaves room for load between the two.
            double small = Best(12_500, double.MaxValue), bound = 250 * small, large = Best(400_000, bound);
            Check.True(large < bound, $"12,500 changes took {small:F1} ms and 400,000 took {large:F1} ms or more");
        }

        // The best of three runs of n descending Sets and n / 2 Removes; a run is cut off once it passes stop.
        private static double Best(int n, double stop)
        {
            double best = double.MaxValue;
            for (int run = 0; run < 3 && best >= stop; run++)
            {
                var map = new RangeMap<int, int>();
                var watch = Stopwatch.StartNew();
                bool cut = false;
                for (int i = n - 1; i >= 0 && !cut; i--)
                {
                    map.Set(4 * i, 4 * i + 3, i);
                    cut = (i & 1023) == 0 && watch.Elapsed.TotalMilliseconds >= stop;
                }
                for (int i = 0; i < n && !cut; i += 2)
                {
                    map.Remove(4 * i + 1, 4 * i + 2);
                    cut = (i & 1022) == 0 && watch.Elapsed.TotalMilliseconds >= stop;
                }
                watch.Stop();
                if (!cut) Check.Equal(n + n / 2 + n % 2, map.SegmentCount, "segments");
                best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
            }
            return best;
        }

        // The tree behind the map against a model: random Sets and Removes over 2,000 keys, with few values so segments
        // coalesce, checked against last-write-wins at every key and as a minimal cover.
        public void RangeMap_RandomSetsAndRemoves_MatchAModel()
        {
            var rng = new Random(2861);
            const int D = 2000;
            for (int trial = 0; trial < 6; trial++)
            {
                var map = new RangeMap<int, int>();
                var model = new int?[D];
                for (int op = 0; op < 6000; op++)
                {
                    int s = rng.Next(D), e = Math.Min(D, s + (rng.Next(4) == 0 ? rng.Next(D) : rng.Next(1, 20)));
                    if (rng.Next(3) == 0)
                    {
                        map.Remove(s, e);
                        for (int k = s; k < e; k++) model[k] = null;
                    }
                    else
                    {
                        int v = rng.Next(3);
                        map.Set(s, e, v);
                        for (int k = s; k < e; k++) model[k] = v;
                    }
                    if (op % 1000 == 999) Compare(map, model, trial + " " + op);
                }
                Compare(map, model, trial + " end");
            }
        }

        private static void Compare(RangeMap<int, int> map, int?[] model, string what)
        {
            for (int k = 0; k < model.Length; k++)
            {
                bool hit = map.TryGet(k, out int got);
                Check.Equal(model[k].HasValue, hit, what + ": presence at " + k);
                if (hit) Check.Equal(model[k]!.Value, got, what + ": value at " + k);
            }
            // The model's runs of one value are the segments, in order.
            var runs = new List<(int Start, int End, int Value)>();
            for (int k = 0; k < model.Length;)
            {
                if (!model[k].HasValue) { k++; continue; }
                int start = k, v = model[k]!.Value;
                while (k < model.Length && model[k] == v) k++;
                runs.Add((start, k, v));
            }
            var segs = map.Segments.ToList();
            Check.Equal(runs.Count, map.SegmentCount, what + ": count");
            Check.Equal(runs.Count, segs.Count, what + ": segments");
            for (int i = 0; i < runs.Count; i++)
                Check.True(segs[i].Key.Start == runs[i].Start && segs[i].Key.End == runs[i].End && segs[i].Value == runs[i].Value, what + ": segment " + i);
        }

        // Changing the map while its segments are enumerated still throws, wherever the enumeration has reached.
        public void RangeMap_ChangeWhileEnumerating_Throws()
        {
            var map = new RangeMap<int, int>();
            for (int i = 0; i < 1000; i++) map.Set(2 * i, 2 * i + 1, i);
            foreach (int stop in new[] { 0, 1, 500, 998 })
            {
                int seen = 0;
                Check.Throws<InvalidOperationException>(() =>
                {
                    foreach (var seg in map.Segments)
                        if (seen++ == stop) map.Set(10_000 + 2 * stop, 10_001 + 2 * stop, 0);
                }, "stop " + stop);
            }
            Check.Equal(1004, map.SegmentCount);
        }
    }
}
