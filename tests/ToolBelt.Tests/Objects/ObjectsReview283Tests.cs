using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using ToolBelt.Objects;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Objects
{
    // Round 283 (objects, functional, grids, graphs, intervals, thirteenth pass): each failed on the code before its fix.
    public sealed class ObjectsReview283Tests
    {
        // ---------- PropertyDiff: dictionaries with different key comparers ----------

        // A case-insensitive {a: 1} against an ordinal {A: 1} reported [a] removed and never [A] added (a's comparer finds
        // A, so A was skipped); an ordinal {a} against a case-insensitive {A} reported [A] added and never [a] removed. With
        // different comparers, a key pairs only with itself: graded against the same dictionaries both made ordinal.
        public void PropertyDiff_DifferentKeyComparers_ReportsEveryKey()
        {
            string[] pool = { "a", "A", "b", "B", "c", "C" };
            var rng = new Random(2831);
            for (int t = 0; t < 20000; t++)
            {
                bool aIgnore = rng.Next(2) == 0;
                var a = Make(rng, pool, aIgnore);
                var b = Make(rng, pool, !aIgnore);
                var want = Lines(PropertyDiff.Compare(new Dictionary<string, int>(a, StringComparer.Ordinal), new Dictionary<string, int>(b, StringComparer.Ordinal)));
                var got = Lines(PropertyDiff.Compare(a, b));
                Check.Equal(string.Join("; ", want), string.Join("; ", got), $"trial {t}: {Show(a)} ({(aIgnore ? "ignoring case" : "ordinal")}) against {Show(b)}");
                Check.Equal(want.Count == 0, DeepEquals.Equals(a, b), $"trial {t}: DeepEquals agrees");
            }
        }

        // The same comparer on both sides still pairs keys by it.
        public void PropertyDiff_SameIgnoreCaseComparer_PairsAcrossCase()
        {
            var a = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["a"] = 1, ["b"] = 2 };
            var b = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["A"] = 1, ["B"] = 3 };
            var d = PropertyDiff.Compare(a, b);
            Check.Equal(1, d.Count, "one difference");
            Check.Equal(2, d[0].OldValue, "old");
            Check.Equal(3, d[0].NewValue, "new");
        }

        private static Dictionary<string, int> Make(Random rng, string[] pool, bool ignoreCase)
        {
            var d = new Dictionary<string, int>(ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            for (int n = rng.Next(5); n > 0; n--)
            {
                string k = pool[rng.Next(pool.Length)];
                if (!d.ContainsKey(k)) d[k] = rng.Next(2);
            }
            return d;
        }

        private static List<string> Lines(IReadOnlyList<Difference> diffs) =>
            diffs.Select(x => x.Path + "|" + (x.OldValue ?? "none") + "|" + (x.NewValue ?? "none")).OrderBy(x => x, StringComparer.Ordinal).ToList();

        private static string Show(Dictionary<string, int> d) => "{" + string.Join(", ", d.Select(kv => kv.Key + ": " + kv.Value)) + "}";

        // ---------- TypeUtils.TryConvert: text to DateTimeOffset ----------

        // Text with no offset took the machine's local offset, so the same text named a different instant on each machine.
        // It reads as UTC now; text with an offset keeps it.
        public void TryConvert_DateTimeOffsetTextWithoutOffset_IsUtc()
        {
            foreach (string text in new[] { "2020-01-02T03:04:05", "2020-01-02 03:04:05.1234567", "2020-06-15", "1999-12-31T23:59:59.9999999" })
            {
                Check.True(TypeUtils.TryConvert(text, typeof(DateTimeOffset), out object? r), text);
                var dto = (DateTimeOffset)r!;
                Check.Equal(TimeSpan.Zero, dto.Offset, text + " offset");
                Check.Equal(DateTime.Parse(text, System.Globalization.CultureInfo.InvariantCulture).Ticks, dto.Ticks, text + " clock time");
            }
            Check.True(TypeUtils.TryConvert("2020-01-02T03:04:05+05:30", typeof(DateTimeOffset?), out object? off), "with an offset");
            Check.Equal(new DateTimeOffset(2020, 1, 2, 3, 4, 5, new TimeSpan(5, 30, 0)), off, "offset kept");
            Check.True(TypeUtils.TryConvert("2020-01-02T03:04:05Z", typeof(DateTimeOffset), out object? z), "Z");
            Check.Equal(new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero), z, "Z kept");
        }

        // ---------- PropertyPath.Set: a read-only list ----------

        public sealed class Holder
        {
            public IList<int> Items { get; set; } = new ReadOnlyCollection<int>(new[] { 1, 2, 3 });
            public IList<int> Fixed { get; set; } = Array.AsReadOnly(new[] { 4 });
            public object Wrapped { get; set; } = new List<int> { 5 }.AsReadOnly();
            public int[] Plain { get; set; } = { 1, 2 };
        }

        // Writing to a read-only list threw a bare NotSupportedException naming no segment, where a read-only dictionary
        // throws ArgumentException naming the segment and path.
        public void PropertyPath_ReadOnlyList_ThrowsNamingSegment()
        {
            var h = new Holder();
            foreach (string path in new[] { "Items[1]", "Fixed[0]", "Wrapped[0]" })
            {
                var ex = Check.Throws<ArgumentException>(() => PropertyPath.Set(h, path, 9), path);
                Check.Equal("path", ex.ParamName, path + " ParamName");
                Check.True(ex.Message.Contains(path.Substring(path.IndexOf('['))) && ex.Message.Contains(path), path + ": " + ex.Message);
            }
            Check.Equal(2, h.Items[1], "unchanged");
            PropertyPath.Set(h, "Plain[1]", 7);
            Check.Equal(7, h.Plain[1], "a writable array still writes");
        }
    }
}
