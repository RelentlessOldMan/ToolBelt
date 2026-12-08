// ToolBelt drop-in — fully self-contained (BCL only).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace ToolBelt.Documents
{
    /// <summary>A standard PDF base-14 font (no embedding required).</summary>
    public enum PdfFont
    {
        /// <summary>Monospace; every glyph is 600/1000 em wide.</summary>
        Courier,
        /// <summary>Proportional sans-serif.</summary>
        Helvetica,
        /// <summary>Bold proportional sans-serif.</summary>
        HelveticaBold,
        /// <summary>Proportional serif.</summary>
        TimesRoman,
    }

    /// <summary>A standard page size in PDF points (1/72 inch).</summary>
    public enum PdfPageSize
    {
        /// <summary>US Letter, 612 × 792 pt.</summary>
        Letter,
        /// <summary>ISO A4, 595 × 842 pt.</summary>
        A4,
    }

    /// <summary>
    /// A dependency-free PDF writer for reports: wrapped text and headings flowing across auto-paginated pages in the
    /// standard base-14 fonts (no embedding), bordered tables whose header row repeats on each page, raster images (PNG or
    /// raw RGBA, with transparency), a bookmark outline built from headings, optional "Page X of Y" footers and document
    /// title/author. Text is measured with the real base-14 advance widths, so wrapping is exact in every font. Characters
    /// outside Windows-1252 are written as '?' (one per character, so an emoji is one '?'), as are control characters;
    /// a tab is a space. Every byte is spec-conformant (validated by the tests' own parser). The whole document is held
    /// in memory and returned as one array, so it is limited to under 2 GB (a .NET array).
    /// </summary>
    public sealed class PdfWriter
    {
        private sealed class Page
        {
            public readonly StringBuilder Content = new StringBuilder();
            public readonly SortedSet<int> Images = new SortedSet<int>();
        }

        private sealed class PdfImage
        {
            public int Width, Height;
            public byte[] Rgb = Array.Empty<byte>();
            public byte[]? Alpha;
        }

        private readonly double _pageWidth, _pageHeight, _margin, _fontSize, _leading;
        private readonly PdfFont _font;
        private readonly List<Page> _pages = new List<Page>();
        private readonly List<PdfImage> _images = new List<PdfImage>();
        private readonly List<(string Title, int Level, int Page, double Y)> _outline = new List<(string, int, int, double)>();
        private Page _current = null!;
        private double _y;                                                    // top of the free space on the current page

        /// <summary>Creates a writer with a page size, uniform margin, base font and body font size.</summary>
        public PdfWriter(PdfPageSize pageSize = PdfPageSize.Letter, double margin = 54, PdfFont font = PdfFont.Courier, double fontSize = 11)
        {
            // Undefined values were built as Letter and Courier.
            if (pageSize != PdfPageSize.Letter && pageSize != PdfPageSize.A4) throw new ArgumentOutOfRangeException(nameof(pageSize), pageSize, "Unknown page size.");
            if (font < PdfFont.Courier || font > PdfFont.TimesRoman) throw new ArgumentOutOfRangeException(nameof(font), font, "Unknown font.");
            if (!(margin >= 0) || double.IsInfinity(margin)) throw new ArgumentOutOfRangeException(nameof(margin), margin, "Margin must be finite and non-negative.");
            // Bounded: Num writes a size of 1e300 as 301 digits, and a heading of 1.5·MaxValue overflowed to ∞.
            // At least 0.000001, so the sizes derived from it (0.9 of it for code and tables) stay writable.
            if (!(fontSize >= 1e-6) || fontSize > MaxFontSize) throw new ArgumentOutOfRangeException(nameof(fontSize), fontSize, "Font size must be at least 0.000001 and at most 10,000 points.");
            (_pageWidth, _pageHeight) = pageSize == PdfPageSize.A4 ? (595.0, 842.0) : (612.0, 792.0);
            if (margin * 2 >= _pageWidth || margin * 2 >= _pageHeight)
                throw new ArgumentOutOfRangeException(nameof(margin), margin, "Margins leave no room for content.");
            _margin = margin;
            _font = font;
            _fontSize = fontSize;
            _leading = fontSize * 1.35;
            NewPage();
        }

        /// <summary>Document title (shown by viewers in the title bar and properties).</summary>
        public string? Title { get; set; }

        public string? Author { get; set; }

        /// <summary>
        /// Stamp "Page X of Y" at the bottom of every page. When the bottom margin is too small to hold the label below the
        /// text, the page body stops above it. Set it before adding content; changing it afterwards throws
        /// <see cref="InvalidOperationException"/>.
        /// </summary>
        public bool PageNumbers
        {
            get => _pageNumbers;
            set
            {
                // Content already placed can't be moved off the label: at a 10 pt margin the last line's baseline was at
                // 13.65 and the label's at 12, drawn over it.
                // A bare NewPage draws nothing, so it doesn't count (it threw after one).
                if (value != _pageNumbers && (_y < _pageHeight - _margin || _pages.Exists(p => p.Content.Length > 0 || p.Images.Count > 0)))
                    throw new InvalidOperationException("PageNumbers must be set before content is added.");
                _pageNumbers = value;
            }
        }

        private bool _pageNumbers;

        // The label's baseline, and the most it can reach above it: its size only shrinks from this for a longer label.
        private double FooterBaseline => Math.Max(12, _margin / 2);
        private double FooterTop => FooterBaseline + Math.Min(Math.Max(6, _fontSize * 0.75), 0.9 * _pageWidth / Measure("Page 1 of 1", 1));

        // The lowest a box may reach, or a line of text of the given size have its baseline, so its descenders clear the
        // page-number label; the margin when there is none.
        private double Bottom(double size) => _pageNumbers ? Math.Max(_margin, FooterTop + 0.25 * size) : _margin;

        /// <summary>Number of pages so far.</summary>
        public int PageCount => _pages.Count;

        private double UsableWidth => _pageWidth - 2 * _margin;

        /// <summary>
        /// The largest font size whose line fits on an empty page: its baseline at least one size below the top margin and
        /// no lower than the bottom margin (or, with <see cref="PageNumbers"/>, clear of the page-number label). A larger
        /// line still goes on a page of its own but reaches past the bottom.
        /// </summary>
        public double MaxLineSize
        {
            get
            {
                // A line fits when top - size >= Bottom(size), and Bottom grows by a quarter of the size with page numbers.
                double top = _pageHeight - _margin, fit = top - _margin;
                return Math.Max(0, _pageNumbers ? Math.Min(fit, (top - FooterTop) / 1.25) : fit);
            }
        }

        /// <summary>Starts a fresh page; subsequent content begins at the top margin.</summary>
        public PdfWriter NewPage()
        {
            _current = new Page();
            _pages.Add(_current);
            _y = _pageHeight - _margin;
            return this;
        }

        /// <summary>
        /// Adds a bold heading (≈1.5× body size by default) and, when <paramref name="bookmark"/>, an entry in the PDF
        /// outline at <paramref name="level"/> (1 = top). A heading near the bottom of a page moves to the next page so it
        /// isn't separated from what follows.
        /// </summary>
        public PdfWriter Heading(string text, double? size = null, int level = 1, bool bookmark = true)
        {
            if (text is null) throw new ArgumentNullException(nameof(text));
            if (level < 1) throw new ArgumentOutOfRangeException(nameof(level), level, "Level must be at least 1.");
            double s = RequireSize(size ?? _fontSize * 1.5, nameof(size));
            if (_y - s - 3 * _leading < Bottom(s) && !AtTop) NewPage();
            if (bookmark) _outline.Add((text, level, _pages.Count - 1, _y));
            WriteWrapped(text, s, bold: true, indent: 0);
            _y -= s * 0.5;
            return this;
        }

        /// <summary>Adds a paragraph of body text (wrapped, auto-paginated), then half a line of space.</summary>
        public PdfWriter Paragraph(string text, bool bold = false)
        {
            if (text is null) throw new ArgumentNullException(nameof(text));
            WriteWrapped(text, _fontSize, bold, indent: 0);
            _y -= _leading * 0.5;
            return this;
        }

        /// <summary>Adds each string as its own wrapped line (no inter-line gap) — handy for tabular/log output.</summary>
        public PdfWriter Lines(IEnumerable<string> lines)
        {
            if (lines is null) throw new ArgumentNullException(nameof(lines));
            foreach (var line in lines) WriteWrapped(line ?? "", _fontSize, false, 0);
            return this;
        }

        /// <summary>A bulleted list; continuation lines hang under the text, not the bullet.</summary>
        public PdfWriter BulletList(IEnumerable<string> items)
        {
            if (items is null) throw new ArgumentNullException(nameof(items));
            var leveled = new List<(int, string)>();
            foreach (var item in items) leveled.Add((0, item ?? ""));
            return BulletList(leveled);
        }

        /// <summary>A nested bulleted list: each level (0 = outermost) indents further and alternates • and –.</summary>
        public PdfWriter BulletList(IEnumerable<(int Level, string Text)> items)
        {
            if (items is null) throw new ArgumentNullException(nameof(items));
            double bulletWidth = Measure("•  ", _fontSize, false), step = _fontSize * 1.6;
            // Checked in full first: a bad level part-way through left the earlier items on the page.
            var all = new List<(int Level, string Text)>();
            foreach (var item in items)
            {
                if (item.Level < 0) throw new ArgumentOutOfRangeException(nameof(items), item.Level, "List levels must not be negative.");
                all.Add(item);
            }
            foreach (var (level, text) in all)
            {
                // The bullet and any one character of the text stay inside the margins (a wrapped line holds at least
                // one): at large sizes the nested indent plus the bullet was wider than the line, so the text started past
                // the right margin (Courier 150, level 1: "B" at x = 564 of a 558 margin) and ran off the page. The
                // nesting gives way first, then the bullet's gap.
                string t = text ?? "";
                string bullet = level % 2 == 0 ? "•" : "–";
                double room = 0;
                for (int i = 0; i < t.Length; i += IsPairStart(t, i) ? 2 : 1)
                    room = Math.Max(room, Measure(t.Substring(i, IsPairStart(t, i) ? 2 : 1), _fontSize, false));
                double glyph = Measure(bullet, _fontSize, false);
                double offset = Math.Max(0, Math.Min(Math.Min(level * step, UsableWidth / 2), UsableWidth - bulletWidth - room));
                double indent = Math.Max(offset + glyph, Math.Min(offset + bulletWidth, UsableWidth - room));
                EnsureRoom(_fontSize);
                EmitText(bullet, _margin + offset, _y - _fontSize, _fontSize, false);
                WriteWrapped(t, _fontSize, false, indent);
            }
            _y -= _leading * 0.5;
            return this;
        }

        /// <summary>
        /// A monospace (Courier) block, indented with a grey bar in the margin: line breaks and spacing are kept, long lines
        /// wrap at the text width.
        /// </summary>
        public PdfWriter Code(string text, double? size = null)
        {
            if (text is null) throw new ArgumentNullException(nameof(text));
            double s = RequireSize(size ?? _fontSize * 0.9, nameof(size)), indent = 10;
            int perLine = (int)Math.Max(1, Math.Min(int.MaxValue, Math.Floor((UsableWidth - indent) / (s * 0.6))));
            foreach (var raw in Lines(text.Replace("\t", "    ")))
            {
                for (int start = 0, len; start == 0 || start < raw.Length; start += len)
                {
                    // perLine columns, a surrogate pair taking one (it is drawn as one '?', never split across lines):
                    // counting UTF-16 units wrapped 80 emoji onto two lines where 83 characters fit on one.
                    int end = start;
                    for (int cols = 0; end < raw.Length && cols < perLine; cols++) end += IsPairStart(raw, end) ? 2 : 1;
                    len = end - start;
                    string piece = raw.Length == 0 ? "" : raw.Substring(start, len);
                    // Room for the whole bar, not just the text: the last line's bar ran into the bottom margin.
                    EnsureRoom(s * 1.3);
                    double baseline = _y - s;
                    _current.Content.Append("0.75 g ").Append(Num(_margin)).Append(' ').Append(Num(baseline - s * 0.3)).Append(" 2 ")
                            .Append(Num(s * 1.3)).Append(" re f 0 g\n");
                    EmitText(piece, _margin + indent, baseline, s, "F3");
                    _y -= s * 1.3;
                    if (raw.Length == 0) break;
                }
            }
            _y -= _leading * 0.5;
            return this;
        }

        /// <summary>Adds vertical space of <paramref name="points"/> PDF points.</summary>
        public PdfWriter Space(double points)
        {
            if (!(points >= 0) || double.IsInfinity(points)) throw new ArgumentOutOfRangeException(nameof(points), points, "Space must be finite and non-negative.");
            _y -= points;
            if (_y - _fontSize < Bottom(_fontSize) && !AtTop) NewPage();
            return this;
        }

        /// <summary>
        /// A bordered table with a shaded bold header row that repeats at the top of each page the table continues on.
        /// Columns are sized to their content (shrunk proportionally if too wide) unless <paramref name="columnWeights"/>
        /// gives relative widths that fill the text width. Cell text wraps; a row moves to the next page whole when it fits there
        /// (one taller than a page continues on the next, under the repeated header). Each row is padded or truncated to the
        /// header's column count (a null row is empty). A column is never narrower than its widest character; columns that
        /// can't all be that wide go in as consecutive tables of as many as fit, each after a "Columns 1-40 of 90" line.
        /// </summary>
        public PdfWriter Table(IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string>> rows, IReadOnlyList<double>? columnWeights = null, double? fontSize = null)
            => Table(headers, rows, columnWeights, fontSize, null);

        // label: a column group's "Columns a-b of n" line, kept on the page with the group's header and first row.
        private PdfWriter Table(IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string>> rows, IReadOnlyList<double>? columnWeights, double? fontSize, string? label)
        {
            if (headers is null) throw new ArgumentNullException(nameof(headers));
            if (rows is null) throw new ArgumentNullException(nameof(rows));
            int n = headers.Count;
            if (n == 0) throw new ArgumentException("A table needs at least one column.", nameof(headers));
            if (columnWeights != null && (columnWeights.Count != n || HasNonPositive(columnWeights)))
                throw new ArgumentException("Column weights must be positive, one per column.", nameof(columnWeights));
            double size = RequireSize(fontSize ?? _fontSize * 0.9, nameof(fontSize)), lead = size * 1.3, pad = 3;
            var data = new List<string[]>();
            foreach (var r in rows)
            {
                var cells = new string[n];
                for (int c = 0; c < n; c++) cells[c] = r != null && c < r.Count ? r[c] ?? "" : "";
                data.Add(cells);
            }

            var widths = new double[n];
            if (columnWeights != null)
            {
                // Scaled by the largest first, so weights near double.MaxValue can't overflow the sum.
                double max = 0, sum = 0;
                foreach (double w in columnWeights) max = Math.Max(max, w);
                foreach (double w in columnWeights) sum += w / max;
                for (int c = 0; c < n; c++) widths[c] = UsableWidth * (columnWeights[c] / max) / sum;
            }
            else
            {
                for (int c = 0; c < n; c++)
                {
                    // A multi-line cell is as wide as its widest line, not all its lines end to end.
                    double w = 0;
                    foreach (string line in Lines(headers[c] ?? "")) w = Math.Max(w, Measure(line, size, true));
                    foreach (var cells in data)
                        foreach (string line in Lines(cells[c])) w = Math.Max(w, Measure(line, size, false));
                    // Wrapping takes the padding off again, and (w + 2·pad) − 2·pad can land one ulp below w: a word that
                    // fit was split ('flq' in Helvetica 15.6 printed as "fl", "q"). The column grows until it gives back w.
                    widths[c] = w + 2 * pad;
                    while (widths[c] - 2 * pad < w) widths[c] = NextUp(widths[c]);
                }
                double total = 0;
                foreach (double w in widths) total += w;
                if (total > UsableWidth) for (int c = 0; c < n; c++) widths[c] *= UsableWidth / total;
            }

            // Shrunk or weighted columns had no floor: at 150 columns a cell was 3.36 pt wide with its text starting 3 pt in,
            // so every glyph ran over its neighbours. Each column keeps room for its widest character (text wraps down to
            // one a line) and the others share what is left. Columns that can't all have that go in as consecutive groups
            // that can, each labelled with its columns (refusing them failed ReportBuilder.ToPdf on a 44-column table).
            var least = new double[n];
            double leastSum = 0;
            for (int c = 0; c < n; c++)
            {
                double g = WidestGlyph(headers[c] ?? "", size, true);
                foreach (var cells in data) g = Math.Max(g, WidestGlyph(cells[c], size, false));
                least[c] = g + 2 * pad;
                while (least[c] - 2 * pad < g) least[c] = NextUp(least[c]);
                leastSum += least[c];
            }
            if (n > 1)   // one column is the whole width already; at a font too big for the page its text runs over
            {
                if (leastSum > UsableWidth)
                {
                    for (int from = 0; from < n;)
                    {
                        int to = from + 1;
                        for (double sum = least[from]; to < n && sum + least[to] <= UsableWidth; to++) sum += least[to];
                        var part = new string[to - from];
                        for (int c = from; c < to; c++) part[c - from] = headers[c] ?? "";
                        var partRows = new List<IReadOnlyList<string>>();
                        foreach (var cells in data)
                        {
                            var cut = new string[to - from];
                            Array.Copy(cells, from, cut, 0, to - from);
                            partRows.Add(cut);
                        }
                        double[]? partWeights = null;
                        if (columnWeights != null)
                        {
                            partWeights = new double[to - from];
                            for (int c = from; c < to; c++) partWeights[c - from] = columnWeights[c];
                        }
                        Table(part, partRows, partWeights, size, "Columns " + (from + 1).ToString(CultureInfo.InvariantCulture) + "-"
                              + to.ToString(CultureInfo.InvariantCulture) + " of " + n.ToString(CultureInfo.InvariantCulture));
                        from = to;
                    }
                    return this;
                }
                FloorWidths(widths, least);
            }

            var header = new string[n];
            for (int c = 0; c < n; c++) header[c] = headers[c] ?? "";
            double headerHeight = RowHeight(header, widths, size, lead, pad, true), page = _pageHeight - _margin - Bottom(size);
            // The header repeats on each page the table continues on, unless it would leave no room for a line of a row.
            string[]? repeat = headerHeight + lead + 2 * pad <= page ? header : null;
            // Keep the header with the first row: a header alone at the foot of a page would be orphaned (and squashed).
            double firstRow = data.Count > 0 ? RowHeight(data[0], widths, size, lead, pad, false) : 0;
            // A column group's label goes with them: drawn first, it was left alone at the foot of the page they moved off.
            double labelHeight = label is null ? 0 : Wrap(label, UsableWidth, _fontSize, false).Count * _fontSize * 1.35 + _leading * 0.5;
            if (_y - labelHeight - headerHeight - firstRow < Bottom(size) && !AtTop && labelHeight + headerHeight + firstRow <= page) NewPage();
            if (label != null) Paragraph(label);
            DrawRow(header, widths, size, lead, pad, true, null);
            foreach (var cells in data)
            {
                double h = RowHeight(cells, widths, size, lead, pad, false);
                // A row that would fit on a fresh page moves there whole; only a row taller than that is split.
                if (_y - h < Bottom(size) && !AtTop && h + (repeat != null ? headerHeight : 0) <= page)
                {
                    NewPage();
                    if (repeat != null) DrawRow(repeat, widths, size, lead, pad, true, null);
                }
                DrawRow(cells, widths, size, lead, pad, false, repeat);
            }
            _y -= _leading * 0.6;
            return this;
        }

        /// <summary>Embeds a PNG (8-bit, non-interlaced; any colour type, transparency kept) — see <see cref="Image(int, int, byte[], double?)"/>.</summary>
        public PdfWriter ImagePng(byte[] png, double? widthPoints = null)
        {
            var (w, h, rgba) = DecodePng(png ?? throw new ArgumentNullException(nameof(png)));
            return Image(w, h, rgba, widthPoints);
        }

        /// <summary>
        /// Places an RGBA image (row-major, 4 bytes per pixel) centred on its own line. Width defaults to the pixel width at
        /// 96 dpi, capped to the text width; the image shrinks further if needed to fit a page, and moves to a new page if it
        /// doesn't fit in the space left. Transparency becomes a soft mask.
        /// </summary>
        public PdfWriter Image(int width, int height, byte[] rgba, double? widthPoints = null)
        {
            if (width < 1) throw new ArgumentOutOfRangeException(nameof(width), width, "Image width must be positive.");
            if (height < 1) throw new ArgumentOutOfRangeException(nameof(height), height, "Image height must be positive.");
            if (rgba is null) throw new ArgumentNullException(nameof(rgba));
            if (rgba.Length != (long)width * height * 4) throw new ArgumentException("RGBA buffer length must be width × height × 4.", nameof(rgba));
            double dw = widthPoints ?? Math.Min(width * 0.75, UsableWidth);
            if (!(dw > 0)) throw new ArgumentOutOfRangeException(nameof(widthPoints), widthPoints, "Width must be positive.");
            dw = Math.Min(dw, UsableWidth);
            double dh = dw * height / width, maxH = _pageHeight - _margin - Bottom(0);
            if (dh > maxH) { dw *= maxH / dh; dh = maxH; }
            // A very thin image (1 × 2,000,000 px, or a 1e-9 pt width) would round to a zero, singular matrix: invisible,
            // and some viewers complain. Keep each side at least 0.01 pt.
            dw = Math.Max(dw, 0.01);
            dh = Math.Max(dh, 0.01);
            // Not at the top of a page: an image scaled to the full usable height could round to just past the margin
            // and leave the page it started on blank.
            if (_y - dh < Bottom(0) && !AtTop) NewPage();

            var img = new PdfImage { Width = width, Height = height, Rgb = new byte[width * height * 3] };
            bool anyAlpha = false;
            for (int i = 0, j = 0; i < rgba.Length; i += 4, j += 3)
            {
                img.Rgb[j] = rgba[i]; img.Rgb[j + 1] = rgba[i + 1]; img.Rgb[j + 2] = rgba[i + 2];
                if (rgba[i + 3] != 255) anyAlpha = true;
            }
            if (anyAlpha)
            {
                img.Alpha = new byte[width * height];
                for (int i = 0; i < img.Alpha.Length; i++) img.Alpha[i] = rgba[i * 4 + 3];
            }
            _images.Add(img);
            int index = _images.Count;
            _current.Images.Add(index);
            double x = _margin + (UsableWidth - dw) / 2, y = _y - dh;
            _current.Content.Append("q ").Append(Num(dw)).Append(" 0 0 ").Append(Num(dh)).Append(' ').Append(Num(x)).Append(' ').Append(Num(y))
                    .Append(" cm /Im").Append(index).Append(" Do Q\n");
            _y = y - _leading * 0.5;
            return this;
        }

        /// <summary>A thin horizontal line across the text width.</summary>
        public PdfWriter HorizontalRule()
        {
            EnsureRoom(_leading);
            double y = _y - _leading / 2;
            _current.Content.Append("0.6 G 0.5 w ").Append(Num(_margin)).Append(' ').Append(Num(y)).Append(" m ")
                    .Append(Num(_pageWidth - _margin)).Append(' ').Append(Num(y)).Append(" l S 0 G\n");
            _y -= _leading;
            return this;
        }

        /// <summary>Width of <paramref name="text"/> in points in this writer's font (bold variant if <paramref name="bold"/>).</summary>
        public double Measure(string text, double size, bool bold = false)
        {
            if (text is null) throw new ArgumentNullException(nameof(text));
            RequireSize(size, nameof(size));   // a NaN or negative size measured as NaN or a negative width
            int[]? table = Widths(bold);
            double units = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (IsPairStart(text, i)) i++;                                // a surrogate pair is one '?'
                units += Units(table, text[i]);
            }
            return units / 1000 * size;
        }

        private static double MeasureUnits(int[]? table, string text)
        {
            double units = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (IsPairStart(text, i)) i++;
                units += Units(table, text[i]);
            }
            return units;
        }

        private static int Units(int[]? table, char ch)
        {
            int code = WinAnsi(ch);
            return table == null ? 600 : (code >= 32 && code <= 255 ? table[code - 32] : 556);
        }

        private static bool IsPairStart(string text, int i)
            => char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]);

        // Lines of text split on every line ending: CRLF, LF or a lone CR.
        private static string[] Lines(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

        /// <summary>Serializes the document to PDF bytes.</summary>
        public byte[] Build()
        {
            int pageCount = _pages.Count;
            // Object ids: 1 catalog, 2 pages, 3-5 fonts (body, bold, Courier for code), then images (+ soft masks),
            // pages (+ contents), outline, info.
            int next = 6;
            var imageIds = new int[_images.Count];
            var maskIds = new int[_images.Count];
            for (int i = 0; i < _images.Count; i++)
            {
                imageIds[i] = next++;
                maskIds[i] = _images[i].Alpha != null ? next++ : 0;
            }
            var pageIds = new int[pageCount];
            var contentIds = new int[pageCount];
            for (int i = 0; i < pageCount; i++) { pageIds[i] = next++; contentIds[i] = next++; }
            int outlineRoot = _outline.Count > 0 ? next++ : 0;
            var itemIds = new int[_outline.Count];
            for (int i = 0; i < _outline.Count; i++) itemIds[i] = next++;
            int infoId = next++;
            int objectCount = next - 1;
            var offsets = new long[objectCount + 1];

            using var ms = new MemoryStream();
            void Write(string s) { var b = Latin1.GetBytes(s); ms.Write(b, 0, b.Length); }
            void Begin(int id) { offsets[id] = ms.Length; Write(id.ToString(CultureInfo.InvariantCulture) + " 0 obj\n"); }
            void Stream(int id, string dict, byte[] bytes)
            {
                Begin(id);
                Write("<< " + dict + " /Length " + bytes.Length.ToString(CultureInfo.InvariantCulture) + " >>\nstream\n");
                ms.Write(bytes, 0, bytes.Length);
                Write("\nendstream\nendobj\n");
            }

            Write("%PDF-1.4\n");
            ms.WriteByte((byte)'%'); ms.WriteByte(0xE2); ms.WriteByte(0xE3); ms.WriteByte(0xCF); ms.WriteByte(0xD3); ms.WriteByte((byte)'\n');

            Begin(1);
            Write("<< /Type /Catalog /Pages 2 0 R" + (outlineRoot > 0 ? $" /Outlines {outlineRoot} 0 R /PageMode /UseOutlines" : "") + " >>\nendobj\n");

            Begin(2);
            var kids = new StringBuilder();
            for (int i = 0; i < pageCount; i++) kids.Append(i > 0 ? " " : "").Append(pageIds[i]).Append(" 0 R");
            Write($"<< /Type /Pages /Kids [{kids}] /Count {pageCount} >>\nendobj\n");

            Begin(3);
            Write($"<< /Type /Font /Subtype /Type1 /BaseFont /{BaseFontName(_font, false)} /Encoding /WinAnsiEncoding >>\nendobj\n");
            Begin(4);
            Write($"<< /Type /Font /Subtype /Type1 /BaseFont /{BaseFontName(_font, true)} /Encoding /WinAnsiEncoding >>\nendobj\n");
            Begin(5);
            Write("<< /Type /Font /Subtype /Type1 /BaseFont /Courier /Encoding /WinAnsiEncoding >>\nendobj\n");

            for (int i = 0; i < _images.Count; i++)
            {
                var img = _images[i];
                string common = $"/Type /XObject /Subtype /Image /Width {img.Width} /Height {img.Height} /BitsPerComponent 8 /Filter /FlateDecode";
                Stream(imageIds[i], common + " /ColorSpace /DeviceRGB" + (maskIds[i] > 0 ? $" /SMask {maskIds[i]} 0 R" : ""), Zlib(img.Rgb));
                if (maskIds[i] > 0) Stream(maskIds[i], common + " /ColorSpace /DeviceGray", Zlib(img.Alpha!));
            }

            for (int i = 0; i < pageCount; i++)
            {
                var page = _pages[i];
                var xobjects = new StringBuilder();
                foreach (int im in page.Images) xobjects.Append("/Im").Append(im).Append(' ').Append(imageIds[im - 1]).Append(" 0 R ");
                Begin(pageIds[i]);
                Write($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {Num(_pageWidth)} {Num(_pageHeight)}] /Resources << /Font << /F1 3 0 R /F2 4 0 R /F3 5 0 R >>"
                    + (xobjects.Length > 0 ? " /XObject << " + xobjects + ">>" : "") + $" >> /Contents {contentIds[i]} 0 R >>\nendobj\n");
                string content = page.Content.ToString();
                if (PageNumbers)
                {
                    string label = "Page " + (i + 1).ToString(CultureInfo.InvariantCulture) + " of " + pageCount.ToString(CultureInfo.InvariantCulture);
                    // Shrunk to fit the page: at a large font size the label was centred far off both edges.
                    double size = Math.Min(Math.Max(6, _fontSize * 0.75), 0.9 * _pageWidth / Measure(label, 1));
                    content += "0.4 g BT /F1 " + Num(size) + " Tf " + Num((_pageWidth - Measure(label, size)) / 2) + " " + Num(FooterBaseline)
                               + " Td (" + Escape(label) + ") Tj ET 0 g\n";
                }
                Stream(contentIds[i], "", Latin1.GetBytes(content));
            }

            if (outlineRoot > 0) WriteOutline(Write, Begin, outlineRoot, itemIds, pageIds);

            Begin(infoId);
            Write("<< /Producer " + TextString("ToolBelt PdfWriter") + (Title != null ? " /Title " + TextString(Title) : "")
                  + (Author != null ? " /Author " + TextString(Author) : "") + " >>\nendobj\n");

            long xref = ms.Length;
            Write($"xref\n0 {objectCount + 1}\n0000000000 65535 f \n");
            for (int id = 1; id <= objectCount; id++) Write(offsets[id].ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
            Write($"trailer\n<< /Size {objectCount + 1} /Root 1 0 R /Info {infoId} 0 R >>\nstartxref\n{xref}\n%%EOF\n");
            return ms.ToArray();
        }

        /// <summary>Writes the PDF to a file.</summary>
        public void Save(string path)
        {
            if (path is null) throw new ArgumentNullException(nameof(path));
            byte[] bytes = Build();
            // Written beside the target, then moved over it: a full disk or a crash part-way left a truncated file where
            // the previous good one had been.
            string full = Path.GetFullPath(path);
            // A short name of its own: the target's name plus a suffix failed for a legal name near 255 characters.
            string temp = Path.Combine(Path.GetDirectoryName(full) ?? "", ".tb-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp");
            try
            {
                using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }
                // A reader holding the old file (a viewer, File.ReadAllBytes) made the replace fail at once; it gets about
                // half a second to let go.
                using (var never = new System.Threading.ManualResetEventSlim(false))
                    for (int attempt = 0; ; attempt++)
                    {
                        try
                        {
                            if (File.Exists(full)) File.Replace(temp, full, null);
                            else File.Move(temp, full);
                            break;
                        }
                        catch (IOException) when (attempt < 10 && File.Exists(temp))
                        {
                            never.Wait(50);
                        }
                    }
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            }
        }

        // ---------- outline ----------

        private void WriteOutline(Action<string> write, Action<int> begin, int rootId, int[] ids, int[] pageIds)
        {
            int n = _outline.Count;
            var parent = new int[n];                                          // index of parent item, −1 = root
            var stack = new List<int>();
            for (int i = 0; i < n; i++)
            {
                while (stack.Count > 0 && _outline[stack[stack.Count - 1]].Level >= _outline[i].Level) stack.RemoveAt(stack.Count - 1);
                parent[i] = stack.Count > 0 ? stack[stack.Count - 1] : -1;
                stack.Add(i);
            }
            // Children lists, sibling positions and descendant counts in linear time (a parent precedes its children).
            var children = new List<int>[n + 1];                              // [n] holds the top level
            for (int i = 0; i <= n; i++) children[i] = new List<int>();
            var pos = new int[n];
            for (int i = 0; i < n; i++)
            {
                var list = children[parent[i] < 0 ? n : parent[i]];
                pos[i] = list.Count;
                list.Add(i);
            }
            var descendants = new int[n];
            for (int i = n - 1; i >= 0; i--) if (parent[i] >= 0) descendants[parent[i]] += 1 + descendants[i];
            var top = children[n];
            begin(rootId);
            write($"<< /Type /Outlines /First {ids[top[0]]} 0 R /Last {ids[top[top.Count - 1]]} 0 R /Count {n} >>\nendobj\n");
            for (int i = 0; i < n; i++)
            {
                var siblings = children[parent[i] < 0 ? n : parent[i]];
                var kids = children[i];
                var (title, _, page, y) = _outline[i];
                var sb = new StringBuilder("<< /Title ").Append(TextString(title))
                    .Append(" /Parent ").Append(parent[i] < 0 ? rootId : ids[parent[i]]).Append(" 0 R");
                if (pos[i] > 0) sb.Append(" /Prev ").Append(ids[siblings[pos[i] - 1]]).Append(" 0 R");
                if (pos[i] < siblings.Count - 1) sb.Append(" /Next ").Append(ids[siblings[pos[i] + 1]]).Append(" 0 R");
                if (kids.Count > 0)
                    sb.Append(" /First ").Append(ids[kids[0]]).Append(" 0 R /Last ").Append(ids[kids[kids.Count - 1]]).Append(" 0 R /Count ").Append(descendants[i]);
                sb.Append(" /Dest [").Append(pageIds[page]).Append(" 0 R /XYZ 0 ").Append(Num(y)).Append(" null] >>\nendobj\n");
                begin(ids[i]);
                write(sb.ToString());
            }
        }

        // ---------- text ----------

        private void WriteWrapped(string text, double size, bool bold, double indent)
        {
            double width = UsableWidth - indent;
            foreach (var raw in Lines(text))
                foreach (var line in Wrap(raw, width, size, bold))
                {
                    EnsureRoom(size);
                    EmitText(line, _margin + indent, _y - size, size, bold);
                    _y -= size * 1.35;
                }
        }

        // A line taller than the whole page still goes on a fresh page, not after a run of blank ones (each line of a
        // 1,000-point heading on a Letter page started another empty page).
        private void EnsureRoom(double size)
        {
            if (_y - size < Bottom(size) && !AtTop) NewPage();
        }

        // Nothing placed on the page yet: _y starts at the top and only goes down. A 1-point slack let an element follow
        // a line under a point tall (a 0.4-point paragraph) as if the page were empty, and end up to a point past the bottom.
        private bool AtTop => _y >= _pageHeight - _margin;

        private void EmitText(string text, double x, double baseline, double size, bool bold) => EmitText(text, x, baseline, size, bold ? "F2" : "F1");

        private void EmitText(string text, double x, double baseline, double size, string font)
        {
            // The size keeps its small digits: Num wrote a 0.0001-point size as "0 Tf".
            _current.Content.Append("BT /").Append(font).Append(' ').Append(size.ToString("0.############", CultureInfo.InvariantCulture)).Append(" Tf ")
                    .Append(Num(x)).Append(' ').Append(Num(baseline)).Append(" Td (").Append(Escape(text)).Append(") Tj ET\n");
        }

        private List<string> Wrap(string text, double width, double size, bool bold)
        {
            var lines = new List<string>();
            if (text.Length == 0) { lines.Add(""); return lines; }
            // A tab shows as a space, so it is a place to break too: words separated by tabs were split mid-word.
            text = text.Replace('\t', ' ');
            // Leading spaces are kept (indented Lines output, aligned columns): they start the first line.
            int lead = 0;
            while (lead < text.Length && text[lead] == ' ') lead++;
            int[]? table = Widths(bold);
            // The line's width is kept as a running sum of font units (integers, so exact): measuring the whole candidate
            // line for every word made a long paragraph quadratic.
            double space = Units(table, ' ');
            string rest = text.Substring(lead);
            // The indent never pushes the first word past the right margin: it shrinks to what fits beside that word (or,
            // for a word wider than the line, beside its first piece). It was added unchecked, so the line ran off the page.
            string first = rest.Split(' ')[0];
            double firstUnits = MeasureUnits(table, first);
            if (firstUnits / 1000 * size > width && first.Length > 0)
                firstUnits = MeasureUnits(table, first.Substring(0, IsPairStart(first, 0) ? 2 : 1));
            int indent = lead;
            while (indent > 0 && (indent * space + firstUnits) / 1000 * size > width) indent--;
            var line = new StringBuilder(text, 0, indent, text.Length);
            bool started = false;   // the line holds a word (not just the indent)
            double lineUnits = indent * space;
            foreach (var word in rest.Split(' '))
            {
                string w = word;
                // A word wider than the line is hard-split, in one pass over its characters (re-measuring the remaining
                // tail for every piece made a long unbroken string, such as a base-64 blob, quadratic). The first piece of
                // the first word keeps the indent.
                if (Measure(w, size, bold) > width && w.Length > 1)
                {
                    if (started) { lines.Add(line.ToString()); line.Clear(); lineUnits = 0; }
                    started = false;
                    int start = 0;
                    while (true)
                    {
                        double units = lineUnits;
                        int end = start;
                        while (end < w.Length)
                        {
                            int step = IsPairStart(w, end) ? 2 : 1;
                            double next = units + Units(table, w[end + step - 1]);
                            if (end > start && next / 1000 * size > width) break;
                            units = next;
                            end += step;
                        }
                        if (end >= w.Length) { w = w.Substring(start); break; }  // the rest fits: it ends up on the line
                        lines.Add(line.Append(w, start, end - start).ToString());
                        line.Clear();
                        lineUnits = 0;
                        start = end;
                    }
                }
                double wUnits = MeasureUnits(table, w);
                // An empty word is a second (third, ...) space of a run. At the start of a continuation line it is dropped,
                // and where it does not fit it ends the line: the run used to start the next line, so that line began a
                // space or more right of the margin, and trailing spaces added a near-blank line.
                if (!started) { if (w.Length == 0 && lines.Count > 0) continue; line.Append(w); lineUnits += wUnits; }
                else if ((lineUnits + space + wUnits) / 1000 * size <= width) { line.Append(' ').Append(w); lineUnits += space + wUnits; }
                else if (w.Length == 0) { lines.Add(line.ToString()); line.Clear(); lineUnits = 0; started = false; continue; }
                else { lines.Add(line.ToString()); line.Clear(); line.Append(w); lineUnits = wUnits; }
                started = true;
            }
            if (line.Length > 0) lines.Add(line.ToString());
            return lines;
        }

        private double RowHeight(string[] cells, double[] widths, double size, double lead, double pad, bool bold)
        {
            int maxLines = 1;
            for (int c = 0; c < cells.Length; c++) maxLines = Math.Max(maxLines, CellLines(cells[c], widths[c], size, pad, bold).Count);
            return maxLines * lead + 2 * pad;
        }

        private static double NextUp(double x) => x == 0 ? double.Epsilon : BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(x) + 1);

        private double WidestGlyph(string text, double size, bool bold)
        {
            double w = 0;
            for (int i = 0; i < text.Length; i += IsPairStart(text, i) ? 2 : 1)
                if (text[i] != '\r' && text[i] != '\n') w = Math.Max(w, Measure(text.Substring(i, IsPairStart(text, i) ? 2 : 1), size, bold));
            return w;
        }

        // Raises each column below its least width to it and scales the others down to keep the total, repeating while
        // that pushes another below its own.
        private static void FloorWidths(double[] widths, double[] least)
        {
            int n = widths.Length;
            var pinned = new bool[n];
            double total = 0;
            foreach (double w in widths) total += w;
            while (true)
            {
                double pinnedSum = 0, freeSum = 0;
                for (int c = 0; c < n; c++)
                    if (pinned[c]) pinnedSum += least[c]; else freeSum += widths[c];
                double scale = freeSum > 0 ? Math.Max(0, total - pinnedSum) / freeSum : 0;
                bool more = false;
                for (int c = 0; c < n; c++)
                    if (!pinned[c] && widths[c] * scale < least[c]) { pinned[c] = true; more = true; }
                if (more) continue;
                for (int c = 0; c < n; c++) widths[c] = pinned[c] ? least[c] : widths[c] * scale;
                return;
            }
        }

        private List<string> CellLines(string text, double width, double size, double pad, bool bold)
        {
            var lines = new List<string>();
            foreach (var raw in Lines(text)) lines.AddRange(Wrap(raw, Math.Max(1, width - 2 * pad), size, bold));
            return lines;
        }

        // Draws a row; one too tall for the space left continues on the next page (after the repeated header, if any),
        // so no cell text is lost.
        private void DrawRow(string[] cells, double[] widths, double size, double lead, double pad, bool isHeader, string[]? repeatHeader)
        {
            var lines = new List<string>[cells.Length];
            int total = 1;
            for (int c = 0; c < cells.Length; c++)
            {
                lines[c] = CellLines(cells[c], widths[c], size, pad, isHeader);
                total = Math.Max(total, lines[c].Count);
            }
            for (int done = 0; ;)
            {
                int fit = (int)Math.Max(0, Math.Min(int.MaxValue, Math.Floor((_y - Bottom(size) - 2 * pad) / lead + 1e-9)));
                bool atTop = _y >= _pageHeight - _margin - 1;
                if (fit == 0 && !atTop)
                {
                    NewPage();
                    if (repeatHeader != null) DrawRow(repeatHeader, widths, size, lead, pad, true, null);
                    continue;
                }
                int take = Math.Min(total - done, Math.Max(1, fit));      // at least one line, even if the font outgrows the page
                DrawRowSlice(lines, widths, size, lead, pad, isHeader, done, take);
                done += take;
                if (done >= total) return;
                NewPage();
                if (repeatHeader != null) DrawRow(repeatHeader, widths, size, lead, pad, true, null);
            }
        }

        private void DrawRowSlice(List<string>[] lines, double[] widths, double size, double lead, double pad, bool isHeader, int first, int count)
        {
            double h = count * lead + 2 * pad;
            double top = _y, bottom = Math.Max(Bottom(0), top - h), x = _margin;
            var sb = _current.Content;
            if (isHeader)
            {
                double total = 0;
                foreach (double w in widths) total += w;
                sb.Append("0.9 g ").Append(Num(x)).Append(' ').Append(Num(bottom)).Append(' ').Append(Num(total)).Append(' ').Append(Num(top - bottom)).Append(" re f 0 g\n");
            }
            sb.Append("0.5 w 0.5 G\n");
            for (int c = 0; c < lines.Length; c++)
            {
                sb.Append(Num(x)).Append(' ').Append(Num(bottom)).Append(' ').Append(Num(widths[c])).Append(' ').Append(Num(top - bottom)).Append(" re S\n");
                double baseline = top - pad - size * 0.8;
                for (int i = first; i < first + count && i < lines[c].Count; i++)
                {
                    if (baseline < bottom + 1) break;                         // only a font taller than the page clips
                    EmitText(lines[c][i], x + pad, baseline, size, isHeader);
                    baseline -= lead;
                }
                x += widths[c];
            }
            sb.Append("0 G\n");
            _y = bottom;
        }

        private static double RequireSize(double size, string name)
        {
            if (!(size >= MinFontSize) || size > MaxFontSize) throw new ArgumentOutOfRangeException(name, size, "Size must be at least 0.0000001 and at most 10,000 points.");
            return size;
        }

        private const double MaxFontSize = 10000;

        // The smallest size the content stream writes with six significant digits (12 decimals; PDF numbers have no exponent): a
        // 1e-11-point size passed validation, laid out at 1e-11 and was written as "0 Tf".
        private const double MinFontSize = 1e-7;

        private static bool HasNonPositive(IReadOnlyList<double> values)
        {
            foreach (double v in values) if (!(v > 0) || double.IsInfinity(v)) return true;
            return false;
        }

        // ---------- encoding ----------

        // Windows-1252 code for a character (what /WinAnsiEncoding means), or '?' if it has none. A tab is a space; other
        // control characters and DEL (which WinAnsiEncoding would show as a bullet) are '?'.
        private static int WinAnsi(char ch)
        {
            if (ch == '\t') return ' ';
            if (ch < 32 || ch == 127) return '?';
            if (ch < 128 || (ch >= 160 && ch <= 255)) return ch;
            switch (ch)
            {
                case '€': return 0x80; case '‚': return 0x82; case 'ƒ': return 0x83; case '„': return 0x84; case '…': return 0x85;
                case '†': return 0x86; case '‡': return 0x87; case 'ˆ': return 0x88; case '‰': return 0x89; case 'Š': return 0x8A;
                case '‹': return 0x8B; case 'Œ': return 0x8C; case 'Ž': return 0x8E; case '‘': return 0x91; case '’': return 0x92;
                case '“': return 0x93; case '”': return 0x94; case '•': return 0x95; case '–': return 0x96; case '—': return 0x97;
                case '˜': return 0x98; case '™': return 0x99; case 'š': return 0x9A; case '›': return 0x9B; case 'œ': return 0x9C;
                case 'ž': return 0x9E; case 'Ÿ': return 0x9F;
                default: return '?';
            }
        }

        // A PDF literal string body: escape \ ( ), map to WinAnsi, control characters become '?'.
        private static string Escape(string text)
        {
            var sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                if (IsPairStart(text, i)) i++;                                // a surrogate pair is one '?'
                int code = WinAnsi(text[i]);
                if (code == '\\' || code == '(' || code == ')') sb.Append('\\').Append((char)code);
                else if (code < 32) sb.Append('?');
                else sb.Append((char)code);
            }
            return sb.ToString();
        }

        // A PDF text string for metadata/bookmarks: UTF-16BE with BOM, as hex, so any character survives.
        private static string TextString(string s)
        {
            var sb = new StringBuilder("<FEFF");
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                // A surrogate pair goes through as is; an unpaired half is invalid UTF-16, so it becomes U+FFFD.
                if (char.IsHighSurrogate(ch) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                {
                    sb.Append(((int)ch).ToString("X4", CultureInfo.InvariantCulture)).Append(((int)s[++i]).ToString("X4", CultureInfo.InvariantCulture));
                    continue;
                }
                if (char.IsSurrogate(ch)) ch = '�';
                sb.Append(((int)ch).ToString("X4", CultureInfo.InvariantCulture));
            }
            return sb.Append('>').ToString();
        }

        private static string BaseFontName(PdfFont font, bool bold) => font switch
        {
            PdfFont.Helvetica => bold ? "Helvetica-Bold" : "Helvetica",
            PdfFont.HelveticaBold => "Helvetica-Bold",
            PdfFont.TimesRoman => bold ? "Times-Bold" : "Times-Roman",
            _ => bold ? "Courier-Bold" : "Courier",
        };

        private int[]? Widths(bool bold) => _font switch
        {
            PdfFont.Helvetica => bold ? HelveticaBoldWidths : HelveticaWidths,
            PdfFont.HelveticaBold => HelveticaBoldWidths,
            PdfFont.TimesRoman => bold ? TimesBoldWidths : TimesWidths,
            _ => null,                                                         // Courier: 600 everywhere
        };

        private static string Num(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

        private static byte[] Zlib(byte[] data)
        {
            using var ms = new MemoryStream();
            ms.WriteByte(0x78); ms.WriteByte(0x9C);
            using (var deflate = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true)) deflate.Write(data, 0, data.Length);
            uint a = 1, b = 0;
            foreach (byte x in data) { a = (a + x) % 65521; b = (b + a) % 65521; }
            uint adler = (b << 16) | a;
            unchecked { ms.WriteByte((byte)(adler >> 24)); ms.WriteByte((byte)(adler >> 16)); ms.WriteByte((byte)(adler >> 8)); ms.WriteByte((byte)adler); }
            return ms.ToArray();
        }

        // Minimal PNG decoder for report images: 8-bit, non-interlaced, any colour type (incl. palette and tRNS).
        private static (int Width, int Height, byte[] Rgba) DecodePng(byte[] png)
        {
            byte[] sig = { 137, 80, 78, 71, 13, 10, 26, 10 };
            if (png.Length < 33) throw new ArgumentException("Not a PNG image.", nameof(png));
            for (int i = 0; i < 8; i++) if (png[i] != sig[i]) throw new ArgumentException("Not a PNG image.", nameof(png));
            int width = 0, height = 0, depth = 0, type = 0, interlace = 0;
            byte[]? palette = null, trns = null;
            var idat = new MemoryStream();
            for (int pos = 8; pos + 8 <= png.Length;)
            {
                int len = (png[pos] << 24) | (png[pos + 1] << 16) | (png[pos + 2] << 8) | png[pos + 3];
                if (len < 0 || pos + 12L + len > png.Length) throw new ArgumentException("Truncated PNG.", nameof(png));
                string kind = Encoding.ASCII.GetString(png, pos + 4, 4);
                int body = pos + 8;
                if (kind == "IHDR")
                {
                    if (len < 13) throw new ArgumentException("PNG IHDR chunk is too short.", nameof(png));
                    width = (png[body] << 24) | (png[body + 1] << 16) | (png[body + 2] << 8) | png[body + 3];
                    height = (png[body + 4] << 24) | (png[body + 5] << 16) | (png[body + 6] << 8) | png[body + 7];
                    depth = png[body + 8]; type = png[body + 9]; interlace = png[body + 12];
                }
                else if (kind == "PLTE") { palette = new byte[len]; Array.Copy(png, body, palette, 0, len); }
                else if (kind == "tRNS") { trns = new byte[len]; Array.Copy(png, body, trns, 0, len); }
                else if (kind == "IDAT") idat.Write(png, body, len);
                else if (kind == "IEND") break;
                pos += 12 + len;
            }
            if (width <= 0 || height <= 0 || (long)width * height > 50_000_000) throw new ArgumentException("Unsupported PNG size.", nameof(png));
            if (depth != 8 || interlace != 0)
                throw new NotSupportedException("PdfWriter embeds 8-bit non-interlaced PNGs; re-encode the image (for example with PngWriter).");
            int channels = type switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => throw new ArgumentException("Bad PNG colour type.", nameof(png)) };
            if (type == 3 && palette == null) throw new ArgumentException("Palette PNG without PLTE.", nameof(png));
            byte[] z = idat.ToArray();
            if (z.Length < 6) throw new ArgumentException("PNG has no image data.", nameof(png));
            int stride = width * channels;
            long expected = (long)height * (stride + 1);
            if (expected > int.MaxValue) throw new ArgumentException("PNG image too large.", nameof(png));
            // Grow only as data actually inflates: a tiny file claiming a huge image fails before any large allocation.
            var raw = new byte[Math.Min(expected, 1 << 16)];
            // Corrupt compressed data threw InvalidDataException, not the ArgumentException every other bad PNG gets.
            try
            {
                using (var inflate = new DeflateStream(new MemoryStream(z, 2, z.Length - 2), CompressionMode.Decompress))
                {
                    int read = 0;
                    while (read < expected)
                    {
                        if (read == raw.Length) Array.Resize(ref raw, (int)Math.Min(expected, (long)raw.Length * 2));
                        int got = inflate.Read(raw, read, raw.Length - read);
                        if (got == 0) throw new ArgumentException("Truncated PNG image data.", nameof(png));
                        read += got;
                    }
                }
            }
            catch (InvalidDataException ex)
            {
                throw new ArgumentException("Corrupt PNG image data.", nameof(png), ex);
            }
            var rgba = new byte[width * height * 4];
            var prev = new byte[stride];
            var cur = new byte[stride];
            for (int y = 0; y < height; y++)
            {
                int filter = raw[(long)y * (stride + 1)];
                Array.Copy(raw, (long)y * (stride + 1) + 1, cur, 0, stride);
                for (int i = 0; i < stride; i++)
                {
                    int a = i >= channels ? cur[i - channels] : 0, b = prev[i], c = i >= channels ? prev[i - channels] : 0;
                    int pred = filter switch
                    {
                        0 => 0,
                        1 => a,
                        2 => b,
                        3 => (a + b) >> 1,
                        4 => Paeth(a, b, c),
                        _ => throw new ArgumentException("Bad PNG filter.", nameof(png)),
                    };
                    cur[i] = unchecked((byte)(cur[i] + pred));                // filters are defined modulo 256
                }
                for (int x = 0; x < width; x++)
                {
                    int s = x * channels, d = (y * width + x) * 4;
                    switch (type)
                    {
                        case 0:
                            rgba[d] = rgba[d + 1] = rgba[d + 2] = cur[s];
                            rgba[d + 3] = trns != null && trns.Length >= 2 && trns[1] == cur[s] && trns[0] == 0 ? (byte)0 : (byte)255;
                            break;
                        case 2:
                            rgba[d] = cur[s]; rgba[d + 1] = cur[s + 1]; rgba[d + 2] = cur[s + 2];
                            rgba[d + 3] = trns != null && trns.Length >= 6 && trns[1] == cur[s] && trns[3] == cur[s + 1] && trns[5] == cur[s + 2]
                                          && trns[0] == 0 && trns[2] == 0 && trns[4] == 0 ? (byte)0 : (byte)255;
                            break;
                        case 3:
                            int p = cur[s] * 3;
                            if (p + 2 >= palette!.Length) throw new ArgumentException("PNG palette index out of range.", nameof(png));
                            rgba[d] = palette[p]; rgba[d + 1] = palette[p + 1]; rgba[d + 2] = palette[p + 2];
                            rgba[d + 3] = trns != null && cur[s] < trns.Length ? trns[cur[s]] : (byte)255;
                            break;
                        case 4:
                            rgba[d] = rgba[d + 1] = rgba[d + 2] = cur[s];
                            rgba[d + 3] = cur[s + 1];
                            break;
                        default:
                            rgba[d] = cur[s]; rgba[d + 1] = cur[s + 1]; rgba[d + 2] = cur[s + 2]; rgba[d + 3] = cur[s + 3];
                            break;
                    }
                }
                (prev, cur) = (cur, prev);
            }
            return (width, height, rgba);
        }

        private static int Paeth(int a, int b, int c)
        {
            int pa = Math.Abs(b - c), pb = Math.Abs(a - c), pc = Math.Abs(a + b - 2 * c);
            return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
        }

        // Base-14 advance widths (1/1000 em) for Windows-1252 codes 0x20..0xFF. Adobe's Core 14 AFM widths (macron, ±, µ, ·
        // and ÷ were once taken from Arial / Times New Roman, which differ, so text with them overran the margin).
        private static readonly int[] HelveticaWidths =
        {
            278,278,355,556,556,889,667,191,333,333,389,584,278,333,278,278,556,556,556,556,556,556,556,556,556,556,278,278,584,584,584,556,
            1015,667,667,722,722,667,611,778,722,278,500,667,556,833,722,778,667,778,722,667,611,722,667,944,667,667,611,278,278,278,469,556,
            333,556,556,500,556,556,278,556,556,222,222,500,222,833,556,556,556,556,333,500,278,556,500,722,500,500,500,334,260,334,584,
            0, // 0x7F (DEL, never emitted)
            // 0x80-0xFF (Windows-1252; codes it leaves undefined are never emitted and read 0)
            556,0,222,556,333,1000,556,556,333,1000,667,333,1000,0,611,0,0,222,222,333,333,350,556,1000,333,1000,500,333,944,0,500,667,
            278,333,556,556,556,556,260,556,333,737,370,556,584,333,737,333,400,584,333,333,333,556,537,278,333,333,365,556,834,834,834,611,
            667,667,667,667,667,667,1000,722,667,667,667,667,278,278,278,278,722,722,778,778,778,778,778,584,778,722,722,722,722,667,667,611,
            556,556,556,556,556,556,889,500,556,556,556,556,278,278,278,278,556,556,556,556,556,556,556,584,611,556,556,556,556,500,556,500,
        };

        private static readonly int[] HelveticaBoldWidths =
        {
            278,333,474,556,556,889,722,238,333,333,389,584,278,333,278,278,556,556,556,556,556,556,556,556,556,556,333,333,584,584,584,611,
            975,722,722,722,722,667,611,778,722,278,556,722,611,833,722,778,667,778,722,667,611,722,667,944,667,667,611,333,278,333,584,556,
            333,556,611,556,611,556,333,611,611,278,278,556,278,889,611,611,611,611,389,556,333,611,556,778,556,556,500,389,280,389,584,
            0, // 0x7F (DEL, never emitted)
            // 0x80-0xFF (Windows-1252; codes it leaves undefined are never emitted and read 0)
            556,0,278,556,500,1000,556,556,333,1000,667,333,1000,0,611,0,0,278,278,500,500,350,556,1000,333,1000,556,333,944,0,500,667,
            278,333,556,556,556,556,280,556,333,737,370,556,584,333,737,333,400,584,333,333,333,611,556,278,333,333,365,556,834,834,834,611,
            722,722,722,722,722,722,1000,722,667,667,667,667,278,278,278,278,722,722,778,778,778,778,778,584,778,722,722,722,722,667,667,611,
            556,556,556,556,556,556,889,556,556,556,556,556,278,278,278,278,611,611,611,611,611,611,611,584,611,611,611,611,611,556,611,556,
        };

        private static readonly int[] TimesWidths =
        {
            250,333,408,500,500,833,778,180,333,333,500,564,250,333,250,278,500,500,500,500,500,500,500,500,500,500,278,278,564,564,564,444,
            921,722,667,667,722,611,556,722,722,333,389,722,611,889,722,722,556,722,667,556,611,722,722,944,722,722,611,333,278,333,469,500,
            333,444,500,444,500,444,333,500,500,278,278,500,278,778,500,500,500,500,333,389,278,500,500,722,500,500,444,480,200,480,541,
            0, // 0x7F (DEL, never emitted)
            // 0x80-0xFF (Windows-1252; codes it leaves undefined are never emitted and read 0)
            500,0,333,500,444,1000,500,500,333,1000,556,333,889,0,611,0,0,333,333,444,444,350,500,1000,333,980,389,333,722,0,444,722,
            250,333,500,500,500,500,200,500,333,760,276,500,564,333,760,333,400,564,300,300,333,500,453,250,333,300,310,500,750,750,750,444,
            722,722,722,722,722,722,889,667,611,611,611,611,333,333,333,333,722,722,722,722,722,722,722,564,722,722,722,722,722,722,556,500,
            444,444,444,444,444,444,667,444,444,444,444,444,278,278,278,278,500,500,500,500,500,500,500,564,500,500,500,500,500,500,500,500,
        };

        private static readonly int[] TimesBoldWidths =
        {
            250,333,555,500,500,1000,833,278,333,333,500,570,250,333,250,278,500,500,500,500,500,500,500,500,500,500,333,333,570,570,570,500,
            930,722,667,722,722,667,611,778,778,389,500,778,667,944,722,778,611,778,722,556,667,722,722,1000,722,722,667,333,278,333,581,500,
            333,500,556,444,556,444,333,500,556,278,333,556,278,833,556,500,556,556,444,389,333,556,500,722,500,500,444,394,220,394,520,
            0, // 0x7F (DEL, never emitted)
            // 0x80-0xFF (Windows-1252; codes it leaves undefined are never emitted and read 0)
            500,0,333,500,500,1000,500,500,333,1000,556,333,1000,0,667,0,0,333,333,500,500,350,500,1000,333,1000,389,333,722,0,444,722,
            250,333,500,500,500,500,220,500,333,747,300,500,570,333,747,333,400,570,300,300,333,556,540,250,333,300,330,500,750,750,750,500,
            722,722,722,722,722,722,1000,722,667,667,667,667,389,389,389,389,722,722,778,778,778,778,778,570,778,722,722,722,722,722,611,556,
            500,500,500,500,500,500,722,444,444,444,444,444,278,278,278,278,500,556,500,500,500,500,500,570,500,556,556,556,556,500,556,500,
        };

#if NETSTANDARD2_0
        private static readonly Encoding Latin1 = Encoding.GetEncoding(28591);
#else
        private static readonly Encoding Latin1 = Encoding.Latin1;
#endif
    }
}
