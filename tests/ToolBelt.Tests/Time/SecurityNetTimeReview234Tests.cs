using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ToolBelt.Net;
using ToolBelt.Tests.Framework;
using ToolBelt.Time;

namespace ToolBelt.Tests.Time
{
    /// <summary>Round 234 review regressions (security, net, time, fifteenth pass): each failed on the code before its fix.</summary>
    public sealed class SecurityNetTimeReview234Tests
    {
        private static readonly DateTimeOffset T0 = new DateTimeOffset(2026, 1, 5, 9, 0, 30, TimeSpan.Zero);

        // ---- CronScheduler ----

        // Dispose's cancel runs the token's callbacks newest first, so a job's ct.Register(() => scheduler.Dispose()) ran
        // before the loop's own: the nested Dispose waited for the loop, which waited for cancel to reach it. Neither returned.
        public async Task CronScheduler_DisposeFromAJobsTokenCallback_Returns()
        {
            DateTimeOffset now = T0;
            int waits = 0;
            CronScheduler? s = null;
            var registered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            s = new CronScheduler(clock: () => now, timeZone: TimeZoneInfo.Utc, delay: (t, ct) =>
            {
                Interlocked.Increment(ref waits);
                return Task.Delay(Timeout.Infinite, ct);
            });
            s.Add("job", "* * * * *", async ct =>
            {
                ct.Register(() => s!.Dispose());
                registered.TrySetResult(true);
                try { await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            });
            s.Start();
            Check.True(await Until(() => Volatile.Read(ref waits) >= 1), "the loop never waited");
            now = now.AddMinutes(1);
            s.RunDue();
            Check.True(await Task.WhenAny(registered.Task, Task.Delay(5000)).ConfigureAwait(false) == registered.Task,
                "the job never ran");
            Task dispose = Task.Run(() => s.Dispose());
            Check.True(await Task.WhenAny(dispose, Task.Delay(5000)).ConfigureAwait(false) == dispose,
                "Dispose never returned");   // was a hang
            Check.Throws<ObjectDisposedException>(() => s.Add("late", "* * * * *", () => { }));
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

        // ---- HttpDownload ----

        // A body stream that answers only after the read timeout has passed (ignoring the token, as some streams do), so
        // the idle timer has fired by the time its data arrives.
        private sealed class LateStream : Stream
        {
            private int _reads;
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count).GetAwaiter().GetResult();
            public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                await Task.Delay(300).ConfigureAwait(false);
                if (Interlocked.Increment(ref _reads) > 1) return 0;
                buffer[offset] = 42;
                return 1;
            }
        }

        private sealed class LateHandler : HttpMessageHandler
        {
            public int Requests;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref Requests);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new LateStream()) });
            }
        }

        // The idle timer can fire between a read that returned data and its reset; a progress callback that threw then was
        // wrapped as a TimeoutException and retried as if the server had stalled (R231-1).
        public async Task HttpDownload_ProgressFailureAfterTheIdleTimerFired_IsNotRetried()
        {
            string dir = Path.Combine(Path.GetTempPath(), "tb-r234-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var handler = new LateHandler();
                using var client = new HttpClient(handler);
                var boom = new InvalidOperationException("stop");
                var options = new HttpDownloadOptions
                {
                    Client = client,
                    ReadTimeout = TimeSpan.FromMilliseconds(50),
                    MaxAttempts = 3,
                    RetryBaseDelay = TimeSpan.FromMilliseconds(1),
                    OnProgress = (done, total) => { if (done > 0) throw boom; },
                };
                Exception? thrown = null;
                try { await HttpDownload.ToFileAsync("http://example.invalid/f", Path.Combine(dir, "f.bin"), options).ConfigureAwait(false); }
                catch (Exception ex) { thrown = ex; }
                Check.True(ReferenceEquals(thrown, boom), $"got {thrown?.GetType().Name}: {thrown?.Message}");   // was a TimeoutException
                Check.Equal(1, handler.Requests);   // was 3
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}
