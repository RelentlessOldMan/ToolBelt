using System;
using System.Linq;
using System.Numerics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using Microsoft.Win32;
using ToolBelt.Tests.Framework;
using ToolBelt.Windows;

namespace ToolBelt.Windows.Tests
{
    // Review round 258 (Windows satellite, pass 17) regressions.
    public sealed class WindowsReview258Tests
    {
        private const RegistryHive Hive = RegistryHive.CurrentUser;

        private static string NewKey() => @"Software\ToolBelt.Windows.Tests\R258." + Guid.NewGuid().ToString("N");

        private static void Cleanup(string sub)
        {
            try { RegistryUtils.DeleteKey(Hive, sub); } catch (Exception) { }
        }

        // ---------- RegistryUtils.GetValue<T>: a word into a type that is not IConvertible ----------

        // SetValue stores Int128, UInt128, BigInteger, nint, nuint and Half by their bits, but ChangeType cannot make one,
        // so each read back as the default. Graded against the unsigned number with the word's bits.
        public void Registry_WordIntoAWideType_ReadsItsNumber()
        {
            string sub = NewKey();
            try
            {
                var rng = new Random(258);
                for (int trial = 0; trial < 300; trial++)
                {
                    bool qword = trial % 2 == 1;
                    long bits = trial < 4 ? new[] { 5L, -7L, 0L, -1L }[trial] : (long)(rng.NextDouble() * 2e18) * (rng.Next(2) * 2 - 1);
                    object value = qword ? bits : (object)unchecked((int)bits);
                    RegistryUtils.SetValue(Hive, sub, "w", value, qword ? RegistryValueKind.QWord : RegistryValueKind.DWord);
                    BigInteger unsigned = qword ? (BigInteger)unchecked((ulong)bits) : (BigInteger)unchecked((uint)(int)bits);
                    string at = (qword ? "QWORD " : "DWORD ") + bits;
                    Check.Equal(unsigned, RegistryUtils.GetValue<BigInteger>(Hive, sub, "w", -99), at);
                    Check.Equal((Int128)unsigned, RegistryUtils.GetValue<Int128>(Hive, sub, "w", -99), at);
                    Check.Equal((UInt128)unsigned, RegistryUtils.GetValue<UInt128>(Hive, sub, "w", 99), at);
                    Check.Equal((nuint)(ulong)unsigned, RegistryUtils.GetValue<nuint>(Hive, sub, "w", 99), at);
                    // A negative QWORD reads unchanged into a 64-bit signed type, as into long.
                    long asLong = RegistryUtils.GetValue<long>(Hive, sub, "w", 0);
                    Check.Equal((nint)asLong, RegistryUtils.GetValue<nint>(Hive, sub, "w", -99), at);
                    // Past Half's range the stored signed number is read, as for the integers (round 264: this was +∞).
                    Check.Equal(WindowsReview264Tests.HalfOf((ulong)unsigned, qword ? bits : unchecked((int)bits), (Half)(-9)),
                        RegistryUtils.GetValue<Half>(Hive, sub, "w", (Half)(-9)), at);
                }
            }
            finally { Cleanup(sub); }
        }

        // ---------- RegistryUtils: a deep path under a key that denies reading ----------

        // A path past 16 levels was opened 16 levels at a time, each for reading, so a key on the way that denied reading
        // hid every key below it (one Win32 open checks only the last key): values read as absent, a missing key as
        // existing, and DeleteValue threw, though SetValue went through.
        public void Registry_DeepKeyUnderAKeyThatDeniesReading_ReadsLikeOneOpen()
        {
            string sub = NewKey();
            // 3 + 13 = 16 segments, so the key that denies is the last one of the first open.
            string denying = sub + @"\" + string.Join(@"\", Enumerable.Range(0, 13).Select(i => "L" + i));
            string child = denying + @"\Child";
            SecurityIdentifier sid;
            using (var identity = WindowsIdentity.GetCurrent()) sid = identity.User!;
            var rule = new RegistryAccessRule(sid, RegistryRights.QueryValues, AccessControlType.Deny);
            try
            {
                RegistryUtils.SetValue(Hive, child, "v", "hello");
                using (var key = Registry.CurrentUser.OpenSubKey(denying, RegistryKeyPermissionCheck.ReadWriteSubTree,
                           RegistryRights.ChangePermissions | RegistryRights.ReadPermissions)!)
                {
                    var acl = key.GetAccessControl();
                    acl.AddAccessRule(rule);
                    key.SetAccessControl(acl);
                }
                using (var direct = Registry.CurrentUser.OpenSubKey(child)!) Check.Equal("hello", (string?)direct.GetValue("v"));
                Check.Equal("hello", (string?)RegistryUtils.GetValue(Hive, child, "v"));
                Check.Equal("hello", RegistryUtils.GetValue<string>(Hive, child, "v", "absent"));
                Check.True(RegistryUtils.GetValueNames(Hive, child).Contains("v"));
                Check.True(RegistryUtils.KeyExists(Hive, child));
                Check.False(RegistryUtils.KeyExists(Hive, denying + @"\Missing"));
                Check.False(RegistryUtils.KeyExists(Hive, child + @"\Missing"));
                Check.True(RegistryUtils.DeleteValue(Hive, child, "v"));
                Check.True(RegistryUtils.GetValue(Hive, child, "v") is null);
            }
            finally
            {
                try
                {
                    using var key = Registry.CurrentUser.OpenSubKey(denying, RegistryKeyPermissionCheck.ReadWriteSubTree,
                        RegistryRights.ChangePermissions | RegistryRights.ReadPermissions);
                    if (key is not null)
                    {
                        var acl = key.GetAccessControl();
                        acl.RemoveAccessRuleSpecific(rule);
                        key.SetAccessControl(acl);
                    }
                }
                catch (Exception) { }
                Cleanup(sub);
            }
        }

