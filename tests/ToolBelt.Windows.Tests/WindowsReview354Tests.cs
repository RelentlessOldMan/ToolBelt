using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using ToolBelt.Tests.Framework;
using ToolBelt.Windows;

namespace ToolBelt.Windows.Tests
{
    // Regressions from review round 354 (Windows satellite, twenty-fifth pass): each test failed before its fix.
    public sealed class WindowsReview354Tests
    {
        // ---------- EventLogWriter: a source past the registry's 255-character limit ----------

        // The constructor took any length, and Write logged under it: such a source can never be registered, and events
        // with provider names of thousands of characters broke readers of the whole log. Nothing here writes an event.
        public void EventLogWriter_OverlongSource_Rejected()
        {
            foreach (int length in new[] { 256, 1000, 40000 })
                Check.Equal("source", Check.Throws<ArgumentException>(() => new EventLogWriter(new string('s', length))).ParamName);
            using (var writer = new EventLogWriter("ToolBeltReview354" + new string('s', 255 - 17)))
                Check.Equal(255, writer.Source.Length);
        }

        // ---------- FileAssociation: trailing spaces and dots ----------

        // ".txt " and ".txt." were answered as unknown types (the Open With chooser), though Windows strips trailing spaces
        // and dots from file names; " ", "." and ".." were answered rather than rejected.
        public void FileAssociation_TrailingDotsAndSpaces_AreIgnored()
        {
            Func<string, string?>[] queries =
            {
                FileAssociation.GetAssociatedExecutable, FileAssociation.GetFriendlyAppName, FileAssociation.GetOpenCommand, FileAssociation.GetProgId,
            };
            foreach (string ext in new[] { "txt", "exe", "ini", "log", "xml", "htm", "bat", "zzqqunknown" })
                foreach (string suffix in new[] { " ", ".", "..", " . ", ". ", "   " })
                    foreach (var query in queries)
                    {
                        string? want = query("." + ext);
                        Check.Equal(want, query("." + ext + suffix), $"'.{ext}{suffix}'");
                        Check.Equal(want, query(ext + suffix), $"'{ext}{suffix}'");
                    }
            foreach (string blank in new[] { " ", ".", "..", ". ", " .", ".  .", "\u0020\u0020", "\t", ".\t", ". \t." })
                foreach (var query in queries)
                    Check.Equal("extension", Check.Throws<ArgumentException>(() => query(blank)).ParamName, $"'{blank}'");
        }

        // ---------- StorageDeviceInfo.Describe: a volume name with no volume behind it ----------

        // A well-formed \\?\Volume{GUID}\ naming no volume threw a bare Win32Exception, where a missing drive letter throws
        // DriveNotFoundException; a malformed one threw the same bare Win32Exception.
        public void StorageDevice_MissingVolume_ThrowsDriveNotFound()
        {
            foreach (string p in new[] { @"\\?\Volume{00000000-0000-0000-0000-000000000000}\", @"\\.\Volume{00000000-0000-0000-0000-000000000000}\",
                @"\\?\Volume{12345678-9abc-def0-1234-56789abcdef0}", @"\\?\Volume{00000000-0000-0000-0000-000000000000}\a\b" })
                Check.Throws<DriveNotFoundException>(() => StorageDeviceInfo.Describe(p), p);
            foreach (string p in new[] { @"\\?\Volume{zz}\", @"\\?\Volume{", @"\\?\Volume{00000000-0000-0000-0000-000000000000}x\",
                @"\\?\Volume{0000000z-0000-0000-0000-000000000000}\", @"\\?\Volume{00000000+0000-0000-0000-000000000000}" })
                Check.Equal("path", Check.Throws<ArgumentException>(() => StorageDeviceInfo.Describe(p)).ParamName, p);

            // The system volume by its own name still works, with or without the trailing backslash.
            string root = Path.GetPathRoot(Environment.SystemDirectory)!;
            var guid = new StringBuilder(64);
            Check.True(GetVolumeNameForVolumeMountPointW(root, guid, guid.Capacity));
            string name = guid.ToString();
            Check.Equal(StorageDeviceInfo.Describe(root).Product, StorageDeviceInfo.Describe(name).Product);
            Check.Equal(StorageDeviceInfo.Describe(root).Product, StorageDeviceInfo.Describe(name.TrimEnd('\\')).Product);
        }

        // ---------- JobObject.Start: a working directory CreateProcess refuses ----------

        // An existing directory past MAX_PATH came back as a Win32Exception naming only the file.
        public void JobObject_LongWorkingDirectory_NamesTheParameter()
        {
            string top = Path.Combine(Path.GetTempPath(), "ToolBeltReview354_" + Guid.NewGuid().ToString("N"));
            string deep = top;
            while (deep.Length < 320) deep = Path.Combine(deep, new string('d', 40));
            Directory.CreateDirectory(deep);
            try
            {
                using var job = new JobObject();
                var ex = Check.Throws<ArgumentException>(() => job.Start("cmd.exe", "/c exit 0", deep));
                Check.Equal("workingDirectory", ex.ParamName);
                using var ok = job.Start("cmd.exe", "/c exit 0", top);
                Check.True(ok.WaitForExit(10000));
            }
            finally
            {
                Directory.Delete(top, recursive: true);
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, StringBuilder volumeName, int length);
    }
}
