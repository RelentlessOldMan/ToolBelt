// ToolBelt.Windows drop-in — Windows-only (net8.0-windows), self-contained (Win32 job objects).
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using SystemProcess = System.Diagnostics.Process;

namespace ToolBelt.Windows
{
    /// <summary>
    /// A Win32 job object that groups child processes so they can be managed and terminated together. With
    /// <c>killOnClose</c> (the default), every assigned process is terminated when this object is disposed
    /// or the owning process exits — a reliable way to prevent orphaned children even on a hard crash. A job that
    /// is never disposed stays open until the process exits: no finalizer closes it, because a garbage collection
    /// can run while its children are still wanted (after the last use of the object, not the end of its scope).
    /// Start a process with <see cref="Start"/> to have it inside the job before it runs. <see cref="AssignProcess(System.Diagnostics.Process)"/>
    /// after <c>Process.Start</c> (needed for redirected streams) leaves a window: a child the process starts before it is
    /// assigned (if the caller is preempted or paused for a collection in between) is outside the job and survives it. Limits —
    /// per-process or whole-job memory caps, a process-count cap and a hard CPU-rate cap — apply to everything in the job,
    /// and <see cref="QueryAccounting"/> reports CPU time and peak memory. Setting limits from several threads is safe; do not
    /// race <see cref="Dispose"/> with other calls.
    /// </summary>
    public sealed class JobObject : IDisposable
    {
        private IntPtr _handle;
        private bool _disposed;

        /// <summary>Creates a job object. When <paramref name="killOnClose"/> is true, assigned processes die with the job.</summary>
        public JobObject(bool killOnClose = true)
        {
            _handle = CreateJobObject(IntPtr.Zero, null);
            if (_handle == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateJobObject failed.");

            if (killOnClose)
            {
                var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
                int length = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
                if (!SetInformationJobObject(_handle, JobObjectExtendedLimitInformation, ref info, (uint)length))
                {
                    int err = Marshal.GetLastWin32Error();
                    CloseHandle(_handle);
                    _handle = IntPtr.Zero;
                    throw new Win32Exception(err, "SetInformationJobObject failed.");
                }
            }
        }

        // CreateProcess's limit on the command line, less its terminating NUL.
        private const int MaxCommandLine = 32766;

        /// <summary>
        /// Starts <paramref name="fileName"/> already inside the job: created suspended, assigned, then resumed, so nothing it
        /// starts can escape the job. The file is found as <c>CreateProcess</c> finds it (the application directory, the
        /// current directory, the system directories, then PATH); <paramref name="arguments"/> are passed as written. The
        /// standard streams are not redirected; for that, use <c>Process.Start</c> and <see cref="AssignProcess(System.Diagnostics.Process)"/>.
        /// If the job refuses the process (an active-process limit, say) it is terminated before it runs and this throws.
        /// A blank file name or working directory, or a command line over 32,766 characters (the quoted file name, a space
        /// and the arguments), or a working directory CreateProcess refuses (one over 258 characters, a trailing backslash included),
        /// throws <see cref="ArgumentException"/>; a working directory that does not exist,
        /// <see cref="System.IO.DirectoryNotFoundException"/>.
        /// </summary>
        public SystemProcess Start(string fileName, string? arguments = null, string? workingDirectory = null, bool createNoWindow = true)
        {
            if (fileName is null) throw new ArgumentNullException(nameof(fileName));
            // Blank, as well as empty: "   " reached CreateProcess and came back as a Win32Exception.
            if (string.IsNullOrWhiteSpace(fileName) || fileName.IndexOf('"') >= 0 || fileName.IndexOf('\0') >= 0)
                throw new ArgumentException("The file name must be non-blank and contain no quotes or NUL characters.", nameof(fileName));
            if (arguments != null && arguments.IndexOf('\0') >= 0)
                throw new ArgumentException("The arguments must not contain NUL characters.", nameof(arguments));
            if (workingDirectory != null && workingDirectory.IndexOf('\0') >= 0)
                throw new ArgumentException("The working directory must not contain NUL characters.", nameof(workingDirectory));
            if (workingDirectory?.Length == 0) workingDirectory = null;   // as Process.Start: the current directory
            // A blank or missing directory, and a command line past CreateProcess's 32,767 characters (with its NUL), came
            // back as a Win32Exception that named only the file.
            if (workingDirectory != null && workingDirectory.Trim().Length == 0)
                throw new ArgumentException("The working directory must not be blank.", nameof(workingDirectory));
            if (workingDirectory != null && !System.IO.Directory.Exists(workingDirectory))
                throw new System.IO.DirectoryNotFoundException($"The working directory '{workingDirectory}' does not exist.");
            ThrowIfDisposed();
            string commandLine = "\"" + fileName + "\"" + (string.IsNullOrEmpty(arguments) ? "" : " " + arguments);
            // The file name is named when it is too long by itself: a 32,770-character one with no arguments blamed them.
            if (commandLine.Length > MaxCommandLine)
                throw new ArgumentException($"The command line may be at most {MaxCommandLine} characters, the quoted file name included.",
                    fileName.Length + 2 > MaxCommandLine ? nameof(fileName) : nameof(arguments));
            var startup = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>() };
            uint flags = CREATE_SUSPENDED | (createNoWindow ? CREATE_NO_WINDOW : 0);
            if (!CreateProcess(null, new System.Text.StringBuilder(commandLine), IntPtr.Zero, IntPtr.Zero, false, flags, IntPtr.Zero,
                    workingDirectory, ref startup, out PROCESS_INFORMATION info))
            {
                int err = Marshal.GetLastWin32Error();
                // An existing directory past MAX_PATH came back as a Win32Exception naming only the file.
                if (err == ERROR_DIRECTORY && workingDirectory != null)
                    throw new ArgumentException($"CreateProcess cannot start a process in '{workingDirectory}' (a working directory is at most {MaxWorkingDirectory} characters, a trailing backslash included).",
                        nameof(workingDirectory), new Win32Exception(err));
                throw new Win32Exception(err, "CreateProcess failed for '" + fileName + "': " + new Win32Exception(err).Message);
            }
            try
            {
                if (!AssignProcessToJobObject(_handle, info.hProcess))
                {
                    int err = Marshal.GetLastWin32Error();
                    TerminateProcess(info.hProcess, 1);         // still suspended: it never ran
                    throw new Win32Exception(err, "AssignProcessToJobObject failed; the process was terminated before it ran.");
                }
                SystemProcess? process = null;
                try
                {
                    // Inside the try: if this throws, the suspended child must still be terminated, not left in the job.
                    process = SystemProcess.GetProcessById(info.dwProcessId);
                    // Opened now, while our handle keeps the id from being reused: ExitCode and WaitForExit then work even
                    // for a process that has exited by the time the caller asks.
                    _ = process.Handle;
                    if (ResumeThread(info.hThread) == uint.MaxValue)
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "ResumeThread failed.");
                }
                catch
                {
                    TerminateProcess(info.hProcess, 1);
                    process?.Dispose();
                    throw;
                }
                return process;
            }
            finally
            {
                CloseHandle(info.hThread);
                CloseHandle(info.hProcess);
            }
        }

