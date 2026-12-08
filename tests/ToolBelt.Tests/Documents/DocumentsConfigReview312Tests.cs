using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using ToolBelt.Documents;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Documents
{
    /// <summary>Regressions from review round 312 (documents and configuration, twenty-first pass): each test failed before its fix.</summary>
    public sealed class DocumentsConfigReview312Tests
    {
        private static string Hex(string s) => string.Join(" ", s.Select(c => ((int)c).ToString("X4", CultureInfo.InvariantCulture)));

        // CommonMark's Unicode white space (spec 2.1): Zs, tab, LF, FF, CR. Nothing else, not U+0085 or VT.
        private static bool CmWhite(char c) => c == '\t' || c == '\n' || c == '\f' || c == '\r' || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator;

        // CommonMark's Unicode punctuation (spec 0.31): the P and S general categories.
        private static bool CmPunct(char c)
        {
            switch (CharUnicodeInfo.GetUnicodeCategory(c))
            {
                case UnicodeCategory.ConnectorPunctuation: case UnicodeCategory.DashPunctuation: case UnicodeCategory.OpenPunctuation:
                case UnicodeCategory.ClosePunctuation: case UnicodeCategory.InitialQuotePunctuation: case UnicodeCategory.FinalQuotePunctuation:
                case UnicodeCategory.OtherPunctuation: case UnicodeCategory.MathSymbol: case UnicodeCategory.CurrencySymbol:
                case UnicodeCategory.ModifierSymbol: case UnicodeCategory.OtherSymbol:
                    return true;
                default: return false;
            }
        }

        // Decodes one inline run as a reader does: a backslash before ASCII punctuation is the character, "&#xH;" is the
        // character it names, anything else is itself.
        private static string Decode(string md)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < md.Length; i++)
            {
                if (md[i] == '\\' && i + 1 < md.Length && md[i + 1] < 128 && char.IsPunctuation(md[i + 1]) | char.IsSymbol(md[i + 1])) { sb.Append(md[++i]); continue; }
                Match m = Regex.Match(md.Substring(i), "^&#[xX]([0-9A-Fa-f]{1,6});");
                if (m.Success) { sb.Append((char)int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)); i += m.Length - 1; continue; }
                sb.Append(md[i]);
            }
            return sb.ToString();
        }

        // ---------- MarkdownReport.Bold and Italic: edge white space ----------

        // What a CommonMark reader makes of a paragraph holding one span: the text it shows, or null when the markers do
        // not form emphasis (spec 6.2: the opening run must be left-flanking, the closing run right-flanking, with
        // CommonMark's white space and punctuation, and the line's edges counting as white space).
        private static string? ReadSpan(string md, string marker)
        {
            md = md.Trim(' ', '\t');   // a paragraph line's edge spaces and tabs are not content
            var runs = new List<int>();
            for (int i = 0; i < md.Length; i++)
            {
                if (md[i] == '\\') { i++; continue; }
                if (md[i] != '*') continue;
                int j = i;
                while (j < md.Length && md[j] == '*') j++;
                if (j - i != marker.Length) return null;
                runs.Add(i);
                i = j - 1;
            }
            if (runs.Count != 2) return null;
            int open = runs[0], close = runs[1], n = marker.Length;
            char before = open == 0 ? ' ' : md[open - 1], after = md[open + n];
            bool left = !CmWhite(after) && (!CmPunct(after) || CmWhite(before) || CmPunct(before));
            char last = md[close - 1], next = close + n == md.Length ? ' ' : md[close + n];
            bool right = !CmWhite(last) && (!CmPunct(last) || CmWhite(next) || CmPunct(next));
            if (!left || !right) return null;
            return Decode(md.Substring(0, open)) + Decode(md.Substring(open + n, close - open - n)) + Decode(md.Substring(close + n));
        }

        // Trim() put U+0085 and VT (white space to .NET, not to CommonMark) outside the markers as text, so a core ending
        // in punctuation left the marker unflanked: Italic("\u0085\"") showed a literal *"*. Over random strings of
        // letters, punctuation and every kind of white space, the span forms and a reader shows the text (its edge spaces
        // aside, which a paragraph drops).
        public void Markdown_SpanWithEdgeWhiteSpace_FormsAndKeepsTheText()
        {
            var rng = new Random(3121);
            const string alphabet = " \t\u0085\u000B\u000C\u00A0\u3000\u2007a\"){_%\u05D0*.";
            foreach (string fixedCase in new[] { "\u0085\"", ")\u05D0%\u0085", "\u000B{_)", "\u3000(x)\u3000", "\tx", "\u00A0a\u00A0" })
                foreach (string marker in new[] { "*", "**" })
                {
                    string md = marker == "*" ? MarkdownReport.Italic(fixedCase) : MarkdownReport.Bold(fixedCase);
                    Check.Equal(fixedCase.Trim(' '), ReadSpan(md, marker), Hex(fixedCase) + " -> " + md);
                }
            for (int trial = 0; trial < 20000; trial++)
            {
                var sb = new StringBuilder();
                for (int i = rng.Next(1, 7); i > 0; i--) sb.Append(alphabet[rng.Next(alphabet.Length)]);
                string text = sb.ToString();
                if (text.Trim().Length == 0) continue;   // an empty span is written as its white space alone
                string marker = trial % 2 == 0 ? "*" : "**";
                string md = marker == "*" ? MarkdownReport.Italic(text) : MarkdownReport.Bold(text);
                Check.Equal(text.Trim(' '), ReadSpan(md, marker), Hex(text) + " -> " + md);
            }
        }

        // ---------- MarkdownReport lists: a marker before a rule or a fence ----------

        // Width of the white space at line[pos..] from column col (a tab runs to the next multiple of 4), and where it ends.
        private static int Indent(string line, ref int pos, int col)
        {
            int w = 0;
            while (pos < line.Length && (line[pos] == ' ' || line[pos] == '\t')) { w += line[pos] == ' ' ? 1 : 4 - (col + w) % 4; pos++; }
            return w;
        }

        // True when a CommonMark reader shows nothing of an item whose first line, starting at column col, is line: the
        // line opens nested containers (list items, quotes) that end in nothing, a thematic break, a code fence or an empty
        // heading. Independent of the writer: block starts per spec 4.1, 4.2, 4.5, 5.1 and 5.2.
        private static bool LosesText(string line, int col)
        {
            int pos = 0;
            while (true)
            {
                int start = pos, w = Indent(line, ref pos, col);
                if (w >= 4) return false;   // indented code or a continuation: shown
                col += w;
                string rest = line.Substring(pos);
                if (rest.Length == 0) return true;
                if (Regex.IsMatch(rest, @"^(?:(?:-[ \t]*){3,}|(?:\*[ \t]*){3,}|(?:_[ \t]*){3,})$")) return true;
                if (Regex.IsMatch(rest, "^(?:```[^`]*|~~~.*)$")) return true;
                if (Regex.IsMatch(rest, @"^#{1,6}(?:[ \t]+#*)?[ \t]*$")) return true;
                if (rest[0] == '>')
                {
                    pos++; col++;
                    if (pos < line.Length && line[pos] == ' ') { pos++; col++; }
                    continue;
                }
                Match m = Regex.Match(rest, @"^(?:[-*+]|[0-9]{1,9}[.)])(?=[ \t]|$)");
                if (!m.Success) return false;
                pos += m.Length; col += m.Length;
                int after = pos, w2 = Indent(line, ref after, col);
                if (after == line.Length) return true;    // an empty item
                if (w2 >= 5) return false;               // content after one column, then indented code: shown
                pos = after; col += w2;
            }
        }

        // "2)\t---" became <li><hr/></li> and "1.    ~~~x" an empty fenced block nested in the item: the marker opened a
        // nested item and the rule or fence took its text. Over random single-line items built from markers, rules, fences
        // and words, a reader shows something of every item, in both kinds of list.
        public void Markdown_ItemStartingWithAMarkerThenARuleOrFence_KeepsItsText()
        {
            var rng = new Random(3122);
            string[] tokens = { "-", "*", "+", "1.", "2)", "---", "***", "_ _ _", "~~~x", "```", "a", "#", ">", ">---", "\t", " ", "   " };
            var items = new List<string> { "2)\t---", "1.    ~~~___>", "- ---", "> ***", ">---", "+ 2) ---", "1. > ```", "* -\t-\t-" };
            for (int trial = 0; trial < 6000; trial++)
            {
                var sb = new StringBuilder();
                for (int i = rng.Next(1, 5); i > 0; i--) sb.Append(tokens[rng.Next(tokens.Length)]).Append(rng.Next(3) == 0 ? "" : " ");
                if (sb.ToString().Trim().Length > 0) items.Add(sb.ToString());
            }
            foreach (string item in items)
            {
                string bullet = new MarkdownReport().BulletList(new[] { item }).ToString().TrimEnd('\n');
                string number = new MarkdownReport().NumberedList(new[] { item }).ToString().TrimEnd('\n');
                Check.True(bullet.StartsWith("- ", StringComparison.Ordinal) && number.StartsWith("1. ", StringComparison.Ordinal), bullet + " / " + number);
                Check.False(LosesText(bullet.Substring(2), 2), "bullet '" + item + "' -> " + bullet);
                Check.False(LosesText(number.Substring(3), 3), "numbered '" + item + "' -> " + number);
            }
        }

        // ---------- MarkdownReport.Table: a cell's edges ----------

        // JavaScript's trim (markdown-it) and .NET's white space, plus U+0085, which markdown-it also drops at a cell edge.
        private static bool GfmTrimmed(char c) => char.IsWhiteSpace(c) || c == '\uFEFF' || c == '\u0085'
            || c == '\u00A0' || c == '\u1680' || (c >= '\u2000' && c <= '\u200A') || c == '\u2028' || c == '\u2029' || c == '\u202F' || c == '\u205F' || c == '\u3000';

        // What a GFM reader shows for the one body cell of a one-column table: the cell trimmed of white space, then
        // decoded, with <br> as a line break.
        private static string ReadCell(string md)
        {
            string row = md.Split('\n')[2];
            Check.True(row.StartsWith("|", StringComparison.Ordinal) && row.EndsWith("|", StringComparison.Ordinal), row);
            string cell = row.Substring(1, row.Length - 2);
            int a = 0, b = cell.Length;
            while (a < b && GfmTrimmed(cell[a])) a++;
            while (b > a && GfmTrimmed(cell[b - 1])) b--;
            return Decode(cell.Substring(a, b - a).Replace("<br>", "\n"));
        }

        // A cell's edge form feed, U+3000 or U+0085 was trimmed away by GFM readers, and an edge U+2028 with it, where
        // the report breaks lines at U+2028 everywhere else. Over random cells, a reader shows the text, with every line
        // break as one and only edge spaces (padding) dropped.
        public void Markdown_TableCellEdges_AreKept()
        {
            var rng = new Random(3123);
            const string alphabet = " \t\f\u000B\u0085\u00A0\u3000\u2028\u2029\uFEFF\u2003a|\\<\n";
            var cells = new List<string> { "\f\U0001F600", "\u3000www.a.com", "1~}\u2028", "\u0085x", "x\u00A0", "\uFEFFx\uFEFF" };
            for (int trial = 0; trial < 5000; trial++)
            {
                var sb = new StringBuilder();
                for (int i = rng.Next(1, 7); i > 0; i--) sb.Append(alphabet[rng.Next(alphabet.Length)]);
                cells.Add(sb.ToString());
            }
            foreach (string cell in cells)
            {
                string md = new MarkdownReport().Table(new[] { "h" }, new[] { new[] { cell } }).ToString();
                string expected = cell.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\u2028', '\n').Replace('\u2029', '\n').Trim(' ');
                Check.Equal(expected, ReadCell(md), Hex(cell) + " -> " + md);
            }
        }

        // ---------- ReportTemplates.Comparison: infinities, NaN and signed formats ----------

        // The Change column's text for the one row, and whether the warning callout names the metric.
        private static (string Change, string Percent, bool Flagged, string Md) Compare(double a, double b, double flag = 5, string format = "G6")
        {
            string md = ReportTemplates.Comparison("C", "A", "B", new[] { new ComparisonRow("m", a, b) }, flag, format).ToMarkdown();
            string row = md.Split('\n').Single(l => l.StartsWith("| m |", StringComparison.Ordinal));
            string[] cells = row.Split(new[] { " | " }, StringSplitOptions.None);
            return (cells[3].Replace("\\", ""), cells[4].TrimEnd(' ', '|').Replace("\\", ""), Regex.IsMatch(md, @"metric\(s\) changed[^:]*: m "), md);
        }

        // An infinite baseline has no percent change, so Infinity -> 1 was never flagged ("No metric changed"), and
        // neither was 1 -> NaN or NaN -> 1; two equal infinities showed a change of "NaN". Over every pair of special and
        // ordinary values and thresholds: a row is flagged exactly when a reference says it changed past the threshold,
        // and "NaN" shows only for a row holding NaN.
        public void Comparison_InfinityAndNaN_AreFlaggedAsChanges()
        {
            double[] values = { double.PositiveInfinity, double.NegativeInfinity, double.NaN, 0, -0.0, 1, -1, 100, 1e308, -1e308 };
            foreach (double a in values)
                foreach (double b in values)
                    foreach (double flag in new[] { 0, 5, 1e6 })
                    {
                        bool changed;
                        if (a.Equals(b)) changed = false;                                    // NaN to NaN and 0 to -0 too
                        else if (a == 0 || double.IsInfinity(a) || double.IsNaN(a) || double.IsNaN(b)) changed = true;
                        else
                        {
                            double p = (b - a) / Math.Abs(a) * 100;
                            if (double.IsInfinity(b - a)) p = (b / Math.Abs(a) - Math.Sign(a)) * 100;
                            changed = flag > 0 ? Math.Abs(p) >= flag : p != 0;
                        }
                        var r = Compare(a, b, flag);
                        string label = $"{a} -> {b} at {flag}: {r.Change} / {r.Percent}";
                        Check.Equal(changed, r.Flagged, label);
                        if (!double.IsNaN(a) && !double.IsNaN(b)) Check.False(r.Change.Contains("NaN") || r.Percent.Contains("NaN"), label);
                        // Equal values from a baseline other than 0 changed by 0%, infinities too, not "n/a".
                        if (a.Equals(b) && a != 0 && !double.IsNaN(a))
                        {
                            Check.Equal(0.0, new ComparisonRow("m", a, b).PercentChange, label);
                            Check.False(r.Percent == "n/a", label);
                        }
                    }
        }

        // A format that writes its own sign ("+0.0;-0.0") got a second '+' ("++1.5"), and one that writes negatives without
        // a sign ("0.0;0.0") hid which way the change went. Over random changes and formats: at most one sign, and the
        // shown value read back has the change's sign.
        public void Comparison_SignedFormats_ShowOneSignTheRightWay()
        {
            var rng = new Random(3124);
            string[] formats = { "+0.0;-0.0", "+0.##;-0.##;0", "0.0;0.0", "G6", "0.00;(0.00)", "+0.0;(0.0)", "F2" };
            Check.Equal("+1.5", Compare(1, 2.5, format: "+0.0;-0.0").Change);
            Check.Equal("-1.5", Compare(2.5, 1, format: "0.0;0.0").Change);
            for (int trial = 0; trial < 3000; trial++)
            {
                string format = formats[rng.Next(formats.Length)];
                double a = Math.Round((rng.NextDouble() - 0.5) * 200, 2), b = Math.Round((rng.NextDouble() - 0.5) * 200, 2);
                string change = Compare(a, b, format: format).Change;
                string label = $"{a} -> {b} in '{format}': {change}";
                Check.False(change.StartsWith("++", StringComparison.Ordinal) || change.StartsWith("+-", StringComparison.Ordinal) || change.StartsWith("--", StringComparison.Ordinal), label);
                bool negative = change.StartsWith("-", StringComparison.Ordinal) || change.StartsWith("(", StringComparison.Ordinal);
                double shown = double.Parse(change.Trim('(', ')', '+', '-'), NumberStyles.Float, CultureInfo.InvariantCulture);
                if (shown == 0) continue;
                Check.Equal(b - a < 0, negative, label);
                Check.Equal(b - a > 0, change.StartsWith("+", StringComparison.Ordinal), label);
            }
        }
    }
}
