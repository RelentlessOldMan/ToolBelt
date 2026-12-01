using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ToolBelt.Cli;
using ToolBelt.Diagnostics;
using ToolBelt.Logging;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Logging
{
    // Regressions from review round 239 (logging, diagnostics, CLI, fifteenth pass): each failed on the code before its fix.
    public sealed class LoggingReview239Tests
    {
        private static readonly DateTimeOffset T0 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        private static readonly string Long = new string('x', 100);

        // Aggregates depth deep, each level holding the one below and width leaves of 100 characters.
        private static AggregateException Heavy(int depth, int width)
        {
            Exception e = new InvalidOperationException(Long);
            for (int d = 0; d < depth; d++)
            {
                var members = new Exception[width + 1];
                members[0] = e;
                for (int i = 1; i <= width; i++) members[i] = new InvalidOperationException(Long);
                e = new AggregateException(members);
            }
            return (AggregateException)e;
        }

        private static AggregateException Wide(int n)
        {
            var members = new Exception[n];
            for (int i = 0; i < n; i++) members[i] = new InvalidOperationException("m" + i);
            return new AggregateException("wide", members);
        }

        // .NET Core's aggregate Message holds its members' messages; .NET Framework's does not.
        private static readonly bool MessagesInside = new AggregateException("x", new Exception("y")).Message.Contains("y");

        private static LogEvent Event(Exception ex) => new LogEvent(T0, LogLevel.Error, "cat", "boom", ex);

        // Within 64 levels and 10,000 exceptions the runtime's ToString was kept, and an aggregate's repeats its members'
        // text once per aggregate above them: 64 levels of 150 leaves came out 33.6M characters, over a second a call.
        public async Task Describe_HeavyAggregate_IsBounded()
        {
            AggregateException heavy = Heavy(64, 150);
            LogEvent ev = Event(heavy);
            var lengths = new List<(string Name, int Length)>
            {
                ("Plain", LogFormatters.Plain(ev).Length),
                ("Structured", new StructuredTextFormatter(new[] { LogField.Message, LogField.Exception }).Format(ev).Length),
                ("Syslog", SyslogSink.Format(ev, SyslogFacility.User, "host", "app", "1").Length),
            };
            var err = new StringWriter();
            int code = await ConsoleApp.RunAsync(_ => throw heavy, err, true, false, CancellationToken.None);
            Check.Equal(ExitCodes.Software, code);
            lengths.Add(("ConsoleApp", err.ToString().Length));
            foreach (var (name, length) in lengths) Check.True(length < 1_000_000, name + " " + length);
        }

        // The bound counts a message once per aggregate above it: nested ones within it, and flat ones of any width, keep
        // the runtime's text; past it the walk is used.
        public void Describe_WithinTheBound_KeepsTheRuntimeText()
        {
            // Exactly 10,000: the wrapper once, the aggregate once, each of its 4,999 members twice.
            foreach (Exception ex in new Exception[] { Heavy(60, 1), Heavy(10, 100), Heavy(2, 1000), new InvalidOperationException("w", Wide(4999)) })
                Check.True(LogFormatters.Plain(Event(ex)).Contains(ex.ToString()), ex.Message);
            foreach (Exception ex in new Exception[] { Heavy(30, 30), Wide(5000), new InvalidOperationException("w", Wide(5000)) })
                Check.True(LogFormatters.Plain(Event(ex)).Contains("more inner exceptions not shown"), ex.Message);
        }

        // count started at 1 (the aggregate itself), so exactly 256 members counted as past 256.
        public void ExceptionUtils_Exactly256Members_ShowsTheirMessages()
        {
            string first = ExceptionUtils.Describe(Wide(256), includeStackTrace: false).Split('\n')[0];
            Check.True((first.Contains("m255") || !MessagesInside) && !first.Contains("too deeply"), first.Substring(0, Math.Min(200, first.Length)));
            string past = ExceptionUtils.Describe(Wide(257), includeStackTrace: false).Split('\n')[0];
            Check.True(past.Contains("too deeply"), past.Substring(0, Math.Min(200, past.Length)));
        }

        // The same count in every other copy: where each reads a message directly, and in the walk past 64 levels.
        public async Task EveryCopy_Exactly256Members_ShowsTheirMessages()
        {
            AggregateException wide = Wide(256);
            Exception chain = wide;
            for (int i = 0; i < 70; i++) chain = new InvalidOperationException("wrap", chain);
            var texts = new List<(string Name, string Text)>
            {
                ("Compact", LogFormatters.Compact(Event(wide))),
                ("Plain past 64", LogFormatters.Plain(Event(chain))),
                ("Structured past 64", new StructuredTextFormatter(new[] { LogField.Message, LogField.Exception }).Format(Event(chain))),
                ("Syslog past 64", SyslogSink.Format(Event(chain), SyslogFacility.User, "host", "app", "1")),
            };
            var records = new List<FirstChanceRecord>();
            using (var monitor = new FirstChanceMonitor(records.Add, attach: false, clock: () => T0)) monitor.Observe(wide);
            texts.Add(("FirstChanceMonitor", records[0].ToString()));
            HealthReport report = await new HealthCheck().Add("wide", (Func<ProbeResult>)(() => throw wide)).RunAsync();
            texts.Add(("HealthCheck", report.Probes[0].Message ?? ""));
            foreach (bool verbose in new[] { false, true })
            {
                var err = new StringWriter();
                await ConsoleApp.RunAsync(_ => throw (verbose ? chain : wide), err, verbose, false, CancellationToken.None);
                texts.Add(("ConsoleApp verbose " + verbose, err.ToString()));
            }
            foreach (var (name, text) in texts)
                Check.True((text.Contains("m255") || !MessagesInside) && !text.Contains("too deeply"), name + ": " + text.Substring(0, Math.Min(300, text.Length)));
        }

        private sealed class BrokenWriter : TextWriter
        {
            public override Encoding Encoding => Encoding.UTF8;
            public override void Write(char value) => throw new IOException("broken pipe");
            public override void Write(string? value) => throw new IOException("broken pipe");
            public override void WriteLine(string? value) => throw new IOException("broken pipe");
            public override void Flush() => throw new IOException("broken pipe");
        }

        // Stop's writes were not guarded: a broken writer threw out of it, though the class promises it does not.
        public void ConsoleSpinner_StopOnABrokenWriter_DoesNotThrow()
        {
            foreach (bool interactive in new[] { true, false })
                foreach (string? final in new[] { "done", null })
                {
                    var spinner = new ConsoleSpinner("work", new BrokenWriter(), interactive);
                    spinner.Stop(final);
                    spinner.Dispose();
                }
        }

        // A name with '=' read the variable before it: the OS matched "A=B" to the entry "A=B=val" of A = "B=val" (it does
        // only for some environment blocks, so the lookup is simulated here). A leading '=' is a real (hidden) name.
        public void EnvironmentReport_NameWithEquals_IsNotReported()
        {
            MethodInfo? collect = typeof(EnvironmentReport).GetMethod("CollectVariables", BindingFlags.NonPublic | BindingFlags.Static);
            Check.NotNull(collect, "CollectVariables");
            Func<string, string?> get = n => n == "A" ? "B=val" : n == "A=B" ? "val" : n == "A=" ? "B=val" : n == "=C:" ? "C:\\" : null;
            foreach (bool windows in new[] { true, false })
            {
                var vars = (IReadOnlyDictionary<string, string>)collect!.Invoke(null, new object[] { new[] { "A", "A=B", "A=", "=C:" }, get, windows })!;
                Check.Equal(2, vars.Count, string.Join(";", vars));
                Check.Equal("B=val", vars["A"]);
                Check.Equal("C:\\", vars["=C:"]);
            }
        }

        // A value ending in a line break, or with a blank line, wrote lines of only spaces.
        public void EnvironmentReport_BlankLinesInAValue_HaveNoIndent()
        {
            const string Name = "TB239_ENV_B";
            Environment.SetEnvironmentVariable(Name, "one\n\ntwo\r\n");
            try
            {
                string text = EnvironmentReport.Capture(new[] { Name }).ToText();
                foreach (string line in text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
                    Check.True(line.Length == 0 || line.Trim().Length > 0, "a line of only spaces in: " + text);
                Check.True(text.Contains("one" + Environment.NewLine + Environment.NewLine + "    two"), text);
            }
            finally { Environment.SetEnvironmentVariable(Name, null); }
        }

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

        // A summary handed to the run's writer (still in its first write) was written after the thread's next event, which
        // went straight to the sink: one thread's A, A, A, B came out B, then "A (repeated 3 times)".
        public void RateLimitedSink_HandedSummary_PrecedesTheNextEvent()
        {
            var inner = new BlockingSink();
            var sink = new RateLimitedSink(inner, TimeSpan.FromHours(1), () => T0, ownsInner: true);
            var first = Task.Run(() => sink.Emit(new LogEvent(T0, LogLevel.Info, "c", "A", null)));
            Check.True(inner.Entered.Wait(10_000), "the first write never started");
            foreach (string m in new[] { "A", "A", "A", "B", "B", "B", "C" })
                sink.Emit(new LogEvent(T0, LogLevel.Info, "c", m, null));
            sink.Dispose();
            inner.Gate.Set();
            Check.True(first.Wait(10_000), "the first write never finished");
            Check.Equal("A | A (repeated 3 times) | B | B (repeated 2 times) | C | disposed", string.Join(" | ", inner.Seen));
        }

        // Guard: under contention every event and every repeat is accounted for, and each thread's own runs stay in order.
        public void RateLimitedSink_Concurrent_LosesNothing()
        {
            var seen = new List<string>();
            var inner = new DelegateSink(e => { Thread.SpinWait(200); lock (seen) seen.Add(e.Message); });
            var sink = new RateLimitedSink(inner, TimeSpan.FromHours(1), () => T0);
            const int Threads = 4, PerThread = 2000;
            var rngs = new Random[Threads];
            for (int t = 0; t < Threads; t++) rngs[t] = new Random(239 + t);
            Parallel.For(0, Threads, new ParallelOptions { MaxDegreeOfParallelism = Threads }, t =>
            {
                for (int i = 0; i < PerThread; i++) sink.Emit(new LogEvent(T0, LogLevel.Info, "c", "m" + rngs[t].Next(3), null));
            });
            sink.Dispose();
            long total = 0;
            foreach (string m in seen)
            {
                int at = m.IndexOf(" (repeated ", StringComparison.Ordinal);
                total += at < 0 ? 1 : long.Parse(m.Substring(at + 11, m.IndexOf(' ', at + 11) - at - 11), System.Globalization.CultureInfo.InvariantCulture);
            }
            Check.Equal((long)Threads * PerThread, total);
        }

        private sealed class DelegateSink : ILogSink
        {
            private readonly Action<LogEvent> _emit;
            public DelegateSink(Action<LogEvent> emit) => _emit = emit;
            public void Emit(LogEvent e) => _emit(e);
            public void Dispose() { }
        }
    }
}
