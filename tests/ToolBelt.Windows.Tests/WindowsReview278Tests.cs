using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Microsoft.Win32;
using ToolBelt.Tests.Framework;
using ToolBelt.Windows;

namespace ToolBelt.Windows.Tests
{
    // Regressions from review round 278 (Windows satellite, twenty-second pass): each test failed before its fix.
    public sealed class WindowsReview278Tests
    {
        // ---------- ShortcutUtils.Read: an ANSI '@' description ----------

        // A description starting with '@' is returned as stored, but only from a Unicode .lnk: in an ANSI one the shell
        // resolved it, so "@%SystemRoot%\system32\shell32.dll,-21769" read back as "Desktop".
        public void Shortcut_AnsiAtDescription_ReadsAsStored()
        {
            WithDir(dir =>
            {
                string lnk = Path.Combine(dir, "a.lnk");
                foreach (string text in new[] { @"@%SystemRoot%\system32\shell32.dll,-21769", "@shell32.dll,-4", "@x" })
                    foreach (bool unicode in new[] { false, true })
                    {
                        File.WriteAllBytes(lnk, Link(unicode, text, "w", "a", "i"));
                        Check.Equal(text, ShortcutUtils.Read(lnk).Description, (unicode ? "Unicode: " : "ANSI: ") + text);
                    }
            });
        }

        // ---------- ShortcutUtils.Read: NUL inside a field ----------

        // The shell ends each field at a NUL, and the fields Read returns as stored (the Unicode description, any field
        // starting with '@') kept it: one file gave description "Da\0b" beside arguments "Ar", and Create refused what Read
        // gave back. Every field now ends at its first NUL, in either encoding.
        public void Shortcut_FieldsWithANul_EndThere()
        {
            WithDir(dir =>
            {
                string lnk = Path.Combine(dir, "a.lnk"), copy = Path.Combine(dir, "b.lnk"), target = Path.Combine(dir, "t.txt");
                File.WriteAllText(target, "");
                var rng = new Random(2781);
                for (int t = 0; t < 80; t++)
                {
                    bool unicode = t % 2 == 0;
                    var fields = new string[4];
                    for (int f = 0; f < 4; f++)
                    {
                        var sb = new StringBuilder();
                        sb.Append(rng.Next(2) == 0 ? '@' : (char)('a' + rng.Next(26)));
                        int n = rng.Next(8);
                        for (int i = 0; i < n; i++) sb.Append(rng.Next(4) == 0 ? '\0' : (char)('a' + rng.Next(26)));
                        fields[f] = sb.ToString();
                    }
                    File.WriteAllBytes(lnk, Link(unicode, fields[0], fields[1], fields[2], fields[3]));
                    ShortcutInfo got = ShortcutUtils.Read(lnk);
                    string what = $"trial {t} ({(unicode ? "Unicode" : "ANSI")}): " + string.Join(" | ", fields).Replace("\0", "\\0");
                    Check.Equal(Cut(fields[0]), got.Description, "description, " + what);
                    Check.Equal(Cut(fields[1]), got.WorkingDirectory, "working directory, " + what);
                    Check.Equal(Cut(fields[2]), got.Arguments, "arguments, " + what);
                    Check.Equal(Cut(fields[3]), got.IconPath, "icon, " + what);
                    // What Read gives, Create takes.
                    ShortcutUtils.Create(copy, target, got.Arguments, null, got.Description);
                }
            });
        }

        private static string Cut(string s) { int nul = s.IndexOf('\0'); return nul < 0 ? s : s.Substring(0, nul); }

        private static void WithDir(Action<string> body)
        {
            string dir = Path.Combine(Path.GetTempPath(), "ToolBelt.R278." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try { body(dir); }
            finally { Directory.Delete(dir, true); }
        }

        // A shortcut in the [MS-SHLLINK] layout: header (HasName | HasWorkingDir | HasArguments | HasIconLocation, and
        // IsUnicode when asked), the four strings counted in characters (UTF-16 or one byte each), the terminal block.
        private static byte[] Link(bool unicode, string name, string workDir, string arguments, string icon)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(0x4C);
            w.Write(new Guid("00021401-0000-0000-C000-000000000046").ToByteArray());
            w.Write(0x04 | 0x10 | 0x20 | 0x40 | (unicode ? 0x80 : 0));
            w.Write(new byte[4 + 24 + 4 + 4]);   // attributes, three times, file size, icon index
            w.Write(1);                          // SW_SHOWNORMAL
            w.Write(new byte[2 + 10]);           // hot key, reserved
            foreach (string field in new[] { name, workDir, arguments, icon })
            {
                w.Write((ushort)field.Length);
                w.Write(unicode ? Encoding.Unicode.GetBytes(field) : Encoding.Latin1.GetBytes(field));
            }
            w.Write(0);
            return ms.ToArray();
        }

        // ---------- RegistryUtils.GetValue: floating text with a ',' ----------

