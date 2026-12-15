using System;
using System.IO;
using System.Linq;
using System.Text;
using ToolBelt.Tests.Framework;
using ToolBelt.Windows;

namespace ToolBelt.Windows.Tests
{
    // Regressions from review round 356 (Windows satellite, twenty-seventh pass): each test failed before its fix.
    public sealed class WindowsReview356Tests
    {
        // ---------- ClipboardUtils.DecodeDropFiles: a block that ends between names ----------

        // Round 355 made a name cut off mid-way throw, but a block cut between two names (or right after the header) was
        // returned as a complete, shorter list: the parser cannot know no more names followed.
        public void Clipboard_DecodeDropFiles_ListWithoutItsEmptyNameThrows()
        {
            string[] names = { "C:\\a", "C:\\bb\\c.txt", "D:\\x" };
            foreach (bool wide in new[] { true, false })
            {
                Encoding enc = wide ? Encoding.Unicode : Encoding.ASCII;
                int unit = wide ? 2 : 1;
                byte[] whole = Block(enc.GetBytes(string.Join("\0", names) + "\0\0"), wide);
                Check.Equal(string.Join("|", names), string.Join("|", ClipboardUtils.DecodeDropFiles(whole)));
                // Padding after the empty name (a rounded-up allocation) is ignored.
                Check.Equal(string.Join("|", names), string.Join("|", ClipboardUtils.DecodeDropFiles(whole.Concat(new byte[7]).ToArray())));
                // Every shorter block, at a name boundary or not, header-only included, is truncated.
                for (int length = 20; length < whole.Length; length++)
                {
                    byte[] cut = whole.Take(length).ToArray();
                    Check.Throws<InvalidOperationException>(() => ClipboardUtils.DecodeDropFiles(cut), $"wide={wide} length={length}");
                }
                // An empty list is the empty name alone.
                Check.Equal(0, ClipboardUtils.DecodeDropFiles(Block(new byte[unit], wide)).Length);
            }
        }

        // ---------- JobObject.AssignProcess: the current-process pseudo-handle ----------

        // -1 (INVALID_HANDLE_VALUE, and GetCurrentProcess's pseudo-handle) was accepted: the caller joined its own job and a
        // kill-on-close one terminated it on Dispose. The job here does not kill on close, so the old code only fails the test.
        public void JobObject_AssignMinusOne_Throws()
        {
            using var job = new JobObject(killOnClose: false);
            Check.Equal("processHandle", Check.Throws<ArgumentException>(() => job.AssignProcess(new IntPtr(-1))).ParamName);
        }

        // ---------- FileAssociation: leading dots and spaces ----------

        // "..txt" and " .txt" were answered as unknown types. An extension is read as that of a file named "a" + it, so the
        // answer must match the one for Path.GetExtension of that name.
        public void FileAssociation_LeadingDotsAndSpaces_ReadAsAFileName()
        {
            foreach (string ext in new[] { ".txt", ".exe", ".ini", ".bat", ".zz_toolbelt_unregistered" })
            {
                string bare = ext.Substring(1);
                foreach (string given in new[] { "." + ext, ".." + ext, " " + ext, "  ." + ext, " " + bare, ". " + bare, "." + ext + ". ", " " + ext + " " })
                {
                    string reference = given.Contains('.') ? Path.GetExtension("a" + given.TrimEnd(' ', '.')) : "." + given.Trim();
                    Check.Equal(FileAssociation.GetProgId(reference), FileAssociation.GetProgId(given), $"'{given}' vs '{reference}'");
                    Check.Equal(FileAssociation.GetOpenCommand(reference), FileAssociation.GetOpenCommand(given), $"'{given}'");
                }
            }
            Check.Equal(FileAssociation.GetProgId(".txt"), FileAssociation.GetProgId("..txt"));
            // A space after the dot belongs to the extension (a. txt is not a .txt file): answered as an unregistered type.
            string unknown = FileAssociation.GetProgId(".zz_toolbelt_unregistered")!;
            foreach (string bare in new[] { "txt", "exe", "ini" })
            {
                Check.True(FileAssociation.GetProgId("." + bare) != unknown, bare);
                Check.Equal(unknown, FileAssociation.GetProgId(". " + bare), bare);
            }
            foreach (string blank in new[] { " ", ".", "..", " . ", " ..", ". ." })
                Check.Equal("extension", Check.Throws<ArgumentException>(() => FileAssociation.GetProgId(blank)).ParamName, $"'{blank}'");
        }

        private static byte[] Block(byte[] names, bool wide)
        {
            var block = new byte[20 + names.Length];
            BitConverter.GetBytes(20).CopyTo(block, 0);
            BitConverter.GetBytes(wide ? 1 : 0).CopyTo(block, 16);
            names.CopyTo(block, 20);
            return block;
        }
    }
}
