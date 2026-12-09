// ToolBelt drop-in — also copy IO/DirectoryUtils.cs (tolerant, link-safe tree walk for snapshots).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace ToolBelt.IO
{
    /// <summary>The net effect a <see cref="FileChange"/> describes.</summary>
    public enum FileChangeKind
    {
        Created,
        Changed,
        Deleted,
        Renamed,
    }

    /// <summary>One coalesced file change. <see cref="OldFullPath"/> is set for <see cref="FileChangeKind.Renamed"/>.</summary>
    public sealed class FileChange
    {
        public FileChange(FileChangeKind kind, string fullPath, string? oldFullPath = null)
        {
            Kind = kind;
            FullPath = fullPath ?? throw new ArgumentNullException(nameof(fullPath));
            if (kind == FileChangeKind.Renamed && oldFullPath is null) throw new ArgumentException("A rename needs the old path.", nameof(oldFullPath));
            OldFullPath = kind == FileChangeKind.Renamed ? oldFullPath : null;
        }

        public FileChangeKind Kind { get; }
        public string FullPath { get; }
        public string? OldFullPath { get; }

        public override string ToString() => Kind == FileChangeKind.Renamed ? $"Renamed {OldFullPath} -> {FullPath}" : $"{Kind} {FullPath}";
    }

    /// <summary>
    /// Merges a stream of raw file-system events into the net change per file — the logic a debounced watcher needs,
    /// separated so it can be tested deterministically with an explicit clock. Per path: created then changed → Created;
    /// created then deleted → nothing; deleted then created → Changed (replaced); changed then deleted → Deleted; a rename
    /// chain a→b→c → Renamed a→c (Created c if a was new; back to a → Changed a); renamed then deleted → Deleted of the
    /// original name; renamed and changed → Renamed, then Changed. <see cref="TakeQuiet"/> releases changes that have been quiet for the debounce interval. Not
    /// thread-safe: callers lock.
    /// </summary>
    public sealed class FileChangeCoalescer
    {
        private readonly Dictionary<string, Entry> _pending;
        private readonly StringComparer _comparer;
        private long _sequence;

        /// <param name="ignoreCase">Treat paths case-insensitively (default: true on Windows).</param>
        public FileChangeCoalescer(bool? ignoreCase = null)
        {
            _comparer = (ignoreCase ?? Path.DirectorySeparatorChar == '\\') ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            _pending = new Dictionary<string, Entry>(_comparer);
        }

        /// <summary>The number of files with pending changes.</summary>
        public int PendingCount => _pending.Count;

        /// <summary>Records a raw event observed at <paramref name="now"/>.</summary>
        public void Add(FileChange change, DateTime now)
        {
            if (change is null) throw new ArgumentNullException(nameof(change));
            switch (change.Kind)
            {
                case FileChangeKind.Created: OnCreated(change.FullPath, now); break;
                case FileChangeKind.Changed: OnChanged(change.FullPath, now); break;
                case FileChangeKind.Deleted: OnDeleted(change.FullPath, now); break;
                case FileChangeKind.Renamed: OnRenamed(change.OldFullPath!, change.FullPath, now); break;
            }
        }

        /// <summary>
        /// Removes and returns the changes with no activity for at least <paramref name="quiet"/>, in an order that replays
        /// them: first-seen order, except that a rename away from a path comes before any change at that path, and a ring of
        /// renames (a swap) that no order can replay has its earliest rename split into Deleted (old) and Created (new). A
        /// file renamed and also changed is its Renamed followed by Changed at the new path. A
        /// change for which <paramref name="isReady"/> returns false stays pending (its quiet period restarts) — used to
        /// hold back files that are still being written — and so does a change that must follow one staying pending. If
        /// <paramref name="isReady"/> throws, nothing is taken.
        /// </summary>
        public IReadOnlyList<FileChange> TakeQuiet(DateTime now, TimeSpan quiet, Func<FileChange, bool>? isReady = null)
        {
            var due = new List<KeyValuePair<string, Entry>>();
            foreach (var kv in _pending)
                if (now - kv.Value.LastActivity >= quiet) due.Add(kv);
            due.Sort((x, y) => x.Value.FirstSeen != y.Value.FirstSeen ? x.Value.FirstSeen.CompareTo(y.Value.FirstSeen) : x.Value.Order.CompareTo(y.Value.Order));
            // Every isReady call comes before anything changes: one that threw lost the changes already taken.
            var changes = new FileChange[due.Count];
            var ready = new bool[due.Count];
            for (int i = 0; i < due.Count; i++)
            {
                changes[i] = due[i].Value.ToChange(due[i].Key);
                ready[i] = isReady == null || isReady(changes[i]);
            }
            for (int i = 0; i < due.Count; i++)
                if (!ready[i]) due[i].Value.LastActivity = now;
            // The rename that moves a file away from each path: anything at that path must come after it. "C b; R a->c;
            // R b->a" was released as "Created a | Renamed a -> c", which replayed in order moved the new a to c.
            var vacater = new Dictionary<string, string>(_comparer);
            foreach (var kv in _pending)
                if (kv.Value.Kind == FileChangeKind.Renamed && !_comparer.Equals(kv.Value.OldPath!, kv.Key))   // not a case-only rename
                    vacater[kv.Value.OldPath!] = kv.Key;
            var index = new Dictionary<string, int>(_comparer);
            for (int i = 0; i < due.Count; i++) index[due[i].Key] = i;
            var dep = new int[due.Count];
            for (int i = 0; i < due.Count; i++)
                dep[i] = due[i].Value.Kind != FileChangeKind.Deleted && vacater.TryGetValue(due[i].Key, out string? v)
                    ? (index.TryGetValue(v, out int j) ? j : -2) : -1;   // -2: the rename stays pending
            // A change whose rename stays pending (not quiet, or not ready) stays too, and so on down the chain.
            var take = (bool[])ready.Clone();
            for (bool more = true; more;)
            {
                more = false;
                for (int i = 0; i < due.Count; i++)
                    if (take[i] && (dep[i] == -2 || (dep[i] >= 0 && !take[dep[i]]))) { take[i] = false; more = true; }
            }
            var result = new List<FileChange>(due.Count);
            foreach (int i in ReplayOrder(due, changes, take, dep, result))
                _pending.Remove(due[i].Key);
            return result;
        }

        // Kahn's order over "after the rename that vacates my path", first-seen order breaking ties. Each change has at most
        // one such rename, so a stall is a ring of renames (a swap, a rotation), which no order of renames can replay: the
        // earliest rename in the ring goes out as Deleted (old) now and Created (new) once its path is free.
        private static List<int> ReplayOrder(List<KeyValuePair<string, Entry>> due, FileChange[] changes, bool[] take, int[] dep,
            List<FileChange> result)
        {
            var taken = new List<int>();
            var dependents = new List<int>?[due.Count];
            var waiting = new SortedSet<int>();
            var free = new SortedSet<int>();
            for (int i = 0; i < due.Count; i++)
            {
                if (!take[i]) continue;
                taken.Add(i);
                waiting.Add(i);
                if (dep[i] >= 0) (dependents[dep[i]] ??= new List<int>()).Add(i);
                else free.Add(i);
            }
            var released = new bool[due.Count];
            void Release(int i)
            {
                if (released[i]) return;
                released[i] = true;
                if (dependents[i] != null) foreach (int d in dependents[i]!) free.Add(d);
            }
            while (waiting.Count > 0)
            {
                if (free.Count == 0)
                {
                    // Follow the chain from any waiting change into its ring; split the ring's earliest rename.
                    var seen = new HashSet<int>();
                    int at = waiting.Min;
                    while (seen.Add(at)) at = dep[at];
                    int split = at;
                    for (int k = dep[at]; k != at; k = dep[k]) split = Math.Min(split, k);
                    result.Add(new FileChange(FileChangeKind.Deleted, changes[split].OldFullPath!));
                    changes[split] = new FileChange(FileChangeKind.Created, changes[split].FullPath);
                    Release(split);
                    continue;
                }
                int next = free.Min;
                free.Remove(next);
                waiting.Remove(next);
                result.Add(changes[next]);
                if (changes[next].Kind == FileChangeKind.Renamed && due[next].Value.Modified)
                    result.Add(new FileChange(FileChangeKind.Changed, changes[next].FullPath));
                Release(next);
            }
            return taken;
        }

        /// <summary>Removes and returns everything pending, in replay order (see <see cref="TakeQuiet"/>).</summary>
        public IReadOnlyList<FileChange> TakeAll() => TakeQuiet(DateTime.MaxValue, TimeSpan.Zero);

        internal bool IsPending(string path) => _pending.ContainsKey(path);

        // Each pending path and whether its change says the file is there now (every kind but Deleted).
        internal List<KeyValuePair<string, bool>> PendingPresence()
        {
            var list = new List<KeyValuePair<string, bool>>(_pending.Count);
            foreach (var kv in _pending) list.Add(new KeyValuePair<string, bool>(kv.Key, kv.Value.Kind != FileChangeKind.Deleted));
            return list;
        }

        // Whether a pending rename moves a file away from the path.
        internal bool IsRenameSource(string path)
        {
            foreach (Entry e in _pending.Values)
                if (e.Kind == FileChangeKind.Renamed && _comparer.Equals(e.OldPath, path)) return true;
            return false;
        }

        // The old names of pending renames: a rescan sees each as a deletion, which the rename already reports.
        internal HashSet<string> PendingRenameSources()
        {
            var sources = new HashSet<string>(_comparer);
            foreach (Entry e in _pending.Values)
                if (e.Kind == FileChangeKind.Renamed) sources.Add(e.OldPath!);
            return sources;
        }

        // ---------- the merge rules ----------

        private void OnCreated(string path, DateTime now)
        {
            if (_pending.TryGetValue(path, out Entry? e))
            {
                if (e.Kind == FileChangeKind.Deleted) { e.Kind = FileChangeKind.Changed; e.Fresh = true; } // deleted and recreated: replaced
                e.LastActivity = now;
            }
            else Put(path, new Entry(FileChangeKind.Created, null, now, ++_sequence));
        }

        private void OnChanged(string path, DateTime now)
        {
            if (_pending.TryGetValue(path, out Entry? e))
            {
                if (e.Kind == FileChangeKind.Deleted) { e.Kind = FileChangeKind.Changed; e.Fresh = true; }
                else if (e.Kind == FileChangeKind.Renamed) e.Modified = true;   // "R a->c; M c" said only that it moved
                e.LastActivity = now;
            }
            else Put(path, new Entry(FileChangeKind.Changed, null, now, ++_sequence));
        }

        private void OnDeleted(string path, DateTime now)
        {
            if (!_pending.TryGetValue(path, out Entry? e))
            {
                Put(path, new Entry(FileChangeKind.Deleted, null, now, ++_sequence));
                return;
            }
            switch (e.Kind)
            {
                case FileChangeKind.Created:
                    _pending.Remove(path); // came and went: nothing to report
                    break;
                case FileChangeKind.Renamed:
                    // The original file (known by its old name) is gone; report that name as deleted.
                    _pending.Remove(path);
                    // The file the rename replaced here is gone too: "D a; R c->a; D a" reported only c.
                    if (e.Replaced) Put(path, new Entry(FileChangeKind.Deleted, null, now, e.Order) { FirstSeen = e.FirstSeen });
                    string old = e.OldPath!;
                    if (_pending.TryGetValue(old, out Entry? atOld))
                    {
                        // Another file holds the old name now (created there, or renamed onto it), and stays reported as such.
                        if (atOld.Kind == FileChangeKind.Created) { atOld.Kind = FileChangeKind.Changed; atOld.Fresh = true; atOld.LastActivity = now; }
                        else if (atOld.Kind == FileChangeKind.Renamed) atOld.Replaced = true; // the original there is gone
                    }
                    else Put(old, new Entry(FileChangeKind.Deleted, null, now, e.Order) { FirstSeen = e.FirstSeen });
                    break;
                default:
                    e.Kind = FileChangeKind.Deleted;
                    e.LastActivity = now;
                    break;
            }
        }

        private void OnRenamed(string oldPath, string newPath, DateTime now)
        {
            Entry result;
            if (_pending.TryGetValue(oldPath, out Entry? prior))
            {
                _pending.Remove(oldPath);
                switch (prior.Kind)
                {
                    case FileChangeKind.Created:
                    case FileChangeKind.Changed when prior.Fresh:
                        // A file new in this batch moves as a creation; one that replaced the original leaves that gone.
                        result = new Entry(FileChangeKind.Created, null, now, prior.Order) { FirstSeen = prior.FirstSeen };
                        break;
                    case FileChangeKind.Renamed when _comparer.Equals(prior.OldPath, newPath):
                        result = new Entry(FileChangeKind.Changed, null, now, prior.Order) { FirstSeen = prior.FirstSeen }; // renamed back
                        break;
                    case FileChangeKind.Renamed:
                        result = new Entry(FileChangeKind.Renamed, prior.OldPath, now, prior.Order) { FirstSeen = prior.FirstSeen, Modified = prior.Modified };
                        break;
                    default:
                        // Changed (the original, edited) and then renamed: "M a; R a->c" lost the edit.
                        result = new Entry(FileChangeKind.Renamed, oldPath, now, prior.Order) { FirstSeen = prior.FirstSeen, Modified = prior.Kind == FileChangeKind.Changed };
                        break;
                }
            }
            else result = new Entry(FileChangeKind.Renamed, oldPath, now, ++_sequence);
            // A file renamed away from where it replaced one leaves that one reported gone ("D a; R c->a; R a->b").
            // So does a file new in this batch renamed away from the name it replaced ("D b; C b; R b->a" reported "Renamed b -> a").
            bool vacated = prior != null && ((prior.Kind == FileChangeKind.Renamed && prior.Replaced) || (prior.Kind == FileChangeKind.Changed && prior.Fresh));

            if (_pending.TryGetValue(newPath, out Entry? atNew))
            {
                // A rename onto a file there before the batch (pending as deleted or changed, or replaced by an earlier
                // rename) replaces it: that is left to the rename to say while the file stays, and reported when it goes.
                if (atNew.Kind == FileChangeKind.Deleted || atNew.Kind == FileChangeKind.Changed
                    || (atNew.Kind == FileChangeKind.Renamed && atNew.Replaced))
                    result.Replaced = true;
                // Something already pending at the destination is superseded by the file renamed onto it.
                // A new file onto one there before the batch replaces it: changed, though not the original file.
                if (result.Replaced && result.Kind == FileChangeKind.Created) { result.Kind = FileChangeKind.Changed; result.Fresh = true; }
                if (atNew.FirstSeen < result.FirstSeen) result.FirstSeen = atNew.FirstSeen;
                _pending.Remove(newPath);
                if (atNew.Kind == FileChangeKind.Renamed)
                {
                    // The file renamed there earlier is overwritten: report it gone under its original name, as OnDeleted does.
                    string old = atNew.OldPath!;
                    if (_pending.TryGetValue(old, out Entry? atOld))
                    {
                        // Another file holds the old name now (created there, or renamed onto it), and stays reported as such.
                        if (atOld.Kind == FileChangeKind.Created) { atOld.Kind = FileChangeKind.Changed; atOld.Fresh = true; atOld.LastActivity = now; }
                        else if (atOld.Kind == FileChangeKind.Renamed) atOld.Replaced = true; // the original there is gone
                    }
                    else Put(old, new Entry(FileChangeKind.Deleted, null, now, atNew.Order) { FirstSeen = atNew.FirstSeen });
                }
            }
            Put(newPath, result);
            if (vacated && !_pending.ContainsKey(oldPath))
                Put(oldPath, new Entry(FileChangeKind.Deleted, null, now, prior!.Order) { FirstSeen = prior.FirstSeen });
        }

        private void Put(string path, Entry e) => _pending[path] = e;

        private sealed class Entry
        {
            public Entry(FileChangeKind kind, string? oldPath, DateTime now, long order)
            {
                Kind = kind;
                OldPath = oldPath;
                FirstSeen = now;
                LastActivity = now;
                Order = order;
            }

            public FileChangeKind Kind;
            public string? OldPath;
            public DateTime FirstSeen;
            public DateTime LastActivity;
            public readonly long Order;
            // A rename whose destination held a file before the batch: that file is gone, though only implied while this
            // one stays at the path.
            public bool Replaced;
            // Changed, but the file at the path is not the one there before the batch (deleted and recreated, or replaced
            // by a new file): renamed away, it is a creation there and a deletion here, not a rename of the original.
            public bool Fresh;
            // Renamed, and its content changed too: released as the rename followed by Changed at the new path.
            public bool Modified;

            public FileChange ToChange(string path) => new FileChange(Kind, path, OldPath);
        }
    }

    /// <summary>A point-in-time listing of files (size and last-write time) under a directory, and the diff between two.</summary>
    public sealed class DirectorySnapshot
    {
        private readonly Dictionary<string, (long Length, DateTime LastWriteUtc)> _files;
        private readonly Dictionary<string, int> _directories;   // directory -> number of files at any depth below it

        private DirectorySnapshot(Dictionary<string, (long, DateTime)> files)
        {
            _files = files;
            _directories = new Dictionary<string, int>(Comparer);
            foreach (string path in files.Keys) CountAncestors(path, +1);
        }

        private static StringComparer Comparer => Path.DirectorySeparatorChar == '\\' ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        public int Count => _files.Count;

        /// <summary>
        /// Lists the files under <paramref name="directory"/> matching <paramref name="pattern"/>, optionally recursively.
        /// Unreadable parts are skipped; links are not followed.
        /// </summary>
        public static DirectorySnapshot Take(string directory, string pattern = "*", bool recursive = true)
            => Take(directory, pattern, recursive, null);

        // keep: a further test of each file's full path (the watcher's own wildcard rules).
        internal static DirectorySnapshot Take(string directory, string pattern, bool recursive, Func<string, bool>? keep)
        {
            if (directory is null) throw new ArgumentNullException(nameof(directory));
            DirectoryUtils.CheckSearchPattern(pattern, nameof(pattern));
            directory = Path.GetFullPath(directory);   // so every listed path is full, as keep and the keys expect
            var comparer = Path.DirectorySeparatorChar == '\\' ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var files = new Dictionary<string, (long, DateTime)>(comparer);
            IEnumerable<string> paths;
            if (recursive) paths = DirectoryUtils.EnumerateFiles(directory, pattern);
            else
            {
                // Through the same walk, with no subfolder entered: .NET Framework's own listing also matched 8.3 short names,
                // so "*.txt" took in a.txtx (A~1.TXT) here but not in the recursive snapshot.
                try { paths = DirectoryUtils.EnumerateFiles(directory, pattern, directoryFilter: _ => false); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { paths = Array.Empty<string>(); }
            }
            foreach (string p in paths)
            {
                if (keep != null && !keep(p)) continue;
                try
                {
                    // By the exact name, keyed by the listed one: FileInfo("a.") is "a", another file.
                    var fi = new FileInfo(DirectoryUtils.Exact(p));
                    files[p] = (fi.Length, fi.LastWriteTimeUtc);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            }
            return new DirectorySnapshot(files);
        }

        /// <summary>
        /// Created, Changed (size or last-write time differ) and Deleted files going from <paramref name="before"/> to
        /// <paramref name="after"/>. Where paths are compared ignoring case (Windows), a file whose path changed only in case
        /// is Renamed, followed by Changed if its size or time differ too.
        /// </summary>
        public static IReadOnlyList<FileChange> Diff(DirectorySnapshot before, DirectorySnapshot after)
        {
            if (before is null) throw new ArgumentNullException(nameof(before));
            if (after is null) throw new ArgumentNullException(nameof(after));
            var changes = new List<FileChange>();
            // Each of before's paths as it is spelt, found through the case-insensitive comparer: a.txt renamed to A.txt (while
            // stopped, or in an overflow) matched itself and was never reported, where the live watcher reports Renamed.
            Dictionary<string, string>? spelling = null;
            foreach (var kv in after._files)
            {
                if (!before._files.TryGetValue(kv.Key, out var old)) { changes.Add(new FileChange(FileChangeKind.Created, kv.Key)); continue; }
                if (!ReferenceEquals(before._files.Comparer, StringComparer.Ordinal))
                {
                    if (spelling is null)
                    {
                        spelling = new Dictionary<string, string>(before._files.Comparer);
                        foreach (string path in before._files.Keys) spelling[path] = path;
                    }
                    string was = spelling[kv.Key];
                    if (!string.Equals(was, kv.Key, StringComparison.Ordinal)) changes.Add(new FileChange(FileChangeKind.Renamed, kv.Key, was));
                }
                if (old != kv.Value) changes.Add(new FileChange(FileChangeKind.Changed, kv.Key));
            }
            foreach (string path in before._files.Keys)
                if (!after._files.ContainsKey(path)) changes.Add(new FileChange(FileChangeKind.Deleted, path));
            return changes;
        }

        // O(1) per event: the watcher asks this for every deletion and rename.
        internal bool ContainsUnder(string directory)
            => _directories.TryGetValue(directory.TrimEnd(Path.DirectorySeparatorChar), out int n) && n > 0;

        // The key Take uses, the listed path: GetFullPath and FileInfo.FullName drop a trailing dot or space, so "pre."
        // was looked up as "pre" and its deletion was dropped as unknown. A path that needs the exact form is already full.
        private static string Key(string path) => !ReferenceEquals(DirectoryUtils.Exact(path), path) ? path : Path.GetFullPath(path);

        internal bool Contains(string path) => _files.ContainsKey(Key(path));

        internal void Record(string path)
        {
            try
            {
                string key = Key(path);
                var fi = new FileInfo(DirectoryUtils.Exact(key));
                if (fi.Exists)
                {
                    if (!_files.ContainsKey(key)) CountAncestors(key, +1);
                    _files[key] = (fi.Length, fi.LastWriteTimeUtc);
                }
                else Remove(key);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }

        internal void Forget(string path) => Remove(Key(path));

        private void Remove(string full)
        {
            if (_files.Remove(full)) CountAncestors(full, -1);
        }

        private void CountAncestors(string file, int delta)
        {
            for (string? dir = Path.GetDirectoryName(file); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
            {
                string key = dir!.TrimEnd(Path.DirectorySeparatorChar);
                int n = (_directories.TryGetValue(key, out int c) ? c : 0) + delta;
                if (n > 0) _directories[key] = n;
                else _directories.Remove(key);
            }
        }
    }

    /// <summary>Options for <see cref="FileWatcher"/>.</summary>
    public sealed class FileWatcherOptions
    {
        /// <summary>File-name pattern, e.g. "*.csv".</summary>
        public string Filter { get; set; } = "*";
        public bool IncludeSubdirectories { get; set; } = true;

        /// <summary>A file's changes are reported once it has been quiet this long (default 250 ms).</summary>
        public TimeSpan Debounce { get; set; } = TimeSpan.FromMilliseconds(250);

        /// <summary>
        /// When set, a created or changed file is held back until its size and last-write time have stayed the same for
        /// this long — so a large file still being copied in is reported once, when complete.
        /// </summary>
        public TimeSpan? StableFor { get; set; }

        /// <summary>The OS watcher's buffer (bytes, 4–64 KB). On overflow the watcher rescans instead of losing events.</summary>
        public int InternalBufferSize { get; set; } = 64 * 1024;
    }

    /// <summary>A batch of coalesced changes.</summary>
    public sealed class FileChangesEventArgs : EventArgs
    {
        public FileChangesEventArgs(IReadOnlyList<FileChange> changes) => Changes = changes;
        public IReadOnlyList<FileChange> Changes { get; }
    }

    /// <summary>
    /// A debounced, self-healing wrapper over <see cref="FileSystemWatcher"/>. The raw watcher raises several events per
    /// save, reports files mid-write, and silently drops events when its buffer overflows; this one raises
    /// <see cref="Changed"/> with one coalesced <see cref="FileChange"/> per file once that file has been quiet for
    /// <see cref="FileWatcherOptions.Debounce"/> (and, optionally, stable for <see cref="FileWatcherOptions.StableFor"/>).
    /// <para>
    /// It keeps a snapshot of the watched files and rescans against it when the buffer overflows, when it is restarted
    /// after <see cref="Stop"/> (so changes made while stopped are still reported), and when a whole directory is created,
    /// deleted or moved (the OS reports only the directory, not the files inside). Files only — directories themselves
    /// are not reported. <see cref="Changed"/> and <see cref="Error"/> are raised on a thread-pool thread, never
    /// concurrently with themselves; marshal to a UI thread yourself. An exception thrown by a handler is passed to
    /// <see cref="Error"/> and watching continues.
    /// </para>
    /// </summary>
    public sealed class FileWatcher : IDisposable
    {
        private readonly FileWatcherOptions _options;
        private readonly FileSystemWatcher _watcher;
        private readonly FileChangeCoalescer _coalescer = new FileChangeCoalescer();
        private readonly Dictionary<string, (long Length, DateTime LastWrite, DateTime Since)> _probes =
            new Dictionary<string, (long, DateTime, DateTime)>(Path.DirectorySeparatorChar == '\\' ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        private readonly object _gate = new object();
        private readonly object _rescanGate = new object();   // one rescan at a time: each diffs against the snapshot the last left
        private readonly object _raiseGate = new object(); // serialises Changed/Error between the timer, Flush() and the raw watcher
        [ThreadStatic] private static FileWatcher? _raisingOn;   // set while this thread runs one of our handlers
        private readonly Timer _timer;
        private readonly TimeSpan _tick;
        private DirectorySnapshot? _snapshot;
        private int _flushing;
        private volatile bool _rescanRequested;
        private volatile bool _disposed;
        private readonly bool _matchAll;

        public FileWatcher(string directory, FileWatcherOptions? options = null)
        {
            if (directory is null) throw new ArgumentNullException(nameof(directory));
            string full = Path.GetFullPath(directory);
            if (!System.IO.Directory.Exists(full)) throw new DirectoryNotFoundException($"Directory '{directory}' does not exist.");
            // A copy: the caller's object stays mutable, and a Filter set to null after construction threw on the OS watcher's
            // thread, which ended the process.
            FileWatcherOptions given = options ?? new FileWatcherOptions();
            _options = new FileWatcherOptions
            {
                Filter = given.Filter,
                IncludeSubdirectories = given.IncludeSubdirectories,
                Debounce = given.Debounce,
                StableFor = given.StableFor,
                InternalBufferSize = given.InternalBufferSize,
            };
            if (_options.Debounce < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(options), "Debounce must be non-negative.");
            if (_options.StableFor is TimeSpan s && s <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(options), "StableFor must be positive.");
            Directory = full;

            if (_options.Filter is null) throw new ArgumentException("Filter must not be null.", nameof(options));
            DirectoryUtils.CheckSearchPattern(_options.Filter, nameof(options));
            _matchAll = _options.Filter.Length == 0 || _options.Filter == "*" || _options.Filter == "*.*";
            // The OS watcher sees every name and the filter is applied here: its own filter also hid directory names, so a
            // directory moved in or out of a filtered watch never triggered the rescan that finds the files inside.
            _watcher = new FileSystemWatcher(full, "*")
            {
                IncludeSubdirectories = _options.IncludeSubdirectories,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = Math.Max(4096, Math.Min(64 * 1024, _options.InternalBufferSize)),
            };
            _watcher.Created += (_, e) => OnRaw(FileChangeKind.Created, e.FullPath, null);
            _watcher.Changed += (_, e) => OnRaw(FileChangeKind.Changed, e.FullPath, null);
            _watcher.Deleted += (_, e) => OnRaw(FileChangeKind.Deleted, e.FullPath, null);
            _watcher.Renamed += (_, e) => OnRaw(FileChangeKind.Renamed, e.FullPath, e.OldFullPath);
            _watcher.Error += (_, e) =>
            {
                if (e.GetException() is InternalBufferOverflowException) _rescanRequested = true; // recover rather than lose events
                else RaiseError(e.GetException());
            };

            long ms = (long)Math.Max(10, Math.Min(250, Math.Min(_options.Debounce.TotalMilliseconds,
                (_options.StableFor ?? _options.Debounce).TotalMilliseconds) / 2));
            _tick = TimeSpan.FromMilliseconds(ms);
            _timer = new Timer(_ => OnTick(), null, Timeout.Infinite, Timeout.Infinite);
        }

        /// <summary>The watched directory (full path).</summary>
        public string Directory { get; }

        public bool IsRunning { get; private set; }

        /// <summary>Raised with each batch of coalesced changes.</summary>
        public event EventHandler<FileChangesEventArgs>? Changed;

        /// <summary>Raised for watcher errors other than buffer overflow (which triggers a rescan) and for handler exceptions.</summary>
        public event EventHandler<ErrorEventArgs>? Error;

        /// <summary>Starts watching. On a restart, changes made while stopped are found by a rescan and reported.</summary>
        public void Start()
        {
            ThrowIfDisposed();
            if (IsRunning) return;
            bool restart;
            lock (_gate) restart = _snapshot != null;
            _watcher.EnableRaisingEvents = true;                   // before the snapshot, so nothing slips between the two
            if (!restart)
            {
                var snap = Snapshot();
                lock (_gate) _snapshot = snap;
            }
            IsRunning = true;
            if (restart) _rescanRequested = true;
            _timer.Change(_tick, _tick);
        }

        /// <summary>Stops watching. Pending changes are kept and reported after <see cref="Start"/> or <see cref="Flush"/>.</summary>
        public void Stop()
        {
            ThrowIfDisposed();
            if (!IsRunning) return;
            _watcher.EnableRaisingEvents = false;
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
            IsRunning = false;
        }

        /// <summary>
        /// Compares the directory with the last snapshot and queues the differences (reported after the debounce like any
        /// other change). Runs automatically after a buffer overflow or a restart; call it to resynchronise on demand.
        /// Returns the number of differences found.
        /// </summary>
        public int Rescan()
        {
            ThrowIfDisposed();
            lock (_rescanGate)
            {
                DirectorySnapshot fresh = Snapshot();
                lock (_gate)
                {
                    IReadOnlyList<FileChange> diff = _snapshot is null ? Array.Empty<FileChange>() : DirectorySnapshot.Diff(_snapshot, fresh);
                    DateTime now = DateTime.UtcNow;
                    HashSet<string> renamedAway = _coalescer.PendingRenameSources();
                    int found = 0;
                    foreach (FileChange c in diff)
                    {
                        // A pending rename already reports both ends: its source as gone, its target as present. A file at the
                        // source now is a new one, reported below.
                        if (c.Kind != FileChangeKind.Created && renamedAway.Contains(c.FullPath)) continue;
                        if (c.Kind == FileChangeKind.Created && _coalescer.IsPending(c.FullPath)) continue;
                        // The listing was taken outside the lock: a file created (or deleted) and reported since then is in
                        // (or gone from) the snapshot already, and the stale listing read as the opposite change.
                        // Checked through the exact form: "pre." read as "pre", so a change to it was thrown away.
                        if (c.Kind == FileChangeKind.Deleted && File.Exists(DirectoryUtils.Exact(c.FullPath))) { fresh.Record(c.FullPath); continue; }
                        if (c.Kind == FileChangeKind.Created && !File.Exists(DirectoryUtils.Exact(c.FullPath))) { fresh.Forget(c.FullPath); continue; }
                        _coalescer.Add(c, now);
                        found++;
                    }
                    found += SettlePending(renamedAway, now);
                    _snapshot = fresh;
                    return found;
                }
            }
        }

        // What is pending is checked against the disk: a change still pending is in neither listing a rescan compares (the
        // snapshot follows only what was reported), so a file created then deleted while stopped, or in an overflow, was
        // still reported as Created, and one deleted then put back with the same size and time as Deleted. Callers hold
        // _gate.
        private int SettlePending(HashSet<string> renamedAway, DateTime now)
        {
            int found = 0;
            foreach (KeyValuePair<string, bool> p in _coalescer.PendingPresence())
            {
                bool exists = File.Exists(DirectoryUtils.Exact(p.Key));
                if (exists == p.Value) continue;
                _coalescer.Add(new FileChange(exists ? FileChangeKind.Created : FileChangeKind.Deleted, p.Key, null), now);
                found++;
            }
            // And a pending rename's source: the snapshot still holds the file renamed away, so a new file there (made while
            // stopped, or in an overflow) read as Changed, or as nothing with the old size and time, where the live watcher
            // reports Created.
            foreach (string source in renamedAway)
            {
                if (_coalescer.IsPending(source) || !File.Exists(DirectoryUtils.Exact(source))) continue;
                _coalescer.Add(new FileChange(FileChangeKind.Created, source), now);
                found++;
            }
            return found;
        }

        /// <summary>
        /// Reports everything pending now, ignoring the debounce and stability wait. Returns what was reported. Pending
        /// changes are checked against the disk first; while running, a rescan still due (after a restart or an overflow)
        /// runs first.
        /// </summary>
        public IReadOnlyList<FileChange> Flush()
        {
            ThrowIfDisposed();
            // Released unchecked, a file created and then deleted while stopped went out as Created.
            if (IsRunning && _rescanRequested) { _rescanRequested = false; Rescan(); }
            else if (!IsRunning) lock (_gate) SettlePending(_coalescer.PendingRenameSources(), DateTime.UtcNow);
            IReadOnlyList<FileChange> batch;
            lock (_raiseGate)                                       // take and raise together, so batches stay in order
            {
                lock (_gate) batch = Take(_coalescer.TakeAll());
                Raise(batch);
            }
            return batch;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            if (ReferenceEquals(_raisingOn, this))
            {
                _timer.Dispose();                                   // called from our own handler: waiting for the tick would wait for ourselves
            }
            else
            {
                var done = new ManualResetEvent(false);
                // Let an in-flight tick finish. If it outlasts the wait, the handle is left to it: the timer signals it when
                // the tick ends, and signalling a disposed handle threw on the timer thread, which ended the process.
                if (!_timer.Dispose(done) || done.WaitOne(TimeSpan.FromSeconds(5))) done.Dispose();
            }
            // A Flush on another thread that passed its disposed check could still be raising after Dispose returned.
            // Raise rechecks under the gate, so once Dispose has held it no event starts; the wait is bounded, as above,
            // for a handler that marshals synchronously to this thread. (Reentrant: from a handler it is ours already.)
            if (Monitor.TryEnter(_raiseGate, TimeSpan.FromSeconds(5))) Monitor.Exit(_raiseGate);
            IsRunning = false;
        }

        // ---------- internals ----------

        private void OnRaw(FileChangeKind kind, string path, string? oldPath)
        {
            try
            {
                // Directory-level events: the files inside were not reported individually, so resynchronise.
                if (kind != FileChangeKind.Deleted && System.IO.Directory.Exists(path)) { if (kind != FileChangeKind.Changed) _rescanRequested = true; return; }
                lock (_gate)
                {
                    if (kind == FileChangeKind.Deleted && _snapshot != null && _snapshot.ContainsUnder(path)) { _rescanRequested = true; return; }
                    if (kind == FileChangeKind.Renamed && oldPath != null && _snapshot != null && _snapshot.ContainsUnder(oldPath)) { _rescanRequested = true; return; }
                    if (!_matchAll)
                    {
                        bool newMatches = NameMatches(path);
                        if (kind == FileChangeKind.Renamed)
                        {
                            bool oldMatches = oldPath != null && NameMatches(oldPath);
                            if (!newMatches && !oldMatches) return;
                            if (!oldMatches) { kind = FileChangeKind.Created; oldPath = null; }                  // renamed into the filter
                            else if (!newMatches) { kind = FileChangeKind.Deleted; path = oldPath!; oldPath = null; } // renamed out of it
                        }
                        else if (!newMatches) return;
                    }
                    // Neither a known file nor a pending one: an empty directory (or a filtered-out file) went away.
                    if (kind == FileChangeKind.Deleted && _snapshot != null && !_snapshot.Contains(path) && !_coalescer.IsPending(path)) return;
                    // A change to a path that is gone and neither a known file nor pending: a folder's Changed handled after the
                    // folder was deleted failed the Directory.Exists test above, so "Changed <folder>" was reported for a folder
                    // that was gone. A known file's change is kept even when the file is already gone: an edit then a rename is
                    // handled after the rename, and dropping it lost the edit ("Renamed a -> b" without "Changed b").
                    if (kind == FileChangeKind.Changed && _snapshot != null && !_snapshot.Contains(path) && !_coalescer.IsPending(path)
                        && !File.Exists(DirectoryUtils.Exact(path))) return;
                    DateTime now = DateTime.UtcNow;
                    // An event the snapshot contradicts follows a change that was missed (made while stopped, or lost in an
                    // overflow, with the rescan still to run on the next tick, which then skips the path as pending): a file
                    // created while stopped and edited right after Start was reported as Changed, and one deleted while
                    // stopped and written again as Created, for a file the consumer already had.
                    if (_snapshot != null && !_coalescer.IsPending(path) && (kind == FileChangeKind.Changed || kind == FileChangeKind.Created))
                    {
                        bool known = _snapshot.Contains(path) && !_coalescer.IsRenameSource(path);
                        if (kind == FileChangeKind.Changed && !known && File.Exists(DirectoryUtils.Exact(path))) kind = FileChangeKind.Created;
                        else if (kind == FileChangeKind.Created && known) _coalescer.Add(new FileChange(FileChangeKind.Deleted, path), now);
                    }
                    _coalescer.Add(new FileChange(kind, path, oldPath), now);
                }
            }
            catch (Exception ex) when (!IsOutOfMemory(ex))
            {
                RaiseError(ex);   // an exception escaping to the OS watcher's thread would end the process
            }
        }

        private bool NameMatches(string path) => Matches(Path.GetFileName(path), _options.Filter);

        // The filter, case-insensitive, by the rules .NET Core's Windows listing uses: "*.*" (and "" or ".") is every file,
        // '?' is one character or none before a '.' or at the end ("app?.log" takes app.log), a '.' before '?' or '*' also
        // matches the end ("*.?" takes README) and a final "*." means "no extension". Read with '?' as exactly one
        // character and '.' literally, those files were missed.
        private static bool Matches(string name, string pattern) => DirectoryUtils.MatchesPattern(name, pattern);

        private void OnTick()
        {
            if (Interlocked.Exchange(ref _flushing, 1) == 1) return; // never overlap ticks
            try
            {
                if (_rescanRequested && !_disposed)
                {
                    _rescanRequested = false;
                    Rescan();
                }
                lock (_raiseGate)                                   // take and raise together, so batches stay in order
                {
                    IReadOnlyList<FileChange> batch;
                    lock (_gate)
                    {
                        DateTime now = DateTime.UtcNow;
                        batch = Take(_coalescer.TakeQuiet(now, _options.Debounce, _options.StableFor is null ? null : c => IsStable(c, now)));
                        PruneProbes();
                    }
                    Raise(batch);
                }
            }
            catch (Exception ex) when (!IsOutOfMemory(ex))
            {
                RaiseError(ex);
            }
            finally { Volatile.Write(ref _flushing, 0); }
        }

        // Holds a created/changed file back until its size and last-write time have been unchanged for StableFor.
        private bool IsStable(FileChange change, DateTime now)
        {
            FileInfo fi;
            try { fi = new FileInfo(DirectoryUtils.Exact(change.FullPath)); }   // "dotted." is not "dotted", which never exists
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException) { _probes.Remove(change.FullPath); return true; }
            if (change.Kind == FileChangeKind.Deleted || !fi.Exists) { _probes.Remove(change.FullPath); return true; }
            var current = (fi.Length, fi.LastWriteTimeUtc);
            if (_probes.TryGetValue(change.FullPath, out var probe) && probe.Length == current.Length && probe.LastWrite == current.LastWriteTimeUtc)
            {
                if (now - probe.Since < _options.StableFor!.Value) return false;
                _probes.Remove(change.FullPath);
                return true;
            }
            _probes[change.FullPath] = (current.Length, current.LastWriteTimeUtc, now);
            return false;
        }

        // A probe outlives its change when the change is superseded (renamed away, deleted and dropped); don't let them pile up.
        private void PruneProbes()
        {
            if (_probes.Count == 0) return;
            List<string>? stale = null;
            foreach (string path in _probes.Keys)
                if (!_coalescer.IsPending(path)) (stale ??= new List<string>()).Add(path);
            if (stale != null) foreach (string path in stale) _probes.Remove(path);
        }

        // Keeps the snapshot current with what is being reported, so a later rescan does not repeat it.
        private IReadOnlyList<FileChange> Take(IReadOnlyList<FileChange> batch)
        {
            if (_snapshot != null)
                foreach (FileChange c in batch)
                {
                    if (c.OldFullPath != null) _snapshot.Forget(c.OldFullPath);
                    _snapshot.Record(c.FullPath);
                }
            return batch;
        }

        private void Raise(IReadOnlyList<FileChange> batch)
        {
            if (batch.Count == 0 || _disposed) return;   // no events after Dispose, even from an in-flight tick
            lock (_raiseGate) // reentrant, so a handler that calls Flush() does not deadlock
            {
                if (_disposed) return;   // checked again here: Dispose may have run while this waited for the gate
                var previous = _raisingOn;
                _raisingOn = this;
                try { Changed?.Invoke(this, new FileChangesEventArgs(batch)); }
                catch (Exception ex) when (!IsOutOfMemory(ex)) { RaiseError(ex); }
                finally { _raisingOn = previous; }
            }
        }

        // Only a real out-of-memory is left to end the process. InsufficientMemoryException (a MemoryFailPoint refusing, which
        // is recoverable) derives from it, and from a handler it escaped onto the timer or OS watcher thread and did.
        private static bool IsOutOfMemory(Exception ex) => ex.GetType() == typeof(OutOfMemoryException);

        private void RaiseError(Exception ex)
        {
            if (_disposed) return;   // as Raise: no events after Dispose, even from an in-flight tick
            lock (_raiseGate)
            {
                if (_disposed) return;
                var previous = _raisingOn;
                _raisingOn = this;
                try { Error?.Invoke(this, new ErrorEventArgs(ex)); }
                catch (Exception handlerEx) when (!IsOutOfMemory(handlerEx)) { /* a throwing Error handler must not kill the watcher */ }
                finally { _raisingOn = previous; }
            }
        }

        // Every file, filtered by Matches, so the snapshot and the events take one rule: when the events read '?' as exactly
        // one character, Directory.GetFiles's "a?.txt" listed a.txt, which the events never matched, and every rescan
        // reported it.
        private DirectorySnapshot Snapshot()
            => DirectorySnapshot.Take(Directory, "*", _options.IncludeSubdirectories, _matchAll ? null : NameMatches);

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(FileWatcher));
        }
    }
}
