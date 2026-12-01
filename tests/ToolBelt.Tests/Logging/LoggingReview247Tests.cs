using System;
using System.Collections;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using ToolBelt.Cli;
using ToolBelt.Diagnostics;
using ToolBelt.Logging;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Logging
{
    // Regressions from review round 247 (logging, diagnostics, CLI, sixteenth pass): each failed on the code before its fix.
    public sealed class LoggingReview247Tests
    {
        private static readonly DateTimeOffset T0 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        // Blocks the first write of "A" until released.
        private sealed class BlockingSink : ILogSink
        {
            public readonly List<string> Seen = new List<string>();
            public readonly ManualResetEventSlim Gate = new ManualResetEventSlim(false);
            public readonly ManualResetEventSlim Entered = new ManualResetEventSlim(false);
            private int _blocked;
            public void Emit(LogEvent e)
            {
                if (e.Message == "A" && Interlocked.Exchange(ref _blocked, 1) == 0) { Entered.Set(); Gate.Wait(); }
                lock (Seen) Seen.Add(e.Message);
            }
            public void Dispose() { lock (Seen) Seen.Add("disposed"); }
        }

        private static string Run(params string[] messages)
        {
            var inner = new BlockingSink();
            var sink = new RateLimitedSink(inner, TimeSpan.FromHours(1), () => T0, ownsInner: true);
            var first = Task.Run(() => sink.Emit(new LogEvent(T0, LogLevel.Info, "c", "A", null)));
            Check.True(inner.Entered.Wait(10_000), "the first write never started");
            foreach (string m in messages) sink.Emit(new LogEvent(T0, LogLevel.Info, "c", m, null));
            sink.Dispose();
            inner.Gate.Set();
            Check.True(first.Wait(10_000), "the first write never finished");
            // Drained: nothing is left in the bookkeeping (a run left marked as handed over leaked one entry per hand-over).
            foreach (string field in new[] { "_handedRuns", "_inFlight" })
            {
                var table = (IEnumerable)typeof(RateLimitedSink).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(sink)!;
                Check.False(table.GetEnumerator().MoveNext(), field + " is not empty");
            }
            return string.Join(" | ", inner.Seen);
        }

        // An event handed over after its run's summary was overtaken by the thread's next event, which had no summary to
        // hand over and went straight to the sink: A (in flight elsewhere), A, B, C came out C, A, the summary, B.
        public void RateLimitedSink_EventAfterAHandedOne_StaysBehindIt()
        {
            Check.Equal("A | A (repeated 1 times) | B | C | disposed", Run("A", "B", "C"));
        }

        // The same with a longer tail of distinct events, and repeats further on.
        public void RateLimitedSink_TailAfterAHandedOne_KeepsItsOrder()
        {
            Check.Equal("A | A (repeated 2 times) | B | C | D | D (repeated 1 times) | E | disposed",
                Run("A", "A", "B", "C", "D", "D", "E"));
        }
        // The reservoir picked its slot as NextDouble() · Count, and a seeded Random's NextDouble takes only 2³¹ − 1 evenly
        // spaced values: at a count of 2³³ only every fourth slot could ever be replaced.
        public void MetricsRegistry_PastTwoToThe31Samples_EverySlotCanBeReplaced()
        {
            const int Kept = 1 << 20;
            var registry = new MetricsRegistry(Kept);
            for (int i = 0; i < Kept; i++) registry.Record("t", 0.0);
            var timers = (IDictionary)typeof(MetricsRegistry).GetField("_timers", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(registry)!;
            object samples = timers["t"]!;
            FieldInfo count = samples.GetType().GetField("Count")!;
            var kept = (List<double>)samples.GetType().GetField("Kept")!.GetValue(samples)!;
            for (int j = 1; j <= 400_000; j++)
            {
                count.SetValue(samples, (1L << 33) - 1);   // the Record makes it 2³³
                registry.Record("t", j);
            }
            int hits = 0, offFour = 0;
            for (int i = 0; i < Kept; i++)
            {
                if (kept[i] == 0.0) continue;
                hits++;
                if (i % 4 != 0) offFour++;
            }
            // About 400,000 · 2²⁰ / 2³³ ≈ 49 replacements, three quarters of them off a multiple of 4.
            Check.True(hits >= 20 && hits <= 100, "replacements: " + hits);
            Check.True(offFour >= hits / 2, "off a multiple of 4: " + offFour + " of " + hits);
        }

        // Next() returns these in turn.
        private sealed class ScriptedRandom : Random
        {
            private readonly Queue<int> _values;
            public ScriptedRandom(params int[] values) { _values = new Queue<int>(values); }
            public override int Next() => _values.Dequeue();
        }

        // Guard for the slot draw itself: a draw of 2³⁰ or more is rejected, and so is a 63-bit value at or above the
        // largest multiple of n, so every slot is equally likely.
        public void MetricsRegistry_SlotDraw_RejectsTheUnevenTail()
        {
            MethodInfo draw = typeof(MetricsRegistry).GetMethod("UniformBelow", BindingFlags.NonPublic | BindingFlags.Static)!;
            long n = 3L << 61;   // the largest multiple below 2⁶³ is n itself
            // First draw: 2³⁰ (rejected), then low 0, mid 0, top 7 → 7·2⁶⁰ ≥ n (rejected); then 5, 0, 1 → 2⁶⁰ + 5.
            var random = new ScriptedRandom(1 << 30, 0, 0, 7, 5, 0, 1);
            Check.Equal((1L << 60) + 5, (long)draw.Invoke(null, new object[] { random, n })!);
            Check.Equal(4L, (long)draw.Invoke(null, new object[] { new ScriptedRandom(10, 0, 0), 6L })!);
        }
        private const string Blocks = "▁▂▃▄▅▆▇█";

        // The exact level: (v − lo) / (hi − lo) · 7 rounded half away from zero, on the doubles as exact fractions.
        private static int ExactLevel(double v, double lo, double hi)
        {
            BigInteger Fixed(double d)
            {
                // d · 2¹¹⁰⁰, exact.
                long bits = BitConverter.DoubleToInt64Bits(d);
                int e = (int)((bits >> 52) & 0x7FF);
                BigInteger m = bits & 0xFFFFFFFFFFFFFL;
                if (e != 0) m += BigInteger.One << 52;
                BigInteger r = m << (Math.Max(e, 1) - 1075 + 1100);
                return bits < 0 ? -r : r;
            }
            BigInteger num = 7 * (Fixed(v) - Fixed(lo)), den = Fixed(hi) - Fixed(lo);
            BigInteger q = BigInteger.DivRem(num, den, out BigInteger rem);
            return (int)q + (2 * rem >= den ? 1 : 0);
        }

        // Near a half the rounding of t decided the level: the middle value of [−Max, −3.2e-189, Max] is a hair below half
        // way (level 3), but t rounded to ½ and it drew at level 4.
        public void Sparkline_NearAHalf_TakesTheExactLevel()
        {
            Check.Equal("▁▄█", Sparkline.Render(new[] { -double.MaxValue, -3.2e-189, double.MaxValue }));
            Check.Equal("▁▅█", Sparkline.Render(new[] { -double.MaxValue, 0.0, double.MaxValue }));
            // 0.5 / 7 of the way from 0 to 1 is not a double; its nearest neighbours fall either side of the half.
            double half = 0.5 / 7;
            double below = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(half) - 1);
            double above = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(half) + 1);
            foreach (double v in new[] { below, half, above })
                Check.Equal(Blocks[ExactLevel(v, 0, 1)].ToString(), Sparkline.Render(new[] { 0.0, v, 1.0 }).Substring(1, 1), "v = " + v.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
        }

        // Randomized: values placed on or next to each half-way point, across the whole exponent range.
        public void Sparkline_Randomized_MatchesTheExactLevel()
        {
            var rng = new Random(247);
            double Any()
            {
                double m = rng.NextDouble() + 0.5;
                int e = rng.Next(-1070, 1020);
                double d = m * Math.Pow(2, e);
                return rng.Next(2) == 0 ? -d : d;
            }
            int checkedCount = 0;
            for (int trial = 0; trial < 4000; trial++)
            {
                double lo = Any(), hi = Any();
                if (lo > hi) { double t = lo; lo = hi; hi = t; }
                if (!(lo < hi) || double.IsInfinity(lo) || double.IsInfinity(hi)) continue;
                int k = rng.Next(7);
                double v = lo + (hi / 14 - lo / 14) * (2 * k + 1);
                long step = rng.Next(-3, 4);
                v = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(v) + (v < 0 ? -step : step));
                if (double.IsNaN(v) || double.IsInfinity(v) || v < lo || v > hi) continue;
                string s = Sparkline.Render(new[] { lo, v, hi });
                Check.Equal(Blocks[ExactLevel(v, lo, hi)].ToString(), s.Substring(1, 1), "lo " + lo.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + " v " + v.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + " hi " + hi.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
                checkedCount++;
            }
            Check.True(checkedCount > 2000, "checked " + checkedCount);
        }

        // A timeout under a millisecond was reported as "Timed out after 0 ms".
        public void HealthCheck_SubMillisecondTimeout_IsReportedAsGiven()
        {
            HealthReport report = new HealthCheck()
                .Add("hang", async ct => { await Task.Delay(Timeout.Infinite, ct); return ProbeResult.Healthy(); }, TimeSpan.FromTicks(3000))
                .RunAsync().GetAwaiter().GetResult();
            Check.True(report.Probes[0].TimedOut);
            Check.Equal("Timed out after 0.3 ms.", report.Probes[0].Message);
        }
    }
}
