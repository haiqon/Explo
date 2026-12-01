// Explo, MIT License. See LICENSE.
using System.Diagnostics;
using Explo.Animation;
using Explo.FileSystem;
using Explo.Indexer;

namespace Explo.UI;

/// <summary>
/// Keeps the map in step with the disk while it is shown: changes from the watcher are applied to the index in
/// place, so ids (and with them the selection, the camera and the cut marks) survive. Renames and moves keep
/// the item's id; everything else re-reads the affected folders, a few per frame, so a burst of changes never
/// stalls drawing.
/// </summary>
public sealed partial class Stage
{
    IChangeWatcher? watcher;
    string? watchError;
    /// <summary>Changes that arrived while the scan they belong to was still running.</summary>
    readonly List<FsChange> earlyChanges = new();
    /// <summary>Folders to re-read, oldest first.</summary>
    readonly List<string> dirtyFolders = new();
    readonly HashSet<string> dirtySet = new(NameRules.PathComparer);
    long liveChanges;
    float lastChangeAt = -10;

    uint seenClipboard;
    float nextClipboardCheck;

    /// <summary>Time per frame spent re-reading folders, at most.</summary>
    const double WatchBudgetMs = 4;

    void WatchTick()
    {
        // Cut items stay dimmed only while the clipboard still holds that cut (another copy anywhere ends it).
        if (cutIds.Count > 0 && time >= nextClipboardCheck)
        {
            nextClipboardCheck = time + 0.5f;
            uint s = clipboard.Sequence;
            if (s != seenClipboard) { seenClipboard = s; if (s != cutSequence) cutIds.Clear(); }
        }
        DrainDirty();
    }

