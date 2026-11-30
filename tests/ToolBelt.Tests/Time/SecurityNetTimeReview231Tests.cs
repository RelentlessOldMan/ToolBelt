using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ToolBelt.Security;
using ToolBelt.Tests.Framework;
using ToolBelt.Time;

namespace ToolBelt.Tests.Time
{
    /// <summary>Round 231 review regressions (security, net, time, fourteenth pass): each failed on the code before its fix.</summary>
    public sealed class SecurityNetTimeReview231Tests
    {
        private static readonly DateTimeOffset T0 = new DateTimeOffset(2026, 1, 5, 9, 0, 0, TimeSpan.Zero);

        // ---- CronScheduler ----

        // The loop cleared its thread mark before calling the injected delay, so a Dispose from there waited for the loop,
        // which was waiting for the Dispose: it never returned.
        public async Task CronScheduler_DisposeFromTheDelay_Returns()
        {
            CronScheduler? s = null;
            var disposed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int calls = 0;
            s = new CronScheduler(clock: () => T0, timeZone: TimeZoneInfo.Utc, delay: (t, ct) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    s!.Dispose();
                    disposed.TrySetResult(true);
                }
                return Task.Delay(t, ct);
            });
            s.Add("job", "0 0 1 1 *", () => { });
            _ = Task.Run(() => s.Start());
            Check.True(await Task.WhenAny(disposed.Task, Task.Delay(5000)).ConfigureAwait(false) == disposed.Task,
                "Dispose from the delay did not return");
            Check.Throws<ObjectDisposedException>(() => s.Add("late", "* * * * *", () => { }));
        }

        // A wait an Add cut short was dropped unobserved: when it later faulted, onError never heard of it (only
        // TaskScheduler.UnobservedTaskException could).
        public async Task CronScheduler_AFaultedWaitThatAnAddCutShort_IsReported()
        {
            var waits = new List<TaskCompletionSource<bool>>();
            var errors = new List<Exception>();
            var s = new CronScheduler(clock: () => T0, timeZone: TimeZoneInfo.Utc,
                onError: (job, ex) => { lock (errors) errors.Add(ex); },
                delay: (t, ct) =>
                {
                    var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    ct.Register(() => tcs.TrySetCanceled());
                    lock (waits) waits.Add(tcs);
                    return tcs.Task;
                });
            try
            {
                s.Start();
                Check.True(await Until(() => { lock (waits) return waits.Count >= 1; }), "the loop never waited");
                s.Add("job", "0 0 1 1 *", () => { });   // wakes the loop, which waits again
                Check.True(await Until(() => { lock (waits) return waits.Count >= 2; }), "the Add did not wake the loop");
                var boom = new InvalidOperationException("the first wait failed");
                TaskCompletionSource<bool> first;
                lock (waits) first = waits[0];
                first.SetException(boom);
                Check.True(await Until(() => { lock (errors) return errors.Contains(boom); }), "the fault was not reported");
            }
            finally { await s.DisposeAsync().ConfigureAwait(false); }
        }

        private static async Task<bool> Until(Func<bool> condition)
        {
            for (int i = 0; i < 500; i++)
            {
                if (condition()) return true;
                await Task.Delay(10).ConfigureAwait(false);
            }
            return condition();
        }

#if !NETFRAMEWORK   // SecretsFile is net8.0-only (AES-GCM)
        // ---- SecretsFile ----

        // LoadOrCreate refused a folder (round 192), but Save ran the key derivation and then failed with
        // UnauthorizedAccessException, and Load failed with it too.
        public void SecretsFile_SaveAndLoadOnAFolder_ThrowArgumentException()
        {
            string dir = Path.Combine(Path.GetTempPath(), "toolbelt-sf231-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var file = new SecretsFile();
                file.Set("k", "v");
                Check.Equal("path", Check.Throws<ArgumentException>(() => file.Save(dir, "passphrase")).ParamName);
                Check.Equal("path", Check.Throws<ArgumentException>(() => SecretsFile.Load(dir, "passphrase")).ParamName);
                Check.Equal(0, Directory.GetFiles(Path.GetDirectoryName(dir)!, Path.GetFileName(dir) + ".*.tmp").Length);
                // Guard: a file path inside it still saves and loads.
                string path = Path.Combine(dir, "s.bin");
                file.Save(path, "passphrase", 1000);
                Check.Equal("v", SecretsFile.Load(path, "passphrase")["k"]);
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }
#endif
    }
}
