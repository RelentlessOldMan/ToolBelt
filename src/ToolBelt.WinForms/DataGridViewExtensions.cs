// ToolBelt.WinForms drop-in — Windows-only (net8.0-windows), self-contained (BCL + WinForms).
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows.Forms;

namespace ToolBelt.WinForms
{
    /// <summary>
    /// Everyday <see cref="DataGridView"/> chores: bind a typed sequence with readable headers, auto-size columns with a
    /// width cap, copy the selection as tab-separated text that pastes cleanly into Excel, and export to CSV. Text comes
    /// from each cell's <c>FormattedValue</c>, i.e. exactly what the grid shows (its format strings and culture).
    /// </summary>
    public static class DataGridViewExtensions
    {
        /// <summary>
        /// Binds <paramref name="items"/> (copied into a <see cref="BindingList{T}"/>, returned so you can add/remove
        /// rows that the grid then shows) with auto-generated columns; headers use <see cref="DisplayNameAttribute"/>
        /// where present and properties marked <c>[Browsable(false)]</c> are hidden. The grid needs a binding context —
        /// any grid on a form has one.
        /// </summary>
        public static BindingList<T> BindList<T>(this DataGridView grid, IEnumerable<T> items)
        {
            if (grid is null) throw new ArgumentNullException(nameof(grid));
            if (items is null) throw new ArgumentNullException(nameof(items));
            var list = new BindingList<T>(items.ToList());
            grid.AutoGenerateColumns = true;
            grid.DataSource = list;
            foreach (PropertyDescriptor p in TypeDescriptor.GetProperties(typeof(T)))
            {
                DataGridViewColumn? column = grid.Columns.Cast<DataGridViewColumn>().FirstOrDefault(c => c.DataPropertyName == p.Name);
                if (column is null) continue;
                if (!string.IsNullOrEmpty(p.DisplayName) && p.DisplayName != p.Name) column.HeaderText = p.DisplayName;
            }
            return list;
        }

        /// <summary>
        /// Sizes every column to its content (<paramref name="mode"/> must be content-based, not None or Fill), then caps
        /// each at <paramref name="maxWidth"/> pixels if given (or at the column's <see cref="DataGridViewColumn.MinimumWidth"/>
        /// if that is larger: WinForms never sets a width below it). A capped column stops auto-sizing (its
        /// <see cref="DataGridViewColumn.AutoSizeMode"/> becomes None), so the grid's own continuous auto-size mode cannot
        /// undo the cap. With the column headers hidden, <see cref="DataGridViewAutoSizeColumnsMode.ColumnHeader"/> has
        /// nothing to size to, so only the cap is applied. A column that fills (its own or the grid's mode is Fill) stops
        /// filling (its <see cref="DataGridViewColumn.AutoSizeMode"/> becomes None): WinForms sizes those by weight, so
        /// sizing them to content did nothing.
        /// </summary>
        public static void AutoSizeColumns(this DataGridView grid, int? maxWidth = null,
            DataGridViewAutoSizeColumnsMode mode = DataGridViewAutoSizeColumnsMode.AllCells)
        {
            if (grid is null) throw new ArgumentNullException(nameof(grid));
            if (maxWidth.HasValue && maxWidth.Value < 1) throw new ArgumentOutOfRangeException(nameof(maxWidth), maxWidth, "Must be positive.");
            if (!Enum.IsDefined(mode) || mode == DataGridViewAutoSizeColumnsMode.None || mode == DataGridViewAutoSizeColumnsMode.Fill)
                throw new ArgumentOutOfRangeException(nameof(mode), mode, "Must be a content-based mode.");
            // WinForms throws InvalidOperationException for header sizing with the headers invisible, and nothing was capped.
            if (mode != DataGridViewAutoSizeColumnsMode.ColumnHeader || grid.ColumnHeadersVisible)
            {
                foreach (DataGridViewColumn c in grid.Columns)
                    if (c.InheritedAutoSizeMode == DataGridViewAutoSizeColumnMode.Fill) c.AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
                grid.AutoResizeColumns(mode);
            }
            if (maxWidth is int cap)
                foreach (DataGridViewColumn c in grid.Columns)
                    if (c.Width > cap)
                    {
                        if (c.InheritedAutoSizeMode != DataGridViewAutoSizeColumnMode.None) c.AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
                        c.Width = cap;
                    }
        }