    /// <summary>Starts watching a root as its scan starts, so nothing that changes during the scan is missed.</summary>
    void StartWatching(string root)
    {
        if (watcher != null && NameRules.PathsEqual(watcher.Root, Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)))) return;
        StopWatching();
        if (!State.WatchChanges) return;
        try
        {
            var w = watchers.Create(root);
            w.Changes += batch => Later(() => { if (watcher == w) OnChanges(batch); });
            watcher = w;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException)
        {
            watchError = ex.Message;
        }
    }

    void StopWatching()
    {
        watcher?.Dispose();
        watcher = null; watchError = null;
        earlyChanges.Clear(); dirtyFolders.Clear(); dirtySet.Clear();
    }

    /// <summary>Settings switch: on starts watching the shown root, off stops.</summary>
    void SetWatching(bool on)
    {
        if (on == State.WatchChanges) return;
        State.WatchChanges = on;
        if (!on) StopWatching();
        else if (ix != null)
        {
            StartWatching(ix.RootPath);
            // Whatever changed while nobody watched: read the shown tree again.
            if (scanRoot != null) Scan(scanRoot);
        }
    }

    /// <summary>A new index replaced the old one: ids of the old one mean nothing now.</summary>
    void OnIndexReplaced()
    {
        cutIds.Clear();
        menu = null;
        dropTarget = NoId; DropTargetPath = null;
        dirtyFolders.Clear(); dirtySet.Clear();
        if (earlyChanges.Count > 0)
        {
            var early = earlyChanges.ToArray();
            earlyChanges.Clear();
            OnChanges(early);
        }
    }

    void OnChanges(IReadOnlyList<FsChange> batch)
    {
        if (ix == null || scanning)
        {
            if (earlyChanges.Count < 100_000) earlyChanges.AddRange(batch);
            return;
        }
        var index = ix;
        liveChanges += batch.Count;
        lastChangeAt = time;

        if (batch.Any(c => c.Kind == ChangeKind.Rescan && NameRules.PathsEqual(Path.TrimEndingDirectorySeparator(c.Path), Path.TrimEndingDirectorySeparator(index.RootPath))))
        {
            // The watcher lost track of the whole tree: read it again (the selection is kept by path).
            Toast("Many changes at once: reading the folder again");
            if (scanRoot != null) Scan(scanRoot);
            return;
        }

        string? selectedPath = selected != 0 && index.IsAlive(selected) ? index.PathOf(selected) : null;
        var keepChain = AncestorsOf(selected);
        PreserveView(() =>
        {
            foreach (var c in batch)
            {
                switch (c.Kind)
                {
                    case ChangeKind.Renamed when c.OldPath != null || c.OldFolder != null:
                        {
                            // Same item, new name or folder: it keeps its id. Known only by the folder it left, it is
                            // the one item gone from there that matches (or, when unsure, both folders are re-read).
                            var from = c.OldPath ?? IndexSync.VanishedFrom(index, c.OldFolder!, c.Path);
                            if (from == null) { MarkDirty(c.OldFolder!); MarkParent(c.Path); break; }
                            var made = new List<uint>();
                            if (!IndexSync.ApplyMove(index, from, c.Path, made)) MarkParent(from);
                            foreach (var f in made) MarkDirty(index.PathOf(f));
                            MarkParent(c.Path);
                            break;
                        }
                    case ChangeKind.Rescan:
                        MarkDirty(c.Path);
                        break;
                    default:
                        MarkParent(c.Path);
                        break;
                }
            }
        });
        AfterIndexChange(keepChain);
        // The previewed file itself changed: load it again.
        if (selectedPath != null && batch.Any(c => c.Kind == ChangeKind.Changed && NameRules.PathsEqual(c.Path, selectedPath))) previewFor = NoId;
    }

    void MarkParent(string path)
    {
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path));
        if (parent != null) MarkDirty(parent);
    }

    void MarkDirty(string folder)
    {
        if (dirtySet.Add(folder)) dirtyFolders.Add(folder);
    }

    /// <summary>Re-reads dirty folders within the frame budget; the rest wait for the next frame.</summary>
    void DrainDirty()
    {
        if (dirtyFolders.Count == 0 || ix == null || scanning) return;
        var index = ix;
        var keepChain = AncestorsOf(selected);
        var sw = Stopwatch.StartNew();
        int done = 0;
        PreserveView(() =>
        {
            while (done < dirtyFolders.Count && (done == 0 || sw.Elapsed.TotalMilliseconds < WatchBudgetMs))
            {
                var f = dirtyFolders[done++];
                dirtySet.Remove(f);
                try { ScheduleScans(index, IndexSync.ReconcilePath(index, f)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        });
        dirtyFolders.RemoveRange(0, done);
        AfterIndexChange(keepChain);
        if (dirtyFolders.Count > 0) Anim.Busy = true;
    }

    /// <summary>The item and its folders up to the root, nearest first: where the selection falls back to.</summary>
    uint[] AncestorsOf(uint id)
    {
        if (ix == null || !ix.IsAlive(id)) return new uint[] { 0 };
        var l = new List<uint>();
        for (uint i = id; ; i = ix.Parent[i])
        {
            l.Add(i);
            if (i == 0 || l.Count > 4096) break;
        }
        return l.ToArray();
    }

    void AfterIndexChange(uint[] keepChain)
    {
        if (ix == null) return;
        uint fallback = keepChain.FirstOrDefault(ix.IsAlive);
        PruneSelection(fallback);
        categories.Clear();
    }

    string WatchStatus()
    {
        if (!State.WatchChanges) return "not watching";
        if (watcher == null) return watchError != null ? "not watching: " + watchError : "not watching";
        return time - lastChangeAt < 1.5f ? "updating" : "live · " + watcher.Method;
    }

    // ---------- headless helpers ----------

    /// <summary>Changes applied since the index was loaded (tests).</summary>
    public long LiveChanges => liveChanges;
    public string? WatchMethod => watcher?.Method;
    /// <summary>The focused item's id and path (tests).</summary>
    public uint SelectedId => selected;
    public string? SelectedPath => ix != null && ix.IsAlive(selected) ? ix.PathOf(selected) : null;
}
