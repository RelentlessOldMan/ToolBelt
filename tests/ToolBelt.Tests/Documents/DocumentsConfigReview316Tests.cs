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
    /// <summary>Regressions from review round 316 (documents and configuration, twenty-fifth pass): each test failed before its fix.</summary>
    public sealed class DocumentsConfigReview316Tests
    {
        // ---------- ConfigBinder and EnvironmentVariables: enum names matched ignoring case, the same on both runtimes ----------

        private enum Letters { µx = 1, σx = 2, Ǆa = 3, Ab = 4, ſt = 5, Μy = 6, ǅb = 7 }

        private sealed class Options
        {
            public Letters L { get; set; }
        }

        // The case pairs .NET Framework 4.8 and .NET 8 agree on; one-way mappings (µ to Μ, ς to Σ, ſ to S, ǅ to Ǆ) are
        // left out, so those letters match only themselves.
        private static readonly string[] Classes = { "aA", "bB", "sS", "tT", "xX", "yY", "Μμ", "Σσ", "Ǆǆ" };

        // What each letter of a member may be respelled as: its class, and the letters one runtime alone folds with it.
        private static readonly Dictionary<char, string> Variants = new Dictionary<char, string>
        {
            ['µ'] = "µΜμ", ['Μ'] = "Μμµ", ['σ'] = "σΣς", ['Ǆ'] = "Ǆǅǆ", ['ǅ'] = "ǅǄǆ", ['ſ'] = "ſsS",
            ['x'] = "xX", ['a'] = "aA", ['A'] = "Aa", ['b'] = "bB", ['t'] = "tT", ['y'] = "yY",
        };

        private static bool Same(char x, char y) => x == y || Classes.Any(c => c.IndexOf(x) >= 0 && c.IndexOf(y) >= 0);

        // OrdinalIgnoreCase follows the runtime's tables, so "Μx" bound the member µx on .NET 8 and was refused on .NET
        // Framework 4.8 (round 315's MemberNames). Keys were made to agree in an earlier round; enum names now match by
        // the same rule. Over random respellings of each member, both binders take the member whose letters all pair up in
        // the agreed table, and refuse the rest, on whichever runtime runs the test.
        public void Enum_NameMatchedIgnoringCase_SameOnEveryRuntime()
        {
            Check.Equal(Letters.µx, ConfigBinder.Bind<Options>(new Dictionary<string, string?> { ["L"] = "µX" }).L);
            Check.Throws<ConfigBindingException>(() => ConfigBinder.Bind<Options>(new Dictionary<string, string?> { ["L"] = "Μx" }));
            Check.Throws<FormatException>(() => new EnvironmentVariables(n => n == "L" ? "μx" : null).GetEnum("L", Letters.Ab));
            Check.Equal(Letters.Ǆa, new EnvironmentVariables(n => n == "L" ? "ǆA" : null).GetEnum("L", Letters.Ab));
            var rng = new Random(3161);
            string[] names = Enum.GetNames(typeof(Letters));
            for (int trial = 0; trial < 3000; trial++)
            {
                string member = names[rng.Next(names.Length)];
                string text = new string(member.Select(c => Variants[c][rng.Next(Variants[c].Length)]).ToArray());
                string[] matches = names.Where(n => n == text).ToArray();
                if (matches.Length == 0) matches = names.Where(n => n.Length == text.Length && n.Zip(text, Same).All(b => b)).ToArray();
                Letters? want = matches.Length == 1 ? (Letters)Enum.Parse(typeof(Letters), matches[0]) : (Letters?)null;
                Letters? bound;
                try { bound = ConfigBinder.Bind<Options>(new Dictionary<string, string?> { ["L"] = text }).L; }
                catch (ConfigBindingException) { bound = null; }
                Check.Equal(want, bound, "ConfigBinder '" + text + "'");
                Letters? got;
                try { got = new EnvironmentVariables(n => n == "L" ? text : null).GetEnum("L", Letters.Ab); }
                catch (FormatException) { got = null; }
                Check.Equal(want, got, "GetEnum '" + text + "'");
            }
        }

        // ---------- MarkdownReport: a code block's language hint ----------

        private static readonly Dictionary<string, string> Named = new Dictionary<string, string> { ["amp"] = "&", ["copy"] = "©", ["lt"] = "<" };

        // CommonMark's reading of an info string: a backslash before ASCII punctuation escapes it, and a character
        // reference (named, decimal or hex) is decoded; anything else is literal.
        private static string ReadInfo(string s)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\' && i + 1 < s.Length && s[i + 1] < 0x80 && (char.IsPunctuation(s[i + 1]) || char.IsSymbol(s[i + 1]))) { sb.Append(s[++i]); continue; }
                if (c == '&')
                {
                    int semi = s.IndexOf(';', i);
                    if (semi > i + 1)
                    {
                        string body = s.Substring(i + 1, semi - i - 1);
                        string? text = null;
                        if (body.StartsWith("#x", StringComparison.OrdinalIgnoreCase) && body.Length > 2
                            && int.TryParse(body.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int h)) text = char.ConvertFromUtf32(h);
                        else if (body.StartsWith("#", StringComparison.Ordinal) && body.Length > 1 && body.Skip(1).All(char.IsDigit)
                            && int.TryParse(body.Substring(1), NumberStyles.None, CultureInfo.InvariantCulture, out int d)) text = char.ConvertFromUtf32(d);
                        else if (Named.TryGetValue(body, out string? n)) text = n;
                        if (text != null) { sb.Append(text); i = semi; continue; }
                    }
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        // The language was written into the fence line as given, and a reader decodes escapes and entities there: "c\#"
        // read as "c#", "x&amp;y" as "x&y", "&copy;" as "©". Over random hints built from backslashes, entities, '&', '#'
        // and ';', the fence line reads back as the hint, in MarkdownReport and ReportBuilder.ToMarkdown alike.
        public void Markdown_CodeBlockLanguage_ReadsBackAsWritten()
        {
            Check.Equal("```c\\\\#\ncode\n```\n", new MarkdownReport().CodeBlock("code", "c\\#").ToString());
            Check.Equal("```x\\&amp;y\n```\n", new MarkdownReport().CodeBlock("", "x&amp;y").ToString());
            string[] tokens = { "a", "c", "#", "&", ";", "\\", "\\\\", "&amp;", "&#65;", "&#x41;", "&copy;", "&lt;", "amp", "+", "-", "x" };
            var rng = new Random(3162);
            for (int trial = 0; trial < 4000; trial++)
            {
                string hint = "h" + string.Concat(Enumerable.Range(0, rng.Next(1, 8)).Select(_ => tokens[rng.Next(tokens.Length)]));
                string md = new MarkdownReport().CodeBlock("code", hint).ToString();
                Check.Equal(hint, ReadInfo(md.Substring(3, md.IndexOf('\n') - 3)), "MarkdownReport '" + hint + "'");
                string built = new ReportBuilder("T").Code("code", hint).ToMarkdown();
                string line = built.Split('\n').Single(l => l.StartsWith("```", StringComparison.Ordinal) && l.Length > 3);
                Check.Equal(hint, ReadInfo(line.Substring(3)), "ReportBuilder '" + hint + "'");
            }
        }
    }
}
