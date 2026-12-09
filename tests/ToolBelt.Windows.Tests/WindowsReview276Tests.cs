using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Reflection;
using System.Text;
using Microsoft.Win32;
using ToolBelt.Tests.Framework;
using ToolBelt.Windows;

namespace ToolBelt.Windows.Tests
{
    // Regressions from review round 276 (Windows satellite, twenty-first pass): each test failed before its fix.
    public sealed class WindowsReview276Tests
    {
        // ---------- EventLogWriter: the cut ----------

        // The cut backed off a character for any high surrogate before it, paired or not: a lone high surrogate there was
        // dropped and the text came out one short of the limit. Only a real pair is kept whole now.
        public void EventLogWriter_Cut_BacksOffOnlyForARealPair()
        {
            MethodInfo m = typeof(EventLogWriter).GetMethod("EventText", BindingFlags.NonPublic | BindingFlags.Static)!;
            Check.NotNull(m, "EventLogWriter.EventText is missing");
            string Text(string s) => (string)m.Invoke(null, new object[] { s })!;
            const string marker = " …[truncated]";
            int max = EventLogWriter.MaxMessageLength, cut = max - marker.Length;

            var lone = new string('x', max + 10).ToCharArray();
            lone[cut - 1] = '\uD83D';
            string got = Text(new string(lone));
            Check.Equal(max, got.Length, "a lone high surrogate at the cut");
            Check.Equal('\uD83D', got[cut - 1], "the lone surrogate is kept");

            var rng = new Random(2761);
            char[] pool = { 'a', '\uD83D', '\uDE00', '\uDBFF', '\uDC00' };
            for (int t = 0; t < 4000; t++)
            {
                var chars = new string('y', max + 1 + rng.Next(40)).ToCharArray();
                for (int i = cut - 3; i < cut + 3; i++) chars[i] = pool[rng.Next(pool.Length)];
                string s = new string(chars);
                // The longest prefix up to the cut that does not end inside a pair.
                int want = char.IsHighSurrogate(s[cut - 1]) && char.IsLowSurrogate(s[cut]) ? cut - 1 : cut;
                Check.Equal(s.Substring(0, want) + marker, Text(s), $"trial {t}: {(int)s[cut - 1]:X4} {(int)s[cut]:X4}");
            }
        }

        // ---------- ShortcutUtils.Read: ANSI fields starting with '@' ----------

        // A field starting with '@' is returned as stored, and in an ANSI .lnk that text was decoded as Latin-1, where the
        // shell decodes every field in the ANSI code page: byte 0x80 read as U+0080 after an '@' and as € without one. The
        // text after the '@' now reads as the shell reads the same bytes.
        public void Shortcut_AnsiAtFields_DecodeAsTheShellDoes()
        {
            string dir = Path.Combine(Path.GetTempPath(), "ToolBelt.R276." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string lnk = Path.Combine(dir, "a.lnk");
                var rng = new Random(2762);
                for (int t = 0; t < 60; t++)
                {
                    var tail = new byte[1 + rng.Next(12)];
                    for (int i = 0; i < tail.Length; i++)
                    {
                        byte b;
                        do b = (byte)(t == 0 && i == 0 ? 0x80 : 0x20 + rng.Next(0xE0)); while (b == (byte)'%' || b == 0x7F);
                        tail[i] = b;
                    }
                    // Through the shell (a plain first character), then as stored (an '@' first).
                    File.WriteAllBytes(lnk, AnsiLink(Prefixed((byte)'D', tail), Prefixed((byte)'W', tail), Prefixed((byte)'A', tail), Prefixed((byte)'I', tail)));
                    ShortcutInfo shell = ShortcutUtils.Read(lnk);
                    File.WriteAllBytes(lnk, AnsiLink(Prefixed((byte)'@', tail), Prefixed((byte)'@', tail), Prefixed((byte)'@', tail), Prefixed((byte)'@', tail)));
                    ShortcutInfo stored = ShortcutUtils.Read(lnk);
                    string what = $"trial {t}: {BitConverter.ToString(tail)}";
                    Check.Equal("@" + shell.Description.Substring(1), stored.Description, "description, " + what);
                    Check.Equal("@" + shell.WorkingDirectory.Substring(1), stored.WorkingDirectory, "working directory, " + what);
                    Check.Equal("@" + shell.Arguments.Substring(1), stored.Arguments, "arguments, " + what);
                    Check.Equal("@" + shell.IconPath.Substring(1), stored.IconPath, "icon, " + what);
                }
            }
            finally { Directory.Delete(dir, true); }
        }

