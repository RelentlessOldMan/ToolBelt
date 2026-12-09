// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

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
            // A directory part ("sub\*.log") listed the subfolder, whose names never matched the whole pattern: nothing was
            // kept or deleted, silently.
            if (searchPattern.IndexOf('/') >= 0 || searchPattern.IndexOf('\\') >= 0 || searchPattern.IndexOf('\0') >= 0 || Path.IsPathRooted(searchPattern))
                throw new ArgumentException($"Search pattern '{searchPattern.Replace('\0', '?')}' must be a file name, without a directory part.", nameof(searchPattern));
            if (policy is null) throw new ArgumentNullException(nameof(policy));
            if (policy.MaxCount < 0 || policy.MaxTotalBytes < 0 || policy.KeepAtLeast < 0 || policy.MaxAge < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(policy), "Retention limits must not be negative.");
            if (!Directory.Exists(directory)) return new PruneResult(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<(string, Exception)>(), 0);

            DateTime now = nowUtc ?? DateTime.UtcNow;
            // .NET Framework's "*.log" also matches "a.logx" (8.3-name quirk), and its listing refused "*.." and missed
            // "*.?"'s README, so on Windows every file is listed and the pattern applied here, by .NET Core's rules.
            var files = new DirectoryInfo(directory).GetFiles(Path.DirectorySeparatorChar == '\\' ? "*" : searchPattern, SearchOption.TopDirectoryOnly)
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
                    // .NET Framework also drops a trailing U+0085 or U+00A0: Prune deleted "app.log" for "app.log\u00A0".
                    if (last == '.' || last == ' ' || last == '\u0085' || last == '\u00A0') found = true;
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
#if NET6_0_OR_GREATER
                return name.EndsWith(pattern.Substring(1), StringComparison.OrdinalIgnoreCase);
#else
                return Fold(name, pairs: true).EndsWith(Fold(pattern.Substring(1), pairs: true), StringComparison.Ordinal);
#endif
            var expr = new System.Text.StringBuilder(pattern.Length);
            for (int i = 0; i < pattern.Length; i++)
            {
                char c = pattern[i];
                if (c == '.' && i == pattern.Length - 1 && i >= 1 && pattern[i - 1] == '*') expr[expr.Length - 1] = DosStar;
                else if (c == '.' && i < pattern.Length - 1 && (pattern[i + 1] == '?' || pattern[i + 1] == '*')) expr.Append(DosDot);
                else expr.Append(c == '?' ? DosQm : c);
            }
            int lastDot = name.LastIndexOf('.');
            // Folded once up front: one UTF-16 unit at a time, by .NET Core's case tables on every runtime.
#if NET6_0_OR_GREATER
            var upper = new System.Text.StringBuilder(name.Length);
            foreach (char c in name) upper.Append(char.ToUpperInvariant(c));
            name = upper.ToString();
            for (int i = 0; i < expr.Length; i++) expr[i] = char.ToUpperInvariant(expr[i]);
            string ex = expr.ToString();
#else
            name = Fold(name, pairs: false);
            string ex = Fold(expr.ToString(), pairs: false);
#endif
            int m = ex.Length, n = name.Length;
            // can[k]: expr[p..] matches name[k..], with next holding row p + 1. Filled from the end, two rows at a time: a full
            // (m + 1) x (n + 1) table was allocated for every file, 1.5 GB over 300 files for a long pattern.
            var next = new bool[n + 1];
            var can = new bool[n + 1];
            next[n] = true;
            for (int p = m - 1; p >= 0; p--)
            {
                char e = ex[p];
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
                        _ => !end && e == name[k] && next[k + 1],
                    };
                }
                bool[] t = next; next = can; can = t;
            }
            return next[0];
        }

