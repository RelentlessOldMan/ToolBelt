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
        private string? _heldDelete;   // a Deleted not yet applied (see Add)
        private DateTime _heldAt;
        // A held Deleted applied before its next event, by a query or a take, and how to undo it (see Add).
        private string? _early;
        private readonly List<Slot> _undo = new List<Slot>();   // each name the early Deleted touched, before and after
        private bool _journaling;

        /// <param name="ignoreCase">Treat paths case-insensitively (default: true on Windows).</param>
        public FileChangeCoalescer(bool? ignoreCase = null)
        {
            _comparer = (ignoreCase ?? Path.DirectorySeparatorChar == '\\') ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            _pending = new Dictionary<string, Entry>(_comparer);
        }

        /// <summary>The number of files with pending changes.</summary>
        public int PendingCount { get { ApplyHeld(); return _pending.Count; } }

        /// <summary>Records a raw event observed at <paramref name="now"/>.</summary>
        public void Add(FileChange change, DateTime now)
        {
            if (change is null) throw new ArgumentNullException(nameof(change));
            // Windows raises a case-only rename as "Deleted a" and then "Renamed a -> A". Applied alone, the Deleted ended
            // what was pending at a ("R c->a; D a; R a->A" reported c gone and then a rename from a, which a consumer no
            // longer had), so a Deleted waits for the next event, and is dropped if that is the rest of the pair.
            string? early = _early;
            _early = null;
            if (_heldDelete != null)
            {
                if (IsRestOfPair(change, _heldDelete)) _heldDelete = null;
                else ApplyHeld();
                _early = null;
            }
            else if (early != null && IsRestOfPair(change, early))
            {
                // The Deleted was applied before the rest of the pair came (a tick, Flush, PendingCount or a watcher query
                // between them): "D a; Flush; R a->A" then released a rename from a, which the consumer had just deleted,
                // and "M B; D B; PendingCount; R B->b" lost the edit. Undone where nothing has touched it since; otherwise
                // the file is new under its new spelling (its deletion already said, or pending). A pending rename's deletion
                // touches its old name too, and was not undone: "R c->a; D a; PendingCount; R a->A" gave Deleted c, Created A.
                if (Untouched()) Undo();
                else
                {
                    _pending.TryGetValue(early, out Entry? current);
                    if (current is null || current.Kind == FileChangeKind.Deleted)
                    {
                        OnCreated(change.FullPath, now);
                        return;
                    }
                }
            }
            if (change.Kind == FileChangeKind.Deleted && _comparer == StringComparer.OrdinalIgnoreCase)
            {
                _heldDelete = change.FullPath;
                _heldAt = now;
                return;
            }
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
            // A held Deleted waits for its pair only while nothing is due: a change taken without it ("C x; D x" released
            // as Created x) could be one the deletion ends.
            if (_heldDelete != null)
            {
                bool anyDue = now - _heldAt >= quiet;
                foreach (var kv in _pending)
                    if (anyDue || now - kv.Value.LastActivity >= quiet) { anyDue = true; break; }
                if (anyDue) ApplyHeld();
            }
            var due = new List<KeyValuePair<string, Entry>>();
            foreach (var kv in _pending)
                if (now - kv.Value.LastActivity >= quiet) due.Add(kv);
            due.Sort((x, y) => x.Value.FirstSeen != y.Value.FirstSeen ? x.Value.FirstSeen.CompareTo(y.Value.FirstSeen) : x.Value.Order.CompareTo(y.Value.Order));
            // Every isReady call comes before anything changes: one that threw lost the changes already taken.
            var changes = new FileChange[due.Count];
            var ready = new bool[due.Count];
            for (int i = 0; i < due.Count; i++)
            {
                changes[i] = due[i].Value.ToChange(due[i].Value.Path);   // as spelt last: a key keeps its first spelling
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

        // Applies a held Deleted first (it can end what is pending): the watcher asks only for an event that applies it anyway.
        internal bool IsPending(string path) { ApplyHeld(); return _pending.ContainsKey(path); }

        // Windows' pair for a case-only rename: "Deleted a", then "Renamed a -> A".
        private bool IsRestOfPair(FileChange change, string deleted) =>
            change.Kind == FileChangeKind.Renamed && string.Equals(change.OldFullPath, deleted, StringComparison.Ordinal)
            && !string.Equals(change.FullPath, deleted, StringComparison.Ordinal) && _comparer.Equals(change.FullPath, deleted);

        private void ApplyHeld()
        {
            if (_heldDelete is null) return;
            string held = _heldDelete;
            _heldDelete = null;
            // Each name the deletion touches is kept, before and after, so it can be undone if the rest of the pair comes next.
            _early = held;
            _undo.Clear();
            _journaling = true;
            OnDeleted(held, _heldAt);
            _journaling = false;
            foreach (Slot slot in _undo) _pending.TryGetValue(slot.Key, out slot.After);
        }

        // Records a name's entry before the early Deleted first changes it.
        private void Note(string key)
        {
            if (!_journaling) return;
            foreach (Slot slot in _undo)
                if (_comparer.Equals(slot.Key, key)) return;
            _pending.TryGetValue(key, out Entry? e);
            _undo.Add(new Slot { Key = key, Before = e, BeforeCopy = e?.Copy() });
        }

        // Whether every name the early Deleted touched still holds what it left there. Only queries and takes run between
        // the halves: a take releases an entry, or keeps it and restarts its quiet period, which is not a change.
        private bool Untouched()
        {
            foreach (Slot slot in _undo)
            {
                _pending.TryGetValue(slot.Key, out Entry? now);
                if (!ReferenceEquals(now, slot.After)) return false;
            }
            return true;
        }

        private void Undo()
        {
            foreach (Slot slot in _undo) _pending.Remove(slot.Key);
            foreach (Slot slot in _undo)
                if (slot.Before != null)
                {
                    slot.BeforeCopy!.CopyTo(slot.Before);
                    _pending[slot.Before.Path] = slot.Before;
                }
        }

        private sealed class Slot
        {
            public string Key = "";
            public Entry? Before, BeforeCopy, After;
        }

        // Each pending path and whether its change says the file is there now (every kind but Deleted).
        internal List<KeyValuePair<string, bool>> PendingPresence()
        {
            ApplyHeld();
            var list = new List<KeyValuePair<string, bool>>(_pending.Count);
            foreach (Entry e in _pending.Values) list.Add(new KeyValuePair<string, bool>(e.Path, e.Kind != FileChangeKind.Deleted));
            return list;
        }

        // Whether a pending rename moves a file away from the path.
        internal bool IsRenameSource(string path)
        {
            ApplyHeld();
            foreach (Entry e in _pending.Values)
                if (e.Kind == FileChangeKind.Renamed && _comparer.Equals(e.OldPath, path)) return true;
            return false;
        }

        // The old names of pending renames: a rescan sees each as a deletion, which the rename already reports.
        internal HashSet<string> PendingRenameSources()
        {
            ApplyHeld();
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
                if (e.Kind == FileChangeKind.Deleted)
                {
                    if (SpeltAs(e, path)) { e.Kind = FileChangeKind.Changed; e.Fresh = true; } // deleted and recreated: replaced
                    else e = Respell(e.Path, e, path, now);
                }
                e.LastActivity = now;
            }
            else Put(path, new Entry(FileChangeKind.Created, null, now, ++_sequence));
        }

        private void OnChanged(string path, DateTime now)
        {
            if (_pending.TryGetValue(path, out Entry? e))
            {
                if (e.Kind == FileChangeKind.Deleted)
                {
                    if (SpeltAs(e, path)) { e.Kind = FileChangeKind.Changed; e.Fresh = true; }
                    else e = Respell(e.Path, e, path, now);
                }
                else if (e.Kind == FileChangeKind.Renamed) e.Modified = true;   // "R a->c; M c" said only that it moved
                e.LastActivity = now;
            }
            else Put(path, new Entry(FileChangeKind.Changed, null, now, ++_sequence));
        }

        private void OnDeleted(string path, DateTime now)
        {
            Note(path);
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
                    if (e.Replaced) Put(e.Path, new Entry(FileChangeKind.Deleted, null, now, e.Order) { FirstSeen = e.FirstSeen });
                    ReportGone(e.OldPath!, e, now);
                    break;
                default:
                    e.Kind = FileChangeKind.Deleted;
                    e.LastActivity = now;
                    break;
            }
        }

        private void OnRenamed(string oldPath, string newPath, DateTime now)
        {
            // Where names compare ignoring case, a rename to another spelling of the same name keeps its entry's key.
            bool caseOnly = _comparer.Equals(oldPath, newPath);
            Entry result;
            bool vacated = false;
            string? gone = null;   // a moved file's original name, reported gone when the original it lands on is respelt
            if (_pending.TryGetValue(oldPath, out Entry? prior))
            {
                _pending.Remove(oldPath);
                switch (prior.Kind)
                {
                    case FileChangeKind.Created:
                        result = new Entry(FileChangeKind.Created, null, now, prior.Order) { FirstSeen = prior.FirstSeen };
                        break;
                    case FileChangeKind.Changed when prior.Fresh:
                        // A file new in this batch moves as a creation; one that replaced the original leaves that gone. In
                        // case only, the original's deletion and the creation share a key: "D a; C a; R a->A" was reported
                        // as Created A alone, so the original is reported renamed to the new spelling, and changed.
                        if (caseOnly) result = new Entry(FileChangeKind.Renamed, prior.Path, now, prior.Order) { FirstSeen = prior.FirstSeen, Modified = true };
                        else { result = new Entry(FileChangeKind.Created, null, now, prior.Order) { FirstSeen = prior.FirstSeen }; vacated = true; }
                        break;
                    case FileChangeKind.Renamed when _comparer.Equals(prior.OldPath, newPath):
                        // Renamed back: unchanged, or (in another case) renamed from the original's spelling.
                        result = string.Equals(prior.OldPath, newPath, StringComparison.Ordinal)
                            ? new Entry(FileChangeKind.Changed, null, now, prior.Order) { FirstSeen = prior.FirstSeen }
                            : new Entry(FileChangeKind.Renamed, prior.OldPath, now, prior.Order) { FirstSeen = prior.FirstSeen, Modified = prior.Modified };
                        vacated = prior.Replaced;
                        break;
                    case FileChangeKind.Renamed when caseOnly && prior.Replaced:
                        // "R c->a" replaced the original a, then "R a->A": the original is respelt and changed, and c is gone.
                        result = new Entry(FileChangeKind.Renamed, prior.Path, now, prior.Order) { FirstSeen = prior.FirstSeen, Modified = true };
                        gone = prior.OldPath;
                        break;
                    case FileChangeKind.Renamed:
                        result = new Entry(FileChangeKind.Renamed, prior.OldPath, now, prior.Order) { FirstSeen = prior.FirstSeen, Modified = prior.Modified };
                        vacated = prior.Replaced;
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

            if (_pending.TryGetValue(newPath, out Entry? atNew))
            {
                // A rename onto a file there before the batch (pending as deleted or changed, or replaced by an earlier
                // rename) replaces it: that is left to the rename to say while the file stays, and reported when it goes.
                bool held = atNew.Kind == FileChangeKind.Deleted || atNew.Kind == FileChangeKind.Changed
                    || (atNew.Kind == FileChangeKind.Renamed && atNew.Replaced);
                if (held) result.Replaced = true;
                // Something already pending at the destination is superseded by the file renamed onto it.
                // A new file onto one there before the batch replaces it: changed, though not the original file.
                if (result.Replaced && result.Kind == FileChangeKind.Created) { result.Kind = FileChangeKind.Changed; result.Fresh = true; }
                if (atNew.FirstSeen < result.FirstSeen) result.FirstSeen = atNew.FirstSeen;
                _pending.Remove(newPath);
                // The file renamed there earlier is overwritten: report it gone under its original name, as OnDeleted does.
                if (atNew.Kind == FileChangeKind.Renamed) ReportGone(atNew.OldPath!, atNew, now);
                // The file there before was known in another case ("D B; R a->b"): one key cannot hold its deletion beside
                // the arrival, so it is reported renamed to the new spelling and changed, and the moved file's name gone.
                if (held && !SpeltAs(atNew, newPath) && (result.Kind == FileChangeKind.Renamed || result.Fresh))
                {
                    if (result.Kind == FileChangeKind.Renamed) gone = result.OldPath;
                    result = new Entry(FileChangeKind.Renamed, atNew.Path, now, result.Order) { FirstSeen = result.FirstSeen, Modified = true };
                }
            }
            Put(newPath, result);
            if (gone != null) ReportGone(gone, result, now);
            if (vacated && !_pending.ContainsKey(prior!.Path))
                Put(prior.Path, new Entry(FileChangeKind.Deleted, null, now, prior.Order) { FirstSeen = prior.FirstSeen });
        }

        // The original file known by `old` is gone: reported deleted, unless another file holds the name now, which stays
        // reported as such (changed, as not the original; or a rename onto it that replaced it).
        private void ReportGone(string old, Entry from, DateTime now)
        {
            Note(old);
            if (!_pending.TryGetValue(old, out Entry? atOld))
            {
                Put(old, new Entry(FileChangeKind.Deleted, null, now, from.Order) { FirstSeen = from.FirstSeen });
                return;
            }
            if (atOld.Kind != FileChangeKind.Created && atOld.Kind != FileChangeKind.Renamed) return;
            if (!SpeltAs(atOld, old))
            {
                // Held in another case: the original is respelt, and a file renamed there has left its own name.
                string? moved = atOld.Kind == FileChangeKind.Renamed ? atOld.OldPath : null;
                Respell(old, atOld, atOld.Path, now);
                // Not when the file there came from this very name: "D c; R a->c; M a; D a; R c->A" went round for ever (a
                // stack overflow), as the original a came back as A over a pending deletion of a.
                if (moved != null && !_comparer.Equals(moved, old)) ReportGone(moved, atOld, now);
            }
            else if (atOld.Kind == FileChangeKind.Created) { atOld.Kind = FileChangeKind.Changed; atOld.Fresh = true; atOld.LastActivity = now; }
            else atOld.Replaced = true; // the original there is gone
        }

        // Where names compare ignoring case, one entry holds every spelling of a name: an original known as "a" replaced by
        // a file "A" ("D a; C A") was reported as Changed a, and a consumer kept "a". It is reported as the original renamed
        // to the new spelling, and changed.
        private Entry Respell(string original, Entry at, string path, DateTime now)
        {
            _pending.Remove(at.Path);
            var e = new Entry(FileChangeKind.Renamed, original, now, at.Order) { FirstSeen = at.FirstSeen, Modified = true };
            Put(path, e);
            return e;
        }

        private static bool SpeltAs(Entry e, string path) => string.Equals(e.Path, path, StringComparison.Ordinal);

        // Records the entry under its spelling, which is what is reported (a dictionary keeps a key's first spelling).
        private void Put(string path, Entry e)
        {
            e.Path = path;
            _pending[path] = e;
        }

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
            public string Path = "";   // its key, as spelt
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

            public Entry Copy()
            {
                var c = new Entry(Kind, OldPath, FirstSeen, Order);
                CopyTo(c);
                return c;
            }

            // What a deletion changes in an entry it keeps (OnDeleted, ReportGone); the other fields are set only on new
            // entries. Its LastActivity is left at the deletion: what it touches is released no sooner than the rename
            // that follows, which is later still.
            public void CopyTo(Entry e)
            {
                e.Kind = Kind; e.Replaced = Replaced; e.Fresh = Fresh;
            }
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

        // File.Exists (and FileInfo.Exists) ignores case where the file system does, so after a case-only rename cut in two
        // by an overflow (only "Deleted file1.txt" came through) "file1.txt" read as present through "FILE1.txt": it was
        // reported as Changed under the old spelling and kept in the snapshot under it, or merged with the rename into
        // Created with no Deleted. A file counts only under the spelling its folder lists. Listings are kept in `listed`
        // for one pass, as a burst checks many files in one folder.
        internal static bool ExistsAsNamed(string path, Dictionary<string, HashSet<string>>? listed = null)
        {
            if (!File.Exists(DirectoryUtils.Exact(path))) return false;
            string? dir = Path.GetDirectoryName(path);
            if (dir is null) return true;
            if (listed is null || !listed.TryGetValue(dir, out HashSet<string>? names))
            {
                names = new HashSet<string>(StringComparer.Ordinal);
                try
                {
                    foreach (string f in System.IO.Directory.EnumerateFiles(DirectoryUtils.Exact(dir))) names.Add(Path.GetFileName(f));
                }
                catch (DirectoryNotFoundException) { return false; }   // gone with its folder
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return true; }   // unlistable: as File.Exists said
                if (listed != null) listed[dir] = names;
            }
            return names.Contains(Path.GetFileName(path));
        }

        internal void Record(string path, Dictionary<string, HashSet<string>>? listed = null)
        {
            try
            {
                string key = Key(path);
                var fi = new FileInfo(DirectoryUtils.Exact(key));
                if (fi.Exists && ExistsAsNamed(key, listed))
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
                    var listed = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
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
                        if (c.Kind == FileChangeKind.Deleted && DirectorySnapshot.ExistsAsNamed(c.FullPath, listed)) { fresh.Record(c.FullPath, listed); continue; }
                        if (c.Kind == FileChangeKind.Created && !DirectorySnapshot.ExistsAsNamed(c.FullPath, listed)) { fresh.Forget(c.FullPath); continue; }
                        _coalescer.Add(c, now);
                        found++;
                    }
                    found += SettlePending(renamedAway, now, listed);
                    _snapshot = fresh;
                    return found;
                }
            }
        }

        // What is pending is checked against the disk: a change still pending is in neither listing a rescan compares (the
        // snapshot follows only what was reported), so a file created then deleted while stopped, or in an overflow, was
        // still reported as Created, and one deleted then put back with the same size and time as Deleted. Callers hold
        // _gate.
        private int SettlePending(HashSet<string> renamedAway, DateTime now, Dictionary<string, HashSet<string>>? listed = null)
        {
            listed ??= new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            int found = 0;
            foreach (KeyValuePair<string, bool> p in _coalescer.PendingPresence())
            {
                bool exists = DirectorySnapshot.ExistsAsNamed(p.Key, listed);
                if (exists == p.Value) continue;
                _coalescer.Add(new FileChange(exists ? FileChangeKind.Created : FileChangeKind.Deleted, p.Key, null), now);
                found++;
            }
            // And a pending rename's source: the snapshot still holds the file renamed away, so a new file there (made while
            // stopped, or in an overflow) read as Changed, or as nothing with the old size and time, where the live watcher
            // reports Created.
            foreach (string source in renamedAway)
            {
                if (_coalescer.IsPending(source) || !DirectorySnapshot.ExistsAsNamed(source, listed)) continue;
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
                        && !DirectorySnapshot.ExistsAsNamed(path)) return;
                    DateTime now = DateTime.UtcNow;
                    // An event the snapshot contradicts follows a change that was missed (made while stopped, or lost in an
                    // overflow, with the rescan still to run on the next tick, which then skips the path as pending): a file
                    // created while stopped and edited right after Start was reported as Changed, and one deleted while
                    // stopped and written again as Created, for a file the consumer already had.
                    if ((kind == FileChangeKind.Changed || kind == FileChangeKind.Created) && _snapshot != null && !_coalescer.IsPending(path))
                    {
                        bool known = _snapshot.Contains(path) && !_coalescer.IsRenameSource(path);
                        if (kind == FileChangeKind.Changed && !known && DirectorySnapshot.ExistsAsNamed(path)) kind = FileChangeKind.Created;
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
            {
                var listed = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
                foreach (FileChange c in batch)
                {
                    if (c.OldFullPath != null) _snapshot.Forget(c.OldFullPath);
                    _snapshot.Record(c.FullPath, listed);
                }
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
