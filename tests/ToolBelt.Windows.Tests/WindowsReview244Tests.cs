using System;
using System.IO;
using Microsoft.Win32;
using ToolBelt.Tests.Framework;
using ToolBelt.Windows;

namespace ToolBelt.Windows.Tests
{
    // Review round 244 (Windows satellite, pass 15) regressions.
    public sealed class WindowsReview244Tests
    {
        private const RegistryHive Hive = RegistryHive.CurrentUser;

        private static string FreshSubKey() => @"Software\ToolBelt.Windows.Tests\" + Guid.NewGuid().ToString("N");

        private static void DeleteTree(string sub)
        {
            using RegistryKey cu = Registry.CurrentUser;
            try { cu.DeleteSubKeyTree(sub, throwOnMissingSubKey: false); } catch (Exception) { }
        }

        private static bool KeyExists(string sub)
        {
            using RegistryKey? k = Registry.CurrentUser.OpenSubKey(sub);
            return k != null;
        }

        private static string TempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "ToolBelt.Windows.Tests." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static string Notepad => Path.Combine(Environment.SystemDirectory, "notepad.exe");

        // ---------- ShortcutUtils.Read ----------

        // The shell loads a cut-short .lnk without complaint: cut at any length from 77 bytes on, Read returned the Desktop,
        // an empty target or part of a name instead of throwing InvalidDataException.
        public void Read_ATruncatedShortcut_IsRefusedAtEveryLength()
        {
            string dir = TempDir();
            try
            {
                string lnk = Path.Combine(dir, "whole.lnk");
                ShortcutUtils.Create(lnk, Notepad, "/a \"b c\"", dir, "a description", Notepad, 2);
                byte[] whole = File.ReadAllBytes(lnk);
                Check.True(string.Equals(Notepad, ShortcutUtils.Read(lnk).TargetPath, StringComparison.OrdinalIgnoreCase), "the whole file reads");
                string cut = Path.Combine(dir, "cut.lnk");
                int accepted = 0;
                string first = "";
                for (int length = 0x4C; length < whole.Length; length++)
                {
                    File.WriteAllBytes(cut, whole.AsSpan(0, length).ToArray());
                    try
                    {
                        ShortcutUtils.Read(cut);
                        if (accepted++ == 0) first = $"cut to {length} of {whole.Length} bytes was read";
                    }
                    catch (InvalidDataException) { }
                }
                Check.Equal(0, accepted, first);
                // Guard: bytes after the terminal block are ignored, as the shell ignores them.
                var padded = new byte[whole.Length + 16];
                whole.CopyTo(padded, 0);
                File.WriteAllBytes(cut, padded);
                Check.True(string.Equals(Notepad, ShortcutUtils.Read(cut).TargetPath, StringComparison.OrdinalIgnoreCase));
                // Guard: a file that is not a shortcut is still refused.
                File.WriteAllBytes(cut, new byte[200]);
                Check.Throws<InvalidDataException>(() => ShortcutUtils.Read(cut));
            }
            finally { Directory.Delete(dir, true); }
        }

        // ---------- ShortcutUtils.Create ----------

