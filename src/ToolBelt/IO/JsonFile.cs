// ToolBelt drop-in — fully self-contained (BCL only; net8+, System.Text.Json is in-box).
#if !NETSTANDARD2_0
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace ToolBelt.IO
{
    /// <summary>
    /// The JSON one-liners every tool needs, with sensible shared options (camelCase, indented, enums as strings,
    /// comments and trailing commas tolerated on read): <see cref="Serialize"/>/<see cref="Deserialize"/>,
    /// <see cref="Load"/>/<see cref="TryLoad"/> with errors that name the file, and <see cref="Save"/>, which writes to a
    /// temporary file and renames it over the target so a crash never leaves half a file.
    /// </summary>
    public static class JsonFile
    {
        /// <summary>The default options (a fresh copy each call, so callers can tweak it).</summary>
        public static JsonSerializerOptions CreateOptions(bool indented = true)
        {
            var o = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = indented,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
                PropertyNameCaseInsensitive = true,
                NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
            };
            o.Converters.Add(new JsonStringEnumConverter());
            return o;
        }

        private static readonly JsonSerializerOptions Indented = CreateOptions(true);
        private static readonly JsonSerializerOptions Compact = CreateOptions(false);

        /// <summary>
        /// Serializes with the shared options, or <paramref name="options"/>. <paramref name="indented"/>, when given,
        /// decides the layout either way; left out, it is indented, or as <paramref name="options"/> say.
        /// </summary>
        public static string Serialize<T>(T value, bool? indented = null, JsonSerializerOptions? options = null)
            => JsonSerializer.Serialize(value, Pick(indented, options));

        // Passing options made indented do nothing: Serialize(x, indented: false, options) wrote indented JSON.
        private static JsonSerializerOptions Pick(bool? indented, JsonSerializerOptions? options)
        {
            if (options is null) return indented ?? true ? Indented : Compact;
            if (indented is null || options.WriteIndented == indented.Value) return options;
            return new JsonSerializerOptions(options) { WriteIndented = indented.Value };
        }

        public static T Deserialize<T>(string json, JsonSerializerOptions? options = null)
        {
            if (json is null) throw new ArgumentNullException(nameof(json));
            T? value = JsonSerializer.Deserialize<T>(json, options ?? Indented);
            if (value is null && Nullable.GetUnderlyingType(typeof(T)) is null)   // 'null' is a fine int?
                throw new JsonException("The JSON was 'null'.");
            return value!;
        }

        /// <summary>Reads and deserializes a file; a parse error is rethrown naming the file, line and position.</summary>
        public static T Load<T>(string path, JsonSerializerOptions? options = null)
        {
            if (path is null) throw new ArgumentNullException(nameof(path));
            string text = File.ReadAllText(path, Encoding.UTF8);
            try { return Deserialize<T>(text, options); }
            catch (JsonException ex)
            {
                string where = ex.LineNumber is long line ? $" (line {line + 1}, position {ex.BytePositionInLine + 1})" : "";
                throw new JsonException($"Could not read '{path}'{where}: {ex.Message}", ex.Path, ex.LineNumber, ex.BytePositionInLine, ex);
            }
        }

        /// <summary>Loads, or returns <paramref name="fallback"/> when the file is missing; a corrupt file still throws.</summary>
        public static T LoadOrDefault<T>(string path, T fallback, JsonSerializerOptions? options = null)
            => File.Exists(path ?? throw new ArgumentNullException(nameof(path))) ? Load<T>(path, options) : fallback;

        /// <summary>
        /// Loads without throwing for a bad file; false (with the reason) if the file is missing, unreadable or invalid. An
        /// exception from <typeparamref name="T"/>'s own constructor or setters, or one for a type the serializer cannot
        /// handle, still propagates: those are faults in the type, not the file.
        /// </summary>
        public static bool TryLoad<T>(string path, out T? value, out string? error, JsonSerializerOptions? options = null)
        {
            if (path is null) throw new ArgumentNullException(nameof(path));
            value = default;
            error = null;
            try
            {
                if (!File.Exists(path)) { error = $"'{path}' does not exist."; return false; }
                value = Load<T>(path, options);
                return true;
            }
            // Not NotSupportedException: the serializer throws it for a type it cannot handle (an interface), a fault in
            // the type that the doc says propagates, and it was reported as a bad file. One that wraps a JsonException is
            // about the file's content.
            catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException
                                       || (ex is NotSupportedException && ex.InnerException is JsonException))
            {
                error = ex.Message;
                return false;
            }
        }

        // Load and JsonLines.Read refuse 'null' (but for a Nullable<T>), so a value that serializes to it (a JsonElement or
        // JsonNode holding null, saved as an object) could be written but never read back. The check is Load's own.
        internal static void RefuseNull<T>(string json, JsonSerializerOptions options, string name)
        {
            if (json == "null" && JsonSerializer.Deserialize<T>(json, options) is null && Nullable.GetUnderlyingType(typeof(T)) is null)
                throw new ArgumentException("The value serializes to JSON null, which reading refuses.", name);
        }

        // A file link is written through to its final target, as File.WriteAllText does. The move replaced the link with a
        // plain file, so the link was lost and its target kept the old data.
        private static string FinalTarget(string full)
        {
            var info = new FileInfo(full);
            if (info.LinkTarget is null) return full;
            if (info.ResolveLinkTarget(returnFinalTarget: true) is { Exists: true } final) return final.FullName;
            return LinkChain(full);
        }

        // A link chain followed step by step. ResolveLinkTarget finds an existing final target by opening it, but for a
        // missing one it joined a target rooted on the drive ("\dir\file") onto the link's folder, so the write went to a
        // path under that folder (made there, or failing as not found).
        private static string LinkChain(string full)
        {
            string path = full;
            for (int step = 0; step <= 63; step++)
            {
                string? target = new FileInfo(path).LinkTarget;
                if (target is null) return path;
                string directory = Path.GetDirectoryName(path)!;
                if (Path.DirectorySeparatorChar == '\\' && target.Length > 0 && (target[0] == '\\' || target[0] == '/') && !(target.Length > 1 && (target[1] == '\\' || target[1] == '/')))
                    target = Path.GetPathRoot(directory)!.TrimEnd('\\', '/') + target;   // rooted on the link's own drive
                path = Path.GetFullPath(Path.Combine(directory, target));
            }
            throw new IOException($"The link '{full}' cannot be resolved: it loops, or passes 63 steps.");
        }

        /// <summary>Serializes (<paramref name="indented"/> as for <see cref="Serialize"/>) and writes atomically (temp file in the same directory, then rename), creating the directory if needed.
        /// A path that is a symbolic link to a file is written through to its final target, keeping the link.</summary>
        public static void Save<T>(string path, T value, bool? indented = null, JsonSerializerOptions? options = null)
        {
            if (path is null) throw new ArgumentNullException(nameof(path));
            // Load refuses 'null' (but for a Nullable<T>), so a saved null could not be loaded back.
            if (value is null && Nullable.GetUnderlyingType(typeof(T)) is null) throw new ArgumentNullException(nameof(value));
            string full = FinalTarget(Path.GetFullPath(path));
            string dir = Path.GetDirectoryName(full)!;
            Directory.CreateDirectory(dir);
            // A short temp name: appending to a long file name would push it past the 255-character limit.
            string temp = Path.Combine(dir, ".json-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                var o = Pick(indented, options);
                byte[] json = JsonSerializer.SerializeToUtf8Bytes(value, o);
                RefuseNull<T>(json.Length == 4 ? Encoding.UTF8.GetString(json) : "", o, nameof(value));
                using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(json, 0, json.Length);
                    fs.Flush(flushToDisk: true);
                }
                // The move replaces the file with the temp's attributes; carry the target's over (Hidden was dropped).
                if (File.Exists(full)) File.SetAttributes(temp, File.GetAttributes(full) & ~FileAttributes.ReadOnly);
                File.Move(temp, full, overwrite: true);
            }
            finally
            {
                // Best effort: a failed cleanup must not hide the exception that got us here.
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    /// <summary>
    /// JSON Lines / NDJSON: one JSON value per line — the append-friendly format for logs, event streams and test results.
    /// Reading is streaming and reports the line number of a malformed record; blank lines are skipped. Writing never
    /// emits embedded newlines (values are written compact).
    /// </summary>
    public static class JsonLines
    {
        private static readonly JsonSerializerOptions Options = JsonFile.CreateOptions(indented: false);

        /// <summary>Lazily reads every record from a file.</summary>
        public static IEnumerable<T> Read<T>(string path, JsonSerializerOptions? options = null)
        {
            if (path is null) throw new ArgumentNullException(nameof(path));
            return ReadIterator<T>(path, options);
        }

        private static IEnumerable<T> ReadIterator<T>(string path, JsonSerializerOptions? options)
        {
            using var reader = new StreamReader(path, Encoding.UTF8);
            foreach (var item in Read<T>(reader, options)) yield return item;
        }

        /// <summary>Lazily reads records from a reader.</summary>
        public static IEnumerable<T> Read<T>(TextReader reader, JsonSerializerOptions? options = null)
        {
            if (reader is null) throw new ArgumentNullException(nameof(reader));
            return ReadReader<T>(reader, options);
        }

        private static IEnumerable<T> ReadReader<T>(TextReader reader, JsonSerializerOptions? options)
        {
            long lineNumber = 0;   // an int went negative past 2^31 lines
            string? line;
            var sb = new StringBuilder();
            while ((line = ReadRecordLine(reader, sb)) != null)
            {
                lineNumber++;
                if (IsBlank(line)) continue;
                yield return ParseLine<T>(line, lineNumber, options);
            }
        }

        /// <summary>Asynchronously reads records from a reader.</summary>
        public static IAsyncEnumerable<T> ReadAsync<T>(TextReader reader, JsonSerializerOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            if (reader is null) throw new ArgumentNullException(nameof(reader));
            return ReadAsyncIterator<T>(reader, options, cancellationToken);
        }

        private static async IAsyncEnumerable<T> ReadAsyncIterator<T>(TextReader reader, JsonSerializerOptions? options,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            long lineNumber = 0;   // an int went negative past 2^31 lines
            string? line;
            var sb = new StringBuilder();
            var one = new char[1];
            while ((line = await ReadRecordLineAsync(reader, sb, one, cancellationToken).ConfigureAwait(false)) != null)
            {
                // A line already in the reader's buffer comes back without looking at the token, so a cancel mid-stream
                // was ignored until the buffer ran dry.
                cancellationToken.ThrowIfCancellationRequested();
                lineNumber++;
                if (IsBlank(line)) continue;
                yield return ParseLine<T>(line, lineNumber, options);
            }
        }

        // A line of JSON white space only (space, tab, CR). IsNullOrWhiteSpace also skipped a line of NBSP, U+2028 or
        // U+3000, which is no JSON value, so a damaged record was dropped without an error.
        private static bool IsBlank(string line)
        {
            foreach (char c in line)
                if (c != ' ' && c != '\t' && c != '\r') return false;
            return true;
        }

        // Records end at '\n' (a '\r' before it is JSON white space). ReadLine also ended a line at a lone '\r', so a record
        // holding one was split in two and failed. One character at a time, as ReadLine reads, so the caller's reader is
        // not read past the record; one buffer per read, so a run of blank lines allocates nothing.
        private static string? ReadRecordLine(TextReader reader, StringBuilder sb)
        {
            sb.Clear();
            int c;
            while ((c = reader.Read()) != -1 && c != '\n') sb.Append((char)c);
            return c == -1 && sb.Length == 0 ? null : RecordText(sb);
        }

        private static async ValueTask<string?> ReadRecordLineAsync(TextReader reader, StringBuilder sb, char[] one,
            CancellationToken cancellationToken)
        {
            sb.Clear();
            int n;
            while ((n = await reader.ReadAsync(one.AsMemory(), cancellationToken).ConfigureAwait(false)) != 0 && one[0] != '\n')
                sb.Append(one[0]);
            return n == 0 && sb.Length == 0 ? null : RecordText(sb);
        }

        private static string RecordText(StringBuilder sb) => sb.Length == 0 ? string.Empty : sb.ToString();

        private static T ParseLine<T>(string line, long lineNumber, JsonSerializerOptions? options)
        {
            try
            {
                T? value = JsonSerializer.Deserialize<T>(line, options ?? Options);
                if (value is null && Nullable.GetUnderlyingType(typeof(T)) is null)
                    throw new JsonException("Record is 'null'.");
                return value!;
            }
            catch (JsonException ex)
            {
                throw new JsonException($"Line {lineNumber}: {ex.Message}", ex.Path, lineNumber - 1, ex.BytePositionInLine, ex);
            }
        }

        /// <summary>Writes one record as one line.</summary>
        public static void Write<T>(TextWriter writer, T record, JsonSerializerOptions? options = null)
        {
            if (writer is null) throw new ArgumentNullException(nameof(writer));
            // Read refuses a 'null' record (but for a Nullable<T>), so a written null made the file unreadable.
            if (record is null && Nullable.GetUnderlyingType(typeof(T)) is null) throw new ArgumentNullException(nameof(record));
            var o = options ?? Options;
            if (o.WriteIndented) o = new JsonSerializerOptions(o) { WriteIndented = false };
            string json = JsonSerializer.Serialize(record, o);
            JsonFile.RefuseNull<T>(json, o, nameof(record));
            writer.Write(json);
            writer.Write('\n');
        }

        /// <summary>Writes all records to a file (replacing it), or appends with <paramref name="append"/>.</summary>
        public static void WriteAll<T>(string path, IEnumerable<T> records, bool append = false, JsonSerializerOptions? options = null)
        {
            if (path is null) throw new ArgumentNullException(nameof(path));
            if (records is null) throw new ArgumentNullException(nameof(records));
            using var writer = append ? OpenForAppend(path) : new StreamWriter(path, false, new UTF8Encoding(false));
            foreach (var r in records) Write(writer, r, options);
        }

        /// <summary>Appends one record to a file (created if missing) — open, write the line, close.</summary>
        public static void Append<T>(string path, T record, JsonSerializerOptions? options = null)
        {
            if (path is null) throw new ArgumentNullException(nameof(path));
            if (record is null && Nullable.GetUnderlyingType(typeof(T)) is null) throw new ArgumentNullException(nameof(record));   // before the file is made
            var line = new StringWriter();
            Write(line, record, options);   // a record that serializes to null is refused before the file is made too
            using var writer = OpenForAppend(path);
            writer.Write(line.ToString());
        }

        // A last line without its newline ran into the appended record ("{...}{...}"), and Read then failed on that line, so
        // both records were lost; the missing '\n' is written first. A file that can be appended to but not read is
        // appended to as before.
        private static StreamWriter OpenForAppend(string path)
        {
            FileStream stream;
            try { stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read); }
            catch (UnauthorizedAccessException) { return new StreamWriter(path, append: true, new UTF8Encoding(false)); }
            try
            {
                if (stream.Length > 0)
                {
                    stream.Seek(-1, SeekOrigin.End);
                    if (stream.ReadByte() != '\n') stream.WriteByte((byte)'\n');
                }
                return new StreamWriter(stream, new UTF8Encoding(false));
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }
    }
}
#endif
