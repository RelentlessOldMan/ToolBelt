using System;
using System.Text;
using ToolBelt.IO;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.IO
{
    /// <summary>Regressions from review round 261 (IO, eighteenth pass): each test failed before its fix.</summary>
    public sealed class IOReview261Tests
    {
        // ---------- CsvBinder: enum members alike but for case ----------

        public enum LowerFirst { a = 0, A = 1, b = 2 }
        public enum UpperFirst { A = 0, a = 1, B = 2 }

        public sealed class Row
        {
            public LowerFirst L { get; set; }
            public UpperFirst U { get; set; }
        }

        // Enum.Parse ignoring case takes the first member in value order, so the "A" that LowerFirst.A writes read back as a.
        public void CsvBinder_EnumMembersAlikeButForCase_ReadBackAsWritten()
        {
            var binder = new CsvBinder<Row>(new[] { "L", "U" });
            foreach (LowerFirst l in Enum.GetValues(typeof(LowerFirst)))
                foreach (UpperFirst u in Enum.GetValues(typeof(UpperFirst)))
                {
                    Row back = binder.Bind(binder.ToFields(new Row { L = l, U = u }));
                    Check.Equal(l, back.L);
                    Check.Equal(u, back.U);
                }
            // A case that names no member exactly still matches ignoring case, as before.
            Row r = binder.Bind(new[] { "B", "b" });
            Check.Equal(LowerFirst.b, r.L);
            Check.Equal(UpperFirst.B, r.U);
        }

        // ---------- FixedWidth: lone halves either side of a boundary ----------

        // Format put a field ending in a lone high surrogate against one starting with a lone low surrogate, so the line
        // had a pair across the boundary and Parse refused it. Graded against a naive layout over random fields: Format
        // refuses (ParamName fields) exactly when that layout splits a pair at a boundary, and otherwise Parse reads back
        // the naive fields.
        public void FixedWidth_LoneHalvesAtABoundary_RefusedOrReadBack()
        {
            var bad = Check.Throws<ArgumentException>(() =>
                FixedWidth.Format(new[] { "\uD83D", "\uDE00\uDC00\uDE00", "" }, new[] { 1, 4, 3 }));
            Check.Equal("fields", bad.ParamName);

            string[] pieces = { "a", " ", "\uD83D", "\uDE00", "\uD83D\uDE00" };
            var rng = new Random(261);
            int refused = 0, read = 0;
            for (int trial = 0; trial < 20000; trial++)
            {
                int n = rng.Next(1, 5);
                bool left = rng.Next(2) == 0;
                var fields = new string[n];
                var widths = new int[n];
                var naive = new StringBuilder();
                var cells = new string[n];
                bool splits = false;
                for (int i = 0; i < n; i++)
                {
                    var f = new StringBuilder();
                    for (int k = rng.Next(0, 4); k > 0; k--) f.Append(pieces[rng.Next(pieces.Length)]);
                    fields[i] = f.ToString();
                    widths[i] = rng.Next(1, 5);
                    string s = fields[i];
                    if (s.Length > widths[i])
                        s = s.Substring(0, char.IsHighSurrogate(s[widths[i] - 1]) && char.IsLowSurrogate(s[widths[i]]) ? widths[i] - 1 : widths[i]);
                    s = left ? s.PadRight(widths[i]) : s.PadLeft(widths[i]);
                    if (naive.Length > 0 && char.IsHighSurrogate(naive[naive.Length - 1]) && char.IsLowSurrogate(s[0])) splits = true;
                    naive.Append(s);
                    cells[i] = s;
                }
                string line;
                try { line = FixedWidth.Format(fields, widths, left); }
                catch (ArgumentException e)
                {
                    Check.Equal("fields", e.ParamName);
                    Check.True(splits, "refused a layout with no split pair, trial " + trial);
                    refused++;
                    continue;
                }
                Check.False(splits, "formatted a split pair, trial " + trial);
                Check.Equal(naive.ToString(), line);
                string[] back = FixedWidth.Parse(line, widths, trim: false);
                for (int i = 0; i < n; i++) Check.Equal(cells[i], back[i]);
                read++;
            }
            Check.True(refused > 100 && read > 10000, $"{refused} refused, {read} read back");
        }
    }
}
