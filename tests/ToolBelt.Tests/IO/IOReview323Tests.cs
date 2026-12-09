using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using ToolBelt.IO;
using ToolBelt.Tests.Framework;
#if !NETFRAMEWORK
using System.Text.Json;
#endif

namespace ToolBelt.Tests.IO
{
    /// <summary>Regressions from review round 323 (IO, twenty-fourth pass): each test failed before its fix.</summary>
    public sealed class IOReview323Tests
    {
        private static bool Wait(Func<bool> condition, int ms = 6000)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms) { if (condition()) return true; Thread.Sleep(20); }
            return condition();
        }

        private static string Show(IEnumerable<FileChange> changes) =>
            string.Join(" | ", changes.Select(c => c.Kind + " " + (c.OldFullPath is null ? "" : Path.GetFileName(c.OldFullPath) + " -> ") + Path.GetFileName(c.FullPath)));

        private static string Flip(string name)
        {
            var chars = name.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
                if (char.IsLetter(chars[i])) { chars[i] = char.IsUpper(chars[i]) ? char.ToLowerInvariant(chars[i]) : char.ToUpperInvariant(chars[i]); break; }
            return new string(chars);
        }

        // ---------- DirectorySnapshot.Diff: a rename only in case ----------

        // The snapshot compares paths ignoring case on Windows, so a.txt renamed to A.txt matched itself and the diff was
        // empty: the restart rescan and the overflow recovery never reported it, and the new snapshot took the new spelling,
        // so no later rescan did either. Graded against a reference that pairs the paths by hand.
        public void Diff_CaseOnlyRename_IsRenamed()
        {
            if (Path.DirectorySeparatorChar != '\\') return;
            var rng = new Random(3231);
            for (int trial = 0; trial < 12; trial++)
            {
                using var tmp = new TempDirectory();
                Directory.CreateDirectory(tmp.Combine("sub"));
                var files = new List<string>();
                for (int i = 0, n = rng.Next(3, 9); i < n; i++)
                {
                    string f = tmp.Combine((rng.Next(3) == 0 ? "sub" + Path.DirectorySeparatorChar : "") + "file" + i + ".txt");
                    File.WriteAllText(f, "v" + i);
                    files.Add(f);
                }
                DirectorySnapshot before = DirectorySnapshot.Take(tmp.Path);
                var expected = new List<string>();
                foreach (string f in files)
                {
                    int what = rng.Next(4);   // 0: kept; 1: case only; 2: case and content; 3: content only
                    string now = f;
                    if (what == 1 || what == 2)
                    {
                        now = Path.Combine(Path.GetDirectoryName(f)!, Flip(Path.GetFileName(f)));
                        File.Move(f, now);
                        expected.Add("Renamed " + f + " -> " + now);
                    }
                    if (what >= 2)
                    {
                        File.WriteAllText(now, "changed " + rng.Next() + new string('x', rng.Next(1, 20)));
                        expected.Add("Changed " + now);
                    }
                }
                // A folder renamed in case moves every file in it.
                if (trial % 3 == 2)
                {
                    DirectorySnapshot mid = DirectorySnapshot.Take(tmp.Path);
                    string from = tmp.Combine("sub"), to = tmp.Combine("SUB");
                    MoveFolderCase(from, to);
                    var inSub = DirectorySnapshot.Diff(mid, DirectorySnapshot.Take(tmp.Path)).Select(c => c.ToString()).OrderBy(x => x, StringComparer.Ordinal);
                    var wanted = Directory.GetFiles(to).Select(f => "Renamed " + Path.Combine(from, Path.GetFileName(f)) + " -> " + f).OrderBy(x => x, StringComparer.Ordinal);
                    Check.Equal(string.Join("\n", wanted), string.Join("\n", inSub), "trial " + trial + ": the folder");
                    MoveFolderCase(to, from);
                }
                IReadOnlyList<FileChange> diff = DirectorySnapshot.Diff(before, DirectorySnapshot.Take(tmp.Path));
                Check.Equal(string.Join("\n", expected.OrderBy(x => x, StringComparer.Ordinal)),
                    string.Join("\n", diff.Select(c => c.ToString()).OrderBy(x => x, StringComparer.Ordinal)), "trial " + trial);
                // A Renamed comes before the Changed at its new name.
                foreach (FileChange c in diff.Where(c => c.Kind == FileChangeKind.Changed))
                {
                    int r = diff.ToList().FindIndex(x => x.Kind == FileChangeKind.Renamed && x.FullPath == c.FullPath);
                    Check.True(r < diff.ToList().IndexOf(c), "trial " + trial + ": order");
                }
            }
        }

        // .NET Framework's Directory.Move refuses a case-only rename ("Source and destination path must be different").
        private static void MoveFolderCase(string from, string to)
        {
            string via = from + "-via";
            Directory.Move(from, via);
            Directory.Move(via, to);
        }

        // The same, live: renamed in case while stopped, the restart reported nothing.
        public void Watcher_CaseOnlyRenameWhileStopped_ReportsRenamed()
        {
            if (Path.DirectorySeparatorChar != '\\') return;
            using var tmp = new TempDirectory();
            var changes = new ConcurrentQueue<FileChange>();
            using var w = new FileWatcher(tmp.Path, new FileWatcherOptions { Debounce = TimeSpan.FromMilliseconds(300) });
            w.Changed += (_, e) => { foreach (FileChange c in e.Changes) changes.Enqueue(c); };
            for (int trial = 0; trial < 3; trial++)
            {
                string a = tmp.Combine("case" + trial + ".txt"), b = tmp.Combine("Case" + trial + ".txt");
                File.WriteAllText(a, "x");
                w.Start();
                Thread.Sleep(200);
                w.Flush();
                w.Stop();
                File.Move(a, b);
                w.Start();
                Check.True(Wait(() => changes.Any(c => c.Kind == FileChangeKind.Renamed)), "trial " + trial + ": nothing reported");
                Thread.Sleep(300);
                w.Stop();
                Check.Equal("Renamed case" + trial + ".txt -> Case" + trial + ".txt", Show(changes.Where(c => c.Kind != FileChangeKind.Created)), "trial " + trial);
                while (changes.TryDequeue(out _)) { }
            }
        }

        // ---------- FileWatcher: a new file at a pending rename's source ----------

        // The snapshot still holds a file renamed away while the rename is pending, so a new file written at the old name
        // while stopped read as "Changed a" (right after a moved away), or with the old size and time as nothing at all,
        // where the live watcher reports Created.
        public void Watcher_NewFileAtPendingRenameSource_ReportsCreated()
        {
            using var tmp = new TempDirectory();
            var time = new DateTime(2021, 3, 4, 5, 6, 7, DateTimeKind.Utc);
            var changes = new ConcurrentQueue<FileChange>();
            using var w = new FileWatcher(tmp.Path, new FileWatcherOptions { Debounce = TimeSpan.FromSeconds(30) });
            w.Changed += (_, e) => { foreach (FileChange c in e.Changes) changes.Enqueue(c); };
            for (int trial = 0; trial < 4; trial++)
            {
                bool same = trial % 2 == 1;   // the new file has the old one's size and time
                string a = tmp.Combine("src" + trial + ".txt"), b = tmp.Combine("dst" + trial + ".txt");
                File.WriteAllText(a, "x");
                File.SetLastWriteTimeUtc(a, time);
                w.Start();
                Thread.Sleep(300);
                w.Flush();
                while (changes.TryDequeue(out _)) { }
                File.Move(a, b);
                Check.True(Wait(() => { Thread.Sleep(100); return File.Exists(b); }));
                Thread.Sleep(500);   // seen, still pending
                w.Stop();
                File.WriteAllText(a, same ? "z" : "yy");
                if (same) File.SetLastWriteTimeUtc(a, time);
                w.Start();
                Thread.Sleep(800);   // the restart rescan
                w.Flush();
                w.Stop();
                Check.Equal("Renamed src" + trial + ".txt -> dst" + trial + ".txt | Created src" + trial + ".txt", Show(changes), "trial " + trial);
                while (changes.TryDequeue(out _)) { }
                File.Delete(a);
                File.Delete(b);
                w.Start();
                Thread.Sleep(300);
                w.Flush();
                w.Stop();
                while (changes.TryDequeue(out _)) { }
            }
        }

        // Live, the same: a file written at the old name while the rename is pending is new. Counting the snapshot's file
        // at that name as known would turn the live Created into Changed. A rescan finds nothing more to add, and says so.
        public void Watcher_NewFileAtPendingRenameSourceLive_ReportsCreated()
        {
            using var tmp = new TempDirectory();
            var changes = new ConcurrentQueue<FileChange>();
            using var w = new FileWatcher(tmp.Path, new FileWatcherOptions { Debounce = TimeSpan.FromSeconds(30) });
            w.Changed += (_, e) => { foreach (FileChange c in e.Changes) changes.Enqueue(c); };
            for (int trial = 0; trial < 4; trial++)
            {
                string a = tmp.Combine("lsrc" + trial + ".txt"), b = tmp.Combine("ldst" + trial + ".txt");
                File.WriteAllText(a, "x");
                w.Start();
                Thread.Sleep(300);
                w.Flush();
                while (changes.TryDequeue(out _)) { }
                File.Move(a, b);
                Thread.Sleep(400);   // seen, still pending
                File.WriteAllText(a, "new " + trial);
                Thread.Sleep(400);
                Check.Equal(0, w.Rescan(), "trial " + trial + ": rescan");
                IReadOnlyList<FileChange> got = w.Flush();
                w.Stop();
                Check.Equal("Renamed lsrc" + trial + ".txt -> ldst" + trial + ".txt | Created lsrc" + trial + ".txt", Show(got), "trial " + trial);
                File.Delete(a);
                File.Delete(b);
                w.Start();
                Thread.Sleep(300);
                w.Flush();
                w.Stop();
                while (changes.TryDequeue(out _)) { }
            }
        }

        // A file edited (the edit still pending) and then renamed in case while stopped: the restart rescan's Renamed was
        // skipped as pending, so the rename was lost and the edit went out under the old spelling.
        public void Watcher_PendingEditThenCaseRenameWhileStopped_ReportsTheRename()
        {
            if (Path.DirectorySeparatorChar != '\\') return;
            using var tmp = new TempDirectory();
            using var w = new FileWatcher(tmp.Path, new FileWatcherOptions { Debounce = TimeSpan.FromSeconds(30) });
            for (int trial = 0; trial < 3; trial++)
            {
                string a = tmp.Combine("edit" + trial + ".txt"), b = tmp.Combine("Edit" + trial + ".txt");
                File.WriteAllText(a, "x");
                w.Start();
                Thread.Sleep(300);
                w.Flush();
                File.AppendAllText(a, " edited");
                Thread.Sleep(400);   // seen, still pending
                w.Stop();
                File.Move(a, b);
                w.Start();
                Check.True(w.Rescan() >= 1, "trial " + trial + ": rescan");
                IReadOnlyList<FileChange> got = w.Flush();
                w.Stop();
                Check.True(got.Any(c => c.Kind == FileChangeKind.Renamed && c.FullPath == b && c.OldFullPath == a), "trial " + trial + ": " + Show(got));
                Check.False(got.Any(c => c.FullPath == a), "trial " + trial + ": old spelling, " + Show(got));
                File.Delete(b);
                w.Start();
                Thread.Sleep(300);
                w.Flush();
                w.Stop();
            }
        }

        // ---------- FileWatcher: live events before the restart rescan ----------

        // The restart rescan runs on the first tick, and a live event can come in first: a file created while stopped and
        // edited right after Start went out as Changed (the rescan skipped its Created, already pending), and one deleted
        // while stopped and written again right after Start as Created, for a file the consumer already had.
        public void Watcher_EventBeforeRestartRescan_KindFromWhatWasReported()
        {
            using var tmp = new TempDirectory();
            var changes = new ConcurrentQueue<FileChange>();
            using var w = new FileWatcher(tmp.Path, new FileWatcherOptions { Debounce = TimeSpan.FromMilliseconds(600) });
            w.Changed += (_, e) => { foreach (FileChange c in e.Changes) changes.Enqueue(c); };
            for (int trial = 0; trial < 6; trial++)
            {
                bool known = trial % 2 == 1;
                string x = tmp.Combine("e" + trial + ".txt");
                if (known) File.WriteAllText(x, "old");
                w.Start();
                Thread.Sleep(200);
                w.Flush();
                while (changes.TryDequeue(out _)) { }
                w.Stop();
                if (known) File.Delete(x);
                else File.WriteAllText(x, "new");
                w.Start();
                if (known) File.WriteAllText(x, "written again " + trial);
                else File.AppendAllText(x, " edited");
                Check.True(Wait(() => changes.Any(c => c.FullPath == x)), "trial " + trial + ": nothing reported");
                Thread.Sleep(300);
                w.Stop();
                Check.Equal((known ? "Changed " : "Created ") + Path.GetFileName(x), Show(changes), "trial " + trial);
                while (changes.TryDequeue(out _)) { }
            }
        }

        // ---------- FileWatcher.Flush: pending changes checked against the disk ----------

        // Flush while stopped released what was pending unchecked: a file created, then deleted while stopped, went out as
        // Created, and one deleted, then put back while stopped, as Deleted. Right after Start, before the first tick ran
        // the restart rescan, the same.
        public void Watcher_FlushWhileStoppedOrBeforeRescan_ChecksTheDisk()
        {
            using var tmp = new TempDirectory();
            var changes = new ConcurrentQueue<FileChange>();
            using var w = new FileWatcher(tmp.Path, new FileWatcherOptions { Debounce = TimeSpan.FromSeconds(30) });
            w.Changed += (_, e) => { foreach (FileChange c in e.Changes) changes.Enqueue(c); };
            for (int trial = 0; trial < 8; trial++)
            {
                bool created = trial % 2 == 0, afterStart = trial % 4 >= 2;
                string x = tmp.Combine("f" + trial + ".txt"), y = tmp.Combine("g" + trial + ".txt");
                File.WriteAllText(y, "stays");
                if (!created) File.WriteAllText(x, "old");
                w.Start();
                Thread.Sleep(200);
                w.Flush();
                while (changes.TryDequeue(out _)) { }
                if (created) File.WriteAllText(x, "new");
                else File.Delete(x);
                File.AppendAllText(y, " edited");
                Thread.Sleep(400);   // seen, still pending
                w.Stop();
                while (changes.TryDequeue(out _)) { }
                if (created) File.Delete(x);
                else File.WriteAllText(x, "old");
                if (afterStart) w.Start();
                IReadOnlyList<FileChange> got = w.Flush();
                w.Stop();
                string want = (created ? "" : "Changed " + Path.GetFileName(x) + " | ") + "Changed " + Path.GetFileName(y);
                Check.Equal(want, Show(got.OrderBy(c => c.FullPath == y ? 1 : 0)), "trial " + trial + (afterStart ? " after Start" : " stopped"));
                if (File.Exists(x)) File.Delete(x);
                File.Delete(y);
                w.Start();
                Thread.Sleep(200);
                w.Flush();
                w.Stop();
                while (changes.TryDequeue(out _)) { }
            }
        }

        // ---------- TempFile: the extension limit ----------

        // The doc said "at most 214 characters", and an extension of 214 given without its dot was refused as "215
        // characters". The limit counts the leading dot, and the message gives the caller's length.
        public void TempFile_ExtensionLimit_CountsTheDotAndReportsTheGivenLength()
        {
            foreach (bool dot in new[] { false, true })
                for (int length = 210; length <= 218; length++)
                {
                    string ext = (dot ? "." : "") + new string('e', dot ? length - 1 : length);
                    int withDot = dot ? length : length + 1;
                    string at = (dot ? "with" : "without") + " a dot, " + length;
                    if (withDot <= 214)
                    {
                        // Within the limit, .NET Framework's shorter path limit can still refuse the full path (documented).
                        TempFile t;
                        try { t = new TempFile(ext); }
                        catch (ArgumentException tooLong) when (tooLong.Message.Contains("longer than this runtime allows"))
                        {
                            Check.Equal("extension", tooLong.ParamName, at);
                            continue;
                        }
                        using var _ = t;
                        Check.True(t.Path.EndsWith("." + new string('e', withDot - 1), StringComparison.Ordinal), at);
                        continue;
                    }
                    var ex = Check.Throws<ArgumentException>(() => new TempFile(ext));
                    Check.Equal("extension", ex.ParamName, at);
                    Check.True(ex.Message.Contains("is " + length + " characters"), at + ": " + ex.Message);
                }
        }

