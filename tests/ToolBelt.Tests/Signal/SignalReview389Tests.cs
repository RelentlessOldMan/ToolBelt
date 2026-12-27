using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using ToolBelt.Tests.Framework;

namespace ToolBelt.Tests.Signal
{
    // Regressions from review round 389 (Signal analysis, fifty-first pass). Each test failed before its fix.
    public sealed class SignalReview389Tests
    {
        // Busy for ms, so the time is spent here whatever the load (load only adds to it).
        private static void Spin(double ms)
        {
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed.TotalMilliseconds < ms) { }
        }

        // The plain runs of the first attempt in the files whose warm-up is counted, not timed: the warm-up and the timed runs.
        private static readonly Dictionary<int, int> FirstAttempt = new Dictionary<int, int>
        {
            [359] = 4, [360] = 6, [361] = 5, [362] = 5, [363] = 8, [364] = 5, [365] = 8, [366] = 8, [367] = 8,
        };

        // The slow side's spin. It was 2 ms, so a plain spin stretched past 1.33 ms in every run (preemption on one busy
        // core) lifted the plain side's best over 2/1.5 and the burst passed round 385's helper (R390-1, round 391).
        internal const double SlowMs = 4;

        // Every timing test's CheckFast against a burst of load that slows only the plain runs after the first attempt: the
        // slow side takes 4 ms, the plain side 1 ms, then 6. Each side's best is 4 against 1, past a bound of 1.5, so the check
        // must fail; passing on any one attempt, it passed (R387-1). Files that time their warm-up start the burst at 700 ms,
        // after the first attempt (300 or 500 ms of warm-up) and before the last.
        public void CheckFast_BurstSlowingOnlyThePlainRuns_Fails()
        {
            var (checkedTypes, passed, failedEqual) = Burst(1, null);
            if (passed.Length != 0) throw new CheckFailedException("CheckFast passed a slow path behind a burst on the plain runs:" + passed);
            if (failedEqual.Length != 0) throw new CheckFailedException("CheckFast failed two equal sides:" + failedEqual);
            if (checkedTypes < 26) throw new CheckFailedException("only " + checkedTypes + " CheckFast helpers found");
        }

        // The burst on every helper (or the named ones), each plain spin taking stretch times as long: (helpers checked,
        // those that passed the burst, those that failed two equal sides).
        internal static (int, string, string) Burst(double stretch, string[]? only)
        {
            int checkedTypes = 0;
            string passed = "";
            string failedEqual = "";
            foreach (Type type in typeof(SignalReview389Tests).Assembly.GetTypes())
            {
                if (type.Namespace != "ToolBelt.Tests.Signal" || !type.Name.StartsWith("SignalReview", StringComparison.Ordinal)) continue;
                if (only != null && Array.IndexOf(only, type.Name) < 0) continue;
                MethodInfo? check = type.GetMethod("CheckFast", BindingFlags.NonPublic | BindingFlags.Static, null,
                    new[] { typeof(Action), typeof(Action), typeof(double), typeof(double), typeof(string) }, null);
                if (check is null) continue;
                int round = int.Parse(type.Name.Substring("SignalReview".Length, 3), System.Globalization.CultureInfo.InvariantCulture);
                int calls = 0;
                Stopwatch? clock = null;
                Action slow = () => { clock ??= Stopwatch.StartNew(); Spin(SlowMs); };
                Action plain = () =>
                {
                    calls++;
                    bool burst = FirstAttempt.TryGetValue(round, out int first) ? calls > first : clock!.ElapsedMilliseconds >= 700;
                    Spin(burst ? 6 : stretch);
                };
                bool failed = false;
                try { check.Invoke(null, new object[] { slow, plain, 1.5, 0.0, "burst" }); }
                catch (TargetInvocationException e) when (e.InnerException is CheckFailedException) { failed = true; }
                if (!failed) passed += " " + type.Name;
                // and passes two equal sides, so a helper that always throws cannot pass the burst
                Action same = () => Spin(0.5);
                try { check.Invoke(null, new object[] { same, same, 1.5, 0.5, "equal sides" }); }
                catch (TargetInvocationException e) when (e.InnerException is CheckFailedException) { failedEqual += " " + type.Name; }
                if (clock!.ElapsedMilliseconds < 700 && !FirstAttempt.ContainsKey(round))
                    throw new CheckFailedException(type.Name + ": the burst never started (" + clock.ElapsedMilliseconds + " ms)");
                checkedTypes++;
            }
            return (checkedTypes, passed, failedEqual);
        }
    }
}