        /// <summary>Assigns a running process to the job. Throws if the process has exited or cannot be assigned.</summary>
        public void AssignProcess(SystemProcess process)
        {
            if (process is null) throw new ArgumentNullException(nameof(process));
            AssignProcess(process.Handle);
            // Past Handle the process was otherwise unreachable: for AssignProcess(Process.Start(...)) a collection during the
            // call could close the handle being assigned.
            GC.KeepAlive(process);
        }

        /// <summary>
        /// Assigns a process by native handle (must have the required access rights). A zero or invalid handle throws
        /// <see cref="ArgumentException"/>, as does -1 (INVALID_HANDLE_VALUE, which is also the current-process
        /// pseudo-handle); to assign the calling process, pass <c>Process.GetCurrentProcess()</c>.
        /// </summary>
        public void AssignProcess(IntPtr processHandle)
        {
            ThrowIfDisposed();
            // A zero handle failed as a Win32Exception (invalid handle), as if the job had refused a process.
            if (processHandle == IntPtr.Zero) throw new ArgumentException("A process handle is required.", nameof(processHandle));
            // -1 is what a failed handle-returning call gives back, and as the current-process pseudo-handle it succeeded:
            // the caller joined its own kill-on-close job and was terminated when the job was disposed.
            if (processHandle == new IntPtr(-1))
                throw new ArgumentException("-1 is INVALID_HANDLE_VALUE (the current-process pseudo-handle), not a process handle.", nameof(processHandle));
            if (!AssignProcessToJobObject(_handle, processHandle))
            {
                int err = Marshal.GetLastWin32Error();
                // A handle that is not one came back as a Win32Exception too, unlike a zero one.
                if (err == ERROR_INVALID_HANDLE)
                    throw new ArgumentException("The process handle is not a valid handle.", nameof(processHandle), new Win32Exception(err));
                throw new Win32Exception(err, "AssignProcessToJobObject failed.");
            }
        }

