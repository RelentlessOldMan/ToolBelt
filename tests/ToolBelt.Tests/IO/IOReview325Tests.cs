using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using ToolBelt.IO;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.IO
{
    /// <summary>Regressions from review round 325 (IO, twenty-sixth pass): each test failed before its fix.</summary>
    public sealed class IOReview325Tests
    {
        private static string Flip(string name) =>
            new string(name.Select(c => char.IsUpper(c) ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c)).ToArray());

        private static string Listing(string dir) =>
            string.Join(" ", Directory.GetFiles(dir).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));

        // Applies reported changes to a mirror of the folder, by exact spelling, as a consumer keeping a copy would: each
        // change must make sense against what was reported before it, and the last word on each name must agree with the
        // folder, listed by exact spelling (nothing changes on disk while a batch is flushed).
        private static void Apply(SortedSet<string> mirror, IReadOnlyList<FileChange> changes, string label, string dir)
        {
            var listed = new HashSet<string>(Directory.GetFiles(dir).Select(f => Path.GetFileName(f)!), StringComparer.Ordinal);
            label += " in [" + string.Join(", ", changes.Select(c => c.Kind + " " + (c.OldFullPath is null ? "" : Path.GetFileName(c.OldFullPath) + " -> ") + Path.GetFileName(c.FullPath))) + "]";
            foreach (FileChange c in changes)
            {
                string name = Path.GetFileName(c.FullPath);
                string at = label + ": " + c.Kind + " " + (c.OldFullPath is null ? "" : Path.GetFileName(c.OldFullPath) + " -> ") + name
                    + " with [" + string.Join(" ", mirror) + "]";
                switch (c.Kind)
                {
                    case FileChangeKind.Created: Check.True(mirror.Add(name), at); break;
                    case FileChangeKind.Deleted: Check.True(mirror.Remove(name), at); break;
                    case FileChangeKind.Changed: Check.True(mirror.Contains(name), at); break;
                    case FileChangeKind.Renamed:
                        Check.True(mirror.Remove(Path.GetFileName(c.OldFullPath!)), at);
                        Check.True(mirror.Add(name), at);
                        break;
                }
            }
            var last = new Dictionary<string, bool>(StringComparer.Ordinal);
            foreach (FileChange c in changes)
            {
                if (c.OldFullPath != null) last[Path.GetFileName(c.OldFullPath)] = false;
                last[Path.GetFileName(c.FullPath)] = c.Kind != FileChangeKind.Deleted;
            }
            foreach (var kv in last)
                Check.Equal(kv.Value, listed.Contains(kv.Key), label + ": " + kv.Key + " on disk [" + string.Join(" ", listed.OrderBy(n => n, StringComparer.Ordinal)) + "]");
        }

        // File.Exists ignores case on Windows, so a pending Deleted of "a.txt" read as undone by "A.txt": a file deleted
        // live and put back in another case while stopped (as an overflow that cuts a case-only rename in two leaves it:
        // only "Deleted a.txt" comes through) was reported as Changed under the old spelling, or as Created "A.txt" with
        // no Deleted. Random deletes, edits, case flips and puts back, live and while stopped, checked against a mirror.
        public void Watcher_PendingDeleteThenOtherCaseWhileStopped_KeepsTheMirrorExact()
        {
            if (Path.DirectorySeparatorChar != '\\') return;
            using var tmp = new TempDirectory();
            using var w = new FileWatcher(tmp.Path, new FileWatcherOptions { Debounce = TimeSpan.FromSeconds(30) });
            var rng = new Random(325);
            for (int trial = 0; trial < 8; trial++)
            {
                string label = "trial " + trial;
                string[] names = Enumerable.Range(0, 4).Select(i => "t" + trial + "f" + i + ".txt").ToArray();
                foreach (string n in names) File.WriteAllText(tmp.Combine(n), "x");
                w.Start();
                Thread.Sleep(300);
                w.Flush();
                var mirror = new SortedSet<string>(Directory.GetFiles(tmp.Path).Select(Path.GetFileName)!, StringComparer.Ordinal);

                // Live: delete or edit, left pending by the long debounce. The first file is always deleted.
                var deleted = new bool[names.Length];
                for (int i = 0; i < names.Length; i++)
                {
                    int op = i == 0 ? 0 : rng.Next(3);
                    if (op == 0) { File.Delete(tmp.Combine(names[i])); deleted[i] = true; }
                    else if (op == 1) File.AppendAllText(tmp.Combine(names[i]), " edited");
                }
                Thread.Sleep(400);   // seen, still pending
                w.Stop();

                // Stopped: a deleted file comes back in the other case (always the first) or the same case, or stays gone;
                // a kept one is renamed in case, deleted, or left.
                for (int i = 0; i < names.Length; i++)
                {
                    int op = i == 0 ? 0 : rng.Next(3);
                    string path = tmp.Combine(names[i]), flipped = tmp.Combine(Flip(names[i]));
                    if (deleted[i]) { if (op == 0) File.WriteAllText(flipped, "back"); else if (op == 1) File.WriteAllText(path, "back"); }
                    else if (op == 0) File.Move(path, flipped);
                    else if (op == 1) File.Delete(path);
                }

                if (rng.Next(2) == 0) Apply(mirror, w.Flush(), label + " (stopped flush)", tmp.Path);
                w.Start();
                Apply(mirror, w.Flush(), label, tmp.Path);
                w.Stop();
                Check.Equal(Listing(tmp.Path), string.Join(" ", mirror), label + " mirror");

                foreach (string f in Directory.GetFiles(tmp.Path)) File.Delete(f);
                w.Start();
                Thread.Sleep(300);
                w.Flush();
                w.Stop();
            }
        }

        // The original a renamed away and back in another case, over a pending deletion of a, reported a as gone, and that
        // respelt the entry it had just made, for ever: a stack overflow, which no handler can catch.
        public void Coalescer_BackInAnotherCaseOverAPendingDelete_Terminates()
        {
            foreach (FileChangeKind between in new[] { FileChangeKind.Changed, FileChangeKind.Created })
            {
                var co = new FileChangeCoalescer(ignoreCase: true);
                var t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                foreach (FileChange c in new[]
                {
                    new FileChange(FileChangeKind.Deleted, "c"), new FileChange(FileChangeKind.Renamed, "c", "a"),
                    new FileChange(between, "a"), new FileChange(FileChangeKind.Deleted, "a"), new FileChange(FileChangeKind.Renamed, "A", "c"),
                })
                    co.Add(c, t = t.AddSeconds(1));
                // After "M a" the file at that name was said to change, so the one back there is reported changed too.
                string expected = (between == FileChangeKind.Changed ? "Changed A | " : "") + "Deleted c | Renamed a -> A";
                Check.Equal(expected, string.Join(" | ", co.TakeAll().Select(c => c.ToString()).OrderBy(x => x, StringComparer.Ordinal)), between.ToString());
            }
        }

        private static bool IsPending(FileChangeCoalescer co, string path) =>
            typeof(FileChangeCoalescer).GetMethod("IsPending", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(co, new object[] { path }) is true;

        // Differential, as IOReview212's replay but where names compare ignoring case, as on Windows: the disk holds one file
        // per name ignoring case, under the spelling it was made or renamed to, and a mirror replaying every released batch
        // by exact spelling must end equal to it. The coalescer kept an entry under its first spelling, so "D a; C A" was
        // reported as Changed a, and "D a; C a; R a->A" as Created A with the original a never reported gone.
        public void Coalescer_CaseOnlyNames_ReplayToTheDisk()
        {
            var rng = new Random(3251);
            string[] names = { "a", "A", "b", "B", "c" };
            int id = 0, failures = 0;
            string? first = null;
            for (int trial = 0; trial < 60000; trial++)
            {
                var disk = new Dictionary<string, (string Name, int Id)>(StringComparer.OrdinalIgnoreCase);
                foreach (string n in names) if (rng.Next(3) == 0 && !disk.ContainsKey(n)) disk[n] = (n, ++id);
                var mirror = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var f in disk.Values) mirror[f.Name] = f.Id;
                var co = new FileChangeCoalescer(ignoreCase: true);
                var t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                var log = new StringBuilder("[" + string.Join(",", disk.Values.Select(f => f.Name).OrderBy(k => k, StringComparer.Ordinal)) + "]");
                bool ok = true;
                void Emit(FileChange c) { t = t.AddSeconds(1); co.Add(c, t); log.Append(' ').Append(c); }
                void Replay(IReadOnlyList<FileChange> batch)
                {
                    log.Append(" => {").Append(string.Join(" | ", batch)).Append('}');
                    foreach (FileChange c in batch)
                    {
                        switch (c.Kind)
                        {
                            case FileChangeKind.Created:
                            case FileChangeKind.Changed:
                                if (disk.TryGetValue(c.FullPath, out var f) && f.Name == c.FullPath) mirror[c.FullPath] = f.Id; else ok = false;
                                break;
                            case FileChangeKind.Deleted: mirror.Remove(c.FullPath); break;
                            case FileChangeKind.Renamed:
                                if (mirror.TryGetValue(c.OldFullPath!, out int m)) { mirror.Remove(c.OldFullPath!); mirror[c.FullPath] = m; }
                                else ok = false;
                                break;
                        }
                    }
                }
                int events = 1 + rng.Next(7);
                for (int e = 0; e < events; e++)
                {
                    string p1 = names[rng.Next(names.Length)], p2 = names[rng.Next(names.Length)];
                    switch (rng.Next(4))
                    {
                        case 0:   // a new file; while its name is pending the watcher passes a lone raw Changed (Created missed) on
                            if (!disk.ContainsKey(p1))
                            {
                                bool asChanged = IsPending(co, p1) && rng.Next(2) == 0;
                                disk[p1] = (p1, ++id);
                                Emit(new FileChange(asChanged ? FileChangeKind.Changed : FileChangeKind.Created, p1));
                            }
                            break;
                        case 1: if (disk.TryGetValue(p1, out var c1)) { disk[p1] = (c1.Name, ++id); Emit(new FileChange(FileChangeKind.Changed, c1.Name)); } break;
                        case 2: if (disk.TryGetValue(p1, out var d1)) { disk.Remove(p1); Emit(new FileChange(FileChangeKind.Deleted, d1.Name)); } break;
                        default:
                            if (!disk.TryGetValue(p1, out var src) || p1 == src.Name && p2 == p1) break;
                            if (StringComparer.OrdinalIgnoreCase.Equals(src.Name, p2))
                            {
                                if (src.Name == p2) break;
                                // In case only: Windows raises the old spelling's Deleted first.
                                if (rng.Next(2) == 0) Emit(new FileChange(FileChangeKind.Deleted, src.Name));
                            }
                            else if (disk.TryGetValue(p2, out var over)) Emit(new FileChange(FileChangeKind.Deleted, over.Name));   // a rename over a file
                            disk.Remove(p1);
                            disk.Remove(p2);
                            disk[p2] = (p2, src.Id);
                            Emit(new FileChange(FileChangeKind.Renamed, p2, src.Name));
                            break;
                    }
                    if (rng.Next(4) == 0) Replay(co.TakeQuiet(t, TimeSpan.Zero, _ => rng.Next(3) != 0));
                }
                Replay(co.TakeAll());
                ok &= mirror.Count == disk.Count && disk.Values.All(f => mirror.TryGetValue(f.Name, out int v) && v == f.Id);
                if (!ok) { failures++; first ??= log.ToString(); }
            }
            Check.Equal(0, failures, failures + " failed; first: " + (first ?? ""));
        }
    }
}
