using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using ToolBelt.IO;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.IO
{
    /// <summary>Regressions from review round 322 (IO, twenty-third pass): each test failed before its fix.</summary>
    public sealed class IOReview322Tests
    {
        // ---------- DirectoryUtils.Copy: a read-only source file ----------

        // File.Copy keeps ReadOnly on the copy, and .NET Framework sets a file's time through a handle opened for writing, so
        // every read-only source file failed there with UnauthorizedAccessException, into a fresh destination or over one.
        public void Copy_ReadOnlySourceFiles_AreCopied()
        {
            if (!TestPlatform.IsWindows) return;
            var rng = new Random(3221);
            using var tmp = new TempDirectory();
            for (int trial = 0; trial < 8; trial++)
            {
                string src = tmp.Combine("s" + trial), dst = tmp.Combine("d" + trial);
                Directory.CreateDirectory(src);
                int n = rng.Next(2, 6);
                var names = new List<string>();
                var contents = new List<string>();
                var readOnly = new List<bool>();
                var times = new List<DateTime>();
                for (int i = 0; i < n; i++)
                {
                    string name = "f" + i + ".txt", path = Path.Combine(src, name);
                    names.Add(name);
                    contents.Add("content " + rng.Next() + " " + trial);
                    File.WriteAllText(path, contents[i]);
                    times.Add(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(rng.Next(0, 100_000_000)));
                    File.SetLastWriteTimeUtc(path, times[i]);
                    readOnly.Add(i == 0 || rng.Next(2) == 0);
                    if (readOnly[i]) File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
                }
                if (trial >= 4)
                {
                    Directory.CreateDirectory(dst);
                    foreach (string name in names) File.WriteAllText(Path.Combine(dst, name), "old");
                }
                bool preserve = trial % 2 == 0;
                var errors = new List<string>();
                CopyResult result = DirectoryUtils.Copy(src, dst, new CopyOptions { PreserveTimestamps = preserve, OnError = (p, e) => errors.Add(p + ": " + e.Message) });
                Check.Equal("", string.Join(" | ", errors), "trial " + trial);
                Check.Equal(n, result.FilesCopied, "trial " + trial);
                for (int i = 0; i < n; i++)
                {
                    string copy = Path.Combine(dst, names[i]);
                    Check.Equal(contents[i], File.ReadAllText(copy), "trial " + trial + ": " + names[i]);
                    Check.Equal(readOnly[i], (File.GetAttributes(copy) & FileAttributes.ReadOnly) != 0, "trial " + trial + ": read-only kept " + names[i]);
                    if (preserve) Check.Equal(times[i], File.GetLastWriteTimeUtc(copy), "trial " + trial + ": time " + names[i]);
                    else Check.True(File.GetLastWriteTimeUtc(copy) > DateTime.UtcNow.AddHours(-1), "trial " + trial + ": fresh time " + names[i]);
                }
            }
        }

        // ---------- DirectoryUtils and TempDirectory: paths past 260 characters ----------

        // On .NET Framework nothing from 260 characters was reached without the \\?\ form: TempDirectory left the tree
        // behind, EnumerateFiles and Summarize came back short, Copy failed, and Delete threw "The directory is not empty".
        public void LongPaths_EnumerateSummarizeCopyDeleteAndDispose()
        {
            if (!TestPlatform.IsWindows) return;
            var rng = new Random(3222);
            for (int trial = 0; trial < 4; trial++)
            {
                var tmp = new TempDirectory();
                string root = tmp.Combine("src"), dst = tmp.Combine("dst");
                var expected = new SortedDictionary<string, string>(StringComparer.Ordinal);
                string dir = root, deep = root;
                long bytes = 0;
                Directory.CreateDirectory(Long(dir));
                int depth = rng.Next(7, 11);
                for (int d = 0; d < depth; d++)
                {
                    dir = Path.Combine(dir, new string((char)('a' + rng.Next(26)), rng.Next(25, 50)) + d);
                    Directory.CreateDirectory(Long(dir));
                    string file = Path.Combine(dir, "f" + d + ".txt"), content = "level " + d + " " + rng.Next();
                    File.WriteAllText(Long(file), content);
                    expected[file.Substring(root.Length + 1)] = content;
                    bytes += content.Length;
                    if (deep == root && dir.Length >= 270) deep = dir;
                }
                Check.True(dir.Length > 300, "trial " + trial + ": the tree is deep enough");
                try
                {
                    var found = DirectoryUtils.EnumerateFiles(root).Select(f => f.Substring(root.Length + 1)).OrderBy(f => f, StringComparer.Ordinal);
                    Check.Equal(string.Join("|", expected.Keys), string.Join("|", found), "trial " + trial + ": enumerate");

                    DirectorySummary summary = DirectoryUtils.Summarize(root);
                    Check.Equal(expected.Count, summary.FileCount, "trial " + trial + ": files");
                    Check.Equal(0, summary.InaccessibleCount, "trial " + trial + ": inaccessible");
                    Check.Equal(bytes, summary.TotalBytes, "trial " + trial + ": bytes");

                    // A doubled separator is left to Path.GetFullPath, which removes it (the exact form would keep it).
                    string doubled = deep.Substring(0, tmp.Path.Length) + @"\\" + deep.Substring(tmp.Path.Length + 1);
                    int below = expected.Keys.Count(k => Path.Combine(root, k).StartsWith(deep + @"\", StringComparison.Ordinal));
                    Check.Equal(below, DirectoryUtils.EnumerateFiles(doubled).Count(), "trial " + trial + ": doubled separator");

                    CopyResult copy = DirectoryUtils.Copy(root, dst);
                    Check.Equal(0, copy.Errors, "trial " + trial + ": copy errors");
                    Check.Equal(expected.Count, copy.FilesCopied, "trial " + trial + ": copied");
                    foreach (var e in expected)
                        Check.Equal(e.Value, File.ReadAllText(Long(Path.Combine(dst, e.Key))), "trial " + trial + ": copy of " + e.Key);

                    Check.True(DirectoryUtils.Delete(dst), "trial " + trial + ": delete");
                    Check.False(Directory.Exists(Long(dst)), "trial " + trial + ": delete left the tree");
                }
                finally { tmp.Dispose(); }
                bool left = Directory.Exists(Long(tmp.Path));
                if (left) DeleteLong(tmp.Path);
                Check.False(left, "trial " + trial + ": TempDirectory left the tree");
            }
        }

        private static string Long(string path) => @"\\?\" + path;

        private static void DeleteLong(string dir)
        {
            foreach (string f in Directory.GetFiles(Long(dir))) File.Delete(f);
            foreach (string d in Directory.GetDirectories(Long(dir))) DeleteLong(d.Substring(4));
            Directory.Delete(Long(dir));
        }

        // ---------- AtomicFile: a symbolic link to a missing file ----------

        // .NET Framework could not open through a link whose target is missing, fell back to the link itself, and File.Replace
        // refused it: "does not support the current operation on symbolic links". .NET 8 writes through and keeps the link.
        public void AtomicFile_BrokenFileLink_WritesThroughToTarget()
        {
            if (!TestPlatform.IsWindows) return;
            var rng = new Random(3223);
            using var tmp = new TempDirectory();
            Directory.CreateDirectory(tmp.Combine("sub"));
            using var away = new AwayFromDrive(tmp.Path);
            for (int trial = 0; trial < 10; trial++)
            {
                string target = tmp.Combine("t" + trial + ".txt");
                string link = tmp.Combine("sub\\l" + trial + ".txt");
                string spec;
                switch (trial % 4)
                {
                    case 0: spec = target; break;                                   // absolute
                    case 1: spec = "..\\t" + trial + ".txt"; break;                 // relative to the link's folder
                    case 2: spec = target.Substring(2); break;                      // rooted on the link's drive
                    default:                                                        // a link to a link to the missing file
                        spec = tmp.Combine("m" + trial + ".txt");
                        if (!TryCreateFileLink(spec, target)) return;
                        break;
                }
                if (!TryCreateFileLink(link, spec)) return;   // no symbolic link privilege here
                bool backup = rng.Next(2) == 0;
                string content = "new " + rng.Next();
                AtomicFile.WriteAllText(link, content, backup: backup);
                Check.Equal(content, File.ReadAllText(target), "trial " + trial + ": target");
                Check.True(IsLink(link), "trial " + trial + ": the link is kept");
                Check.Equal(content, File.ReadAllText(link), "trial " + trial + ": through the link");
                Check.False(File.Exists(link + ".bak"), "trial " + trial + ": no backup beside the link");

                // A second write replaces the target that now exists, with its backup beside it.
                AtomicFile.WriteAllText(link, content + "2", backup: true);
                Check.Equal(content + "2", File.ReadAllText(target), "trial " + trial + ": second write");
                Check.Equal(content, File.ReadAllText(target + ".bak"), "trial " + trial + ": backup");
            }

            // A loop fails, naming the cause rather than blaming "this application".
            string a = tmp.Combine("loopA.txt"), b = tmp.Combine("loopB.txt");
            if (!TryCreateFileLink(a, b) || !TryCreateFileLink(b, a)) return;
            var ex = Check.Throws<IOException>(() => AtomicFile.WriteAllText(a, "x"));
            Check.True(ex.Message.IndexOf("resolve", StringComparison.OrdinalIgnoreCase) >= 0, ex.Message);
        }

#if !NETFRAMEWORK
        // ---------- JsonFile and SettingsStore: a link to a missing target rooted on the drive ----------

        // ResolveLinkTarget joined a missing target rooted on the drive ("\dir\file") onto the link's folder, and Save made
        // that folder tree under the link's folder and wrote the file there: the target was never written.
        public void JsonFileAndSettingsStore_LinkToMissingDriveRootedTarget_WriteTheTarget()
        {
            if (!TestPlatform.IsWindows) return;
            var rng = new Random(3224);
            using var tmp = new TempDirectory();
            Directory.CreateDirectory(tmp.Combine("sub"));
            using var away = new AwayFromDrive(tmp.Path);
            string first = tmp.Path.Substring(3, tmp.Path.IndexOf('\\', 3) - 3);
            for (int trial = 0; trial < 6; trial++)
            {
                string target = tmp.Combine("j" + trial + ".json"), link = tmp.Combine("sub\\j" + trial + ".json");
                if (!TryCreateFileLink(link, target.Substring(2))) return;
                int value = rng.Next();
                if (trial % 2 == 0)
                {
                    JsonFile.Save(link, new Box { N = value });
                }
                else
                {
                    var store = ToolBelt.Configuration.SettingsStore<Box>.LoadFrom(link);
                    store.Value.N = value;
                    store.Save();
                }
                Check.False(Directory.Exists(tmp.Combine("sub\\" + first)), "trial " + trial + ": written under the link's folder");
                Check.Equal(value, JsonFile.Load<Box>(target).N, "trial " + trial + ": target");
                Check.True(IsLink(link), "trial " + trial + ": the link is kept");
            }
        }

        public sealed class Box { public int N { get; set; } }
#endif

        // ---------- ZipUtils: Info-ZIP's Unicode Path field ----------

        // A name stored without the UTF-8 flag beside a Unicode Path field (0x7075) read in code page 437, so "é.txt" was
        // listed as "├⌐.txt" and ReadEntryBytes("é.txt") returned null, where unzip and Python read the field. The field is
        // used only while its CRC matches the stored name and the flag is clear, and it survives AddOrReplaceEntry.
        public void Zip_UnicodePathField_NamesTheEntry()
        {
            var rng = new Random(3225);
            string[] pool = { "é", "ü", "ñ", "日本", "Ω", "😀", "Ж" };
            using var tmp = new TempDirectory();
            for (int trial = 0; trial < 16; trial++)
            {
                var unicode = new StringBuilder();
                var ascii = new StringBuilder();
                for (int k = rng.Next(1, 4); k > 0; k--) { unicode.Append(pool[rng.Next(pool.Length)]); ascii.Append('_'); }
                string tail = "-" + trial + ".txt";
                string name = unicode + tail, substitute = ascii + tail;
                byte[] utf8 = Encoding.UTF8.GetBytes(name), plain = Encoding.ASCII.GetBytes(substitute);
                int kind = trial % 4;   // 0: UTF-8 bytes, flag clear; 1: an ASCII stand-in; 2: a stale field (or version); 3: flag set
                byte[] stored = kind == 0 || kind == 3 ? utf8 : plain;
                string field = kind == 3 ? "other" + tail : name;
                uint crc = Crc(stored) + (kind == 2 ? 1u : 0u);
                string expected = kind == 2 ? substitute : name;
                byte[] data = Encoding.ASCII.GetBytes("data " + rng.Next());
                string zip = tmp.Combine("u" + trial + ".zip");
                File.WriteAllBytes(zip, HandZip(
                    new HandEntry(stored, kind == 3 ? 0x800 : 0, UnicodeField(trial % 8 == 6 ? 2 : 1, trial % 8 == 6 ? Crc(stored) : crc, field), data),
                    new HandEntry(Encoding.ASCII.GetBytes("plain.txt"), 0, new byte[0], new byte[] { 1, 2 })));
                string at = "trial " + trial + " (" + kind + ")";
                Check.Equal(expected + "|plain.txt", string.Join("|", ZipUtils.ListEntries(zip)), at + ": list");
                Check.Equal(Convert.ToBase64String(data), Convert.ToBase64String(ZipUtils.ReadEntryBytes(zip, expected) ?? new byte[0]), at + ": read");
                string outDir = tmp.Combine("x" + trial);
                ZipUtils.ExtractToDirectory(zip, outDir);
                Check.Equal(Convert.ToBase64String(data), Convert.ToBase64String(File.ReadAllBytes(Path.Combine(outDir, expected))), at + ": extract");

                ZipUtils.AddOrReplaceEntry(zip, "plain.txt", new byte[] { 3 });
                Check.Equal(expected + "|plain.txt", string.Join("|", ZipUtils.ListEntries(zip)), at + ": list after a rewrite");
                Check.Equal(Convert.ToBase64String(data), Convert.ToBase64String(ZipUtils.ReadEntryBytes(zip, expected) ?? new byte[0]), at + ": read after a rewrite");
            }
        }

        private static byte[] UnicodeField(int version, uint crc, string name)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(name);
            var field = new byte[9 + utf8.Length];
            BitConverter.GetBytes((ushort)0x7075).CopyTo(field, 0);
            BitConverter.GetBytes((ushort)(5 + utf8.Length)).CopyTo(field, 2);
            field[4] = (byte)version;
            BitConverter.GetBytes(crc).CopyTo(field, 5);
            utf8.CopyTo(field, 9);
            return field;
        }

        private sealed class HandEntry
        {
            public HandEntry(byte[] name, int flags, byte[] extra, byte[] data) { Name = name; Flags = flags; Extra = extra; Data = data; }
            public byte[] Name { get; }
            public int Flags { get; }
            public byte[] Extra { get; }
            public byte[] Data { get; }
        }

        // A stored zip written field by field, the extra field in both headers.
        private static byte[] HandZip(params HandEntry[] entries)
        {
            var body = new MemoryStream();
            var central = new MemoryStream();
            var w = new BinaryWriter(body);
            var c = new BinaryWriter(central);
            foreach (HandEntry e in entries)
            {
                uint offset = (uint)body.Position, crc = Crc(e.Data);
                w.Write(0x04034B50u); w.Write((ushort)20); w.Write((ushort)e.Flags); w.Write((ushort)0);
                w.Write((ushort)0); w.Write((ushort)0x5021); w.Write(crc); w.Write((uint)e.Data.Length); w.Write((uint)e.Data.Length);
                w.Write((ushort)e.Name.Length); w.Write((ushort)e.Extra.Length); w.Write(e.Name); w.Write(e.Extra); w.Write(e.Data);
                c.Write(0x02014B50u); c.Write((ushort)20); c.Write((ushort)20); c.Write((ushort)e.Flags); c.Write((ushort)0);
                c.Write((ushort)0); c.Write((ushort)0x5021); c.Write(crc); c.Write((uint)e.Data.Length); c.Write((uint)e.Data.Length);
                c.Write((ushort)e.Name.Length); c.Write((ushort)e.Extra.Length); c.Write((ushort)0); c.Write((ushort)0);
                c.Write((ushort)0); c.Write(0u); c.Write(offset); c.Write(e.Name); c.Write(e.Extra);
            }
            w.Flush(); c.Flush();
            uint cdOffset = (uint)body.Position;
            w.Write(central.ToArray());
            w.Write(0x06054B50u); w.Write((ushort)0); w.Write((ushort)0); w.Write((ushort)entries.Length); w.Write((ushort)entries.Length);
            w.Write((uint)central.Length); w.Write(cdOffset); w.Write((ushort)0);
            w.Flush();
            return body.ToArray();
        }

        private static uint Crc(byte[] bytes)
        {
            uint c = 0xFFFFFFFF;
            foreach (byte b in bytes)
            {
                c ^= b;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            }
            return ~c;
        }

        // ---------- ZipUtils.AddOrReplaceEntry: a self-extractor ----------

        // Both rewrites write a fresh archive, so a self-extractor (a program, then a zip whose offsets count from the file's
        // start) lost its program: 4205 bytes became 198, a plain zip. The program is kept, once, through repeated updates,
        // on the streamed rewrite and the in-memory one (a code-page name forces it on .NET 8).
        public void Zip_SelfExtractor_KeepsItsProgram()
        {
            var rng = new Random(3226);
            using var tmp = new TempDirectory();
            for (int trial = 0; trial < 8; trial++)
            {
                var stub = new byte[rng.Next(64, 6000)];
                rng.NextBytes(stub);
                stub[0] = (byte)'M'; stub[1] = (byte)'Z';
                bool codePage = trial % 2 == 1;
                var expected = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                var order = new List<string>();
                string zip = tmp.Combine("s" + trial + ".exe");
                using (var fs = new FileStream(zip, FileMode.CreateNew))
                {
                    fs.Write(stub, 0, stub.Length);
                    using var archive = codePage
                        ? new ZipArchive(fs, ZipArchiveMode.Create, true, Encoding.GetEncoding(28591))
                        : new ZipArchive(fs, ZipArchiveMode.Create, true);
                    int count = rng.Next(1, 4);
                    for (int i = 0; i < count; i++)
                    {
                        string stored = (codePage && i == 0 ? "café" : "e") + i + ".bin";
                        string read = codePage && i == 0 ? "cafΘ" + i + ".bin" : stored;   // 0xE9 in code page 437
                        var data = new byte[rng.Next(0, 3000)];
                        for (int k = 0; k < data.Length; k++) data[k] = (byte)rng.Next(4);
                        ZipArchiveEntry e = archive.CreateEntry(stored, rng.Next(2) == 0 ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
                        using (Stream s = e.Open()) s.Write(data, 0, data.Length);
                        expected[read] = data;
                        order.Add(read);
                    }
                }
                for (int update = 0; update < 3; update++)
                {
                    string name = rng.Next(2) == 0 ? order[rng.Next(order.Count)] : "n" + update + ".bin";
#if NETFRAMEWORK
                    // Its update mode cannot write a name past ASCII beside code-page names (refused, as documented).
                    if (name.Any(ch => ch > 0x7F)) name = "r" + update + ".bin";
#endif
                    var data = new byte[rng.Next(0, 2000)];
                    rng.NextBytes(data);
                    ZipUtils.AddOrReplaceEntry(zip, name, data);
                    order.Remove(name);
                    order.Add(name);
                    expected[name] = data;
                    string at = "trial " + trial + ", update " + update;

                    byte[] all = File.ReadAllBytes(zip);
                    Check.True(all.Length > stub.Length, at + ": length");
                    Check.Equal(Convert.ToBase64String(stub), Convert.ToBase64String(all.Take(stub.Length).ToArray()), at + ": the program");
                    Check.Equal(0x04034B50u, BitConverter.ToUInt32(all, stub.Length), at + ": the first entry right after it");
                    Check.Equal(string.Join("|", order), string.Join("|", ZipUtils.ListEntries(zip)), at + ": list");
                    foreach (var e in expected)
                        Check.Equal(Convert.ToBase64String(e.Value), Convert.ToBase64String(ZipUtils.ReadEntryBytes(zip, e.Key) ?? new byte[] { 0xFF }), at + ": " + e.Key);
                    using var check = new ZipArchive(new MemoryStream(all), ZipArchiveMode.Read);
                    Check.Equal(order.Count, check.Entries.Count, at + ": ZipArchive reads it");
                }
            }
        }

        // A target rooted on the drive ("\dir\file") is on the link's drive, not the current directory's: the current
        // directory moves to another fixed drive, where there is one, so a path resolved against it is caught.
        private sealed class AwayFromDrive : IDisposable
        {
            private readonly string _saved = Environment.CurrentDirectory;

            public AwayFromDrive(string path)
            {
                string root = Path.GetPathRoot(path)!;
                foreach (DriveInfo d in DriveInfo.GetDrives())
                    if (d.DriveType == DriveType.Fixed && d.IsReady && !string.Equals(d.RootDirectory.FullName, root, StringComparison.OrdinalIgnoreCase))
                    {
                        Environment.CurrentDirectory = d.RootDirectory.FullName;
                        return;
                    }
            }

            public void Dispose() => Environment.CurrentDirectory = _saved;
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateSymbolicLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern byte CreateSymbolicLink(string link, string target, int flags);

        // A file symbolic link, which may point at a missing file (2: allowed without elevation in developer mode).
        private static bool TryCreateFileLink(string link, string target) =>
            CreateSymbolicLink(link, target, 2) != 0 && (File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0;

        private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    }
}