        /// <summary>
        /// The selected cells as tab-separated rows covering the selection's bounding rectangle (unselected cells inside
        /// it are blank), visible columns in display order, optionally preceded by their headers. Cells holding a tab,
        /// newline or quote are quoted the way Excel expects; image cells are blank. Empty when nothing is selected.
        /// </summary>
        public static string SelectionToTsv(this DataGridView grid, bool includeHeaders = false)
        {
            if (grid is null) throw new ArgumentNullException(nameof(grid));
            // A cell in a hidden row counted (SelectAll selects them): alone it gave a header-only result, and it widened
            // the column span the visible rows were written over.
            var selected = grid.SelectedCells.Cast<DataGridViewCell>()
                .Where(c => c.OwningColumn.Visible && c.OwningRow.Visible && !c.OwningRow.IsNewRow)
                .ToList();
            if (selected.Count == 0) return string.Empty;

            var columns = selected.Select(c => c.OwningColumn).Distinct().OrderBy(c => c.DisplayIndex).ToList();
            int firstCol = columns.First().DisplayIndex, lastCol = columns.Last().DisplayIndex;
            var span = grid.Columns.Cast<DataGridViewColumn>()
                .Where(c => c.Visible && c.DisplayIndex >= firstCol && c.DisplayIndex <= lastCol)
                .OrderBy(c => c.DisplayIndex).ToList();
            int firstRow = selected.Min(c => c.RowIndex), lastRow = selected.Max(c => c.RowIndex);
            var chosen = new HashSet<DataGridViewCell>(selected);

            var sb = new StringBuilder();
            if (includeHeaders)
                sb.Append(string.Join("\t", span.Select(c => TsvField(HeaderText(c))))).Append("\r\n");
            for (int r = firstRow; r <= lastRow; r++)
            {
                DataGridViewRow row = grid.Rows[r];
                if (row.IsNewRow || !row.Visible) continue;
                sb.Append(string.Join("\t", span.Select(c =>
                {
                    DataGridViewCell cell = row.Cells[c.Index];
                    return chosen.Contains(cell) ? TsvField(Text(cell)) : string.Empty;
                }))).Append("\r\n");
            }
            return sb.ToString();
        }

        /// <summary>Copies <see cref="SelectionToTsv"/> to the clipboard (call on the UI thread). Returns false if nothing is selected.</summary>
        public static bool CopySelectionToClipboard(this DataGridView grid, bool includeHeaders = false)
        {
            string tsv = grid.SelectionToTsv(includeHeaders);
            if (tsv.Length == 0) return false;
            Clipboard.SetText(tsv);
            return true;
        }

