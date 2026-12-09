using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using ToolBelt.IO;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.IO
{
    /// <summary>Regressions from review round 321 (IO, twenty-second pass): each test failed before its fix.</summary>
    public sealed class IOReview321Tests
    {
        // The framework's own code page 437, as an independent reference (no global provider registration).
#if NETFRAMEWORK
        private static readonly Encoding Reference = Encoding.GetEncoding(437);
#else
        private static readonly Encoding Reference = CodePagesEncodingProvider.Instance.GetEncoding(437)!;
#endif

        // ---------- ZipUtils: names stored in code page 437 ----------

        // Without the UTF-8 flag a name is in code page 437. .NET read every byte past ASCII as U+FFFD (.NET Framework: as
        // ANSI 1252), so "é1.txt" and "è1.txt" became one name: listed twice, read as one, and extraction dropped a file.
        public void Zip_CodePageNames_ListReadAndExtractExactly()
        {
            var rng = new Random(321);
            using var tmp = new TempDirectory();
            for (int trial = 0; trial < 12; trial++)
            {
                var names = new List<string>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int count = rng.Next(2, 7);
                while (names.Count < count)
                {
                    var bytes = new byte[rng.Next(1, 9)];
                    for (int i = 0; i < bytes.Length; i++)
                        bytes[i] = rng.Next(3) == 0 ? (byte)('a' + rng.Next(26)) : (byte)rng.Next(0x80, 0x100);
                    if (names.Count < 2) bytes = new[] { (byte)(names.Count == 0 ? 0x80 + trial : 0xFF - trial) };   // both ends of the table
                    string name = Reference.GetString(bytes) + trial + ".txt";
                    if (seen.Add(name)) names.Add(name);
                }
                var contents = names.Select(n => "content " + rng.Next() + " of " + n).ToList();

                string zip = tmp.Combine("cp" + trial + ".zip");
                using (var fs = new FileStream(zip, FileMode.Create))
                using (var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false, entryNameEncoding: Reference))
                    for (int i = 0; i < names.Count; i++)
                        using (var w = new StreamWriter(archive.CreateEntry(names[i]).Open(), new UTF8Encoding(false)))
                            w.Write(contents[i]);
                Check.Equal(0, FlagBits(zip) & 0x800, "trial " + trial + ": the names must be stored in the code page");

                Check.Equal(string.Join("|", names), string.Join("|", ZipUtils.ListEntries(zip)), "trial " + trial + ": list");
                for (int i = 0; i < names.Count; i++)
                    Check.Equal(contents[i], ZipUtils.ReadEntryText(zip, names[i]), "trial " + trial + ": read " + names[i]);
                string dest = tmp.Combine("out" + trial);
                ZipUtils.ExtractToDirectory(zip, dest);
                Check.Equal(names.Count, Directory.GetFiles(dest).Length, "trial " + trial + ": files extracted");
                for (int i = 0; i < names.Count; i++)
                    Check.Equal(contents[i], File.ReadAllText(Path.Combine(dest, names[i])), "trial " + trial + ": extracted " + names[i]);
            }

            // A flagged (UTF-8) name still reads as UTF-8.
            string utf8 = tmp.Combine("utf8.zip");
            using (var fs = new FileStream(utf8, FileMode.Create))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
                using (var w = new StreamWriter(archive.CreateEntry("\u00E9\u4E2D.txt").Open())) w.Write("x");
            Check.Equal("\u00E9\u4E2D.txt", ZipUtils.ListEntries(utf8).Single());
            Check.Equal("x", ZipUtils.ReadEntryText(utf8, "\u00E9\u4E2D.txt"));
        }

        // A central directory whose recorded size stops inside the last name: the names are read from it, and must not run
        // past it (IndexOutOfRangeException); the archive reads as .NET reads it, or is refused as invalid.
        public void Zip_CodePageNames_ShortCentralDirectory_NoIndexError()
        {
            using var tmp = new TempDirectory();
            string zip = tmp.Combine("short.zip");
            using (var fs = new FileStream(zip, FileMode.Create))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false, entryNameEncoding: Reference))
                using (var w = new StreamWriter(archive.CreateEntry(Reference.GetString(new byte[] { 0x82, 0x8A, 0x90 }) + "long-name.txt").Open())) w.Write("x");
            byte[] good = File.ReadAllBytes(zip);
            int eocd = good.Length - 22;
            Check.Equal(0x06054B50, BitConverter.ToInt32(good, eocd));
            for (int cut = 1; cut <= 12; cut++)
            {
                byte[] b = (byte[])good.Clone();
                int size = BitConverter.ToInt32(b, eocd + 12) - cut;
                BitConverter.GetBytes(size).CopyTo(b, eocd + 12);
                File.WriteAllBytes(zip, b);
                try { ZipUtils.ListEntries(zip); }
                catch (Exception ex) when (ex is InvalidDataException || ex is IOException) { }
            }
        }

        // AddOrReplaceEntry matched the entry to replace by .NET's reading of the name, so replacing a code-page name that
        // ListEntries gave left the old entry and added a second of the same name.
        public void Zip_ReplaceCodePageName_ReplacesIt()
        {
            var rng = new Random(3212);
            using var tmp = new TempDirectory();
            for (int trial = 0; trial < 8; trial++)
            {
                var names = new List<string>();
                while (names.Count < 3)
                {
                    var bytes = new byte[rng.Next(1, 6)];
                    for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)rng.Next(0x80, 0x100);
                    string name = Reference.GetString(bytes) + trial + "-" + names.Count + ".txt";
                    names.Add(name);
                }
                // An ASCII name too: .NET Framework can replace that one, and must keep the code-page names as they are.
                names.Insert(rng.Next(names.Count + 1), "plain" + trial + ".txt");
                string zip = tmp.Combine("r" + trial + ".zip");
                using (var fs = new FileStream(zip, FileMode.Create))
                using (var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false, entryNameEncoding: Reference))
                    foreach (string n in names)
                        using (var w = new StreamWriter(archive.CreateEntry(n).Open(), new UTF8Encoding(false))) w.Write("old " + n);

                // Each entry made by a different "host": the rewrite must put back the kept entries' values, matched by name.
                var madeBy = names.Select((n, i) => (ushort)(0x0314 + i)).ToList();
                SetMadeBy(zip, madeBy);

                string victim = trial % 2 == 0 ? "plain" + trial + ".txt" : names[rng.Next(names.Count)];
                try { ZipUtils.AddOrReplaceEntry(zip, victim, Encoding.UTF8.GetBytes("new")); }
                catch (NotSupportedException) when (IsNetFramework && victim[0] > 0x7F) { continue; }   // documented: it cannot mix the two
                var listed = ZipUtils.ListEntries(zip);
                Check.Equal(names.Count, listed.Count, "trial " + trial + ": " + string.Join("|", listed));
                foreach (string n in names)
                    Check.Equal(n == victim ? "new" : "old " + n, ZipUtils.ReadEntryText(zip, n), "trial " + trial + ": " + n);
                var kept = madeBy.Where((m, i) => names[i] != victim).Select(m => (int)m).ToList();
                Check.Equal(string.Join(",", kept), string.Join(",", GetMadeBy(zip).Take(kept.Count)), "trial " + trial + ": made by");
            }
        }

