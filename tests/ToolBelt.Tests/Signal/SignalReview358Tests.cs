using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using ToolBelt.Signal;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 358 (the R294-1 sweep): .NET Framework caps an array of elements wider than a byte at
    // 0x7FEFFFFF, below Array.MaxLength (0x7FFFFFC7), so a length between passed the checks there and threw
    // OutOfMemoryException; some lengths had no check at all and threw it on .NET too. Each test failed before its fix.
    // The Framework tests return at once on .NET, which allows those lengths (they would allocate there).
    public sealed class SignalReview358Tests
    {
        private static bool OnFramework => RuntimeInformation.FrameworkDescription.StartsWith(".NET Framework", StringComparison.Ordinal);
        private const int Past = 0x7FF00000;   // above .NET Framework's 0x7FEFFFFF, below Array.MaxLength

        private static string? Param(Action action) => Check.Throws<ArgumentException>(action).ParamName;

        // A list that claims a length without holding it: the limits are checked before anything is allocated.
        private sealed class Virtual<T> : IReadOnlyList<T>
        {
            public Virtual(int count) { Count = count; }
            public int Count { get; }
            public T this[int index] => default!;
            public IEnumerator<T> GetEnumerator() { for (int i = 0; i < Count; i++) yield return default!; }
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }


        public void ResampleLinear_FrameworkNewLength()
        {
            if (!OnFramework) return;
            Check.Equal("newLength", Param(() => Resample.Linear(new double[] { 1, 2 }, Past)));
        }

        public void ResampleToRate_FrameworkTargetRate()
        {
            if (!OnFramework) return;
            Check.Equal("targetRate", Param(() => Resample.ToRate(new double[] { 1, 2 }, 1, Past / 2)));
        }

        public void WindowCreate_FrameworkLength()
        {
            if (!OnFramework) return;
            Check.Equal("length", Param(() => Window.Create(WindowType.Hann, Past)));
        }

        public void WindowApply_FrameworkSamples()
        {
            if (!OnFramework) return;
            Check.Equal("samples", Param(() => Window.Apply(new Virtual<double>(Past), WindowType.Hann)));
        }

        public void Convolve_FrameworkResultLength()
        {
            if (!OnFramework) return;
            Check.Equal("b", Param(() => Convolution.Convolve(new Virtual<double>(Past / 2), new Virtual<double>(Past / 2 + 1))));
            Check.Equal("b", Param(() => Convolution.CrossCorrelate(new Virtual<double>(Past / 2), new Virtual<double>(Past / 2 + 1))));
        }

        public void FirFilter_FrameworkTaps()
        {
            if (!OnFramework) return;
            Check.Equal("taps", Param(() => new FirFilter(new Virtual<double>(Past))));
        }

        public void FirFilter_FrameworkFilter()
        {
            if (!OnFramework) return;
            Check.Equal("samples", Param(() => new FirFilter(new double[] { 1 }).Filter(new Virtual<double>(Past))));
        }

        public void FirFilter_FrameworkFilterAligned()
        {
            if (!OnFramework) return;
            Check.Equal("samples", Param(() => new FirFilter(new double[] { 1 }).FilterAligned(new Virtual<double>(Past))));
        }

        public void IirFilter_FrameworkFilter()
        {
            if (!OnFramework) return;
            Check.Equal("samples", Param(() => IirFilter.ButterworthLowPass(2, 1, 10).Filter(new Virtual<double>(Past))));
        }

        public void IirFilter_FrameworkFiltFiltPad()
        {
            if (!OnFramework) return;
            Check.Equal("padLength", Param(() => IirFilter.ButterworthLowPass(2, 1, 10).FiltFilt(new Virtual<double>(0x2AF00000), 0x2A800000)));
        }

        public void MedianFilter_FrameworkSignal()
        {
            if (!OnFramework) return;
            Check.Equal("signal", Param(() => MedianFilter.Apply(new Virtual<double>(Past), 1)));
        }

        public void GroupDelay_FrameworkPhase()
        {
            if (!OnFramework) return;
            Check.Equal("unwrappedPhase", Param(() => PhaseUnwrap.GroupDelay(new Virtual<double>(Past), new Virtual<double>(Past))));
        }

        public void SavitzkyGolay_FrameworkData()
        {
            if (!OnFramework) return;
            Check.Equal("data", Param(() => SavitzkyGolay.Smooth(new Virtual<double>(Past), 3, 1)));
        }

        public void SavitzkyGolay_FrameworkWindowSize()
        {
            if (!OnFramework) return;
            Check.Equal("windowSize", Param(() => SavitzkyGolay.Smooth(new Virtual<double>(Past + 1), Past + 1, 1)));
        }

        public void FirFilter_TapsPastArrayMaxLength()
        {
            Check.Equal("taps", Param(() => new FirFilter(new Virtual<double>(int.MaxValue))));
        }

        public void FirFilter_FilterPastArrayMaxLength()
        {
            Check.Equal("samples", Param(() => new FirFilter(new double[] { 1 }).Filter(new Virtual<double>(int.MaxValue))));
        }

        public void FirFilter_FilterAlignedPastArrayMaxLength()
        {
            Check.Equal("samples", Param(() => new FirFilter(new double[] { 1 }).FilterAligned(new Virtual<double>(int.MaxValue))));
        }

        public void IirFilter_FilterPastArrayMaxLength()
        {
            Check.Equal("samples", Param(() => IirFilter.ButterworthLowPass(2, 1, 10).Filter(new Virtual<double>(int.MaxValue))));
        }
    }
}
