// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.IO;

namespace ToolBelt.IO
{
    /// <summary>
    /// A uniquely named temporary file that is deleted when the scope is disposed. Use with
    /// <c>using</c> so the file is cleaned up even on exceptions. Deletion is best-effort — a file that
    /// cannot be removed (e.g. still open elsewhere) does not throw from <see cref="Dispose"/>. The extension may not
    /// hold a path separator, ':' or another character a file name cannot have, and is at most 214 characters counting its leading dot (213 without one).
    /// </summary>
    public sealed class TempFile : IDisposable
    {
        private bool _disposed;

        public TempFile(string? extension = null)
        {
            string path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "toolbelt-" + Guid.NewGuid().ToString("N") + NormalizeExtension(extension));
            // Create the (empty) file so it exists immediately, matching GetTempFileName semantics.
            try { using (File.Create(path)) { } }
            // On .NET Framework a path of 260 characters or more fails (DirectoryNotFoundException, though the folder is
            // there) even when the name is within its 255.
            catch (Exception ex) when ((ex is PathTooLongException || ex is DirectoryNotFoundException) && !string.IsNullOrEmpty(extension)
                                       && path.Length >= 260 && Directory.Exists(System.IO.Path.GetDirectoryName(path)))
            {
                throw new ArgumentException($"The extension makes the temporary file's path {path.Length} characters, longer than this runtime allows.", nameof(extension), ex);
            }
            Path = path;
        }

        /// <summary>The full path to the temporary file.</summary>
        public string Path { get; }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            TryDelete(Path);
        }

        private static string NormalizeExtension(string? extension)
        {
            if (string.IsNullOrEmpty(extension))
                return string.Empty;
            // "/../../victim.txt" opened (and truncated, then deleted) a file outside the temp folder, and ":s" made an
            // alternate data stream whose base file was left behind.
            if (extension!.IndexOf(':') >= 0 || extension.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0
                || extension.IndexOf('/') >= 0 || extension.IndexOf('\\') >= 0)
                throw new ArgumentException($"'{extension}' is not a file extension.", nameof(extension));
            // Windows drops a trailing dot or space from a name, so Path named a file that did not exist ("x." for "x").
            // .NET Framework's path handling also drops a trailing U+0085 or U+00A0: ".log\u00A0" made "...log".
            char last = extension[extension.Length - 1];
            if (System.IO.Path.DirectorySeparatorChar == '\\' && (last == '.' || last == ' ' || last == '\u0085' || last == '\u00A0'))
                throw new ArgumentException($"'{extension}' ends in a dot, a space, U+0085 or U+00A0, which Windows or .NET Framework drops from a file name.", nameof(extension));
            string normalized = extension.StartsWith(".", StringComparison.Ordinal) ? extension : "." + extension;
            // A name longer than a file system allows threw IOException ("syntax is incorrect") from the create.
            if (Prefix + normalized.Length > 255)
                // The message counted the dot added to an extension given without one, so a 214-character extension was
                // "215 characters"; it now gives the caller's length and says where the dot goes.
                throw new ArgumentException($"The extension is {extension.Length} characters; a temporary file name allows at most {255 - Prefix} counting its leading dot ({254 - Prefix} without one).", nameof(extension));
            return normalized;
        }

        private const int Prefix = 41;   // "toolbelt-" and 32 hex digits

        internal static void TryDelete(string path)
        {
            try
            {
                if (!File.Exists(path))
                    return;
                try { File.Delete(path); }
                catch (UnauthorizedAccessException)
                {
                    // Read-only: clear the attribute and try once more.
                    File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
                    File.Delete(path);
                }
            }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }

        // Deletes a tree through the exact form of each name, clearing ReadOnly (which Directory.Delete refuses) on the
        // way; a linked folder loses only the link. Iterative, bottom-up: the BCL's recursive delete, and this one when
        // it recursed, overflowed the stack on a deep tree (depth 8,000), which ends the process. Best-effort: an entry
        // that cannot be removed (a file still open) is left and the rest are still deleted; the first failure used to end
        // the walk, leaving every file and folder after it on disk.
        internal static void DeleteTree(string root)
        {
            var pending = new Stack<(string Dir, bool Emptied)>();
            pending.Push((root, false));
            while (pending.Count > 0)
            {
                (string dir, bool emptied) = pending.Pop();
                // ReadOnly is cleared here too: only listed subfolders had it cleared, so a read-only root was left behind.
                if (emptied) { Try(() => { ClearReadOnly(dir); Directory.Delete(Exact(dir)); }); continue; }
                // Checked as each folder is reached, the root too: a root swapped for a junction (or a subfolder swapped
                // after it was listed) had its target emptied. A link loses only the link.
                bool link = false;
                Try(() => link = (File.GetAttributes(Exact(dir)) & FileAttributes.ReparsePoint) != 0);
                if (link) { Try(() => Directory.Delete(Exact(dir))); continue; }
                pending.Push((dir, true));
                string[] files = Array.Empty<string>(), subs = Array.Empty<string>();
                Try(() => files = List(dir, directories: false));
                foreach (string f in files)
                    Try(() =>
                    {
                        FileAttributes a = File.GetAttributes(Exact(f));
                        if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(Exact(f), a & ~FileAttributes.ReadOnly);
                        File.Delete(Exact(f));
                    });
                Try(() => subs = List(dir, directories: true));
                foreach (string sub in subs)
                    Try(() =>
                    {
                        FileAttributes a = File.GetAttributes(Exact(sub));
                        if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(Exact(sub), a & ~FileAttributes.ReadOnly);
                        if ((a & FileAttributes.ReparsePoint) != 0) Directory.Delete(Exact(sub));
                        else pending.Push((sub, false));
                    });
            }
        }

        private static void ClearReadOnly(string path)
        {
            FileAttributes a = File.GetAttributes(Exact(path));
            if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(Exact(path), a & ~FileAttributes.ReadOnly);
        }

        private static void Try(Action action)
        {
            try { action(); }
            catch (IOException) { /* best-effort: left on disk */ }
            catch (UnauthorizedAccessException) { /* best-effort: left on disk */ }
        }

        // Win32 path normalisation drops a trailing dot or space from each name, so a listed file "a." was read, replaced
        // or deleted as "a" (another file) and a folder "d." could not be opened. The \\?\ form is used as written.
        private static string Exact(string path)
        {
            if (System.IO.Path.DirectorySeparatorChar != '\\' || !NeedsExact(path)) return path;
            string plain = path.Replace('/', '\\');
            return plain[0] == '\\' ? @"\\?\UNC\" + plain.Substring(2) : @"\\?\" + plain;
        }

        // A full path ("C:\..." or "\\server\share\...") with a name ending in a dot or space, or on netstandard2.0 one too
        // long for .NET Framework to reach without the exact form, and no "." or ".." to resolve.
        private static bool NeedsExact(string path)
        {
            bool drive = path.Length >= 3 && path[1] == ':' && (path[2] == '\\' || path[2] == '/');
            bool unc = path.Length >= 3 && (path[0] == '\\' || path[0] == '/') && (path[1] == '\\' || path[1] == '/') && path[2] != '?' && path[2] != '.';
            if (!drive && !unc) return false;
            int start = drive ? 3 : 2;
            bool found = false, empty = false;
            for (int i = start; i <= path.Length; i++)
            {
                if (i < path.Length && path[i] != '\\' && path[i] != '/') continue;
                int len = i - start;
                if (len > 0)
                {
                    char last = path[i - 1];
                    bool dots = (len == 1 && last == '.') || (len == 2 && last == '.' && path[i - 2] == '.');
                    if (dots) return false;   // left to Path.GetFullPath, which resolves it
                    // .NET Framework also drops a trailing U+0085 or U+00A0: Prune deleted "app.log" for "app.log\u00A0".
                    if (last == '.' || last == ' ' || last == '\u0085' || last == '\u00A0') found = true;
                }
                else if (i < path.Length) empty = true;   // a doubled separator, which the exact form keeps as an empty name
                start = i + 1;
            }
            if (path.Length >= LongPath && !empty) return true;
            return found;
        }

        // .NET Framework reached nothing from 260 characters (248 for a folder) without the exact form, so a deep tree was
        // left behind by TempDirectory, listed short and refused by Delete as "not empty". .NET 8 reaches them as they are.
