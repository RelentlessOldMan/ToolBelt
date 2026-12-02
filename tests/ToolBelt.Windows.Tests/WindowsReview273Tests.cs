using System;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using ToolBelt.Tests.Framework;
using ToolBelt.Windows;

namespace ToolBelt.Windows.Tests
{
    // Review round 273 (Windows satellite, pass 20) regressions.
    public sealed class WindowsReview273Tests
    {
        // ---------- RegistryUtils.GetValue: enum names that differ only in case ----------

        private enum Cased { A = 1, a = 2, Bb = 3, BB = 4 }

        [Flags]
        private enum CasedFlags { X = 1, x = 2, Y = 4 }

        [Flags]
        private enum SignedFlags : sbyte { Low = 1, low = 2, Neg = -128 }

        // Enum.Parse ignoring case read the first name that matched: a stored "a" came back as A, "BB" as Bb, and flags
        // "X, x" as X alone. The exact name now wins; text in another case still reads, name by name.
        public void Registry_EnumNamesDifferingOnlyInCase_ReadBackExactly()
        {
            const RegistryHive hive = RegistryHive.CurrentUser;
            string key = @"Software\ToolBelt.Windows.Tests\R273." + Guid.NewGuid().ToString("N");
            try
            {
                foreach (Cased c in Enum.GetValues(typeof(Cased)))
                {
                    RegistryUtils.SetValue(hive, key, "v", c);
                    Check.Equal(c, RegistryUtils.GetValue<Cased>(hive, key, "v"), c.ToString());
                }
                foreach (CasedFlags f in new[] { CasedFlags.x, CasedFlags.X | CasedFlags.x, CasedFlags.x | CasedFlags.Y, (CasedFlags)7 })
                {
                    RegistryUtils.SetValue(hive, key, "v", f);
                    Check.Equal(f, RegistryUtils.GetValue<CasedFlags>(hive, key, "v"), f.ToString());
                }
                // Stored as text by hand: an exact part keeps its case, another is read case-insensitively.
                RegistryUtils.SetValue(hive, key, "v", "X, x");
                Check.Equal(CasedFlags.X | CasedFlags.x, RegistryUtils.GetValue<CasedFlags>(hive, key, "v"));
                RegistryUtils.SetValue(hive, key, "v", " x , y ");
                Check.Equal(CasedFlags.x | CasedFlags.Y, RegistryUtils.GetValue<CasedFlags>(hive, key, "v"));
                RegistryUtils.SetValue(hive, key, "v", "bB");
                Check.Equal(Cased.Bb, RegistryUtils.GetValue<Cased>(hive, key, "v"));
                RegistryUtils.SetValue(hive, key, "v", "neg, low");
                Check.Equal(SignedFlags.Neg | SignedFlags.low, RegistryUtils.GetValue<SignedFlags>(hive, key, "v"));
                RegistryUtils.SetValue(hive, key, "v", "NEG, Low");
                Check.Equal(SignedFlags.Neg | SignedFlags.Low, RegistryUtils.GetValue<SignedFlags>(hive, key, "v"));
                RegistryUtils.SetValue(hive, key, "v", "Low, nope");
                Check.Equal((SignedFlags)0, RegistryUtils.GetValue<SignedFlags>(hive, key, "v"), "an unknown name reads as the default");
            }
            finally { try { Registry.CurrentUser.DeleteSubKeyTree(key, false); } catch (Exception) { } }
        }

        // ---------- ShortcutUtils.Read: fields starting with '@' ----------

        // The shell reads an "@file,-id" arguments, working directory or icon location as a resource string: arguments
        // "@response.rsp" threw a bare COMException (E_FAIL) out of Read, "@shell32.dll,-4097" came back as a sentence
        // about formatting a disk, and such an icon path as "". Each field now reads back as it was set.
        public void Shortcut_FieldsStartingWithAt_ReadBackAsSet()
        {
            string dir = Path.Combine(Path.GetTempPath(), "tb273-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string target = Path.Combine(Environment.SystemDirectory, "cmd.exe");
                string lnk = Path.Combine(dir, "a.lnk");
                foreach (string text in new[] { "@response.rsp", "@x", "@shell32.dll,-4097", "@shell32.dll,-1", "@", "@%TEMP%\\a", "@\uD800z" })
                {
                    ShortcutUtils.Create(lnk, target, arguments: text, workingDirectory: text, iconPath: text, iconIndex: 3);
                    ShortcutInfo info = ShortcutUtils.Read(lnk);
                    Check.True(string.Equals(target, info.TargetPath, StringComparison.OrdinalIgnoreCase), text + ": target " + info.TargetPath);
                    Check.Equal(text, info.Arguments, "arguments " + text);
                    Check.Equal(text, info.WorkingDirectory, "working directory " + text);
                    Check.Equal(text, info.IconPath, "icon " + text);
                    Check.Equal(3, info.IconIndex, "icon index " + text);
                }

                // Random fields, some starting with '@', each read back as set.
                var rng = new Random(2731);
                const string chars = "@abc XYZ-_.,\\:%019\u00e9\u4e2d";
                string Field() => rng.Next(3) == 0 ? "" : (rng.Next(2) == 0 ? "@" : "") + new string(Enumerable.Range(0, 1 + rng.Next(40)).Select(_ => chars[rng.Next(chars.Length)]).ToArray()).Trim();
                for (int t = 0; t < 60; t++)
                {
                    string args = Field(), work = Field(), icon = Field();
                    ShortcutUtils.Create(lnk, target, arguments: args, workingDirectory: work, iconPath: icon);
                    ShortcutInfo info = ShortcutUtils.Read(lnk);
                    Check.Equal(args, info.Arguments, $"trial {t}: arguments");
                    if (work.StartsWith('@')) Check.Equal(work, info.WorkingDirectory, $"trial {t}: working directory");
                    if (icon.StartsWith('@')) Check.Equal(icon, info.IconPath, $"trial {t}: icon");
                }
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}
