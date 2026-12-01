using System;
using System.IO;
using ToolBelt.Tests.Framework;
using ToolBelt.Windows;

namespace ToolBelt.Windows.Tests
{
    // Review round 251 (Windows satellite, pass 16) regressions.
    public sealed class WindowsReview251Tests
    {
        private static string TempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "ToolBelt.Windows.Tests." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static string Notepad => Path.Combine(Environment.SystemDirectory, "notepad.exe");

        // ---------- ShortcutUtils.Read ----------

        // The shell resolves an "@file,-id" description when asked for it: one it could not load threw a bare COMException
        // out of Read (4 of 315 Start Menu shortcuts), and one it could came back as the resource's text, not what was set.
        public void Read_ResourceStyleDescription_ReadsBackAsStored()
        {
            string dir = TempDir();
            try
            {
                string lnk = Path.Combine(dir, "d.lnk");
                foreach (string description in new[] { "@x", "@ hello", @"@C:\nope.dll,-1", @"@%windir%\system32\shell32.dll,-22567", "plain", "" })
                {
                    ShortcutUtils.Create(lnk, Notepad, description: description);
                    Check.Equal(description, ShortcutUtils.Read(lnk).Description, description);
                }
            }
            finally { Directory.Delete(dir, true); }
        }

        // A shortcut holding only arguments, in the [MS-SHLLINK] layout: header (HasArguments | IsUnicode), the string,
        // the terminal block.
        private static byte[] ArgumentsOnlyLink(string arguments)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(0x4C);
            w.Write(new Guid("00021401-0000-0000-C000-000000000046").ToByteArray());
            w.Write(0x20 | 0x80);
            w.Write(new byte[4 + 24 + 4 + 4]);   // attributes, three times, file size, icon index
            w.Write(1);                          // SW_SHOWNORMAL
            w.Write(new byte[2 + 10]);           // hot key, reserved
            w.Write((ushort)arguments.Length);
            w.Write(System.Text.Encoding.Unicode.GetBytes(arguments));
            w.Write(0);
            return ms.ToArray();
        }

        // Read used a fixed 1,024-character buffer, so arguments the shell stores and returns in full (another tool's, or
        // the shell's own) came back cut at 1,023 characters without a word.
        public void Read_LongArguments_AreNotCut()
        {
            string dir = TempDir();
            try
            {
                string lnk = Path.Combine(dir, "a.lnk");
                foreach (int n in new[] { 1023, 1024, 1025, 5000 })
                {
                    string args = new string('a', n - 1) + "Z";
                    File.WriteAllBytes(lnk, ArgumentsOnlyLink(args));
                    Check.Equal(args, ShortcutUtils.Read(lnk).Arguments, n.ToString());
                }
            }
            finally { Directory.Delete(dir, true); }
        }

        // ---------- ShortcutUtils.Create ----------

        // Arguments were capped at 260 characters, though SetArguments takes INFOTIPSIZE (1,024 with the NUL) since Vista.
        public void Create_ArgumentsUpToInfoTipSize_RoundTrip()
        {
            string dir = TempDir();
            try
            {
                string lnk = Path.Combine(dir, "a.lnk");
                foreach (int n in new[] { 261, 700, 1023 })
                {
                    string args = new string('a', n - 1) + "Z";
                    ShortcutUtils.Create(lnk, Notepad, args);
                    Check.Equal(args, ShortcutUtils.Read(lnk).Arguments, n.ToString());
                }
                Check.Equal("arguments", Check.Throws<ArgumentException>(() => ShortcutUtils.Create(lnk, Notepad, new string('a', 1024))).ParamName);
            }
            finally { Directory.Delete(dir, true); }
        }

        // Only the backslash spellings of the extended-length and device prefixes were stripped: //?/C:/x.exe and
        // //./C:/x.exe, the same file to .NET and Win32, were refused as "the shell does not accept this target".
        public void Create_ForwardSlashDevicePrefixes_AreTheSameTarget()
        {
            string dir = TempDir();
            try
            {
                string lnk = Path.Combine(dir, "t.lnk");
                string slashed = Notepad.Replace('\\', '/');
                foreach (string target in new[] { "//?/" + slashed, "//./" + slashed, @"\\?/" + slashed, "//?\\" + Notepad })
                {
                    ShortcutUtils.Create(lnk, target);
                    Check.Equal(Notepad.ToUpperInvariant(), Path.GetFullPath(ShortcutUtils.Read(lnk).TargetPath).ToUpperInvariant(), target);
                }
            }
            finally { Directory.Delete(dir, true); }
        }

        // ---------- RunElevated ----------

        // The restart kept the host's options up to the first argument equal to the app's path, even when that was an
        // option's value: "dotnet exec --depsfile app.dll app.dll x" restarted with app.dll as the depsfile value only.
        public void RestartCommand_AnOptionValueThatIsTheAppPath_IsKeptAsAValue()
        {
            var m = typeof(RunElevated).GetMethod("RestartCommandFrom", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Check.NotNull(m, "the restart command is computed by RestartCommandFrom");
            string dotnet = @"C:\Program Files\dotnet\dotnet.exe", app = @"C:\apps\app.dll";
            string Restart(params string[] argv) => (((string, string))m!.Invoke(null, new object?[] { dotnet, app, argv, "u" })!).Item2;
            Check.Equal(@"exec --depsfile C:\apps\app.dll C:\apps\app.dll u", Restart("dotnet", "exec", "--depsfile", app, app, "x"));
            Check.Equal(@"--additional-deps C:\apps\app.dll --roll-forward Major C:\apps\app.dll u", Restart("dotnet", "--additional-deps", app, "--roll-forward", "Major", app, app));
            // As before: plain, with options, and an app path the walk does not find where it expects.
            Check.Equal(@"C:\apps\app.dll u", Restart("dotnet", app, app));
            Check.Equal(@"exec --runtimeconfig x.json C:\apps\app.dll u", Restart("dotnet", "exec", "--runtimeconfig", "x.json", app));
            Check.Equal(@"weird C:\apps\app.dll u", Restart("dotnet", "weird", app));
            Check.Equal(@"C:\apps\app.dll u", Restart("dotnet", "other.dll"));
        }

        // ---------- ScreenCapture ----------

        // A region too large for one image was reported against the width, even when the height was the bad argument.
        public void CaptureRegion_TooLargeAnArea_NamesTheLargerSide()
        {
            Check.Equal("height", Check.Throws<ArgumentOutOfRangeException>(() => ScreenCapture.CaptureRegion(0, 0, 1, int.MaxValue - 5)).ParamName);
            Check.Equal("width", Check.Throws<ArgumentOutOfRangeException>(() => ScreenCapture.CaptureRegion(0, 0, int.MaxValue - 5, 1)).ParamName);
            Check.Equal("width", Check.Throws<ArgumentOutOfRangeException>(() => ScreenCapture.CaptureRegion(0, 0, 1 << 20, 1 << 20)).ParamName);
        }
    }
}
