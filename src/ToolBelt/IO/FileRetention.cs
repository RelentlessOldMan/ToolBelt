// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace ToolBelt.IO
{
    /// <summary>What <see cref="FileRetention.Prune"/> keeps. Unset limits don't apply; a file is deleted if it breaks any limit.</summary>
    public sealed class RetentionPolicy
    {
        /// <summary>Keep at most this many files (newest first).</summary>
        public int? MaxCount { get; set; }

        /// <summary>Delete files last written longer ago than this.</summary>
        public TimeSpan? MaxAge { get; set; }

        /// <summary>
        /// Keep the newest files whose combined size fits in this many bytes. The cut is by age: once a file doesn't fit,
        /// it and every older file go, even small ones that would still fit.
        /// </summary>
        public long? MaxTotalBytes { get; set; }

        /// <summary>Always keep at least this many newest files, whatever the other limits say (default 0).</summary>
        public int KeepAtLeast { get; set; }
    }

    /// <summary>The outcome of a prune.</summary>
    public sealed class PruneResult
    {
        internal PruneResult(IReadOnlyList<string> kept, IReadOnlyList<string> deleted, IReadOnlyList<(string Path, Exception Error)> failed, long bytesFreed)
        {
            Kept = kept;
            Deleted = deleted;
            Failed = failed;
            BytesFreed = bytesFreed;
        }

        public IReadOnlyList<string> Kept { get; }
        public IReadOnlyList<string> Deleted { get; }

        /// <summary>Files that should have been deleted but couldn't be (locked, permissions) — left in place.</summary>
        public IReadOnlyList<(string Path, Exception Error)> Failed { get; }

        public long BytesFreed { get; }
    }

    /// <summary>
    /// Housekeeping for directories that fill up — logs, captures, exports, backups: <see cref="Prune"/> deletes the oldest
    /// files matching a pattern by count, age and total size (with a <see cref="WhatIf"/> dry run), <see cref="ShiftNumbered"/>
    /// does classic <c>app.log → app.log.1 → app.log.2</c> rotation, and <see cref="TimestampedName"/> makes sortable
    /// names (<c>capture_20260305_142233.csv</c>). Age and order come from the last-write time; the clock is injectable.
    /// </summary>
    public static class FileRetention
    {
        /// <summary>Deletes files in <paramref name="directory"/> matching <paramref name="searchPattern"/> that break the policy.</summary>
        public static PruneResult Prune(string directory, string searchPattern, RetentionPolicy policy, DateTime? nowUtc = null)
            => Run(directory, searchPattern, policy, nowUtc, delete: true);

        /// <summary>What <see cref="Prune"/> would do, without deleting anything.</summary>
        public static PruneResult WhatIf(string directory, string searchPattern, RetentionPolicy policy, DateTime? nowUtc = null)
            => Run(directory, searchPattern, policy, nowUtc, delete: false);

        private static PruneResult Run(string directory, string searchPattern, RetentionPolicy policy, DateTime? nowUtc, bool delete)
        {
            if (directory is null) throw new ArgumentNullException(nameof(directory));
            if (searchPattern is null) throw new ArgumentNullException(nameof(searchPattern));
            if (policy is null) throw new ArgumentNullException(nameof(policy));
            if (policy.MaxCount < 0 || policy.MaxTotalBytes < 0 || policy.KeepAtLeast < 0 || policy.MaxAge < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(policy), "Retention limits must not be negative.");
            if (!Directory.Exists(directory)) return new PruneResult(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<(string, Exception)>(), 0);

            DateTime now = nowUtc ?? DateTime.UtcNow;
            // .NET Framework's "*.log" also matches "a.logx" (8.3-name quirk); re-check against the pattern exactly.
            var files = new DirectoryInfo(directory).GetFiles(searchPattern, SearchOption.TopDirectoryOnly)
                .Where(f => Matches(f.Name, searchPattern))
                .OrderByDescending(f => f.LastWriteTimeUtc).ThenByDescending(f => f.Name, StringComparer.Ordinal).ToList();

            var kept = new List<string>();
            var doomed = new List<FileInfo>();
            long total = 0;
            bool overBudget = false;   // once a file breaks the size budget, every older file does too
            for (int i = 0; i < files.Count; i++)
            {
                FileInfo f = files[i];
                bool protectedByMinimum = i < policy.KeepAtLeast;
                bool tooMany = policy.MaxCount is int max && i >= max;
                bool tooOld = policy.MaxAge is TimeSpan age && now - f.LastWriteTimeUtc > age;
                if (!protectedByMinimum && policy.MaxTotalBytes is long cap && total + f.Length > cap) overBudget = true;
                bool tooBig = overBudget;
                if (!protectedByMinimum && (tooMany || tooOld || tooBig)) doomed.Add(f);
                else { kept.Add(f.FullName); total += f.Length; }
            }

            var deleted = new List<string>();
            var failed = new List<(string, Exception)>();
            long freed = 0;
            foreach (FileInfo f in doomed)
            {
                if (!delete) { deleted.Add(f.FullName); freed += f.Length; continue; }
                try
                {
                    long len = f.Length;
                    // By the exact name: FileInfo.Delete of a listed "a." deleted "a", another file.
                    string exact = Exact(f.FullName);
                    FileAttributes attributes = File.GetAttributes(exact);
                    if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(exact, attributes & ~FileAttributes.ReadOnly);
                    File.Delete(exact);
                    deleted.Add(f.FullName);
                    freed += len;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    failed.Add((f.FullName, ex));
                }
            }
            return new PruneResult(kept, deleted, failed, freed);
        }

        // Win32 path normalisation drops a trailing dot or space from each name, so a listed file "a." was read, replaced
        // or deleted as "a" (another file) and a folder "d." could not be opened. The \\?\ form is used as written.
        private static string Exact(string path)
        {
            if (Path.DirectorySeparatorChar != '\\' || !NeedsExact(path)) return path;
            string plain = path.Replace('/', '\\');
            return plain[0] == '\\' ? @"\\?\UNC\" + plain.Substring(2) : @"\\?\" + plain;
        }

        // A full path ("C:\..." or "\\server\share\...") with a name ending in a dot or space, and no "." or ".." to resolve.
        private static bool NeedsExact(string path)
        {
            bool drive = path.Length >= 3 && path[1] == ':' && (path[2] == '\\' || path[2] == '/');
            bool unc = path.Length >= 3 && (path[0] == '\\' || path[0] == '/') && (path[1] == '\\' || path[1] == '/') && path[2] != '?' && path[2] != '.';
            if (!drive && !unc) return false;
            int start = drive ? 3 : 2;
            bool found = false;
            for (int i = start; i <= path.Length; i++)
            {
                if (i < path.Length && path[i] != '\\' && path[i] != '/') continue;
                int len = i - start;
                if (len > 0)
                {
                    char last = path[i - 1];
                    bool dots = (len == 1 && last == '.') || (len == 2 && last == '.' && path[i - 2] == '.');
                    if (dots) return false;   // left to Path.GetFullPath, which resolves it
                    if (last == '.' || last == ' ') found = true;
                }
                start = i + 1;
            }
            return found;
        }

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

        // The BCL's Win32 wildcard rules (FileSystemName.MatchesWin32Expression), case-insensitive, so the re-check keeps
        // exactly what the listing returned: "*.*" is every file, a trailing "*." means "no extension", '?' matches one
        // character or none before a '.' or at the end ("app?.log" lists app.log), and a '.' before '?' or '*' matches
        // the end of the name too ("*.?" lists README). Read with '?' as exactly one character, those files were listed
        // but neither kept nor deleted, so they never counted toward the limits.
        private const char DosStar = '<', DosQm = '>', DosDot = '"';
        private static readonly char[] BclWildcards = { '*', '?', DosStar, DosQm, DosDot };

        private static bool Matches(string name, string pattern)
        {
            // "." and "" list every file too (the BCL reads them as "*"): matched literally, nothing listed was kept or deleted.
            if (pattern == "*" || pattern == "*.*" || pattern == "." || pattern.Length == 0) return true;
            // The BCL matches '*' then plain text as an ordinal ignore-case EndsWith, which folds a surrogate pair as one
            // character (Deseret U+10428 matches U+10400); compared a UTF-16 unit at a time here, such a file was listed
            // but neither kept nor deleted. Its general match folds one unit at a time, as below.
            if (pattern.Length >= 2 && pattern[0] == '*' && pattern != "*." && pattern.IndexOfAny(BclWildcards, 1) < 0)
                return name.EndsWith(pattern.Substring(1), StringComparison.OrdinalIgnoreCase);
            var expr = new System.Text.StringBuilder(pattern.Length);
            for (int i = 0; i < pattern.Length; i++)
            {
                char c = pattern[i];
                if (c == '.' && i == pattern.Length - 1 && i >= 1 && pattern[i - 1] == '*') expr[expr.Length - 1] = DosStar;
                else if (c == '.' && i < pattern.Length - 1 && (pattern[i + 1] == '?' || pattern[i + 1] == '*')) expr.Append(DosDot);
                else expr.Append(c == '?' ? DosQm : c);
            }
            int lastDot = name.LastIndexOf('.');
            int m = expr.Length, n = name.Length;
            // can[k]: expr[p..] matches name[k..], with next holding row p + 1. Filled from the end, two rows at a time: a full
            // (m + 1) x (n + 1) table was allocated for every file, 1.5 GB over 300 files for a long pattern.
            var next = new bool[n + 1];
            var can = new bool[n + 1];
            next[n] = true;
            for (int p = m - 1; p >= 0; p--)
            {
                char e = expr[p];
                for (int k = n; k >= 0; k--)
                {
                    bool end = k == n;
                    can[k] = e switch
                    {
                        '*' => next[k] || (!end && can[k + 1]),
                        // Any run up to the final '.', which it may also take and then stop.
                        DosStar => next[k] || (!end && k != lastDot && can[k + 1]) || (!end && k == lastDot && next[k + 1]),
                        // One character; none at the end or before a '.'; a '.' only when it ends the name.
                        DosQm => end ? next[k] : name[k] == '.' ? next[k] || (k == n - 1 && next[k + 1]) : next[k + 1],
                        DosDot => end ? next[k] : name[k] == '.' && next[k + 1],
                        _ => !end && char.ToUpperInvariant(e) == char.ToUpperInvariant(name[k]) && next[k + 1],
                    };
                }
                bool[] t = next; next = can; can = t;
            }
            return next[0];
        }

        /// <summary>
        /// Numbered rotation: <c>path.(n-1) → path.n</c> … <c>path → path.1</c>, deleting what falls off the end so at most
        /// <paramref name="keep"/> rotated copies remain. Afterwards <paramref name="path"/> does not exist. Returns false (and
        /// does nothing) if <paramref name="path"/> doesn't exist.
        /// </summary>
        public static bool ShiftNumbered(string path, int keep)
        {
            if (path is null) throw new ArgumentNullException(nameof(path));
            if (keep < 1) throw new ArgumentOutOfRangeException(nameof(keep), keep, "Keep at least one rotated copy.");
            if (!File.Exists(path)) return false;
            // The full path names the file that was found: "app.log." (or "app.log ") exists as app.log, but the copies
            // were built from the raw text as "app.log..1", so the rotation failed with FileNotFoundException.
            string file = Path.GetFullPath(path);
            string Numbered(int n) => file + "." + n.ToString(CultureInfo.InvariantCulture);
            // One listing, read before anything moves. Every copy at or above keep goes (cleanup that stopped at the first
            // missing number left path.7 behind a gap at 6), and every name a copy moves onto is checked first: a
            // directory there failed the rotation half done, with some copies already renamed.
            List<int> present = NumberedCopies(file);
            foreach (int n in present)
                if (n < keep && Directory.Exists(Numbered(n + 1)))
                    throw new IOException($"Cannot rotate: '{Numbered(n + 1)}' is a directory.");
            if (Directory.Exists(Numbered(1))) throw new IOException($"Cannot rotate: '{Numbered(1)}' is a directory.");
            // A read-only copy is deleted as Prune deletes one: File.Delete threw UnauthorizedAccessException and nothing rotated.
            foreach (int n in present)
            {
                if (n < keep) continue;
                FileAttributes attributes = File.GetAttributes(Numbered(n));
                if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(Numbered(n), attributes & ~FileAttributes.ReadOnly);
                File.Delete(Numbered(n));
            }
            // From the highest copy present, not from keep: probing every number made keep = int.MaxValue take hours.
            for (int i = present.Count - 1; i >= 0; i--)
                if (present[i] < keep) File.Move(Numbered(present[i]), Numbered(present[i] + 1));
            File.Move(file, Numbered(1));
            return true;
        }

        // Every n for which path.n is a file, written as Numbered writes it (no sign or leading zero), ascending.
        private static List<int> NumberedCopies(string path)
        {
            string full = Path.GetFullPath(path);
            string prefix = Path.GetFileName(full) + ".";
            StringComparison cmp = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var numbers = new List<int>();
            foreach (string file in Directory.GetFiles(Path.GetDirectoryName(full)!))
            {
                string name = Path.GetFileName(file);
                if (name.Length <= prefix.Length || !name.StartsWith(prefix, cmp)) continue;
                string digits = name.Substring(prefix.Length);
                if (digits[0] == '0' || !digits.All(c => c >= '0' && c <= '9')) continue;   // as Numbered writes it
                if (int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n >= 1) numbers.Add(n);
            }
            numbers.Sort();
            return numbers;
        }

        /// <summary>
        /// <c>prefix_yyyyMMdd_HHmmss[_fff].ext</c> — names that sort chronologically. If the name is taken in
        /// <paramref name="directory"/> (when given), a <c>_2</c>, <c>_3</c> … suffix is added.
        /// </summary>
        public static string TimestampedName(string prefix, string extension, DateTime time, bool milliseconds = false, string? directory = null)
        {
            if (prefix is null) throw new ArgumentNullException(nameof(prefix));
            if (extension is null) throw new ArgumentNullException(nameof(extension));
            string ext = extension.Length == 0 || extension[0] == '.' ? extension : "." + extension;
            string stem = (prefix.Length == 0 ? "" : prefix + "_") + time.ToString(milliseconds ? "yyyyMMdd_HHmmss_fff" : "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string name = stem + ext;
            if (directory != null)
                for (int n = 2; File.Exists(Path.Combine(directory, name)) || Directory.Exists(Path.Combine(directory, name)); n++)
                    name = stem + "_" + n.ToString(CultureInfo.InvariantCulture) + ext;
            return name;
        }
    }
}
