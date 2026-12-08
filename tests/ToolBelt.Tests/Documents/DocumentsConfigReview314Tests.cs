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
    /// <summary>Regressions from review round 314 (documents and configuration, twenty-third pass): each test failed before its fix.</summary>
    public sealed class DocumentsConfigReview314Tests
    {
        // ---------- MarkdownReport lists: a continuation line led by white space ----------

        // A continuation line's leading white space was written as it was: a tab after the item's pad reached only one or two
        // columns past the content column, so "\t```" opened a fence that took the text, "\t---" made the line above a
        // heading, and four spaces after a blank line or a heading made indented code. CommonMark reads a line indented less than four
        // columns from the content column by its first character, so over random items every continuation line has at most
        // three spaces and no tab there, and a line that had a tab or four spaces is, with its references read back, its own.
        public void Markdown_ContinuationLineLedByWhiteSpace_KeepsItsText()
        {
            Check.Equal("- a\n  &#x9;```~~~ab", new MarkdownReport().BulletList(new[] { "a\n\t```~~~ab" }).ToString().TrimEnd('\n'));
            Check.Equal("1. a\n   &#x9;---", new MarkdownReport().NumberedList(new[] { "a\n\t---" }).ToString().TrimEnd('\n'));
            Check.Equal("- x\n\n  &#x20;&#x20;&#x20;&#x20;&#x20;q", new MarkdownReport().BulletList(new[] { "x\n\n     q" }).ToString().TrimEnd('\n'));
            var rng = new Random(3141);
            string[] tokens = { "\t", " ", "    ", "```", "~~~", "---", "===", "# ", "> ", "- ", "1. ", "a", "b", "\n", "\n\n" };
            for (int trial = 0; trial < 6000; trial++)
            {
                var sb = new StringBuilder("x");
                for (int i = rng.Next(2, 9); i > 0; i--) sb.Append(tokens[rng.Next(tokens.Length)]);
                string item = sb.ToString();
                bool numbered = rng.Next(2) == 0;
                int pad = numbered ? 3 : 2;
                var md = new MarkdownReport();
                string text = (numbered ? md.NumberedList(new[] { item }) : md.BulletList(new[] { item })).ToString().TrimEnd('\n');
                string[] want = item.Trim().Replace("\r\n", "\n").Split('\n'), got = text.Split('\n');
                Check.Equal(want.Length, got.Length, item);
                for (int i = 1; i < got.Length; i++)
                {
                    if (want[i].Trim().Length == 0) continue;
                    string label = $"'{item}' line {i}: '{got[i]}'";
                    Check.True(got[i].StartsWith(new string(' ', pad), StringComparison.Ordinal), label);
                    string line = got[i].Substring(pad);
                    int k = 0;
                    while (k < line.Length && line[k] == ' ') k++;
                    Check.True(k <= 3 && (k == line.Length || line[k] != '\t'), label);
                    k = 0;
                    while (k < want[i].Length && (want[i][k] == ' ' || want[i][k] == '\t')) k++;
                    if (k == 0 || (k <= 3 && want[i].IndexOf('\t', 0, k) < 0)) continue;
                    Check.Equal(want[i], line.Replace("&#x20;", " ").Replace("&#x9;", "\t"), label);
                }
            }
        }

        // ---------- ReportTemplates.Comparison: the Change column's sign, read from the format ----------

        private static string Change(double a, double b, string format)
        {
            string md = ReportTemplates.Comparison("C", "A", "B", new[] { new ComparisonRow("m", a, b) }, 5, format).ToMarkdown();
            string row = md.Split('\n').Single(l => l.StartsWith("| m |", StringComparison.Ordinal));
            return row.Split(new[] { " | " }, StringSplitOptions.None)[3].Replace("\\", "");
        }

        // The round 313 rule found the number in the text: a digit in a label ("'v2 '0.0") passed for its start and took the
        // sign ("v+2 1.5"), and the currency symbol between "C"'s '(' and the number hid the '(' so a '-' went in as well.
        // A single section that writes its own '-' got .NET's too ("--1.0"). The sign is now read from the format. For a
        // standard format the column is .NET's text, with a '+' for a rise. For custom formats with digits, signs and
        // parentheses in their labels: with the labels taken out, one number with one sign the change's way is left.
        public void Comparison_SignOfAChange_IsReadFromTheFormat()
        {
            Check.Equal("(\u00A41.50)", Change(2, 0.5, "C"));
            Check.Equal("+\u00A41.50", Change(0.5, 2, "C"));
            Check.Equal("v2 +1.5", Change(8, 9.5, "'v2 '0.0"));
            Check.Equal("Q1: +1.5", Change(8, 9.5, "'Q1: '0.0"));
            Check.Equal("CO2 +1.50", Change(8, 9.5, "'CO2 '0.00"));
            Check.Equal("v2 -1.5", Change(9.5, 8, "'v2 '0.0;'v2 '0.0"));
            Check.Equal("-1.0", Change(1, 0, "-0.0"));
            Check.Equal("+1.0", Change(0, 1, "-0.0"));
            Check.Equal("-1.0", Change(1, 0, "+0.0;+0.0"));
            // A single section is signed by .NET in front; a Unicode minus is a sign; an empty second section is no section.
            Check.Equal("-n=2.0", Change(10, 8, "'n='0.0"));
            Check.Equal("\u22121.0", Change(1, 0, "0.0;\u22120.0"));
            Check.Equal("-1.0", Change(1, 0, "0.0;;'z'"));
            // A ';' in quotes splits nothing, and the sign goes before a leading '.'.
            Check.Equal("a;b +1.5", Change(8, 9.5, "'a;b '0.0;'a;b '0.0"));
            Check.Equal("-.50", Change(1, 0.5, ".00;.00"));
            string[] standard = { "C", "C0", "N2", "P1", "E2", "G6", "F1", "R" };
            var formats = new (string Format, string[] Labels)[]
            {
                ("'v2 '0.0", new[] { "v2 " }), ("'Q1: '0.0;'Q1: '0.0", new[] { "Q1: " }), ("'CO2 '0.00' m3'", new[] { "CO2 ", " m3" }),
                ("0.0' (n=3)';0.0' (n=3)'", new[] { " (n=3)" }), ("'x-1 '0.0;'x-1 '(0.0)", new[] { "x-1 " }), ("\\2\\-0.0;\\2\\-0.0", new[] { "2-" }),
                ("\"E+0 \"0.0;\"E+0 \"0.0", new[] { "E+0 " }), ("'(9) '+0.0;'(9) '-0.0", new[] { "(9) " }), ("0.0E+0' s2'", new[] { " s2" }),
                ("-0.0", new string[0]), ("+0.0;+0.0", new string[0]), ("-0.0;-0.0", new string[0]), ("#,##0.0;(#,##0.0)", new string[0]),
                ("'a;b '0.0;'a;b '0.0", new[] { "a;b " }), ("#.00;#.00", new string[0]), ("0.0;", new string[0]),
            };
            var rng = new Random(3142);
            for (int trial = 0; trial < 6000; trial++)
            {
                double scale = Math.Pow(10, rng.Next(-3, 6));
                double a = Math.Round(rng.NextDouble() * 100, 2) * scale, b = a + (rng.NextDouble() - 0.5) * 2 * scale;
                double d = new ComparisonRow("m", a, b).Delta;
                if (trial % 3 == 0)
                {
                    string sf = standard[rng.Next(standard.Length)], net = d.ToString(sf, CultureInfo.InvariantCulture);
                    if (new string(net.Where(char.IsDigit).ToArray()).All(c => c == '0')) continue;
                    Check.Equal(d < 0 ? net : "+" + net, Change(a, b, sf), $"{a} -> {b} in '{sf}'");
                    continue;
                }
                var (format, labels) = formats[rng.Next(formats.Length)];
                string change = Change(a, b, format);
                string label = $"{a} -> {b} in '{format}': {change}";
                string bare = change;
                foreach (string l in labels) bare = bare.Replace(l, "");
                bare = bare.Replace(",", "");
                Match m = Regex.Match(bare, @"^(?:([+-])(?<n>[0-9.]+(?:E[+-]?[0-9]+)?)|\((?<n>[0-9.]+)\))$");
                if (!m.Success)
                {
                    Check.True(Regex.IsMatch(bare, @"^[+-]?(?:0+(?:\.0*)?|\.0+)(?:E[+-]?0+)?$"), label);
                    continue;
                }
                double shown = double.Parse(m.Groups["n"].Value, NumberStyles.Float, CultureInfo.InvariantCulture);
                if (shown == 0) continue;
                Check.Equal(d < 0, m.Groups[1].Value == "-" || bare.StartsWith("(", StringComparison.Ordinal), label);
                Check.True(Math.Abs(shown - Math.Abs(d)) <= 0.051 * Math.Abs(d) + 0.051, label);
            }
        }
    }
}
