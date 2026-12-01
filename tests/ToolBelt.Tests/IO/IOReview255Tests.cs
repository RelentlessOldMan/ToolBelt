using System;
using System.IO;
using System.Linq;
using ToolBelt.IO;
using ToolBelt.Tests.Framework;
#if !NETFRAMEWORK
using System.Text.Json;
#endif

namespace ToolBelt.Tests.IO
{
    /// <summary>Regressions from review round 255 (IO, seventeenth pass): each test failed before its fix.</summary>
    public sealed class IOReview255Tests
    {
        private static string NewFolder()
        {
            string dir = Path.Combine(Path.GetTempPath(), "tb255-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static readonly System.Reflection.MethodInfo WatcherMatches =
            typeof(FileWatcher).GetMethod("Matches", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;

        private static bool WatcherMatch(string name, string pattern) => (bool)WatcherMatches.Invoke(null, new object[] { name, pattern })!;

        private static string Names(System.Collections.Generic.IEnumerable<string> paths)
            => string.Join(",", paths.Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal));

        // Each pattern with the files .NET Core's Windows listing returns for it (on .NET 8 the listing is the BCL's, so
        // this table is checked against it). On .NET Framework, FileRetention listed by the Framework's rules: "" kept
        // nothing, "*.." and ".." threw, and "*.?" missed most files; FileWatcher read '?' as exactly one character and '.'
        // literally, so "app?.log" missed app.log and "." matched nothing.
        private static readonly string[] Files = { "app.log", "app1.log", "README", "a.b", "x.LOG", "notes.log.txt", "z" };

        private static readonly (string Pattern, string Expected)[] PatternCases =
        {
            ("app?.log", "app.log,app1.log"),
            ("*.?", "README,a.b,app.log,app1.log,notes.log.txt,x.LOG,z"),
            ("*.log", "app.log,app1.log,x.LOG"),
            ("*.log.", ""),
            ("*.", "README,z"),
            ("?.", ""),
            (".", "README,a.b,app.log,app1.log,notes.log.txt,x.LOG,z"),
            ("", "README,a.b,app.log,app1.log,notes.log.txt,x.LOG,z"),
            ("*..", ""),
            ("..", ""),
            ("*.l?g", "app.log,app1.log,x.LOG"),
            ("?pp*.*", "app.log,app1.log"),
        };

        public void Patterns_FollowTheBclRules_InRetentionAndWatcher()
        {
            string dir = NewFolder();
            try
            {
                foreach (string f in Files) File.WriteAllText(Path.Combine(dir, f), "x");
                foreach (var (pattern, expected) in PatternCases)
                {
                    var r = FileRetention.WhatIf(dir, pattern, new RetentionPolicy());
                    Check.Equal(expected, Names(r.Kept), "FileRetention '" + pattern + "'");
                    Check.Equal(0, r.Deleted.Count);
                    if (pattern != "..")
                        Check.Equal(expected, Names(DirectoryUtils.EnumerateFiles(dir, pattern)), "DirectoryUtils '" + pattern + "'");
                    if (pattern.Length > 0)
                    {
                        string matched = string.Join(",", Files.Where(n => WatcherMatch(n, pattern)).OrderBy(n => n, StringComparer.Ordinal));
                        Check.Equal(expected, matched, "FileWatcher '" + pattern + "'");
                    }
                }
            }
            finally { Directory.Delete(dir, true); }
        }

        // Pairs (character, its upper case by .NET Core's tables): the ends of every range where .NET Framework's older
        // tables fold differently (it left U+00B5 alone, where .NET Core folds it to U+039C), and of the surrogate-pair
        // scripts .NET Core's OrdinalIgnoreCase folds (the Framework's folds Deseret only). On .NET Framework the matchers
        // folded by the Framework's tables, so a file listed on .NET Core was missed there.
        private static readonly int[] CasePairs =
        {
            0xB5, 0x39C, 0x17F, 0x53, 0x1C5, 0x1C4, 0x1C8, 0x1C7, 0x1CB, 0x1CA, 0x1F2, 0x1F1, 0x23F, 0x2C7E,
            0x240, 0x2C7F, 0x252, 0x2C70, 0x25C, 0xA7AB, 0x261, 0xA7AC, 0x265, 0xA78D, 0x266, 0xA7AA,
            0x26A, 0xA7AE, 0x26C, 0xA7AD, 0x282, 0xA7C5, 0x287, 0xA7B1, 0x29D, 0xA7B2, 0x29E, 0xA7B0,
            0x345, 0x399, 0x3C2, 0x3A3, 0x3D0, 0x392, 0x3D1, 0x398, 0x3D5, 0x3A6, 0x3D6, 0x3A0, 0x3F0, 0x39A,
            0x3F1, 0x3A1, 0x3F3, 0x37F, 0x3F5, 0x395, 0x525, 0x524, 0x52F, 0x52E, 0x10D0, 0x1C90,
            0x10FA, 0x1CBA, 0x10FD, 0x1CBD, 0x10FF, 0x1CBF, 0x13F8, 0x13F0, 0x13FD, 0x13F5, 0x1C80, 0x412,
            0x1C81, 0x414, 0x1C82, 0x41E, 0x1C83, 0x421, 0x1C84, 0x422, 0x1C85, 0x422, 0x1C86, 0x42A,
            0x1C87, 0x462, 0x1C88, 0xA64A, 0x1D8E, 0xA7C6, 0x1E9B, 0x1E60, 0x1FBE, 0x399, 0x2CEC, 0x2CEB,
            0x2CEE, 0x2CED, 0x2CF3, 0x2CF2, 0x2D27, 0x10C7, 0x2D2D, 0x10CD, 0xA661, 0xA660, 0xA699, 0xA698,
            0xA69B, 0xA69A, 0xA791, 0xA790, 0xA793, 0xA792, 0xA794, 0xA7C4, 0xA797, 0xA796, 0xA7A9, 0xA7A8,
            0xA7B5, 0xA7B4, 0xA7BF, 0xA7BE, 0xA7C3, 0xA7C2, 0xA7C8, 0xA7C7, 0xA7CA, 0xA7C9, 0xA7F6, 0xA7F5,
            0xAB53, 0xA7B3, 0xAB70, 0x13A0, 0xABBF, 0x13EF, 0x10428, 0x10400, 0x1044F, 0x10427,
            0x104D8, 0x104B0, 0x104FB, 0x104D3, 0x10CC0, 0x10C80, 0x10CF2, 0x10CB2, 0x118C0, 0x118A0,
            0x118DF, 0x118BF, 0x16E60, 0x16E40, 0x16E7F, 0x16E5F, 0x1E922, 0x1E900, 0x1E943, 0x1E921,
        };

        // The general match folds one UTF-16 unit at a time (a surrogate pair never folds there); '*' then plain text is an
        // ordinal ignore-case EndsWith, which folds a pair as one character but leaves U+017F (long s) alone.
        public void CaseFolding_FollowsNetCoreTables_OnEveryRuntime()
        {
            string dir = NewFolder();
            try
            {
                // Both directions: "f" files carry the upper form and the pattern the lower, "g" files the lower and the pattern the upper.
                for (int i = 0; i < CasePairs.Length; i += 2)
                {
                    string hex = CasePairs[i].ToString("X");
                    File.WriteAllText(Path.Combine(dir, "f" + hex + "_" + char.ConvertFromUtf32(CasePairs[i + 1])), "x");
                    File.WriteAllText(Path.Combine(dir, "g" + hex + "-" + char.ConvertFromUtf32(CasePairs[i])), "x");
                }
                for (int i = 0; i < CasePairs.Length; i += 2)
                foreach (bool reverse in new[] { false, true })
                {
                    int c = CasePairs[i];
                    string lower = char.ConvertFromUtf32(c), upper = char.ConvertFromUtf32(CasePairs[i + 1]), hex = c.ToString("X");
                    string head = reverse ? "g" : "f", tail = (reverse ? "-" : "_");
                    string name = reverse ? "g" + hex + "-" + lower : "f" + hex + "_" + upper;
                    string inPattern = reverse ? upper : lower;
                    foreach (var (pattern, expected) in new[] { (head + hex + tail + inPattern, c < 0x10000), ("*" + hex + tail + inPattern, c != 0x17F) })
                    {
                        string want = expected ? name : "";
                        string what = pattern[0] + (reverse ? " reversed" : "") + " U+" + hex;
                        Check.Equal(want, Names(DirectoryUtils.EnumerateFiles(dir, pattern)), "DirectoryUtils " + what);
                        Check.Equal(want, Names(FileRetention.WhatIf(dir, pattern, new RetentionPolicy()).Kept), "FileRetention " + what);
                        Check.Equal(expected, WatcherMatch(name, pattern), "FileWatcher " + what);
#if !NETFRAMEWORK
                        Check.Equal(expected, System.IO.Enumeration.FileSystemName.MatchesWin32Expression(
                            System.IO.Enumeration.FileSystemName.TranslateWin32Expression(pattern), name, ignoreCase: true), "BCL " + what);
#endif
                    }
                }
            }
            finally { Directory.Delete(dir, true); }
        }

        // A directory part listed the subfolder (or nothing), whose names never matched the whole pattern, so a prune did
        // nothing, silently; DirectoryUtils.EnumerateFiles refuses the same pattern.
        public void FileRetention_PatternWithADirectoryPart_Throws()
        {
            string dir = NewFolder();
            try
            {
                Directory.CreateDirectory(Path.Combine(dir, "sub"));
                File.WriteAllText(Path.Combine(dir, "sub", "a.log"), "x");
                foreach (string pattern in new[] { "sub\\*.log", "sub/*.log", Path.Combine(dir, "*.log"), "C:x.log" })
                {
                    Check.Equal("searchPattern", Check.Throws<ArgumentException>(() => FileRetention.Prune(dir, pattern, new RetentionPolicy { MaxCount = 0 })).ParamName, pattern);
                    Check.Equal("searchPattern", Check.Throws<ArgumentException>(() => FileRetention.WhatIf(dir, pattern, new RetentionPolicy())).ParamName, pattern);
                }
                Check.True(File.Exists(Path.Combine(dir, "sub", "a.log")));
            }
            finally { Directory.Delete(dir, true); }
        }

#if !NETFRAMEWORK
        // Differential: FileWatcher's filter against the BCL's listing rules over random patterns (it matched '?' as exactly
        // one character and '.' literally, and handled a trailing '.' by its own rule).
        public void FileWatcher_Filter_AgreesWithTheBcl()
        {
            string[] alphabet = { "a", "B", ".", "é", "É", "ı", "I", "µ", "Μ", char.ConvertFromUtf32(0x10400), char.ConvertFromUtf32(0x10428) };
            var rng = new Random(2551);
            for (int trial = 0; trial < 40000; trial++)
            {
                string name = "", pattern = trial % 2 == 0 ? "*" : "";
                for (int i = rng.Next(1, 5); i > 0; i--) name += alphabet[rng.Next(alphabet.Length)];
                for (int i = rng.Next(1, 4); i > 0; i--) pattern += rng.Next(5) == 0 ? "*" : rng.Next(5) == 0 ? "?" : alphabet[rng.Next(alphabet.Length)];
                if (name.EndsWith(".", StringComparison.Ordinal)) continue;   // no such file on Windows
                bool expected = pattern == "." || System.IO.Enumeration.FileSystemName.MatchesWin32Expression(
                    System.IO.Enumeration.FileSystemName.TranslateWin32Expression(pattern), name, ignoreCase: true);
                Check.Equal(expected, WatcherMatch(name, pattern), pattern + " / " + name);
            }
        }

        // A value that serializes to JSON null (a JsonElement holding null, as an object) was saved, and Load then refused
        // the file: the null guard looked only at the value itself.
        public void JsonFile_ValueThatSerializesToNull_IsRefused()
        {
            string dir = NewFolder();
            try
            {
                JsonElement nil = JsonDocument.Parse("null").RootElement;
                string f = Path.Combine(dir, "a.json");
                Check.Equal("value", Check.Throws<ArgumentException>(() => JsonFile.Save<object>(f, nil)).ParamName);
                Check.False(File.Exists(f));
                Check.Equal(0, Directory.GetFiles(dir).Length);   // no temp file left either
                // As a JsonElement it loads back (Load<JsonElement> takes 'null'), so it is saved.
                JsonFile.Save(f, nil);
                Check.Equal(JsonValueKind.Null, JsonFile.Load<JsonElement>(f).ValueKind);

                var w = new StringWriter();
                Check.Equal("record", Check.Throws<ArgumentException>(() => JsonLines.Write<object>(w, nil)).ParamName);
                Check.Equal("", w.ToString());
                string lines = Path.Combine(dir, "a.jsonl");
                Check.Equal("record", Check.Throws<ArgumentException>(() => JsonLines.Append<object>(lines, nil)).ParamName);
                Check.False(File.Exists(lines));
                JsonLines.Append(lines, nil);
                Check.Equal(JsonValueKind.Null, JsonLines.Read<JsonElement>(lines).Single().ValueKind);
            }
            finally { Directory.Delete(dir, true); }
        }
#endif
    }
}