        // The device prefix was not stripped like \\?\: \\.\C:\x.exe was written as \\C:\x.exe, a share on a server "C:".
        public void Create_ADevicePrefixedTarget_IsWrittenAsItsPlainPath()
        {
            string dir = TempDir();
            try
            {
                string lnk = Path.Combine(dir, "dev.lnk");
                ShortcutUtils.Create(lnk, @"\\.\" + Notepad);
                Check.True(string.Equals(Notepad, ShortcutUtils.Read(lnk).TargetPath, StringComparison.OrdinalIgnoreCase));
                ShortcutUtils.Create(lnk, @"\\?\" + Notepad);   // guard: the extended-length prefix as before
                Check.True(string.Equals(Notepad, ShortcutUtils.Read(lnk).TargetPath, StringComparison.OrdinalIgnoreCase));
            }
            finally { Directory.Delete(dir, true); }
        }

        // .NET 8's GetFullPath takes characters no file name can hold, so a|b.lnk reached the shell and came out as
        // FileNotFoundException.
        public void ShortcutPath_WithACharacterNoFileNameHolds_IsAnArgumentException()
        {
            string dir = TempDir();
            try
            {
                foreach (char c in new[] { '|', '<', '>', '"', '*', '?', '\u0001', '\u001F' })
                {
                    string lnk = Path.Combine(dir, "a" + c + "b.lnk");
                    Check.Equal("shortcutPath", Check.Throws<ArgumentException>(() => ShortcutUtils.Create(lnk, Notepad), "Create " + (int)c).ParamName);
                    Check.Equal("shortcutPath", Check.Throws<ArgumentException>(() => ShortcutUtils.Read(lnk), "Read " + (int)c).ParamName);
                }
                // Guard: an extended-length shortcut path, whose prefix holds a '?', still works.
                string ok = @"\\?\" + Path.Combine(dir, "ok.lnk");
                ShortcutUtils.Create(ok, Notepad);
                Check.True(string.Equals(Notepad, ShortcutUtils.Read(ok).TargetPath, StringComparison.OrdinalIgnoreCase));
            }
            finally { Directory.Delete(dir, true); }
        }

        // ---------- ClipboardUtils.SetText ----------

        // Clipboard text ends at a NUL: "a\0b" was stored and read back as "a". Refused before the clipboard is touched.
        public void SetText_WithANul_IsRefused()
        {
            Check.Equal("text", Check.Throws<ArgumentException>(() => ClipboardUtils.SetText("a\0b")).ParamName);
            Check.Equal("text", Check.Throws<ArgumentException>(() => ClipboardUtils.SetText("\0")).ParamName);
        }

        // ---------- RegistryUtils.SetValue ----------

        // A Uri given ExpandString went through ToString(), which unescapes: http://x/a%20b was stored as "http://x/a b".
        public void SetValue_AUriAsExpandString_KeepsItsEscaping()
        {
            string sub = FreshSubKey();
            try
            {
                var uri = new Uri("http://x/a%20b?q=%41");
                RegistryUtils.SetValue(Hive, sub, "e", uri, RegistryValueKind.ExpandString);
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(sub)!)
                {
                    Check.Equal(RegistryValueKind.ExpandString, k.GetValueKind("e"));
                    Check.Equal("http://x/a%20b?q=%41", k.GetValue("e", null, RegistryValueOptions.DoNotExpandEnvironmentNames));
                }
                RegistryUtils.SetValue(Hive, sub, "s", uri);   // guard: the unknown kind as before
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(sub)!)
                {
                    Check.Equal(RegistryValueKind.String, k.GetValueKind("s"));
                    Check.Equal("http://x/a%20b?q=%41", k.GetValue("s"));
                }
            }
            finally { DeleteTree(sub); }
        }

        // A value RegistryKey refused as a DWORD or QWORD threw only after the subkey path was created, leaving the new
        // nested keys behind.
        public void SetValue_AValueNoWordHolds_CreatesNoKeys()
        {
            string sub = FreshSubKey();
            try
            {
                var values = new object[] { new byte[] { 1 }, new[] { "x" }, Guid.NewGuid(), new DateTime(2020, 1, 1), new object() };
                foreach (RegistryValueKind kind in new[] { RegistryValueKind.DWord, RegistryValueKind.QWord })
                    foreach (object value in values)
                    {
                        var ex = Check.Throws<ArgumentException>(() => RegistryUtils.SetValue(Hive, sub + @"\a\b\c", "v", value, kind), $"{value.GetType().Name} as {kind}");
                        Check.Equal("value", ex.ParamName);
                        Check.False(KeyExists(sub), $"{value.GetType().Name} as {kind} left keys behind");
                    }
                // Guard: what RegistryKey converted before still stores (bool as 1).
                RegistryUtils.SetValue(Hive, sub + @"\a", "t", true, RegistryValueKind.DWord);
                Check.Equal(1L, Convert.ToInt64(RegistryUtils.GetValue(Hive, sub + @"\a", "t")));
            }
            finally { DeleteTree(sub); }
        }
    }
}
