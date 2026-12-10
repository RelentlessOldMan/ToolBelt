using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Windows;
using ToolBelt.Tests.Framework;
using ToolBelt.Wpf;

namespace ToolBelt.Wpf.Tests
{
    /// <summary>Regressions from review round 328 (WPF satellite, twentieth pass): each test failed before its fix.</summary>
    public sealed class WpfReview328Tests
    {
        // A default ImmutableArray (an unset struct field or property) threw InvalidOperationException from its Count, so
        // the converter threw out of the binding; it has no items. Empty and filled arrays still convert by their count.
        public void CountToVisibility_DefaultImmutableArray_IsEmpty()
        {
            foreach (bool invert in new[] { false, true })
            {
                var c = new CountToVisibilityConverter { Invert = invert };
                Visibility shown = invert ? Visibility.Collapsed : Visibility.Visible, hidden = invert ? Visibility.Visible : Visibility.Collapsed;
                Check.Equal(hidden, c.Convert(default(ImmutableArray<int>), typeof(Visibility), null, CultureInfo.InvariantCulture), "default int");
                Check.Equal(hidden, c.Convert(default(ImmutableArray<string>), typeof(Visibility), null, CultureInfo.InvariantCulture), "default string");
                Check.Equal(hidden, c.Convert(ImmutableArray<int>.Empty, typeof(Visibility), null, CultureInfo.InvariantCulture), "empty");
                Check.Equal(shown, c.Convert(ImmutableArray.Create(1), typeof(Visibility), null, CultureInfo.InvariantCulture), "one");
                Check.Equal(shown, c.Convert(ImmutableList.Create("a"), typeof(Visibility), null, CultureInfo.InvariantCulture), "list");
            }
        }
    }
}