        /// <summary>
        /// Caps the committed memory of <em>each</em> process in the job; an allocation beyond it fails in that process
        /// (an OutOfMemoryException in .NET) instead of paging the machine to death.
        /// </summary>
        public void SetProcessMemoryLimit(long bytes) => SetMemoryLimit(bytes, JOB_OBJECT_LIMIT_PROCESS_MEMORY);

        /// <summary>Caps the committed memory of all processes in the job together.</summary>
        public void SetJobMemoryLimit(long bytes) => SetMemoryLimit(bytes, JOB_OBJECT_LIMIT_JOB_MEMORY);

        /// <summary>
        /// Limits how many processes can be in the job at once; assigning or creating one more fails. A console program's
        /// console host (conhost.exe), started by Windows once the program runs, is created inside the job and counts in
        /// <see cref="JobAccounting.ActiveProcesses"/>, but the limit does not refuse it: a limit of 1 can show 2.
        /// </summary>
        public void SetActiveProcessLimit(int count)
        {
            if (count < 1) throw new ArgumentOutOfRangeException(nameof(count), count, "Must allow at least one process.");
            UpdateExtended(b =>
            {
                b.Info.BasicLimitInformation.LimitFlags |= JOB_OBJECT_LIMIT_ACTIVE_PROCESS;
                b.Info.BasicLimitInformation.ActiveProcessLimit = (uint)count;
            });
        }

        /// <summary>
        /// Hard-caps the job's CPU use at <paramref name="percent"/> of the <em>whole machine</em> (all cores together; 100
        /// = every core busy) — a background analysis that can't starve the acquisition loop. Pass null to remove the cap.
        /// </summary>
        public void SetCpuRateLimit(double? percent)
        {
            ThrowIfDisposed();
            var info = new JOBOBJECT_CPU_RATE_CONTROL_INFORMATION();
            if (percent is double p)
            {
                if (!(p > 0 && p <= 100)) throw new ArgumentOutOfRangeException(nameof(percent), percent, "Percent must be in (0, 100].");
                info.ControlFlags = JOB_OBJECT_CPU_RATE_CONTROL_ENABLE | JOB_OBJECT_CPU_RATE_CONTROL_HARD_CAP;
                info.CpuRate = (uint)Math.Max(1, Math.Round(p * 100));
            }
            if (!SetInformationJobObjectCpu(_handle, JobObjectCpuRateControlInformation, ref info, (uint)Marshal.SizeOf<JOBOBJECT_CPU_RATE_CONTROL_INFORMATION>()))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Setting the job CPU rate failed.");
        }

