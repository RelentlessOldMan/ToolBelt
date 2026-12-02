using System;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using ToolBelt.Tests.Framework;
using ToolBelt.Windows;

namespace ToolBelt.Windows.Tests
{
    // Review round 264 (Windows satellite, pass 18) regressions.
    public sealed class WindowsReview264Tests
    {
        private static string TempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "ToolBelt.Windows.Tests." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        // ---------- ShortcutUtils.Read ----------

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SHSimpleIDListFromPath(string path);
        [DllImport("shell32.dll")] private static extern void ILFree(IntPtr pidl);

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
        }

        [ComImport, Guid("0000010B-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPersistFile
        {
            void GetClassID(out Guid pClassID);
            [PreserveSig] int IsDirty();
            void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, int dwMode);
            void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        }

        // A shortcut the shell writes as an item ID list alone, as Explorer does for a long target.
        private static void SaveIdListShortcut(string lnk, string target)
        {
            IntPtr pidl = SHSimpleIDListFromPath(target);
            Check.True(pidl != IntPtr.Zero, "an ID list for " + target.Length + " characters");
            var link = (IShellLinkW)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"))!)!;
            try
            {
                link.SetIDList(pidl);
                ((IPersistFile)link).Save(lnk, true);
            }
            finally { ILFree(pidl); Marshal.FinalReleaseComObject(link); }
        }

        // The shell cut a path it built from an item ID list at 259 characters with no error, so a long target read back as
        // another (shorter) path. Graded over random targets of 100 to 2,000 characters, short ones included.
        public void Shortcut_LongIdListTarget_ReadsWhole()
        {
            string dir = TempDir();
            try
            {
                var rng = new Random(264);
                for (int trial = 0; trial < 40; trial++)
                {
                    int length = trial == 0 ? 259 : trial == 1 ? 260 : rng.Next(100, 2000);
                    var sb = new StringBuilder(@"C:\r264");
                    while (sb.Length < length - 11) sb.Append('\\').Append(new string((char)('a' + rng.Next(26)), rng.Next(1, 30)));
                    sb.Length = Math.Min(sb.Length, length - 11);
                    if (sb[sb.Length - 1] == '\\') sb.Append('x');
                    string target = sb.Append(@"\target.exe").ToString();
                    string lnk = Path.Combine(dir, trial + ".lnk");
                    SaveIdListShortcut(lnk, target);
                    // The shell gives a path of 260 or more characters in its extended form, which names the same file.
                    string read = ShortcutUtils.Read(lnk).TargetPath;
                    Check.True(read == target || read == @"\\?\" + target, $"{target.Length} characters: read {read.Length}, {read}");
                }
            }
            finally { Directory.Delete(dir, true); }
        }

        // Encoding.Unicode turned a lone surrogate in the description into U+FFFD, where the other fields kept it. Graded
        // over random descriptions of letters, pairs and lone halves: each reads back as its code units.
        public void Shortcut_DescriptionWithALoneSurrogate_ReadsAsStored()
        {
            string dir = TempDir();
            try
            {
                string target = Path.Combine(Environment.SystemDirectory, "notepad.exe");
                var rng = new Random(2640);
                string[] pieces = { "a", "Z", "é", "\U0001F600", "\uD800", "\uDBFF", "\uDC00", "\uDFFF", " ", "語" };
                for (int trial = 0; trial < 150; trial++)
                {
                    var sb = new StringBuilder();
                    int n = rng.Next(1, 40);
                    for (int i = 0; i < n; i++) sb.Append(pieces[rng.Next(pieces.Length)]);
                    if (trial == 0) { sb.Clear().Append("x\uD800y"); }
                    string description = sb.ToString();
                    string lnk = Path.Combine(dir, trial + ".lnk");
                    ShortcutUtils.Create(lnk, target, description: description);
                    Check.Equal(description, ShortcutUtils.Read(lnk).Description, $"trial {trial}");
                }
            }
            finally { Directory.Delete(dir, true); }
        }

        // ---------- PowerStatus ----------

        private static PowerStatusInfo FromRaw(byte ac, byte flag, byte percent)
        {
            Type? raw = typeof(PowerStatus).GetNestedType("SYSTEM_POWER_STATUS", BindingFlags.NonPublic);
            MethodInfo? m = typeof(PowerStatus).GetMethod("FromRaw", BindingFlags.NonPublic | BindingFlags.Static);
            Check.NotNull(raw, "SYSTEM_POWER_STATUS");
            Check.NotNull(m, "PowerStatus decodes the raw status in FromRaw");
            object s = Activator.CreateInstance(raw!)!;
            raw!.GetField("ACLineStatus")!.SetValue(s, ac);
            raw.GetField("BatteryFlag")!.SetValue(s, flag);
            raw.GetField("BatteryLifePercent")!.SetValue(s, percent);
            raw.GetField("BatteryLifeTime")!.SetValue(s, 0xFFFFFFFFu);
            return (PowerStatusInfo)m!.Invoke(null, new[] { s })!;
        }

        // The API defines the line as 0, 1 or 255 and the charge as 0–100 or 255. A driver's 2 read as "on battery", and a
        // charge of 101 to 254 came through, past the documented 0–100. Every byte of each is checked.
        public void PowerStatus_ValuesTheApiDoesNotDefine_AreUnknown()
        {
            for (int v = 0; v < 256; v++)
            {
                PowerStatusInfo info = FromRaw((byte)v, 1, (byte)v);
                Check.Equal(v == 0 ? false : v == 1 ? true : (bool?)null, info.AcLineOnline, $"line {v}");
                Check.Equal(v <= 100 ? v : (int?)null, info.BatteryChargePercent, $"charge {v}");
            }
        }

        // ---------- JobObject.Start ----------

        // A file name too long by itself blamed the arguments, even when there were none. Over random lengths around the
        // limit, the parameter named is the one that is too long: the file name if its quoted form alone is.
        public void JobObject_TooLongFileName_IsNamed()
        {
            const int max = 32766;
            using var job = new JobObject();
            var rng = new Random(2641);
            for (int trial = 0; trial < 60; trial++)
            {
                int name = max - 8 + rng.Next(16);
                string? args = rng.Next(3) == 0 ? null : new string('b', rng.Next(1, 20));
                int line = name + 2 + (args is null ? 0 : args.Length + 1);
                if (line <= max) continue;
                var ex = Check.Throws<ArgumentException>(() => job.Start(new string('a', name), args));
                Check.Equal(name + 2 > max ? "fileName" : "arguments", ex.ParamName, $"name {name}, arguments {args?.Length}");
            }
            Check.Equal("fileName", Check.Throws<ArgumentException>(() => job.Start(new string('a', 32770))).ParamName);
        }

        // ---------- RegistryUtils.GetValue<T> ----------

        private const RegistryHive Hive = RegistryHive.CurrentUser;

        private static string NewKey() => @"Software\ToolBelt.Windows.Tests\R264." + Guid.NewGuid().ToString("N");

        private static void Cleanup(string sub)
        {
            try { RegistryUtils.DeleteKey(Hive, sub); } catch (Exception) { }
        }

        // The word read as unsigned, then (on overflow) as stored signed, then the default: as for the integer types.
        internal static Half HalfOf(ulong unsigned, long signed, Half fallback)
        {
            Half u = (Half)(double)unsigned;
            if (!Half.IsInfinity(u)) return u;
            Half s = (Half)(double)signed;
            return Half.IsInfinity(s) ? fallback : s;
        }

        // Half.Parse gives ∞ for a number past its range where the others throw, so a negative word stored by its bits
        // (Half −1 as DWORD 0xFFFFFFFF) read back as +∞, and DWORD 70000 as +∞ rather than the default. Graded over random
        // words of every size.
        public void Registry_WordIntoHalf_IsNeverInfinite()
        {
            string sub = NewKey();
            try
            {
                var rng = new Random(2642);
                for (int trial = 0; trial < 400; trial++)
                {
                    bool qword = trial % 2 == 1;
                    long bits = rng.Next(4) switch
                    {
                        0 => rng.Next(-70000, 70000),
                        1 => rng.Next(-65600, -65400),
                        2 => rng.Next(65400, 65600),
                        _ => (long)(rng.NextDouble() * 2e18) * (rng.Next(2) * 2 - 1),
                    };
                    if (trial < 4) bits = new[] { -1L, 70000L, -65504L, 65519L }[trial];
                    object value = qword ? bits : (object)unchecked((int)bits);
                    RegistryUtils.SetValue(Hive, sub, "w", value, qword ? RegistryValueKind.QWord : RegistryValueKind.DWord);
                    long signed = qword ? bits : unchecked((int)bits);
                    ulong unsigned = qword ? unchecked((ulong)bits) : unchecked((uint)(int)bits);
                    Half got = RegistryUtils.GetValue<Half>(Hive, sub, "w", (Half)(-9));
                    Check.Equal(HalfOf(unsigned, signed, (Half)(-9)), got, (qword ? "QWORD " : "DWORD ") + bits);
                }
            }
            finally { Cleanup(sub); }
        }

        // Round 258's parse of a word's text reached every type with a Parse: DWORD 5 read as 5 days, as IP address
        // 0.0.0.5 and as the URI "5", where it had read as the default. Only the wide number types parse it.
        public void Registry_WordIntoAnotherParsableType_ReadsTheDefault()
        {
            string sub = NewKey();
            try
            {
                var rng = new Random(2643);
                var fallbackUri = new Uri("http://fallback.invalid/");
                var fallbackIp = IPAddress.Parse("10.9.8.7");
                for (int trial = 0; trial < 60; trial++)
                {
                    bool qword = trial % 2 == 1;
                    long bits = trial < 2 ? 5 : rng.Next(1, 100000);
                    RegistryUtils.SetValue(Hive, sub, "w", qword ? bits : (object)(int)bits, qword ? RegistryValueKind.QWord : RegistryValueKind.DWord);
                    string at = (qword ? "QWORD " : "DWORD ") + bits;
                    Check.Equal(TimeSpan.FromSeconds(-3), RegistryUtils.GetValue<TimeSpan>(Hive, sub, "w", TimeSpan.FromSeconds(-3)), at);
                    Check.Equal(TimeSpan.FromSeconds(-3), RegistryUtils.GetValue<TimeSpan?>(Hive, sub, "w", TimeSpan.FromSeconds(-3)), at);
                    Check.True(ReferenceEquals(fallbackIp, RegistryUtils.GetValue<IPAddress>(Hive, sub, "w", fallbackIp)), at);
                    Check.True(ReferenceEquals(fallbackUri, RegistryUtils.GetValue<Uri>(Hive, sub, "w", fallbackUri)), at);
                    Check.Equal(new Version(9, 9), RegistryUtils.GetValue<Version>(Hive, sub, "w", new Version(9, 9)), at);
                    // The wide number types still read the number.
                    Check.Equal((Int128)bits, RegistryUtils.GetValue<Int128>(Hive, sub, "w", -1), at);
                    Check.Equal((nint)bits, RegistryUtils.GetValue<nint>(Hive, sub, "w", -1), at);
                }
            }
            finally { Cleanup(sub); }
        }

        // ---------- DriveAndVolumeInfo.GetSpace ----------

        // Windows takes //./, //?/ and their mixes as the \\.\ device prefix, but GetSpace's fix-ups looked for backslashes
        // only, so //./C: and //?/C: threw Win32Exception where \\.\C: worked. Every mix of separators, with and without a
        // trailing one and a folder, gives the drive's figures.
        public void GetSpace_DevicePathWithForwardSlashes_Works()
        {
            char drive = Environment.SystemDirectory[0];
            long total = DriveAndVolumeInfo.GetSpace(drive + @":\").TotalBytes;
            char[] seps = { '\\', '/' };
            int checkedPaths = 0;
            foreach (char a in seps) foreach (char b in seps) foreach (char c in seps) foreach (char kind in new[] { '.', '?' })
                foreach (string tail in new[] { "", "\\", "/", "\\Windows", "/Windows" })
                {
                    string prefix = new string(new[] { a, b, kind, c });
                    // \\?\ itself is the literal form: no / is a separator after it, and \\?\C: alone is taken as the drive.
                    if (prefix == @"\\?\" && tail.IndexOf('/') >= 0) continue;
                    string path = prefix + drive + ":" + tail;
                    Check.Equal(total, DriveAndVolumeInfo.GetSpace(path).TotalBytes, path);
                    checkedPaths++;
                }
            Check.True(checkedPaths > 70, $"{checkedPaths} paths");
        }
    }
}
