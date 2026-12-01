using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using ToolBelt.IO;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.IO
{
    /// <summary>Regressions from review round 248 (IO, sixteenth pass): each test failed before its fix.</summary>
    public sealed class IOReview248Tests
    {
        private static string NewFolder()
        {
            string dir = Path.Combine(Path.GetTempPath(), "tb248-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        // ---------- FileRetention ----------

        // "." and "" list every file (the BCL reads them as "*" on .NET), but the re-check matched them literally, so every
        // listed file was neither kept nor deleted and Prune did nothing.
        // What .NET Core lists: since round 255 FileRetention follows it on .NET Framework too, as DirectoryUtils does (whose
        // listing is checked against .NET Core's elsewhere), not the Framework's own native rules.
        internal static string[] Listed(string dir, string pattern)
#if NETFRAMEWORK
            => DirectoryUtils.EnumerateFiles(dir, pattern, directoryFilter: _ => false).ToArray();
#else
            => Directory.GetFiles(dir, pattern);
#endif

        public void FileRetention_DotAndEmptyPatterns_TakeEveryFileListed()
        {
            string dir = NewFolder();
            try
            {
                var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                for (int i = 0; i < 5; i++)
                {
                    string f = Path.Combine(dir, "f" + i + ".log");
                    File.WriteAllText(f, "x");
                    File.SetLastWriteTimeUtc(f, t0.AddHours(i));
                }
                foreach (string pattern in new[] { ".", "" })
                {
                    int listed = Listed(dir, pattern).Length;
                    var r = FileRetention.WhatIf(dir, pattern, new RetentionPolicy { MaxCount = 1 });
                    Check.Equal(listed, r.Kept.Count + r.Deleted.Count, "pattern '" + pattern + "'");
                    if (listed > 0)
                    {
                        Check.Equal(1, r.Kept.Count, "pattern '" + pattern + "'");
                        Check.True(r.Kept[0].EndsWith("f4.log", StringComparison.Ordinal), r.Kept[0]);
                    }
                }
#if !NETFRAMEWORK
                Check.Equal(5, new DirectoryInfo(dir).GetFiles(".").Length);   // the BCL fact the fix mirrors
#endif
            }
            finally { Directory.Delete(dir, true); }
        }

        // A file whose name differs from the pattern only in the case of a character outside the BMP (Deseret U+10428
        // against U+10400) was listed but never kept or deleted: the re-check folded case one UTF-16 unit at a time.
        public void FileRetention_SupplementaryCase_IsFoldedAsTheListingFolds()
        {
            string dir = NewFolder();
            try
            {
                string lower = "a" + char.ConvertFromUtf32(0x10428), upper = "a" + char.ConvertFromUtf32(0x10400);
                File.WriteAllText(Path.Combine(dir, lower), "x");
                File.WriteAllText(Path.Combine(dir, upper), "x");
                File.WriteAllText(Path.Combine(dir, "b.txt"), "x");
                string pattern = "*" + char.ConvertFromUtf32(0x10400);
                int listed = Listed(dir, pattern).Length;
                var r = FileRetention.WhatIf(dir, pattern, new RetentionPolicy { MaxCount = 0 });
                Check.Equal(listed, r.Deleted.Count + r.Kept.Count);
#if !NETFRAMEWORK
                Check.Equal(2, listed);   // .NET matches with the BCL's case-insensitive rule, pairs folded
#endif
            }
            finally { Directory.Delete(dir, true); }
        }

        // DirectoryUtils lists every file on .NET Framework and applies the pattern itself by .NET Core's rules, with the same
        // two faults: "." and "" listed nothing, and "*" + a supplementary letter missed the other case of it.
        public void DirectoryUtils_DotEmptyAndSupplementaryPatterns_ListAsDotNetCoreDoes()
        {
            string dir = NewFolder();
            try
            {
                string lower = "a" + char.ConvertFromUtf32(0x10428), upper = "a" + char.ConvertFromUtf32(0x10400);
                foreach (string name in new[] { lower, upper, "b.txt" }) File.WriteAllText(Path.Combine(dir, name), "x");
                Check.Equal(3, System.Linq.Enumerable.Count(DirectoryUtils.EnumerateFiles(dir, ".")));
                Check.Equal(3, System.Linq.Enumerable.Count(DirectoryUtils.EnumerateFiles(dir, "")));
                Check.Equal(2, System.Linq.Enumerable.Count(DirectoryUtils.EnumerateFiles(dir, "*" + char.ConvertFromUtf32(0x10400))));
                Check.Equal(2, System.Linq.Enumerable.Count(DirectoryUtils.EnumerateFiles(dir, "*" + char.ConvertFromUtf32(0x10428))));
            }
            finally { Directory.Delete(dir, true); }
        }

#if !NETFRAMEWORK
        // Differential: the re-check against FileSystemName.MatchesWin32Expression over names with surrogate pairs (the BCL
        // folds a pair only in its '*' then plain text path; half the patterns take it).
        public void FileRetention_Matches_AgreesWithTheBclOnSurrogatePairs()
        {
            var m = typeof(FileRetention).GetMethod("Matches", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            // ASCII, Latin-1 and dotless i (one unit), and capital and small Deseret and Adlam (surrogate pairs).
            string[] alphabet = { "a", "B", ".", "é", "É", "ı", "I", char.ConvertFromUtf32(0x10400), char.ConvertFromUtf32(0x10428), char.ConvertFromUtf32(0x1E900), char.ConvertFromUtf32(0x1E922) };
            var rng = new Random(2481);
            for (int trial = 0; trial < 40000; trial++)
            {
                string name = "", body = trial % 2 == 0 ? "*" : "";
                for (int i = rng.Next(1, 5); i > 0; i--) name += alphabet[rng.Next(alphabet.Length)];
                for (int i = rng.Next(1, 4); i > 0; i--) body += rng.Next(5) == 0 ? "*" : rng.Next(12) == 0 ? "<>\"".Substring(rng.Next(3), 1) : alphabet[rng.Next(alphabet.Length)];
                bool expected = System.IO.Enumeration.FileSystemName.MatchesWin32Expression(
                    System.IO.Enumeration.FileSystemName.TranslateWin32Expression(body == "." ? "*" : body), name, ignoreCase: true);   // a listing reads "." as "*"
                Check.Equal(expected, (bool)m.Invoke(null, new object[] { name, body })!, Hex(body) + " / " + Hex(name));
            }
        }

        private static string Hex(string s) => string.Join(" ", System.Linq.Enumerable.Select(s, c => ((int)c).ToString("X4")));
#endif

        // ---------- ZipUtils ----------

        // A file dated outside 1980-2107 (which a zip cannot store) was stored with the time the zip was made: the setter
        // threw and the error was swallowed. It is stored as the nearest time a zip holds.
        public void Zip_TimeOutsideTheZipRange_IsStoredAsTheNearestOne()
        {
            string dir = NewFolder();
            try
            {
                string src = Path.Combine(dir, "src");
                Directory.CreateDirectory(src);
                var cases = new[] { ("early.txt", new DateTime(1975, 6, 1, 12, 0, 0), new DateTime(1980, 1, 1)),
                                    ("late.txt", new DateTime(2200, 6, 1, 12, 0, 0), new DateTime(2107, 12, 31, 23, 59, 58)),
                                    ("mid.txt", new DateTime(2001, 2, 3, 4, 5, 6), new DateTime(2001, 2, 3, 4, 5, 6)) };
                foreach (var (name, time, _) in cases)
                {
                    File.WriteAllText(Path.Combine(src, name), "x");
                    File.SetLastWriteTime(Path.Combine(src, name), time);
                }
                string zip = Path.Combine(dir, "a.zip");
                ZipUtils.CreateFromDirectory(src, zip);
                using var archive = ZipFile.OpenRead(zip);
                foreach (var (name, _, stored) in cases)
                    Check.Equal(stored, archive.GetEntry(name)!.LastWriteTime.DateTime, name);
            }
            finally { Directory.Delete(dir, true); }
        }

#if !NETSTANDARD2_0 && !NETFRAMEWORK
        // ---------- JsonLines / JsonFile ----------

        // A null record was written as the line 'null', which Read then refused ("Record is 'null'"): the file could not be
        // read back. Write, Append and Save now refuse a null the reader would refuse, before touching the file.
        public void Json_NullRecord_IsRefusedOnWrite()
        {
            string dir = NewFolder();
            try
            {
                var sw = new StringWriter();
                var ex = Check.Throws<ArgumentNullException>(() => JsonLines.Write<string?>(sw, null));
                Check.Equal("record", ex.ParamName);
                Check.Equal("", sw.ToString());
                string path = Path.Combine(dir, "a.jsonl");
                Check.Equal("record", Check.Throws<ArgumentNullException>(() => JsonLines.Append<object?>(path, null)).ParamName);
                Check.False(File.Exists(path), "Append made the file");
                string json = Path.Combine(dir, "a.json");
                Check.Equal("value", Check.Throws<ArgumentNullException>(() => JsonFile.Save<int[]?>(json, null)).ParamName);
                Check.False(File.Exists(json), "Save made the file");
                // A Nullable<T> null round-trips, as the reader takes it.
                JsonLines.WriteAll<int?>(path, new int?[] { 1, null, 3 });
                Check.Equal("1,,3", string.Join(",", JsonLines.Read<int?>(path)));
                JsonFile.Save<int?>(json, null);
                Check.Equal(null, JsonFile.Load<int?>(json));
            }
            finally { Directory.Delete(dir, true); }
        }
#endif

        // ---------- ByteSize ----------

        // Format rounds the ends of the range outward ("8 EiB" for long.MaxValue, "-9.2234 EB" near long.MinValue), and
        // Parse refused its own output.
        public void ByteSize_TopOfTheRange_ParsesBack()
        {
            Check.Equal("8 EiB", ByteSize.Format(long.MaxValue, decimals: 0));
            foreach (string text in new[] { "8 EiB", "8.00 EiB", "9.22337203685477581 EB", "8192 PiB" })
            {
                Check.True(ByteSize.TryParse(text, out long v), text);
                Check.Equal(long.MaxValue, v, text);
                Check.Equal(long.MaxValue, ByteSize.Parse(text), text);
            }
            // Text whose precision cannot mean long.MaxValue is still out of range.
            foreach (string text in new[] { "9.3 EB", "8.01 EiB", "9223372036854775808", "9.223372036854775808 EB", "9 EiB", "-9.3 EB", "-9223372036854775809" })
                Check.False(ByteSize.TryParse(text, out _), text);
            Check.True(ByteSize.TryParse("-8 EiB", out long min) && min == long.MinValue);
            Check.Equal("-9.2234 EB", ByteSize.Format(long.MinValue + 400000, binary: false, decimals: 4));
            Check.Equal(long.MinValue, ByteSize.Parse("-9.2234 EB"));
        }

        // Randomized: every formatted value parses back to within half its last digit's step, across the whole range.
        public void ByteSize_Randomized_FormatParsesBack()
        {
            var rng = new Random(248);
            for (int trial = 0; trial < 20000; trial++)
            {
                long v = trial % 4 == 0 ? long.MaxValue - rng.Next(1 << 20)
                    : trial % 4 == 1 ? long.MinValue + rng.Next(1 << 20)
                    : (long)(rng.NextDouble() * Math.Pow(2, rng.Next(64))) * (rng.Next(2) == 0 ? -1 : 1);
                bool binary = rng.Next(2) == 0;
                int decimals = rng.Next(6);
                string text = ByteSize.Format(v, binary, decimals);
                Check.True(ByteSize.TryParse(text, out long back), text + " from " + v);
                // The unit's step at this many decimals: |back − v| is at most half of it (plus the half byte of rounding).
                int at = text.LastIndexOf(' ');
                string unit = at < 0 ? "B" : text.Substring(at + 1);
                int power = Array.IndexOf(binary ? new[] { "B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB" } : new[] { "B", "KB", "MB", "GB", "TB", "PB", "EB" }, unit);
                Check.True(power >= 0, text);
                BigInteger step = BigInteger.Pow(binary ? 1024 : 1000, power);
                BigInteger diff = BigInteger.Abs((BigInteger)back - v) * 2 * BigInteger.Pow(10, decimals);
                Check.True(diff <= step + 2 * BigInteger.Pow(10, decimals), text + " from " + v + " gave " + back);
            }
        }
    }
}
