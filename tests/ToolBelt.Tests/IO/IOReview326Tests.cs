using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Text;
using ToolBelt.IO;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.IO
{
    /// <summary>Regressions from review round 326 (IO, twenty-seventh pass): each test failed before its fix.</summary>
    public sealed class IOReview326Tests
    {
        // .NET Framework's path handling drops a trailing U+0085 or U+00A0 from a name, as Windows does a dot or space:
        // there ".log\u00A0" created "toolbelt-<guid>.log" while Path still ended in U+00A0, a file that did not exist.
        public void TempFile_ExtensionEndingInNelOrNbsp_IsRefused()
        {
            if (!TestPlatform.IsWindows) return;
            foreach (string e in new[] { ".log\u00A0", ".log\u0085", "log\u00A0", "\u0085", ".a b\u00A0" })
            {
                var ex = Check.Throws<ArgumentException>(() => { using var t = new TempFile(e); }, e);
                Check.Equal("extension", ex.ParamName);
            }
            using var ok = new TempFile(".l\u00A0g");
            Check.True(File.Exists(ok.Path), ok.Path);
        }

        // The released parse, exactly in BigInteger: the reference for the fast path.
        private static bool Reference(string whole, string fraction, int unit, bool negative, out long bytes)
        {
            bytes = 0;
            BigInteger multiplier = BigInteger.Pow(1024, unit);
            BigInteger numerator = BigInteger.Parse("0" + whole + fraction, NumberStyles.None, CultureInfo.InvariantCulture) * multiplier;
            BigInteger denominator = BigInteger.Pow(10, fraction.Length);
            BigInteger scaled = BigInteger.DivRem(numerator, denominator, out BigInteger remainder);
            if (2 * remainder >= denominator) scaled += 1;
            BigInteger limit = negative ? BigInteger.One << 63 : long.MaxValue;
            if (scaled > limit && 2 * numerator - multiplier <= 2 * limit * denominator) scaled = limit;
            if (scaled > limit) return false;
            bytes = negative ? (long)-scaled : (long)scaled;
            return true;
        }

        private static readonly string[] Units = { "B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB" };

        // Fractions past 64 digits are worked digit by digit; graded against BigInteger over random values, including ones
        // a hair either side of a half byte and of the ends of the range.
        public void ByteSize_LongFractions_MatchTheExactReference()
        {
            var rng = new Random(326);
            for (int trial = 0; trial < 4000; trial++)
            {
                int unit = rng.Next(Units.Length);
                bool negative = rng.Next(2) == 0;
                int n = 65 + rng.Next(140);
                string whole;
                var f = new StringBuilder();
                switch (rng.Next(4))
                {
                    case 0:   // random digits
                        whole = rng.Next(3) == 0 ? "" : rng.Next(100000).ToString(CultureInfo.InvariantCulture);
                        for (int i = 0; i < n; i++) f.Append((char)('0' + rng.Next(10)));
                        break;
                    case 1:   // a hair either side of a half: x.4999... or x.5000...1 bytes, as B
                        unit = 0;
                        whole = rng.Next(1000).ToString(CultureInfo.InvariantCulture);
                        if (rng.Next(2) == 0) { f.Append('4'); f.Append('9', n - 1); }
                        else { f.Append('5'); f.Append('0', n - 2); f.Append(rng.Next(2) == 0 ? '0' : '1'); }
                        break;
                    case 2:   // a fraction of a unit that lands near half a byte: (k + 0.5) / 1024^unit, nudged
                    {
                        unit = 1 + rng.Next(Units.Length - 1);
                        BigInteger den = BigInteger.Pow(1024, unit);
                        BigInteger k = rng.Next(1000);
                        // (2k+1) / (2 den) as an exact decimal (den is a power of two), then nudged in its last digits.
                        BigInteger scaledFrac = (2 * k + 1) * BigInteger.Pow(10, n) / (2 * den);
                        scaledFrac += rng.Next(3) - 1;
                        if (scaledFrac < 0) scaledFrac = 0;
                        string s = scaledFrac.ToString(CultureInfo.InvariantCulture);
                        whole = "";
                        f.Append('0', Math.Max(0, n - s.Length)).Append(s);
                        break;
                    }
                    default:  // near the ends of the range in bytes
                        unit = 0;
                        whole = negative ? (rng.Next(2) == 0 ? "9223372036854775808" : "9223372036854775807")
                                         : (rng.Next(2) == 0 ? "9223372036854775807" : "9223372036854775806");
                        if (rng.Next(2) == 0) { f.Append('4'); f.Append('9', n - 1); }
                        else { f.Append('5'); f.Append('0', n - 1); }
                        break;
                }
                string text = (negative ? "-" : "") + whole + "." + f + " " + Units[unit];
                bool expectedOk = Reference(whole, f.ToString(), unit, negative, out long expected);
                bool ok = ByteSize.TryParse(text, out long got);
                Check.Equal(expectedOk, ok, text);
                if (ok) Check.Equal(expected, got, text);
            }
        }

        // BigInteger's parse, power and division take time growing with the square of the digits: a million nines (as KB)
        // took 10 s on .NET 8 to say false, and longer than a minute on .NET Framework; a million-digit fraction took 1.5 s
        // and 6 s.
        public void ByteSize_HugeNumbers_ParseInLinearTime()
        {
            const int N = 2000000;
            var sw = Stopwatch.StartNew();
            Check.False(ByteSize.TryParse(new string('9', N) + " KB", out _), "nines");
            Check.True(ByteSize.TryParse(new string('0', N) + "1 KB", out long kb), "leading zeros");
            Check.Equal(1000L, kb);
            Check.True(ByteSize.TryParse("1." + new string('4', N) + " KiB", out long frac), "long fraction");
            Check.Equal(1479L, frac);   // 1024 x 1.444... = 1479.1 bytes
            Check.True(ByteSize.TryParse("0." + new string('0', N) + "1 EiB", out long tiny), "tiny");
            Check.Equal(0L, tiny);
            Check.True(sw.Elapsed < TimeSpan.FromSeconds(3), "took " + sw.Elapsed);
        }

#if !NETFRAMEWORK
        // Passing options made indented do nothing: Serialize(x, indented: false, options) wrote indented JSON, and Save too.
        public void JsonFile_IndentedWithOptions_IsHonoured()
        {
            var value = new { A = 1, B = new[] { 2, 3 } };
            foreach (bool optionsIndented in new[] { true, false })
            {
                var options = JsonFile.CreateOptions(optionsIndented);
                Check.Equal(JsonFile.Serialize(value, indented: false), JsonFile.Serialize(value, indented: false, options: options), "compact over " + optionsIndented);
                Check.Equal(JsonFile.Serialize(value, indented: true), JsonFile.Serialize(value, indented: true, options: options), "indented over " + optionsIndented);
                Check.Equal(optionsIndented, JsonFile.Serialize(value, options: options).Contains('\n'), "the options' own layout");
                Check.Equal(optionsIndented, options.WriteIndented, "the caller's options are left alone");
                using var tmp = new TempDirectory();
                string path = tmp.Combine("x.json");
                JsonFile.Save(path, value, indented: !optionsIndented, options: options);
                Check.Equal(!optionsIndented, File.ReadAllText(path).Contains('\n'), "Save over " + optionsIndented);
            }
            Check.True(JsonFile.Serialize(value).Contains('\n'), "indented by default");
        }
#endif

        private static bool IsPending(FileChangeCoalescer co, string path) =>
            typeof(FileChangeCoalescer).GetMethod("IsPending", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(co, new object[] { path }) is true;

        private static string Batch(IReadOnlyList<FileChange> batch) =>
            "{" + string.Join(" | ", batch.Select(c => c.ToString()).OrderBy(x => x, StringComparer.Ordinal)) + "}";

        // Windows' "Deleted a; Renamed a -> A" for a case-only rename: round 325 held the Deleted for the next event, but
        // anything between the halves applied it. "D a; TakeAll; R a->A" released Deleted a and then a rename from a, which
        // the consumer had just deleted; "M B; D B; PendingCount; R B->b" lost the edit.
        public void Coalescer_QueryBetweenTheHalvesOfACaseOnlyRename_KeepsTheResult()
        {
            var t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var co = new FileChangeCoalescer(ignoreCase: true);
            co.Add(new FileChange(FileChangeKind.Deleted, "a"), t = t.AddSeconds(1));
            string first = Batch(co.TakeAll());
            co.Add(new FileChange(FileChangeKind.Renamed, "A", "a"), t = t.AddSeconds(1));
            Check.Equal("{Deleted a} {Created A}", first + " " + Batch(co.TakeAll()));

            foreach (string between in new[] { "none", "PendingCount", "IsPending", "TakeQuiet" })
            {
                co = new FileChangeCoalescer(ignoreCase: true);
                co.Add(new FileChange(FileChangeKind.Changed, "B"), t = t.AddSeconds(1));
                co.Add(new FileChange(FileChangeKind.Deleted, "B"), t = t.AddSeconds(1));
                string taken = "";
                if (between == "PendingCount") Check.Equal(1, co.PendingCount);
                if (between == "IsPending") Check.True(IsPending(co, "B"));
                if (between == "TakeQuiet") taken = Batch(co.TakeQuiet(t.AddSeconds(5), TimeSpan.FromSeconds(10)));
                co.Add(new FileChange(FileChangeKind.Renamed, "b", "B"), t = t.AddSeconds(1));
                Check.Equal("{Changed b | Renamed B -> b}", taken.Replace("{}", "") + Batch(co.TakeAll()), between);
            }
        }

        // As IOReview325's replay where names compare ignoring case, with queries and takes at random moments, above all
        // between the halves of Windows' pair for a case-only rename.
        public void Coalescer_CaseOnlyNamesWithQueriesBetween_ReplayToTheDisk()
        {
            var rng = new Random(3261);
            string[] names = { "a", "A", "b", "B", "c" };
            int id = 0, failures = 0;
            string? firstFailure = null;
            for (int trial = 0; trial < 60000; trial++)
            {
                var disk = new Dictionary<string, (string Name, int Id)>(StringComparer.OrdinalIgnoreCase);
                foreach (string n in names) if (rng.Next(3) == 0 && !disk.ContainsKey(n)) disk[n] = (n, ++id);
                var mirror = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var f in disk.Values) mirror[f.Name] = f.Id;
                var co = new FileChangeCoalescer(ignoreCase: true);
                var t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                var log = new StringBuilder("[" + string.Join(",", disk.Values.Select(f => f.Name).OrderBy(k => k, StringComparer.Ordinal)) + "]");
                bool ok = true;
                void Emit(FileChange c) { t = t.AddSeconds(1); co.Add(c, t); log.Append(' ').Append(c); }
                void Replay(IReadOnlyList<FileChange> batch)
                {
                    log.Append(" => {").Append(string.Join(" | ", batch)).Append('}');
                    foreach (FileChange c in batch)
                    {
                        switch (c.Kind)
                        {
                            case FileChangeKind.Created:
                            case FileChangeKind.Changed:
                                if (disk.TryGetValue(c.FullPath, out var f) && f.Name == c.FullPath) mirror[c.FullPath] = f.Id; else ok = false;
                                break;
                            case FileChangeKind.Deleted: mirror.Remove(c.FullPath); break;
                            case FileChangeKind.Renamed:
                                if (mirror.TryGetValue(c.OldFullPath!, out int m)) { mirror.Remove(c.OldFullPath!); mirror[c.FullPath] = m; }
                                else ok = false;
                                break;
                        }
                    }
                }
                void Interject()
                {
                    switch (rng.Next(5))
                    {
                        case 0: log.Append(" #").Append(co.PendingCount); break;
                        case 1: log.Append(" ?").Append(IsPending(co, names[rng.Next(names.Length)])); break;
                        case 2: Replay(co.TakeQuiet(t, TimeSpan.FromSeconds(rng.Next(4)), _ => rng.Next(3) != 0)); break;
                        case 3: Replay(co.TakeAll()); break;
                    }
                }
                int events = 1 + rng.Next(7);
                for (int e = 0; e < events; e++)
                {
                    string p1 = names[rng.Next(names.Length)], p2 = names[rng.Next(names.Length)];
                    switch (rng.Next(4))
                    {
                        case 0:
                            if (!disk.ContainsKey(p1))
                            {
                                bool asChanged = IsPending(co, p1) && rng.Next(2) == 0;
                                disk[p1] = (p1, ++id);
                                Emit(new FileChange(asChanged ? FileChangeKind.Changed : FileChangeKind.Created, p1));
                            }
                            break;
                        case 1: if (disk.TryGetValue(p1, out var c1)) { disk[p1] = (c1.Name, ++id); Emit(new FileChange(FileChangeKind.Changed, c1.Name)); } break;
                        case 2: if (disk.TryGetValue(p1, out var d1)) { disk.Remove(p1); Emit(new FileChange(FileChangeKind.Deleted, d1.Name)); } break;
                        default:
                            if (!disk.TryGetValue(p1, out var src) || p1 == src.Name && p2 == p1) break;
                            bool pair = false;
                            if (StringComparer.OrdinalIgnoreCase.Equals(src.Name, p2))
                            {
                                if (src.Name == p2) break;
                                pair = rng.Next(4) != 0;
                            }
                            else if (disk.TryGetValue(p2, out var over)) Emit(new FileChange(FileChangeKind.Deleted, over.Name));
                            disk.Remove(p1);
                            disk.Remove(p2);
                            disk[p2] = (p2, src.Id);
                            if (pair)
                            {
                                Emit(new FileChange(FileChangeKind.Deleted, src.Name));
                                if (rng.Next(2) == 0) Interject();
                            }
                            Emit(new FileChange(FileChangeKind.Renamed, p2, src.Name));
                            break;
                    }
                    if (rng.Next(3) == 0) Interject();
                }
                Replay(co.TakeAll());
                ok &= mirror.Count == disk.Count && disk.Values.All(f => mirror.TryGetValue(f.Name, out int v) && v == f.Id);
                if (!ok) { failures++; firstFailure ??= log.ToString(); }
            }
            Check.Equal(0, failures, failures + " failed; first: " + (firstFailure ?? ""));
        }
    }
}
