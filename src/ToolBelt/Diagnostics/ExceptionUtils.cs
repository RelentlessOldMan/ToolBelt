// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace ToolBelt.Diagnostics
{
    /// <summary>
    /// Helpers for making exceptions actionable: walk to the root cause, flatten aggregate/inner chains into
    /// a list, format a readable report (with the data dictionary and a trimmed stack), and classify a
    /// failure as transient vs permanent. The classifier is a sensible default failure predicate for the
    /// retry and circuit-breaker helpers, which otherwise require the caller to supply one.
    /// </summary>
    public static class ExceptionUtils
    {
        /// <summary>
        /// The deepest inner exception (following the first member of an <see cref="AggregateException"/>, else
        /// InnerException). A cyclic chain (only possible through reflection) stops where it closes.
        /// </summary>
        public static Exception RootCause(Exception exception)
        {
            if (exception is null) throw new ArgumentNullException(nameof(exception));
            var seen = new HashSet<Exception>(ReferenceComparer.Instance);
            Exception current = exception;
            while (seen.Add(current))
            {
                Exception? next = current is AggregateException agg && agg.InnerExceptions.Count > 0
                    ? agg.InnerExceptions[0]
                    : current.InnerException;
                if (next == null) return current;
                current = next;
            }
            return current;
        }

        /// <summary>
        /// All exceptions in the tree, level by level, outermost first (aggregate members and inner chains expanded).
        /// Each instance appears once, so a shared or cyclic inner exception does not repeat.
        /// </summary>
        public static IReadOnlyList<Exception> Flatten(Exception exception)
        {
            if (exception is null) throw new ArgumentNullException(nameof(exception));
            var result = new List<Exception>();
            var seen = new HashSet<Exception>(ReferenceComparer.Instance);
            var queue = new Queue<Exception>();
            queue.Enqueue(exception);
            while (queue.Count > 0)
            {
                Exception e = queue.Dequeue();
                if (!seen.Add(e)) continue;
                result.Add(e);
                foreach (Exception child in Children(e)) queue.Enqueue(child);
            }
            return result;
        }

        private static string Safe(Func<string?> read)
        {
            try { return read() ?? string.Empty; }
            catch (Exception ex) { return "<" + ex.GetType().Name + " reading the text>"; }
        }

        // AggregateException.Message (on .NET Core) holds the message of every exception inside it, read recursively: a
        // chain of aggregates thousands deep overflowed the stack (which no catch stops), one made by reflection to contain
        // itself never returned, and a wide or deep one was huge. Past 32 levels or 256 exceptions inside, only the
        // aggregate's own message is read.
        private static string ReadMessage(Exception ex)
        {
            if (ex is AggregateException agg && !Shallow(agg))
                return (OwnMessage(agg) ?? agg.GetType().FullName) + " (the messages inside are nested too deeply to show)";
            return ex.Message;
        }

        private static bool Shallow(AggregateException agg)
        {
            var todo = new System.Collections.Generic.Stack<(AggregateException Aggregate, int Depth)>();
            todo.Push((agg, 0));
            int count = 0;   // the exceptions inside, not the aggregate itself (it started at 1, so exactly 256 cut)
            while (todo.Count > 0)
            {
                var (a, depth) = todo.Pop();
                var inner = a.InnerExceptions;
                if (inner.Count == 0) continue;
                count += inner.Count;
                if (depth == 32 || count > 256) return false;
                foreach (Exception e in inner)
                    if (e is AggregateException nested) todo.Push((nested, depth + 1));
            }
            return true;
        }

        // The message the aggregate was made with, without its members' (Exception's own field, on every runtime).
        private static string? OwnMessage(Exception ex)
        {
            try
            {
                return typeof(Exception).GetField("_message", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(ex) as string;
            }
            catch (Exception) { return null; }
        }

        private static IEnumerable<Exception> Children(Exception e)
        {
            if (e is AggregateException agg)
                return agg.InnerExceptions;
            return e.InnerException != null ? new[] { e.InnerException } : Array.Empty<Exception>();
        }

        /// <summary>
        /// A readable multi-line report: each exception's type, message, data entries, and (optionally) stack, as a
        /// tree — each exception indented two spaces under the one that wraps it (to a depth of 32). A message or data
        /// entry whose text cannot be read is shown as a placeholder.
        /// </summary>
        public static string Describe(Exception exception, bool includeStackTrace = true)
        {
            if (exception is null) throw new ArgumentNullException(nameof(exception));
            var sb = new StringBuilder();
            var seen = new HashSet<Exception>(ReferenceComparer.Instance);
            var stack = new Stack<(Exception Exception, int Depth)>();
            stack.Push((exception, 0));
            while (stack.Count > 0)
            {
                var (e, depth) = stack.Pop();
                if (!seen.Add(e)) continue;
                var children = new List<Exception>(Children(e));
                for (int i = children.Count - 1; i >= 0; i--) stack.Push((children[i], depth + 1));

                // Capped: an indent per level made a chain thousands deep quadratic in size.
                string indent = new string(' ', Math.Min(depth, 32) * 2);
                Exception current = e;
                // A message or value of several lines: its later lines started at column 0 and read as a new root entry.
                sb.Append(indent).Append(e.GetType().FullName).Append(": ");
                AppendLines(sb, Safe(() => ReadMessage(current)), indent + "  ");
                try
                {
                    // A Data value whose ToString threw took the whole report down.
                    foreach (DictionaryEntry entry in e.Data)
                    {
                        // Invariant: values came out in the current culture (1,5 for 1.5 in German).
                        // A key of several lines too (only values were indented).
                        sb.Append(indent).Append("  data[");
                        AppendLines(sb, Safe(() => Convert.ToString(entry.Key, CultureInfo.InvariantCulture)), indent + "    ", lineBreak: false);
                        sb.Append("] = ");
                        AppendLines(sb, Safe(() => Convert.ToString(entry.Value, CultureInfo.InvariantCulture)), indent + "    ");
                    }
                }
                catch (Exception ex) { sb.Append(indent).AppendLine("  data: <" + ex.GetType().Name + ">"); }
                string? trace = includeStackTrace ? Safe(() => current.StackTrace) : null;
                if (!string.IsNullOrEmpty(trace))
                {
                    // The trace's frames already start with "at"; each one was written as "at at" or not indented.
                    foreach (string frame in trace!.Split('\n'))
                    {
                        string line = frame.Trim();
                        if (line.Length > 0) sb.Append(indent).Append("  ").AppendLine(line);
                    }
                }
            }
            // Only the last line break: trimming all white space changed the last message or value ("x  " came out "x").
            sb.Length -= Environment.NewLine.Length;
            return sb.ToString();
        }

        // Appends text and a line break, each later line of the text (after CR LF, CR or LF) starting with the indent. An
        // empty line gets no indent, and a line break ending the text is the one appended: a message ending in a line
        // break left a last line of only spaces.
        private static void AppendLines(StringBuilder sb, string text, string indent, bool lineBreak = true)
        {
            int end = text.Length;
            if (end > 0 && text[end - 1] == '\n') end--;
            if (end > 0 && text[end - 1] == '\r') end--;
            int start = 0;
            for (int i = 0; i < end; i++)
            {
                char c = text[i];
                if (c != '\r' && c != '\n') continue;
                sb.Append(text, start, i - start).AppendLine();
                if (c == '\r' && i + 1 < end && text[i + 1] == '\n') i++;
                start = i + 1;
                if (start < end && text[start] != '\r' && text[start] != '\n') sb.Append(indent);
            }
            sb.Append(text, start, end - start);
            if (lineBreak) sb.AppendLine();
        }

        /// <summary>
        /// True if the failure is likely transient (worth retrying): timeouts, I/O, socket and HTTP request
        /// failures, except an HTTP client error (a 4xx status other than 408 and 429) or an FTP permanent error (a 5xx
        /// reply). Cancellation is not transient. A programmer error (argument, null-reference, invalid-operation) or an
        /// I/O failure that a retry cannot fix (file, directory or drive not found, path too long, end of stream, a
        /// failed assembly load) anywhere in the exception makes it not transient.
        /// </summary>
        public static bool IsTransient(Exception exception)
        {
            if (exception is null) throw new ArgumentNullException(nameof(exception));
            // Every member is looked at: returning on the first one made (FileNotFound, Timeout) and (Timeout,
            // FileNotFound) answer differently. A failure a retry cannot fix anywhere in it makes it not transient.
            bool transient = false;
            foreach (Exception e in Flatten(exception))
            {
                if (e is OperationCanceledException) continue; // cancellation is not a transient fault
                if (e is TimeoutException) transient = true;
                else if (e is System.IO.IOException)
                {
                    if (IsPermanentIo(e)) return false;
                    transient = true;
                }
                else
                {
                    string typeName = e.GetType().FullName ?? string.Empty;
                    if (typeName == "System.Net.Http.HttpRequestException" || typeName == "System.Net.WebException")
                    {
                        // A client error (400, 401, 403, 404…) won't change on a retry; 408 and 429 might. An FTP reply
                        // was read as an HTTP status: 550 (file unavailable) was transient and 450 (busy) was not.
                        int? status = Status(e, out bool ftp);
                        if (ftp ? status >= 500 && status < 600 : status >= 400 && status < 500 && status != 408 && status != 429)
                            return false;
                        transient = true;
                    }
                    else if (typeName == "System.Net.Sockets.SocketException")
                        transient = true;
                    // A programmer error was skipped, so whatever it wrapped or sat beside decided: an ArgumentException
                    // around an IOException was transient, and a retry policy retried a bad argument. (WebException is an
                    // InvalidOperationException, so it is taken first.)
                    else if (e is ArgumentException || e is NullReferenceException || e is InvalidOperationException)
                        return false;
                }
            }
            return transient;
        }

        // The HTTP or FTP status, by reflection so the core takes no networking dependency: HttpRequestException.StatusCode
        // (.NET 5 on), or a WebException's Response.StatusCode, told apart by its enum type (an FtpWebResponse's is
        // FtpStatusCode). Any other status is unknown.
        private static int? Status(Exception e, out bool ftp)
        {
            ftp = false;
            try
            {
                object? source = e;
                if (e.GetType().FullName == "System.Net.WebException")
                    source = e.GetType().GetProperty("Response")?.GetValue(e);
                object? code = source?.GetType().GetProperty("StatusCode")?.GetValue(source);
                string? kind = code?.GetType().FullName;
                if (kind != "System.Net.HttpStatusCode" && kind != "System.Net.FtpStatusCode") return null;
                ftp = kind == "System.Net.FtpStatusCode";
                return Convert.ToInt32(code, System.Globalization.CultureInfo.InvariantCulture);
            }
            catch (Exception) { return null; }   // a response that throws on access: no status known
        }

        private static bool IsPermanentIo(Exception e)
            => e is System.IO.FileNotFoundException
               || e is System.IO.DirectoryNotFoundException
               || e is System.IO.DriveNotFoundException
               || e is System.IO.PathTooLongException
               || e is System.IO.EndOfStreamException
               || e is System.IO.FileLoadException;

        private sealed class ReferenceComparer : IEqualityComparer<Exception>
        {
            public static readonly ReferenceComparer Instance = new ReferenceComparer();
            public bool Equals(Exception? x, Exception? y) => ReferenceEquals(x, y);
            public int GetHashCode(Exception obj) => RuntimeHelpers.GetHashCode(obj);
        }
    }
}
