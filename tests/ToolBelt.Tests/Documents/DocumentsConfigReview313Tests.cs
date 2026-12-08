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
    /// <summary>Regressions from review round 313 (documents and configuration, twenty-second pass): each test failed before its fix.</summary>
    public sealed class DocumentsConfigReview313Tests
    {
        // ---------- MarkdownReport lists: a nested marker before indented code ----------

        // Width of the white space at line[pos..] from column col (a tab runs to the next multiple of 4), and where it ends.
        private static int Indent(string line, ref int pos, int col)
        {
            int w = 0;
            while (pos < line.Length && (line[pos] == ' ' || line[pos] == '\t')) { w += line[pos] == ' ' ? 1 : 4 - (col + w) % 4; pos++; }
            return w;
        }

        // True when a CommonMark reader turns some of an item's first line, starting at column col, into an indented code
        // block inside nested containers: a list marker followed by five or more columns before its content (spec 5.2), or
        // a quote marker followed by its optional space and then four more (spec 5.1, 4.4). Independent of the writer.
        private static bool CodeTakesText(string line, int col)
        {
            int pos = 0;
            Indent(line, ref pos, col);
            col += pos;
            while (pos < line.Length)
            {
                string rest = line.Substring(pos);
                int after;
                if (rest[0] == '>')
                {
                    pos++; col++;
                    after = pos;
                    int wq = Indent(line, ref after, col);
                    if (after < line.Length && wq - 1 >= 4) return true;
                    pos = after; col += wq;
                    continue;
                }
                Match m = Regex.Match(rest, @"^(?:[-*+]|[0-9]{1,9}[.)])(?=[ \t]|$)");
                if (!m.Success) return false;
                pos += m.Length; col += m.Length;
                after = pos;
                int w = Indent(line, ref after, col);
                if (after == line.Length) return false;
                if (w >= 5) return true;
                pos = after; col += w;
            }
            return false;
        }

        // "-\t\t_=" became an item holding a nested item holding <pre><code>_=: the round 312 check trimmed the white space
        // after a nested marker before looking at the content, and that white space made the content indented code. Over
        // random single-line items of markers, tabs, runs of spaces and text, no item's text becomes code, in both kinds of list.
        public void Markdown_ItemWithANestedMarkerThenWideWhiteSpace_IsNotCode()
        {
            var rng = new Random(3131);
            string[] tokens = { "-", "*", "+", "1.", "2)", ">", "\t", "\t\t", " ", "     ", "_=", "x", "~", ")" };
            var items = new List<string> { "-\t\t_=", "1)\t \t)", "+\t\t* =~", " * \t~-\t ", "*\t\t_~~+", " +\t\t+=", " + \t+~1)", " *\t\t))", "-      x", ">      x", "> -\t\tx" };
            for (int trial = 0; trial < 6000; trial++)
            {
                var sb = new StringBuilder();
                for (int i = rng.Next(1, 6); i > 0; i--) sb.Append(tokens[rng.Next(tokens.Length)]);
                if (sb.ToString().Trim().Length > 0) items.Add(sb.ToString());
            }
            foreach (string item in items)
            {
                string bullet = new MarkdownReport().BulletList(new[] { item }).ToString().TrimEnd('\n');
                string number = new MarkdownReport().NumberedList(new[] { item }).ToString().TrimEnd('\n');
                Check.True(bullet.StartsWith("- ", StringComparison.Ordinal) && number.StartsWith("1. ", StringComparison.Ordinal), bullet + " / " + number);
                Check.False(CodeTakesText(bullet.Substring(2), 2), "bullet '" + item + "' -> " + bullet);
                Check.False(CodeTakesText(number.Substring(3), 3), "numbered '" + item + "' -> " + number);
            }
        }

        // ---------- ReportTemplates.Comparison: the Change column's sign ----------

        private static string Change(double a, double b, string format)
        {
            string md = ReportTemplates.Comparison("C", "A", "B", new[] { new ComparisonRow("m", a, b) }, 5, format).ToMarkdown();
            string row = md.Split('\n').Single(l => l.StartsWith("| m |", StringComparison.Ordinal));
            return row.Split(new[] { " | " }, StringSplitOptions.None)[3].Replace("\\", "");
        }

        // The sign was found by searching the whole text: an exponent's '-' ("2.0E-3" for -0.002) or a '-' or '(' in a
        // label ("m-s", "(ms)") passed for a negative's sign, and a format's own '+' after a label ("'d='+0.0") got a second
        // '+' in front ("+d=+2.0"). Over random changes of every size in formats with labels, exponents and their own signs:
        // with the format's label text taken out, what is left is one number with exactly one sign the change's way
        // ('+' or '-' in front, parentheses, or an accounting '-' behind), and its size is the change's.
        public void Comparison_SignOfAChange_IsTheNumbersOwn()
        {
            var formats = new (string Format, string[] Labels)[]
            {
                ("0.0E+0;0.0E+0", new string[0]), ("0.00E+0;0.00E+0", new string[0]), ("0.0' (ms)';0.0' (ms)'", new[] { " (ms)" }),
                ("0.0;0.0' m-s'", new[] { " m-s" }), ("0.0;0.0' (est)'", new[] { " (est)" }), ("' '+0.0;' '-0.0", new[] { " " }),
                ("'d='+0.0;'d='-0.0", new[] { "d=" }), ("'C++ '0.0", new[] { "C++ " }), ("+0.0", new string[0]), ("+0.0;+0.0", new string[0]),
                ("0.0;0.0-", new string[0]), ("0.0;(0.0)", new string[0]), ("+0.0;-0.0", new string[0]), ("0.0;0.0", new string[0]), ("G6", new string[0]),
                ("E2", new string[0]), ("#.00;#.00", new string[0]), ("'n='0.0;'n='0.0", new[] { "n=" }),
            };
            Check.Equal("-2.0E-3", Change(1, 0.998, "0.0E+0;0.0E+0"));
            Check.Equal("d=+2.0", Change(8, 10, "'d='+0.0;'d='-0.0"));
            Check.Equal("-2.0 (ms)", Change(10, 8, "0.0' (ms)';0.0' (ms)'"));
            // The sign goes beside the number, not before a label; no digits (infinity) still gets one; NaN gets none.
            Check.Equal("n=-2.0", Change(10, 8, "'n='0.0;'n='0.0"));
            Check.Equal("C++ +2.0", Change(8, 10, "'C++ '0.0"));
            Check.Equal("-.50", Change(1, 0.5, "#.00;#.00"));
            Check.Equal("-1.0", Change(1, 0, "+0.0"));
            Check.Equal("+Infinity", Change(1, double.PositiveInfinity, "0.0"));
            Check.Equal("NaN", Change(1, double.NaN, "0.0"));
            var rng = new Random(3132);
            for (int trial = 0; trial < 6000; trial++)
            {
                var (format, labels) = formats[rng.Next(formats.Length)];
                double scale = Math.Pow(10, rng.Next(-5, 7));
                double a = Math.Round(rng.NextDouble() * 100, 2) * scale, b = a + (rng.NextDouble() - 0.5) * 2 * scale;
                double d = b - a;
                string change = Change(a, b, format);
                string label = $"{a} -> {b} in '{format}': {change}";
                string bare = change;
                foreach (string l in labels) bare = bare.Replace(l, "");
                Match m = Regex.Match(bare, @"^(?:([+-])(?<n>[0-9.]+(?:E[+-]?[0-9]+)?)|\((?<n>[0-9.]+)\)|(?<n>[0-9.]+)-)$");
                if (!m.Success)
                {
                    Check.True(Regex.IsMatch(bare, @"^[+-]?(?:0+(?:\.0*)?|\.0+)(?:E[+-]?0+)?$"), label);   // a change too small to show reads as 0
                    continue;
                }
                bool negative = m.Groups[1].Value == "-" || bare.StartsWith("(", StringComparison.Ordinal) || bare.EndsWith("-", StringComparison.Ordinal);
                double shown = double.Parse(m.Groups["n"].Value, NumberStyles.Float, CultureInfo.InvariantCulture);
                if (shown == 0) continue;
                Check.Equal(d < 0, negative, label);
                Check.True(Math.Abs(shown - Math.Abs(d)) <= 0.051 * Math.Abs(d) + 0.051, label);
            }
        }

        // Whether a change shows as zero was judged by its size in the positive section: in "0;0.000" a change of -0.4
        // showed "0" though .NET prints it "0.400", and in "0.000;0" a small negative change showed "-0". Over random
        // small changes in formats whose sections round differently: when every digit .NET prints is 0 the column shows the
        // format's zero, and otherwise it shows .NET's digits.
        public void Comparison_ChangeShowsAsZero_ByTheSectionItUses()
        {
            Check.Equal("-0.400", Change(1, 0.6, "0;0.000"));
            Check.Equal("0.000", Change(1, 0.9999, "0.000;0"));
            // A value of -0 in the A and B columns still shows as the format's zero, not "-0.0".
            string md = ReportTemplates.Comparison("C", "A", "B", new[] { new ComparisonRow("m", -0.0, -0.0) }, 5, "0.0").ToMarkdown();
            Check.True(md.Contains("| m | 0.0 | 0.0 |"), md);
            string[] formats = { "0;0.000", "0.000;0", "0.0", "P0", "0.0;0.00;'zero'", "0.00;0.0", "#,##0.0;(#,##0.000)", "F1", "E2" };
            var rng = new Random(3133);
            for (int trial = 0; trial < 4000; trial++)
            {
                string format = formats[rng.Next(formats.Length)];
                double a = Math.Round(rng.NextDouble() * 10, 3), b = a + (rng.NextDouble() - 0.5) * Math.Pow(10, rng.Next(-4, 1));
                double d = new ComparisonRow("m", a, b).Delta;
                string net = d.ToString(format, CultureInfo.InvariantCulture), change = Change(a, b, format);
                string label = $"{a} -> {b} ({d}) in '{format}': .NET '{net}', shown '{change}'";
                string digits = new string(net.Where(char.IsDigit).ToArray());
                if (digits.All(c => c == '0')) Check.Equal(0.0.ToString(format, CultureInfo.InvariantCulture), change, label);
                else Check.Equal(digits, new string(change.Where(char.IsDigit).ToArray()), label);
            }
        }
    }
}