        // double, float, decimal and Half parsed with group separators allowed anywhere, so "1,5" (1.5 as SetValue wrote it
        // under de-DE before it wrote invariantly) read as 15, where an integer type refuses it. They now read text as
        // invariant numbers without group separators, and such text as the default.
        public void Registry_FloatingTextWithAComma_ReadsAsTheDefault()
        {
            const RegistryHive hive = RegistryHive.CurrentUser;
            string key = @"Software\ToolBelt.Windows.Tests\R278." + Guid.NewGuid().ToString("N");
            try
            {
                var rng = new Random(2782);
                string[] pieces = { "1", "5", "0", "9", ",", ".", "-", "e", "E3", " ", "1,000", "2.5" };
                for (int t = 0; t < 400; t++)
                {
                    var sb = new StringBuilder();
                    int n = 1 + rng.Next(5);
                    for (int i = 0; i < n; i++) sb.Append(pieces[rng.Next(pieces.Length)]);
                    string text = t == 0 ? "1,5" : sb.ToString();
                    RegistryUtils.SetValue(hive, key, "v", text, RegistryValueKind.String);
                    string what = $"trial {t}: '{text}'";
                    double d = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double pd) ? pd : -7;
                    Check.Equal(d, RegistryUtils.GetValue<double>(hive, key, "v", -7), "double, " + what);
                    float f = float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float pf) ? pf : -7;
                    Check.Equal(f, RegistryUtils.GetValue<float>(hive, key, "v", -7), "float, " + what);
                    decimal m = decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal pm) ? pm : -7;
                    Check.Equal(m, RegistryUtils.GetValue<decimal>(hive, key, "v", -7), "decimal, " + what);
                    Half h = Half.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out Half ph) ? ph : (Half)(-7);
                    Check.Equal(h, RegistryUtils.GetValue<Half>(hive, key, "v", (Half)(-7)), "Half, " + what);
                }
            }
            finally { try { Registry.CurrentUser.DeleteSubKeyTree(key, false); } catch (Exception) { } }
        }

        // ---------- ResourceSampler.Measure: short intervals ----------

        // The wait was WaitOne(TimeSpan), which cuts to whole milliseconds: 0.6 ms did not wait at all and 1.9 ms waited 1,
        // though Measure blocks for the interval. It now waits at least that long.
        public void Measure_ShortInterval_BlocksForIt()
        {
            using var self = Process.GetCurrentProcess();
            foreach (long ticks in new long[] { 1, 6000, 19000, 25000 })
            {
                var interval = TimeSpan.FromTicks(ticks);
                var clock = Stopwatch.StartNew();
                ResourceSample s = ResourceSampler.Measure(self, interval);
                clock.Stop();
                Check.True(clock.Elapsed >= interval, $"{ticks} ticks: returned after {clock.Elapsed.Ticks} ticks");
                Check.True(s.Interval >= interval, $"{ticks} ticks: the reading covers {s.Interval.Ticks} ticks");
            }
        }
        // ---------- RegistryUtils.GetValue<BigInteger>: trailing NULs ----------

        // Round 276's fast path for long text trimmed only white space, but BigInteger.Parse takes trailing NULs too, and
        // registry text often ends in one: "digits\0" went back to the quadratic Parse (32 s for 4 million digits, not 8).
        public void Registry_LongBigIntegerTextWithTrailingNuls_ReadsFast()
        {
            const RegistryHive hive = RegistryHive.CurrentUser;
            string key = @"Software\ToolBelt.Windows.Tests\R278." + Guid.NewGuid().ToString("N");
            try
            {
                var rng = new Random(2783);
                string[] tails = { "\0", "\0\0", " \0\0", "\0 ", "\0 \0", "\t\r\n\0" };
                for (int t = 0; t < 120; t++)
                {
                    int n = 1990 + rng.Next(3000);
                    var sb = new StringBuilder(rng.Next(2) == 0 ? "-" : "");
                    for (int i = 0; i < n; i++) sb.Append((char)('0' + rng.Next(10)));
                    if (rng.Next(8) == 0) sb[sb.Length - 1 - rng.Next(n)] = 'x';
                    sb.Append(tails[rng.Next(tails.Length)]);
                    string text = sb.ToString();
                    System.Numerics.BigInteger want = System.Numerics.BigInteger.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) ? p : -1;
                    RegistryUtils.SetValue(hive, key, "v", text, RegistryValueKind.String);
                    Check.True(want == RegistryUtils.GetValue<System.Numerics.BigInteger>(hive, key, "v", -1), $"trial {t}: {n} digits");
                }

                var big = new StringBuilder("9");
                for (int i = 1; i < 4_000_000; i++) big.Append((char)('0' + (i * 7 + i / 13) % 10));
                // Timed against the same digits without the NULs, which take the fast path: a fixed limit failed on a
                // busy machine. The quadratic parse took four times as long as the fast path.
                RegistryUtils.SetValue(hive, key, "plain", big.ToString(), RegistryValueKind.String);
                RegistryUtils.SetValue(hive, key, "big", big.Append("\0\0").ToString(), RegistryValueKind.String);
                var clock = Stopwatch.StartNew();
                RegistryUtils.GetValue<System.Numerics.BigInteger>(hive, key, "plain", 0);
                double plain = clock.Elapsed.TotalSeconds;
                clock.Restart();
                System.Numerics.BigInteger read = RegistryUtils.GetValue<System.Numerics.BigInteger>(hive, key, "big", 0);
                clock.Stop();
                Check.True(clock.Elapsed.TotalSeconds < 2 * plain + 1, $"4,000,000 digits and NULs took {clock.Elapsed.TotalSeconds:F1} s, without the NULs {plain:F1} s");
                Check.True(read.Sign > 0 && read >= System.Numerics.BigInteger.Pow(10, 3_999_999), "the value");
            }
            finally { try { Registry.CurrentUser.DeleteSubKeyTree(key, false); } catch (Exception) { } }
        }
    }
}
