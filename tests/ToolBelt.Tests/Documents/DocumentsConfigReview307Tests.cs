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
    /// <summary>Regressions from review round 307 (documents and configuration, sixteenth pass): each test failed before its fix.</summary>
    public sealed class DocumentsConfigReview307Tests
    {
        private static readonly Regex Show = new Regex(@"BT /(F\d) ([0-9.]+) Tf ([-0-9.]+) ([-0-9.]+) Td \(((?:[^()\\]|\\.)*)\) Tj ET");
        private static readonly Regex Box = new Regex(@"([-0-9.]+) ([-0-9.]+) ([-0-9.]+) ([-0-9.]+) re [fS]");

        private static double D(string s) => double.Parse(s, CultureInfo.InvariantCulture);

        private static List<string> Streams(byte[] pdf)
        {
            var result = new List<string>();
            string s = Encoding.GetEncoding(28591).GetString(pdf);
            for (int at = s.IndexOf("stream\n", StringComparison.Ordinal); at >= 0; at = s.IndexOf("stream\n", at + 1, StringComparison.Ordinal))
            {
                if (at >= 3 && s.Substring(at - 3, 3) == "end") continue;
                int start = at + 7, end = s.IndexOf("endstream", start, StringComparison.Ordinal);
                byte[] body = new byte[end - start];
                Array.Copy(pdf, start, body, 0, body.Length);
                try
                {
                    using (var z = new DeflateStream(new MemoryStream(body, 2, body.Length - 2), CompressionMode.Decompress))
                    using (var r = new StreamReader(z, Encoding.GetEncoding(28591)))
                        result.Add(r.ReadToEnd());
                }
                catch (InvalidDataException) { result.Add(Encoding.GetEncoding(28591).GetString(body)); }
            }
            return result;
        }

        // ---------- PdfWriter: the page-number label ----------

        // The label's baseline was max(12, margin / 2) while the body ran down to the margin, so under a margin of about
        // 18 pt the last line was drawn over it (margin 10: body baseline 13.65, label 12). Graded by the standard fonts'
        // metrics: no body glyph reaches below its baseline by more than 0.217 of its size, no label glyph above its
        // baseline by more than 0.718 of its size, and no box (code bar, table cell) reaches below the label's top.
        public void Pdf_PageNumbers_BodyClearsTheLabel()
        {
            var rng = new Random(307);
            foreach (PdfFont font in new[] { PdfFont.Courier, PdfFont.Helvetica, PdfFont.TimesRoman })
                foreach (double margin in new[] { 0.0, 5, 10, 18, 30, 54 })
                    foreach (double fs in new[] { 6.0, 11, 30 })
                    {
                        var pdf = new PdfWriter(PdfPageSize.Letter, margin, font, fs) { PageNumbers = true };
                        for (int i = 0; i < 40; i++)
                        {
                            switch (rng.Next(5))
                            {
                                case 0: pdf.Heading("Heading gjpqy " + i); break;
                                case 1: pdf.Code(string.Join("\n", Enumerable.Range(0, rng.Next(1, 12)).Select(k => "code gjpqy " + k))); break;
                                case 2: pdf.Table(new[] { "A", "B" }, Enumerable.Range(0, rng.Next(1, 15)).Select(k => new[] { "cell gjpqy " + k, "x" })); break;
                                case 3: pdf.BulletList(Enumerable.Range(0, rng.Next(1, 8)).Select(k => "item gjpqy " + k)); pdf.Space(rng.Next(0, 40)); pdf.HorizontalRule(); break;
                                default: pdf.Paragraph(string.Join(" ", Enumerable.Range(0, rng.Next(10, 200)).Select(k => "word gjpqy"))); break;
                            }
                        }
                        string label = $"{font} margin {margin} size {fs}";
                        int pages = 0;
                        foreach (string content in Streams(pdf.Build()))
                        {
                            Match footer = Show.Matches(content).Cast<Match>().LastOrDefault(m => m.Groups[5].Value.StartsWith("Page ", StringComparison.Ordinal));
                            if (footer == null) continue;
                            pages++;
                            double top = D(footer.Groups[4].Value) + 0.718 * D(footer.Groups[2].Value);
                            foreach (Match m in Show.Matches(content))
                            {
                                if (m.Index == footer.Index) continue;
                                double low = D(m.Groups[4].Value) - 0.217 * D(m.Groups[2].Value);
                                Check.True(low >= top - 1e-6, $"{label}: '{m.Groups[5].Value}' reaches {low}, the label {top}");
                            }
                            foreach (Match m in Box.Matches(content))
                            {
                                double y = D(m.Groups[2].Value), h = D(m.Groups[4].Value);
                                Check.True(Math.Min(y, y + h) >= top - 1e-6, $"{label}: a box reaches {Math.Min(y, y + h)}, the label {top}");
                            }
                        }
                        Check.True(pages >= 2, label + ": " + pages + " pages");
                    }
        }

        // The layout is made as content is added, so a label switched on afterwards could still land on placed text.
        public void Pdf_PageNumbers_ChangedAfterContent_Throws()
        {
            var pdf = new PdfWriter(margin: 10);
            pdf.PageNumbers = true;
            pdf.PageNumbers = false;
            pdf.Paragraph("x");
            Check.Throws<InvalidOperationException>(() => pdf.PageNumbers = true);
            pdf.PageNumbers = false;   // unchanged: allowed
            var other = new PdfWriter { PageNumbers = true };
            other.NewPage();
            Check.Throws<InvalidOperationException>(() => other.PageNumbers = false);
        }

        // ---------- PdfWriter: narrow table columns ----------

        // Shrunk or weighted columns had no least width: at 150 columns each was 3.36 pt wide with its text starting 3 pt
        // in, so every glyph ran over its neighbours. Over random tables: either the columns can't all hold their widest
        // character (then ArgumentException naming headers), or each cell's text keeps its 3 pt padding from the cell's
        // edges: 6 pt from the next cell's text and 3 pt inside the text area (positions are written to 0.001 pt).
        private const double Slack = 2e-3;

        public void Pdf_NarrowColumns_TextStaysInItsCell()
        {
            var rng = new Random(3070);
            for (int trial = 0; trial < 150; trial++)
            {
                int n = rng.Next(2, 160);
                double fs = new[] { 6.0, 9, 11, 20 }[rng.Next(4)];
                var pdf = new PdfWriter(PdfPageSize.Letter, 54, PdfFont.Helvetica, fs);
                string Word() => new string(Enumerable.Range(0, rng.Next(1, 12)).Select(_ => "abcWMilj0"[rng.Next(9)]).ToArray());
                var headers = Enumerable.Range(0, n).Select(_ => Word()).ToArray();
                var rows = Enumerable.Range(0, rng.Next(1, 4)).Select(_ => Enumerable.Range(0, n).Select(__ => Word()).ToArray()).ToList();
                double[]? weights = rng.Next(3) == 0 ? Enumerable.Range(0, n).Select(_ => Math.Pow(10, rng.Next(0, 10))).ToArray() : null;

                double size = fs * 0.9, least = 0;
                for (int c = 0; c < n; c++)
                {
                    double g = headers[c].Max(ch => pdf.Measure(ch.ToString(), size, true));
                    foreach (var r in rows) g = Math.Max(g, r[c].Max(ch => pdf.Measure(ch.ToString(), size, false)));
                    least += g + 6;
                }
                bool fits = least <= 504 + 1e-9;
                Exception? thrown = null;
                try { pdf.Table(headers, rows, weights); }
                catch (ArgumentException ex) { thrown = ex; }
                if (!fits)
                {
                    Check.True(thrown != null, $"trial {trial}: {n} columns needing {least} pt were laid out");
                    Check.Equal("headers", ((ArgumentException)thrown!).ParamName);
                    continue;
                }
                Check.True(thrown == null, $"trial {trial}: {thrown?.Message}");
                foreach (string content in Streams(pdf.Build()))
                {
                    var shows = Show.Matches(content).Cast<Match>()
                        .Select(m => (Y: D(m.Groups[4].Value), X: D(m.Groups[3].Value), W: pdf.Measure(m.Groups[5].Value, D(m.Groups[2].Value), m.Groups[1].Value == "F2")))
                        .ToList();
                    foreach (var line in shows.GroupBy(s => s.Y))
                    {
                        var cells = line.OrderBy(s => s.X).ToList();
                        for (int i = 0; i < cells.Count; i++)
                        {
                            Check.True(cells[i].X >= 54 + 3 - Slack && cells[i].X + cells[i].W <= 612 - 54 - 3 + Slack, $"trial {trial}: text from {cells[i].X} to {cells[i].X + cells[i].W}");
                            if (i + 1 < cells.Count)
                                Check.True(cells[i].X + cells[i].W + 6 <= cells[i + 1].X + Slack, $"trial {trial}: text to {cells[i].X + cells[i].W} is in the next cell's padding, text at {cells[i + 1].X}");
                        }
                    }
                }
            }
        }

        public sealed class Named { public string Name { get; set; } = "x"; public int Count { get; set; } }

#if !NETFRAMEWORK   // SettingsStore is net8.0-only
        // ---------- SettingsStore.Update ----------

        // The "before" copy was serialized ahead of the change, so a Value holding a lone surrogate threw ArgumentException
        // there and the change that would have mended it never ran.
        public void SettingsStore_Update_MendsAValueThatCannotBeWritten()
        {
            string dir = Path.Combine(Path.GetTempPath(), "tb307-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string path = Path.Combine(dir, "s.json");
                var store = SettingsStore<Named>.LoadFrom(path);
                store.Value.Name = "\uD800";
                store.Update(v => v.Name = "mended");
                Check.Equal("mended", SettingsStore<Named>.LoadFrom(path).Value.Name);

                // A change that throws with no copy to go back to leaves saving refused until Reset.
                store.Value.Name = "\uDC00";
                Check.Throws<FormatException>(() => store.Update(v => { v.Count = 5; throw new FormatException("change"); }));
                Check.Throws<InvalidOperationException>(() => store.Save());
                store.Reset();
                Check.Equal("x", SettingsStore<Named>.LoadFrom(path).Value.Name);
            }
            finally { Directory.Delete(dir, true); }
        }

#endif

        // ---------- ConfigBinder: a root it can't bind into ----------

        public struct Point { public int X { get; set; } public int Y { get; set; } }

        // A root type the binder doesn't handle had no properties to match, so every key was dropped without a word:
        // Bind<Dictionary<string, string>> gave an empty dictionary, Bind<int> 0. The same dictionary as a property was an
        // error, as the class doc says.
        public void ConfigBinder_UnbindableRoot_KeysAreReported()
        {
            var keys = new Dictionary<string, string?> { ["a"] = "1", ["b:c"] = "2" };
            Check.Throws<ConfigBindingException>(() => ConfigBinder.Bind<Dictionary<string, string>>(keys));
            Check.Throws<ConfigBindingException>(() => ConfigBinder.Bind<List<string>>(keys));
            Check.Throws<ConfigBindingException>(() => ConfigBinder.Bind<int>(keys));
            Check.Throws<ConfigBindingException>(() => ConfigBinder.Bind<int?>(keys));
            Check.Throws<ConfigBindingException>(() => ConfigBinder.Bind<object>(keys));
            Check.Throws<ConfigBindingException>(() => ConfigBinder.Bind<Point?>(new Dictionary<string, string?> { ["X"] = "1" }));
            // No key, nothing dropped: the default as before. Null values are unset.
            Check.Equal(0, ConfigBinder.Bind<Dictionary<string, string>>(new Dictionary<string, string?>()).Count);
            Check.Equal(0, ConfigBinder.Bind<int>(new Dictionary<string, string?> { ["a"] = null }));
            // Guard: classes and structs still bind.
            Check.Equal(3, ConfigBinder.Bind<Point>(new Dictionary<string, string?> { ["X"] = "3" }).X);
            Check.Equal("y", ConfigBinder.Bind<Named>(new Dictionary<string, string?> { ["Name"] = "y" }).Name);
        }
    }
}
