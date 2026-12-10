using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using ToolBelt.IO;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.IO
{
    /// <summary>Regressions from review round 327 (IO, twenty-eighth pass): each test failed before its fix.</summary>
    public sealed class IOReview327Tests
    {
        private static object? Query(FileChangeCoalescer co, string method, params object[] args) =>
            typeof(FileChangeCoalescer).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(co, args);

        private static string All(FileChangeCoalescer co) => string.Join(" | ", co.TakeAll());

        private static string Sorted(IReadOnlyList<FileChange> batch) =>
            string.Join(" | ", batch.Select(c => c.ToString()).OrderBy(x => x, StringComparer.Ordinal));

        // Round 326 undid a held Deleted applied early by a query, but not one that landed on a pending rename: that
        // deletion also reports the rename's old name gone, and the record of it was thrown away. So reading PendingCount
        // between Windows' "Deleted a; Renamed a -> A" turned "Renamed c -> A" into "Deleted c; Created A".
        public void Coalescer_QueryBetweenTheHalves_OnAPendingRename_KeepsTheRename()
        {
            foreach (bool edited in new[] { false, true })
            foreach (string between in new[] { "none", "PendingCount", "IsPending", "IsRenameSource", "PendingRenameSources", "PendingPresence" })
            {
                var t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                var co = new FileChangeCoalescer(ignoreCase: true);
                co.Add(new FileChange(FileChangeKind.Renamed, "a", "c"), t = t.AddSeconds(1));
                if (edited) co.Add(new FileChange(FileChangeKind.Changed, "a"), t = t.AddSeconds(1));
                co.Add(new FileChange(FileChangeKind.Deleted, "a"), t = t.AddSeconds(1));
                if (between == "PendingCount") _ = co.PendingCount;
                else if (between == "IsPending") Query(co, "IsPending", "a");
                else if (between != "none") Query(co, between, between == "IsRenameSource" ? new object[] { "c" } : Array.Empty<object>());
                co.Add(new FileChange(FileChangeKind.Renamed, "A", "a"), t = t.AddSeconds(1));
                Check.Equal(edited ? "Renamed c -> A | Changed A" : "Renamed c -> A", All(co), (edited ? "edited, " : "") + between);
            }
        }

        // Differential: the watcher's read-only queries, anywhere in a batch, must not change what it releases. Events are
        // those a case-insensitive disk raises, Windows' two halves of a case-only rename among them; both coalescers
        // also get the same takes at the same moments, so an undo that leaves an entry's timing or state off shows.
        public void Coalescer_ReadOnlyQueries_DoNotChangeTheResult()
        {
            var rng = new Random(3271);
            string[] names = { "a", "A", "b", "B", "c" };
            int id = 0, failures = 0, pairs = 0;
            string? firstFailure = null;
            for (int trial = 0; trial < 200000; trial++)
            {
                var disk = new Dictionary<string, (string Name, int Id)>(StringComparer.OrdinalIgnoreCase);
                foreach (string n in names) if (rng.Next(3) == 0 && !disk.ContainsKey(n)) disk[n] = (n, ++id);
                var plain = new FileChangeCoalescer(ignoreCase: true);
                var asked = new FileChangeCoalescer(ignoreCase: true);
                var t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                var log = new StringBuilder();
                var released = new StringBuilder();
                void Emit(FileChange c) { t = t.AddSeconds(1); plain.Add(c, t); asked.Add(c, t); log.Append(' ').Append(c); }
                void Take()
                {
                    var quiet = TimeSpan.FromSeconds(rng.Next(4));
                    string p = Sorted(plain.TakeQuiet(t, quiet)), q = Sorted(asked.TakeQuiet(t, quiet));
                    log.Append(" => {").Append(q).Append('}');
                    if (p != q) released.Append(" {").Append(q).Append("}, not {").Append(p).Append('}');
                }
                void Ask()
                {
                    string n = names[rng.Next(names.Length)];
                    switch (rng.Next(5))
                    {
                        case 0: _ = asked.PendingCount; break;
                        case 1: Query(asked, "IsPending", n); break;
                        case 2: Query(asked, "IsRenameSource", n); break;
                        case 3: Query(asked, "PendingRenameSources"); break;
                        default: Query(asked, "PendingPresence"); break;
                    }
                    log.Append(" ?");
                }
                int events = 1 + rng.Next(7);
                for (int e = 0; e < events; e++)
                {
                    string p1 = names[rng.Next(names.Length)], p2 = names[rng.Next(names.Length)];
                    switch (rng.Next(4))
                    {
                        case 0:
                            if (!disk.ContainsKey(p1)) { disk[p1] = (p1, ++id); Emit(new FileChange(FileChangeKind.Created, p1)); }
                            break;
                        case 1: if (disk.TryGetValue(p1, out var c1)) Emit(new FileChange(FileChangeKind.Changed, c1.Name)); break;
                        case 2: if (disk.TryGetValue(p1, out var d1)) { disk.Remove(p1); Emit(new FileChange(FileChangeKind.Deleted, d1.Name)); } break;
                        default:
                            if (!disk.TryGetValue(p1, out var src) || src.Name == p2) break;
                            bool pair = StringComparer.OrdinalIgnoreCase.Equals(src.Name, p2);
                            if (!pair && disk.TryGetValue(p2, out var over)) Emit(new FileChange(FileChangeKind.Deleted, over.Name));
                            disk.Remove(p1);
                            disk.Remove(p2);
                            disk[p2] = (p2, src.Id);
                            if (pair)
                            {
                                pairs++;
                                Emit(new FileChange(FileChangeKind.Deleted, src.Name));
                                if (rng.Next(2) == 0) Ask();
                            }
                            Emit(new FileChange(FileChangeKind.Renamed, p2, src.Name));
                            break;
                    }
                    if (rng.Next(3) == 0) Ask();
                    if (rng.Next(6) == 0) Take();
                }
                // As sets: changes that share an order are released in the dictionary's order, which the undo can shuffle;
                // both replay (round 326's replay test checks the order with queries between).
                string expected = Sorted(plain.TakeAll()), actual = Sorted(asked.TakeAll());
                if (expected != actual || released.Length > 0)
                {
                    failures++;
                    firstFailure ??= log + " => {" + actual + "}, not {" + expected + "}" + released;
                }
            }
            Check.True(pairs > 3000, "too few case-only renames: " + pairs);
            Check.Equal(0, failures, failures + " failed; first:" + (firstFailure ?? ""));
        }

        // The early Deleted marked a rename at the old name as having replaced the file there; the undo must clear that,
        // or deleting that file later also reported the replaced one gone.
        public void Coalescer_UndoneDeletion_RestoresAReplacedMark()
        {
            foreach (bool query in new[] { false, true })
            {
                var t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                var co = new FileChangeCoalescer(ignoreCase: true);
                co.Add(new FileChange(FileChangeKind.Renamed, "a", "c"), t = t.AddSeconds(1));
                co.Add(new FileChange(FileChangeKind.Renamed, "c", "x"), t = t.AddSeconds(1));
                co.Add(new FileChange(FileChangeKind.Deleted, "a"), t = t.AddSeconds(1));
                if (query) _ = co.PendingCount;
                co.Add(new FileChange(FileChangeKind.Renamed, "A", "a"), t = t.AddSeconds(1));
                co.Add(new FileChange(FileChangeKind.Deleted, "c"), t = t.AddSeconds(1));
                Check.Equal("Deleted x | Renamed c -> A", Sorted(co.TakeAll()), query ? "queried" : "plain");
            }
        }

        // The undo's journal runs only while a held Deleted is applied: kept for every deletion, it grew without bound on a
        // case-sensitive coalescer (which never holds one) and each deletion scanned it.
        public void Coalescer_ManyChanges_RunInLinearTime()
        {
            foreach (bool ignoreCase in new[] { false, true })
            {
                var co = new FileChangeCoalescer(ignoreCase);
                var t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < 200000; i++) co.Add(new FileChange(FileChangeKind.Deleted, "f" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)), t);
                sw.Stop();
                Check.Equal(200000, co.PendingCount);
                Check.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"took {sw.Elapsed}");
            }
        }

        // MakeSafe trims a trailing U+00A0 or U+0085 (.NET Framework drops them from a name) but took either as the
        // replacement: "" and "?" gave the name "\u00A0", which .NET Framework read as the folder itself, and "a*" gave "a".
        public void SafeFileName_ReplacementTheTrimDrops_IsRefused()
        {
            foreach (char bad in new[] { '\u00A0', '\u0085', ' ', '.' })
            {
                var ex = Check.Throws<ArgumentException>(() => SafeFileName.MakeSafe("?", bad), "U+" + ((int)bad).ToString("X4"));
                Check.Equal("replacement", ex.ParamName);
            }
            Check.Equal("a_", SafeFileName.MakeSafe("a*"));
            Check.Equal("a\u00B7", SafeFileName.MakeSafe("a*", '\u00B7'));
        }
    }
}
