using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using ToolBelt.IO;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.IO
{
    /// <summary>Regressions from review round 320 (IO, twenty-first pass): each test failed before its fix.</summary>
    public sealed class IOReview320Tests
    {
        private static bool Wait(Func<bool> condition, int ms = 6000)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms) { if (condition()) return true; Thread.Sleep(20); }
            return condition();
        }

        private static string Show(IEnumerable<FileChange> changes) =>
            string.Join(" | ", changes.Select(c => c.Kind + " " + (c.OldFullPath is null ? "" : Path.GetFileName(c.OldFullPath) + " -> ") + Path.GetFileName(c.FullPath)));

        // ---------- FileWatcher: an edit then a rename (a regression from round 319) ----------

        // The OS reports the edit's Changed after the rename, when a.txt is gone; round 319's check dropped it as a change
        // to a missing path, so only "Renamed a -> b" was reported and the edit was lost.
        public void Watcher_EditThenRename_ReportsTheChange()
        {
            using var tmp = new TempDirectory();
            for (int trial = 0; trial < 4; trial++)
            {
                string a = tmp.Combine("a" + trial + ".txt"), b = tmp.Combine("b" + trial + ".txt");
                File.WriteAllText(a, "original");
                var changes = new ConcurrentQueue<FileChange>();
                using var w = new FileWatcher(tmp.Path, new FileWatcherOptions { Debounce = TimeSpan.FromMilliseconds(400) });
                w.Changed += (_, e) => { foreach (FileChange c in e.Changes) changes.Enqueue(c); };
                w.Start();
                File.AppendAllText(a, " plus new content");
                File.Move(a, b);
                Check.True(Wait(() => changes.Any(c => c.Kind == FileChangeKind.Renamed)), "trial " + trial + ": renamed");
                Thread.Sleep(800);
                Check.Equal("Renamed a" + trial + ".txt -> b" + trial + ".txt | Changed b" + trial + ".txt", Show(changes), "trial " + trial);
            }
        }

        // The edit's Changed for b arrives after b is renamed on to c. b is not a known file, but it is pending (the first
        // rename's target), so the change is kept: "Renamed a -> c | Changed c".
        public void Watcher_RenameEditRename_ReportsTheChange()
        {
            using var tmp = new TempDirectory();
            for (int trial = 0; trial < 4; trial++)
            {
                string a = tmp.Combine("a" + trial + ".txt"), b = tmp.Combine("b" + trial + ".txt"), c = tmp.Combine("c" + trial + ".txt");
                File.WriteAllText(a, "original");
                var changes = new ConcurrentQueue<FileChange>();
                using var w = new FileWatcher(tmp.Path, new FileWatcherOptions { Debounce = TimeSpan.FromMilliseconds(400) });
                w.Changed += (_, e) => { foreach (FileChange ch in e.Changes) changes.Enqueue(ch); };
                w.Start();
                File.Move(a, b);
                File.AppendAllText(b, " plus new content");
                File.Move(b, c);
                Check.True(Wait(() => changes.Any(ch => ch.Kind == FileChangeKind.Renamed)), "trial " + trial + ": renamed");
                Thread.Sleep(800);
                Check.Equal("Renamed a" + trial + ".txt -> c" + trial + ".txt | Changed c" + trial + ".txt", Show(changes), "trial " + trial);
            }
        }

        // A folder moved in from outside: its files are neither known nor pending, but a change to one that exists is still
        // reported (the drop is only for paths that are gone).
        public void Watcher_EditInFolderMovedIn_IsReported()
        {
            using var tmp = new TempDirectory();
            string watched = tmp.Combine("watched");
            Directory.CreateDirectory(watched);
            var changes = new ConcurrentQueue<FileChange>();
            using var w = new FileWatcher(watched, new FileWatcherOptions { Debounce = TimeSpan.FromMilliseconds(300) });
            w.Changed += (_, e) => { foreach (FileChange ch in e.Changes) changes.Enqueue(ch); };
            w.Start();
            for (int trial = 0; trial < 3; trial++)
            {
                string outside = tmp.Combine("out" + trial);
                Directory.CreateDirectory(outside);
                File.WriteAllText(Path.Combine(outside, "f.txt"), "x");
                string moved = Path.Combine(watched, "in" + trial);
                Directory.Move(outside, moved);
                Thread.Sleep(600);
                string file = Path.Combine(moved, "f.txt");
                File.AppendAllText(file, "more");
                Check.True(Wait(() => changes.Any(ch => ch.FullPath == file), 4000), "trial " + trial + ": " + Show(changes));
            }
        }

        // ---------- FileWatcher: a restart checks what is still pending against the disk ----------

        // A pending Created is in neither listing the restart rescan compares, so a file created then deleted while stopped
        // was reported as Created.
        public void Watcher_CreatedThenDeletedWhileStopped_NotReported()
        {
            using var tmp = new TempDirectory();
            var changes = new ConcurrentQueue<FileChange>();
            using var w = new FileWatcher(tmp.Path, new FileWatcherOptions { Debounce = TimeSpan.FromMilliseconds(1500) });
            w.Changed += (_, e) => { foreach (FileChange c in e.Changes) changes.Enqueue(c); };
            w.Start();
            for (int trial = 0; trial < 3; trial++)
            {
                string x = tmp.Combine("x" + trial + ".txt");
                File.WriteAllText(x, "temp");
                Thread.Sleep(400);   // seen, still pending
                w.Stop();
                File.Delete(x);
                w.Start();
                Thread.Sleep(2500);
                Check.Equal("", Show(changes.Where(c => c.FullPath == x)), "trial " + trial);
            }
            // A file that stays is still reported after a restart.
            string kept = tmp.Combine("kept.txt");
            File.WriteAllText(kept, "k");
            Thread.Sleep(400);
            w.Stop();
            w.Start();
            Check.True(Wait(() => changes.Any(c => c.Kind == FileChangeKind.Created && c.FullPath == kept)), "kept: " + Show(changes));
        }

        // The old snapshot still holds a file deleted (pending) and put back with the same size and time while stopped, so
        // the diff was empty and the stale Deleted went out for a file that exists.
        public void Watcher_DeletedThenRestoredWhileStopped_NotDeleted()
        {
            using var tmp = new TempDirectory();
            var time = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var names = Enumerable.Range(0, 3).Select(i => tmp.Combine("y" + i + ".txt")).ToArray();
            foreach (string y in names) { File.WriteAllText(y, "same"); File.SetLastWriteTimeUtc(y, time); }
            var changes = new ConcurrentQueue<FileChange>();
            using var w = new FileWatcher(tmp.Path, new FileWatcherOptions { Debounce = TimeSpan.FromMilliseconds(1500) });
            w.Changed += (_, e) => { foreach (FileChange c in e.Changes) changes.Enqueue(c); };
            w.Start();
            foreach (string y in names)
            {
                File.Delete(y);
                Thread.Sleep(400);   // seen, still pending
                w.Stop();
                File.WriteAllText(y, "same");
                File.SetLastWriteTimeUtc(y, time);
                w.Start();
                Check.True(Wait(() => changes.Any(c => c.FullPath == y), 5000), Path.GetFileName(y) + ": nothing reported");
                Thread.Sleep(300);
                Check.Equal("Changed " + Path.GetFileName(y), Show(changes.Where(c => c.FullPath == y)), Path.GetFileName(y));
                Check.True(File.Exists(y));
            }
        }

        // A pending rename's source is left out of the rescan's diff (the rename reports it), so a file renamed and then
        // deleted while stopped was reported as "Renamed r -> s" for an s that does not exist. (Found by a mutant of the fix.)
        public void Watcher_RenamedThenDeletedWhileStopped_ReportsDeleted()
        {
            using var tmp = new TempDirectory();
            var names = Enumerable.Range(0, 3).Select(i => (tmp.Combine("r" + i + ".txt"), tmp.Combine("s" + i + ".txt"))).ToArray();
            foreach (var (r, _) in names) File.WriteAllText(r, "data");
            var changes = new ConcurrentQueue<FileChange>();
            using var w = new FileWatcher(tmp.Path, new FileWatcherOptions { Debounce = TimeSpan.FromMilliseconds(1500) });
            w.Changed += (_, e) => { foreach (FileChange c in e.Changes) changes.Enqueue(c); };
            w.Start();
            foreach (var (r, s) in names)
            {
                File.Move(r, s);
                Thread.Sleep(400);   // seen, still pending
                w.Stop();
                File.Delete(s);
                w.Start();
                Check.True(Wait(() => changes.Any(c => c.FullPath == r || c.FullPath == s), 5000), Path.GetFileName(r) + ": nothing reported");
                Thread.Sleep(300);
                Check.Equal("Deleted " + Path.GetFileName(r), Show(changes.Where(c => c.FullPath == r || c.FullPath == s || c.OldFullPath == r)), Path.GetFileName(r));
            }
        }

