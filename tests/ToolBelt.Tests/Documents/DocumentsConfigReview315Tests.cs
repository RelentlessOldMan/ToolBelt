using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using ToolBelt.Configuration;
using ToolBelt.Documents;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Documents
{
    /// <summary>Regressions from review round 315 (documents and configuration, twenty-fourth pass): each test failed before its fix.</summary>
    public sealed class DocumentsConfigReview315Tests
    {
        // ---------- ReportTemplates.Comparison: a standard format with a long precision ----------

        private static string Change(double a, double b, string format)
        {
            string md = ReportTemplates.Comparison("C", "A", "B", new[] { new ComparisonRow("m", a, b) }, 5, format).ToMarkdown();
            string row = md.Split('\n').Single(l => l.StartsWith("| m |", StringComparison.Ordinal));
            return row.Split(new[] { " | " }, StringSplitOptions.None)[3].Replace("\\", "");
        }

        // A standard format was taken to have at most three digits, so .NET 8's "G0017", "N0002" and "F1000" went down the
        // custom path and a rise put its sign inside the specifier: "G+0217", "N+0022", "F1+002". Over random letters and
        // precisions of 0 to 6 digits (with leading zeros): when .NET reads the format as standard (it formats a number
        // differently from the same text with the letter quoted), the column is .NET's own text, with a '+' for a rise.
        public void Comparison_StandardFormatWithALongPrecision_IsDotNets()
        {
            if (!1.0.ToString("G0017", CultureInfo.InvariantCulture).StartsWith("G", StringComparison.Ordinal))
            {
                Check.Equal("+1.5", Change(0.5, 2, "G0017"));
                Check.Equal("+1.50", Change(0.5, 2, "N0002"));
                Check.Equal("-1.50", Change(2, 0.5, "N0002"));
            }
            var rng = new Random(3151);
            const string letters = "GNFEPCgnfepc";
            for (int trial = 0; trial < 3000; trial++)
            {
                var sb = new StringBuilder().Append(letters[rng.Next(letters.Length)]);
                for (int i = rng.Next(0, 7); i > 0; i--) sb.Append(rng.Next(3) == 0 ? '0' : (char)('0' + rng.Next(10)));
                string format = sb.ToString();
                if (format.Length > 1 && int.Parse(format.Substring(1), CultureInfo.InvariantCulture) > 40) continue;   // keep the text short
                string quoted = "'" + format[0] + "'" + format.Substring(1);
                double a = Math.Round(rng.NextDouble() * 100, 2), b = a + (rng.NextDouble() - 0.5) * 20;
                double d = new ComparisonRow("m", a, b).Delta;
                string net = d.ToString(format, CultureInfo.InvariantCulture);
                if (new string(net.Where(char.IsDigit).ToArray()).All(c => c == '0')) continue;
                if (net == d.ToString(quoted, CultureInfo.InvariantCulture))
                {
                    // Custom on this runtime (.NET Framework reads "F100" so): the letter and digits 1-9 are text, and a
                    // rise's '+' goes before the first '0', where .NET puts a fall's '-' in front.
                    int p = format.IndexOf('0');
                    if (p < 0) continue;
                    string custom = d < 0 ? net : Math.Abs(d).ToString(format.Insert(p, "+"), CultureInfo.InvariantCulture);
                    Check.Equal(custom, Change(a, b, format), $"{a} -> {b} in custom '{format}'");
                    continue;
                }
                Check.Equal(d < 0 ? net : "+" + net, Change(a, b, format), $"{a} -> {b} in '{format}'");
            }
        }

        // ---------- ConfigBinder and EnvironmentVariables: enum names that differ only in case ----------

        private enum Pair { m = 1, M = 2 }

        [Flags]
        private enum Bits { ab = 1, AB = 2, Cd = 4 }

        private sealed class Options
        {
            public Pair P { get; set; }
            public Bits F { get; set; }
        }

        private static Dictionary<string, string?> D(string key, string value) => new Dictionary<string, string?> { [key] = value };

        // The reference: each comma-separated name is the member spelled exactly, else the only one matching ignoring case;
        // a number is its bits; a name matching several members ignoring case (and none exactly), or none, is refused.
        private static Bits? Reference(string text)
        {
            int bits = 0;
            foreach (string raw in text.Split(','))
            {
                string t = raw.Trim();
                if (t.Length > 0 && char.IsDigit(t[0])) { bits |= int.Parse(t, CultureInfo.InvariantCulture); continue; }
                var exact = Enum.GetNames(typeof(Bits)).Where(n => n == t).ToList();
                var loose = Enum.GetNames(typeof(Bits)).Where(n => string.Equals(n, t, StringComparison.OrdinalIgnoreCase)).ToList();
                string? name = exact.Count == 1 ? exact[0] : loose.Count == 1 ? loose[0] : null;
                if (name == null) return null;
                bits |= (int)Enum.Parse(typeof(Bits), name);
            }
            return (Bits)bits;
        }

        // Enum.Parse(ignoreCase: true) takes the first member matching ignoring case, so "M" of { m, M } bound as m with no
        // error, in ConfigBinder and EnvironmentVariables.GetEnum alike. Over random flag lists of exact, other-case and
        // ambiguous names and numbers, both bind what the reference does, and refuse what it refuses.
        public void Enum_NamesDifferingOnlyInCase_BindTheExactMember()
        {
            Check.Equal(Pair.M, ConfigBinder.Bind<Options>(D("P", "M")).P);
            Check.Equal(Pair.m, ConfigBinder.Bind<Options>(D("P", "m")).P);
            Check.Equal(Pair.M, new EnvironmentVariables(n => n == "P" ? "M" : null).GetEnum("P", Pair.m));
            Check.Equal(Bits.AB | Bits.Cd, ConfigBinder.Bind<Options>(D("F", "AB, cd")).F);
            Check.Throws<ConfigBindingException>(() => ConfigBinder.Bind<Options>(D("F", "Ab")));
            Check.Throws<FormatException>(() => new EnvironmentVariables(n => n == "F" ? "Ab" : null).GetEnum("F", Bits.Cd));
            string[] tokens = { "ab", "AB", "Ab", "aB", "cd", "CD", "Cd" }, numbers = { "1", "2", "4", "6", "7" };
            var rng = new Random(3152);
            for (int trial = 0; trial < 2000; trial++)
            {
                // .NET reads a number alone, never inside a list of names, so a number stands alone here.
                string text = rng.Next(5) == 0 ? numbers[rng.Next(numbers.Length)]
                    : string.Join(", ", Enumerable.Range(0, rng.Next(1, 4)).Select(_ => tokens[rng.Next(tokens.Length)]));
                Bits? want = Reference(text);
                Bits? bound;
                try { bound = ConfigBinder.Bind<Options>(D("F", text)).F; }
                catch (ConfigBindingException) { bound = null; }
                Check.Equal(want, bound, "ConfigBinder '" + text + "'");
                Bits? got;
                try { got = new EnvironmentVariables(n => n == "F" ? text : null).GetEnum("F", Bits.Cd); }
                catch (FormatException) { got = null; }
                Check.Equal(want, got, "GetEnum '" + text + "'");
            }
        }

        // ---------- HtmlReport and ReportBuilder.ToHtml: noncharacters ----------

        private static bool Noncharacter(int cp) => (cp >= 0xFDD0 && cp <= 0xFDEF) || (cp & 0xFFFE) == 0xFFFE;

        // The escapes turned controls, NUL and lone surrogates into U+FFFD as HTML5 parse errors, but wrote noncharacters
        // (U+FFFE, U+FDD0, U+1FFFE, U+10FFFF) raw, and a strict parser refused the whole document. Over random text of
        // noncharacters, their neighbours and ordinary characters, both writers show each noncharacter as U+FFFD and
        // everything else as it was.
        public void Html_Noncharacters_BecomeTheReplacementCharacter()
        {
            int[] points = { 'a', 'b', 0xFFFE, 0xFFFF, 0xFDD0, 0xFDEF, 0xFDCF, 0xFDF0, 0xFFFD, 0xFFFC, 0x1FFFE, 0x1FFFF, 0x10FFFF, 0x10FFFD, 0x1F600, 0xEFFFE };
            var rng = new Random(3153);
            for (int trial = 0; trial < 1000; trial++)
            {
                var text = new StringBuilder("x");
                var want = new StringBuilder("x");
                for (int i = rng.Next(1, 8); i > 0; i--)
                {
                    int cp = points[rng.Next(points.Length)];
                    text.Append(char.ConvertFromUtf32(cp));
                    want.Append(Noncharacter(cp) ? "&#xFFFD;" : char.ConvertFromUtf32(cp));
                }
                string html = new HtmlReport().Paragraph(text.ToString()).ToString();
                Check.True(html.Contains(want.ToString()), "HtmlReport: " + want);
                string built = new ReportBuilder("T").Heading(text.ToString()).ToHtml();          // headings go through its own escape
                Check.True(built.Contains(want.ToString()), "ReportBuilder: " + want);
                foreach (string page in new[] { html, built })
                    for (int i = 0; i < page.Length; i++)
                    {
                        int cp = char.IsHighSurrogate(page[i]) && i + 1 < page.Length ? char.ConvertToUtf32(page[i], page[++i]) : page[i];
                        Check.False(Noncharacter(cp), "raw noncharacter in " + want);
                    }
            }
        }
    }
}
