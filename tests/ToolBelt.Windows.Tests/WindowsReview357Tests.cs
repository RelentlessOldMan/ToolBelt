using System;
using System.IO;
using System.Text;
using ToolBelt.Tests.Framework;
using ToolBelt.Windows;

namespace ToolBelt.Windows.Tests
{
    // Regressions from review round 357 (Windows satellite, twenty-eighth pass): each test failed before its fix.
    public sealed class WindowsReview357Tests
    {
        // ---------- FileAssociation: the type is what follows the last dot ----------

        // Round 356 trimmed leading spaces, then dots, once each: ". .txt" stayed unknown, and "x.txt" was queried as ".x.txt",
        // though the shell reads a. .txt and ax.txt as .txt files. Graded against Path.GetExtension of a file named "a" + it.
        public void FileAssociation_ReadsTheTypeAfterTheLastDot()
        {
            var rng = new Random(357);
            string[] types = { "txt", "exe", "ini", " txt", "zz_toolbelt_unregistered" };
            const string junk = " .x";
            for (int trial = 0; trial < 300; trial++)
            {
                var sb = new StringBuilder();
                for (int k = rng.Next(5); k > 0; k--) sb.Append(junk[rng.Next(junk.Length)]);
                sb.Append('.').Append(types[rng.Next(types.Length)]);
                for (int k = rng.Next(3); k > 0; k--) sb.Append(rng.Next(2) == 0 ? ' ' : '.');
                string given = sb.ToString();
                string reference = Path.GetExtension("a" + given.TrimEnd(' ', '.'));
                Check.Equal(FileAssociation.GetProgId(reference), FileAssociation.GetProgId(given), $"'{given}' vs '{reference}'");
            }
            string txt = FileAssociation.GetProgId(".txt")!;
            string unknown = FileAssociation.GetProgId(".zz_toolbelt_unregistered")!;
            Check.True(txt != unknown);
            foreach (string given in new[] { ". .txt", " . .txt", "x.txt", "tar.txt", "..txt", " .txt", "txt", " txt", ".txt. " })
                Check.Equal(txt, FileAssociation.GetProgId(given), $"'{given}'");
            foreach (string given in new[] { ". txt", "txt.zz_toolbelt_unregistered", ". . txt" })
                Check.Equal(unknown, FileAssociation.GetProgId(given), $"'{given}'");
        }
    }
}
