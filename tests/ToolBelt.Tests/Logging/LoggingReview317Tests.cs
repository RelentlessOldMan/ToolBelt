using System;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using ToolBelt.Cli;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Logging
{
    // Regressions from review round 317 (logging, diagnostics, CLI, eighteenth pass): each failed on the code before its fix.
    public sealed class LoggingReview317Tests
    {
        private static readonly MethodInfo ColumnsMethod = typeof(ConsoleSpinner).GetMethod("Columns", BindingFlags.NonPublic | BindingFlags.Static)!;
        private static readonly MethodInfo FitMethod = typeof(ConsoleSpinner).GetMethod("Fit", BindingFlags.NonPublic | BindingFlags.Static)!;

        private static int Columns(string s) => (int)ColumnsMethod.Invoke(null, new object[] { s })!;

        private static string Fit(string s, int max) => (string)FitMethod.Invoke(null, new object[] { s, max })!;

        // Pieces of a spinner line with the columns each takes on its own, and whether it is an emoji a ZWJ may join.
        private static readonly (string Text, int Width, bool Emoji)[] Pieces =
        {
            ("a", 1, false), ("b", 1, false), ("\u4E2D", 2, false), ("\u0915", 1, false), ("\u094D", 0, false), ("\u0937", 1, false),
            ("\u001B[31m", 0, false), ("\u001B[0m", 0, false), ("\uD83D\uDE00", 2, true), ("\uD83D\uDC69", 2, true),
            ("\u2764\uFE0F", 2, true), ("\u2705", 2, true), ("\uD83D\uDC4D\uD83C\uDFFD", 2, true), ("\u200D", 0, false),
        };

        // A ZWJ joined whatever followed it into one unit of no width: "a ZWJ b" counted 1, the Devanagari conjunct
        // KA VIRAMA ZWJ SSA 1, and "x ZWJ ESC[31m" 8, the escape counted as text and cut in half by Fit. Over random
        // lines of letters, wide and combining characters, colour sequences, emoji and ZWJs, the width is the sum of the
        // pieces' widths less each emoji a ZWJ joins to the emoji before it; Fit keeps a prefix within the width that
        // never ends inside a colour sequence.
        public void ConsoleSpinner_ZeroWidthJoiner_JoinsOnlyEmoji()
        {
            Check.Equal(2, Columns("a\u200Db"));
            Check.Equal(2, Columns("\u0915\u094D\u200D\u0937"));
            Check.Equal(4, Columns("x\u200D\u001B[31mred"));
            Check.Equal(2, Columns("\uD83D\uDC68\u200D\uD83D\uDC69\u200D\uD83D\uDC67"), "a family is one emoji");
            Check.Equal("x\u200D\u001B[31m\u001B[0m", Fit("x\u200D\u001B[31mred", 1));
            var escape = new Regex("\u001B\\[[0-9;]*m");
            var rng = new Random(3171);
            for (int trial = 0; trial < 20000; trial++)
            {
                var parts = Enumerable.Range(0, rng.Next(1, 10)).Select(_ => Pieces[rng.Next(Pieces.Length)]).ToArray();
                string line = string.Concat(parts.Select(p => p.Text));
                int want = 0;
                for (int k = 0; k < parts.Length; k++)
                {
                    bool joined = k >= 2 && parts[k - 1].Text == "\u200D" && parts[k - 2].Emoji && parts[k].Emoji;
                    if (!joined) want += parts[k].Width;
                }
                Check.Equal(want, Columns(line), "Columns '" + line + "'");
                int max = rng.Next(0, want + 2);
                string fit = Fit(line, max);
                string body = fit.EndsWith("\u001B[0m", StringComparison.Ordinal) && !line.StartsWith(fit, StringComparison.Ordinal)
                    ? fit.Substring(0, fit.Length - 4) : fit;
                Check.True(line.StartsWith(body, StringComparison.Ordinal), "Fit is a prefix: '" + line + "'");
                Check.True(Columns(fit) <= max, "Fit within " + max + ": '" + line + "'");
                Check.Equal(fit.Count(c => c == '\u001B'), escape.Matches(fit).Count, "Fit cut a colour sequence: '" + line + "' to " + max);
            }
        }
    }
}
