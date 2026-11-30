using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using ToolBelt.Collections;
using ToolBelt.Numerics;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Collections
{
    // Round 230 (collections, fourteenth pass): each regression failed on the code before its fix.
    public sealed class CollectionsReview230Tests
    {
        private static bool OnFramework => System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription
            .StartsWith(".NET Framework", StringComparison.Ordinal);

        // ---------------- A key whose hash changes the collection ----------------

        // A key that runs an action on its fireOn-th GetHashCode after Arm (or its fireOn-th Equals), once.
        private sealed class HookKey
        {
            public readonly string Name;
            private int _fireOn, _calls;
            private Action? _onHash;
            private bool _onEquals;

            public HookKey(string name) { Name = name; }

            public void Arm(int fireOn, Action onHash, bool onEquals = false)
            {
                _calls = 0;
                _fireOn = fireOn;
                _onHash = onHash;
                _onEquals = onEquals;
            }

            private void Tick(bool equals)
            {
                if (_onHash != null && equals == _onEquals && ++_calls == _fireOn)
                {
                    Action a = _onHash;
                    _onHash = null;
                    a();
                }
            }

            public override bool Equals(object? o)
            {
                Tick(equals: true);
                return o is HookKey k && k.Name == Name;
            }

            public override int GetHashCode()
            {
                Tick(equals: false);
                return StringComparer.Ordinal.GetHashCode(Name);
            }

            public override string ToString() => Name;
        }

        // Set(a, 1) whose key set a itself between the lookup and the insert: two list nodes for one map entry (Keys
        // [a, a] with Count 1).
        public void LruCache_SetFromTheKeysHash_IsRefusedAndChangesNothing()
        {
            var cache = new LruCache<HookKey, int>(2);
            var z = new HookKey("z");
            var a = new HookKey("a");
            cache.Set(z, 0);
            a.Arm(2, () => cache.Set(a, 99));
            Check.Throws<InvalidOperationException>(() => cache.Set(a, 1));
            Check.Equal(1, cache.Count);
            Check.Equal("z", string.Join(",", cache.Keys));
            Check.False(cache.ContainsKey(a));
            cache.Set(a, 1);
            Check.Equal("a,z", string.Join(",", cache.Keys));
            Check.True(cache.TryGet(a, out int v));
            Check.Equal(1, v);
        }

        public void OrderedDictionary_AddAndSetFromTheKeysHash_AreRefusedAndChangeNothing()
        {
            var d = new OrderedDictionary<HookKey, int>();
            var z = new HookKey("z");
            var a = new HookKey("a");
            d.Add(z, 0);
            a.Arm(2, () => d.Add(a, 99));
            Check.Throws<InvalidOperationException>(() => d.Add(a, 1));
            Check.Equal(1, d.Count);
            Check.Equal("z", string.Join(",", d.Select(p => p.Key)));

            a.Arm(2, () => d[a] = 99);
            Check.Throws<InvalidOperationException>(() => d[a] = 1);
            Check.Equal(1, d.Count);
            Check.Equal("z", string.Join(",", d.Select(p => p.Key)));

            d[a] = 1;
            Check.Equal("z=0,a=1", string.Join(",", d.Select(p => p.Key + "=" + p.Value)));
        }

        public void OrderedSet_AddFromTheItemsHash_IsRefusedAndChangesNothing()
        {
            var set = new OrderedSet<HookKey>();
            var z = new HookKey("z");
            var a = new HookKey("a");
            set.Add(z);
            a.Arm(2, () => set.Add(a));
            Check.Throws<InvalidOperationException>(() => set.Add(a));
            Check.Equal(1, set.Count);
            Check.Equal("z", string.Join(",", set.ToArray().Select(k => k.Name)));
            Check.True(set.Add(a));
            Check.Equal("z,a", string.Join(",", set.ToArray().Select(k => k.Name)));
        }

        // The inner Add's count was overwritten, but Total kept it.
        public void Counter_AddFromTheItemsHash_IsRefusedAndChangesNothing()
        {
            var counter = new Counter<HookKey>();
            var z = new HookKey("z");
            var a = new HookKey("a");
            counter.Add(z);
            a.Arm(2, () => counter.Add(a, 5));
            Check.Throws<InvalidOperationException>(() => counter.Add(a, 1));
            Check.Equal(1, counter.Count);
            Check.Equal(1L, counter.Total);
            Check.Equal(0, counter[a]);
            counter.Add(a, 2);
            Check.Equal(3L, counter.Total);
            Check.Equal(2, counter[a]);
        }

        // Add: Total 3 while a held [1]. Remove: a value's Equals that removed the whole key had the value taken off
        // Total twice (Total −1).
        public void MultiDictionary_ChangesFromAKeysHashOrAValuesEquals_AreRefusedAndChangeNothing()
        {
            var md = new MultiDictionary<HookKey, HookKey>();
            var z = new HookKey("z");
            var a = new HookKey("a");
            md.Add(z, new HookKey("0"));
            a.Arm(2, () => md.Add(a, new HookKey("2")));
            Check.Throws<InvalidOperationException>(() => md.Add(a, new HookKey("1")));
            Check.Equal(1L, md.Total);
            Check.Equal(1, md.Count);
            Check.Equal(0, md.GetValues(a).Count);

            var v = new HookKey("1");
            md.Add(a, v);
            v.Arm(1, () => md.RemoveAll(a), onEquals: true);
            Check.Throws<InvalidOperationException>(() => md.Remove(a, v));
            Check.Equal(2L, md.Total);
            Check.Equal("1", string.Join(",", md.GetValues(a).Select(k => k.Name)));
            Check.True(md.Remove(a, v));
            Check.Equal(1L, md.Total);
            Check.False(md.ContainsKey(a));
        }

        // A value whose hash added it under another key: one value with two keys, Count 3 for two pairs.
        public void BiMap_AddFromTheValuesHash_IsRefusedAndChangesNothing()
        {
            var map = new BiMap<string, HookKey>();
            map.Add("z", new HookKey("z"));
            var v = new HookKey("v");
            v.Arm(1, () => map.Add("k2", v));   // its first hash: since round 232 it is hashed once per call
            Check.Throws<InvalidOperationException>(() => map.Add("k1", v));
            Check.Equal(1, map.Count);
            Check.False(map.ContainsKey("k1"));
            Check.False(map.ContainsKey("k2"));
            Check.False(map.ContainsValue(v));
            map.Add("k1", v);
            Check.Equal("k1", map.GetByValue(v));
            Check.Equal(2, map.Count);
        }

        // TryGet evicting an expired entry: the key's hash set it afresh, and the eviction then removed the fresh value.
        public void TtlCache_SetFromTheKeysHashDuringEviction_IsRefusedAndLosesNothing()
        {
            long t = 100;
            var cache = new TtlCache<HookKey, int>(TimeSpan.FromTicks(10), () => new DateTimeOffset(t, TimeSpan.Zero));
            var a = new HookKey("a");
            cache.Set(a, 1);
            t = 200;
            a.Arm(2, () => cache.Set(a, 2));
            Check.Throws<InvalidOperationException>(() => cache.TryGet(a, out _));
            Check.False(cache.TryGet(a, out _));
            cache.Set(a, 3);
            Check.True(cache.TryGet(a, out int v));
            Check.Equal(3, v);
            Check.Equal(1, cache.Count);
        }

        private static string Drain(IndexedPriorityQueue<HookKey, int> q)
        {
            var parts = new List<string>();
            while (q.TryDequeueMin(out HookKey k, out int p)) parts.Add(k.Name + ":" + p.ToString(CultureInfo.InvariantCulture));
            return string.Join(",", parts);
        }

        // Enqueue(a, 11) whose hash enqueued b: the heap slot found before it was reused, so p2 was lost and p1 listed twice.
        public void IndexedPriorityQueue_EnqueueFromTheKeysHash_IsRefusedAndLosesNothing()
        {
            var q = new IndexedPriorityQueue<HookKey, int>();
            for (int i = 0; i < 6; i++) q.Enqueue(new HookKey("p" + i), 10 + i);
            var a = new HookKey("a");
            a.Arm(2, () => q.Enqueue(new HookKey("b"), 100));
            Check.Throws<InvalidOperationException>(() => q.Enqueue(a, 11));
            Check.Equal(6, q.Count);
            Check.False(q.Contains(a));
            Check.Equal("p0:10,p1:11,p2:12,p3:13,p4:14,p5:15", Drain(q));
        }

        // TryDequeueMin whose removal hashed the key, which enqueued another: the heap was rebuilt around the stale last slot.
        public void IndexedPriorityQueue_EnqueueFromTheHashOfTheDequeuedKey_IsRefusedAndLosesNothing()
        {
            var q = new IndexedPriorityQueue<HookKey, int>();
            var a = new HookKey("a");
            q.Enqueue(a, 1);
            for (int i = 0; i < 5; i++) q.Enqueue(new HookKey("p" + i), 10 + i);
            a.Arm(1, () => q.Enqueue(new HookKey("b"), 1));
            Check.Throws<InvalidOperationException>(() => q.TryDequeueMin(out _, out _));
            Check.Equal(6, q.Count);
            Check.Equal("a:1,p0:10,p1:11,p2:12,p3:13,p4:14", Drain(q));
        }

        // ---------------- Aggregation.Summarize ----------------

        private static GroupSummary<int> SummaryOf(params double[] values)
            => Aggregation.Summarize(values, _ => 0, v => v).Single();

        private static void SameDouble(double expected, double actual, string message)
            => Check.True(expected == actual && (expected != 0 || BitConverter.DoubleToInt64Bits(expected) == BitConverter.DoubleToInt64Bits(actual))
                || (double.IsNaN(expected) && double.IsNaN(actual)),
                message + ": expected " + expected.ToString("R", CultureInfo.InvariantCulture) + ", got " + actual.ToString("R", CultureInfo.InvariantCulture));

        // The sum was a plain running one ([1e16, 1, −1e16] summed to 0 while its mean was 1/3), and the mean came from a
        // sum scaled to the largest value, where tiny values underflowed ([1e-300, 2e-300, 1e300, −1e300] had a mean of 0).
        public void Summarize_SumAndMean_AreExact()
        {
            GroupSummary<int> s = SummaryOf(1e16, 1, -1e16);
            SameDouble(1, s.Sum, "sum");
            SameDouble(1.0 / 3, s.Mean, "mean");
            SameDouble(0.6, SummaryOf(0.1, 0.2, 0.3).Sum, "0.1 + 0.2 + 0.3");
            s = SummaryOf(1e-300, 2e-300, 1e300, -1e300);
            SameDouble(1e-300 + 2e-300, s.Sum, "tiny sum");   // one rounding of the exact sum
            SameDouble((1e-300 + 2e-300) / 4, s.Mean, "tiny mean");
            SameDouble(double.PositiveInfinity, SummaryOf(1e308, 1e308).Sum, "overflowing sum");
            SameDouble(1e308, SummaryOf(1e308, 1e308).Mean, "mean of an overflowing sum");
            SameDouble(-0.0, SummaryOf(-0.0, -0.0).Sum, "sum of −0s");
            SameDouble(-0.0, SummaryOf(-0.0, -0.0).Mean, "mean of −0s");
            SameDouble(0.0, SummaryOf(-0.0, 0.0).Mean, "mean of ±0");
            SameDouble(0.0, SummaryOf(1, -1).Sum, "cancelling sum");
            SameDouble(double.Epsilon, SummaryOf(double.Epsilon, double.Epsilon, -double.Epsilon).Sum, "subnormal sum");
        }

        // Against RunningStatistics' exact sum and mean (checked against mpmath) over values of mixed size and sign.
        public void Summarize_SumAndMean_MatchRunningStatistics()
        {
            var rng = new Random(230);
            for (int trial = 0; trial < 3000; trial++)
            {
                int n = 1 + rng.Next(12);
                var values = new double[n];
                for (int i = 0; i < n; i++)
                {
                    double m = rng.NextDouble() * 2 - 1;
                    int e = rng.Next(4) switch { 0 => rng.Next(-1074, 1000), 1 => rng.Next(-60, 60), 2 => rng.Next(-1074, -1000), _ => 0 };
                    values[i] = m * Math.Pow(2, e);
                    if (rng.Next(5) == 0 && i > 0) values[i] = -values[rng.Next(i)];
                }
                var reference = new RunningStatistics();
                reference.PushRange(values);
                GroupSummary<int> s = SummaryOf(values);
                string at = "trial " + trial + " [" + string.Join(", ", values.Select(v => v.ToString("R", CultureInfo.InvariantCulture))) + "]";
                SameDouble(reference.Sum == 0 ? s.Sum : reference.Sum, s.Sum, at + " sum");
                if (reference.Sum != 0) SameDouble(reference.Mean, s.Mean, at + " mean");
                Check.True(s.Min <= s.Mean && s.Mean <= s.Max, at + " mean outside [min, max]");
            }
        }

        // ---------------- SamplingPlans.StratifiedFraction ----------------

        // 0.7 of 45 is 31.5, but the double 0.7 is a little under it: 31 came out, while 5 × 0.3 (also a little under)
        // came out as 2. The fraction now reads as written.
        public void StratifiedFraction_RoundsTheFractionAsWritten()
        {
            int[] items = Enumerable.Range(0, 45).ToArray();
            Check.Equal(32, SamplingPlans.StratifiedFraction(items, _ => 0, 0.7, new Random(1)).Count);
            Check.Equal(2, SamplingPlans.StratifiedFraction(items.Take(5), _ => 0, 0.3, new Random(1)).Count);
            foreach (string text in new[] { "0.05", "0.1", "0.15", "0.3", "0.35", "0.45", "0.55", "0.7", "0.85", "0.95", "1" })
            {
                double f = double.Parse(text, CultureInfo.InvariantCulture);
                decimal exact = decimal.Parse(text, CultureInfo.InvariantCulture);
                for (int n = 1; n <= 120; n++)
                {
                    int expected = Math.Min(n, Math.Max(1, (int)Math.Round(n * exact, MidpointRounding.AwayFromZero)));
                    int got = SamplingPlans.StratifiedFraction(Enumerable.Range(0, n), _ => 0, f, new Random(n)).Count;
                    Check.Equal(expected, got, text + " of " + n);
                }
            }
        }

        // ---------------- DataTableLite ----------------

        // IndexOf's "column" was reported.
        public void InnerJoin_NullColumn_NamesIt()
        {
            var left = new DataTableLite(new[] { "id" }).AddRow(1);
            var right = new DataTableLite(new[] { "id" }).AddRow(1);
            Check.Equal("leftColumn", Check.Throws<ArgumentNullException>(() => left.InnerJoin(right, null!, "id")).ParamName);
            Check.Equal("rightColumn", Check.Throws<ArgumentNullException>(() => left.InnerJoin(right, "id", null!)).ParamName);
        }

        private static string SortedColumn(params object[] cells)
        {
            var table = new DataTableLite(new[] { "x" });
            foreach (object cell in cells) table.AddRow(cell);
            DataTableLite sorted = table.OrderBy("x");
            var parts = new List<string>();
            for (int i = 0; i < sorted.RowCount; i++)
                parts.Add(Convert.ToString(sorted[i, 0], CultureInfo.InvariantCulture)!);
            return string.Join(",", parts);
        }

        // BigInteger and nint against an int threw "Object must be of type ..." from the default comparer, and on .NET
        // Framework a column of IntPtr alone threw (IntPtr is not IComparable there).
        public void OrderBy_EveryNumberType_ComparesByValue()
        {
            Check.Equal("1,2,3,4,5", SortedColumn(3, new BigInteger(2), (IntPtr)1, (UIntPtr)5, 4L));
            Check.Equal("-12345678901234567890123,1", SortedColumn(1, BigInteger.Parse("-12345678901234567890123", CultureInfo.InvariantCulture)));
            Check.Equal("-3,1,2", SortedColumn((IntPtr)2, (IntPtr)(-3), (IntPtr)1));
            Check.Equal("1,4", SortedColumn((UIntPtr)4, (UIntPtr)1));
#if NET
            Check.Equal("0,1,2.5,3,4", SortedColumn(3, (Half)2.5, (Int128)0, (UInt128)4, 1.0));
            Check.Equal("170141183460469231731687303715884105727,1E+300", SortedColumn(1e300, Int128.MaxValue));
#endif
        }

        // On .NET Framework a tuple cell hashed a NaN inside it by its bits: (NaN, 1) and (NaN with another payload, 1)
        // are Equals but went into two groups and two distinct rows.
        public void DistinctAndGroupBy_TupleCellsWithNaNs_HashByValue()
        {
            double nan2 = BitConverter.Int64BitsToDouble(0x7FF8000000000123);
            var table = new DataTableLite(new[] { "x" })
                .AddRow((double.NaN, 1))
                .AddRow((nan2, 1))
                .AddRow(Tuple.Create(double.NaN, 1.0m))
                .AddRow(Tuple.Create(nan2, 1.00m));
            Check.Equal(2, table.Distinct().RowCount);
            Check.Equal(2, table.GroupBy("x").Count);
        }
    }
}
