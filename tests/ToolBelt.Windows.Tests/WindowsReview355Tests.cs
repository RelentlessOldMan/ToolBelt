using System;
using System.IO;
using System.Linq;
using System.Text;
using ToolBelt.Tests.Framework;
using ToolBelt.Windows;

namespace ToolBelt.Windows.Tests
{
    // Regressions from review round 355 (Windows satellite, twenty-sixth pass): each test failed before its fix.
    public sealed class WindowsReview355Tests
    {
        // ---------- ClipboardUtils.DecodeDropFiles: a name the block cuts off ----------

        // A list cut inside a name returned the name as far as it went (C:\lo for C:\long-name.txt), naming another file.
        public void Clipboard_DecodeDropFiles_TruncatedNameThrows()
        {
            string list = "C:\\a.txt\0C:\\long-name.txt\0\0";
            byte[] whole = Block(Encoding.Unicode.GetBytes(list), wide: true);
            Same(new[] { "C:\\a.txt", "C:\\long-name.txt" }, ClipboardUtils.DecodeDropFiles(whole));
            // Every cut that leaves the second name without its NUL (odd cuts leave half a code unit) is truncated.
            int secondEnd = 20 + Encoding.Unicode.GetByteCount("C:\\a.txt\0C:\\long-name.txt");
            for (int length = 20 + Encoding.Unicode.GetByteCount("C:\\a.txt\0") + 1; length < secondEnd + 2; length++)
            {
                byte[] cut = whole.Take(length).ToArray();
                Check.Throws<InvalidOperationException>(() => ClipboardUtils.DecodeDropFiles(cut), $"length {length}");
            }
            // Once the name's NUL is in, only the list's empty terminator is missing; since round 356 that is truncated too.
            Check.Throws<InvalidOperationException>(() => ClipboardUtils.DecodeDropFiles(whole.Take(secondEnd + 2).ToArray()));

            // The ANSI form the same way.
            byte[] ansi = Block(Encoding.ASCII.GetBytes("C:\\a.txt\0C:\\b.txt\0\0"), wide: false);
            Same(new[] { "C:\\a.txt", "C:\\b.txt" }, ClipboardUtils.DecodeDropFiles(ansi));
            Check.Throws<InvalidOperationException>(() => ClipboardUtils.DecodeDropFiles(ansi.Take(ansi.Length - 3).ToArray()));
        }

        private static void Same(string[] want, string[] got) => Check.Equal(string.Join("|", want), string.Join("|", got));

        private static byte[] Block(byte[] names, bool wide)
        {
            var block = new byte[20 + names.Length];
            BitConverter.GetBytes(20).CopyTo(block, 0);
            BitConverter.GetBytes(wide ? 1 : 0).CopyTo(block, 16);
            names.CopyTo(block, 20);
            return block;
        }

        // ---------- JobObject.AssignProcess: a handle that is not one ----------

        // A zero handle threw ArgumentException, but any other invalid handle a bare Win32Exception (-2 is the current
        // thread pseudo-handle, not a process).
        public void JobObject_AssignInvalidHandle_NamesTheParameter()
        {
            using var job = new JobObject();
            foreach (long h in new long[] { 0x1234, 0x7FFF_FFF0, -2 + 0x1_0000_0000L, -2 })
                Check.Equal("processHandle", Check.Throws<ArgumentException>(() => job.AssignProcess((IntPtr)h)).ParamName, $"0x{h:X}");
        }

        // ---------- JobObject.Start: the working directory's real limit ----------

        // The doc and message promised 259 characters worked; CreateProcess takes at most 258, a trailing backslash included.
        public void JobObject_WorkingDirectoryLimit_Is258()
        {
            string top = Path.Combine(Path.GetTempPath(), "ToolBeltReview355_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(top);
            try
            {
                using var job = new JobObject();
                foreach (int length in new[] { 257, 258, 259 })
                {
                    string dir = top + "\\" + new string('d', length - top.Length - 1);
                    Check.Equal(length, dir.Length);
                    Directory.CreateDirectory(dir);
                    foreach (string wd in new[] { dir, dir + "\\" })
                    {
                        if (wd.Length <= 258)
                        {
                            using var p = job.Start("cmd.exe", "/c exit 0", wd);
                            Check.True(p.WaitForExit(10000), wd.Length.ToString());
                        }
                        else
                        {
                            var ex = Check.Throws<ArgumentException>(() => job.Start("cmd.exe", "/c exit 0", wd));
                            Check.Equal("workingDirectory", ex.ParamName);
                            Check.True(ex.Message.Contains("at most 258 characters"), ex.Message);
                        }
                    }
                }
            }
            finally
            {
                Directory.Delete(top, recursive: true);
            }
        }

        // ---------- StorageDeviceInfo.GetUncPath / IsNetworkDrive: a drive that is not a letter ----------

        // 1:\x and ß:\x were called local paths (null, false) where Describe throws for them.
        public void StorageDevice_GetUncPath_NonLetterDriveThrows()
        {
            foreach (string p in new[] { "1:\\x", "\u00DF:\\x", "\u0100:\\x", "\\\\?\\1:\\x", "\\\\.\\\u00DF:\\x", "\\\\?\\\u00DF:" })
            {
                Check.Equal("path", Check.Throws<ArgumentException>(() => StorageDeviceInfo.GetUncPath(p)).ParamName, p);
                Check.Equal("path", Check.Throws<ArgumentException>(() => StorageDeviceInfo.IsNetworkDrive(p)).ParamName, p);
                Check.Equal("path", Check.Throws<ArgumentException>(() => StorageDeviceInfo.Describe(p)).ParamName, p);
            }
            // A local drive is still local, in every spelling.
            string root = Path.GetPathRoot(Environment.SystemDirectory)!;
            foreach (string p in new[] { root, root + "x", "\\\\?\\" + root + "x", "\\\\.\\" + root.TrimEnd('\\') })
            {
                Check.Null(StorageDeviceInfo.GetUncPath(p), p);
                Check.False(StorageDeviceInfo.IsNetworkDrive(p), p);
            }
        }
    }
}