        /// <summary>
        /// Writes the grid as RFC 4180 CSV: an optional header row, then every row (the new-row placeholder excluded),
        /// visible columns only in display order unless <paramref name="visibleColumnsOnly"/> is false. Fields holding the
        /// delimiter, a quote or a line break are quoted, with quotes doubled. Lines end in CRLF. Values are the cells'
        /// formatted text, which means each row is unshared (WinForms' memory optimisation for big unbound grids) as it is
        /// read; for 100k+ rows, export from the bound data source instead. Image cells (a picture column, or a byte[] column
        /// WinForms shows as one) export as empty fields.
        /// <para>A field starting with <c>=</c>, <c>+</c>, <c>-</c>, <c>@</c>, a tab or a carriage return is a formula to
        /// Excel and other spreadsheets, quoted or not, so a cell holding <c>=HYPERLINK(...)</c> runs when the file is
        /// opened. If the cells can hold untrusted text, pass <paramref name="escapeFormulas"/>: such fields get a leading
        /// <c>'</c> (numbers like <c>-5</c> are left alone). It is off by default because it changes the data.</para>
        /// </summary>
        public static void ToCsv(this DataGridView grid, TextWriter writer, bool includeHeaders = true, bool visibleColumnsOnly = true, char delimiter = ',', bool escapeFormulas = false)
        {
            if (grid is null) throw new ArgumentNullException(nameof(grid));
            if (writer is null) throw new ArgumentNullException(nameof(writer));
            ValidateDelimiter(delimiter);
            var columns = grid.Columns.Cast<DataGridViewColumn>()
                .Where(c => !visibleColumnsOnly || c.Visible)
                .OrderBy(c => c.DisplayIndex).ToList();
            string sep = delimiter.ToString();
            // One empty field alone on a line is written "": a blank line is skipped by CSV readers, so an empty cell in a
            // one-column grid lost its row (and an empty header made the first row the header).
            string Line(IEnumerable<string> fields)
            {
                string line = string.Join(sep, fields);
                return (line.Length == 0 && columns.Count == 1 ? "\"\"" : line) + "\r\n";
            }
            if (includeHeaders)
                writer.Write(Line(columns.Select(c => CsvField(HeaderText(c), delimiter, escapeFormulas))));
            foreach (DataGridViewRow row in grid.Rows)
            {
                if (row.IsNewRow) continue;
                writer.Write(Line(columns.Select(c => CsvField(Text(row.Cells[c.Index]), delimiter, escapeFormulas))));
            }
        }