#if NET6_0_OR_GREATER
        private const int LongPath = int.MaxValue;
#else
        private const int LongPath = 248;
#endif

        // A folder's files or subfolders, listed through the exact form when its name needs it and returned in the plain one.
        private static string[] List(string dir, bool directories, string pattern = "*")
        {
            string exact = Exact(dir);
            string[] found = directories ? Directory.GetDirectories(exact) : Directory.GetFiles(exact, pattern);
            if (!ReferenceEquals(exact, dir))
                for (int i = 0; i < found.Length; i++)
                    found[i] = dir + found[i].Substring(exact.Length);
            return found;
        }
    }

    /// <summary>
    /// A uniquely named temporary directory that is recursively deleted when disposed. Deletion is
    /// best-effort and never throws from <see cref="Dispose"/>.
    /// </summary>
    public sealed class TempDirectory : IDisposable
    {
        private bool _disposed;

        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "toolbelt-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        /// <summary>The full path to the temporary directory.</summary>
        public string Path { get; }

        /// <summary>Combines a relative path onto this directory.</summary>
        public string Combine(string relative)
        {
            if (relative is null) throw new ArgumentNullException(nameof(relative));
            return System.IO.Path.Combine(Path, relative);
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            try
            {
                if (!Directory.Exists(Path))
                    return;
                // Name by name, not Directory.Delete(recursive): that overflows the stack on a deep tree, refuses a
                // read-only file (common after a git clone into it), and on .NET Framework cannot reach a name ending in
                // a dot or space.
                TempFile.DeleteTree(Path);
            }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
    }
}
