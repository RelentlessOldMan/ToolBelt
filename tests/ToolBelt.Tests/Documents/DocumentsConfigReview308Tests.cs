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
    /// <summary>Regressions from review round 308 (documents and configuration, seventeenth pass): each test failed before its fix.</summary>
    public sealed class DocumentsConfigReview308Tests
    {
        private static readonly Regex Shown = new Regex(@"\(((?:[^()\\]|\\.)*)\) Tj");
        private static readonly Regex Group = new Regex(@"^Columns (\d+)-(\d+) of (\d+)$");

        // Every string shown by every content stream, in order.
        private static List<string> Strings(byte[] pdf)
        {
            var result = new List<string>();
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
                foreach (Match m in Shown.Matches(content)) result.Add(m.Groups[1].Value);
            }
            return result;
        }

        // ---------- PdfWriter: tables too wide for the page ----------

        // Round 307 refused columns that can't all hold their widest character, so ReportBuilder.ToPdf threw
        // ArgumentException naming headers for a 44-column table at the default size (HTML, Markdown and DOCX built it),
        // and for a two-column Properties or Metadata table from 500 pt (a size ToPdf accepts). Such a table now goes in
        // as consecutive column groups. Over random reports: ToPdf builds, every cell's characters are printed once
        // (each cell holds one 'x', which no other text does) and every header at least once (each holds one 'H'; a
        // header repeats on each page its table continues on) wherever a line fits on a page; where the labels fit on a line, the
        // "Columns a-b of n" labels cover 1..n in order with no gap.
        public void Pdf_WideTable_IsSplitIntoColumnGroups()
        {
            var rng = new Random(3081);
            for (int trial = 0; trial < 60; trial++)
            {
                int n = rng.Next(1, 200);
                double fs = trial % 4 == 0 ? rng.Next(100, 5000) : trial % 4 == 1 ? rng.Next(100, 500) : rng.Next(4, 30);
                var headers = Enumerable.Range(0, n).Select(c => "H" + c.ToString("D3", CultureInfo.InvariantCulture) + "q").ToArray();
                int rowCount = rng.Next(0, 3);
                var rows = Enumerable.Range(0, rowCount)
                    .Select(r => (IReadOnlyList<string>)Enumerable.Range(0, n).Select(c => "v" + r + "x" + c.ToString("D3", CultureInfo.InvariantCulture)).ToArray()).ToList();
                var report = new ReportBuilder("T").Metadata("Key", "Value").Properties(("A", "B")).Table(headers, rows, "wide");
                // Round 311: a size whose 1.9× title can't fit on the page is refused, cleanly.
                if (fs * 1.9 > new PdfWriter(PdfPageSize.Letter, 54, PdfFont.Helvetica, fs) { PageNumbers = true }.MaxLineSize)
                {
                    Check.Equal("fontSize", Check.Throws<ArgumentOutOfRangeException>(() => report.ToPdf(PdfPageSize.Letter, fs)).ParamName);
                    continue;
                }
                byte[] pdf = report.ToPdf(PdfPageSize.Letter, fs);
                var strings = Strings(pdf);
                string label = $"trial {trial}: {n} columns at {fs} pt";
                Check.Equal(rowCount * n, strings.Sum(t => t.Count(ch => ch == 'x')), label + ": cells");
                Check.True(strings.Sum(t => t.Count(ch => ch == 'H')) >= n, label + ": headers");
                if (fs > 20) continue;   // the labels wrap
                var groups = strings.Select(t => Group.Match(t)).Where(m => m.Success).ToList();
                int next = 1;
                foreach (Match g in groups)
                {
                    Check.Equal(next, int.Parse(g.Groups[1].Value, CultureInfo.InvariantCulture), label);
                    Check.Equal(n, int.Parse(g.Groups[3].Value, CultureInfo.InvariantCulture), label);
                    next = int.Parse(g.Groups[2].Value, CultureInfo.InvariantCulture) + 1;
                }
                if (groups.Count > 0) Check.Equal(n + 1, next, label + ": the groups stop short");
                // At 4 pt and up a column needs at least 6 pt of padding and a glyph, so 60 can't share 504 pt.
                if (n >= 60) Check.True(groups.Count >= 2, label + ": no column groups");
            }
        }

        // PassFailMatrix's six-column table threw from 300 pt. Since round 311 ToPdf refuses a body size whose title can't
        // fit (above about 250 pt on Letter), so the largest accepted size builds, the larger ones are refused as the font
        // size, and the six-column table itself still builds at the sizes ToPdf used to give it.
        public void Pdf_WideTable_PassFailMatrixAtLargeSize_Builds()
        {
            var checks = new[] { new PassFailRow("Rail", "within", false, "3.5 V", "3.2-3.4 V", "high") };
            Check.True(ReportTemplates.PassFailMatrix("M", checks).ToPdf(PdfPageSize.Letter, 240).Length > 0);
            foreach (double fs in new[] { 300.0, 1000, 5000 })
            {
                Check.Equal("fontSize", Check.Throws<ArgumentOutOfRangeException>(() => ReportTemplates.PassFailMatrix("M", checks).ToPdf(PdfPageSize.Letter, fs)).ParamName);
                var pdf = new PdfWriter(PdfPageSize.Letter, 54, PdfFont.Helvetica, fs) { PageNumbers = true };
                pdf.Table(new[] { "Check", "Result", "Pass", "Value", "Limit", "Note" }, new[] { new[] { "Rail", "within", "no", "3.5 V", "3.2-3.4 V", "high" } }, null, fs * 0.9);
                Check.True(pdf.Build().Length > 0, fs.ToString(CultureInfo.InvariantCulture));
            }
        }

        // ---------- PdfWriter.PageNumbers after a bare NewPage ----------

        // The guard counted pages, so a NewPage with nothing drawn yet made setting PageNumbers throw. Content on an
        // earlier page still counts once a NewPage has moved past it.
        public void Pdf_PageNumbers_AfterBareNewPage_IsAllowed()
        {
            var pdf = new PdfWriter();
            pdf.NewPage().NewPage();
            pdf.PageNumbers = true;
            pdf.Paragraph("x");
            Check.Throws<InvalidOperationException>(() => pdf.PageNumbers = false);
            var ruled = new PdfWriter();
            ruled.HorizontalRule().NewPage();
            Check.Throws<InvalidOperationException>(() => ruled.PageNumbers = true);
        }

