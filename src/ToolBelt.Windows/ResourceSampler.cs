// ToolBelt.Windows drop-in — Windows-only (net8.0-windows), self-contained (System.Diagnostics, kernel32).
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using SystemProcess = System.Diagnostics.Process;

namespace ToolBelt.Windows
{
    /// <summary>A CPU + memory usage reading for a process over a measured interval.</summary>
    public readonly struct ResourceSample
    {
        internal ResourceSample(double cpuPercent, long workingSet, long privateBytes, TimeSpan interval)
        {
            CpuPercent = cpuPercent;
            WorkingSetBytes = workingSet;
            PrivateBytes = privateBytes;
            Interval = interval;
        }

        /// <summary>Average CPU utilisation over <see cref="Interval"/>, normalised across all logical cores (0–100).</summary>
        public double CpuPercent { get; }

        /// <summary>Physical memory in use (working set) at the end of the interval, in bytes.</summary>
        public long WorkingSetBytes { get; }

        /// <summary>Private (committed) memory at the end of the interval, in bytes.</summary>
        public long PrivateBytes { get; }

        /// <summary>The wall-clock span the CPU figure was averaged over.</summary>
        public TimeSpan Interval { get; }

        // Invariant: "CPU 0,0%" in German.
        public override string ToString() => string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "CPU {0:0.0}% over {1:0} ms, WS {2:N0} B", CpuPercent, Interval.TotalMilliseconds, WorkingSetBytes);
    }

    /// <summary>
    /// Samples a process's CPU and memory use. Construct one against a process to capture a baseline, then
    /// call <see cref="Sample"/> whenever you want a reading — the CPU figure covers the span since the
    /// previous call (or since construction), so the caller controls the timing and nothing blocks. The
    /// static <see cref="Measure(System.Diagnostics.Process, TimeSpan, CancellationToken)"/> helpers block for a fixed interval
    /// when a one-shot reading is more convenient. CPU is normalised across logical processors: 100% means
    /// every core was fully busy. Disposing a sampler from <see cref="ForCurrentProcess"/> releases the process object it
    /// opened; a sampler over a caller's process leaves that process to the caller.
    /// </summary>
    public sealed class ResourceSampler : IDisposable
    {
        private readonly SystemProcess _process;
        private bool _ownsProcess;
        private volatile bool _disposed;
        private readonly int _cores;
        private TimeSpan _lastCpu;
        private long _lastTicks;

        /// <summary>Creates a sampler for <paramref name="process"/> and captures the baseline immediately.</summary>
        public ResourceSampler(SystemProcess process)
        {
            _process = process ?? throw new ArgumentNullException(nameof(process));
            // The machine's logical processors: Environment.ProcessorCount is only this process's affinity / job CPU limit,
            // which overstates the target's share when the sampler itself runs pinned or in a job.
            _cores = (int)Math.Max(1, GetActiveProcessorCount(ALL_PROCESSOR_GROUPS));
            _lastCpu = _process.TotalProcessorTime;
            _lastTicks = Stopwatch.GetTimestamp();
        }

        /// <summary>Creates a sampler for the current process.</summary>
        public static ResourceSampler ForCurrentProcess()
        {
            var process = SystemProcess.GetCurrentProcess();
            try { return new ResourceSampler(process) { _ownsProcess = true }; }
            catch { process.Dispose(); throw; }
        }

        /// <summary>Releases the process object if this sampler opened it (<see cref="ForCurrentProcess"/>).</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_ownsProcess) _process.Dispose();
        }

        /// <summary>
        /// Returns a reading covering the span since the previous <see cref="Sample"/> (or construction) and
        /// resets the baseline. If no measurable time has elapsed, <see cref="ResourceSample.CpuPercent"/> is 0.
        /// Throws if the target process has exited (its processor-time/memory counters are no longer available), and
        /// <see cref="ObjectDisposedException"/> after <see cref="Dispose"/>. Safe to call from several threads, and from
        /// several samplers over one process object; it refreshes that object while holding a lock on it, so a caller that
        /// reads it at the same time should lock it too.
        /// </summary>
        public ResourceSample Sample()
        {
            // After Dispose this threw the "process has exited" InvalidOperationException, or kept sampling a caller's process.
            if (_disposed) throw new ObjectDisposedException(nameof(ResourceSampler));
            // Process is not thread-safe: two Samples (on one sampler, or on two over one process) refreshing it at once
            // read half-cleared state and threw "the process has exited" or NullReferenceException for a live process.
            lock (_process)
            {
                _process.Refresh();
                long nowTicks = Stopwatch.GetTimestamp();
                TimeSpan nowCpu = _process.TotalProcessorTime;

                double elapsedSeconds = (nowTicks - _lastTicks) / (double)Stopwatch.Frequency;
                double cpuSeconds = (nowCpu - _lastCpu).TotalSeconds;
                double percent = elapsedSeconds > 0 ? cpuSeconds / (elapsedSeconds * _cores) * 100.0 : 0.0;
                if (percent < 0) percent = 0; // guard against counter resets
                // The processor-time counters tick coarsely (about 15.6 ms), so a short sample of a busy process overshot.
                if (percent > 100) percent = 100;

                long workingSet = _process.WorkingSet64, privateBytes = _process.PrivateMemorySize64;
                // After the reads, so an exit before any of them throws: a process that had exited still read 0% and a
                // working set of tens of kilobytes.
                if (_process.HasExited) throw new InvalidOperationException("The process has exited.");

                _lastCpu = nowCpu;
                _lastTicks = nowTicks;

                return new ResourceSample(percent, workingSet, privateBytes, TimeSpan.FromSeconds(elapsedSeconds));
            }
        }

        /// <summary>
        /// Blocks for <paramref name="interval"/> and returns a single CPU/memory reading for <paramref name="process"/>.
        /// Cancelling <paramref name="cancellationToken"/> ends the wait at once with <see cref="OperationCanceledException"/>.
        /// </summary>
        public static ResourceSample Measure(SystemProcess process, TimeSpan interval, CancellationToken cancellationToken = default)
        {
            if (process is null) throw new ArgumentNullException(nameof(process));
            if (interval <= TimeSpan.Zero || interval.TotalMilliseconds > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(interval), "Interval must be positive and at most about 24.8 days.");
            cancellationToken.ThrowIfCancellationRequested();
            var sampler = new ResourceSampler(process);
            // On the token's handle, not Thread.Sleep, so a long interval can be cut short. In whole milliseconds rounded up,
            // until the interval has passed: WaitOne(TimeSpan) cut it down, so 0.6 ms did not wait at all and 1.9 ms waited 1.
            var clock = Stopwatch.StartNew();
            for (TimeSpan left = interval; left > TimeSpan.Zero; left = interval - clock.Elapsed)
                if (cancellationToken.WaitHandle.WaitOne((int)Math.Min(int.MaxValue, Math.Ceiling(left.TotalMilliseconds)))) cancellationToken.ThrowIfCancellationRequested();
            return sampler.Sample();
        }

        /// <summary>Blocks for <paramref name="interval"/> and returns a single reading for the current process.</summary>
        public static ResourceSample MeasureCurrent(TimeSpan interval, CancellationToken cancellationToken = default)
        {
            using var process = SystemProcess.GetCurrentProcess();
            return Measure(process, interval, cancellationToken);
        }

        private const ushort ALL_PROCESSOR_GROUPS = 0xFFFF;

        [DllImport("kernel32.dll")]
        private static extern uint GetActiveProcessorCount(ushort groupNumber);
    }
}
