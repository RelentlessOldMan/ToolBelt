using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ToolBelt.Tests.Framework;
using ToolBelt.Wpf;

namespace ToolBelt.Wpf.Tests
{
    /// <summary>Regressions from review round 257 (WPF satellite, seventeenth pass): each test failed before its fix.</summary>
    public sealed class WpfReview257Tests
    {
        // WriteLine took the first "<level>: <id> : " anywhere in the line: an Information line whose text held "Error: 1 : "
        // was raised as a failure (and thrown with ThrowOnFailure), and a warning's text hid a later error. The level is
        // the header's. Graded over random lines whose header and text are built separately.
        public void BindingFailureListener_WriteLine_TakesTheLevelFromTheHeader()
        {
            FileDropBehaviorTests.RunSta(() =>
            {
                using (var listener = new BindingFailureListener { ThrowOnFailure = true })
                {
                    listener.WriteLine("System.Windows.Data Information: 10 : Cannot retrieve value using the binding; Error: 1 : x");
                    listener.WriteLine("System.Windows.Data NoError: 3 : the level is a whole word");
                    Check.Equal(0, listener.Failures.Count);
                }
                var rng = new Random(257);
                string[] levels = { "Critical", "Error", "Warning", "Information", "Verbose" };
                string[] fragments = { "", "Error: 1 : ", "Warning: 5 : ", "Critical: 9 : ", "a: b", ": 3 : ", "x Error: 2 : y" };
                for (int trial = 0; trial < 4000; trial++)
                {
                    bool warnings = rng.Next(2) == 0;
                    using var listener = new BindingFailureListener { IncludeWarnings = warnings };
                    string level = levels[rng.Next(levels.Length)];
                    int id = rng.Next(0, 100);
                    string text = fragments[rng.Next(fragments.Length)] + "t" + rng.Next(10) + fragments[rng.Next(fragments.Length)];
                    string source = rng.Next(3) == 0 ? "" : "System.Windows.Data ";
                    listener.WriteLine(source + level + ": " + id + " : " + text);
                    bool counts = level == "Critical" || level == "Error" || (level == "Warning" && warnings);
                    string what = $"trial {trial}: {source}{level}: {id} : {text} (warnings {warnings})";
                    Check.Equal(counts ? 1 : 0, listener.Failures.Count, what);
                    if (counts)
                    {
                        Check.Equal(id, listener.Failures[0].Code, what);
                        Check.Equal(text.Trim(), listener.Failures[0].Message, what);
                    }
                }
            });
        }

        private static DragEventArgs DragOver(UIElement element, IDataObject data)
        {
            ConstructorInfo ctor = typeof(DragEventArgs).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance).Single();
            object?[] args = ctor.GetParameters().Select(p =>
                p.ParameterType == typeof(IDataObject) ? data
                : p.ParameterType == typeof(DependencyObject) ? element
                : p.ParameterType == typeof(DragDropEffects) ? DragDropEffects.All
                : p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray();
            var e = (DragEventArgs)ctor.Invoke(args);
            e.RoutedEvent = DragDrop.PreviewDragOverEvent;
            element.RaiseEvent(e);
            return e;
        }

        // Records what CanExecute was given, then (if asked) writes over it, as a careless handler might.
        private sealed class Recorder : ICommand
        {
            public readonly List<string> Seen = new List<string>();
            public bool Scribble;
            public event EventHandler? CanExecuteChanged { add { } remove { } }
            public bool CanExecute(object? parameter)
            {
                var files = (string[])parameter!;
                Seen.Add(string.Join(",", files.Select(f => f ?? "<null>")));
                if (Scribble && files.Length > 0) files[0] = null!;
                return true;
            }
            public void Execute(object? parameter) { }
        }

        // CanExecute was handed the drag's cached array, so one that wrote to it changed what every later DragOver of the
        // drag saw (R250-1's suspect, confirmed).
        public void FileDrop_CanExecuteWritingToItsArgument_DoesNotChangeLaterDragOvers()
        {
            FileDropBehaviorTests.RunSta(() =>
            {
                var element = new Border();
                var command = new Recorder { Scribble = true };
                FileDropBehavior.SetCommand(element, command);
                var data = new DataObject(DataFormats.FileDrop, new[] { @"C:\nope\a.txt", @"C:\nope\b.txt" });
                DragOver(element, data);
                DragOver(element, data);
                Check.Equal(@"C:\nope\a.txt,C:\nope\b.txt|C:\nope\a.txt,C:\nope\b.txt", string.Join("|", command.Seen));
            });
        }

        // The cache was keyed on the source's own array, so a source that refilled it in place between DragOvers kept the
        // old filter: a .exe showed the Copy cursor under a ".txt" filter.
        public void FileDrop_SourceRefillingItsArray_IsFilteredAgain()
        {
            FileDropBehaviorTests.RunSta(() =>
            {
                var element = new Border();
                var command = new Recorder();
                FileDropBehavior.SetCommand(element, command);
                FileDropBehavior.SetExtensions(element, ".txt");
                var paths = new[] { @"C:\nope\a.txt" };
                var data = new DataObject(DataFormats.FileDrop, paths);
                Check.Equal(DragDropEffects.Copy, DragOver(element, data).Effects);
                paths[0] = @"C:\nope\evil.exe";
                Check.Equal(DragDropEffects.None, DragOver(element, data).Effects);
                Check.Equal(@"C:\nope\a.txt", string.Join("|", command.Seen));
            });
        }

        // A failure line whose id is not an int (too long, or digits outside ASCII) was dropped, though every failure is
        // raised; it is now reported with code −1.
        public void BindingFailureListener_WriteLine_ReportsAnIdThatIsNotAnInt()
        {
            FileDropBehaviorTests.RunSta(() =>
            {
                using var listener = new BindingFailureListener();
                int raised = 0;
                listener.BindingFailed += (_, _) => raised++;
                listener.WriteLine("System.Windows.Data Error: 99999999999 : huge id");
                listener.WriteLine("System.Windows.Data Error: \u0664\u0660 : arabic digits");
                listener.WriteLine("System.Windows.Data Error: 2147483647 : largest");
                Check.Equal(3, raised);
                Check.Equal("-1,-1,2147483647", string.Join(",", listener.Failures.Select(f => f.Code)));
                Check.Equal("huge id", listener.Failures[0].Message);
            });
        }
    }
}
