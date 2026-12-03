using System;
using System.IO;
using System.Text;
using ToolBelt.Tests.Framework;
using ToolBelt.Windows;

namespace ToolBelt.Windows.Tests
{
    // Regressions from review round 280 (Windows satellite, twenty-third pass): each test failed before its fix.
    public sealed class WindowsReview280Tests
    {
        // ---------- ShortcutUtils.Read: a field over 260 characters ----------

        // The shell reads at most 260 characters of the description, relative path and working directory, and reads the
        // fields after from the middle of the long one: a 261-character description gave arguments
        // "\u0004ARGS\u000BC:\ICON.ico" and no icon. Every reading of such a file now matches the same file with those
        // fields cut to 260, which the shell reads whole.
        public void Shortcut_FieldOver260_LeavesTheOthersWhole()
        {
            WithDir(dir =>
            {
                string lnk = Path.Combine(dir, "a.lnk");
                var rng = new Random(2801);
                for (int t = 0; t < 120; t++)
                {
                    bool unicode = t % 2 == 0;
                    var fields = new string?[5];
                    for (int f = 0; f < 5; f++)
                        fields[f] = rng.Next(5) == 0 ? null : Text(rng, f == 3 ? 1 + rng.Next(1100) : 1 + rng.Next(f == 4 ? 600 : 260));
                    int longOne = t < 3 ? t : rng.Next(3);
                    fields[longOne] = Text(rng, 261 + (rng.Next(4) == 0 ? rng.Next(5000) : rng.Next(40)));
                    if (t == 0) { fields[0] = new string('q', 261); fields[3] = "ARGS"; fields[4] = @"C:\ICON.ico"; }

                    File.WriteAllBytes(lnk, Link(unicode, fields));
                    ShortcutInfo got = ShortcutUtils.Read(lnk);
                    var cut = (string?[])fields.Clone();
                    for (int f = 0; f < 3; f++) if (cut[f] is string s && s.Length > 260) cut[f] = s.Substring(0, 260);
                    File.WriteAllBytes(lnk, Link(unicode, cut));
                    ShortcutInfo want = ShortcutUtils.Read(lnk);

                    string what = $"trial {t} ({(unicode ? "Unicode" : "ANSI")}): lengths " + string.Join(", ", Array.ConvertAll(fields, f => f?.Length ?? -1));
                    Check.Equal(want.Description, got.Description, "description, " + what);
                    Check.Equal(want.WorkingDirectory, got.WorkingDirectory, "working directory, " + what);
                    Check.Equal(want.Arguments, got.Arguments, "arguments, " + what);
                    Check.Equal(want.IconPath, got.IconPath, "icon, " + what);
                    Check.Equal(want.IconIndex, got.IconIndex, "icon index, " + what);
                }
            });
        }

        // ---------- ShortcutUtils.Read: a long Unicode description ----------

        // A Unicode description was returned as stored, whole, where the shell (and the same file in ANSI) gives its first
        // 260 characters, and Create refused what Read gave back.
        public void Shortcut_LongUnicodeDescription_ReadsAsTheShellDoes()
        {
            WithDir(dir =>
            {
                string lnk = Path.Combine(dir, "a.lnk"), copy = Path.Combine(dir, "b.lnk"), target = Path.Combine(dir, "t.txt");
                File.WriteAllText(target, "");
                var rng = new Random(2802);
                foreach (int n in new[] { 260, 261, 1023, 1025, 5000 })
                {
                    string text = Text(rng, n);
                    if (n == 1025) text = "@" + text.Substring(1);
                    File.WriteAllBytes(lnk, Link(true, new[] { text, null, null, null, null }));
                    string unicode = ShortcutUtils.Read(lnk).Description;
                    Check.Equal(text.Substring(0, 260), unicode, n + " characters, Unicode");
                    File.WriteAllBytes(lnk, Link(false, new[] { text, null, null, null, null }));
                    Check.Equal(unicode, ShortcutUtils.Read(lnk).Description, n + " characters, ANSI");
                    ShortcutUtils.Create(copy, target, null, null, unicode);
                }
            });
        }

        // ---------- ShortcutUtils.Read: a long icon location starting with '@' ----------

        // A field starting with '@' is returned as stored, and an icon location over 260 characters came back whole, where
        // the shell gives the first 260 of one without the '@', and Create refused it.
        public void Shortcut_LongAtIconLocation_IsCutAsTheShellCutsIt()
        {
            WithDir(dir =>
            {
                string lnk = Path.Combine(dir, "a.lnk"), copy = Path.Combine(dir, "b.lnk"), target = Path.Combine(dir, "t.txt");
                File.WriteAllText(target, "");
                var rng = new Random(2803);
                foreach (int n in new[] { 260, 261, 418, 2000 })
                    foreach (bool unicode in new[] { false, true })
                    {
                        string text = "@" + Text(rng, n).Substring(1);
                        File.WriteAllBytes(lnk, Link(unicode, new[] { "d", null, "w", "a", "x" + text.Substring(1) }));
                        string plain = ShortcutUtils.Read(lnk).IconPath;
                        Check.Equal(Math.Min(n, 260), plain.Length, n + " characters without the '@'");
                        File.WriteAllBytes(lnk, Link(unicode, new[] { "d", null, "w", "a", text }));
                        string at = ShortcutUtils.Read(lnk).IconPath;
                        Check.Equal("@" + plain.Substring(1), at, $"{n} characters, {(unicode ? "Unicode" : "ANSI")}");
                        ShortcutUtils.Create(copy, target, null, null, null, at);
                    }
            });
        }

        // Letters, digits, spaces and backslashes, an '@' first now and then; nothing the shell expands or resolves.
        private static string Text(Random rng, int n)
        {
            const string pool = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789 \\._-";
            var sb = new StringBuilder(n);
            sb.Append(rng.Next(6) == 0 ? '@' : 'x');
            for (int i = 1; i < n; i++) sb.Append(pool[rng.Next(pool.Length)]);
            return sb.ToString();
        }

        private static void WithDir(Action<string> body)
        {
            string dir = Path.Combine(Path.GetTempPath(), "ToolBelt.R280." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try { body(dir); }
            finally { Directory.Delete(dir, true); }
        }

        // A shortcut in the [MS-SHLLINK] layout: header (a Has flag for each field given, and IsUnicode when asked), the
        // fields (description, relative path, working directory, arguments, icon location) counted in characters, UTF-16
        // or one byte each, then the terminal block.
        private static byte[] Link(bool unicode, string?[] fields)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(0x4C);
            w.Write(new Guid("00021401-0000-0000-C000-000000000046").ToByteArray());
            int flags = unicode ? 0x80 : 0;
            for (int f = 0; f < 5; f++) if (fields[f] != null) flags |= 0x4 << f;
            w.Write(flags);
            w.Write(new byte[4 + 24 + 4 + 4]);   // attributes, three times, file size, icon index
            w.Write(1);                          // SW_SHOWNORMAL
            w.Write(new byte[2 + 10]);           // hot key, reserved
            foreach (string? field in fields)
            {
                if (field is null) continue;
                w.Write((ushort)field.Length);
                w.Write(unicode ? Encoding.Unicode.GetBytes(field) : Encoding.Latin1.GetBytes(field));
            }
            w.Write(0);
            return ms.ToArray();
        }
    }
}