        private static byte[] Prefixed(byte first, byte[] tail)
        {
            var b = new byte[tail.Length + 1];
            b[0] = first;
            tail.CopyTo(b, 1);
            return b;
        }

        // A shortcut in the [MS-SHLLINK] layout without IsUnicode: header (HasName | HasWorkingDir | HasArguments |
        // HasIconLocation), the four strings as counted bytes, the terminal block.
        private static byte[] AnsiLink(byte[] name, byte[] workDir, byte[] arguments, byte[] icon)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(0x4C);
            w.Write(new Guid("00021401-0000-0000-C000-000000000046").ToByteArray());
            w.Write(0x04 | 0x10 | 0x20 | 0x40);
            w.Write(new byte[4 + 24 + 4 + 4]);   // attributes, three times, file size, icon index
            w.Write(1);                          // SW_SHOWNORMAL
            w.Write(new byte[2 + 10]);           // hot key, reserved
            foreach (byte[] field in new[] { name, workDir, arguments, icon })
            {
                w.Write((ushort)field.Length);
                w.Write(field);
            }
            w.Write(0);
            return ms.ToArray();
        }

        // ---------- RegistryUtils.GetValue<BigInteger>: long text ----------

        // BigInteger.Parse is quadratic: a 4-million-digit REG_SZ took 35 s to read as a BigInteger, where every other type
        // read it in milliseconds. Long decimal text now parses by halves; every reading still matches BigInteger.Parse.
        public void Registry_LongBigIntegerText_ReadsFastAndExactly()
        {
            const RegistryHive hive = RegistryHive.CurrentUser;
            string key = @"Software\ToolBelt.Windows.Tests\R276." + Guid.NewGuid().ToString("N");
            try
            {
                var rng = new Random(2763);
                string[] spaces = { "", " ", "\t", " \r\n ", "\u000B\u000C" };
                for (int t = 0; t < 300; t++)
                {
                    int n = t < 20 ? 1995 + t / 2 : rng.Next(3) == 0 ? 1 + rng.Next(3000) : 1 + rng.Next(20000);
                    var sb = new StringBuilder();
                    sb.Append(spaces[rng.Next(spaces.Length)]);
                    sb.Append(rng.Next(3) switch { 0 => "-", 1 => "+", _ => "" });
                    for (int i = 0; i < n; i++) sb.Append((char)('0' + (i < 3 && rng.Next(2) == 0 ? 0 : rng.Next(10))));
                    // Now and then something BigInteger.Parse refuses, somewhere in the digits.
                    if (rng.Next(10) == 0) sb[sb.Length - 1 - rng.Next(n)] = "x- .,"[rng.Next(5)];
                    sb.Append(spaces[rng.Next(spaces.Length)]);
                    string text = sb.ToString();
                    BigInteger want = BigInteger.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out BigInteger p) ? p : -1;
                    RegistryUtils.SetValue(hive, key, "v", text, RegistryValueKind.String);
                    Check.True(want == RegistryUtils.GetValue<BigInteger>(hive, key, "v", -1), $"trial {t}: {n} digits, '{text.Substring(0, Math.Min(12, text.Length))}…'");
                }

                // 4 million digits: what took 35 s. Timed in processor time: on a busy machine the wall clock passed 15 s with
                // the fix in place.
                var big = new StringBuilder("-9");
                for (int i = 1; i < 4_000_000; i++) big.Append((char)('0' + (i * 7 + i / 13) % 10));
                RegistryUtils.SetValue(hive, key, "big", big.ToString(), RegistryValueKind.String);
                using var process = Process.GetCurrentProcess();
                TimeSpan start = process.TotalProcessorTime;
                BigInteger read = RegistryUtils.GetValue<BigInteger>(hive, key, "big", 0);
                process.Refresh();
                double cpu = (process.TotalProcessorTime - start).TotalSeconds;
                Check.True(cpu < 15, $"4,000,000 digits took {cpu:F1} s of processor time");
                // Checked without ToString, which is quadratic too: the first and last 50 digits, and the size.
                Check.True(read.Sign < 0, "sign");
                BigInteger abs = BigInteger.Negate(read), head = BigInteger.Pow(10, 4_000_000 - 50);
                Check.True(abs < head * BigInteger.Pow(10, 50) && abs >= head, "4,000,000 digits");
                Check.Equal(big.ToString(1, 50), (abs / head).ToString(CultureInfo.InvariantCulture), "leading digits");
                Check.Equal(big.ToString(big.Length - 50, 50), (abs % BigInteger.Pow(10, 50)).ToString("D50", CultureInfo.InvariantCulture), "trailing digits");
            }
            finally { try { Registry.CurrentUser.DeleteSubKeyTree(key, false); } catch (Exception) { } }
        }
    }
}
