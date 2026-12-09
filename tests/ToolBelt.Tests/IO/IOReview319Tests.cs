using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using ToolBelt.IO;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.IO
{
    /// <summary>Regressions from review round 319 (IO, twentieth pass): each test failed before its fix.</summary>
    public sealed class IOReview319Tests
    {
#if !NETFRAMEWORK
        // ---------- JsonLines: appending to a file whose last line has no newline ----------

        public sealed class Rec
        {
            public int A { get; set; }
            public string? S { get; set; }
        }

        public void JsonLines_AppendAfterUnterminatedLine_KeepsEveryRecord()
        {
            var rng = new Random(319);
            using var tmp = new TempDirectory();
            for (int trial = 0; trial < 200; trial++)
            {
                string path = tmp.Combine("t" + trial + ".jsonl");
                var existing = new List<Rec>();
                int kind = rng.Next(4);   // 0 missing, 1 empty, 2 terminated, 3 unterminated
                if (kind >= 1) File.WriteAllBytes(path, new byte[0]);
                if (kind >= 2)
                {
                    int n = rng.Next(1, 5);
                    for (int i = 0; i < n; i++) existing.Add(new Rec { A = rng.Next(), S = rng.Next(3) == 0 ? null : "s" + rng.Next(1000) });
                    JsonLines.WriteAll(path, existing);
                    string text = File.ReadAllText(path);
                    if (rng.Next(2) == 0) text = text.Replace("\n", "\r\n");
                    if (kind == 3) text = text.TrimEnd('\r', '\n');
                    File.WriteAllText(path, text, new UTF8Encoding(false));
                }

                var added = new List<Rec>();
                int m = rng.Next(1, 4);
                for (int i = 0; i < m; i++) added.Add(new Rec { A = -rng.Next(), S = "n" + i });
                if (rng.Next(2) == 0) foreach (Rec r in added) JsonLines.Append(path, r);
                else JsonLines.WriteAll(path, added, append: true);

                string after = File.ReadAllText(path);
                Check.False(after.StartsWith("\n", StringComparison.Ordinal) || after.Contains("\n\n") || after.Contains("\n\r\n"), "trial " + trial + ": a blank line was added");
                Rec[] read = JsonLines.Read<Rec>(path).ToArray();
                string expected = string.Join("|", existing.Concat(added).Select(r => r.A + ":" + r.S));
                Check.Equal(expected, string.Join("|", read.Select(r => r.A + ":" + r.S)), "trial " + trial + ", kind " + kind);
            }
        }

        // ---------- TarUtils: a PAX mtime that is not a usable time ----------

        private static byte[] Header(string name, long size, char type, long mtime)
        {
            var h = new byte[512];
            void Put(int at, string s) { byte[] b = Encoding.ASCII.GetBytes(s); Array.Copy(b, 0, h, at, b.Length); }
            Put(0, name);
            Put(100, "0000644\0");
            Put(108, "0000000\0");
            Put(116, "0000000\0");
            Put(124, Convert.ToString(size, 8).PadLeft(11, '0') + "\0");
            Put(136, Convert.ToString(mtime, 8).PadLeft(11, '0') + "\0");
            Put(148, "        ");
            h[156] = (byte)type;
            Put(257, "ustar\0");
            Put(263, "00");
            int sum = h.Sum(b => b);
            Put(148, Convert.ToString(sum, 8).PadLeft(6, '0') + "\0 ");
            return h;
        }

        private static byte[] Padded(byte[] data) { var p = new byte[(data.Length + 511) / 512 * 512]; Array.Copy(data, p, data.Length); return p; }

        private static byte[] PaxArchive(string mtime)
        {
            string body = " mtime=" + mtime + "\n";
            int len = body.Length + 1;
            while ((len.ToString(CultureInfo.InvariantCulture) + body).Length != len) len++;
            byte[] records = Encoding.ASCII.GetBytes(len.ToString(CultureInfo.InvariantCulture) + body);
            byte[] data = Encoding.ASCII.GetBytes("hello");
            var ms = new MemoryStream();
            void W(byte[] b) => ms.Write(b, 0, b.Length);
            W(Header("PaxHeaders/f.txt", records.Length, 'x', 0));
            W(Padded(records));
            W(Header("f.txt", data.Length, '0', 1000000000));
            W(Padded(data));
            W(new byte[1024]);
            return ms.ToArray();
        }

        // TarReader threw ArgumentOutOfRangeException for a PAX mtime outside years 1 to 9999 and OverflowException for one
        // past Int64 ticks; a value that does not parse is ignored for the header's own time (1,000,000,000 here).
        public void Tar_PaxMtimeOutOfRange_IsInvalidData()
        {
            using var tmp = new TempDirectory();
            var rng = new Random(3191);
            var values = new List<string> { "nan", "inf", "1e300", "-1e300", "abc", "", "-70000000000", "-62135596801", "253402300800",
                                            "1e12", "-1e12", "9.3e11", "1600000000.5", "0", "-62135596800", "253402300799" };
            for (int k = 0; k < 40; k++)
                values.Add((rng.NextDouble() * 2e12 - 1e12).ToString(rng.Next(2) == 0 ? "R" : "F0", CultureInfo.InvariantCulture));
            DateTime header = new DateTime(2001, 9, 9, 1, 46, 40, DateTimeKind.Utc);
            int i = 0;
            foreach (string value in values)
            {
                string archive = tmp.Combine("a" + i + ".tar");
                string to = tmp.Combine("out" + i++);
                File.WriteAllBytes(archive, PaxArchive(value));
                bool parses = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) && !double.IsInfinity(seconds) && Math.Abs(seconds) < 1e19;
                bool inRange = parses && seconds >= -62135596800.0 && seconds < 253402300800.0;
                Exception? listError = null, extractError = null;
                try { TarUtils.ListEntries(archive, gzip: false); } catch (Exception ex) { listError = ex; }
                try { TarUtils.ExtractToDirectory(archive, to, gzip: false); } catch (Exception ex) { extractError = ex; }
                if (parses && !inRange)
                {
                    Check.True(listError is InvalidDataException, value + ": list " + listError?.GetType().Name);
                    Check.True(extractError is InvalidDataException, value + ": extract " + extractError?.GetType().Name);
                    continue;
                }
                Check.True(listError is null && extractError is null, value + ": " + (listError ?? extractError)?.GetType().Name);
                string file = Path.Combine(to, "f.txt");
                Check.Equal("hello", File.ReadAllText(file), value);
                DateTime expected = !parses ? header
                    : new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddTicks((long)Math.Round(seconds * TimeSpan.TicksPerSecond));
                // A time the file system cannot hold (before 1601) is left as the extraction time.
                if (expected.Year >= 1601)
                    Check.True(Math.Abs((File.GetLastWriteTimeUtc(file) - expected).TotalSeconds) < 1, value + ": " + File.GetLastWriteTimeUtc(file).ToString("o"));
            }
        }
#endif

        // ---------- DirectoryUtils.Copy: a file link's time is its target's ----------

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

        public void Copy_FileLink_UsesTargetTime()
        {
            using var tmp = new TempDirectory();
            string outside = tmp.Combine("outside");
            Directory.CreateDirectory(outside);
            string target = Path.Combine(outside, "real.txt");
            File.WriteAllText(target, "data");
            string src = tmp.Combine("src");
            Directory.CreateDirectory(src);
            string link = Path.Combine(src, "link.txt");
            if (!TryCreateFileLink(link, target)) { Console.WriteLine("  (skipped: file symbolic links cannot be made here)"); return; }
            // A link to the link: its time is still the final target's.
            Check.True(TryCreateFileLink(Path.Combine(src, "chain.txt"), link));

            var rng = new Random(3190);
            for (int trial = 0; trial < 12; trial++)
            {
                DateTime now = DateTime.UtcNow;
                // The link's own time is when it was made; the target is given times on both sides of it.
                DateTime targetTime = now.AddDays(rng.Next(-4000, 4000)).AddSeconds(rng.Next(86400));
                targetTime = new DateTime(targetTime.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, DateTimeKind.Utc);
                File.SetLastWriteTimeUtc(target, targetTime);

                string dst = tmp.Combine("dst" + trial);
                DirectoryUtils.Copy(src, dst, new CopyOptions { PreserveTimestamps = true });
                foreach (string name in new[] { "chain.txt", "link.txt" })
                {
                    Check.Equal("data", File.ReadAllText(Path.Combine(dst, name)));
                    Check.Equal(targetTime, File.GetLastWriteTimeUtc(Path.Combine(dst, name)), "trial " + trial + ": preserved time of " + name);
                }
                string copy = Path.Combine(dst, "link.txt");

                // IfNewer: the copy is replaced exactly when the target is newer than it.
                DateTime destTime = targetTime.AddDays(rng.Next(2) == 0 ? -1 : 1);
                File.WriteAllText(copy, "old");
                File.SetLastWriteTimeUtc(copy, destTime);
                DirectoryUtils.Copy(src, dst, new CopyOptions { Overwrite = OverwritePolicy.IfNewer, PreserveTimestamps = true });
                Check.Equal(targetTime > destTime ? "data" : "old", File.ReadAllText(copy), "trial " + trial + ": IfNewer");
            }
        }

        // ---------- FileWatcher: deleting a folder with files in it ----------

        public void Watcher_DeleteFolderWithFiles_NoChangedForTheFolder()
        {
            using var tmp = new TempDirectory();
            var changes = new ConcurrentQueue<FileChange>();
            using var w = new FileWatcher(tmp.Path, new FileWatcherOptions { Debounce = TimeSpan.FromMilliseconds(150) });
            w.Changed += (_, e) => { foreach (FileChange c in e.Changes) changes.Enqueue(c); };
            w.Start();

            bool Wait(Func<bool> condition)
            {
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 6000) { if (condition()) return true; Thread.Sleep(20); }
                return condition();
            }

            for (int round = 0; round < 4; round++)
            {
                string sub = tmp.Combine("sub" + round);
                Directory.CreateDirectory(sub);
                for (int f = 0; f < 3; f++) File.WriteAllText(Path.Combine(sub, "c" + f + ".txt"), "x");
                Check.True(Wait(() => changes.Count(c => c.Kind == FileChangeKind.Created && Path.GetDirectoryName(c.FullPath) == sub) == 3), "created, round " + round);
                // A change to a file that is still there is reported: the fix drops only changes to paths that are gone.
                string edited = Path.Combine(sub, "c0.txt");
                File.AppendAllText(edited, "more");
                Check.True(Wait(() => changes.Any(c => c.Kind == FileChangeKind.Changed && c.FullPath == edited)), "changed, round " + round);
                Directory.Delete(sub, recursive: true);
                Check.True(Wait(() => changes.Count(c => c.Kind == FileChangeKind.Deleted && Path.GetDirectoryName(c.FullPath) == sub) == 3), "deleted, round " + round);
                Thread.Sleep(500);
                FileChange[] phantom = changes.Where(c => string.Equals(c.FullPath.TrimEnd('\\', '/'), sub, StringComparison.OrdinalIgnoreCase)).ToArray();
                Check.Equal(0, phantom.Length, "round " + round + ": " + string.Join(", ", phantom.Select(c => c.Kind + " " + c.FullPath)));
            }
        }
    }
}
