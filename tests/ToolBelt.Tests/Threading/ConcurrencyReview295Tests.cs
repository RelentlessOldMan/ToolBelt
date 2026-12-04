using System;
using System.Threading.Tasks;
using ToolBelt.Resilience;
using ToolBelt.Tests.Framework;
using ToolBelt.Threading;

namespace ToolBelt.Tests.Threading
{
    // Round 295 (concurrency, confirmation pass): each regression failed on the code before its fix.
    public sealed class ConcurrencyReview295Tests
    {
        // An undefined policy fell to the DropOldest branch: every TryEnqueue returned true while buffered items were
        // evicted. Each value just past the defined ones, and far from them, is now an argument error.
        public void ConcurrentPipeline_UndefinedPolicy_IsAnArgumentError()
        {
            foreach (int v in new[] { -1, 3, 42, int.MinValue, int.MaxValue })
            {
                var ex = Check.Throws<ArgumentOutOfRangeException>(() =>
                    new ConcurrentPipeline<int>((_, _) => Task.CompletedTask, 1, (PipelineOverflowPolicy)v));
                Check.Equal("policy", ex.ParamName);
            }
            foreach (var p in new[] { PipelineOverflowPolicy.Block, PipelineOverflowPolicy.DropNewest, PipelineOverflowPolicy.DropOldest })
                using (new ConcurrentPipeline<int>((_, _) => Task.CompletedTask, 1, p)) { }
        }

        // An undefined mode returned the delay unchanged, as None did.
        public void Jitter_UndefinedMode_IsAnArgumentError()
        {
            foreach (int v in new[] { -1, 3, 42, int.MinValue, int.MaxValue })
            {
                var ex = Check.Throws<ArgumentOutOfRangeException>(() =>
                    Jitter.Apply(TimeSpan.FromSeconds(1), (JitterMode)v, () => 0.5));
                Check.Equal("mode", ex.ParamName);
            }
            Check.Equal(TimeSpan.FromSeconds(1), Jitter.Apply(TimeSpan.FromSeconds(1), JitterMode.None, () => 0.5));
            Check.Equal(TimeSpan.FromSeconds(0.5), Jitter.Apply(TimeSpan.FromSeconds(1), JitterMode.Full, () => 0.5));
            Check.Equal(TimeSpan.FromSeconds(0.75), Jitter.Apply(TimeSpan.FromSeconds(1), JitterMode.Equal, () => 0.5));
        }

        // An undefined strategy backed off as Constant. Checked where the policy is used: DelayForAttempt and Retry,
        // which validates before the first attempt, so the operation never runs.
        public async Task Retry_UndefinedBackoff_IsAnArgumentError()
        {
            foreach (int v in new[] { -1, 3, 42, int.MinValue, int.MaxValue })
            {
                var policy = new RetryPolicy { Backoff = (BackoffStrategy)v, BaseDelay = TimeSpan.FromMilliseconds(10) };
                Check.Equal("Backoff", Check.Throws<ArgumentOutOfRangeException>(() => policy.DelayForAttempt(3)).ParamName);
                int calls = 0;
                var ex = await Check.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                    Retry.ExecuteAsync(_ => { calls++; return Task.FromResult(1); }, policy));
                Check.Equal("Backoff", ex.ParamName);
                Check.Equal(0, calls);
            }
            var expected = new[] { 10.0, 30.0, 40.0 };   // attempt 3 under Constant, Linear, Exponential
            for (int b = 0; b < 3; b++)
            {
                var ok = new RetryPolicy { Backoff = (BackoffStrategy)b, BaseDelay = TimeSpan.FromMilliseconds(10), MaxDelay = TimeSpan.FromSeconds(1) };
                Check.Equal(TimeSpan.FromMilliseconds(expected[b]), ok.DelayForAttempt(3));
            }
        }
    }
}