        // ---------- SingleInstanceApp: one fold in every globalization mode ----------

        private static string User()
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User!.Value;
        }

        // The id was folded by ToUpperInvariant, which maps U+017F, U+01C5 and Georgian under ICU (the default) and not under
        // NLS, so one app run in the two modes had two gates and both became primary. The fold is now Windows' invariant
        // table, which leaves them alone in every mode: a gate held under that name is this app's.
        public void SingleInstanceApp_Gate_IsNamedByWindowsInvariantFold()
        {
            string hex = Guid.NewGuid().ToString("N").Substring(0, 12);
            string id = "TbR258." + hex + ".ſაǅ";
            using var gate = SingleInstance.TryAcquire(@"Local\ToolBelt.SingleInstance.TBR258." + hex.ToUpperInvariant()
                + ".ſაǅ." + User());
            Check.True(gate.IsOwned);
            using var app = SingleInstanceApp.Start(id, new[] { "x" }, TimeSpan.FromSeconds(1));
            Check.False(app.IsPrimary, "the gate under the invariant fold was not this app's");
        }

        // Ids that differ only in a letter the invariant table leaves alone are two apps: the second is primary of its own
        // (no launch lost to a pipe it does not share).
        public void SingleInstanceApp_IdsTheInvariantTableKeepsApart_AreTwoApps()
        {
            foreach (var (first, second) in new[] { ("s", "ſ"), ("ა", "Ა") })
            {
                string id = "TbR258." + Guid.NewGuid().ToString("N").Substring(0, 12) + ".";
                using var primary = SingleInstanceApp.Start(id + first, Array.Empty<string>());
                Check.True(primary.IsPrimary);
                using var other = SingleInstanceApp.Start(id + second, new[] { "x" }, TimeSpan.FromSeconds(1));
                Check.True(other.IsPrimary, "second forwarded: " + second);
                Check.False(other.ForwardedToPrimary, "second forwarded: " + second);
            }
        }

        // ---------- ResourceSampler: concurrent samples ----------

        // The samplers on their own threads, and the caller refreshing the same process object as the docs say (under a
        // lock on it) all the while: Refresh clears the cached reading, so the race is hit every run, not 1 in 20,000.
        private static int Hammer(System.Diagnostics.Process process, Func<int, ResourceSampler> samplerFor, int threads, int calls)
        {
            int failures = 0, done = 0;
            var refresher = new Thread(() =>
            {
                while (Volatile.Read(ref done) == 0)
                    lock (process) process.Refresh();
            });
            var workers = Enumerable.Range(0, threads).Select(t => new Thread(() =>
            {
                var sampler = samplerFor(t);
                for (int i = 0; i < calls; i++)
                {
                    try { sampler.Sample(); }
                    catch (Exception) { Interlocked.Increment(ref failures); }
                }
            })).ToArray();
            refresher.Start();
            foreach (var w in workers) w.Start();
            foreach (var w in workers) w.Join();
            Volatile.Write(ref done, 1);
            refresher.Join();
            return failures;
        }

        // Sample refreshed the process object, which is not thread-safe, with no lock, so samples at once on a live process
        // threw "the process has exited" or NullReferenceException (49 of 24,000 from one sampler on 8 threads).
        public void ResourceSampler_OneSamplerOnManyThreads_NeverFails()
        {
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            using var sampler = new ResourceSampler(process);
            Check.Equal(0, Hammer(process, _ => sampler, 4, 200));
        }

        // Each sampler on its own thread, all over one caller's process object: no documented rule was broken, yet 111 of
        // 24,000 samples failed.
        public void ResourceSampler_SamplersOverOneProcess_NeverFail()
        {
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            var samplers = Enumerable.Range(0, 4).Select(_ => new ResourceSampler(process)).ToArray();
            try { Check.Equal(0, Hammer(process, t => samplers[t], 4, 200)); }
            finally { foreach (var s in samplers) s.Dispose(); }
        }
    }
}
