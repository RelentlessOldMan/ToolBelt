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
    /// <summary>Regressions from review round 311 (documents and configuration, twentieth pass): each test failed before its fix.</summary>
    public sealed class DocumentsConfigReview311Tests
    {
        // Every page content stream of the PDF, inflated.
        private static List<string> Streams(byte[] pdf)
        {
            var result = new List<string>();
            string s = Encoding.GetEncoding(28591).GetString(pdf);
            for (int at = s.IndexOf("stream\n", StringComparison.Ordinal); at >= 0; at = s.IndexOf("stream\n", at + 1, StringComparison.Ordinal))
            {
                if (at >= 3 && s.Substring(at - 3, 3) == "end") continue;
                int start = at + 7, end = s.IndexOf("endstream", start, StringComparison.Ordinal);
                if (end - start < 2) continue;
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

        private static double D(string s) => double.Parse(s, CultureInfo.InvariantCulture);

        // The lowest point any image or table cell reaches, over the whole document.
        private static double LowestBox(byte[] pdf)
        {
            double low = double.MaxValue;
            foreach (string c in Streams(pdf))
            {
                foreach (Match m in Regex.Matches(c, @"(-?[\d.]+) 0 0 (-?[\d.]+) (-?[\d.]+) (-?[\d.]+) cm /Im"))
                    low = Math.Min(low, D(m.Groups[4].Value));
                foreach (Match m in Regex.Matches(c, @"(-?[\d.]+) (-?[\d.]+) (-?[\d.]+) (-?[\d.]+) re [Sf]"))
                    low = Math.Min(low, D(m.Groups[2].Value));
            }
            return low;
        }

        private static double PageHeight(PdfPageSize size) => size switch { PdfPageSize.A4 => 841.89, _ => 792 };

        // ---------- PdfWriter: nothing placed past the bottom margin after a line under a point tall ----------

        // "At the top of the page" allowed a point of slack, so after a line shorter than that (a 0.4-point paragraph, a
        // 0.5-point space) a full-height image or a table that fills the page was drawn as if the page were empty and
        // reached up to a point into the bottom margin. Over random tiny lines and margins, nothing goes below the margin.
        public void Pdf_AfterALineUnderAPoint_NothingReachesPastTheMargin()
        {
            var rng = new Random(3111);
            byte[] pixel = { 10, 20, 30, 255 };
            byte[] tall = Enumerable.Range(0, 1000).SelectMany(_ => pixel).ToArray();
            for (int trial = 0; trial < 400; trial++)
            {
                var size = rng.Next(2) == 0 ? PdfPageSize.Letter : PdfPageSize.A4;
                double margin = 36 + rng.Next(60), body = 0.05 + rng.NextDouble() * 0.4;
                var pdf = new PdfWriter(size, margin, PdfFont.Helvetica, body);
                if (rng.Next(2) == 0) pdf.Paragraph("x");
                else pdf.Space(0.01 + rng.NextDouble() * 0.98);
                string label;
                if (rng.Next(2) == 0)
                {
                    pdf.Image(1, 1000, tall, 500);
                    label = "image";
                }
                else
                {
                    // A header and one row that together fill all but under a point of the page body.
                    double usable = PageHeight(size) - 2 * margin, gap = rng.NextDouble();
                    double cellSize = ((usable - gap) / 2 - 6) / 1.3;
                    pdf.Table(new[] { "h" }, new[] { new[] { "r" } }, null, cellSize);
                    label = "table at " + cellSize.ToString("R", CultureInfo.InvariantCulture);
                }
                byte[] built = pdf.Build();
                if (label != "image")
                {
                    // The header stays with its row: drawn as if the page were empty, the row was split off it.
                    var streams = Streams(built);
                    Check.Equal(streams.FindIndex(c => c.Contains("(h) Tj")), streams.FindIndex(c => c.Contains("(r) Tj")), label + ": header and row pages");
                }
                double low = LowestBox(built);
                Check.True(low >= margin - 0.001, label + ", margin " + margin.ToString(CultureInfo.InvariantCulture) + ": lowest " + low.ToString("R", CultureInfo.InvariantCulture));
            }
        }

        // ---------- ReportBuilder.ToPdf: a title too tall for the page ----------

        // ToPdf took any body size up to 10,000 / 1.9 and drew the title at 1.9 times it, so from about 250 points on Letter
        // the title reached into the page-number label, and from about 360 its baseline fell below the page (-22 at 400).
        // A size is now refused when the title cannot fit: over random sizes, a size is refused or every line of body text
        // stays above the bottom margin, and one threshold separates the two on each page size.
        public void Report_ToPdf_RefusesATitleTallerThanThePage()
        {
            var rng = new Random(3112);
            var shown = new Regex(@"/F\d (-?[\d.]+) Tf (-?[\d.]+) (-?[\d.]+) Td \(([^)]*)\) Tj");
            int refused = 0, accepted = 0;
            var smallestRefused = new Dictionary<PdfPageSize, double>();
            var largestAccepted = new Dictionary<PdfPageSize, double>();
            for (int trial = 0; trial < 120; trial++)
            {
                var size = rng.Next(2) == 0 ? PdfPageSize.Letter : PdfPageSize.A4;
                double fs = 200 + rng.NextDouble() * 300;
                byte[] pdf;
                try { pdf = new ReportBuilder("Big").Paragraph("after").ToPdf(size, fs); }
                catch (ArgumentOutOfRangeException ex)
                {
                    Check.Equal("fontSize", ex.ParamName);
                    smallestRefused[size] = Math.Min(smallestRefused.TryGetValue(size, out double r) ? r : double.MaxValue, fs);
                    refused++;
                    continue;
                }
                accepted++;
                largestAccepted[size] = Math.Max(largestAccepted.TryGetValue(size, out double a) ? a : 0, fs);
                // Body text keeps its baseline at or above the bottom margin (54), and its descenders (a quarter of its size)
                // clear the top of the page-number label (its baseline plus its size).
                foreach (string c in Streams(pdf))
                {
                    var lines = shown.Matches(c).Cast<Match>().ToList();
                    var footer = lines.Single(m => m.Groups[4].Value.StartsWith("Page ", StringComparison.Ordinal));
                    double footerTop = D(footer.Groups[3].Value) + D(footer.Groups[1].Value);
                    foreach (Match m in lines)
                    {
                        if (m == footer) continue;
                        double baseline = D(m.Groups[3].Value), descent = baseline - 0.25 * D(m.Groups[1].Value);
                        string where = size + " at " + fs.ToString("R", CultureInfo.InvariantCulture) + ": '" + m.Groups[4].Value + "' at " + m.Groups[3].Value;
                        Check.True(baseline >= 54 - 0.001, where);
                        Check.True(descent >= footerTop - 0.01, where + ", footer top " + footerTop.ToString("R", CultureInfo.InvariantCulture));
                    }
                }
            }
            Check.True(refused > 0 && accepted > 0, refused + " refused, " + accepted + " accepted");
            // One threshold per page: every refused size is larger than every accepted one.
            foreach (var kv in smallestRefused)
                if (largestAccepted.TryGetValue(kv.Key, out double most)) Check.True(kv.Value > most, kv.Key + ": refused " + kv.Value + ", accepted " + most);
            new ReportBuilder("T").ToPdf(PdfPageSize.Letter, 200);
            Check.Equal("fontSize", Check.Throws<ArgumentOutOfRangeException>(() => new ReportBuilder("T").ToPdf(PdfPageSize.Letter, 400)).ParamName);
        }

        // ---------- Durations ----------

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

        // The unit form's range check compared the exact sum, before truncation to ticks, so "922337203685.47758079s"
        // (which truncates to TimeSpan.MaxValue) was refused while its colon twin "10675199.02:48:05.47758079" gave
        // MaxValue. Over random tick counts at both ends with extra digits, the two spellings agree; a whole tick past
        // either end is refused.
        public void Duration_UnitFormAtTheRangeEnds_TruncatesAsTheColonForm()
        {
            var rng = new Random(3113);
            for (int trial = 0; trial < 2000; trial++)
            {
                bool negative = rng.Next(2) == 0;
                long ticks = negative ? long.MinValue + rng.Next(1000) : long.MaxValue - rng.Next(1000);
                var extra = new StringBuilder();
                for (int i = rng.Next(1, 6); i > 0; i--) extra.Append((char)('0' + rng.Next(10)));
                decimal magnitude = Math.Abs((decimal)ticks) / 10000000m;
                string units = (negative ? "-" : "") + magnitude.ToString("0.0000000", CultureInfo.InvariantCulture) + extra + "s";
                string colon = new TimeSpan(ticks).ToString("c", CultureInfo.InvariantCulture) + extra;
                var expected = (TimeSpan?)new TimeSpan(ticks);
                Check.Equal(expected, Bound(colon), "colon " + colon);
                Check.Equal(expected, Bound(units), "units " + units);
                Check.Equal(negative ? null : expected, Env(units), "env " + units);
            }
            Check.Equal((TimeSpan?)null, Bound("922337203685.4775808s"));
            Check.Equal((TimeSpan?)null, Bound("-922337203685.4775809s"));
            Check.Equal((TimeSpan?)TimeSpan.MaxValue, Bound("922337203685.47758079999s"));
            Check.Equal((TimeSpan?)TimeSpan.MinValue, Bound("-922337203685.47758089999s"));
        }

        // Round 310 let white space follow a '+' in the colon form ("+ 00:00:05") but not a '-' ("- 00:00:05" failed),
        // where the unit form takes both. Over random values and spacing, a signed colon value agrees with its unit twin.
        public void Duration_SpaceAfterTheSign_AgreesInBothForms()
        {
            var rng = new Random(3114);
            for (int trial = 0; trial < 2000; trial++)
            {
                bool zero = rng.Next(5) == 0;
                int h = zero ? 0 : rng.Next(24), m = zero ? 0 : rng.Next(60), sec = zero ? 0 : rng.Next(60);
                var magnitude = new TimeSpan(h, m, sec);
                string sign = rng.Next(2) == 0 ? "-" : "+", gap = new string(' ', rng.Next(0, 3)) + (rng.Next(3) == 0 ? "\t" : "");
                TimeSpan signed = sign == "-" ? -magnitude : magnitude;
                string colon = sign + gap + h.ToString(CultureInfo.InvariantCulture) + ":" + m.ToString("D2", CultureInfo.InvariantCulture) + ":" + sec.ToString("D2", CultureInfo.InvariantCulture);
                string units = sign + gap + ((int)magnitude.TotalSeconds).ToString(CultureInfo.InvariantCulture) + "s";
                foreach (string text in new[] { colon, units })
                {
                    Check.Equal((TimeSpan?)signed, Bound(text), "binder '" + text + "'");
                    Check.Equal(signed < TimeSpan.Zero ? null : (TimeSpan?)signed, Env(text), "env '" + text + "'");
                }
            }
            foreach (string text in new[] { "- -00:00:05", "-  +1:00:00", "+ -1:00:00", "+ -00:00:00", "- +00:00:00", "--1:00:00" })
            {
                Check.Equal((TimeSpan?)null, Bound(text), "binder '" + text + "'");
                Check.Equal((TimeSpan?)null, Env(text), "env '" + text + "'");
            }
        }
    }
}
