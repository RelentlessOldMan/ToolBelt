// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.IO;
using System.Text;

namespace ToolBelt.IO
{
    /// <summary>
    /// Writes a file atomically: the data is written to a sibling temporary file, flushed, then swapped
    /// into place, so a crash mid-write cannot leave a truncated file. Optionally keeps the previous
    /// contents as a <c>.bak</c> backup. Prevents the classic corrupted-configuration-on-crash failure.
    /// <see cref="WriteAllText"/> writes the encoding's preamble (byte order mark) like <see cref="File.WriteAllText(string, string, Encoding)"/>;
    /// the default UTF-8 encoding has none. A path that is a symbolic link to a file is written through to its final target (created
    /// if it is missing, with any backup beside it), keeping the link.
    /// </summary>
    public static class AtomicFile
    {
        /// <exception cref="PathTooLongException">As for <see cref="WriteAllBytes"/>.</exception>
        public static void WriteAllText(string path, string contents, Encoding? encoding = null, bool backup = false)
        {
            if (contents is null) throw new ArgumentNullException(nameof(contents));
            encoding ??= new UTF8Encoding(false);
            byte[] preamble = encoding.GetPreamble();
            byte[] body = encoding.GetBytes(contents);
            if (preamble.Length == 0)
            {
                WriteAllBytes(path, body, backup);
                return;
            }
            var bytes = new byte[preamble.Length + body.Length];
            Buffer.BlockCopy(preamble, 0, bytes, 0, preamble.Length);
            Buffer.BlockCopy(body, 0, bytes, preamble.Length, body.Length);
            WriteAllBytes(path, bytes, backup);
        }

        /// <exception cref="PathTooLongException"><paramref name="backup"/> is set and the name with <c>.bak</c> added passes
        /// the 255-character name limit. Nothing is written.</exception>
        /// <exception cref="IOException"><paramref name="backup"/> is set and, on Windows, the existing <c>.bak</c> file is
        /// read-only. Nothing is written.</exception>
        public static void WriteAllBytes(string path, byte[] bytes, bool backup = false)
        {
            if (path is null) throw new ArgumentNullException(nameof(path));
            if (bytes is null) throw new ArgumentNullException(nameof(bytes));

            string fullPath = FinalTarget(Path.GetFullPath(path));
            // The replace failed with "Unable to remove the file to be replaced", which names neither the backup nor the length.
            if (backup)
            {
                string name = Path.GetFileName(fullPath) + ".bak";
                int length = Path.DirectorySeparatorChar == '\\' ? name.Length : Encoding.UTF8.GetByteCount(name);
                if (length > 255)
                    throw new PathTooLongException($"The backup name '{name}' is longer than the 255-character limit for a file name.");
                // A read-only backup failed the replace with the same message, naming the (writable) target. Windows only:
                // elsewhere the flag is the owner's write bit, which does not stop a rename over the file.
                string backupPath = fullPath + ".bak";
                if (Path.DirectorySeparatorChar == '\\' && File.Exists(backupPath) && (File.GetAttributes(backupPath) & FileAttributes.ReadOnly) != 0)
                    throw new IOException($"The backup file '{backupPath}' is read-only, so it cannot be replaced. Nothing is written.");
            }
            string directory = Path.GetDirectoryName(fullPath) ?? ".";
            // A short temp name: appending to a long file name would push it past the 255-character limit.
            string temp = Path.Combine(directory, ".atomic-" + Guid.NewGuid().ToString("N") + ".tmp");
            bool replacing = false;

            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(flushToDisk: true);
                }