#if !NETFRAMEWORK
        // ---------- JsonLines: a line of Unicode white space ----------

        // IsNullOrWhiteSpace skipped a line of NBSP, U+2028 or U+3000 as blank, but no such line is JSON, so a damaged
        // record was dropped without an error. Every white-space char is graded: JSON's own (space, tab, CR) are blank.
        public void JsonLines_UnicodeSpaceLine_IsMalformed()
        {
            var rng = new Random(3232);
            for (int c = 0; c <= char.MaxValue; c++)
            {
                char ch = (char)c;
                if (!char.IsWhiteSpace(ch) || ch == '\n') continue;
                string junk = new string(ch, rng.Next(1, 4)) + (rng.Next(2) == 0 ? " " : "");
                string text = "1\n" + junk + "\n2\n";
                bool blank = junk.All(x => x == ' ' || x == '\t' || x == '\r');
                string at = "U+" + c.ToString("X4");
                foreach (bool async in new[] { false, true })
                {
                    try
                    {
                        List<int> got = async
                            ? JsonLines.ReadAsync<int>(new StringReader(text)).ToBlockingList()
                            : JsonLines.Read<int>(new StringReader(text)).ToList();
                        Check.True(blank, at + (async ? " async" : "") + ": read as blank");
                        Check.Equal("1,2", string.Join(",", got), at);
                    }
                    catch (JsonException ex)
                    {
                        Check.True(!blank, at + ": " + ex.Message);
                        Check.True(ex.Message.StartsWith("Line 2:", StringComparison.Ordinal), at + ": " + ex.Message);
                    }
                }
            }
        }
#endif
    }

#if !NETFRAMEWORK
    internal static class AsyncListExtensions
    {
        public static List<T> ToBlockingList<T>(this IAsyncEnumerable<T> source)
        {
            var list = new List<T>();
            IAsyncEnumerator<T> e = source.GetAsyncEnumerator();
            try { while (e.MoveNextAsync().AsTask().GetAwaiter().GetResult()) list.Add(e.Current); }
            finally { e.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            return list;
        }
    }
#endif
}
