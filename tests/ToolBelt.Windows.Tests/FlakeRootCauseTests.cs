using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using ToolBelt.Tests.Framework;
using ToolBelt.Windows;

namespace ToolBelt.Windows.Tests
{
    /// <summary>
    /// Regressions from round 46 (root causes of flaky tests): each test failed before its fix (here, by not compiling:
    /// there was no way to start a process inside a job).
    /// </summary>
    public sealed class FlakeRootCauseTests
    {
        // Only pings this test started (directly, or through a cmd it started): counting and killing every ping on the
        // machine made the tests fail when another process pinged at the same time, and killed that process's pings.
        private static int[] OwnPingIds(params int[] parents)
        {
            int self = Environment.ProcessId;
            var ids = new List<int>();
            foreach (var p in Process.GetProcessesByName("PING"))
            {
                using (p)
                {
                    int parent = ParentId(p);
                    if (parent == self || Array.IndexOf(parents, parent) >= 0) ids.Add(p.Id);
                }
            }
            return ids.ToArray();
        }

        private static int ParentId(Process p)
        {
            try
            {
                var info = new ProcessBasicInformation();
                int status = NtQueryInformationProcess(p.Handle, 0, ref info, Marshal.SizeOf<ProcessBasicInformation>(), out _);
                return status == 0 ? (int)info.InheritedFromUniqueProcessId : -1;
            }
            catch (Exception) { return -1; }   // exited, or not ours to open
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessBasicInformation
        {
            public IntPtr ExitStatus, PebBaseAddress, AffinityMask, BasePriority, UniqueProcessId, InheritedFromUniqueProcessId;
        }

        [DllImport("ntdll.dll")]
        private static extern int NtQueryInformationProcess(IntPtr process, int infoClass, ref ProcessBasicInformation info, int size, out int returned);

        // Own pings still running after up to `seconds`: a killed process can stay listed a while under load (300 ms fixed
        // was not always enough during a full verify), and one that escaped the job lives 30 s.
        private static int OwnPingsAfter(double seconds, params int[] parents)
        {
            var deadline = DateTime.UtcNow.AddSeconds(seconds);
            while (true)
            {
                int left = OwnPingIds(parents).Length;
                if (left == 0 || DateTime.UtcNow >= deadline) return left;
                Thread.Sleep(100);
            }
        }

        private static void KillOwnPings(params int[] parents)
        {
            foreach (int id in OwnPingIds(parents))
            {
                try { using var p = Process.GetProcessById(id); p.Kill(); } catch { }
            }
        }

        // Process.Start then AssignProcess let a child started in between escape the job: with a 200 ms stall before the
        // assignment (a preemption or GC pause), cmd's ping survived kill-on-close in 10 of 10 runs.
        public void Start_ChildrenStartedAtOnceStayInTheJob()
        {
            int cmdId = -1;
            try
            {
                using (var job = new JobObject(killOnClose: true))
                {
                    using var cmd = job.Start("cmd.exe", "/c ping -n 30 127.0.0.1");
                    cmdId = cmd.Id;
                    Thread.Sleep(500);                                  // cmd has started ping by now
                    Check.True(job.QueryAccounting().ActiveProcesses >= 2, "cmd and its ping are in the job");
                }
                Check.Equal(0, OwnPingsAfter(10, cmdId));
            }
            finally { KillOwnPings(cmdId); }
        }

        public void Start_ReportsExitCodeAndRefusesOverTheLimitBeforeRunning()
        {
            using var job = new JobObject();
            using (var quick = job.Start("cmd.exe", "/c exit 7"))
            {
                Check.True(quick.WaitForExit(10000));
                Check.Equal(7, quick.ExitCode);
            }
            job.SetActiveProcessLimit(1);
            try
            {
                using var first = job.Start("ping.exe", "127.0.0.1 -n 30");
                var e = Check.Throws<Win32Exception>(() => job.Start("ping.exe", "127.0.0.1 -n 30"));
                Check.True(e.Message.Contains("terminated"), e.Message);
                Thread.Sleep(300);
                Check.Equal(1, OwnPingIds().Length);                    // the refused one never ran
            }
            finally { job.Dispose(); Thread.Sleep(300); KillOwnPings(); }
        }

        public void Start_ValidatesItsArguments()
        {
            using var job = new JobObject();
            Check.Equal("fileName", Check.Throws<ArgumentNullException>(() => job.Start(null!)).ParamName);
            Check.Equal("fileName", Check.Throws<ArgumentException>(() => job.Start("")).ParamName);
            Check.Equal("fileName", Check.Throws<ArgumentException>(() => job.Start("a\"b.exe")).ParamName);
            Check.Equal("arguments", Check.Throws<ArgumentException>(() => job.Start("cmd.exe", "/c\0x")).ParamName);
            Check.Throws<Win32Exception>(() => job.Start("no-such-program-" + Guid.NewGuid().ToString("N") + ".exe"));
            job.Dispose();
            Check.Throws<ObjectDisposedException>(() => job.Start("cmd.exe"));
        }
    }
}
