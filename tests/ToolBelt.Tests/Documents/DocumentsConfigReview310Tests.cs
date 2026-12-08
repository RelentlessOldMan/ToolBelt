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
    /// <summary>Regressions from review round 310 (documents and configuration, nineteenth pass): each test failed before its fix.</summary>
    public sealed class DocumentsConfigReview310Tests
    {
        // What a CommonMark reader shows for a code span (spec 6.1): the run of backticks opening it closes it, and one
        // space comes off each side when the inside starts and ends with U+0020 and is not all U+0020. Null when the
        // text is not one code span.
        private static string? ReadCodeSpan(string md)
        {
            int k = 0;
            while (k < md.Length && md[k] == '`') k++;
            if (k == 0 || md.Length < 2 * k || md.Substring(md.Length - k) != new string('`', k)) return null;
            if (md.Length > 2 * k && md[md.Length - k - 1] == '`') return null;   // the closing run is longer
            string inside = md.Substring(k, md.Length - 2 * k);
            for (int i = 0; i < inside.Length;)
            {
                int j = i;
                while (j < inside.Length && inside[j] == '`') j++;
                if (j - i == k) return null;   // closed early
                i = j > i ? j : i + 1;
            }
            if (inside.Length >= 2 && inside[0] == ' ' && inside[inside.Length - 1] == ' ' && inside.Any(c => c != ' '))
                inside = inside.Substring(1, inside.Length - 2);
            return inside;
        }

        // ---------- MarkdownReport.Code: spaces at the edges ----------

        // The padding test used Trim(), which strips every kind of white space, but CommonMark's "entirely spaces" means
        // U+0020 only: " \t " or "   " went out unpadded, and a reader took one space off each side. Over random
        // one-line strings of spaces, tabs, no-break spaces, letters and backticks, a reader shows exactly the text.
        public void Markdown_Code_EdgeSpacesAroundOtherWhiteSpace_AreKept()
        {
            var rng = new Random(3101);
            const string alphabet = " \t  a`";
            foreach (string fixedCase in new[] { " \t ", "   ", "  \t  ", " ", "   ", " a ", "\t" })
                Check.Equal(fixedCase, ReadCodeSpan(MarkdownReport.Code(fixedCase)), "'" + fixedCase + "'");
            for (int trial = 0; trial < 20000; trial++)
            {
                var sb = new StringBuilder();
                for (int i = rng.Next(1, 8); i > 0; i--) sb.Append(alphabet[rng.Next(alphabet.Length)]);
                string text = sb.ToString();
                string md = MarkdownReport.Code(text);
                string label = string.Join(" ", text.Select(c => ((int)c).ToString("X4", CultureInfo.InvariantCulture))) + " -> " + md;
                Check.Equal(text, ReadCodeSpan(md), label);
            }
        }

        // ---------- Durations: the sign in either form ----------

        public sealed class Timed { public TimeSpan T { get; set; } }

        private static TimeSpan? Env(string text)
        {
            try { return new EnvironmentVariables(n => n == "T" ? text : null).GetTimeSpan("T"); }
            catch (FormatException) { return null; }
        }

        private static TimeSpan? Bound(string text)
        {
            try { return ConfigBinder.Bind<Timed>(new Dictionary<string, string?> { ["T"] = text }).T; }
            catch (ConfigBindingException) { return null; }
        }

        // One grammar, two forms, and the sign handled two ways: the unit form took '+' ("+5s") where the colon form
        // refused it ("+00:00:05", TimeSpan has no plus), and EnvironmentVariables refused any '-' in the unit form
        // ("-0s") where the colon form refused only a value below zero ("-00:00:00" gave zero). Over random values, the
        // colon and unit spellings of one value with no sign, '+' or '-' agree in both classes: the binder gives the
        // signed value; EnvironmentVariables gives it unless it is below zero.
        public void Duration_SignInEitherForm_Agrees()
        {
            var rng = new Random(3102);
            for (int trial = 0; trial < 3000; trial++)
            {
                int h = rng.Next(4) == 0 ? 0 : rng.Next(24), m = rng.Next(4) == 0 ? 0 : rng.Next(60), sec = rng.Next(4) == 0 ? 0 : rng.Next(60);
                string sign = new[] { "", "+", "-" }[rng.Next(3)];
                var magnitude = new TimeSpan(h, m, sec);
                TimeSpan signed = sign == "-" ? -magnitude : magnitude;
                string colon = sign + h.ToString(CultureInfo.InvariantCulture) + ":" + m.ToString("D2", CultureInfo.InvariantCulture) + ":" + sec.ToString("D2", CultureInfo.InvariantCulture);
                string units = sign + (rng.Next(2) == 0
                    ? ((int)magnitude.TotalSeconds).ToString(CultureInfo.InvariantCulture) + "s"
                    : h.ToString(CultureInfo.InvariantCulture) + "h " + m.ToString(CultureInfo.InvariantCulture) + "m " + sec.ToString(CultureInfo.InvariantCulture) + "s");
                foreach (string text in new[] { colon, units })
                {
                    Check.Equal((TimeSpan?)signed, Bound(text), "binder '" + text + "'");
                    Check.Equal(signed < TimeSpan.Zero ? null : (TimeSpan?)signed, Env(text), "env '" + text + "'");
                }
            }
            // One sign only, in either form; white space may follow it.
            foreach (string text in new[] { "+-01:00:00", "++01:00:00", "+", "+ ", "-+5s", "++5s" })
            {
                Check.Equal((TimeSpan?)null, Bound(text), "binder '" + text + "'");
                Check.Equal((TimeSpan?)null, Env(text), "env '" + text + "'");
            }
            Check.Equal((TimeSpan?)TimeSpan.FromHours(1), Env("+ 01:00:00"));
            Check.Equal((TimeSpan?)TimeSpan.FromHours(1), Env("+ 1h"));
        }
    }
}
