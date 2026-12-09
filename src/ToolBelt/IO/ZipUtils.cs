// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

namespace ToolBelt.IO
{
    /// <summary>
    /// Zip archive helpers over the framework's <see cref="ZipArchive"/>: create from a directory (with an
    /// optional filter and progress), extract with <b>path-traversal (Zip Slip) protection</b>, list entries,
    /// add or replace a single entry, and read one entry without extracting. The escape check lives here, in
    /// one audited place, because <c>../</c> and absolute entry names are the classic way a malicious archive
    /// writes outside its target directory — and a junction or symbolic link already inside the target is the other.
    /// Reading, listing and extracting take a name stored without the UTF-8 flag as code page 437, as the format says.
    /// </summary>
    public static class ZipUtils
    {
        // The range of a zip entry's DOS time (two-second steps), as local time.
        private static readonly DateTime ZipEarliest = new DateTime(1980, 1, 1, 0, 0, 0);
        private static readonly DateTime ZipLatest = new DateTime(2107, 12, 31, 23, 59, 58);

        private static readonly StringComparison PathComparison =
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        /// <summary>
        /// Zips every file under <paramref name="sourceDirectory"/> (recursively), with its last-write time. Empty directories
        /// are kept as directory entries (named with a trailing <c>/</c>, which is also what <paramref name="filter"/> sees).
        /// Links (junctions, symbolic links) are not followed or stored, the archive itself is skipped when it lies inside
        /// the source, and a failed run leaves no partial zip behind (and an existing one as it was).
        /// </summary>
        public static void CreateFromDirectory(
            string sourceDirectory, string zipPath,
            Func<string, bool>? filter = null, Action<string>? onEntry = null, CompressionLevel level = CompressionLevel.Optimal)
        {
            if (sourceDirectory is null) throw new ArgumentNullException(nameof(sourceDirectory));
            if (zipPath is null) throw new ArgumentNullException(nameof(zipPath));
            if (!Directory.Exists(sourceDirectory)) throw new DirectoryNotFoundException(sourceDirectory);
            CheckLevel(level);

            string root = Path.GetFullPath(sourceDirectory);
            string zipFull = Path.GetFullPath(zipPath);
            // Written beside the zip and moved over it once complete: opening the zip with FileMode.Create destroyed an
            // existing good one when the run then failed.
            string temp = Path.Combine(Path.GetDirectoryName(zipFull)!, ".zip-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    // The listed path as it is: Path.GetFullPath would drop a trailing dot or space from a name.
                    foreach ((string file, bool isEmptyDirectory) in EnumerateNoLinks(root, f => IsOwnOutput(f, zipFull, temp)))
                    {
                        string entryName = file.Substring(root.Length)
                            .TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                            .Replace(Path.DirectorySeparatorChar, '/');   // only the separator: a backslash is a name character on Unix
                        if (HasLoneSurrogate(entryName))
                            throw new IOException($"'{file}' has a name that is not valid Unicode (an unpaired surrogate), which a zip cannot store.");
                        if (isEmptyDirectory) entryName += "/";
                        if (filter != null && !filter(entryName)) continue;

                        ZipArchiveEntry entry = archive.CreateEntry(entryName, level);
                        // CreateEntry stamps the current time. A time outside 1980-2107, which zip cannot store, is stored as the
                        // nearest one it can: the setter threw, and the file was dated the moment the zip was made.
                        DateTime time = isEmptyDirectory ? Directory.GetLastWriteTime(Exact(file)) : File.GetLastWriteTime(Exact(file));
                        entry.LastWriteTime = time < ZipEarliest ? ZipEarliest : time > ZipLatest ? ZipLatest : time;
                        if (!isEmptyDirectory)
                        {
                            using (Stream entryStream = entry.Open())
                            using (FileStream input = File.OpenRead(Exact(file)))
                                input.CopyTo(entryStream);
                        }
                        onEntry?.Invoke(entryName);
                    }
                }
                MoveOver(temp, zipFull);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        /// <summary>
        /// Extracts the archive into <paramref name="destinationDirectory"/>, rejecting (with <see cref="IOException"/>)
        /// entries that escape it — by <c>../</c>, an absolute name, or a junction or symbolic link already inside the
        /// destination, which is never written through. Files and directories get their archived last-write times. On
        /// Windows a reserved device name (<c>CON</c>, <c>aux.txt</c>, <c>COM1</c>) is rejected too. Extraction stops with
        /// <see cref="InvalidDataException"/> once the files written pass <paramref name="maxTotalBytes"/> (a guard against
        /// zip bombs, which the archive's own size fields cannot be trusted for); what was extracted before then is kept.
        /// Links are never created: a symbolic link entry (from Unix) throws <see cref="InvalidDataException"/>, or is
        /// skipped when <paramref name="skipLinks"/>, as in <c>TarUtils</c>. Of several entries with one name, the last is
        /// left, whatever <paramref name="overwrite"/> says (which is about files there before).
        /// </summary>
        public static void ExtractToDirectory(string zipPath, string destinationDirectory, bool overwrite = false, Action<string>? onEntry = null,
            long maxTotalBytes = long.MaxValue, bool skipLinks = false)
        {
            if (zipPath is null) throw new ArgumentNullException(nameof(zipPath));
            if (destinationDirectory is null) throw new ArgumentNullException(nameof(destinationDirectory));
            if (maxTotalBytes < 0) throw new ArgumentOutOfRangeException(nameof(maxTotalBytes), maxTotalBytes, "Must be non-negative.");
            long budget = maxTotalBytes;

            string root = Path.GetFullPath(destinationDirectory);
            string rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                ? root : root + Path.DirectorySeparatorChar;

            using var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            List<string?>? codePage = CodePageNames(fs);
            using var archive = OpenArchive(fs, ZipArchiveMode.Read);
            // After the archive opens: a missing or corrupt one left the new (possibly nested) folders behind.
            Directory.CreateDirectory(root);
            var directoryTimes = new List<(string Path, DateTime Time)>();
            var directoryIndex = new Dictionary<string, int>(PathComparison == StringComparison.Ordinal ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
            // Files this extraction wrote: a later entry of the same name replaces one (as ReadEntryBytes finds the last), where
            // without overwrite it threw part way, leaving the first.
            var written = new HashSet<string>(PathComparison == StringComparison.Ordinal ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<ZipArchiveEntry, string> named in NamedEntries(archive, codePage))
            {
                ZipArchiveEntry entry = named.Key;
                string name = named.Value;
                string target = SafeTarget(root, rootWithSeparator, name);
                EnsureNoLinks(rootWithSeparator, target, name);
                EnsureNoShortAliases(rootWithSeparator, name);

                // Directory entry (name ends with a separator, no file name). On Windows a trailing \ is one too: in an
                // archive made on Unix, Name is then the whole "a\", so the folder was made and then refused as a file.
                if (name.EndsWith("/", StringComparison.Ordinal) || entry.Name.Length == 0
                    || (Path.DirectorySeparatorChar == '\\' && name.EndsWith("\\", StringComparison.Ordinal)))
                {
                    Directory.CreateDirectory(target);
                    // A later entry for the same directory wins, as it does for files: the first one's time was kept.
                    string key = target.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    if (directoryIndex.TryGetValue(key, out int at)) directoryTimes[at] = (target, entry.LastWriteTime.DateTime);
                    else { directoryIndex.Add(key, directoryTimes.Count); directoryTimes.Add((target, entry.LastWriteTime.DateTime)); }
                    continue;
                }
                if (target.Equals(root, PathComparison) || target.Equals(rootWithSeparator, PathComparison))
                    throw new IOException($"Zip entry '{name}' resolves to the target directory itself.");
                // A Unix symbolic link is stored as a file holding the link's target: it was written as that file.
                if (IsLinkEntry(entry))
                {
                    if (skipLinks) continue;
                    throw new InvalidDataException($"Zip entry '{name}' is a link; links are not extracted (pass skipLinks to ignore them).");
                }

                string? dir = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                // A folder is never replaced: the move threw a bare UnauthorizedAccessException naming nothing.
                if (Directory.Exists(target))
                    throw new IOException($"Archive entry '{name}' is a file, but a folder has its path: {target}");
                bool again = written.Contains(target);
                if (File.Exists(target) && !overwrite && !again)
                    throw new IOException($"Destination file already exists: {target}");

                // Written beside the target and moved into place: a corrupt entry then leaves the existing file as it was, and
                // the move replaces the name, so an existing hard link at the target is broken rather than written through.
                string temp = Path.Combine(Path.GetDirectoryName(target)!, ".zip-" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    using (Stream entryStream = Checked(entry))
                    using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        var buffer = new byte[81920];
                        int read;
                        while ((read = entryStream.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            if (read > budget)
                                throw new InvalidDataException($"Extracting '{name}' passed the {maxTotalBytes}-byte limit.");
                            budget -= read;
                            output.Write(buffer, 0, read);
                        }
                    }
                    SetTime(temp, entry.LastWriteTime.DateTime, directory: false);
                    if (overwrite || again) MoveOver(temp, target);
                    else File.Move(temp, target);
                    written.Add(target);
                }
                finally
                {
                    try { if (File.Exists(temp)) File.Delete(temp); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                onEntry?.Invoke(name);
            }
            // Last, and deepest first: writing into a directory sets its last-write time.
            for (int i = directoryTimes.Count - 1; i >= 0; i--)
                SetTime(directoryTimes[i].Path, directoryTimes[i].Time, directory: true);
        }

        // The Unix mode is in the high half of the external attributes: S_IFLNK is 0xA000 in its type bits.
        private static bool IsLinkEntry(ZipArchiveEntry entry)
        {
#if NETSTANDARD2_0
            // Not in netstandard2.0's surface, but on every runtime it runs on (.NET Framework 4.7.2 and later).
            object? value = typeof(ZipArchiveEntry).GetProperty("ExternalAttributes")?.GetValue(entry);
            if (!(value is int attributes)) return false;
#else
            int attributes = entry.ExternalAttributes;
#endif
            return (unchecked((uint)attributes) >> 16 & 0xF000) == 0xA000;
        }

        // Zip times are local; one the file system cannot store is left as it is.
        private static void SetTime(string path, DateTime local, bool directory)
        {
            try
            {
                if (directory) Directory.SetLastWriteTime(path, local);
                else File.SetLastWriteTime(path, local);
            }
            catch (ArgumentOutOfRangeException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>The names of every entry in the archive.</summary>
        public static IReadOnlyList<string> ListEntries(string zipPath)
        {
            if (zipPath is null) throw new ArgumentNullException(nameof(zipPath));
            var names = new List<string>();
            using var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            List<string?>? codePage = CodePageNames(fs);
            using var archive = OpenArchive(fs, ZipArchiveMode.Read);
            foreach (KeyValuePair<ZipArchiveEntry, string> e in NamedEntries(archive, codePage)) names.Add(e.Value);
            return names;
        }

        /// <summary>
        /// Adds an entry, replacing every existing one with the same name. The zip is rewritten beside itself and moved
        /// over the original once complete, so a failure leaves it as it was. The other entries are streamed across
        /// (recompressed, stored ones kept stored, with their attributes and comments), so memory does not grow with the
        /// archive. An in-memory rewrite, which keeps every other entry's bytes as they were, is used instead when the
        /// streamed copy could not be exact: an entry this runtime cannot read (an unsupported compression method), a name
        /// or comment that is not stored as UTF-8 (or ASCII), or on netstandard2.0, which cannot copy attributes or comments.
        /// A self-extractor keeps its program, the data before the first entry.
        /// </summary>
        /// <exception cref="NotSupportedException">On .NET Framework, the zip holds names stored in a code page beside UTF-8
        /// names, or a name past ASCII is added beside code-page names: its update mode could keep only one kind. Or the zip
        /// has data before its first entry (a self-extractor's program) and the rewritten archive would need zip64.</exception>
        public static void AddOrReplaceEntry(string zipPath, string entryName, byte[] content, CompressionLevel level = CompressionLevel.Optimal)
        {
            if (zipPath is null) throw new ArgumentNullException(nameof(zipPath));
            if (entryName is null) throw new ArgumentNullException(nameof(entryName));
            if (content is null) throw new ArgumentNullException(nameof(content));
            if (HasLoneSurrogate(entryName))
                throw new ArgumentException("The name is not valid Unicode (an unpaired surrogate), which a zip cannot store.", nameof(entryName));
            CheckLevel(level);

            // Updating in place truncated the zip on any failure part way (an unknown level, a full disk): every entry lost.
            string zipFull = Path.GetFullPath(zipPath);
            string temp = Path.Combine(Path.GetDirectoryName(zipFull)!, ".zip-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                long stub = 0;
                if (File.Exists(zipFull))
                    using (var original = new FileStream(zipFull, FileMode.Open, FileAccess.Read, FileShare.Read))
                        stub = StubLength(original);
                bool streamed;
                try { streamed = RewriteStreaming(zipFull, temp, entryName, content, level); }
                catch (Exception ex) when (ex is NotSupportedException || ex is InvalidDataException) { streamed = false; }
                if (!streamed) RewriteInMemory(zipFull, temp, entryName, content, level);
                if (stub > 0)
                {
                    long kept;
                    using (var written = new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.Read))
                        kept = StubLength(written);
                    if (kept == 0) PutStubBack(zipFull, temp, stub);
                }
                KeepMadeBy(zipFull, temp, entryName);
                MoveOver(temp, zipFull);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        // Update mode loads every entry into memory when it saves: a 3-byte entry added to a 400 MB zip took 400 MB, and
        // one over 2 GB failed. False when an entry cannot be copied exactly here, so the in-memory form keeps it as it was.
        private static bool RewriteStreaming(string zipFull, string temp, string entryName, byte[] content, CompressionLevel level)
        {
#if !NET7_0_OR_GREATER
            // No ExternalAttributes (Unix permissions) or comments to copy: the streamed copy dropped them.
            return false;
#else
            if (File.Exists(zipFull) && !WritesBackExactly(zipFull)) return false;
            using (var fs = new FileStream(temp, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            using (var output = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                if (File.Exists(zipFull))
                {
                    using var original = new FileStream(zipFull, FileMode.Open, FileAccess.Read, FileShare.Read);
                    using var archive = OpenArchive(original, ZipArchiveMode.Read);
                    output.Comment = archive.Comment;   // the copy dropped it, which update mode keeps
                    foreach (ZipArchiveEntry e in EntriesOf(archive))
                    {
                        // GetEntry finds only one of several same-named entries; every one is left out.
                        if (string.Equals(e.FullName, entryName, StringComparison.Ordinal)) continue;
                        // CreateEntry refuses an empty name that a valid zip can hold; update mode keeps the entry as it is.
                        if (e.FullName.Length == 0) return false;
                        bool stored = e.CompressedLength == e.Length && e.Length > 0;
                        ZipArchiveEntry copy = output.CreateEntry(e.FullName, stored ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
                        copy.LastWriteTime = e.LastWriteTime;
                        copy.ExternalAttributes = e.ExternalAttributes;
                        copy.Comment = e.Comment;
                        if (e.FullName.EndsWith("/", StringComparison.Ordinal) && e.Length == 0) continue;
                        Stream source;
                        try { source = Checked(e); }
                        catch (Exception ex) when (ex is NotSupportedException || ex is InvalidDataException) { return false; }
                        // A damaged entry was copied under a fresh CRC, so the damage could no longer be seen. Checked
                        // throws InvalidDataException at its end, and the caller falls back to update mode, which keeps the
                        // entry's bytes (and its CRC) as they are.
                        using (source)
                        using (Stream target = copy.Open())
                            source.CopyTo(target);
                    }
                }
                ZipArchiveEntry entry = output.CreateEntry(entryName, level);
                using Stream entryStream = entry.Open();
                entryStream.Write(content, 0, content.Length);
            }
            return true;
#endif
        }

#if NET7_0_OR_GREATER
        // The copy writes names and comments as UTF-8. One stored in another code page (flag bit 11 clear, say the CP437
        // byte 0x82) was read as U+FFFD and written back so, the name lost (and two such names made one). Read again
        // through Latin-1, which keeps every byte, such a name or comment reads differently; a stored name that is not
        // valid UTF-8 holds U+FFFD either way.
        private static bool WritesBackExactly(string zipFull)
        {
            using var a = new FileStream(zipFull, FileMode.Open, FileAccess.Read, FileShare.Read);
            // A name given by a Unicode Path field (beside its stored form) would be written as the stored form, field dropped.
            List<string?>? named = CodePageNames(a);
            if (named != null)
                foreach (string? n in named) if (n != null) return false;
            using var b = new FileStream(zipFull, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var utf8 = OpenArchive(a, ZipArchiveMode.Read);
            using var bytes = new ZipArchive(b, ZipArchiveMode.Read, leaveOpen: false, entryNameEncoding: Encoding.Latin1);
            if (!Same(utf8.Comment, bytes.Comment)) return false;
            var x = EntriesOf(utf8);
            var y = bytes.Entries;
            if (x.Count != y.Count) return false;
            for (int i = 0; i < x.Count; i++)
                if (!Same(x[i].FullName, y[i].FullName) || !Same(x[i].Comment, y[i].Comment)) return false;
            return true;

            static bool Same(string s, string t) => string.Equals(s, t, StringComparison.Ordinal) && s.IndexOf('\uFFFD') < 0;
        }
#endif

        private static void RewriteInMemory(string zipFull, string temp, string entryName, byte[] content, CompressionLevel level)
        {
            using var fs = new FileStream(temp, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
            if (File.Exists(zipFull))
                using (var original = new FileStream(zipFull, FileMode.Open, FileAccess.Read, FileShare.Read))
                    original.CopyTo(fs);
            // Matched by the names ListEntries gives: a code-page name was missed and the new entry added beside it.
            List<string?>? codePage = CodePageNames(fs);
#if NET7_0_OR_GREATER
            using var archive = OpenArchive(fs, ZipArchiveMode.Update);
#else
            ZipArchive archive;
            try { archive = new ZipArchive(fs, ZipArchiveMode.Update, leaveOpen: true, entryNameEncoding: UpdateNameEncoding(zipFull, entryName)); }
            catch (ArgumentException ex) { throw UnreadableName(ex); }
            using var _ = archive;
#endif
            var stale = new List<ZipArchiveEntry>();
            foreach (KeyValuePair<ZipArchiveEntry, string> e in NamedEntries(archive, codePage))
                if (string.Equals(e.Value, entryName, StringComparison.Ordinal)) stale.Add(e.Key);
            foreach (ZipArchiveEntry e in stale) e.Delete();
            ZipArchiveEntry entry = archive.CreateEntry(entryName, level);
            using Stream entryStream = entry.Open();
            entryStream.Write(content, 0, content.Length);
        }

#if !NET7_0_OR_GREATER
        // .NET Framework's update mode re-encodes every name it read: one stored in a code page (flag bit 11 clear, the
        // CP437 byte 0x82) was read as U+FFFD and written back as UTF-8, the name lost. Latin-1 reads and writes such a
        // name byte for byte, flag clear, but would garble a UTF-8 name beside it, so an archive mixing the two (or a new
        // name past ASCII going into it) is refused rather than rewritten with a name lost. Null keeps the default.
        private static Encoding? UpdateNameEncoding(string zipFull, string entryName)
        {
            if (!File.Exists(zipFull)) return null;
            Encoding latin1 = Encoding.GetEncoding(28591);
            // From the flags: comparing the default (ANSI) reading with Latin-1's missed a code-page name whose bytes are all
            // from 0xA0, where code page 1252 and Latin-1 agree, so it was taken for UTF-8 and rewritten as another name.
            List<KeyValuePair<int, byte[]>>? records;
            using (var fs = new FileStream(zipFull, FileMode.Open, FileAccess.Read, FileShare.Read))
                records = CentralNames(fs);
            if (records is null) return null;
            bool codePage = false, utf8 = false;
            foreach (KeyValuePair<int, byte[]> r in records)
                if (!IsAsciiBytes(r.Value))
                {
                    if ((r.Key & 0x800) == 0) codePage = true;
                    else utf8 = true;
                }
            if (!codePage) return null;
            if (utf8 || !IsAscii(entryName))
                throw new NotSupportedException("The zip holds names stored in a code page, which .NET Framework cannot rewrite beside UTF-8 names without losing one.");
            return latin1;

            static bool IsAscii(string s)
            {
                foreach (char c in s) if (c > 0x7F) return false;
                return true;
            }
        }
#endif

        // Both rewrites stamp every entry with this machine's host in "version made by": a zip made on Unix came back marked
        // MS-DOS, so unzip there dropped each file's permissions (the exec bit) and read a backslash in a name as a separator.
        // The copied entries' values are put back. Both central directories list the entries in the same order, the replaced
        // ones left out of the new one and the added one last.
        private static void KeepMadeBy(string zipFull, string temp, string entryName)
        {
            if (!File.Exists(zipFull)) return;
            var keep = new List<ushort>();
            using (var fs = new FileStream(zipFull, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                List<ushort>? madeBy = MadeBy(fs, null);
                if (madeBy is null) return;
                List<string?>? codePage = CodePageNames(fs);
                using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: true);
                var entries = NamedEntries(archive, codePage);
                if (entries.Count != madeBy.Count) return;
                for (int i = 0; i < entries.Count; i++)
                    if (!string.Equals(entries[i].Value, entryName, StringComparison.Ordinal)) keep.Add(madeBy[i]);
            }
            using (var fs = new FileStream(temp, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                MadeBy(fs, keep);
        }

        // The central directory's bytes, with its record count and offset; null if it cannot be found.
        private static byte[]? CentralDirectory(Stream s, out long count, out long offset)
        {
            count = offset = 0;
            long length = s.Length;
            int tail = (int)Math.Min(length, 22 + 65535);
            var end = new byte[tail];
            s.Position = length - tail;
            ReadFully(s, end, tail);
            int eocd = -1;
            for (int i = tail - 22; i >= 0; i--)
                if (end[i] == 0x50 && end[i + 1] == 0x4B && end[i + 2] == 5 && end[i + 3] == 6) { eocd = i; break; }
            if (eocd < 0) return null;
            count = BitConverter.ToUInt16(end, eocd + 10);
            long size = BitConverter.ToUInt32(end, eocd + 12);
            offset = BitConverter.ToUInt32(end, eocd + 16);
            if (count == 0xFFFF || size == 0xFFFFFFFF || offset == 0xFFFFFFFF)
            {
                // Zip64: the locator sits just before the end record and points at the zip64 end record.
                long locator = length - tail + eocd - 20;
                if (locator < 0) return null;
                var buf = new byte[56];
                s.Position = locator;
                ReadFully(s, buf, 20);
                if (BitConverter.ToUInt32(buf, 0) != 0x07064B50) return null;
                // Unchecked: a value past long.MaxValue is negative here and refused below (a checked build threw).
                long record = unchecked((long)BitConverter.ToUInt64(buf, 8));
                if (record < 0 || record > length - 56) return null;
                s.Position = record;
                ReadFully(s, buf, 56);
                if (BitConverter.ToUInt32(buf, 0) != 0x06064B50) return null;
                count = unchecked((long)BitConverter.ToUInt64(buf, 32));
                size = unchecked((long)BitConverter.ToUInt64(buf, 40));
                offset = unchecked((long)BitConverter.ToUInt64(buf, 48));
                if (count < 0 || size < 0) return null;
            }
            if (size > int.MaxValue || offset < 0 || offset > length - size) return null;
            var cd = new byte[size];
            s.Position = offset;
            ReadFully(s, cd, (int)size);
            return cd;
        }

        // Reads each central-directory record's "version made by" (patch null), or writes patch's values over the first ones.
        // Null if the central directory cannot be found.
        private static List<ushort>? MadeBy(Stream s, List<ushort>? patch)
        {
            byte[]? cd = CentralDirectory(s, out long count, out long offset);
            if (cd is null) return null;
            var values = new List<ushort>();
            for (int at = 0, i = 0; i < count && at + 46 <= cd.Length; i++)
            {
                if (BitConverter.ToUInt32(cd, at) != 0x02014B50) return null;
                values.Add(BitConverter.ToUInt16(cd, at + 4));
                if (patch != null && i < patch.Count)
                {
                    cd[at + 4] = unchecked((byte)patch[i]);   // the low byte (a checked build threw on any value past 255)
                    cd[at + 5] = (byte)(patch[i] >> 8);
                }
                at += 46 + BitConverter.ToUInt16(cd, at + 28) + BitConverter.ToUInt16(cd, at + 30) + BitConverter.ToUInt16(cd, at + 32);
            }
            if (patch != null)
            {
                s.Position = offset;
                s.Write(cd, 0, cd.Length);
            }
            return values;
        }

        private static void ReadFully(Stream s, byte[] buffer, int count)
        {
            for (int done = 0; done < count;)
            {
                int n = s.Read(buffer, done, count - done);
                if (n <= 0) throw new EndOfStreamException();
                done += n;
            }
        }

        // Deleting the target and then moving lost it when the move failed: the finally then deleted the only copy left.
        // Replaces target with source, File.Replace whenever the target exists, on every build. File.Move(overwrite) dropped the
        // target's Hidden and System attributes and refused a target another process had open with FileShare.Delete, which
        // File.Replace (netstandard2.0) kept and replaced. A read-only target loses the flag for the replace only: when the
        // replace fails it is put back, so a failed overwrite leaves the file as it was.
        private static void MoveOver(string source, string target)
        {
            if (!File.Exists(target)) { File.Move(source, target); return; }
            FileAttributes attributes = File.GetAttributes(target);
            bool readOnly = (attributes & FileAttributes.ReadOnly) != 0;
            if (readOnly) File.SetAttributes(target, attributes & ~FileAttributes.ReadOnly);
            try { File.Replace(source, target, destinationBackupFileName: null, ignoreMetadataErrors: true); }
            catch
            {
                if (readOnly)
                {
                    try { if (File.Exists(target)) File.SetAttributes(target, attributes); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                throw;
            }
        }

        // ZipArchive.CreateEntry takes any value and fails later, part way through writing.
        private static void CheckLevel(CompressionLevel level)
        {
            if (!Enum.IsDefined(typeof(CompressionLevel), level))
                throw new ArgumentOutOfRangeException(nameof(level), level, "Not a defined CompressionLevel.");
        }

        /// <summary>
        /// Reads a single entry's bytes without extracting, or null if it is absent (of several entries with one name, the last,
        /// as extraction leaves it). An entry that inflates past
        /// <paramref name="maxBytes"/> throws <see cref="InvalidDataException"/> instead of exhausting memory
        /// (a guard against zip bombs and lying size headers).
        /// </summary>
        public static byte[]? ReadEntryBytes(string zipPath, string entryName, long maxBytes = int.MaxValue)
        {
            if (zipPath is null) throw new ArgumentNullException(nameof(zipPath));
            if (entryName is null) throw new ArgumentNullException(nameof(entryName));
            if (maxBytes < 0) throw new ArgumentOutOfRangeException(nameof(maxBytes), maxBytes, "Must be non-negative.");
            long cap = Math.Min(maxBytes, 0x7FFFFFC7L);   // the largest byte array the runtime allows

            using var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            List<string?>? codePage = CodePageNames(fs);
            using var archive = OpenArchive(fs, ZipArchiveMode.Read);
            // The last entry of that name, as extraction leaves it: GetEntry took the first, so a check read one content
            // and extraction wrote another.
            ZipArchiveEntry? entry = null;
            foreach (KeyValuePair<ZipArchiveEntry, string> e in NamedEntries(archive, codePage))
                if (string.Equals(e.Value, entryName, StringComparison.Ordinal)) entry = e.Key;
            if (entry is null) return null;
            if (entry.Length > cap)
                throw new InvalidDataException($"Zip entry '{entryName}' is {entry.Length} bytes, over the {cap}-byte limit.");
            using Stream entryStream = Checked(entry);
            // Not pre-sized from entry.Length: the header is the archive's claim, and a 10-byte entry claiming 256 MB
            // allocated 256 MB. The stream grows with what actually inflates.
            using var ms = new MemoryStream((int)Math.Min(entry.Length, 81920));
            var buffer = new byte[81920];
            int read;
            while ((read = entryStream.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (ms.Length + read > cap)
                    throw new InvalidDataException($"Zip entry '{entryName}' inflates past the {cap}-byte limit.");
                ms.Write(buffer, 0, read);
            }
            return ms.ToArray();
        }

        /// <summary>
        /// Reads a single entry as text (UTF-8 by default), or throws if it is absent. A byte-order mark is honoured and
        /// dropped, as <see cref="File.ReadAllText(string, Encoding)"/> does.
        /// </summary>
        public static string ReadEntryText(string zipPath, string entryName, Encoding? encoding = null)
        {
            byte[]? bytes = ReadEntryBytes(zipPath, entryName)
                ?? throw new FileNotFoundException($"Entry not found in archive: {entryName}");
            using var reader = new StreamReader(new MemoryStream(bytes), encoding ?? Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }

        // An entry's data, checked at its end against the CRC-32 and size the archive records: ZipArchive checks neither on
        // .NET 8 or .NET Framework, so a damaged entry extracted as good (replacing a good file with overwrite) and one that
        // inflated short was written short.
        private static Stream Checked(ZipArchiveEntry entry) => new CheckedEntryStream(entry.Open(), entry.FullName, entry.Length, RecordedCrc(entry));

        private static uint? RecordedCrc(ZipArchiveEntry entry)
        {
#if NETSTANDARD2_0
            // Crc32 is not in netstandard2.0's surface: .NET Core has the property, .NET Framework only the field.
            Type type = typeof(ZipArchiveEntry);
            object? value = type.GetProperty("Crc32")?.GetValue(entry)
                ?? type.GetField("_crc32", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(entry);
            return value is uint crc ? crc : (uint?)null;
#else
            return entry.Crc32;
#endif
        }

        private sealed class CheckedEntryStream : Stream
        {
            private static readonly uint[] Table = MakeTable();
            private readonly Stream _inner;
            private readonly string _name;
            private readonly long _length;
            private readonly uint? _crc;
            private long _read;
            private uint _running = 0xFFFFFFFF;
            private bool _checked;

            public CheckedEntryStream(Stream inner, string name, long length, uint? crc)
            {
                _inner = inner; _name = name; _length = length; _crc = crc;
            }

            private static uint[] MakeTable()
            {
                var table = new uint[256];
                for (uint n = 0; n < 256; n++)
                {
                    uint c = n;
                    for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
                    table[n] = c;
                }
                return table;
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                int n = _inner.Read(buffer, offset, count);
                for (int i = 0; i < n; i++) _running = Table[(_running ^ buffer[offset + i]) & 0xFF] ^ (_running >> 8);
                _read += n;
                if (n == 0 && !_checked)
                {
                    _checked = true;
                    if (_read != _length)
                        throw new InvalidDataException($"Zip entry '{_name}' holds {_read} bytes, but the archive records {_length}.");
                    if (_crc is uint crc && (_running ^ 0xFFFFFFFF) != crc)
                        throw new InvalidDataException($"Zip entry '{_name}' is damaged: its CRC-32 does not match its data.");
                }
                return n;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            protected override void Dispose(bool disposing)
            {
                if (disposing) _inner.Dispose();
                base.Dispose(disposing);
            }
        }

        // .NET Framework's ZipArchive passes each name it reads through its path checks, so an archive with an entry named
        // "x.txt:hidden" or holding a NUL threw ArgumentException (blaming no argument) from every read, where .NET Core reads
        // it and extraction refuses the name with IOException. Update mode reads the names in the constructor.
        private static ZipArchive OpenArchive(Stream stream, ZipArchiveMode mode)
        {
            try { return new ZipArchive(stream, mode); }
            catch (ArgumentException ex) { throw UnreadableName(ex); }
        }

        // Each entry with its name. One stored without the UTF-8 flag (bit 11) is in code page 437, as the format says and
        // Python and unzip read it, but .NET read every byte past ASCII as U+FFFD (.NET Framework: as the ANSI code page), so
        // "é1.txt" and "è1.txt" both became "�1.txt": listed twice, read as one, and extraction kept only the second.
        // ZipArchive cannot be given code page 437 for those alone (.NET 8 applies a given encoding to flagged names too), so
        // they are decoded here from the central directory, which lists the entries in the same order.
        private static List<KeyValuePair<ZipArchiveEntry, string>> NamedEntries(ZipArchive archive, List<string?>? codePage)
        {
            var entries = EntriesOf(archive);
            if (codePage != null && codePage.Count != entries.Count) codePage = null;
            var named = new List<KeyValuePair<ZipArchiveEntry, string>>(entries.Count);
            for (int i = 0; i < entries.Count; i++)
                named.Add(new KeyValuePair<ZipArchiveEntry, string>(entries[i], codePage?[i] ?? entries[i].FullName));
            return named;
        }

        // Each central-directory record's general-purpose flags and stored name bytes (and, given a list, its extra field);
        // null if the central directory cannot be read. Leaves the stream at its start.
        private static List<KeyValuePair<int, byte[]>>? CentralNames(Stream s, List<byte[]>? extras = null)
        {
            byte[]? cd = CentralDirectory(s, out long count, out _);
            s.Position = 0;
            if (cd is null) return null;
            var records = new List<KeyValuePair<int, byte[]>>();
            for (int at = 0, i = 0; i < count && at + 46 <= cd.Length; i++)
            {
                if (BitConverter.ToUInt32(cd, at) != 0x02014B50) return null;
                int length = BitConverter.ToUInt16(cd, at + 28);
                if (at + 46 + length > cd.Length) return null;
                var name = new byte[length];
                Array.Copy(cd, at + 46, name, 0, length);
                records.Add(new KeyValuePair<int, byte[]>(BitConverter.ToUInt16(cd, at + 8), name));
                if (extras != null)
                {
                    int size = BitConverter.ToUInt16(cd, at + 30);
                    var extra = new byte[Math.Max(0, Math.Min(size, cd.Length - at - 46 - length))];
                    Array.Copy(cd, at + 46 + length, extra, 0, extra.Length);
                    extras.Add(extra);
                }
                at += 46 + length + BitConverter.ToUInt16(cd, at + 30) + BitConverter.ToUInt16(cd, at + 32);
            }
            return records;
        }

        // The name of each record stored without the UTF-8 flag (bit 11) that an Info-ZIP Unicode Path field gives, or that
        // is in code page 437 (a byte past ASCII); null for the rest; null if the central directory cannot be read. Leaves
        // the stream at its start.
        private static List<string?>? CodePageNames(Stream s)
        {
            var extras = new List<byte[]>();
            List<KeyValuePair<int, byte[]>>? records = CentralNames(s, extras);
            if (records is null) return null;
            var names = new List<string?>(records.Count);
            for (int i = 0; i < records.Count; i++)
            {
                KeyValuePair<int, byte[]> r = records[i];
                byte[] name = r.Value;
                if ((r.Key & 0x800) != 0) { names.Add(null); continue; }
                if (UnicodePath(extras[i], name) is string unicode) { names.Add(unicode); continue; }
                if (IsAsciiBytes(name)) { names.Add(null); continue; }
                var chars = new char[name.Length];
                for (int n = 0; n < name.Length; n++) chars[n] = name[n] < 0x80 ? (char)name[n] : Cp437High[name[n] - 0x80];
                names.Add(new string(chars));
            }
            return names;
        }

        // Info-ZIP's Unicode Path field (0x7075: version 1, the CRC-32 of the stored name, then the name in UTF-8), which
        // zip tools write beside a name stored without the UTF-8 flag. It was ignored, so such a name read in code page 437
        // ("├⌐.txt" for "é.txt") where unzip and Python read the field, and the entry could not be found by its
        // name. Used, as they use it, only while its CRC matches the stored name (a tool that renamed the entry without
        // knowing the field left it stale) and it is valid UTF-8.
        private static string? UnicodePath(byte[] extra, byte[] name)
        {
            for (int at = 0; at + 4 <= extra.Length;)
            {
                int id = BitConverter.ToUInt16(extra, at), size = BitConverter.ToUInt16(extra, at + 2);
                if (at + 4 + size > extra.Length) return null;
                if (id == 0x7075 && size > 5 && extra[at + 4] == 1 && BitConverter.ToUInt32(extra, at + 5) == Crc32(name))
                {
                    try { return new UTF8Encoding(false, true).GetString(extra, at + 9, size - 5); }
                    catch (ArgumentException) { return null; }
                }
                at += 4 + size;
            }
            return null;
        }

        private static uint Crc32(byte[] bytes)
        {
            uint c = 0xFFFFFFFF;
            foreach (byte b in bytes)
            {
                c ^= b;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            }
            return c ^ 0xFFFFFFFF;
        }

        // The bytes before the first entry: a self-extractor's program, with the entries' offsets counted from the file's
        // start (as every reader here takes them). 0 for a zip that starts with an entry or cannot be read.
        private static long StubLength(Stream s)
        {
            byte[]? cd = CentralDirectory(s, out long count, out long offset);
            s.Position = 0;
            if (cd is null || s.Length < 4) return 0;
            var head = new byte[4];
            ReadFully(s, head, 4);
            if (BitConverter.ToUInt32(head, 0) == 0x04034B50) return 0;
            long first = offset;
            for (int at = 0, i = 0; i < count && at + 46 <= cd.Length; i++)
            {
                if (BitConverter.ToUInt32(cd, at) != 0x02014B50) return 0;
                uint local = BitConverter.ToUInt32(cd, at + 42);
                if (local != 0xFFFFFFFF) first = Math.Min(first, local);   // a zip64 offset lies past 4 GiB
                at += 46 + BitConverter.ToUInt16(cd, at + 28) + BitConverter.ToUInt16(cd, at + 30) + BitConverter.ToUInt16(cd, at + 32);
            }
            return first;
        }

        // Both rewrites write a fresh archive from its first byte, so a self-extractor lost its program and became a plain
        // zip, silently. The stub goes back in front, and every offset in the new central directory moves past it. A zip64
        // result (or one the stub would push past 4 GiB) is refused before the original is touched.
        private static void PutStubBack(string zipFull, string temp, long stub)
        {
            using var fs = new FileStream(temp, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            byte[]? cd = CentralDirectory(fs, out long count, out long offset);
            if (cd is null) return;
            const string Zip64 = "The zip has data before its first entry (a self-extractor) and the rewrite needs zip64, which this rewrite cannot keep it with.";
            if (count == 0xFFFF || offset + stub > 0xFFFFFFFE || cd.Length + offset + stub > 0xFFFFFFFE) throw new NotSupportedException(Zip64);
            for (int at = 0, i = 0; i < count && at + 46 <= cd.Length; i++)
            {
                if (BitConverter.ToUInt32(cd, at) != 0x02014B50) return;
                long local = BitConverter.ToUInt32(cd, at + 42);
                if (local + stub > 0xFFFFFFFE) throw new NotSupportedException(Zip64);
                BitConverter.GetBytes((uint)(local + stub)).CopyTo(cd, at + 42);
                at += 46 + BitConverter.ToUInt16(cd, at + 28) + BitConverter.ToUInt16(cd, at + 30) + BitConverter.ToUInt16(cd, at + 32);
            }
            long length = fs.Length;
            int tail = (int)Math.Min(length - offset - cd.Length, 22 + 65535);
            var end = new byte[tail];
            fs.Position = length - tail;
            ReadFully(fs, end, tail);
            int eocd = -1;
            for (int i = tail - 22; i >= 0; i--)
                if (end[i] == 0x50 && end[i + 1] == 0x4B && end[i + 2] == 5 && end[i + 3] == 6) { eocd = i; break; }
            if (eocd < 0) return;
            BitConverter.GetBytes((uint)(offset + stub)).CopyTo(end, eocd + 16);

            // Everything moves up by the stub's length, copied from the end so nothing is overwritten before it is read.
            var buffer = new byte[81920];
            for (long from = length; from > 0;)
            {
                int n = (int)Math.Min(buffer.Length, from);
                from -= n;
                fs.Position = from;
                ReadFully(fs, buffer, n);
                fs.Position = from + stub;
                fs.Write(buffer, 0, n);
            }
            using (var original = new FileStream(zipFull, FileMode.Open, FileAccess.Read, FileShare.Read))
                for (long done = 0; done < stub;)
                {
                    int n = (int)Math.Min(buffer.Length, stub - done);
                    ReadFully(original, buffer, n);
                    fs.Position = done;
                    fs.Write(buffer, 0, n);
                    done += n;
                }
            fs.Position = offset + stub;
            fs.Write(cd, 0, cd.Length);
            fs.Position = length + stub - tail;
            fs.Write(end, 0, tail);
        }

        private static bool IsAsciiBytes(byte[] bytes)
        {
            foreach (byte b in bytes) if (b >= 0x80) return false;
            return true;
        }

        // Code page 437 from 0x80 (below that it is ASCII), without the provider .NET Core needs for Encoding.GetEncoding(437).
        private const string Cp437High =
            "\u00C7\u00FC\u00E9\u00E2\u00E4\u00E0\u00E5\u00E7\u00EA\u00EB\u00E8\u00EF\u00EE\u00EC\u00C4\u00C5" +
            "\u00C9\u00E6\u00C6\u00F4\u00F6\u00F2\u00FB\u00F9\u00FF\u00D6\u00DC\u00A2\u00A3\u00A5\u20A7\u0192" +
            "\u00E1\u00ED\u00F3\u00FA\u00F1\u00D1\u00AA\u00BA\u00BF\u2310\u00AC\u00BD\u00BC\u00A1\u00AB\u00BB" +
            "\u2591\u2592\u2593\u2502\u2524\u2561\u2562\u2556\u2555\u2563\u2551\u2557\u255D\u255C\u255B\u2510" +
            "\u2514\u2534\u252C\u251C\u2500\u253C\u255E\u255F\u255A\u2554\u2569\u2566\u2560\u2550\u256C\u2567" +
            "\u2568\u2564\u2565\u2559\u2558\u2552\u2553\u256B\u256A\u2518\u250C\u2588\u2584\u258C\u2590\u2580" +
            "\u03B1\u00DF\u0393\u03C0\u03A3\u03C3\u00B5\u03C4\u03A6\u0398\u03A9\u03B4\u221E\u03C6\u03B5\u2229" +
            "\u2261\u00B1\u2265\u2264\u2320\u2321\u00F7\u2248\u00B0\u2219\u00B7\u221A\u207F\u00B2\u25A0\u00A0";

        private static System.Collections.ObjectModel.ReadOnlyCollection<ZipArchiveEntry> EntriesOf(ZipArchive archive)
        {
            try { return archive.Entries; }
            catch (ArgumentException ex) { throw UnreadableName(ex); }
        }

        private static IOException UnreadableName(ArgumentException ex)
            => new IOException("The archive has an entry name with a character not allowed in a file name, which .NET Framework cannot read.", ex);

        // Resolves an entry name against the root and verifies it stays inside — the Zip Slip guard.
        private static string SafeTarget(string root, string rootWithSeparator, string entryName)
        {
            // NUL threw ArgumentException from the path APIs; on Windows "x.txt:hidden" wrote an alternate data stream of
            // x.txt, data no directory listing shows.
            if (entryName.IndexOf('\0') >= 0 || (Path.DirectorySeparatorChar == '\\' && entryName.IndexOf(':') >= 0))
                throw new IOException($"Zip entry '{entryName.Replace('\0', '?')}' has a character not allowed in a file name.");
            string normalized = entryName.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            // On Windows "aux.txt" or "x\CON" opens a device: the data went to it (or the write failed with a misleading error).
            if (Path.DirectorySeparatorChar == '\\')
                foreach (string part in normalized.Split(Path.DirectorySeparatorChar))
                {
                    if (IsDeviceName(part))
                        throw new IOException($"Zip entry '{entryName}' uses the reserved device name '{part}'.");
                    if (IsBadWindowsName(part))
                        throw new IOException($"Zip entry '{entryName}' has a name Windows does not allow ('{part}').");
                }
            string full;
            // .NET Framework's path APIs throw ArgumentException for '<', '|', '"' and the like.
            try { full = Path.GetFullPath(Path.Combine(root, normalized)); }
            catch (ArgumentException ex) { throw new IOException($"Zip entry '{entryName}' has a character not allowed in a file name.", ex); }
            catch (NotSupportedException ex) { throw new IOException($"Zip entry '{entryName}' has a character not allowed in a file name.", ex); }
            if (!full.Equals(root, PathComparison) && !full.StartsWith(rootWithSeparator, PathComparison))
                throw new IOException($"Zip entry '{entryName}' would extract outside the target directory.");
            return full;
        }

        // Windows refuses '<', '>', '"', '|', '?', '*' and control characters in a name (the write failed part way with a
        // bare IOException), and drops a trailing dot or space, so "a." was written as "a", another entry's file.
        private static bool IsBadWindowsName(string part)
        {
            if (part.Length > 0 && part != "." && part != ".." && (part[part.Length - 1] == '.' || part[part.Length - 1] == ' ')) return true;
            if (DropsTrailing && part.Length > 0 && (part[part.Length - 1] == '\u0085' || part[part.Length - 1] == '\u00A0')) return true;
            foreach (char c in part)
                if (c < ' ' || c == '<' || c == '>' || c == '"' || c == '|' || c == '?' || c == '*') return true;
            return false;
        }

        // .NET Framework's path handling also drops a trailing U+0085 or U+00A0 (GetFullPath did, so "a\u00A0" was written as
        // "a", another entry's file, and "CON\u00A0" as the device); .NET 8 keeps them, so they are refused only where dropped.
        private static readonly bool DropsTrailing =
            Path.DirectorySeparatorChar == '\\' && Path.GetFullPath("C:\\a\u00A0").Length == 4;

        private static bool IsDeviceName(string part)
        {
            int dot = part.IndexOf('.');
            string stem = (dot >= 0 ? part.Substring(0, dot) : part).TrimEnd(' ').ToUpperInvariant();
            if (stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL" || stem == "CONIN$" || stem == "CONOUT$") return true;
            return stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
                && "0123456789\u00B9\u00B2\u00B3".IndexOf(stem[3]) >= 0;
        }

        // A junction or symbolic link between the root and the target (or the target itself) would redirect the write
        // outside the destination, which the string check in SafeTarget cannot see. Every existing component is checked.
        private static void EnsureNoLinks(string rootWithSeparator, string target, string entryName)
        {
            if (target.Length <= rootWithSeparator.Length) return;
            string path = rootWithSeparator;
            foreach (string part in target.Substring(rootWithSeparator.Length).Split(
                new[] { Path.DirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries))
            {
                path = Path.Combine(path, part);
                FileAttributes attributes;
                try { attributes = File.GetAttributes(path); }
                catch (FileNotFoundException) { return; }
                catch (DirectoryNotFoundException) { return; }
                if (IsLink(path, attributes))
                    throw new IOException($"Zip entry '{entryName}' would be written through the link '{path}'.");
            }
        }

        // Checked on the name as written: .NET's GetFullPath expands a short name, so the target already read longfilename.txt
        // and an entry "LONGFI~1.TXT" overwrote the earlier entry's file.
        private static void EnsureNoShortAliases(string rootWithSeparator, string entryName)
        {
            if (Path.DirectorySeparatorChar != '\\' || entryName.IndexOf('~') < 0) return;
            string path = rootWithSeparator;
            foreach (string part in entryName.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries))
            {
                path = Path.Combine(path, part);
                if (!File.Exists(path) && !Directory.Exists(path)) return;
                if (IsShortAlias(path))
                    throw new IOException($"Zip entry '{entryName}' names '{path}', an existing file or folder's 8.3 short name.");
            }
        }

        // Compared as strings, the archive and the run's own temp file were missed when the archive path reached the source
        // by another route (a junction, a symbolic link, an 8.3 short name), and reading the open temp file failed the run.
        // The temp file's name is unique, and a file named like the archive is the archive when the temp file sits beside it.
        private static bool IsOwnOutput(string file, string archiveFull, string temp)
        {
            if (string.Equals(file, archiveFull, PathComparison) || string.Equals(file, temp, PathComparison)) return true;
            string name = Path.GetFileName(file), tempName = Path.GetFileName(temp);
            if (string.Equals(name, tempName, PathComparison)) return true;
            return string.Equals(name, Path.GetFileName(archiveFull), PathComparison)
                && File.Exists(Exact(Path.Combine(Path.GetDirectoryName(file)!, tempName)));
        }

        // An unpaired surrogate has no UTF-8 form: the name was stored as U+FFFD, so two such files made two entries of one
        // name, and extracting them failed.
        private static bool HasLoneSurrogate(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) i++;
                else if (char.IsSurrogate(s[i])) return true;
            }
            return false;
        }

        // A name holding '~' may be another file's or folder's 8.3 short name ("LONGFI~1.TXT" for longfilename.txt), so an
        // entry so named was written into an earlier entry's file. It is refused unless the folder lists that exact name.
        private static bool IsShortAlias(string path)
        {
            string name = Path.GetFileName(path);
            if (Path.DirectorySeparatorChar != '\\' || name.IndexOf('~') < 0) return false;
            foreach (string e in Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(path)!))
                if (string.Equals(Path.GetFileName(e), name, StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        // Files, plus directories that hold nothing archivable (so they survive the round trip). Links are not followed.
        // A skipped file does not count as content: a folder holding only the archive being written was lost.
        private static IEnumerable<(string Path, bool IsEmptyDirectory)> EnumerateNoLinks(string root, Func<string, bool> skip)
        {
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                string dir = pending.Pop();
                bool any = false;
                foreach (string f in List(dir, directories: false))
                    if (!skip(f) && !IsLink(Exact(f), File.GetAttributes(Exact(f)))) { any = true; yield return (f, false); }
                foreach (string d in List(dir, directories: true))
                    if (!IsLink(Exact(d), File.GetAttributes(Exact(d)))) { any = true; pending.Push(d); }
                if (!any && !string.Equals(dir, root, PathComparison)) yield return (dir, true);
            }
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

        // A reparse point that is a link (junction or symbolic link). Other reparse points, such as cloud-file
        // placeholders, are ordinary files and folders.
        private static bool IsLink(string path, FileAttributes attributes)
        {
            if ((attributes & FileAttributes.ReparsePoint) == 0) return false;
#if NET6_0_OR_GREATER
            try
            {
                FileSystemInfo info = (attributes & FileAttributes.Directory) != 0 ? new DirectoryInfo(path) : new FileInfo(path);
                return info.LinkTarget != null;
            }
            catch (IOException) { return true; }
            catch (UnauthorizedAccessException) { return true; }
#else
            return IsLinkTag(path);
#endif
        }

#if !NET6_0_OR_GREATER
        // Without LinkTarget the reparse tag is read from the directory entry: only a symbolic link or a junction is a
        // link. Every reparse point was taken for one, so a cloud-file placeholder was skipped on .NET Framework.
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Win32FindData
        {
            public uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh, SizeHigh, SizeLow;
            public uint ReparseTag, Reserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string FileName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string AlternateFileName;
        }

        [DllImport("kernel32.dll", EntryPoint = "FindFirstFileW", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindFirstFile(string fileName, out Win32FindData data);

        [DllImport("kernel32.dll")]
        private static extern bool FindClose(IntPtr handle);

        private const uint SymbolicLinkTag = 0xA000000C, MountPointTag = 0xA0000003;

        private static bool IsLinkTag(string path)
        {
            if (Path.DirectorySeparatorChar != '\\') return true;   // elsewhere only a symbolic link is a reparse point
            IntPtr handle = FindFirstFile(path.TrimEnd('\\', '/'), out Win32FindData data);
            if (handle == new IntPtr(-1)) return true;   // unreadable: still taken for a link, the safe side
            FindClose(handle);
            return data.ReparseTag == SymbolicLinkTag || data.ReparseTag == MountPointTag;
        }
#endif
    }
}
