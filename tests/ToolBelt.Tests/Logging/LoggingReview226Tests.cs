using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using ToolBelt.Cli;
using ToolBelt.Diagnostics;
using ToolBelt.Logging;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Logging
{
    // Regressions from review round 226 (logging, diagnostics, CLI, fourteenth pass): each failed on the code before its fix.
    // The deep and cyclic aggregates overflowed the stack (or ran out of memory) on .NET Core, killing the process.
    public sealed class LoggingReview226Tests
    {
        private static readonly DateTimeOffset T0 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        // Aggregates n deep around two leaves: AggregateException.Message reads every message inside, recursively.
        private static AggregateException Deep(int n)
        {
            var e = new AggregateException(new InvalidOperationException("leaf a"), new InvalidOperationException("leaf b"));
            for (int i = 0; i < n; i++) e = new AggregateException(e);
            return e;
        }

        // An aggregate whose only member is itself (only reflection can make one).
        private static AggregateException Cyclic()
        {
            var agg = new AggregateException(new Exception("x"));
            foreach (FieldInfo f in typeof(AggregateException).GetFields(BindingFlags.NonPublic | BindingFlags.Instance))
            {
                object? v = f.GetValue(agg);
                if (v is Exception[] a) a[0] = agg;
                else if (v is ReadOnlyCollection<Exception> ro)
                {
                    var list = (IList<Exception>)typeof(ReadOnlyCollection<Exception>)
                        .GetField("list", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(ro)!;
                    list[0] = agg;
                }
            }
            Check.True(ReferenceEquals(agg.InnerExceptions[0], agg));
            return agg;
        }

        private static LogEvent Event(Exception ex) => new LogEvent(T0, LogLevel.Error, "cat", "boom", ex);

        public void ExceptionUtils_Describe_DeepAggregate_IsBounded()
        {
            string text = ExceptionUtils.Describe(Deep(50_000), includeStackTrace: false);
            Check.True(text.Contains("leaf a") && text.Contains("leaf b"), text.Substring(0, 200));
            // 1,000 deep came out 15.6 MB: each aggregate's message held every message below it.
            string mid = ExceptionUtils.Describe(Deep(1_000), includeStackTrace: false);
            Check.True(mid.Length < 1_000_000, mid.Length.ToString());
            // A shallow one keeps the runtime's message, members and all.
            string shallow = ExceptionUtils.Describe(Deep(2), includeStackTrace: false);
            Check.True(shallow.Contains(Deep(2).Message), shallow);
        }

        public void ExceptionUtils_Describe_CyclicAggregate_Returns()
        {
            string text = ExceptionUtils.Describe(Cyclic(), includeStackTrace: false);
            Check.True(text.StartsWith("System.AggregateException: ", StringComparison.Ordinal), text);
        }

        public void LogFormatters_DeepAggregate_DoNotOverflow()
        {
            // Past 64 levels each formatter lists the first 256 exceptions, so the leaves are not reached.
            LogEvent ev = Event(Deep(50_000));
            const string More = "more inner exceptions not shown";
            Check.True(LogFormatters.Plain(ev).Contains(More));
            Check.True(LogFormatters.Compact(ev).Contains("AggregateException: One or more errors occurred."));
            var structured = new StructuredTextFormatter(new[] { LogField.Message, LogField.Exception });
            Check.True(structured.Format(ev).Contains(More));
            string line = SyslogSink.Format(ev, SyslogFacility.User, "host", "app", "1");
            Check.True(line.Contains(More), line.Substring(0, Math.Min(200, line.Length)));
            Check.True(LogFormatters.Compact(Event(Cyclic())).Contains("AggregateException"));
        }

        public async Task ConsoleApp_DeepOrCyclicAggregate_IsExitCode70()
        {
            foreach (bool verbose in new[] { false, true })
            {
                foreach (Exception ex in new Exception[] { Deep(50_000), Cyclic() })
                {
                    var err = new StringWriter();
                    int code = await ConsoleApp.RunAsync(_ => throw ex, err, verbose, false, CancellationToken.None);
                    Check.Equal(ExitCodes.Software, code);
                    Check.True(err.ToString().StartsWith("error: ", StringComparison.Ordinal), err.ToString().Substring(0, 100));
                }
            }
        }

        // Guard: the walk that replaced Flatten classifies as Flatten did, over random aggregate trees.
        public async Task ConsoleApp_AggregateTrees_ClassifyAsFlattenDid()
        {
            var rng = new Random(226);
            for (int trial = 0; trial < 400; trial++)
            {
                Exception tree = Tree(rng, 0);
                IReadOnlyCollection<Exception> leaves = tree is AggregateException agg ? agg.Flatten().InnerExceptions : new[] { tree };
                var leaf = new List<Exception>(leaves);
                int expected = leaf.Count == 1 && leaf[0] is ArgumentException ? ExitCodes.Usage : ExitCodes.Software;
                int code = await ConsoleApp.RunAsync(_ => throw tree, new StringWriter(), false, false, CancellationToken.None);
                Check.Equal(expected, code, "trial " + trial);

                bool allCancelled = leaf.Count > 0 && leaf.TrueForAll(e => e is OperationCanceledException) || tree is OperationCanceledException;
                using var cts = new CancellationTokenSource();
                cts.Cancel();
                int cancelled = await ConsoleApp.RunAsync(_ => throw tree, new StringWriter(), false, false, cts.Token);
                if (allCancelled) Check.Equal(ExitCodes.Interrupted, cancelled, "trial " + trial);
                else Check.True(cancelled != ExitCodes.Interrupted, "trial " + trial);
            }
        }

        private static Exception Tree(Random rng, int depth)
        {
            int kind = rng.Next(depth > 3 ? 3 : 5);
            if (kind == 0) return new ArgumentException("arg");
            if (kind == 1) return new InvalidOperationException("op");
            if (kind == 2) return new OperationCanceledException();
            var inner = new Exception[rng.Next(4)];
            for (int i = 0; i < inner.Length; i++) inner[i] = Tree(rng, depth + 1);
            return new AggregateException(inner);
        }

        public void FirstChanceMonitor_DeepAggregate_IsReported()
        {
            foreach (Exception ex in new Exception[] { Deep(50_000), Cyclic() })
            {
                var records = new List<FirstChanceRecord>();
                using var monitor = new FirstChanceMonitor(records.Add, attach: false, clock: () => T0);
                monitor.Observe(ex);
                Check.Equal(1, records.Count);
            }
        }

        // DateTimeOffset.MinValue meant "never reported": a clock at MinValue reported every repeat.
        public void FirstChanceMonitor_ClockAtMinValue_StillThrottles()
        {
            foreach (DateTimeOffset at in new[] { DateTimeOffset.MinValue, T0 })
            {
                var records = new List<FirstChanceRecord>();
                using var monitor = new FirstChanceMonitor(records.Add, attach: false, clock: () => at);
                for (int i = 0; i < 5; i++) monitor.Observe(new InvalidOperationException("same"));
                Check.Equal(1, records.Count, at.ToString("o", System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        public async Task HealthCheck_ProbeThrowingDeepAggregate_IsReported()
        {
            HealthReport report = await new HealthCheck()
                .Add("deep", (Func<ProbeResult>)(() => throw Deep(50_000)))
                .Add("cyclic", (Func<ProbeResult>)(() => throw Cyclic()))
                .RunAsync();
            Check.Equal(2, report.Probes.Count);
            foreach (ProbeReport p in report.Probes)
            {
                Check.Equal(HealthStatus.Unhealthy, p.Status);
                Check.True(p.Message!.StartsWith("One or more errors occurred.", StringComparison.Ordinal), p.Message);
            }
        }

        // The timed-out probe's token source was disposed when the run returned, while the probe still ran: its token's
        // WaitHandle and Register threw ObjectDisposedException.
        public async Task HealthCheck_AbandonedProbe_CanStillUseItsToken()
        {
            var after = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
            HealthReport report = await new HealthCheck()
                .Add("slow", async ct =>
                {
                    await Task.Delay(300);
                    try
                    {
                        bool signalled = ct.WaitHandle.WaitOne(0);
                        using (ct.Register(() => { })) { }
                        after.SetResult(signalled ? null : new Exception("the token was not cancelled"));
                    }
                    catch (Exception ex) { after.SetResult(ex); }
                    return ProbeResult.Healthy();
                }, TimeSpan.FromMilliseconds(50))
                .RunAsync();
            Check.True(report.Probes[0].TimedOut);
            Task done = await Task.WhenAny(after.Task, Task.Delay(10_000));
            Check.True(done == after.Task, "the probe never finished");
            Exception? seen = await after.Task;
            Check.True(seen is null, seen?.ToString() ?? "");
        }

        // Past the longest string, the StringBuilder threw OutOfMemoryException, not an argument error.
        public void ProgressBar_HugeWidth_IsAnArgumentError()
        {
            foreach (int width in new[] { int.MaxValue, 0x3FFFFFDF })
            {
                Check.Equal("width", Check.Throws<ArgumentOutOfRangeException>(() => ProgressBar.Render(0.5, width)).ParamName);
                Check.Equal("width", Check.Throws<ArgumentOutOfRangeException>(() => ProgressBar.RenderWithPercent(0.5, width)).ParamName);
            }
            Check.Equal("[█░] 50%", ProgressBar.RenderWithPercent(0.5, 2));
        }

        // A message ending in a line break left a last line of only the indent ("line one\r\n  ").
        public void ExceptionUtils_Describe_TrailingLineBreak_LeavesNoIndentOnlyLine()
        {
            string nl = Environment.NewLine;
            Check.Equal("System.InvalidOperationException: line one",
                ExceptionUtils.Describe(new InvalidOperationException("line one\n"), includeStackTrace: false));
            Check.Equal("System.Exception: outer" + nl + "  System.InvalidOperationException: inner",
                ExceptionUtils.Describe(new Exception("outer", new InvalidOperationException("inner\r\n")), includeStackTrace: false));
            // An empty line in the middle has no indent either; a later line keeps it.
            Check.Equal("System.Exception: a" + nl + nl + "  b",
                ExceptionUtils.Describe(new Exception("a\n\nb"), includeStackTrace: false));
            Check.Equal("System.Exception: a  ", ExceptionUtils.Describe(new Exception("a  "), includeStackTrace: false));
        }
    }
}
