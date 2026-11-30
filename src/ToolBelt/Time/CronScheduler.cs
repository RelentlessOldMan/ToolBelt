// ToolBelt drop-in — also copy Time/CronSchedule.cs.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ToolBelt.Time
{
    /// <summary>A job registered with a <see cref="CronScheduler"/>.</summary>
    public sealed class ScheduledJob
    {
        internal ScheduledJob(string name, CronSchedule schedule, Func<CancellationToken, Task> action)
        {
            Name = name;
            Schedule = schedule;
            Action = action;
        }

        // The scheduler writes these from its own threads; a DateTimeOffset? is too wide to read or write atomically, so
        // an unlocked read could pair one value's time with another's offset.
        private readonly object _sync = new object();
        private DateTimeOffset? _nextRun, _lastRun;
        private int _runCount;
        private bool _isRunning;

        public string Name { get; }
        public CronSchedule Schedule { get; }
        internal Func<CancellationToken, Task> Action { get; }

        /// <summary>When the job is next due (null until the scheduler starts, or if the schedule has no later occurrence).</summary>
        public DateTimeOffset? NextRun { get { lock (_sync) return _nextRun; } internal set { lock (_sync) _nextRun = value; } }

        /// <summary>When the last run started.</summary>
        public DateTimeOffset? LastRun { get { lock (_sync) return _lastRun; } internal set { lock (_sync) _lastRun = value; } }

        // Added after Start while the clock threw: its next time is worked out on the next pass. Under the scheduler's gate.
        internal bool Pending { get; set; }

        // The occurrence this job last ran for (read and written under the scheduler's lock), so a clock step back never
        // runs it again.
        internal DateTimeOffset? LastOccurrence { get; set; }

        /// <summary>Number of completed runs (successful or not).</summary>
        public int RunCount { get { lock (_sync) return _runCount; } internal set { lock (_sync) _runCount = value; } }

        /// <summary>True while a run is in progress.</summary>
        public bool IsRunning { get { lock (_sync) return _isRunning; } internal set { lock (_sync) _isRunning = value; } }
    }

    /// <summary>
    /// Runs jobs on cron schedules: "at 02:30 every weekday", "every 15 minutes". Each job's next time comes from its
    /// <see cref="CronSchedule"/>; jobs run concurrently with each other but never overlap themselves — if a run is still
    /// going when the next is due, that occurrence is skipped (and counted in <see cref="Skipped"/>) rather than queued.
    /// Exceptions are reported to <c>onError</c> and never stop the scheduler; waking is recomputed from the clock each
    /// time, so a long sleep or clock change doesn't fire a burst of missed runs. Schedules are read in a time zone
    /// (default <see cref="TimeZoneInfo.Local"/>), so "at 02:30" stays 02:30 across daylight-saving changes; see
    /// <see cref="CronSchedule"/> for what happens to times a transition skips or repeats. Clock, delay and time zone are
    /// injectable so tests are deterministic. Stop with <see cref="DisposeAsync"/>/<see cref="Dispose"/>, which waits for
    /// running jobs.
    /// </summary>
    public sealed class CronScheduler : IDisposable
    {
        private readonly List<ScheduledJob> _jobs = new List<ScheduledJob>();
        // Completed by Add after Start, so the loop's wait (up to a minute, worked out before the job existed) ends early.
        private TaskCompletionSource<bool> _wake = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<(ScheduledJob Job, Task Task)> _running = new List<(ScheduledJob, Task)>();
        private readonly HashSet<ScheduledJob> _disposingJobs = new HashSet<ScheduledJob>();   // jobs whose run called Dispose
        private static readonly AsyncLocal<ScheduledJob?> CurrentJob = new AsyncLocal<ScheduledJob?>();   // the job this flow is running, if any
        private readonly object _gate = new object();
        private readonly Func<DateTimeOffset> _now;
        private DateTimeOffset? _lastNow;   // the clock at the last RunDue, to see it go back; under _gate
        private readonly Func<TimeSpan, CancellationToken, Task> _delay;
        private readonly Action<ScheduledJob?, Exception>? _onError;
        private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromSeconds(1);
        private readonly TimeZoneInfo _zone;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private Task? _loop;
        private int _skipped;
        private int _loopThread;   // the managed thread id while the loop is inside RunDue or the delay's call, else 0
        private int _cancelThread;   // the managed thread id while Dispose's cancel runs the token's callbacks, else 0

        /// <param name="onError">Receives exceptions from jobs, and the failure when a job's schedule has no later occurrence.
        /// The job is null for a failure of the scheduler's own: the clock or delay throwing (the loop tries again a second
        /// later), or a callback a job registered on its token throwing when <see cref="Dispose"/> cancels it.</param>
        /// <param name="clock">The current time; default <see cref="DateTimeOffset.Now"/>.</param>
        /// <param name="delay">How the loop waits; default <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</param>
        /// <param name="timeZone">The zone whose wall clock the cron fields describe; default <see cref="TimeZoneInfo.Local"/>.</param>
        public CronScheduler(Action<ScheduledJob?, Exception>? onError = null, Func<DateTimeOffset>? clock = null,
            Func<TimeSpan, CancellationToken, Task>? delay = null, TimeZoneInfo? timeZone = null)
        {
            _onError = onError;
            _zone = timeZone ?? TimeZoneInfo.Local;
            _now = clock ?? (() => DateTimeOffset.Now);
            _delay = delay ?? ((t, ct) => Task.Delay(t, ct));
        }

        /// <summary>Occurrences skipped because the job's previous run was still in progress.</summary>
        public int Skipped => Volatile.Read(ref _skipped);

        public IReadOnlyList<ScheduledJob> Jobs { get { lock (_gate) return _jobs.ToArray(); } }

        /// <summary>
        /// Registers a job (before or after <see cref="Start"/>). After <see cref="Start"/>, a schedule with no occurrence
        /// is handled as <see cref="Start"/> handles it: a null <see cref="ScheduledJob.NextRun"/> and the failure to
        /// <c>onError</c>.
        /// </summary>
        public ScheduledJob Add(string name, string cronExpression, Func<CancellationToken, Task> action)
        {
            if (name is null) throw new ArgumentNullException(nameof(name));
            if (action is null) throw new ArgumentNullException(nameof(action));
            var job = new ScheduledJob(name, new CronSchedule(cronExpression), action);
            Exception? failure = null, clockFailure = null;
            TaskCompletionSource<bool>? wake = null;
            lock (_gate)
            {
                ThrowIfDisposed();
                if (_loop != null)
                {
                    wake = _wake;
                    // A clock that throws is the scheduler's failure, retried on the next pass; it was the job's, whose
                    // next time then stayed null for good.
                    DateTimeOffset now = default;
                    try { now = _now(); }
                    catch (Exception ex) { clockFailure = ex; job.Pending = true; }
                    if (clockFailure is null)
                    {
                        if (_lastNow is not DateTimeOffset seen || now > seen) _lastNow = now;
                        try { job.NextRun = job.Schedule.GetNextOccurrence(now, _zone); }
                        catch (Exception ex) { failure = ex; }
                    }
                }
                _jobs.Add(job);
            }
            // A job added after Start waited out the loop's current wait: "* * * * *" added just before a minute-long wait
            // first ran a minute late, missing an occurrence.
            wake?.TrySetResult(true);
            if (clockFailure != null) Report(null, clockFailure);   // outside the lock
            if (failure != null) Report(job, failure);
            return job;
        }

        private void ThrowIfDisposed()
        {
            if (_cts.IsCancellationRequested) throw new ObjectDisposedException(nameof(CronScheduler));
        }

        /// <summary>Synchronous convenience overload.</summary>
        public ScheduledJob Add(string name, string cronExpression, Action action)
        {
            if (action is null) throw new ArgumentNullException(nameof(action));
            return Add(name, cronExpression, _ => { action(); return Task.CompletedTask; });
        }

        public bool Remove(ScheduledJob job)
        {
            if (job is null) throw new ArgumentNullException(nameof(job));   // was false, unlike Add
            lock (_gate) return _jobs.Remove(job);
        }

        /// <summary>
        /// Starts the background loop. A job whose schedule has no occurrence gets a null <see cref="ScheduledJob.NextRun"/>
        /// and the failure goes to <c>onError</c>; the other jobs still run.
        /// </summary>
        public void Start()
        {
            List<(ScheduledJob, Exception)>? failures = null;
            lock (_gate)
            {
                ThrowIfDisposed();
                if (_loop != null) throw new InvalidOperationException("The scheduler has already been started.");
                DateTimeOffset now = _now();
                _lastNow = now;   // the times below come from this reading: RunDue sees a later correction against it
                foreach (var job in _jobs)
                {
                    // One schedule with no occurrence (Feb 30) must not keep the others from running.
                    try { job.NextRun = job.Schedule.GetNextOccurrence(now, _zone); }
                    catch (Exception ex)
                    {
                        job.NextRun = null;
                        (failures ??= new List<(ScheduledJob, Exception)>()).Add((job, ex));
                    }
                }
                _loop = Task.Run(() => LoopAsync(_cts.Token));
            }
            if (failures != null)
                foreach (var (job, ex) in failures) Report(job, ex);   // outside the lock
        }

        /// <summary>
        /// Starts every job whose time has come (at or before the clock's now) and advances its next time. Called by the
        /// background loop; public so tests can drive the scheduler with a fake clock. Returns the number started. A job
        /// whose schedule has no later occurrence gets a null <see cref="ScheduledJob.NextRun"/> (it never runs again) and
        /// the failure goes to <c>onError</c>.
        /// </summary>
        public int RunDue()
        {
            int started = 0;
            List<(ScheduledJob, Exception)>? failures = null;
            lock (_gate)
            {
                if (_cts.IsCancellationRequested) return 0;          // disposing: start nothing new
                DateTimeOffset now = _now();
                // The clock went back (a correction after it ran fast): the stored times came from the later clock, so
                // every job waited out the jump (a year, for a clock a year fast). Each is worked out again from now, and a
                // job lost to a reading past its last occurrence (a glitch near 9999) gets another try. As cron does, a
                // step back of under three hours doesn't repeat a fixed-time job's run already made: it counts from that run
                // instead. A wildcard job (minute or hour '*') counts from now, as in cron: "* * * * *" stopped for the
                // whole of a two-hour step back. Neither runs the occurrence it last ran again.
                bool back = _lastNow is DateTimeOffset last && now < last;
                _lastNow = now;
                foreach (var job in _jobs)
                {
                    // A job already due keeps its run: worked out again from now, a few milliseconds of jitter back around
                    // an Add moved it past the run it was due for.
                    bool dueNow = job.NextRun is DateTimeOffset at && at <= now;
                    if (job.Pending || (back && !dueNow))
                    {
                        job.Pending = false;
                        DateTimeOffset from = !job.Schedule.IsFrequent && job.LastRun is DateTimeOffset ran && ran > now
                                              && ran - now < TimeSpan.FromHours(3) ? ran : now;
                        try
                        {
                            DateTimeOffset next = job.Schedule.GetNextOccurrence(from, _zone);
                            // Counted from now, a wildcard job ran the occurrence it had just run again after a step back
                            // of a few milliseconds over a minute's start ("* * * * *" ran 10:00 twice).
                            if (job.LastOccurrence is DateTimeOffset done && next == done) next = job.Schedule.GetNextOccurrence(next, _zone);
                            job.NextRun = next;
                        }
                        catch (Exception ex)
                        {
                            job.NextRun = null;
                            (failures ??= new List<(ScheduledJob, Exception)>()).Add((job, ex));
                        }
                        continue;   // the next time is after now
                    }
                    if (job.NextRun is not DateTimeOffset due || due > now) continue;
                    try { job.NextRun = job.Schedule.GetNextOccurrence(now, _zone); }
                    catch (Exception ex)
                    {
                        job.NextRun = null;
                        (failures ??= new List<(ScheduledJob, Exception)>()).Add((job, ex));
                    }
                    if (job.IsRunning) { Interlocked.Increment(ref _skipped); continue; }
                    job.IsRunning = true;
                    job.LastRun = now;
                    job.LastOccurrence = due;
                    started++;
                    // On the thread pool: a job continued on the caller's synchronization context (a UI thread calling
                    // RunDue) could never run while that thread blocked in Dispose waiting for it.
                    Task t = Task.Run(() => RunJobAsync(job));
                    _running.Add((job, t));
                    _running.RemoveAll(r => r.Task.IsCompleted);
                }
            }
            if (failures != null)
                foreach (var (job, ex) in failures) Report(job, ex);   // outside the lock
            return started;
        }

        private async Task RunJobAsync(ScheduledJob job)
        {
            CurrentJob.Value = job;
            try { await job.Action(_cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested) { }
            catch (Exception ex) { Report(job, ex); }
            finally
            {
                lock (_gate)
                {
                    job.IsRunning = false;
                    job.RunCount++;
                }
            }
        }

        // An onError that throws must not stop the scheduler (or fault a job's task); its exception is dropped.
        private void Report(ScheduledJob? job, Exception ex)
        {
            try { _onError?.Invoke(job, ex); }
            catch { }
        }

        private async Task LoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TimeSpan wait;
                Task woken;
                // Marks the loop's own synchronous call, so a Dispose from onError inside it doesn't wait for the loop.
                Volatile.Write(ref _loopThread, Environment.CurrentManagedThreadId);
                try
                {
                    lock (_gate) woken = (_wake = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
                    RunDue();
                    lock (_gate)
                    {
                        DateTimeOffset now = _now(), next = DateTimeOffset.MaxValue;
                        foreach (var job in _jobs) if (job.NextRun is DateTimeOffset n && n < next) next = n;
                        // Re-check at least once a minute so clock changes are noticed (an Add after Start wakes the loop itself).
                        wait = next == DateTimeOffset.MaxValue ? TimeSpan.FromMinutes(1) : next - now;
                        if (wait < TimeSpan.Zero) wait = TimeSpan.Zero;
                        if (wait > TimeSpan.FromMinutes(1)) wait = TimeSpan.FromMinutes(1);
                    }
                }
                catch (Exception ex)
                {
                    // A clock that threw once stopped the loop for good, unreported.
                    Report(null, ex);
                    wait = RetryAfterFailure;
                    woken = new TaskCompletionSource<bool>().Task;
                }
                finally { Volatile.Write(ref _loopThread, 0); }
                try
                {
                    Task delay;
                    // Marked too: a Dispose from the injected delay waited for the loop, which was waiting for it.
                    Volatile.Write(ref _loopThread, Environment.CurrentManagedThreadId);
                    try { delay = _delay(wait, ct); }
                    finally { Volatile.Write(ref _loopThread, 0); }
                    if (delay != null && await Task.WhenAny(delay, woken).ConfigureAwait(false) != delay)
                    {
                        // A wait an Add cut short was dropped unobserved: its later fault reached neither onError nor
                        // anything else but TaskScheduler.UnobservedTaskException.
                        _ = delay.ContinueWith(t =>
                        {
                            Exception e = t.Exception!.GetBaseException();
                            if (!ct.IsCancellationRequested) Report(null, e);
                        }, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                            TaskScheduler.Default);
                        continue;
                    }
                    await delay!.ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    // So did a delay that threw (or returned null, or was cancelled by something else).
                    Volatile.Write(ref _loopThread, Environment.CurrentManagedThreadId);
                    try { Report(null, ex); }
                    finally { Volatile.Write(ref _loopThread, 0); }
                    try { await Task.Delay(RetryAfterFailure, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                }
            }
        }

        /// <summary>Stops scheduling, cancels the token passed to running jobs and waits for them to finish. Afterwards
        /// <see cref="Add(string, string, Func{CancellationToken, Task})"/> and <see cref="Start"/> throw
        /// <see cref="ObjectDisposedException"/>.</summary>
        /// <remarks>
        /// Safe to call from inside a job (a "run once, then shut down" job): that job's own run is not waited for. Also
        /// safe from <c>onError</c>, where the loop itself may be the caller.
        /// </remarks>
        public async Task DisposeAsync()
        {
            // A callback a running job registered on its token may throw here; it threw out of Dispose, skipping the wait.
            // A Dispose from a callback that cancel is running (a job's ct.Register(() => scheduler.Dispose())) waited for
            // the loop, whose own callback cancel had yet to run behind it: neither returned. The outer call does the waiting.
            if (Volatile.Read(ref _cancelThread) == Environment.CurrentManagedThreadId) return;
            AggregateException? cancelError = null;
            Volatile.Write(ref _cancelThread, Environment.CurrentManagedThreadId);
            try { _cts.Cancel(); }
            catch (AggregateException ex) { cancelError = ex; }
            finally { Volatile.Write(ref _cancelThread, 0); }
            bool fromLoop = Volatile.Read(ref _loopThread) == Environment.CurrentManagedThreadId;
            if (_loop != null && !fromLoop) { try { await _loop.ConfigureAwait(false); } catch (OperationCanceledException) { } }
            Task[] pending;
            ScheduledJob? self = CurrentJob.Value;
            lock (_gate)
            {
                // Snapshot after the loop has stopped (RunDue starts nothing once cancelled), minus the caller's own run —
                // waiting for it would wait forever — and minus every other job already inside Dispose: two jobs that
                // shut down in the same minute would each wait for the other. Whichever comes second skips the first.
                if (self != null) _disposingJobs.Add(self);
                var list = new List<Task>();
                foreach (var r in _running) if (!_disposingJobs.Contains(r.Job)) list.Add(r.Task);
                pending = list.ToArray();
            }
            try { await Task.WhenAll(pending).ConfigureAwait(false); } catch { /* reported via onError */ }
            if (cancelError != null) Report(null, cancelError);
        }

        public void Dispose() => DisposeAsync().GetAwaiter().GetResult();
    }
}