#if NETFRAMEWORK
        private const bool IsNetFramework = true;
#else
        private const bool IsNetFramework = false;
#endif

        // The "version made by" of each central directory record, in order (the contents are short text, holding no signature).
        private static List<int> GetMadeBy(string zip)
        {
            byte[] b = File.ReadAllBytes(zip);
            var values = new List<int>();
            for (int i = 0; i + 6 <= b.Length; i++)
                if (b[i] == 0x50 && b[i + 1] == 0x4B && b[i + 2] == 1 && b[i + 3] == 2) values.Add(b[i + 4] | (b[i + 5] << 8));
            return values;
        }

        private static void SetMadeBy(string zip, List<ushort> values)
        {
            byte[] b = File.ReadAllBytes(zip);
            for (int i = 0, k = 0; i + 6 <= b.Length && k < values.Count; i++)
                if (b[i] == 0x50 && b[i + 1] == 0x4B && b[i + 2] == 1 && b[i + 3] == 2)
                {
                    b[i + 4] = (byte)values[k];
                    b[i + 5] = (byte)(values[k++] >> 8);
                }
            File.WriteAllBytes(zip, b);
        }

        // The OR of every central directory entry's general-purpose flags.
        private static int FlagBits(string zip)
        {
            byte[] b = File.ReadAllBytes(zip);
            int flags = 0;
            for (int i = 0; i + 10 <= b.Length; i++)
                if (b[i] == 0x50 && b[i + 1] == 0x4B && b[i + 2] == 1 && b[i + 3] == 2) flags |= b[i + 8] | (b[i + 9] << 8);
            return flags;
        }

        // ---------- StreamUtils: a buffer past the largest byte array ----------

        // Only bufferSize < 1 was refused, so int.MaxValue threw OutOfMemoryException (no ParamName) from the allocation.
        public void CopyWithProgress_HugeBuffer_IsArgumentOutOfRange()
        {
            foreach (int size in new[] { int.MaxValue, 0x7FFFFFC8, int.MaxValue - 1 })
            {
                var ex = Check.Throws<ArgumentOutOfRangeException>(
                    () => StreamUtils.CopyWithProgress(new MemoryStream(new byte[4]), new MemoryStream(), bufferSize: size), "size " + size);
                Check.Equal("bufferSize", ex.ParamName, "size " + size);
            }
            var rng = new Random(3211);
            for (int trial = 0; trial < 20; trial++)
            {
                var data = new byte[rng.Next(0, 5000)];
                rng.NextBytes(data);
                var target = new MemoryStream();
                Check.Equal((long)data.Length, StreamUtils.CopyWithProgress(new MemoryStream(data), target, bufferSize: rng.Next(1, 3000)));
                Check.True(data.SequenceEqual(target.ToArray()), "trial " + trial);
            }
        }
    }
}
