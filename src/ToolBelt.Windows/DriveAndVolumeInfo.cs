// ToolBelt.Windows drop-in — Windows-only (net8.0-windows), self-contained (BCL + Win32 P/Invoke).
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace ToolBelt.Windows
{
    /// <summary>Total / free / user-available byte counts for a volume or directory.</summary>
    public readonly struct DiskSpace
    {
        internal DiskSpace(long total, long free, long available)
        {
            TotalBytes = total;
            FreeBytes = free;
            AvailableBytes = available;
        }

        /// <summary>Total capacity in bytes.</summary>
        public long TotalBytes { get; }

        /// <summary>Total free bytes on the volume.</summary>
        public long FreeBytes { get; }

        /// <summary>Free bytes available to the calling user (respects quotas; ≤ <see cref="FreeBytes"/>).</summary>
        public long AvailableBytes { get; }

        /// <summary>Fraction of capacity used, 0–1.</summary>
        public double UsedFraction => TotalBytes <= 0 ? 0 : 1.0 - (double)FreeBytes / TotalBytes;

        // Invariant: "N0" grouped with '.' in German.
        public override string ToString() => string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:N0} free of {1:N0} bytes", FreeBytes, TotalBytes);
    }

    /// <summary>A ready fixed drive and its volume metadata.</summary>
    public readonly struct FixedDrive
    {
        internal FixedDrive(string name, string volumeLabel, string fileSystem, DiskSpace space)
        {
            Name = name;
            VolumeLabel = volumeLabel;
            FileSystem = fileSystem;
            Space = space;
        }

        /// <summary>The drive root, e.g. <c>C:\</c>.</summary>
        public string Name { get; }
        public string VolumeLabel { get; }
        public string FileSystem { get; }
        public DiskSpace Space { get; }

        public override string ToString() =>
            $"{Name} [{(string.IsNullOrEmpty(VolumeLabel) ? "no label" : VolumeLabel)}, {FileSystem}] {Space}";
    }

    /// <summary>Enumerates fixed drives and reports free space for an arbitrary path.</summary>
    public static class DriveAndVolumeInfo
    {
        /// <summary>
        /// Returns free-space figures for the volume that contains <paramref name="path"/> (which may be any
        /// directory or file, not just a drive root, and longer than 260 characters). Throws <see cref="ArgumentException"/>
        /// for an empty or blank path or one containing a NUL, and <see cref="Win32Exception"/> if the path is otherwise invalid.
        /// </summary>
        public static DiskSpace GetSpace(string path)
        {
            if (path is null) throw new ArgumentNullException(nameof(path));
            // As StorageDeviceInfo does. The API ended the path at a NUL, so C:\ + NUL + "no such dir" reported C:'s figures.
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Path is required.", nameof(path));
            if (path.IndexOf('\0') >= 0) throw new ArgumentException("Path must not contain a NUL character.", nameof(path));
            string query = path;
            // Windows takes //./, //?/ and their mixes as the \\.\ device prefix (only \\?\ itself is the literal form), but
            // the fix-ups below look for backslashes: //./C: and //?/C: threw where \\.\C: worked.
            if (query.Length >= 4 && IsSeparator(query[0]) && IsSeparator(query[1]) && (query[2] == '.' || query[2] == '?')
                && IsSeparator(query[3]) && !query.StartsWith(@"\\?\", StringComparison.Ordinal))
                query = @"\\.\" + query.Substring(4);
            if (IsFile(query)) query = Path.GetDirectoryName(Path.GetFullPath(query)) ?? query;   // the API wants a directory
            // \\?\C: names the volume device, which the API refuses; Describe takes it as the drive, and so does this.
            if (query.Length == 6 && (query.StartsWith(@"\\?\", StringComparison.Ordinal) || query.StartsWith(@"\\.\", StringComparison.Ordinal))
                && query[5] == ':' && char.IsLetter(query[4]))
                query += @"\";
            // \\?\Volume{guid} names the volume device too, and is refused the same way without its trailing backslash.
            else if ((query.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase) || query.StartsWith(@"\\.\Volume{", StringComparison.OrdinalIgnoreCase))
                && query.EndsWith("}", StringComparison.Ordinal) && query.IndexOf('\\', 4) < 0)
                query += @"\";
            // A long path needs the extended-length form, which takes a full path with a trailing backslash. The full path
            // decides: a short relative path under a deep current directory failed although its full form worked.
            string? full = null;
            if (!query.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                try { full = Path.GetFullPath(query); }
                catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) { }   // the API reports it
            }
            if (full != null && full.Length >= 248)
            {
                // A \\.\ device path is local, not UNC: \\?\UNC\.\C:\... failed where \\?\C:\... works.
                if (full.StartsWith(@"\\.\", StringComparison.Ordinal)) query = @"\\?\" + full.Substring(4);
                else query = full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full.Substring(2) : @"\\?\" + full;
                if (!query.EndsWith(@"\", StringComparison.Ordinal)) query += @"\";
            }
            if (!GetDiskFreeSpaceEx(query, out ulong available, out ulong total, out ulong free))
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"GetDiskFreeSpaceEx failed for '{path}'.");
            return new DiskSpace((long)total, (long)free, (long)available);
        }

        private static bool IsSeparator(char c) => c == '\\' || c == '/';

        // .NET does not lengthen a \\.\ path, so File.Exists said no to a file past 260 characters written that way, and its
        // name went to the API with a backslash added, which it refuses. Such a file is asked for in the \\?\ form too.
        private static bool IsFile(string query)
        {
            if (File.Exists(query)) return true;
            if (!query.StartsWith(@"\\.\", StringComparison.Ordinal)) return false;
            try { return File.Exists(@"\\?\" + Path.GetFullPath(query).Substring(4)); }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) { return false; }
        }

        /// <summary>Lists the ready fixed drives with their labels, file systems, and free space.</summary>
        public static IReadOnlyList<FixedDrive> FixedDrives()
        {
            var result = new List<FixedDrive>();
            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady)
                    continue;
                try
                {
                    var space = new DiskSpace(drive.TotalSize, drive.TotalFreeSpace, drive.AvailableFreeSpace);
                    result.Add(new FixedDrive(drive.Name, drive.VolumeLabel ?? "", drive.DriveFormat ?? "", space));
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // A drive that went away or denies access between the listing and the query: skip it, keep the rest.
                }
            }
            return result;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetDiskFreeSpaceEx(
            string lpDirectoryName,
            out ulong lpFreeBytesAvailableToCaller,
            out ulong lpTotalNumberOfBytes,
            out ulong lpTotalNumberOfFreeBytes);
    }
}
