using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using ToolBelt.Configuration;
using ToolBelt.Documents;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Documents
{
    /// <summary>Regressions from review round 309 (documents and configuration, eighteenth pass): each test failed before its fix.</summary>
    public sealed class DocumentsConfigReview309Tests
    {
        private static readonly Regex Shown = new Regex(@"\(((?:[^()\\]|\\.)*)\) Tj");

        // The strings each page's content stream shows, in order.
        private static List<List<string>> Pages(byte[] pdf)
        {
            var result = new List<List<string>>();
            string s = Encoding.GetEncoding(28591).GetString(pdf);
            for (int at = s.IndexOf("stream\n", StringComparison.Ordinal); at >= 0; at = s.IndexOf("stream\n", at + 1, StringComparison.Ordinal))
            {
                if (at >= 3 && s.Substring(at - 3, 3) == "end") continue;
                int start = at + 7, end = s.IndexOf("endstream", start, StringComparison.Ordinal);
                byte[] body = new byte[end - start];
                Array.Copy(pdf, start, body, 0, body.Length);
                string content;
                try
                {
                    using (var z = new DeflateStream(new MemoryStream(body, 2, body.Length - 2), CompressionMode.Decompress))
                    using (var r = new StreamReader(z, Encoding.GetEncoding(28591)))
                        content = r.ReadToEnd();
                }
                catch (InvalidDataException) { content = Encoding.GetEncoding(28591).GetString(body); }
                if (content.IndexOf(" Tj", StringComparison.Ordinal) < 0 && content.IndexOf(" re ", StringComparison.Ordinal) < 0) continue;
                result.Add(Shown.Matches(content).Cast<Match>().Select(m => m.Groups[1].Value).ToList());
            }
            return result;
        }

        // ---------- PdfWriter: a column group's label kept with its table ----------

        // Round 308's "Columns a-b of n" line was a plain paragraph drawn before the group's table, which then moved its
        // header and first row to the next page when they didn't fit: the label was left alone at the foot of the page
        // (48 of 70 fill counts stranded one). Over random fill and tables, a label is never the last thing on its page,
        // and the next string shown starts the group's first header.
        public void Pdf_ColumnGroupLabel_StaysWithItsTable()
        {
            var rng = new Random(3091);
            for (int trial = 0; trial < 120; trial++)
            {
                double fs = new[] { 8.0, 10, 12, 16 }[rng.Next(4)];
                var pdf = new PdfWriter(PdfPageSize.Letter, 36 + rng.Next(40), PdfFont.Helvetica, fs) { PageNumbers = rng.Next(2) == 0 };
                for (int i = rng.Next(0, 80); i > 0; i--) pdf.Paragraph("Filler line " + i.ToString(CultureInfo.InvariantCulture));
                int n = rng.Next(40, 160);
                var headers = Enumerable.Range(0, n).Select(c => "W" + c.ToString(CultureInfo.InvariantCulture)).ToArray();
                var rows = Enumerable.Range(0, rng.Next(0, 4)).Select(_ => (IReadOnlyList<string>)Enumerable.Range(0, n).Select(__ => "WW").ToArray()).ToList();
                pdf.Table(headers, rows);
                var pages = Pages(pdf.Build());
                int labels = 0;
                for (int p = 0; p < pages.Count; p++)
                {
                    var shown = pages[p].Where(t => !t.StartsWith("Page ", StringComparison.Ordinal)).ToList();
                    for (int i = 0; i < shown.Count; i++)
                    {
                        Match m = Regex.Match(shown[i], @"^Columns (\d+)-\d+ of \d+$");
                        if (!m.Success) continue;
                        labels++;
                        string label = $"trial {trial}: page {p + 1}: '{shown[i]}'";
                        Check.True(i + 1 < shown.Count, label + " is the last thing on its page");
                        // A narrow column wraps its header, so the next string starts it.
                        string first = "W" + (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) - 1).ToString(CultureInfo.InvariantCulture);
                        Check.True(shown[i + 1].Length > 0 && first.StartsWith(shown[i + 1], StringComparison.Ordinal), label + $": followed by '{shown[i + 1]}', not {first}");
                    }
                }
                Check.True(labels >= 2, $"trial {trial}: {n} columns at {fs} pt gave {labels} labels");
            }
        }

        // The same at the edge: the margin moves in small steps so the space left at the page foot scans every height
        // around the label, header and first row; a label taller than counted is still left behind in that window.
        public void Pdf_ColumnGroupLabel_StaysWithItsTable_AtEveryFootSpace()
        {
            var headers = Enumerable.Range(0, 45).Select(c => "W" + c.ToString(CultureInfo.InvariantCulture)).ToArray();
            var rows = new List<IReadOnlyList<string>> { Enumerable.Range(0, 45).Select(_ => "x").ToArray() };
            for (int k = 0; k < 40; k++)
                for (int fill = 30; fill <= 60; fill++)
                {
                    var pdf = new PdfWriter(PdfPageSize.Letter, 36 + k * 0.7, PdfFont.Helvetica, 10);
                    for (int i = 0; i < fill; i++) pdf.Paragraph("Filler");
                    pdf.Table(headers, rows);
                    foreach (var page in Pages(pdf.Build()))
                    {
                        int at = page.FindIndex(t => t.StartsWith("Columns ", StringComparison.Ordinal));
                        while (at >= 0)
                        {
                            // The group's first row (each cell "x", in no header) is on the label's page.
                            Check.True(page.Skip(at + 1).Contains("x"), $"margin {36 + k * 0.7}, {fill} lines: '{page[at]}' has no row under it on its page");
                            at = page.FindIndex(at + 1, t => t.StartsWith("Columns ", StringComparison.Ordinal));
                        }
                    }
                }
        }

        // ---------- Durations: an hour field past 23 ----------

        public sealed class Timed { public TimeSpan T { get; set; } }

        // TimeSpan reads "hh:mm:ss" with hh past 23 as "d:hh:mm", so "24:00:00" bound as 24 days, not 24 hours, in both
        // ConfigBinder and EnvironmentVariables (while "24:00" was refused). Over random colon strings: an hour field of
        // 0 to 23 gives those hours, minutes and seconds; past 23 it is refused; a "d." prefix still gives days.
        public void Duration_HourFieldPast23_IsRefused()
        {
            var rng = new Random(3092);
            for (int trial = 0; trial < 2000; trial++)
            {
                int h = rng.Next(3) == 0 ? rng.Next(24, 1000) : rng.Next(0, 24), m = rng.Next(60), sec = rng.Next(60);
                int days = rng.Next(3) == 0 ? rng.Next(1, 100) : 0;
                string hh = rng.Next(2) == 0 ? h.ToString(CultureInfo.InvariantCulture) : h.ToString("D2", CultureInfo.InvariantCulture);
                string text = (days > 0 ? days.ToString(CultureInfo.InvariantCulture) + "." : "") + hh + ":" + m.ToString("D2", CultureInfo.InvariantCulture) + ":" + sec.ToString("D2", CultureInfo.InvariantCulture);
                bool ok = h <= 23;
                var expected = new TimeSpan(days, h, m, sec);

                var env = new EnvironmentVariables(name => name == "T" ? text : null);
                TimeSpan? got = null;
                bool threw = false;
                try { got = env.GetTimeSpan("T"); } catch (FormatException) { threw = true; }
                Check.Equal(!ok, threw, $"env '{text}' gave {got}");
                if (ok) Check.Equal(expected, got!.Value, $"env '{text}'");

                Timed? bound = null;
                threw = false;
                try { bound = ConfigBinder.Bind<Timed>(new Dictionary<string, string?> { ["T"] = text }); } catch (ConfigBindingException) { threw = true; }
                Check.Equal(!ok, threw, $"binder '{text}' gave {bound?.T}");
                if (ok) Check.Equal(expected, bound!.T, $"binder '{text}'");
            }
            // The edge and signs: 23 is the last hour, and a sign doesn't change which fields are which.
            foreach (var (text, ok, expected) in new[]
            {
                ("23:59:59", true, new TimeSpan(23, 59, 59)), ("24:00:00", false, TimeSpan.Zero), ("024:00:00", false, TimeSpan.Zero),
                ("-23:00:00", true, TimeSpan.FromHours(-23)),
                ("-24:00:00", false, TimeSpan.Zero), ("+24:00:00", false, TimeSpan.Zero), ("1.24:00:00", false, TimeSpan.Zero),
            })
            {
                var env = new EnvironmentVariables(name => name == "T" ? text : null);
                if (ok)
                {
                    // EnvironmentVariables refuses a negative duration whatever its form.
                    if (expected < TimeSpan.Zero) Check.Throws<FormatException>(() => env.GetTimeSpan("T"), "env " + text);
                    else Check.Equal(expected, env.GetTimeSpan("T")!.Value, "env " + text);
                    Check.Equal(expected, ConfigBinder.Bind<Timed>(new Dictionary<string, string?> { ["T"] = text }).T, "binder " + text);
                }
                else
                {
                    Check.Throws<FormatException>(() => env.GetTimeSpan("T"), "env " + text);
                    Check.Throws<ConfigBindingException>(() => ConfigBinder.Bind<Timed>(new Dictionary<string, string?> { ["T"] = text }), "binder " + text);
                }
            }
        }

        // ---------- Scalars: NUL characters ----------

        [Flags] public enum Perm { None = 0, Read = 1, Write = 2, Exec = 4 }

        public sealed class Scalars
        {
            public int I { get; set; }
            public long L { get; set; }
            public byte B { get; set; }
            public decimal M { get; set; }
            public double D { get; set; }
            public Perm E { get; set; }
            public bool F { get; set; }
            public string S { get; set; } = "";
        }

        // Number parsing stops at a NUL, so "5" followed by NULs bound as 5 for int, byte and decimal, and as Read|Exec
        // for a [Flags] enum, in ConfigBinder and EnvironmentVariables, where "Red" or bool "1" so followed was refused.
        // Over random valid values with NULs put at the end, the start (after any whitespace) or inside: every scalar
        // type refuses them, and a string keeps them.
        public void Scalar_WithNul_IsRefused()
        {
            var rng = new Random(3093);
            string nul = ((char)0).ToString();
            var values = new (string Key, Func<string> Make)[]
            {
                ("I", () => rng.Next(-1000, 1000).ToString(CultureInfo.InvariantCulture)),
                ("L", () => ((long)rng.Next() * rng.Next()).ToString(CultureInfo.InvariantCulture)),
                ("B", () => rng.Next(0, 256).ToString(CultureInfo.InvariantCulture)),
                ("M", () => (rng.Next(-99999, 99999) / 100m).ToString(CultureInfo.InvariantCulture)),
                ("D", () => (rng.NextDouble() * 1000).ToString("R", CultureInfo.InvariantCulture)),
                ("E", () => rng.Next(2) == 0 ? rng.Next(0, 8).ToString(CultureInfo.InvariantCulture) : "Read"),
                ("F", () => rng.Next(2) == 0 ? "1" : "true"),
            };
            for (int trial = 0; trial < 700; trial++)
            {
                var (key, make) = values[trial % values.Length];
                string v = make();
                // The clean value binds: the refusal below is the NUL's doing.
                ConfigBinder.Bind<Scalars>(new Dictionary<string, string?> { [key] = v });
                string bad = rng.Next(3) switch
                {
                    0 => v + string.Concat(Enumerable.Repeat(nul, rng.Next(1, 4))),
                    1 => nul + v,
                    _ => v.Substring(0, v.Length / 2) + nul + v.Substring(v.Length / 2),
                };
                string label = key + " '" + bad.Replace(nul, "<NUL>") + "'";
                Check.Throws<ConfigBindingException>(() => ConfigBinder.Bind<Scalars>(new Dictionary<string, string?> { [key] = bad }), label);

                var env = new EnvironmentVariables(name => name == "X" ? bad : null);
                Action get = key switch
                {
                    "I" => () => env.GetInt("X"),
                    "L" => () => env.GetLong("X", 0),
                    "B" => () => env.GetInt("X"),
                    "M" => () => env.GetDouble("X"),
                    "D" => () => env.GetDouble("X"),
                    "E" => () => env.GetEnum("X", Perm.None),
                    _ => () => env.GetBool("X"),
                };
                Check.Throws<FormatException>(get, "env " + label);
            }
            Check.Equal("a" + nul + "b", ConfigBinder.Bind<Scalars>(new Dictionary<string, string?> { ["S"] = "a" + nul + "b" }).S);
        }
    }
}