#if !NETFRAMEWORK
        // ---------- TarUtils: old GNU sparse entries ----------

        private static byte[] GnuHeader(string name, long size, char type, Action<Action<int, string>>? more = null)
        {
            var h = new byte[512];
            void Put(int at, string s) { byte[] bytes = Encoding.ASCII.GetBytes(s); Array.Copy(bytes, 0, h, at, bytes.Length); }
            Put(0, name);
            Put(100, "0000644\0");
            Put(108, "0000000\0");
            Put(116, "0000000\0");
            Put(124, Octal(size));
            Put(136, Octal(1000000000L));
            Put(148, "        ");
            h[156] = (byte)type;
            Put(257, "ustar  \0");
            more?.Invoke(Put);
            int sum = h.Sum(x => x);
            Put(148, Convert.ToString(sum, 8).PadLeft(6, '0') + "\0 ");
            return h;
        }

        private static string Octal(long v) => Convert.ToString(v, 8).PadLeft(11, '0') + "\0";

        // TarReader refuses type 'S' itself with NotSupportedException, which escaped ListEntries and ExtractToDirectory;
        // the documented error for a sparse file is InvalidDataException.
        public void Tar_OldGnuSparse_IsInvalidData()
        {
            using var tmp = new TempDirectory();
            var rng = new Random(320);
            for (int trial = 0; trial < 12; trial++)
            {
                int stored = rng.Next(1, 700);
                long real = stored + rng.Next(0, 100000);
                bool extended = rng.Next(3) == 0;
                var ms = new MemoryStream();
                void W(byte[] b) => ms.Write(b, 0, b.Length);
                if (rng.Next(2) == 0) { W(GnuHeader("before.txt", 3, '0')); W(new byte[512]); }
                W(GnuHeader("sp" + trial, stored, 'S', put =>
                {
                    put(386, Octal(real - stored));
                    put(398, Octal(stored));
                    if (extended) put(482, "\u0001");
                    put(483, Octal(real));
                }));
                if (extended) W(new byte[512]);
                W(new byte[(stored + 511) / 512 * 512]);
                W(GnuHeader("after.txt", 3, '0'));
                W(new byte[512]);
                W(new byte[1024]);
                string archive = tmp.Combine("s" + trial + ".tar");
                File.WriteAllBytes(archive, ms.ToArray());
                Exception? list = null, extract = null;
                try { TarUtils.ListEntries(archive, gzip: false); } catch (Exception ex) { list = ex; }
                try { TarUtils.ExtractToDirectory(archive, tmp.Combine("out" + trial), gzip: false); } catch (Exception ex) { extract = ex; }
                Check.True(list is InvalidDataException, "trial " + trial + ": list " + list);
                Check.True(extract is InvalidDataException, "trial " + trial + ": extract " + extract);
            }
        }

