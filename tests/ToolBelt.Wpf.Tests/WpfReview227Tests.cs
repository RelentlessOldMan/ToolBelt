using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using ToolBelt.Tests.Framework;
using ToolBelt.Wpf;

namespace ToolBelt.Wpf.Tests
{
    /// <summary>Regressions from review round 227 (WPF satellite, fourteenth pass): each test failed before its fix.</summary>
    public sealed class WpfReview227Tests
    {
        private static BindingFailure Parse(BindingFailureListener listener, string message)
        {
            listener.Clear();
            listener.TraceEvent(null, "System.Windows.Data", TraceEventType.Error, 40, message);
            return listener.Failures.Single();
        }

        // ---------- BindingFailure parsing ----------

        // The path regex rescanned the rest of the message from every "Path=" that led nowhere: 192,000 characters took
        // 99 s, inside WPF's binding engine on the UI thread.
        public void BindingFailure_LongRepetitiveMessage_IsParsedInLinearTime()
        {
            FileDropBehaviorTests.RunSta(() =>
            {
                using var listener = new BindingFailureListener();
                foreach (string unit in new[] { "BindingExpression:Path=x", "BindingExpression:Path=[a;", "target property is 'x" })
                {
                    string message = string.Concat(Enumerable.Repeat(unit, 16_000));
                    var watch = Stopwatch.StartNew();
                    BindingFailure f = Parse(listener, message);
                    watch.Stop();
                    Check.True(watch.Elapsed < TimeSpan.FromSeconds(5), unit + ": " + watch.Elapsed);
                    Check.Equal(message, f.Message);
                }
            });
        }

        // Guard: the one-pass parsers give what the regular expressions gave, over random messages built from the pieces
        // that matter.
        public void BindingFailure_Parsing_MatchesTheRegexes()
        {
            string[] pieces = { "BindingExpression:Path=", "; DataItem=", ";", "[", "]", "a", "b.c", " ", "target property is '", "'", "Path=", "DataItem=" };
            var rng = new Random(227);
            FileDropBehaviorTests.RunSta(() =>
            {
                using var listener = new BindingFailureListener();
                for (int trial = 0; trial < 20_000; trial++)
                {
                    var sb = new StringBuilder("x");
                    int n = rng.Next(12);
                    for (int i = 0; i < n; i++) sb.Append(pieces[rng.Next(pieces.Length)]);
                    sb.Append('x');
                    string message = sb.ToString();
                    BindingFailure f = Parse(listener, message);
                    string? path = Group(message, @"BindingExpression:Path=(.*?); DataItem=") ?? Group(message, @"BindingExpression:Path=((?:\[[^\]]*\]|[^;\[])*);");
                    Check.Equal(path, f.Path, message);
                    Check.Equal(Group(message, @"target property is '([^']*)'"), f.TargetProperty, message);
                }
            });
        }

        private static string? Group(string s, string pattern)
        {
            var m = Regex.Match(s, pattern, RegexOptions.Singleline);
            return m.Success ? m.Groups[1].Value : null;
        }

        // ---------- BindingFailureListener ----------

        private sealed class DenyAll : TraceFilter
        {
            public override bool ShouldTrace(TraceEventCache? cache, string source, TraceEventType eventType, int id, string? formatOrMessage, object?[]? args, object? data1, object?[]? data)
                => false;
        }

        private sealed class OnlyId : TraceFilter
        {
            public override bool ShouldTrace(TraceEventCache? cache, string source, TraceEventType eventType, int id, string? formatOrMessage, object?[]? args, object? data1, object?[]? data)
                => id == 4;
        }

        // Filter was ignored: a filter that refused everything still recorded every failure.
        public void BindingFailureListener_HonoursItsFilter()
        {
            FileDropBehaviorTests.RunSta(() =>
            {
                using var listener = new BindingFailureListener { Filter = new DenyAll() };
                listener.TraceEvent(null, "s", TraceEventType.Error, 40, "a");
                listener.TraceEvent(null, "s", TraceEventType.Error, 40, "a {0}", 1);
                listener.TraceData(null, "s", TraceEventType.Error, 40, "a");
                listener.TraceData(null, "s", TraceEventType.Error, 40, "a", "b");
                Check.Equal(0, listener.Failures.Count);

                listener.Filter = new OnlyId();
                listener.TraceEvent(null, "s", TraceEventType.Error, 40, "a");
                listener.TraceEvent(null, "s", TraceEventType.Error, 4, "b");
                listener.TraceData(null, "s", TraceEventType.Error, 4, "c", "d");
                Check.Equal("b|c, d", string.Join("|", listener.Failures.Select(f => f.Message)));
            });
        }

        private sealed class Bad
        {
            public override string ToString() => throw new InvalidOperationException("tostring");
        }

        // An argument whose ToString threw escaped the listener into the traced call.
        public void BindingFailureListener_ThrowingToString_IsReported()
        {
            FileDropBehaviorTests.RunSta(() =>
            {
                using var listener = new BindingFailureListener();
                listener.TraceEvent(null, "s", TraceEventType.Error, 40, "x {0}", new Bad());
                listener.TraceData(null, "s", TraceEventType.Error, 40, new Bad());
                listener.TraceData(null, "s", TraceEventType.Error, 40, "a", new Bad());
                Check.Equal("x {0} <ToString threw InvalidOperationException>|<ToString threw InvalidOperationException>|a, <ToString threw InvalidOperationException>",
                    string.Join("|", listener.Failures.Select(f => f.Message)));
            });
        }

