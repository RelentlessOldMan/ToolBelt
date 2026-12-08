// ToolBelt drop-in — also copy Documents/HtmlReport.cs, MarkdownReport.cs, PdfWriter.cs and DocxWriter.cs.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace ToolBelt.Documents
{
    /// <summary>The flavour of a <see cref="ReportBuilder.Callout"/>.</summary>
    public enum CalloutKind
    {
        Note,
        Success,
        Warning,
        Error,
    }

    /// <summary>
    /// Composes a report once from typed sections — a title and metadata block, headings, paragraphs, lists,
    /// key-value property tables, data tables, figures, code blocks, callouts and a generated table of contents —
    /// and renders it to several formats. HTML is the richest target; the others degrade predictably:
    /// <list type="bullet">
    /// <item><b>HTML</b> (<see cref="ToHtml"/>): everything. Figures inline as SVG (or PNG), a linked table of
    /// contents, styled callouts. Self-contained single file.</item>
    /// <item><b>Markdown</b> (<see cref="ToMarkdown"/>): GitHub-flavoured — anchored contents links, <c>&gt; [!WARNING]</c>
    /// alerts, pipe tables. Figures become data-URI images, which some viewers (GitHub among them) do not display;
    /// their captions always remain.</item>
    /// <item><b>PDF</b> (<see cref="ToPdf"/>): Helvetica text, bordered tables (header repeated across pages), PNG figures,
    /// monospace code, a bookmark outline and page numbers. SVG-only figures become captioned placeholders, the contents
    /// list has no page numbers, characters outside Windows-1252 print as '?' (base-14 fonts), and a table whose columns
    /// can't all fit the page is split into column groups, each labelled with its columns.</item>
    /// <item><b>Word</b> (<see cref="ToDocx"/>): headings, paragraphs, real lists and tables, monospace code, PNG figures
    /// embedded with captions, title in the document properties and "Page X of Y" footers. SVG-only figures become
    /// captioned placeholders (Word needs a raster), the contents list is a static nested list, and a table wider than
    /// Word's <see cref="DocxWriter.MaxColumns"/> columns is split into tables of that many, each labelled with its
    /// columns.</item>
    /// </list>
    /// Figures are supplied already rendered (SVG markup and/or PNG bytes — e.g. from the visualization renderers),
    /// so this file has no dependency on any plotting code. Tables and figures are numbered automatically.
    /// </summary>
    public sealed class ReportBuilder
    {
        private readonly List<Block> _blocks = new List<Block>();
        private readonly List<KeyValuePair<string, string>> _metadata = new List<KeyValuePair<string, string>>();

        public ReportBuilder(string title)
        {
            if (title is null) throw new ArgumentNullException(nameof(title));
            if (title.Trim().Length == 0) throw new ArgumentException("Title must not be blank.", nameof(title));
            Title = title;
        }

        public string Title { get; }

        /// <summary>The number of content blocks added (metadata excluded).</summary>
        public int Count => _blocks.Count;

        /// <summary>Adds a metadata entry shown under the title (author, date, run id, ...).</summary>
        public ReportBuilder Metadata(string key, string value)
        {
            if (key is null) throw new ArgumentNullException(nameof(key));
            _metadata.Add(new KeyValuePair<string, string>(key, value ?? ""));
            return this;
        }

        /// <summary>Marks where the generated table of contents goes (it lists every heading in the report).</summary>
        public ReportBuilder TableOfContents() => Add(new Block(Kind.Toc));

        /// <summary>A section heading, level 1 (top) to 4. The report title sits above all of them.</summary>
        public ReportBuilder Heading(string text, int level = 1)
        {
            if (text is null) throw new ArgumentNullException(nameof(text));
            if (level < 1 || level > 4) throw new ArgumentOutOfRangeException(nameof(level), level, "Heading level must be 1–4.");
            return Add(new Block(Kind.Heading) { Text = text, Level = level });
        }

        public ReportBuilder Paragraph(string text)
        {
            if (text is null) throw new ArgumentNullException(nameof(text));
            return Add(new Block(Kind.Paragraph) { Text = text });
        }

        public ReportBuilder BulletList(IEnumerable<string> items)
        {
            if (items is null) throw new ArgumentNullException(nameof(items));
            var list = new List<string>();
            foreach (string item in items) list.Add(item ?? "");
            return Add(new Block(Kind.Bullets) { Items = list });
        }

        /// <summary>A two-column key/value table (settings, results, environment).</summary>
        public ReportBuilder Properties(IEnumerable<KeyValuePair<string, string>> properties)
        {
            if (properties is null) throw new ArgumentNullException(nameof(properties));
            var rows = new List<IReadOnlyList<string>>();
            foreach (var kv in properties) rows.Add(new[] { kv.Key ?? "", kv.Value ?? "" });
            return Add(new Block(Kind.Properties) { Rows = rows });
        }

        /// <summary>Convenience overload: <c>Properties(("Operator", "J. Doe"), ("Station", "3"))</c>.</summary>
        public ReportBuilder Properties(params (string Key, string Value)[] properties)
        {
            if (properties is null) throw new ArgumentNullException(nameof(properties));
            var list = new List<KeyValuePair<string, string>>();
            foreach (var (k, v) in properties) list.Add(new KeyValuePair<string, string>(k, v));
            return Properties(list);
        }

        /// <summary>A data table. Rows are padded or truncated to the header's column count. Numbered "Table n".</summary>
        public ReportBuilder Table(IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string>> rows, string? caption = null)
        {
            if (headers is null) throw new ArgumentNullException(nameof(headers));
            if (rows is null) throw new ArgumentNullException(nameof(rows));
            if (headers.Count == 0) throw new ArgumentException("A table needs at least one column.", nameof(headers));
            var normalized = new List<IReadOnlyList<string>>();
            foreach (var row in rows)
            {
                var cells = new string[headers.Count];
                for (int c = 0; c < cells.Length; c++)
                    cells[c] = row != null && c < row.Count ? row[c] ?? "" : "";
                normalized.Add(cells);
            }
            var head = new string[headers.Count];                         // copied, like the rows: later changes don't leak in
            for (int c = 0; c < head.Length; c++) head[c] = headers[c] ?? "";
            return Add(new Block(Kind.Table) { Headers = head, Rows = normalized, Caption = caption });
        }

        /// <summary>
        /// A figure, numbered "Figure n". Supply SVG markup, PNG bytes, or both: HTML prefers the SVG (crisp at any
        /// size), Markdown prefers the PNG (more widely displayed). Text outputs show the caption as a placeholder.
        /// The SVG is inlined into the HTML verbatim (scripts and event handlers included), so pass only trusted markup,
        /// such as the visualization renderers' output.
        /// </summary>
        public ReportBuilder Figure(string caption, string? svg = null, byte[]? png = null)
        {
            if (caption is null) throw new ArgumentNullException(nameof(caption));
            // Checked after the declaration is stripped: an SVG of only "<?xml ...?>" was accepted, became "", and ToHtml
            // then fell back to the missing PNG (ArgumentNullException "inArray").
            string? markup = StripXmlDeclaration(svg);
            if (string.IsNullOrWhiteSpace(markup) && (png is null || png.Length == 0))
                throw new ArgumentException("A figure needs SVG markup or PNG bytes.", nameof(svg));
            // A copy: the caller refilling its buffer (one PNG encoder buffer reused per chart) changed every figure.
            return Add(new Block(Kind.Figure) { Caption = caption, Svg = markup, Png = (byte[]?)png?.Clone() });
        }

        /// <summary>A preformatted code or log block.</summary>
        public ReportBuilder Code(string code, string language = "")
        {
            if (code is null) throw new ArgumentNullException(nameof(code));
            return Add(new Block(Kind.Code) { Text = code.Replace("\r\n", "\n"), Language = language ?? "" });
        }

        /// <summary>A highlighted note, success, warning or error box.</summary>
        public ReportBuilder Callout(CalloutKind kind, string text)
        {
            if (text is null) throw new ArgumentNullException(nameof(text));
            // An undefined value was rendered as a note.
            if (kind < CalloutKind.Note || kind > CalloutKind.Error) throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown callout kind.");
            return Add(new Block(Kind.Callout) { Text = text, Callout = kind });
        }

        // ================= HTML =================

        /// <summary>A complete, self-contained HTML document.</summary>
        public string ToHtml()
        {
            var anchors = new Anchors();
            string titleId = anchors.Next(Title);
            var headings = CollectHeadings(anchors);
            var html = new HtmlReport().Title(Title);
            html.Raw("<style>" + ExtraCss + "</style>");
            html.Raw("<header><h1 id=\"" + Attr(titleId) + "\">" + Esc(Title) + "</h1>");
            if (_metadata.Count > 0)
            {
                var sb = new StringBuilder("<table class=\"meta\">");
                foreach (var kv in _metadata) sb.Append("<tr><th>").Append(Esc(kv.Key)).Append("</th><td>").Append(Esc(kv.Value)).Append("</td></tr>");
                html.Raw(sb.Append("</table>").ToString());
            }
            html.Raw("</header>");

            int table = 0, figure = 0, heading = 0;
            foreach (Block b in _blocks)
            {
                switch (b.Kind)
                {
                    case Kind.Toc:
                    {
                        var sb = new StringBuilder("<nav class=\"toc\"><p class=\"toc-title\">Contents</p><ul>");
                        foreach (var h in headings)
                            sb.Append("<li class=\"l").Append(h.Level).Append("\"><a href=\"#").Append(Attr(h.Id)).Append("\">")
                              .Append(Esc(h.Text)).Append("</a></li>");
                        html.Raw(sb.Append("</ul></nav>").ToString());
                        break;
                    }
                    case Kind.Heading:
                    {
                        int tag = b.Level + 1; // h1 is the report title
                        html.Raw("<h" + tag + " id=\"" + Attr(headings[heading++].Id) + "\">" + Esc(b.Text!) + "</h" + tag + ">");
                        break;
                    }
                    case Kind.Paragraph: html.Paragraph(b.Text!); break;
                    case Kind.Bullets: html.BulletList(b.Items!); break;
                    case Kind.Properties:
                    {
                        var sb = new StringBuilder("<table class=\"props\">");
                        foreach (var r in b.Rows!) sb.Append("<tr><th>").Append(Esc(r[0])).Append("</th><td>").Append(Esc(r[1])).Append("</td></tr>");
                        html.Raw(sb.Append("</table>").ToString());
                        break;
                    }
                    case Kind.Table:
                        table++;
                        if (!string.IsNullOrEmpty(b.Caption))
                            html.Raw("<p class=\"caption\">Table " + table.ToString(CultureInfo.InvariantCulture) + ": " + Esc(b.Caption!) + "</p>");
                        html.Table(b.Headers!, b.Rows!);
                        break;
                    case Kind.Figure:
                    {
                        figure++;
                        var sb = new StringBuilder("<figure>");
                        if (!string.IsNullOrWhiteSpace(b.Svg)) sb.Append(b.Svg);
                        else sb.Append("<img alt=\"").Append(Attr(b.Caption!)).Append("\" src=\"data:image/png;base64,")
                               .Append(Convert.ToBase64String(b.Png!)).Append("\">");
                        sb.Append("<figcaption>Figure ").Append(figure.ToString(CultureInfo.InvariantCulture)).Append(": ")
                          .Append(Esc(b.Caption!)).Append("</figcaption></figure>");
                        html.Raw(sb.ToString());
                        break;
                    }
                    case Kind.Code: html.CodeBlock(b.Text!, b.Language!); break;
                    case Kind.Callout:
                        html.Raw("<div class=\"callout " + CalloutClass(b.Callout) + "\"><strong>" + CalloutLabel(b.Callout) + ":</strong> "
                            + Esc(b.Text!) + "</div>");
                        break;
                }
            }
            return html.ToString();
        }

        private const string ExtraCss =
            "header{border-bottom:2px solid #ddd;margin-bottom:1.5rem}"
            + "table.meta,table.props{width:auto}table.meta th,table.props th{background:#fafafa;font-weight:600}"
            + "table.meta{border:none;margin:.5rem 0 1rem}table.meta th,table.meta td{border:none;padding:.1rem 1rem .1rem 0}"
            + ".caption{font-weight:600;margin-bottom:.25rem}"
            + "figure{margin:1.25rem 0;text-align:center}figure svg{max-width:100%;height:auto}"
            + "figcaption{font-size:.9rem;color:#555;margin-top:.4rem}"
            + ".toc{background:#fafafa;border:1px solid #e5e5e5;border-radius:4px;padding:.5rem 1rem;margin:1rem 0}"
            + ".toc ul{list-style:none;padding-left:0;margin:.25rem 0}.toc .l2{margin-left:1.25rem}"
            + ".toc .l3{margin-left:2.5rem}.toc .l4{margin-left:3.75rem}.toc-title{font-weight:600;margin:.25rem 0}"
            + ".callout{border-left:4px solid;border-radius:3px;padding:.6rem .9rem;margin:1rem 0}"
            + ".callout.note{border-color:#3b82f6;background:#eff6ff}.callout.success{border-color:#16a34a;background:#f0fdf4}"
            + ".callout.warning{border-color:#d97706;background:#fffbeb}.callout.error{border-color:#dc2626;background:#fef2f2}"
            + "@media print{.toc{break-after:auto}figure{break-inside:avoid}}";

        // ================= Markdown =================

        /// <summary>GitHub-flavoured Markdown. See the class summary for what this target loses.</summary>
        public string ToMarkdown()
        {
            var anchors = new Anchors(github: true);
            anchors.Next(Title);
            var headings = CollectHeadings(anchors);
            // Text is escaped like the other formats show it: literally, not as Markdown syntax.
            var md = new MarkdownReport().Heading(1, EscMdLine(Title));
            if (_metadata.Count > 0)
            {
                var lines = new List<string>();
                // Trimmed: a key's edge white space stays outside the bold markers, and an indented first line made the block code.
                foreach (var kv in _metadata) lines.Add(MarkdownReport.Bold(OneLine(kv.Key).Trim() + ":") + " " + EscMdLine(kv.Value));
                md.Raw(string.Join("  \n", lines)); // hard line breaks keep the block compact
            }

            int table = 0, figure = 0, heading = 0;
            foreach (Block b in _blocks)
            {
                switch (b.Kind)
                {
                    case Kind.Toc:
                    {
                        var sb = new StringBuilder("**Contents**\n\n");
                        // Nest by depth under the actual parent, not by absolute level: a skipped level (a TOC that starts
                        // at level 3) would otherwise indent by 4+ spaces, which Markdown reads as a code block.
                        var open = new Stack<int>();
                        foreach (var h in headings)
                        {
                            while (open.Count > 0 && open.Peek() >= h.Level) open.Pop();
                            sb.Append(new string(' ', open.Count * 2));
                            open.Push(h.Level);
                            sb.Append("- [").Append(EscMdLine(h.Text)).Append("](#").Append(h.Id).Append(")\n");
                        }
                        md.Raw(sb.ToString());
                        break;
                    }
                    case Kind.Heading: md.Heading(b.Level + 1, EscMdLine(b.Text!)); heading++; break;
                    case Kind.Paragraph: md.Paragraph(EscMdBlock(b.Text!)); break;
                    case Kind.Bullets: md.BulletList(b.Items!.ConvertAll(EscMdBlock)); break;
                    case Kind.Properties: md.Table(new[] { "Property", "Value" }, b.Rows!); break;
                    case Kind.Table:
                        table++;
                        if (!string.IsNullOrEmpty(b.Caption))
                            md.Raw(MarkdownReport.Bold("Table " + table.ToString(CultureInfo.InvariantCulture) + ": " + OneLine(b.Caption!)));
                        md.Table(b.Headers!, b.Rows!);
                        break;
                    case Kind.Figure:
                    {
                        figure++;
                        string label = "Figure " + figure.ToString(CultureInfo.InvariantCulture) + ": " + OneLine(b.Caption!);
                        string uri = b.Png != null && b.Png.Length > 0
                            ? "data:image/png;base64," + Convert.ToBase64String(b.Png)
                            : "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(b.Svg!));
                        md.Raw("![" + EscMdLine(label) + "](" + uri + ")\n\n" + MarkdownReport.Italic(label));
                        break;
                    }
                    case Kind.Code: md.CodeBlock(b.Text!, b.Language!); break;
                    case Kind.Callout:
                    {
                        var sb = new StringBuilder("> [!").Append(GithubAlert(b.Callout)).Append("]\n");
                        foreach (string line in EscMdBlock(b.Text!).Split('\n')) sb.Append("> ").Append(line).Append('\n');
                        md.Raw(sb.ToString());
                        break;
                    }
                }
            }
            return md.ToString();
        }

        // ================= PDF =================

        /// <summary>
        /// A PDF in Helvetica with real bordered tables, embedded PNG figures, monospace code, a bookmark outline from the
        /// headings, page numbers and the title in the document properties — see the class summary for what is lost.
        /// The title is drawn at 1.9 times <paramref name="fontSize"/>, so a size whose title would not fit on the page
        /// (above about 250 points on Letter, where it would also reach the page number) is refused.
        /// </summary>
        public byte[] ToPdf(PdfPageSize pageSize = PdfPageSize.Letter, double fontSize = 10)
        {
            // The title is 1.9× the body, and PdfWriter takes at most 10,000 points: past 5,263 it failed as "size".
            // At least 0.000001: the smallest derived size (a fraction of it) must still be one PdfWriter can write.
            if (!(fontSize >= 1e-6) || fontSize * 1.9 > 10000)
                throw new ArgumentOutOfRangeException(nameof(fontSize), fontSize, "Font size must be at least 0.000001 and at most 10,000 / 1.9 points.");
            var pdf = new PdfWriter(pageSize, 54, PdfFont.Helvetica, fontSize) { Title = Title, PageNumbers = true };
            // The title is the largest line: past what a page holds it was drawn below the page (a 760-point title on Letter).
            if (fontSize * 1.9 > pdf.MaxLineSize)
                throw new ArgumentOutOfRangeException(nameof(fontSize), fontSize, "Font size is too large for the title (1.9 times the size) to fit on the page.");
            var headings = CollectHeadings(new Anchors());

            pdf.Heading(Title, fontSize * 1.9, level: 1);
            if (_metadata.Count > 0) pdf.Table(new[] { "Property", "Value" }, PairRows(_metadata), new[] { 1.0, 3.0 });

            int table = 0, figure = 0;
            foreach (Block b in _blocks)
            {
                switch (b.Kind)
                {
                    case Kind.Toc:
                    {
                        pdf.Heading("Contents", fontSize * 1.3, bookmark: false);
                        var items = new List<(int, string)>();
                        foreach (var h in headings) items.Add((h.Level - 1, h.Text));
                        pdf.BulletList(items);
                        break;
                    }
                    case Kind.Heading: pdf.Heading(b.Text!, fontSize * (1.6 - 0.15 * b.Level), level: b.Level + 1); break;
                    case Kind.Paragraph: pdf.Paragraph(b.Text!); break;
                    case Kind.Bullets: pdf.BulletList(b.Items!); break;
                    case Kind.Properties: pdf.Table(new[] { "Property", "Value" }, b.Rows!, new[] { 1.0, 3.0 }); break;
                    case Kind.Table:
                        table++;
                        if (!string.IsNullOrEmpty(b.Caption)) pdf.Paragraph("Table " + table.ToString(CultureInfo.InvariantCulture) + ": " + b.Caption, bold: true);
                        pdf.Table(b.Headers!, b.Rows!);
                        break;
                    case Kind.Figure:
                    {
                        figure++;
                        string label = "Figure " + figure.ToString(CultureInfo.InvariantCulture) + ": " + b.Caption;
                        bool embedded = false;
                        if (b.Png != null && b.Png.Length > 0)
                        {
                            try
                            {
                                pdf.ImagePng(b.Png);
                                embedded = true;
                            }
                            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is InvalidDataException)
                            {
                                // Not a usable PNG: one bad figure must not abort the whole document.
                            }
                        }
                        pdf.Paragraph(embedded ? label : "[" + label + " - graphics are not rendered in PDF output]");
                        break;
                    }
                    case Kind.Code: pdf.Code(b.Text!); break;
                    case Kind.Callout: pdf.Paragraph(CalloutLabel(b.Callout).ToUpperInvariant() + ": " + b.Text, bold: true); break;
                }
            }
            return pdf.Build();
        }

        private static List<IReadOnlyList<string>> PairRows(IEnumerable<KeyValuePair<string, string>> pairs)
        {
            var rows = new List<IReadOnlyList<string>>();
            foreach (var kv in pairs) rows.Add(new[] { kv.Key, kv.Value });
            return rows;
        }

        // ================= Word =================

        /// <summary>A .docx document. SVG-only figures become placeholders — see the class summary.</summary>
        public byte[] ToDocx()
        {
            var doc = new DocxWriter { Title = Title }.Header(Title).Footer().Heading(Title, 1);
            if (_metadata.Count > 0)
            {
                var rows = new List<IReadOnlyList<string>>();
                foreach (var kv in _metadata) rows.Add(new[] { kv.Key, kv.Value });
                doc.Table(new[] { "Property", "Value" }, rows);
            }
            var headings = CollectHeadings(new Anchors());
            int table = 0, figure = 0;
            foreach (Block b in _blocks)
            {
                switch (b.Kind)
                {
                    case Kind.Toc:
                    {
                        doc.Paragraph("Contents", bold: true);
                        var items = new List<(int, string)>();
                        foreach (var h in headings) items.Add((Math.Min(8, h.Level - 1), h.Text));
                        doc.List(items, numbered: false);
                        break;
                    }
                    case Kind.Heading: doc.Heading(b.Text!, b.Level + 1); break;
                    case Kind.Paragraph: doc.Paragraph(b.Text!); break;
                    case Kind.Bullets: doc.BulletList(b.Items!); break;
                    case Kind.Properties: doc.Table(new[] { "Property", "Value" }, b.Rows!); break;
                    case Kind.Table:
                        table++;
                        if (!string.IsNullOrEmpty(b.Caption)) doc.Paragraph("Table " + table.ToString(CultureInfo.InvariantCulture) + ": " + b.Caption, bold: true);
                        if (b.Headers!.Count <= DocxWriter.MaxColumns) { doc.Table(b.Headers, b.Rows!); break; }
                        // Word holds at most 63 columns, so a wider table (which HTML and PDF render) failed the whole
                        // document with an ArgumentException naming "headers". It goes in as consecutive column groups.
                        for (int from = 0; from < b.Headers.Count; from += DocxWriter.MaxColumns)
                        {
                            int n = Math.Min(DocxWriter.MaxColumns, b.Headers.Count - from);
                            doc.Paragraph("Columns " + (from + 1).ToString(CultureInfo.InvariantCulture) + "-" + (from + n).ToString(CultureInfo.InvariantCulture)
                                + " of " + b.Headers.Count.ToString(CultureInfo.InvariantCulture), italic: true);
                            var headers = new string[n];
                            for (int c = 0; c < n; c++) headers[c] = b.Headers[from + c];
                            var rows = new List<IReadOnlyList<string>>();
                            foreach (var row in b.Rows!)
                            {
                                var cells = new string[n];
                                for (int c = 0; c < n; c++) cells[c] = row[from + c];
                                rows.Add(cells);
                            }
                            doc.Table(headers, rows);
                        }
                        break;
                    case Kind.Figure:
                        figure++;
                        string label = "Figure " + figure.ToString(CultureInfo.InvariantCulture) + ": " + b.Caption;
                        bool embedded = false;
                        if (b.Png != null && b.Png.Length > 0)
                        {
                            try
                            {
                                doc.Image(b.Png, altText: b.Caption);
                                doc.Paragraph(label, italic: true);
                                embedded = true;
                            }
                            catch (ArgumentException)
                            {
                                // Not a usable PNG: one bad figure must not abort the whole document.
                            }
                        }
                        if (!embedded) doc.Paragraph("[" + label + " - see the HTML version for graphics]", italic: true);
                        break;
                    case Kind.Code:
                        doc.RichParagraph(DocxRun.Mono(b.Text!));                   // line breaks become <w:br/>
                        break;
                    case Kind.Callout: doc.Paragraph(CalloutLabel(b.Callout) + ": " + b.Text, bold: true); break;
                }
            }
            return doc.Build();
        }

        // ================= helpers =================

        private ReportBuilder Add(Block b)
        {
            _blocks.Add(b);
            return this;
        }

        private List<HeadingRef> CollectHeadings(Anchors anchors)
        {
            var list = new List<HeadingRef>();
            foreach (Block b in _blocks)
                if (b.Kind == Kind.Heading) list.Add(new HeadingRef(b.Text!, b.Level, anchors.Next(b.Text!)));
            return list;
        }

        /// <summary>The anchor id this HTML output gives a heading, as GitHub does: lower-case, punctuation dropped, spaces to
        /// hyphens. A heading GitHub keeps nothing of (all punctuation) gets "section" here, since an HTML id can't be
        /// empty; the Markdown output's links use GitHub's empty anchor for it.</summary>
        public static string Slug(string text)
        {
            string s = GithubSlug(text);
            return s.Length == 0 ? "section" : s;
        }

        private static string GithubSlug(string text)
        {
            if (text is null) throw new ArgumentNullException(nameof(text));
            // GitHub keeps letters, marks, numbers, connector punctuation and '-', and turns each space into '-'. A
            // heading is one line, so a line break counts as the space it is rendered as; U+2028 and U+2029 too, as the
            // heading writes them as spaces (they were dropped, and "a\u2028b" linked to "#ab" beside its "a-b" anchor).
            // Invariant casing leaves U+0130 (İ) as it is; GitHub lowers it to "i" plus a combining dot, as Unicode does.
            string s = Lower(text.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Replace('\u2028', ' ').Replace('\u2029', ' ')
                .Trim().Replace("\u0130", "i\u0307"));
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                int width = char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]) ? 2 : 1;
                switch (CharUnicodeInfo.GetUnicodeCategory(s, i))
                {
                    case UnicodeCategory.UppercaseLetter: case UnicodeCategory.LowercaseLetter: case UnicodeCategory.TitlecaseLetter:
                    case UnicodeCategory.ModifierLetter: case UnicodeCategory.OtherLetter:
                    case UnicodeCategory.NonSpacingMark: case UnicodeCategory.SpacingCombiningMark: case UnicodeCategory.EnclosingMark:
                    case UnicodeCategory.DecimalDigitNumber: case UnicodeCategory.LetterNumber: case UnicodeCategory.OtherNumber:
                    case UnicodeCategory.ConnectorPunctuation:
                        sb.Append(s, i, width);
                        break;
                    default:
                        if (NewerKept(width == 2 ? char.ConvertToUtf32(s[i], s[i + 1]) : s[i])) sb.Append(s, i, width);
                        else if (s[i] == ' ' || s[i] == '-') sb.Append('-');
                        break;
                }
                i += width - 1;
            }
            return sb.ToString();
        }

        private sealed class Anchors
        {
            private readonly Dictionary<string, int> _seen = new Dictionary<string, int>(StringComparer.Ordinal);
            private readonly bool _github;

            // GitHub's own slugs (Markdown): an all-punctuation heading is "", then "-1", ...; "section" there pointed nowhere
            // and threw off the numbering of a real "Section" heading.
            public Anchors(bool github = false) => _github = github;

            // GitHub's de-duplication: the first "x" stays "x", repeats become "x-1", "x-2", ..., skipping any suffix a
            // heading already took (headings "x-1", "x", "x" get "x-1", "x", "x-2").
            public string Next(string text)
            {
                string slug = _github ? GithubSlug(text) : Slug(text);
                if (!_seen.TryGetValue(slug, out int n)) { _seen[slug] = 0; return slug; }
                string candidate;
                do candidate = slug + "-" + (++n).ToString(CultureInfo.InvariantCulture);
                while (_seen.ContainsKey(candidate));
                _seen[slug] = n;
                _seen[candidate] = 0;
                return candidate;
            }
        }

        private static string? StripXmlDeclaration(string? svg)
        {
            if (string.IsNullOrWhiteSpace(svg)) return svg;
            string s = svg!.TrimStart();
            if (s.StartsWith("<?xml", StringComparison.Ordinal))
            {
                int end = s.IndexOf("?>", StringComparison.Ordinal);
                if (end >= 0) s = s.Substring(end + 2).TrimStart();
            }
            return s;
        }

        private static string CalloutLabel(CalloutKind k) => k switch
        {
            CalloutKind.Success => "Success",
            CalloutKind.Warning => "Warning",
            CalloutKind.Error => "Error",
            _ => "Note",
        };

        private static string CalloutClass(CalloutKind k) => CalloutLabel(k).ToLowerInvariant();

        private static string GithubAlert(CalloutKind k) => k switch
        {
            CalloutKind.Success => "TIP",
            CalloutKind.Warning => "WARNING",
            CalloutKind.Error => "CAUTION",
            _ => "NOTE",
        };

        // As HtmlReport escapes: a lone surrogate (which can't be written as UTF-8), NUL and the other controls become
        // U+FFFD. The title, headings, metadata, captions and callouts wrote them raw.
        private static string Esc(string text)
        {
            var sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                switch (ch)
                {
                    case '&': sb.Append("&amp;"); break;
                    case '<': sb.Append("&lt;"); break;
                    case '>': sb.Append("&gt;"); break;
                    default:
                        if (char.IsSurrogate(ch))
                        {
                            // A noncharacter (U+1FFFE, U+10FFFF) is a parse error too, as are U+FDD0 to U+FDEF and U+FFFE, U+FFFF below.
                            if (char.IsHighSurrogate(ch) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                            {
                                if ((char.ConvertToUtf32(ch, text[i + 1]) & 0xFFFE) == 0xFFFE) { sb.Append("&#xFFFD;"); i++; }
                                else sb.Append(ch).Append(text[++i]);
                                break;
                            }
                            sb.Append("&#xFFFD;");
                        }
                        else if ((ch < ' ' && ch != '\t' && ch != '\n' && ch != '\f' && ch != '\r') || (ch >= '\u007f' && ch <= '\u009f')
                            || (ch >= '\uFDD0' && ch <= '\uFDEF') || ch >= '\uFFFE') sb.Append("&#xFFFD;");
                        else sb.Append(ch);
                        break;
                }
            }
            return sb.ToString();
        }

        // The letters, marks, numbers and connectors of newer Unicode versions that .NET Framework's older tables call
        // unassigned (27,397 code points: Adlam, Osage, Syriac Supplement, CJK extensions and more), plus U+111C9, a mark
        // there calls punctuation; a slug dropped them there and kept them on .NET 8. First, last pairs, sorted; on a
        // runtime whose tables have them they are kept by category already. Generated from .NET 8's tables.
        private static readonly int[] NewerLetters =
        {
            0x560, 0x560, 0x588, 0x588, 0x5EF, 0x5EF, 0x7FD, 0x7FD, 0x860, 0x86A, 0x870, 0x887, 0x889, 0x88E,
            0x898, 0x89F, 0x8B5, 0x8E1, 0x9FC, 0x9FC, 0x9FE, 0x9FE, 0xAFA, 0xAFF, 0xB55, 0xB55, 0xC04, 0xC04,
            0xC3C, 0xC3C, 0xC5D, 0xC5D, 0xC80, 0xC80, 0xCDD, 0xCDD, 0xCF3, 0xCF3, 0xD00, 0xD00, 0xD04, 0xD04,
            0xD3B, 0xD3C, 0xD54, 0xD56, 0xD58, 0xD5E, 0xD76, 0xD78, 0xD81, 0xD81, 0xE86, 0xE86, 0xE89, 0xE89,
            0xE8C, 0xE8C, 0xE8E, 0xE93, 0xE98, 0xE98, 0xEA0, 0xEA0, 0xEA8, 0xEA9, 0xEAC, 0xEAC, 0xEBA, 0xEBA,
            0xECE, 0xECE, 0x170D, 0x170D, 0x1715, 0x1715, 0x171F, 0x171F, 0x180F, 0x180F, 0x1878, 0x1878,
            0x1ABF, 0x1ACE, 0x1B4C, 0x1B4C, 0x1C80, 0x1C88, 0x1C90, 0x1CBA, 0x1CBD, 0x1CBF, 0x1CF7, 0x1CF7,
            0x1CFA, 0x1CFA, 0x1DF6, 0x1DFB, 0x2C2F, 0x2C2F, 0x2C5F, 0x2C5F, 0x312E, 0x312F, 0x31BB, 0x31BF,
            0x4DB6, 0x4DBF, 0x9FD6, 0x9FFF, 0xA7AE, 0xA7AF, 0xA7B8, 0xA7CA, 0xA7D0, 0xA7D1, 0xA7D3, 0xA7D3,
            0xA7D5, 0xA7D9, 0xA7F2, 0xA7F6, 0xA82C, 0xA82C, 0xA8C5, 0xA8C5, 0xA8FE, 0xA8FF, 0xAB66, 0xAB69,
            0x1032D, 0x1032F, 0x104B0, 0x104D3, 0x104D8, 0x104FB, 0x10570, 0x1057A, 0x1057C, 0x1058A, 0x1058C, 0x10592,
            0x10594, 0x10595, 0x10597, 0x105A1, 0x105A3, 0x105B1, 0x105B3, 0x105B9, 0x105BB, 0x105BC, 0x10780, 0x10785,
            0x10787, 0x107B0, 0x107B2, 0x107BA, 0x10A34, 0x10A35, 0x10A48, 0x10A48, 0x10D00, 0x10D27, 0x10D30, 0x10D39,
            0x10E80, 0x10EA9, 0x10EAB, 0x10EAC, 0x10EB0, 0x10EB1, 0x10EFD, 0x10F27, 0x10F30, 0x10F54, 0x10F70, 0x10F85,
            0x10FB0, 0x10FCB, 0x10FE0, 0x10FF6, 0x11070, 0x11075, 0x110C2, 0x110C2, 0x11144, 0x11147, 0x111C9, 0x111C9,
            0x111CE, 0x111CF, 0x1123E, 0x11241, 0x1133B, 0x1133B, 0x11400, 0x1144A, 0x11450, 0x11459, 0x1145E, 0x11461,
            0x116B8, 0x116B8, 0x1171A, 0x1171A, 0x11740, 0x11746, 0x11800, 0x1183A, 0x11900, 0x11906, 0x11909, 0x11909,
            0x1190C, 0x11913, 0x11915, 0x11916, 0x11918, 0x11935, 0x11937, 0x11938, 0x1193B, 0x11943, 0x11950, 0x11959,
            0x119A0, 0x119A7, 0x119AA, 0x119D7, 0x119DA, 0x119E1, 0x119E3, 0x119E4, 0x11A00, 0x11A3E, 0x11A47, 0x11A47,
            0x11A50, 0x11A99, 0x11A9D, 0x11A9D, 0x11AB0, 0x11ABF, 0x11C00, 0x11C08, 0x11C0A, 0x11C36, 0x11C38, 0x11C40,
            0x11C50, 0x11C6C, 0x11C72, 0x11C8F, 0x11C92, 0x11CA7, 0x11CA9, 0x11CB6, 0x11D00, 0x11D06, 0x11D08, 0x11D09,
            0x11D0B, 0x11D36, 0x11D3A, 0x11D3A, 0x11D3C, 0x11D3D, 0x11D3F, 0x11D47, 0x11D50, 0x11D59, 0x11D60, 0x11D65,
            0x11D67, 0x11D68, 0x11D6A, 0x11D8E, 0x11D90, 0x11D91, 0x11D93, 0x11D98, 0x11DA0, 0x11DA9, 0x11EE0, 0x11EF6,
            0x11F00, 0x11F10, 0x11F12, 0x11F3A, 0x11F3E, 0x11F42, 0x11F50, 0x11F59, 0x11FB0, 0x11FB0, 0x11FC0, 0x11FD4,
            0x12F90, 0x12FF0, 0x1342F, 0x1342F, 0x13440, 0x13455, 0x16A70, 0x16ABE, 0x16AC0, 0x16AC9, 0x16E40, 0x16E96,
            0x16F45, 0x16F4A, 0x16F4F, 0x16F4F, 0x16F7F, 0x16F87, 0x16FE0, 0x16FE1, 0x16FE3, 0x16FE4, 0x16FF0, 0x16FF1,
            0x17000, 0x187F7, 0x18800, 0x18CD5, 0x18D00, 0x18D08, 0x1AFF0, 0x1AFF3, 0x1AFF5, 0x1AFFB, 0x1AFFD, 0x1AFFE,
            0x1B002, 0x1B122, 0x1B132, 0x1B132, 0x1B150, 0x1B152, 0x1B155, 0x1B155, 0x1B164, 0x1B167, 0x1B170, 0x1B2FB,
            0x1CF00, 0x1CF2D, 0x1CF30, 0x1CF46, 0x1D2C0, 0x1D2D3, 0x1D2E0, 0x1D2F3, 0x1D372, 0x1D378, 0x1DF00, 0x1DF1E,
            0x1DF25, 0x1DF2A, 0x1E000, 0x1E006, 0x1E008, 0x1E018, 0x1E01B, 0x1E021, 0x1E023, 0x1E024, 0x1E026, 0x1E02A,
            0x1E030, 0x1E06D, 0x1E08F, 0x1E08F, 0x1E100, 0x1E12C, 0x1E130, 0x1E13D, 0x1E140, 0x1E149, 0x1E14E, 0x1E14E,
            0x1E290, 0x1E2AE, 0x1E2C0, 0x1E2F9, 0x1E4D0, 0x1E4F9, 0x1E7E0, 0x1E7E6, 0x1E7E8, 0x1E7EB, 0x1E7ED, 0x1E7EE,
            0x1E7F0, 0x1E7FE, 0x1E900, 0x1E94B, 0x1E950, 0x1E959, 0x1EC71, 0x1ECAB, 0x1ECAD, 0x1ECAF, 0x1ECB1, 0x1ECB4,
            0x1ED01, 0x1ED2D, 0x1ED2F, 0x1ED3D, 0x1FBF0, 0x1FBF9, 0x2A6D7, 0x2A6DF, 0x2B735, 0x2B739, 0x2CEB0, 0x2EBE0,
            0x30000, 0x3134A, 0x31350, 0x323AF
        };

        private static bool NewerKept(int c)
        {
            int lo = 0, hi = NewerLetters.Length / 2 - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (c < NewerLetters[2 * mid]) hi = mid - 1;
                else if (c > NewerLetters[2 * mid + 1]) lo = mid + 1;
                else return true;
            }
            return false;
        }

        // ToLowerInvariant, with the lowercase mappings .NET Framework's older tables lack (the Kelvin sign, Cherokee,
        // Georgian Mtavruli, Osage and others: 379 letters that .NET 8 lowers), so a slug is GitHub's on every runtime.
        // Each entry is first, last, delta, step; on a runtime that has them they change nothing.
        private static readonly int[] MissingLower =
        {
            0x1C5, 0x1C5, 1, 1, 0x1C8, 0x1C8, 1, 1, 0x1CB, 0x1CB, 1, 1, 0x1F2, 0x1F2, 1, 1, 0x37F, 0x37F, 116, 1, 0x3F4,
            0x3F4, -60, 1, 0x524, 0x52E, 1, 2, 0x10C7, 0x10C7, 7264, 1, 0x10CD, 0x10CD, 7264, 1, 0x13A0, 0x13EF, 38864, 1,
            0x13F0, 0x13F5, 8, 1, 0x1C90, 0x1CBA, -3008, 1, 0x1CBD, 0x1CBF, -3008, 1, 0x1E9E, 0x1E9E, -7615, 1, 0x2126,
            0x2126, -7517, 1, 0x212A, 0x212A, -8383, 1, 0x212B, 0x212B, -8262, 1, 0x2C70, 0x2C70, -10782, 1, 0x2C7E, 0x2C7F,
            -10815, 1, 0x2CEB, 0x2CED, 1, 2, 0x2CF2, 0x2CF2, 1, 1, 0xA660, 0xA660, 1, 1, 0xA698, 0xA69A, 1, 2, 0xA78D,
            0xA78D, -42280, 1, 0xA790, 0xA792, 1, 2, 0xA796, 0xA7A8, 1, 2, 0xA7AA, 0xA7AA, -42308, 1, 0xA7AB, 0xA7AB,
            -42319, 1, 0xA7AC, 0xA7AC, -42315, 1, 0xA7AD, 0xA7AD, -42305, 1, 0xA7AE, 0xA7AE, -42308, 1, 0xA7B0, 0xA7B0,
            -42258, 1, 0xA7B1, 0xA7B1, -42282, 1, 0xA7B2, 0xA7B2, -42261, 1, 0xA7B3, 0xA7B3, 928, 1, 0xA7B4, 0xA7BE, 1, 2,
            0xA7C2, 0xA7C2, 1, 1, 0xA7C4, 0xA7C4, -48, 1, 0xA7C5, 0xA7C5, -42307, 1, 0xA7C6, 0xA7C6, -35384, 1, 0xA7C7,
            0xA7C9, 1, 2, 0xA7F5, 0xA7F5, 1, 1, 0x104B0, 0x104D3, 40, 1, 0x10C80, 0x10CB2, 64, 1, 0x118A0, 0x118BF, 32, 1,
            0x16E40, 0x16E5F, 32, 1, 0x1E900, 0x1E921, 34, 1
        };

        private static string Lower(string text)
        {
            var sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                int c = text[i];
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) c = char.ConvertToUtf32(text[i], text[++i]);
                for (int k = 0; k < MissingLower.Length; k += 4)
                    if (c >= MissingLower[k] && c <= MissingLower[k + 1] && (c - MissingLower[k]) % MissingLower[k + 3] == 0) { c += MissingLower[k + 2]; break; }
                if (c > 0xFFFF) sb.Append(char.ConvertFromUtf32(c)); else sb.Append((char)c);
            }
            return sb.ToString().ToLowerInvariant();
        }

        private static string Attr(string text) => Esc(text).Replace("\"", "&quot;");

        // Escape the characters that would otherwise start Markdown syntax inside inline text.
        private static string EscMd(string text)
        {
            var sb = new StringBuilder(text.Length);
            foreach (char ch in text)
            {
                if ("\\`*_[]<>|#&~".IndexOf(ch) >= 0) sb.Append('\\');
                sb.Append(ch);
            }
            return sb.ToString();
        }

        // A heading, caption or metadata value is one line: line breaks become spaces.
        private static string OneLine(string text) => text.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');

        private static string EscMdLine(string text) => EscMd(OneLine(text));

        // Block text: inline escapes, plus the line starts CommonMark would read as a list item ("- ", "+ ", "1. ") or a
        // setext underline ("---", "==="). Leading indentation is dropped, as Markdown shows it anyway: four spaces or a
        // tab would otherwise turn the line into a code block.
        private static string EscMdBlock(string text)
        {
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = EscMd(lines[i].TrimStart(' ', '\t'));
                int s = 0;
                while (s < line.Length && line[s] == ' ') s++;
                if (s < line.Length && (line[s] == '-' || line[s] == '+' || line[s] == '='))
                    line = line.Insert(s, "\\");
                else
                {
                    int d = s;
                    while (d < line.Length && line[d] >= '0' && line[d] <= '9') d++;
                    if (d > s && d < line.Length && (line[d] == '.' || line[d] == ')')) line = line.Insert(d, "\\");
                }
                lines[i] = line;
            }
            return string.Join("\n", lines);
        }

        private enum Kind { Toc, Heading, Paragraph, Bullets, Properties, Table, Figure, Code, Callout }

        private sealed class Block
        {
            public Block(Kind kind) => Kind = kind;
            public Kind Kind { get; }
            public string? Text { get; set; }
            public int Level { get; set; }
            public List<string>? Items { get; set; }
            public IReadOnlyList<string>? Headers { get; set; }
            public List<IReadOnlyList<string>>? Rows { get; set; }
            public string? Caption { get; set; }
            public string? Svg { get; set; }
            public byte[]? Png { get; set; }
            public string? Language { get; set; }
            public CalloutKind Callout { get; set; }
        }

        private readonly struct HeadingRef
        {
            public HeadingRef(string text, int level, string id) { Text = text; Level = level; Id = id; }
            public string Text { get; }
            public int Level { get; }
            public string Id { get; }
        }
    }
}