        /// <summary>The grid as a CSV string. See <see cref="ToCsv(DataGridView, TextWriter, bool, bool, char, bool)"/>.</summary>
        public static string ToCsv(this DataGridView grid, bool includeHeaders = true, bool visibleColumnsOnly = true, char delimiter = ',', bool escapeFormulas = false)
        {
            using var sw = new StringWriter();
            grid.ToCsv(sw, includeHeaders, visibleColumnsOnly, delimiter, escapeFormulas);
            return sw.ToString();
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

        /// <summary>
        /// Saves the grid as CSV (see <see cref="ToCsv(DataGridView, TextWriter, bool, bool, char, bool)"/>); UTF-8 with a
        /// byte-order mark by default, so Excel detects the encoding. The file is written beside the target and moved over
        /// it at the end, so a failure partway (a throwing CellFormatting handler, a full disk) leaves any previous file
        /// as it was. A symbolic link is followed (the file it names is replaced, the link kept); a device such as NUL or
        /// an alternate data stream is written directly.
        /// </summary>
        public static void SaveCsv(this DataGridView grid, string path, Encoding? encoding = null, bool includeHeaders = true, char delimiter = ',', bool escapeFormulas = false)
        {
            if (grid is null) throw new ArgumentNullException(nameof(grid));
            if (path is null) throw new ArgumentNullException(nameof(path));
            ValidateDelimiter(delimiter);
            Encoding enc = encoding ?? new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
            string full = Path.GetFullPath(path);
            // A device (NUL) or an alternate data stream cannot take a file moved over it: the temp file beside it failed
            // (FileNotFoundException, "The parameter is incorrect"). Those are written directly.
            if (full.StartsWith(@"\\.\", StringComparison.Ordinal) || Path.GetFileName(full).IndexOf(':') >= 0)
            {
                using var direct = new StreamWriter(full, false, enc);
                grid.ToCsv(direct, includeHeaders, true, delimiter, escapeFormulas);
                return;
            }
            // A symbolic link was replaced by a plain file and the file it named kept the old data: the move goes over the
            // link's final target instead.
            var info = new FileInfo(full);
            if (info.LinkTarget is not null)
                full = info.ResolveLinkTarget(returnFinalTarget: true) is { Exists: true } target ? target.FullName : LinkChain(full);
            // The temp file sits beside the target; its name is shortened when the target's plus the 13-character suffix
            // would pass the 255-character file-name limit (an IOException for names a direct write handles).
            string suffix = "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            string name = Path.GetFileName(full);
            string temp = name.Length + suffix.Length <= 255 ? full + suffix : Path.Combine(Path.GetDirectoryName(full)!, "~csv" + suffix);
            try
            {
                using (var writer = new StreamWriter(temp, false, enc))
                    grid.ToCsv(writer, includeHeaders, true, delimiter, escapeFormulas);
                File.Move(temp, full, overwrite: true);
            }
            catch
            {
                try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                throw;
            }
        }

        // A surrogate delimiter was written as U+FFFD by every encoder, so no reader could split the fields again.
        private static void ValidateDelimiter(char delimiter)
        {
            if (delimiter == '"' || delimiter == '\r' || delimiter == '\n' || char.IsSurrogate(delimiter))
                throw new ArgumentException("Invalid delimiter.", nameof(delimiter));
        }

        // An image cell's formatted value is a Bitmap, decoded afresh (and never disposed) on every read, whose text is just
        // "System.Drawing.Bitmap": such a cell exports as an empty field without being read.
        // A cell that cannot be formatted (a combo value missing from its Items) raised DataError, and with no handler the
        // grid showed its modal error dialog, once per cell: an export blocked until someone closed it, then wrote some
        // other text. The read is made with a handler attached, and such a cell exports its value's text.
        private static string Text(DataGridViewCell cell)
        {
            if (cell is DataGridViewImageCell) return string.Empty;
            object? value;
            DataGridView? grid = cell.DataGridView;
            if (grid is null) value = cell.FormattedValue;
            else
            {
                bool failed = false;
                DataGridViewDataErrorEventHandler handler = (s, e) => { failed = true; e.ThrowException = false; };
                grid.DataError += handler;
                try { value = cell.FormattedValue; }
                finally { grid.DataError -= handler; }
                if (failed) return Convert.ToString(cell.Value, CultureInfo.CurrentCulture) ?? string.Empty;
            }
            return value is Image ? string.Empty : value?.ToString() ?? string.Empty;
        }

        // HeaderText is empty for a header whose value is not a string (HeaderCell.Value = 42), which the grid shows as "42".
        private static string HeaderText(DataGridViewColumn column) =>
            column.HeaderCell.Value is null or string ? column.HeaderText : Text(column.HeaderCell);

        private static string CsvField(string value, char delimiter, bool escapeFormulas)
        {
            if (escapeFormulas && value.Length > 0 && "=+-@\t\r".IndexOf(value[0]) >= 0 && !IsSignedNumber(value))
                value = "'" + value;
            bool quote = value.IndexOf(delimiter) >= 0 || value.IndexOf('"') >= 0 || value.IndexOf('\r') >= 0 || value.IndexOf('\n') >= 0
                || (value.Length > 0 && (char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[value.Length - 1])));
            return quote ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
        }

        // A finite number with a leading sign, the one formula-looking field left alone. NumberStyles.Float let through a
        // leading tab or CR, and TryParse accepts "-Infinity", "-NaN", "-∞" and an overflowing "-1e400" (as ±∞), all of
        // which reached the spreadsheet unescaped.
        private static bool IsSignedNumber(string value)
        {
            if (value[0] != '-' && value[0] != '+') return false;
            const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
            return (double.TryParse(value, style, CultureInfo.InvariantCulture, out double v) || double.TryParse(value, style, CultureInfo.CurrentCulture, out v))
                && !double.IsNaN(v) && !double.IsInfinity(v);
        }

        private static string TsvField(string value)
            => value.IndexOf('\t') >= 0 || value.IndexOf('\n') >= 0 || value.IndexOf('\r') >= 0 || value.IndexOf('"') >= 0
                ? "\"" + value.Replace("\"", "\"\"") + "\""
                : value;
    }
}
