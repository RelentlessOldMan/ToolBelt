using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using ToolBelt.IO;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.IO
{
    /// <summary>Regressions from review round 318 (IO, nineteenth pass): each test failed before its fix.</summary>
    public sealed class IOReview318Tests
    {
        // ---------- ZipUtils: an entry's CRC-32 and size checked against its data ----------

        private static string TempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "toolbelt-zip318-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        // Where an entry's fields sit: its central-directory record and its local header (no archive comment, no zip64).
        private static (int Central, int Local) Records(byte[] zip, int index)
        {
            int eocd = zip.Length - 22;
            Check.Equal(0x06054B50u, BitConverter.ToUInt32(zip, eocd));
            int at = (int)BitConverter.ToUInt32(zip, eocd + 16);
            for (int i = 0; i < index; i++)
                at += 46 + BitConverter.ToUInt16(zip, at + 28) + BitConverter.ToUInt16(zip, at + 30) + BitConverter.ToUInt16(zip, at + 32);
            Check.Equal(0x02014B50u, BitConverter.ToUInt32(zip, at));
            int local = (int)BitConverter.ToUInt32(zip, at + 42);
            Check.Equal(0x04034B50u, BitConverter.ToUInt32(zip, local));
            return (at, local);
        }

        private static void Put(byte[] zip, int at, uint value) => Array.Copy(BitConverter.GetBytes(value), 0, zip, at, 4);

        // ZipArchive checks neither the CRC-32 nor the size it records, on .NET 8 or .NET Framework: an entry with one CRC
        // bit flipped extracted as good (and replaced a good file with overwrite), and one claiming 2000 bytes that inflated
        // to 1000 was written as 1000. Over random archives of stored and deflated entries, with no damage, a flipped CRC
        // bit, a changed size or (stored) a changed data byte, ReadEntryBytes and ExtractToDirectory return the exact bytes
        // of an intact entry and refuse a damaged one with InvalidDataException, leaving an existing file as it was; and
        // AddOrReplaceEntry keeps a damaged entry damaged rather than copying it under a fresh CRC.
        public void Zip_DamagedEntry_Refused()
        {
            string work = TempDir();
            try
            {
                var rng = new Random(3181);
                for (int trial = 0; trial < 300; trial++)
                {
                    int count = rng.Next(1, 4);
                    var contents = new byte[count][];
                    var stored = new bool[count];
                    string zipPath = Path.Combine(work, "t" + trial + ".zip");
                    using (var fs = new FileStream(zipPath, FileMode.CreateNew))
                    using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
                    {
                        for (int i = 0; i < count; i++)
                        {
                            int length = rng.Next(0, 3000);
                            if (rng.Next(2) == 0) { contents[i] = new byte[length]; rng.NextBytes(contents[i]); }
                            else contents[i] = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Range(0, length).Select(k => (char)('a' + rng.Next(3))))).Take(length).ToArray();
                            stored[i] = rng.Next(2) == 0;
                            ZipArchiveEntry entry = archive.CreateEntry("e" + i + ".bin", stored[i] ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
                            using Stream s = entry.Open();
                            s.Write(contents[i], 0, contents[i].Length);
                        }
                    }
                    byte[] zip = File.ReadAllBytes(zipPath);
                    int victim = rng.Next(count);
                    var (central, local) = Records(zip, victim);
                    bool deflated = BitConverter.ToUInt16(zip, central + 10) == 8;
                    uint size = BitConverter.ToUInt32(zip, central + 24);
                    Check.Equal((uint)contents[victim].Length, size);
                    int kind = rng.Next(4);
                    if (kind == 2 && !deflated) kind = 1;
                    if (kind == 3 && (deflated || size == 0)) kind = 1;
                    if (kind == 1)
                    {
                        uint crc = BitConverter.ToUInt32(zip, central + 16) ^ (1u << rng.Next(32));
                        Put(zip, central + 16, crc);
                        Put(zip, local + 14, crc);
                    }
                    else if (kind == 2)
                    {
                        long claimed = size + (rng.Next(2) == 0 ? -1 : 1) * rng.Next(1, 60);
                        if (claimed < 0) claimed = size + 7;
                        Put(zip, central + 24, (uint)claimed);
                        Put(zip, local + 22, (uint)claimed);
                    }
                    else if (kind == 3)
                    {
                        int data = local + 30 + BitConverter.ToUInt16(zip, local + 26) + BitConverter.ToUInt16(zip, local + 28);
                        zip[data + rng.Next((int)size)] ^= (byte)(1 << rng.Next(8));
                    }
                    File.WriteAllBytes(zipPath, zip);
                    bool damaged = kind != 0;
                    string label = "trial " + trial + " kind " + kind + (deflated ? " deflated" : " stored") + " size " + size;

                    for (int i = 0; i < count; i++)
                    {
                        if (i == victim && damaged)
                            Check.Throws<InvalidDataException>(() => ZipUtils.ReadEntryBytes(zipPath, "e" + i + ".bin"), label);
                        else
                            Check.True(contents[i].SequenceEqual(ZipUtils.ReadEntryBytes(zipPath, "e" + i + ".bin")!), label + " entry " + i);
                    }

                    string dest = Path.Combine(work, "d" + trial);
                    Directory.CreateDirectory(dest);
                    string existing = Path.Combine(dest, "e" + victim + ".bin");
                    File.WriteAllText(existing, "good");
                    if (damaged)
                    {
                        Check.Throws<InvalidDataException>(() => ZipUtils.ExtractToDirectory(zipPath, dest, overwrite: true), label);
                        Check.Equal("good", File.ReadAllText(existing), label);
                    }
                    else
                    {
                        ZipUtils.ExtractToDirectory(zipPath, dest, overwrite: true);
                        for (int i = 0; i < count; i++)
                            Check.True(contents[i].SequenceEqual(File.ReadAllBytes(Path.Combine(dest, "e" + i + ".bin"))), label + " extracted " + i);
                    }

                    if (trial % 5 == 0)
                    {
                        ZipUtils.AddOrReplaceEntry(zipPath, "new.txt", Encoding.ASCII.GetBytes("n" + trial));
                        Check.Equal("n" + trial, ZipUtils.ReadEntryText(zipPath, "new.txt"), label);
                        if (damaged) Check.Throws<InvalidDataException>(() => ZipUtils.ReadEntryBytes(zipPath, "e" + victim + ".bin"), label + " after add");
                        else Check.True(contents[victim].SequenceEqual(ZipUtils.ReadEntryBytes(zipPath, "e" + victim + ".bin")!), label + " after add");
                    }
                }
            }
            finally
            {
                try { Directory.Delete(work, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        // ---------- AtomicFile: a read-only backup ----------

        // With backup set, an existing read-only .bak failed the replace with "Unable to remove the file to be replaced",
        // naming the target, which was writable. The error now names the backup, and nothing changes.
        public void AtomicFile_ReadOnlyBackup_NamedInError()
        {
            if (Path.DirectorySeparatorChar != '\\') return;
            string work = TempDir();
            string target = Path.Combine(work, "h.txt"), bak = target + ".bak";
            try
            {
                File.WriteAllText(target, "new");
                File.WriteAllText(bak, "old");
                File.SetAttributes(bak, FileAttributes.ReadOnly);
                var ex = Check.Throws<IOException>(() => AtomicFile.WriteAllText(target, "newer", backup: true));
                Check.True(ex.Message.Contains(bak), ex.Message);
                Check.Equal("new", File.ReadAllText(target));
                Check.Equal("old", File.ReadAllText(bak));
                Check.Equal(2, Directory.GetFiles(work).Length);

                File.SetAttributes(bak, FileAttributes.Normal);
                AtomicFile.WriteAllText(target, "newer", backup: true);
                Check.Equal("newer", File.ReadAllText(target));
                Check.Equal("new", File.ReadAllText(bak));
            }
            finally
            {
                try { File.SetAttributes(bak, FileAttributes.Normal); } catch (IOException) { }
                try { Directory.Delete(work, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        // ---------- FileRetention.TimestampedName: past nine collisions ----------

        // The collision suffix was the plain number, so "_10" sorted before "_2" and a burst of ten names in one second came
        // out of order. Taking names one after another in a folder, every name is new, and ordinal order is creation order.
        public void TimestampedName_ManyCollisions_SortInOrder()
        {
            string work = TempDir();
            try
            {
                var t = new DateTime(2026, 3, 5, 14, 22, 33, 120);
                foreach (bool ms in new[] { false, true })
                foreach (string ext in new[] { "csv", "" })
                {
                    string dir = Path.Combine(work, (ms ? "m" : "s") + ext.Length);
                    Directory.CreateDirectory(dir);
                    var made = new System.Collections.Generic.List<string>();
                    for (int i = 0; i < 105; i++)
                    {
                        string name = FileRetention.TimestampedName("cap", ext, t, ms, dir);
                        Check.False(File.Exists(Path.Combine(dir, name)), name);
                        File.WriteAllText(Path.Combine(dir, name), "");
                        made.Add(name);
                    }
                    var sorted = made.OrderBy(x => x, StringComparer.Ordinal).ToList();
                    for (int i = 0; i < made.Count; i++) Check.Equal(made[i], sorted[i], "position " + i);
                    string e = ext.Length == 0 ? "" : ".csv";
                    string stem = ms ? "cap_20260305_142233_120" : "cap_20260305_142233";
                    Check.Equal(stem + e, made[0]);
                    Check.Equal(stem + "_2" + e, made[1]);
                    Check.Equal(stem + "_9" + e, made[8]);
                    Check.Equal(stem + "_9_10" + e, made[9]);
                    Check.Equal(stem + "_9_99_100" + e, made[99]);
                }

                // Past the folder test: the suffixes of 2 to 2,000,000 and near int.MaxValue are in ordinal order.
                var suffix = typeof(FileRetention).GetMethod("Suffix", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
                string Of(int k) => (string)suffix.Invoke(null, new object[] { k })!;
                Check.Equal("_9_99_999_1000", Of(1000));
                string previous = Of(2);
                for (int k = 3; k <= 2_000_000; k++)
                {
                    string next = Of(k);
                    Check.True(string.CompareOrdinal(previous + ".csv", next + ".csv") < 0 && string.CompareOrdinal(previous, next) < 0, previous + " " + next);
                    previous = next;
                }
                Check.True(string.CompareOrdinal(Of(999_999_999), Of(1_000_000_000)) < 0);
                Check.True(string.CompareOrdinal(Of(int.MaxValue - 1), Of(int.MaxValue)) < 0);
            }
            finally
            {
                try { Directory.Delete(work, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }
}
