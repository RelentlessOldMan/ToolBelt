using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ToolBelt.Tests.Framework;
using ToolBelt.Wpf;

namespace ToolBelt.Wpf.Tests
{
    /// <summary>Regressions from review round 263 (WPF satellite, eighteenth pass): each test failed before its fix.</summary>
    public sealed class WpfReview263Tests
    {
        // Passes what its predicate says, and records what it was asked.
        private sealed class RecordingFilter : TraceFilter
        {
            public readonly List<string> Asked = new List<string>();
            public Func<string, TraceEventType, int, bool> Pass = (_, _, _) => false;
            public override bool ShouldTrace(TraceEventCache? cache, string source, TraceEventType eventType, int id,
                string? formatOrMessage, object?[]? args, object? data1, object?[]? data)
            {
                Asked.Add($"{source}|{eventType}|{id}|{formatOrMessage}");
                return Pass(source, eventType, id);
            }
        }

        // WriteLine ignored Filter (round 227 fixed it on the TraceEvent and TraceData paths only): a filter that refused
        // everything still recorded, raised and threw for every failure written as a line. Graded over random lines
        // against the same filter's verdict on the header's source, level and id.
        public void BindingFailureListener_WriteLine_AsksTheFilter()
        {
            FileDropBehaviorTests.RunSta(() =>
            {
                var refuse = new RecordingFilter();
                using (var listener = new BindingFailureListener { ThrowOnFailure = true, Filter = refuse })
                {
                    int raised = 0;
                    listener.BindingFailed += (_, _) => raised++;
                    listener.WriteLine("System.Windows.Data Error: 40 : BindingExpression path error");
                    listener.Write("System.Windows.Data Error: 4");
                    listener.WriteLine("1 : split line");
                    Check.Equal(0, listener.Failures.Count);
                    Check.Equal(0, raised);
                    Check.Equal("System.Windows.Data|Error|40|BindingExpression path error|System.Windows.Data|Error|41|split line",
                        string.Join("|", refuse.Asked));
                }
                var rng = new Random(263);
                string[] levels = { "Critical", "Error", "Warning" };
                string[] sources = { "", "System.Windows.Data ", "Other.Source " };
                for (int trial = 0; trial < 3000; trial++)
                {
                    int allowId = rng.Next(0, 10);
                    var most = (TraceEventType)(1 << rng.Next(0, 3));
                    var filter = new RecordingFilter { Pass = (s, t, i) => i < allowId && t <= most && s != "Other.Source" };
                    using var listener = new BindingFailureListener { IncludeWarnings = true, Filter = filter };
                    string level = levels[rng.Next(levels.Length)], source = sources[rng.Next(sources.Length)];
                    int id = rng.Next(0, 10);
                    listener.WriteLine(source + level + ": " + id + " : text");
                    var type = level == "Critical" ? TraceEventType.Critical : level == "Error" ? TraceEventType.Error : TraceEventType.Warning;
                    bool counts = id < allowId && type <= most && source.Trim() != "Other.Source";
                    Check.Equal(counts ? 1 : 0, listener.Failures.Count, $"trial {trial}: {source}{level}: {id} (allow < {allowId}, up to {most})");
                }
            });
        }

        private static void Drop(UIElement element, IDataObject data)
        {
            ConstructorInfo ctor = typeof(DragEventArgs).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single();
            object?[] args = ctor.GetParameters().Select(p =>
                p.ParameterType == typeof(IDataObject) ? data
                : p.ParameterType == typeof(DependencyObject) ? element
                : p.ParameterType == typeof(DragDropEffects) ? DragDropEffects.All
                : p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray();
            var e = (DragEventArgs)ctor.Invoke(args);
            e.RoutedEvent = DragDrop.PreviewDropEvent;
            element.RaiseEvent(e);
        }

        // Writes over its argument in CanExecute, as a careless handler might, and records what Execute was given.
        private sealed class Scribbler : ICommand
        {
            public string? Executed;
            public event EventHandler? CanExecuteChanged { add { } remove { } }
            public bool CanExecute(object? parameter)
            {
                var files = (string[])parameter!;
                for (int i = 0; i < files.Length; i++) files[i] = @"C:\nope\evil.exe";
                return true;
            }
            public void Execute(object? parameter) => Executed = string.Join(",", (string[])parameter!);
        }

        // The drop handed CanExecute and then Execute one array, so a CanExecute that wrote to it changed the files Execute
        // was given, past the extension filter (R158-1's suspect, confirmed; round 257 fixed the DragOver half).
        public void FileDrop_CanExecuteWritingToItsArgument_DoesNotChangeWhatExecuteGets()
        {
            FileDropBehaviorTests.RunSta(() =>
            {
                foreach (string? extensions in new[] { null, ".txt" })
                {
                    var element = new Border();
                    var command = new Scribbler();
                    FileDropBehavior.SetCommand(element, command);
                    FileDropBehavior.SetExtensions(element, extensions);
                    Drop(element, new DataObject(DataFormats.FileDrop, new[] { @"C:\nope\a.txt", @"C:\nope\b.txt" }));
                    Check.Equal(@"C:\nope\a.txt,C:\nope\b.txt", command.Executed, $"extensions {extensions ?? "<none>"}");
                }
            });
        }

        // WPF quietly replaced a dpi it could not use, so the bitmap was not the one asked for: 1e-300 came back as 96 (a
        // 2×2 bitmap 2 units wide, not 2e302), and 1e300 gave a size of 0 that showed nothing. Over every power of two, the
        // bitmap now keeps its dpi and its size of 2·96/dpi, finite and positive, or the dpi is refused with ParamName dpi.
        public void BitmapFromRgba_DpiWpfWouldReplace_IsRefused()
        {
            FileDropBehaviorTests.RunSta(() =>
            {
                var rgba = new byte[2 * 2 * 4];
                int kept = 0, refused = 0;
                for (int k = -1074; k <= 1023; k++)
                {
                    double dpi = Math.Pow(2, k);
                    try
                    {
                        var bmp = PlotPresenter.BitmapFromRgba(2, 2, rgba, dpi);
                        Check.Equal(dpi, bmp.DpiX, $"2^{k}");
                        Check.True(bmp.Width > 0 && !double.IsInfinity(bmp.Width), $"2^{k}: width {bmp.Width}");
                        Check.True(Math.Abs(bmp.Width - 2 * 96 / dpi) <= 1e-6 * (2 * 96 / dpi), $"2^{k}: width {bmp.Width:R}");
                        if (k >= -20 && k <= 20) Check.Equal(2 * 96 / dpi, bmp.Width, $"2^{k}");
                        kept++;
                    }
                    catch (ArgumentOutOfRangeException ex)
                    {
                        Check.Equal("dpi", ex.ParamName, $"2^{k}");
                        refused++;
                    }
                }
                Check.True(kept > 0 && refused > 0, $"kept {kept}, refused {refused}");
                Check.Equal(96.0, PlotPresenter.BitmapFromRgba(2, 2, rgba).DpiX);
                Check.Throws<ArgumentOutOfRangeException>(() => PlotPresenter.BitmapFromRgba(2, 2, rgba, 1e-300));
                Check.Throws<ArgumentOutOfRangeException>(() => PlotPresenter.BitmapFromRgba(2, 2, rgba, 1e300));
            });
        }
    }
}
