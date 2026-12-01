using System;
using System.Collections.Generic;
#if !NETFRAMEWORK
using System.Formats.Tar;
#endif
using System.IO;
using System.IO.Compression;
using System.Text;
using ToolBelt.IO;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.IO
{
    /// <summary>Regressions from review round 240 (IO, fifteenth pass): each test failed before its fix.</summary>
    public sealed class IOReview240Tests
    {
        private static string NewFolder()
        {
            string dir = Path.Combine(Path.GetTempPath(), "tb240-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        // ---------- ZipUtils ----------

        private static string Zip(string dir, params (string Name, string Text, int Attributes)[] entries)
        {
            string path = Path.Combine(dir, "a.zip");
            using (var fs = new FileStream(path, FileMode.CreateNew))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
                foreach (var (name, text, attributes) in entries)
                {
                    ZipArchiveEntry e = archive.CreateEntry(name);
                    e.ExternalAttributes = attributes;
                    using (var w = new StreamWriter(e.Open(), new UTF8Encoding(false))) w.Write(text);
                }
            return path;
        }

        // Without overwrite, a second entry of a name the extraction had just written threw part way, leaving the first,
        // though ReadEntryText (documented as matching extraction) gives the last.
        public void Zip_DuplicateNames_LeaveTheLast()
        {
            string dir = NewFolder();
            try
            {
                string zip = Zip(dir, ("a.txt", "first", 0), ("b.txt", "b", 0), ("a.txt", "second", 0));
                string outDir = Path.Combine(dir, "out");
                ZipUtils.ExtractToDirectory(zip, outDir);
                Check.Equal("second", File.ReadAllText(Path.Combine(outDir, "a.txt")));
                Check.Equal("b", File.ReadAllText(Path.Combine(outDir, "b.txt")));
                Check.Equal(ZipUtils.ReadEntryText(zip, "a.txt"), File.ReadAllText(Path.Combine(outDir, "a.txt")));
                // A file there before is still guarded.
                Check.Throws<IOException>(() => ZipUtils.ExtractToDirectory(zip, outDir));
            }
            finally { Directory.Delete(dir, true); }
        }

        // A Unix symbolic link entry (mode 0120777 in the high half) was written as a file holding the link's target.
        public void Zip_LinkEntry_IsRefusedOrSkipped()
        {
            string dir = NewFolder();
            try
            {
                int link = unchecked((int)0xA1FF0000), file = unchecked((int)0x81A40000);
                string zip = Zip(dir, ("ok.txt", "ok", file), ("ln", "/etc/passwd", link));
                string outDir = Path.Combine(dir, "out");
                Check.Throws<InvalidDataException>(() => ZipUtils.ExtractToDirectory(zip, outDir));
                Check.False(File.Exists(Path.Combine(outDir, "ln")), "the link was written as a file");
                string skipped = Path.Combine(dir, "skipped");
                ZipUtils.ExtractToDirectory(zip, skipped, skipLinks: true);
                Check.Equal("ok", File.ReadAllText(Path.Combine(skipped, "ok.txt")));
                Check.False(File.Exists(Path.Combine(skipped, "ln")), "a skipped link was written");
            }
            finally { Directory.Delete(dir, true); }
        }

#if !NETFRAMEWORK
        // ---------- TarUtils ----------

        // A tar entry cannot be dated before 1970: a file or empty folder dated earlier threw, and no archive was made.
        public void Tar_TimesBefore1970_AreStoredAs1970()
        {
            string dir = NewFolder();
            try
            {
                string src = Path.Combine(dir, "src");
                Directory.CreateDirectory(Path.Combine(src, "empty"));
                File.WriteAllText(Path.Combine(src, "old.txt"), "old");
                File.WriteAllText(Path.Combine(src, "new.txt"), "new");
                var old = new DateTime(1969, 12, 31, 23, 59, 59, DateTimeKind.Utc);
                var recent = new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);
                File.SetLastWriteTimeUtc(Path.Combine(src, "old.txt"), old);
                File.SetLastWriteTimeUtc(Path.Combine(src, "new.txt"), recent);
                Directory.SetLastWriteTimeUtc(Path.Combine(src, "empty"), new DateTime(1601, 1, 2, 0, 0, 0, DateTimeKind.Utc));
                string tar = Path.Combine(dir, "a.tar");
                TarUtils.CreateFromDirectory(src, tar);
                var times = new Dictionary<string, DateTimeOffset>();
                using (var reader = new TarReader(File.OpenRead(tar)))
                    for (TarEntry? e; (e = reader.GetNextEntry()) != null;) times[e.Name] = e.ModificationTime;
                Check.Equal(DateTimeOffset.UnixEpoch, times["old.txt"]);
                Check.Equal(DateTimeOffset.UnixEpoch, times["empty/"]);
                Check.Equal(new DateTimeOffset(recent), times["new.txt"]);
            }
            finally { Directory.Delete(dir, true); }
        }

        // The same for tar: the second entry of a name threw without overwrite, leaving the first.
        public void Tar_DuplicateNames_LeaveTheLast()
        {
            string dir = NewFolder();
            try
            {
                string tar = Path.Combine(dir, "a.tar");
                using (var fs = File.Create(tar))
                using (var writer = new TarWriter(fs, TarEntryFormat.Pax))
                    foreach (var (name, text) in new[] { ("a.txt", "first"), ("b.txt", "b"), ("a.txt", "second") })
                        writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text)) });
                string outDir = Path.Combine(dir, "out");
                TarUtils.ExtractToDirectory(tar, outDir);
                Check.Equal("second", File.ReadAllText(Path.Combine(outDir, "a.txt")));
                Check.Equal("b", File.ReadAllText(Path.Combine(outDir, "b.txt")));
                Check.Throws<IOException>(() => TarUtils.ExtractToDirectory(tar, outDir));
            }
            finally { Directory.Delete(dir, true); }
        }
#endif

        // ---------- TempDirectory ----------

        // Files and subfolders had ReadOnly cleared on the way, the root did not: a read-only root was left behind, empty.
        public void TempDirectory_ReadOnlyRoot_IsDeleted()
        {
            if (Path.DirectorySeparatorChar != '\\') return;   // ReadOnly on a folder blocks deletion only on Windows
            var temp = new TempDirectory();
            string root = temp.Path;
            try
            {
                File.WriteAllText(Path.Combine(root, "a.txt"), "a");
                Directory.CreateDirectory(Path.Combine(root, "sub"));
                File.SetAttributes(root, File.GetAttributes(root) | FileAttributes.ReadOnly);
                temp.Dispose();
                Check.False(Directory.Exists(root), "the root was left behind");
            }
            finally
            {
                if (Directory.Exists(root))
                {
                    File.SetAttributes(root, FileAttributes.Normal);
                    Directory.Delete(root, true);
                }
            }
        }
    }
}
