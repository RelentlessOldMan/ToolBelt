using System;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using ToolBelt.Tests.Framework;
using ToolBelt.Text;

namespace ToolBelt.Tests.Text
{
    // Regressions from review round 281 (text and small types, confirmation pass): each test failed before its fix.
    public sealed class TextReview281Tests
    {
        // ---------- TextAlign: U+FE0Fs with no base ----------

        // Padding with a wide pad drops the U+FE0Fs that have no base, and each run was removed in place, rebuilding the
        // text every time: escapes alternating with U+FE0Fs took 89 s to pad at a million characters. The text is built
        // once now, with the same result.
        public void PadLeft_EscapesAlternatingWithSelectors_IsLinear()
        {
            var sb = new StringBuilder();
            while (sb.Length < 600_000) sb.Append("\u001b[0m️");
            string text = sb.Append('x').ToString();
            var clock = Stopwatch.StartNew();
            string got = TextAlign.PadLeft(text, 10, '·');
            clock.Stop();
            Check.True(clock.Elapsed.TotalSeconds < 3, $"600,000 characters took {clock.Elapsed.TotalSeconds:F1} s");
            Check.Equal(text.Replace("️", ""), got.TrimStart('·'), "every leading U+FE0F dropped");
        }

        // The same text as removing each run in place, over random escapes, selectors and text.
        public void DropLeadingSelector_MatchesRemovingInPlace()
        {
            MethodInfo drop = Private("DropLeadingSelector", typeof(string));
            MethodInfo skip = Private("SkipEscape", typeof(string), typeof(int));
            MethodInfo holds = Private("HoldsControl", typeof(string), typeof(int), typeof(int));
            string[] pieces = { "️", "️️", "\u001b[0m", "\u001b[3\n", "\u001b]0;t\u0007", "\u001b(B", "\u001b", "\u001b[", "a", "é", "\n", "😀" };
            var rng = new Random(2811);
            for (int t = 0; t < 20000; t++)
            {
                var sb = new StringBuilder();
                int n = rng.Next(10);
                for (int i = 0; i < n; i++) sb.Append(pieces[rng.Next(pieces.Length)]);
                string text = sb.ToString();
                string want = InPlace(text, (s, i) => (int)skip.Invoke(null, new object[] { s, i })!, (s, a, b) => (bool)holds.Invoke(null, new object[] { s, a, b })!);
                Check.Equal(want, (string)drop.Invoke(null, new object[] { text })!, $"trial {t}: " + text.Replace("\u001b", "ESC").Replace("️", "VS16"));
            }
        }

        // The old loop, as the reference.
        private static string InPlace(string text, Func<string, int, int> skip, Func<string, int, int, bool> holds)
        {
            int k = 0;
            while (k < text.Length)
            {
                if (text[k] == '️')
                {
                    int run = k;
                    while (run < text.Length && text[run] == '️') run++;
                    text = text.Remove(k, run - k);
                    continue;
                }
                if (text[k] != '\u001b') break;
                int end = skip(text, k);
                if (holds(text, k, end)) return text;
                k = end + 1;
            }
            return text;
        }

        private static MethodInfo Private(string name, params Type[] types)
        {
            MethodInfo? m = typeof(TextAlign).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static, null, types, null);
            Check.NotNull(m, "TextAlign." + name + " is missing");
            return m!;
        }
    }
}