        // ---------- DebugConverter ----------

        // A value whose ToString threw made Convert throw, so WPF dropped the value the binding carried.
        public void DebugConverter_ThrowingToString_StillPassesThrough()
        {
            var lines = new List<string>();
            var c = new DebugConverter { Log = lines.Add };
            var bad = new Bad();
            Check.True(ReferenceEquals(bad, c.Convert(bad, typeof(object), null, CultureInfo.InvariantCulture)));
            Check.True(ReferenceEquals(bad, c.ConvertBack(bad, typeof(object), new Bad(), CultureInfo.InvariantCulture)));
            Check.Equal(2, lines.Count);
            Check.True(lines[1].Contains("parameter='<ToString threw InvalidOperationException>'"), lines[1]);
        }

        // ---------- ValidationRuleSet ----------

        private sealed class Chain : RuleValidatedObject
        {
            private int _a;
            public Chain()
            {
                Rules.For(nameof(B), () => B).Must(v => v < 10, "B").DependsOn(nameof(A));
                Rules.For(nameof(C), () => C).Must(v => v < 10, "C").DependsOn(nameof(B));
                Rules.For(nameof(D), () => D).Must(v => v < 10, "D").DependsOn(nameof(C), nameof(D));   // a cycle and a self-edge
                Rules.For(nameof(C), () => C).DependsOn(nameof(D));
            }
            public int A { get => _a; set => SetAndValidate(ref _a, value); }
            public int B => A * 2;
            public int C => B + 1;
            public int D => C + 1;
        }

        // DependsOn was one level deep: with C depending on B and B on A, a change to A left C's errors stale.
        public void RuleValidatedObject_DependsOn_IsTransitive()
        {
            var vm = new Chain();
            vm.A = 100;
            foreach (string p in new[] { "B", "C", "D" })
                Check.Equal(p, string.Join("|", vm.GetErrors(p).Cast<string>()), p);
            vm.A = 0;
            Check.False(vm.HasErrors);
        }

        // Mixed types: a value the bounds can't be compared with threw out of Validate (and so out of the setter), and
        // bounds of two types threw with no ParamName.
        public void RuleBuilder_RangeOverMixedTypes_FailsTheRuleOrNamesMax()
        {
            object value = "str";
            var set = new ValidationRuleSet();
            set.For<object>("X", () => value).Range(1, 5);
            Check.Equal("X must be between 1 and 5.", string.Join("|", set.Validate("X")));
            value = 3;
            Check.Equal(0, set.Validate("X").Count);
            value = new object();
            Check.Equal(1, set.Validate("X").Count);

            var ex = Check.Throws<ArgumentException>(() => new ValidationRuleSet().For<object>("X", () => 1).Range(1, 2.5));
            Check.Equal("max", ex.ParamName);
            var ic = Check.Throws<ArgumentException>(() => new ValidationRuleSet().For<IComparable>("X", () => 1).Range(1, "a"));
            Check.Equal("max", ic.ParamName);
        }

        // ---------- PlotPresenter ----------

        // With MinZoom below the smallest scale WPF can invert, a figure too big for it kept the old view: FitToView did
        // nothing.
        public void PlotPresenter_FitToView_HugeFigure_FitsAtTheSmallestInvertibleScale()
        {
            FileDropBehaviorTests.RunSta(() =>
            {
                var p = new PlotPresenter { MinZoom = 1e-12 };
                var drawing = new GeometryDrawing(Brushes.Black, null, new RectangleGeometry(new Rect(0, 0, 1e10, 1e10)));
                p.Source = new DrawingImage(drawing);
                p.Measure(new Size(100, 100));
                p.Arrange(new Rect(0, 0, 100, 100));
                p.ResetView();
                Check.Equal(1.0, p.ViewTransform.M11);
                p.FitToView();
                Matrix m = p.ViewTransform;
                Check.True(m.HasInverse);
                Check.Equal(5e-8, m.M11);
                Check.Equal(5e-8, m.M22);
                // Centred: the figure's centre is the view's.
                Point centre = m.Transform(new Point(5e9, 5e9));
                Check.True(Math.Abs(centre.X - 50) < 1e-6 && Math.Abs(centre.Y - 50) < 1e-6, centre.ToString(CultureInfo.InvariantCulture));
                // FitMatrix itself stays the exact fit, which has no inverse (as its doc says).
                Check.False(PlotPresenter.FitMatrix(new Size(1e10, 1e10), new Size(100, 100)).HasInverse);
                // A MaxZoom below that scale still refuses the view.
                var q = new PlotPresenter { MinZoom = 1e-12, MaxZoom = 1e-8, Source = new DrawingImage(drawing) };
                q.Measure(new Size(100, 100));
                q.Arrange(new Rect(0, 0, 100, 100));
                q.FitToView();
                Check.True(q.ViewTransform.HasInverse);
                Check.Equal(1.0, q.ViewTransform.M11);   // the view it had, not a scale above MaxZoom
            });
        }
    }
}