#endif

        // ---------- AtomicFile and JsonFile: writing through a file symbolic link ----------

        [DllImport("kernel32.dll", EntryPoint = "CreateSymbolicLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern byte CreateSymbolicLink(string link, string target, int flags);

        private static bool TryCreateFileLink(string link, string target)
        {
            if (!TestPlatform.IsWindows)
            {
#if NETFRAMEWORK
                return false;
#else
                File.CreateSymbolicLink(link, target);
                return true;
#endif
            }
            return CreateSymbolicLink(link, target, 2) != 0 && File.Exists(link);   // 2: allowed without elevation in developer mode
        }

        private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

        // File.Replace onto a link threw "does not support the current operation on symbolic links"; nothing was written.
        public void AtomicFile_ThroughFileLink_WritesTheTarget()
        {
            using var tmp = new TempDirectory();
            string real = tmp.Combine("real.json");
            File.WriteAllText(real, "start");
            string link = tmp.Combine("link.json"), chain = tmp.Combine("chain.json");
            if (!TryCreateFileLink(link, real)) { Console.WriteLine("  (skipped: file symbolic links cannot be made here)"); return; }
            Check.True(TryCreateFileLink(chain, link));
            var rng = new Random(3201);
            for (int trial = 0; trial < 16; trial++)
            {
                string through = rng.Next(2) == 0 ? link : chain;
                bool backup = rng.Next(2) == 0;
                string before = File.ReadAllText(real);
                string text = "v" + trial + new string('x', rng.Next(0, 3000));
                if (rng.Next(2) == 0) AtomicFile.WriteAllText(through, text, backup: backup);
                else AtomicFile.WriteAllBytes(through, Encoding.UTF8.GetBytes(text), backup: backup);
                Check.Equal(text, File.ReadAllText(real), "trial " + trial);
                Check.Equal(text, File.ReadAllText(through), "trial " + trial);
                Check.True(IsLink(link) && IsLink(chain) && !IsLink(real), "trial " + trial + ": the links are kept");
                if (backup) Check.Equal(before, File.ReadAllText(real + ".bak"), "trial " + trial + ": backup");
                Check.False(File.Exists(link + ".bak") || File.Exists(chain + ".bak"), "trial " + trial + ": a backup beside the link");
            }
        }

#if !NETFRAMEWORK
        // The rename replaced the link with a plain file: the link was lost and its target kept the old data.
        public void JsonFile_SaveThroughFileLink_WritesTheTarget()
        {
            using var tmp = new TempDirectory();
            string real = tmp.Combine("real.json");
            JsonFile.Save(real, new Dictionary<string, int> { ["x"] = 0 });
            string link = tmp.Combine("link.json"), chain = tmp.Combine("chain.json");
            if (!TryCreateFileLink(link, real)) { Console.WriteLine("  (skipped: file symbolic links cannot be made here)"); return; }
            Check.True(TryCreateFileLink(chain, link));
            var rng = new Random(3202);
            for (int trial = 1; trial <= 10; trial++)
            {
                string through = rng.Next(2) == 0 ? link : chain;
                JsonFile.Save(through, new Dictionary<string, int> { ["x"] = trial }, indented: rng.Next(2) == 0);
                Check.Equal(trial, JsonFile.Load<Dictionary<string, int>>(real)["x"], "trial " + trial);
                Check.Equal(trial, JsonFile.Load<Dictionary<string, int>>(through)["x"], "trial " + trial);
                Check.True(IsLink(link) && IsLink(chain) && !IsLink(real), "trial " + trial + ": the links are kept");
            }
        }
#endif

        // ---------- TempFile: an extension too long for a file name ----------

#if NETFRAMEWORK
        private static readonly bool IsNetFramework = true;
#else
        private static readonly bool IsNetFramework = false;
#endif

        // A name past 255 characters threw IOException from the create; every other unusable extension is ArgumentException.
        public void TempFile_LongExtension_IsArgumentException()
        {
            var rng = new Random(3203);
            var lengths = new List<int> { 1, 213, 214, 215, 300, 1000 };
            for (int i = 0; i < 20; i++) lengths.Add(rng.Next(150, 260));
            foreach (int length in lengths)
            {
                string extension = (rng.Next(2) == 0 ? "." : "") + new string('e', length);
                int normalized = extension.StartsWith(".", StringComparison.Ordinal) ? extension.Length : extension.Length + 1;
                // On .NET Framework the whole path must also be under 260 characters.
                bool pathFits = !IsNetFramework || Path.GetTempPath().Length + 41 + normalized < 260;
                if (normalized <= 214 && pathFits)
                {
                    string path;
                    using (var t = new TempFile(extension)) { path = t.Path; Check.True(File.Exists(path), "length " + length); }
                    Check.False(File.Exists(path));
                    continue;
                }
                var ex = Check.Throws<ArgumentException>(() => new TempFile(extension), "length " + length);
                Check.Equal("extension", ex.ParamName);
            }
        }
    }
}