                if (File.Exists(fullPath))
                {
                    string? backupPath = backup ? fullPath + ".bak" : null;
                    replacing = true;
                    File.Replace(temp, fullPath, backupPath);
                }
                else
                {
                    File.Move(temp, fullPath);
                }
            }
            catch
            {
                // File.Replace can fail after removing the original (ERROR_UNABLE_TO_MOVE_REPLACEMENT without a backup): the
                // complete new data then exists only in the temp file, so it is moved into place, or kept, never deleted.
                if (replacing && !File.Exists(fullPath))
                {
                    try { File.Move(temp, fullPath); } catch { /* keep the temp file: it is the only copy */ }
                }
                else
                {
                    try { File.Delete(temp); } catch { /* best-effort cleanup */ }
                }
                throw;
            }
        }

        // A link chain followed step by step, reading each link's own target, up to ResolveLinkTarget's 63 steps. A link to
        // a missing file could not be opened through on .NET Framework, so the rename hit the link and failed with "does not
        // support the current operation on symbolic links"; and .NET 8's ResolveLinkTarget joined a missing target rooted on
        // the drive ("\dir\file") onto the link's folder, so the write went to a path under that folder.
        private static string LinkChain(string full)
        {
            string path = full;
            for (int step = 0; step <= 63; step++)
            {
                FileAttributes attributes;
                try { attributes = File.GetAttributes(path); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return path; }   // missing: the final target
                if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != FileAttributes.ReparsePoint) return path;
                string? target = ReadLink(path);
                if (target is null) return path;   // not a symbolic link, or unreadable: written as before
                string directory = Path.GetDirectoryName(path)!;
                if (target.Length > 0 && (target[0] == '\\' || target[0] == '/') && !(target.Length > 1 && (target[1] == '\\' || target[1] == '/')))
                    target = Path.GetPathRoot(directory)!.TrimEnd('\\', '/') + target;   // rooted on the link's own drive
                path = Path.GetFullPath(Path.Combine(directory, target));
            }
            throw new IOException($"The link '{full}' cannot be resolved: it loops, or passes 63 steps.");
        }

        // File.Replace onto a file symbolic link failed ("does not support the current operation on symbolic links"), so
        // nothing could be written to a linked file; the write goes to the link's final target, as File.WriteAllText's does.
#if NET6_0_OR_GREATER
        private static string FinalTarget(string full)
        {
            var info = new FileInfo(full);
            if (info.LinkTarget is null) return full;
            // ResolveLinkTarget is trusted only for a target that exists (see LinkChain).
            if (info.ResolveLinkTarget(returnFinalTarget: true) is { Exists: true } final) return final.FullName;
            return LinkChain(full);
        }

        private static string? ReadLink(string path) => new FileInfo(path).LinkTarget;
#else
        // Without ResolveLinkTarget the target is read from a handle opened through the link (Windows only; elsewhere the
        // rename replaces the link as before).
        private static string FinalTarget(string full)
        {
            if (Path.DirectorySeparatorChar != '\\') return full;
            FileAttributes attributes;
            try { attributes = File.GetAttributes(full); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return full; }
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != FileAttributes.ReparsePoint) return full;
            try
            {
                using (var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var name = new StringBuilder(1024);
                    int length = GetFinalPathNameByHandle(stream.SafeFileHandle, name, name.Capacity, 0);
                    if (length <= 0 || length >= name.Capacity) return full;
                    return name.ToString();   // in the \\?\ form, which the file APIs take as is
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return LinkChain(full); }
        }

        // A symbolic link's target as stored (relative to the link's folder when the link is relative), or null.
        private static string? ReadLink(string path)
        {
            const uint OpenReparsePoint = 0x00200000, BackupSemantics = 0x02000000, GetReparsePoint = 0x000900A8, SymbolicLinkTag = 0xA000000C;
            using (Microsoft.Win32.SafeHandles.SafeFileHandle handle = CreateFile(path, 0, 7, IntPtr.Zero, 3, OpenReparsePoint | BackupSemantics, IntPtr.Zero))
            {
                if (handle.IsInvalid) return null;
                var buffer = new byte[16 * 1024];
                if (!DeviceIoControl(handle, GetReparsePoint, IntPtr.Zero, 0, buffer, buffer.Length, out int returned, IntPtr.Zero) || returned < 20) return null;
                if (BitConverter.ToUInt32(buffer, 0) != SymbolicLinkTag) return null;
                int offset = BitConverter.ToUInt16(buffer, 8), length = BitConverter.ToUInt16(buffer, 10);
                if (20 + offset + length > returned) return null;
                string name = Encoding.Unicode.GetString(buffer, 20 + offset, length);
                if ((BitConverter.ToUInt32(buffer, 16) & 1) != 0) return name;   // relative
                if (name.StartsWith(@"\??\UNC\", StringComparison.Ordinal)) return @"\\" + name.Substring(8);
                return name.StartsWith(@"\??\", StringComparison.Ordinal) ? name.Substring(4) : name;
            }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle device, uint code, IntPtr input, int inputSize, byte[] output, int outputSize, out int returned, IntPtr overlapped);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        private static extern int GetFinalPathNameByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file, StringBuilder path, int capacity, int flags);
#endif
    }
}