#if !NET6_0_OR_GREATER
        // .NET Core's case folding (ToUpperInvariant on its Unicode tables) where this runtime's older tables differ: ranges
        // of first, last, offset to add, and step (2 where upper and lower case alternate). Generated by comparing the two
        // runtimes over every BMP character; this runtime agrees on the rest.
        private static readonly int[] NewerUpper =
        {
            0x00B5, 0x00B5, 743, 1, 0x017F, 0x017F, -300, 1, 0x01C5, 0x01C5, -1, 1, 0x01C8, 0x01C8, -1, 1,
            0x01CB, 0x01CB, -1, 1, 0x01F2, 0x01F2, -1, 1, 0x023F, 0x0240, 10815, 1, 0x0252, 0x0252, 10782, 1,
            0x025C, 0x025C, 42319, 1, 0x0261, 0x0261, 42315, 1, 0x0265, 0x0265, 42280, 1, 0x0266, 0x0266, 42308, 1,
            0x026A, 0x026A, 42308, 1, 0x026C, 0x026C, 42305, 1, 0x0282, 0x0282, 42307, 1, 0x0287, 0x0287, 42282, 1,
            0x029D, 0x029D, 42261, 1, 0x029E, 0x029E, 42258, 1, 0x0345, 0x0345, 84, 1, 0x03C2, 0x03C2, -31, 1,
            0x03D0, 0x03D0, -62, 1, 0x03D1, 0x03D1, -57, 1, 0x03D5, 0x03D5, -47, 1, 0x03D6, 0x03D6, -54, 1,
            0x03F0, 0x03F0, -86, 1, 0x03F1, 0x03F1, -80, 1, 0x03F3, 0x03F3, -116, 1, 0x03F5, 0x03F5, -96, 1,
            0x0525, 0x052F, -1, 2, 0x10D0, 0x10FA, 3008, 1, 0x10FD, 0x10FF, 3008, 1, 0x13F8, 0x13FD, -8, 1,
            0x1C80, 0x1C80, -6254, 1, 0x1C81, 0x1C81, -6253, 1, 0x1C82, 0x1C82, -6244, 1, 0x1C83, 0x1C84, -6242, 1,
            0x1C85, 0x1C85, -6243, 1, 0x1C86, 0x1C86, -6236, 1, 0x1C87, 0x1C87, -6181, 1, 0x1C88, 0x1C88, 35266, 1,
            0x1D8E, 0x1D8E, 35384, 1, 0x1E9B, 0x1E9B, -59, 1, 0x1FBE, 0x1FBE, -7205, 1, 0x2CEC, 0x2CEE, -1, 2,
            0x2CF3, 0x2CF3, -1, 1, 0x2D27, 0x2D27, -7264, 1, 0x2D2D, 0x2D2D, -7264, 1, 0xA661, 0xA661, -1, 1,
            0xA699, 0xA69B, -1, 2, 0xA791, 0xA793, -1, 2, 0xA794, 0xA794, 48, 1, 0xA797, 0xA7A9, -1, 2,
            0xA7B5, 0xA7BF, -1, 2, 0xA7C3, 0xA7C3, -1, 1, 0xA7C8, 0xA7CA, -1, 2, 0xA7F6, 0xA7F6, -1, 1,
            0xAB53, 0xAB53, -928, 1, 0xAB70, 0xABBF, -38864, 1
        };

        // Upper case by .NET Core's tables, one UTF-16 unit at a time; with pairs, a surrogate pair is folded as one
        // character, as its OrdinalIgnoreCase does (Deseret, Osage, Old Hungarian, Warang Citi, Medefaidrin and Adlam), and
        // U+017F (long s) is left alone, which its OrdinalIgnoreCase also does.
        private static string Fold(string s, bool pairs)
        {
            var sb = new System.Text.StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (pairs && char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                {
                    int cp = char.ConvertToUtf32(c, s[i + 1]);
                    if ((cp >= 0x10428 && cp <= 0x1044F) || (cp >= 0x104D8 && cp <= 0x104FB)) cp -= 40;
                    else if (cp >= 0x10CC0 && cp <= 0x10CF2) cp -= 64;
                    else if ((cp >= 0x118C0 && cp <= 0x118DF) || (cp >= 0x16E60 && cp <= 0x16E7F)) cp -= 32;
                    else if (cp >= 0x1E922 && cp <= 0x1E943) cp -= 34;
                    sb.Append(char.ConvertFromUtf32(cp));
                    i++;
                    continue;
                }
                if (pairs && c == '\u017F') { sb.Append(c); continue; }
                int u = char.ToUpperInvariant(c);
                for (int t = 0; t < NewerUpper.Length; t += 4)
                    if (c >= NewerUpper[t] && c <= NewerUpper[t + 1] && (c - NewerUpper[t]) % NewerUpper[t + 3] == 0) { u = c + NewerUpper[t + 2]; break; }
                sb.Append((char)u);
            }
            return sb.ToString();
        }
#endif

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
        /// <paramref name="directory"/> (when given), a <c>_2</c> … <c>_9</c> suffix is added, then <c>_9_10</c> … <c>_9_99</c>,
        /// then <c>_9_99_100</c> …, so the names still sort in the order they were made.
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
                    name = stem + Suffix(n) + ext;
            return name;
        }

        // "_10" sorted before "_2", so a burst of ten names in one second came out of order. Each longer run of digits is
        // led by the last number of every shorter one ("_9_10", "_9_99_100"), which keeps ordinal order numeric.
        private static string Suffix(int n)
        {
            string digits = n.ToString(CultureInfo.InvariantCulture);
            var sb = new StringBuilder();
            for (int d = 1; d < digits.Length; d++) sb.Append('_').Append('9', d);
            return sb.Append('_').Append(digits).ToString();
        }
    }
}
