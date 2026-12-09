using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ToolBelt.IO;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.IO
{
    /// <summary>Regressions from review round 324 (IO, twenty-fifth pass): each test failed before its fix.</summary>
    public sealed class IOReview324Tests
    {
        public sealed class Link
        {
            public string? Name { get; set; }
            public Uri? Target { get; set; }
        }

        // .NET Framework's path handling strips a trailing U+0085 or U+00A0 as well as dots and spaces, so "..\u0085" named
        // the parent folder and "CONOUT$\u0085" the console. Random names built from those pieces must come out as a name
        // the disk keeps as given: no such char at the end, never "." or "..", and no reserved stem once trimmed.
        public void SafeFileName_TrailingFrameworkTrimmedChars_AreTrimmed()
        {
            string[] pieces = { "a", "b", ".", "..", " ", "\u0085", " ", "CON", "CONOUT$", "LPT³", "nul", "x.txt" };
            char[] stripped = { ' ', '.', '\u0085', ' ' };
            string[] reserved = { "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$", "COM1", "LPT1", "COM³", "LPT³" };
            var rng = new Random(324);
            using var tmp = new TempDirectory();
            for (int trial = 0; trial < 400; trial++)
            {
                var sb = new StringBuilder();
                int n = rng.Next(1, 5);
                for (int i = 0; i < n; i++) sb.Append(pieces[rng.Next(pieces.Length)]);
                string name = sb.ToString(), safe = SafeFileName.MakeSafe(name);
                string label = "trial " + trial + ": " + string.Join(" ", name.Select(c => ((int)c).ToString("X4")));
                Check.False(stripped.Contains(safe[safe.Length - 1]), label + " ends in a stripped char");
                Check.False(safe == "." || safe == "..", label);
                string stem = safe.Split('.')[0].TrimEnd(' ');   // Windows ignores only spaces before the extension
                Check.False(reserved.Contains(stem, StringComparer.OrdinalIgnoreCase), label + " reserved " + safe);
                Check.Equal(safe, SafeFileName.MakeSafe(safe), label + " not stable");
                // A cut can leave one at the end too.
                int cap = rng.Next(1, name.Length + 1);
                string capped = SafeFileName.MakeSafe(name, maxLength: cap);
                Check.False(stripped.Contains(capped[capped.Length - 1]), label + " capped at " + cap + " ends in a stripped char");

                // On disk, the name is kept as given, inside the folder.
                string path = Path.Combine(tmp.Path, safe);
                Check.Equal(tmp.Path.TrimEnd(Path.DirectorySeparatorChar), Path.GetDirectoryName(Path.GetFullPath(path)), label);
                if (File.Exists(path)) continue;
                File.WriteAllText(path, "x");
                Check.True(Directory.GetFiles(tmp.Path).Select(Path.GetFileName).Contains(safe), label + " on disk");
            }
        }

        // Writes through the exact form, so .NET Framework keeps a trailing U+00A0 or U+0085 in the name.
        private static void Put(string path, string text) => File.WriteAllText(Exact(path), text);
        private static string Get(string path) => File.ReadAllText(Exact(path));
        private static string Exact(string path) => Path.DirectorySeparatorChar == '\\' ? @"\\?\" + path : path;

        private static string Listing(string dir) =>
            string.Join(" | ", Directory.GetFiles(Exact(dir), "*", SearchOption.AllDirectories)
                .Select(f => f.Substring(Exact(dir).Length + 1).Replace("\u00A0", "<A0>").Replace("\u0085", "<85>") + "=" + File.ReadAllText(f))
                .OrderBy(x => x, StringComparer.Ordinal));

        // On .NET Framework, a listed name ending in U+00A0 or U+0085 was opened without the exact form, which dropped the
        // char: Prune deleted the newest "app.log" while reporting it kept; Copy, zip and the manifest merged two files.
        public void FrameworkTrimmedNames_ActOnTheListedFile()
        {
            foreach (char tail in new[] { '\u00A0', '\u0085' })
            {
                string label = "U+" + ((int)tail).ToString("X4");
                using var tmp = new TempDirectory();
                string logs = Path.Combine(tmp.Path, "logs");
                Directory.CreateDirectory(logs);
                Put(Path.Combine(logs, "app.log" + tail), "OLD");
                File.SetLastWriteTimeUtc(Exact(Path.Combine(logs, "app.log" + tail)), DateTime.UtcNow.AddHours(-2));
                Put(Path.Combine(logs, "app.log"), "NEW");
                PruneResult pruned = FileRetention.Prune(logs, "*", new RetentionPolicy { MaxCount = 1 });
                Check.Equal(1, pruned.Deleted.Count, label);
                Check.Equal("app.log=NEW", Listing(logs), label + " prune");

                string src = Path.Combine(tmp.Path, "src"), dst = Path.Combine(tmp.Path, "dst"), unzipped = Path.Combine(tmp.Path, "unz");
                Directory.CreateDirectory(Exact(Path.Combine(src, "d" + tail)));
                Put(Path.Combine(src, "a"), "PLAIN");
                Put(Path.Combine(src, "a" + tail), "TAIL");
                Put(Path.Combine(src, "d" + tail, "inner"), "IN");
                string expected = Listing(src);
                Check.Equal(3, expected.Split('|').Length, label + " setup " + expected);

                DirectoryUtils.Copy(src, dst);
                Check.Equal(expected, Listing(dst), label + " copy");

                ChecksumManifest manifest = ChecksumManifest.Create(src);
                Check.Equal(3, manifest.Entries.Count, label + " manifest");

                string zip = Path.Combine(tmp.Path, "t.zip");
                ZipUtils.CreateFromDirectory(src, zip);
                Check.Equal("TAIL", ZipUtils.ReadEntryText(zip, "a" + tail), label + " zip entry");
                Check.Equal("IN", ZipUtils.ReadEntryText(zip, "d" + tail + "/inner"), label + " zip entry");
                // Where the runtime drops the char, extraction would write "a" twice; it refuses the name, as for "a.".
                if (Path.DirectorySeparatorChar == '\\' && Path.GetFullPath("C:\\a" + tail).Length == 4)
                {
                    var refused = Check.Throws<IOException>(() => ZipUtils.ExtractToDirectory(zip, unzipped));
                    Check.True(refused.Message.Contains("does not allow"), label + ": " + refused.Message);
                }
                else
                {
                    ZipUtils.ExtractToDirectory(zip, unzipped);
                    Check.Equal(expected, Listing(unzipped), label + " zip");
                }

                string kept;
                using (var inner = new TempDirectory())
                {
                    kept = inner.Path;
                    Directory.CreateDirectory(Exact(Path.Combine(inner.Path, "d" + tail)));
                    Put(Path.Combine(inner.Path, "d" + tail, "f" + tail), "x");
                }
                Check.False(Directory.Exists(kept), label + " TempDirectory left " + kept);
            }
        }

        // ToFields wrote a Uri with ToString, which unescapes, so "http://x/a%20" was written with a trailing space that the
        // read trimmed: it came back as "http://x/a". Random absolute and relative Uris with escapes must read back equal.
        public void CsvBinder_UriWithEscapes_RoundTrips()
        {
            string[] escapes = { "%20", "%2F", "%23", "%25", "%3F", "%26", "%E2%82%AC", "a", "b", "-" };
            string[] shapes = { "http://x/{0}", "http://x/p?q={0}", "http://x/p#{0}", "https://host:8080/a/{0}?b={0}", "rel/{0}", "{0}" };
            var binder = new CsvBinder<Link>(new[] { "Name", "Target" });
            var rng = new Random(3241);
            for (int trial = 0; trial < 300; trial++)
            {
                var part = new StringBuilder();
                int n = rng.Next(1, 4);
                for (int i = 0; i < n; i++) part.Append(escapes[rng.Next(escapes.Length)]);
                string text = string.Format(shapes[rng.Next(shapes.Length)], part);
                var uri = new Uri(text, UriKind.RelativeOrAbsolute);
                Link back = binder.Bind(binder.ToFields(new Link { Name = "n", Target = uri }));
                Check.True(uri.Equals(back.Target), "trial " + trial + ": " + text + " read back as " + back.Target?.OriginalString);
                Check.Equal(uri.OriginalString, back.Target!.OriginalString, "trial " + trial);
            }
        }
    }
}