#if !NETFRAMEWORK   // SettingsStore is net8.0-only
        public sealed class Named { public string Name { get; set; } = "x"; }

        private static readonly Encoding[] Marked =
        {
            new UTF8Encoding(true), new UnicodeEncoding(false, true), new UnicodeEncoding(true, true),
            new UTF32Encoding(false, true), new UTF32Encoding(true, true),
        };

        private static byte[] WithMark(Encoding e, byte[] body) => e.GetPreamble().Concat(body).ToArray();

        // ---------- SettingsStore: decoding after a byte-order mark ----------

        // StreamReader swapped its strict decoder for a forgiving one on seeing a byte-order mark, so a UTF-8 BOM before
        // Latin-1 "café", or a UTF-16 file with a lone surrogate, loaded with U+FFFD in place of the bytes, no warning and
        // the file left where it was: the next save made the loss permanent. Graded over random names in every encoding
        // the class reads: valid text loads exactly with no warning; any invalid sequence after a mark is set aside.
        public void SettingsStore_MarkedFile_InvalidBytesAreCorrupt()
        {
            var rng = new Random(308);
            string dir = Path.Combine(Path.GetTempPath(), "tb308-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                for (int trial = 0; trial < 300; trial++)
                {
                    var sb = new StringBuilder();
                    for (int i = rng.Next(0, 12); i > 0; i--)
                    {
                        switch (rng.Next(4))
                        {
                            case 0: sb.Append((char)rng.Next('a', 'z' + 1)); break;
                            case 1: sb.Append((char)rng.Next(0xA0, 0x800)); break;
                            case 2: sb.Append((char)rng.Next(0x3000, 0xD7FF)); break;
                            default: sb.Append(char.ConvertFromUtf32(rng.Next(0x10000, 0x10FFFF))); break;
                        }
                    }
                    string name = sb.ToString(), json = "{\"Name\":\"" + name + "\"}";
                    Encoding e = Marked[rng.Next(Marked.Length)];
                    string path = Path.Combine(dir, "s" + trial + ".json");
                    string label = e.WebName + " " + string.Join(" ", name.Select(c => ((int)c).ToString("X4", CultureInfo.InvariantCulture)));

                    File.WriteAllBytes(path, WithMark(e, e.GetBytes(json)));
                    var good = SettingsStore<Named>.LoadFrom(path);
                    Check.True(good.LoadWarning == null, label + ": " + good.LoadWarning);
                    Check.Equal(name, good.Value.Name, label);

                    // The same file with an invalid sequence inside the string.
                    byte[] bad;
                    if (e is UTF8Encoding) bad = WithMark(e, e.GetBytes("{\"Name\":\"caf").Concat(new byte[] { 0xE9 }).Concat(e.GetBytes(name + "\"}")).ToArray());
                    else
                    {
                        // A lone surrogate, high or low, written in the file's own code units.
                        char lone = rng.Next(2) == 0 ? (char)rng.Next(0xD800, 0xDC00) : (char)rng.Next(0xDC00, 0xE000);
                        int unit = e is UTF32Encoding ? 4 : 2;
                        bool big = e.GetPreamble()[0] == 0 || e.GetPreamble()[0] == 0xFE;
                        var raw = new byte[unit];
                        for (int k = 0; k < unit; k++) raw[k] = (byte)((lone >> (8 * (big ? unit - 1 - k : k))) & 0xFF);
                        bad = WithMark(e, e.GetBytes("{\"Name\":\"a").Concat(raw).Concat(e.GetBytes(name + "\"}")).ToArray());
                    }
                    File.WriteAllBytes(path, bad);
                    var store = SettingsStore<Named>.LoadFrom(path);
                    Check.True(store.LoadWarning != null,
                        label + ": an invalid sequence loaded as " + string.Join(" ", store.Value.Name.Select(c => ((int)c).ToString("X4", CultureInfo.InvariantCulture))));
                    Check.False(File.Exists(path), label + ": the corrupt file was left in place");
                    Check.Equal("x", store.Value.Name, label);
                }
            }
            finally { Directory.Delete(dir, true); }
        }
#endif
    }
}