        /// <summary>CPU time, process counts and peak memory for everything that has run in the job.</summary>
        public JobAccounting QueryAccounting()
        {
            ThrowIfDisposed();
            if (!QueryInformationJobObjectBasic(_handle, JobObjectBasicAccountingInformation, out JOBOBJECT_BASIC_ACCOUNTING_INFORMATION basic,
                    (uint)Marshal.SizeOf<JOBOBJECT_BASIC_ACCOUNTING_INFORMATION>(), IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "QueryInformationJobObject failed.");
            var ext = QueryExtended();
            return new JobAccounting(TimeSpan.FromTicks(basic.TotalUserTime), TimeSpan.FromTicks(basic.TotalKernelTime), (int)basic.ActiveProcesses,
                (int)basic.TotalProcesses, (int)basic.TotalTerminatedProcesses, (long)ext.PeakProcessMemoryUsed, (long)ext.PeakJobMemoryUsed);
        }

        private void SetMemoryLimit(long bytes, uint flag)
        {
            if (bytes < 1 << 20) throw new ArgumentOutOfRangeException(nameof(bytes), bytes, "Limit must be at least 1 MiB.");
            if (IntPtr.Size == 4 && bytes > uint.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(bytes), bytes, "A 32-bit process can set a limit of at most 4 GiB.");
            UpdateExtended(b =>
            {
                b.Info.BasicLimitInformation.LimitFlags |= flag;
                if (flag == JOB_OBJECT_LIMIT_PROCESS_MEMORY) b.Info.ProcessMemoryLimit = (UIntPtr)(ulong)bytes;
                else b.Info.JobMemoryLimit = (UIntPtr)(ulong)bytes;
            });
        }

        private readonly object _limitsGate = new object();

        // Read-modify-write so setting one limit keeps the others (and kill-on-close); under a lock, so two threads setting
        // different limits at once don't each write back the other's old value.
        private void UpdateExtended(Action<JobLimitsBox> change)
        {
            lock (_limitsGate) UpdateExtendedLocked(change);
        }

        private void UpdateExtendedLocked(Action<JobLimitsBox> change)
        {
            ThrowIfDisposed();
            var box = new JobLimitsBox { Info = QueryExtended() };
            change(box);
            var info = box.Info;
            if (!SetInformationJobObject(_handle, JobObjectExtendedLimitInformation, ref info, (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "SetInformationJobObject failed.");
        }

        private sealed class JobLimitsBox
        {
            public JOBOBJECT_EXTENDED_LIMIT_INFORMATION Info;
        }

        private JOBOBJECT_EXTENDED_LIMIT_INFORMATION QueryExtended()
        {
            if (!QueryInformationJobObject(_handle, JobObjectExtendedLimitInformation, out JOBOBJECT_EXTENDED_LIMIT_INFORMATION info,
                    (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>(), IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "QueryInformationJobObject failed.");
            return info;
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(JobObject));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_handle != IntPtr.Zero)
            {
                CloseHandle(_handle); // closing the last handle enforces kill-on-close
                _handle = IntPtr.Zero;
            }
        }

        private const int JobObjectExtendedLimitInformation = 9, JobObjectBasicAccountingInformation = 1, JobObjectCpuRateControlInformation = 15;
        private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000, JOB_OBJECT_LIMIT_PROCESS_MEMORY = 0x100, JOB_OBJECT_LIMIT_JOB_MEMORY = 0x200,
                           JOB_OBJECT_LIMIT_ACTIVE_PROCESS = 0x8, JOB_OBJECT_CPU_RATE_CONTROL_ENABLE = 0x1, JOB_OBJECT_CPU_RATE_CONTROL_HARD_CAP = 0x4;

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_CPU_RATE_CONTROL_INFORMATION
        {
            public uint ControlFlags;
            public uint CpuRate;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_ACCOUNTING_INFORMATION
        {
            public long TotalUserTime;
            public long TotalKernelTime;
            public long ThisPeriodTotalUserTime;
            public long ThisPeriodTotalKernelTime;
            public uint TotalPageFaultCount;
            public uint TotalProcesses;
            public uint ActiveProcesses;
            public uint TotalTerminatedProcesses;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string? lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetInformationJobObject(
            IntPtr hJob, int jobObjectInformationClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpJobObjectInformation, uint cbJobObjectInformationLength);

        [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "SetInformationJobObject")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetInformationJobObjectCpu(
            IntPtr hJob, int jobObjectInformationClass, ref JOBOBJECT_CPU_RATE_CONTROL_INFORMATION info, uint length);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryInformationJobObject(
            IntPtr hJob, int jobObjectInformationClass, out JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, uint length, IntPtr returnLength);

        [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "QueryInformationJobObject")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryInformationJobObjectBasic(
            IntPtr hJob, int jobObjectInformationClass, out JOBOBJECT_BASIC_ACCOUNTING_INFORMATION info, uint length, IntPtr returnLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        private const uint CREATE_SUSPENDED = 0x4, CREATE_NO_WINDOW = 0x08000000;
        private const int ERROR_INVALID_HANDLE = 6, ERROR_DIRECTORY = 267, MaxWorkingDirectory = 258;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb;
            public string? lpReserved, lpDesktop, lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess, hThread;
            public int dwProcessId, dwThreadId;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateProcessW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateProcess(string? applicationName, System.Text.StringBuilder commandLine, IntPtr processAttributes,
            IntPtr threadAttributes, [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint creationFlags, IntPtr environment,
            string? currentDirectory, ref STARTUPINFO startupInfo, out PROCESS_INFORMATION processInformation);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint ResumeThread(IntPtr thread);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool TerminateProcess(IntPtr process, uint exitCode);
    }
}

namespace ToolBelt.Windows
{
    /// <summary>Resource use of everything that has run in a <see cref="JobObject"/>.</summary>
    public sealed class JobAccounting
    {
        internal JobAccounting(TimeSpan user, TimeSpan kernel, int active, int total, int terminated, long peakProcess, long peakJob)
        {
            TotalUserTime = user;
            TotalKernelTime = kernel;
            ActiveProcesses = active;
            TotalProcesses = total;
            TerminatedProcesses = terminated;
            PeakProcessMemoryBytes = peakProcess;
            PeakJobMemoryBytes = peakJob;
        }

        public TimeSpan TotalUserTime { get; }
        public TimeSpan TotalKernelTime { get; }
        public TimeSpan TotalCpuTime => TotalUserTime + TotalKernelTime;
        public int ActiveProcesses { get; }
        public int TotalProcesses { get; }

        /// <summary>Processes ended because a job limit was exceeded.</summary>
        public int TerminatedProcesses { get; }

        /// <summary>Largest committed memory of any single process.</summary>
        public long PeakProcessMemoryBytes { get; }

        /// <summary>Largest committed memory of the whole job at once.</summary>
        public long PeakJobMemoryBytes { get; }
    }
}
