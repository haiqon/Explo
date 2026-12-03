// Explo, MIT License. See LICENSE.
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
    ref IChangeWatcher? watcher => ref cur.watcher;
    ref string? watchError => ref cur.watchError;
    /// <summary>Changes that arrived while the scan they belong to was still running.</summary>
    List<FsChange> earlyChanges => cur.earlyChanges;
    /// <summary>Folders to re-read, oldest first.</summary>
    List<string> dirtyFolders => cur.dirtyFolders;
    HashSet<string> dirtySet => cur.dirtySet;
    ref long liveChanges => ref cur.liveChanges;
    ref float lastChangeAt => ref cur.lastChangeAt;
    ref uint seenClipboard => ref cur.seenClipboard;
    ref float nextClipboardCheck => ref cur.nextClipboardCheck;

    void WatchTick()
    {
        // Cut items stay dimmed only while the clipboard still holds that cut (another copy anywhere ends it).
        if (cutIds.Count > 0 && time >= nextClipboardCheck)
        {
            nextClipboardCheck = time + 0.5f;
            uint s = clipboard.Sequence;
            if (s != seenClipboard) { seenClipboard = s; if (s != cutSequence) cutIds.Clear(); }
        }
        if (cutIds.Count > 0) WakeAt(nextClipboardCheck);
        if (dirtyFolders.Count > 0 && !readingDirty && ix is { Partial: false }) WakeIn(0.05f);   // more folders to re-read than one pass takes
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
            var pane = cur;
            w.Changes += batch => Later(pane, () => { if (watcher == w) OnChanges(batch); });
            watcher = w;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException)
        {
            watchError = ex.Message;
        }
    }

    void StopWatching()
    {
        KeepChanged();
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
        dirtyFolders.Clear(); dirtySet.Clear(); selectWhenIndexed.Clear();
        if (scanning) return;   // a snapshot or a part of the map: the changes belong to the scan that still runs
        // Explo's own operations during the scan: the scan may have passed those folders before.
        foreach (var f in cur.duringScan.ToArray()) MarkDirty(f);
        cur.duringScan.Clear();
        if (earlyChanges.Count > 0)
        {
            var early = earlyChanges.ToArray();
            earlyChanges.Clear();
            OnChanges(early);
        }
    }

    void OnChanges(IReadOnlyList<FsChange> batch)
    {
        if (ix == null || scanning || ix.Partial)
        {
            // Kept for the index the scan brings; a complete map on screen takes them now as well.
            if (earlyChanges.Count < 100_000) earlyChanges.AddRange(batch);
            if (ix == null || ix.Partial || batch.Any(c => c.Kind == ChangeKind.Rescan && NameRules.PathsEqual(Path.TrimEndingDirectorySeparator(c.Path), Path.TrimEndingDirectorySeparator(ix.RootPath)))) return;
        }
        var index = ix;
        GitAfterChanges(batch);
        liveChanges += batch.Count;
        lastChangeAt = time;

        if (batch.Any(c => c.Kind == ChangeKind.Rescan && NameRules.PathsEqual(Path.TrimEndingDirectorySeparator(c.Path), Path.TrimEndingDirectorySeparator(index.RootPath))))
        {
            // The watcher lost track of the whole tree: read it again (the selection is kept by path).
            Toast(L.T("Many changes at once: reading the folder again"));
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
        if (scanning) cur.duringScan.Add(folder);
        if (cur.sinceSaved.Count < IndexCache.MaxChanged) cur.sinceSaved.Add(folder);
    }

    ref bool readingDirty => ref cur.readingDirty;
    /// <summary>Paths an operation made, selected as soon as they are in the index.</summary>
    List<string> selectWhenIndexed => cur.selectWhenIndexed;

    /// <summary>
    /// Re-reads dirty folders: the listings are read on a background thread (the disk can stall, found in QA),
    /// and only the in-memory update runs here. One round at a time; what arrives meanwhile waits for the next.
    /// </summary>
    void DrainDirty()
    {
        if (readingDirty || dirtyFolders.Count == 0 || ix == null || ix.Partial) return;
        var index = ix;
        int n = Math.Min(256, dirtyFolders.Count);
        var take = dirtyFolders.GetRange(0, n);
        dirtyFolders.RemoveRange(0, n);
        foreach (var f in take) dirtySet.Remove(f);
        var targets = new Dictionary<uint, string>();
        foreach (var f in take) if (IndexSync.NearestFolder(index, f) is uint id) targets[id] = index.PathOf(id);
        if (targets.Count == 0) return;
        readingDirty = true;
        var list = targets.ToArray();
        var pane = cur;
        Task.Run(() =>
        {
            (uint Id, string Path, List<FsEntry>? Disk)[] read;
            try { read = list.Select(t => (t.Key, t.Value, Directory.Exists(t.Value) ? FsReader.List(t.Value) : null)).ToArray(); }
            catch (Exception) { read = Array.Empty<(uint, string, List<FsEntry>?)>(); }
            Later(pane, () =>
            {
                readingDirty = false;
                if (index != ix) return;
                var keep = AncestorsOf(selected);
                PreserveView(() =>
                {
                    foreach (var (id, path, disk) in read)
                    {
                        // Renamed while it was read: read it again under its new name.
                        if (!index.IsAlive(id) || !NameRules.PathsEqual(index.PathOf(id), path)) { if (index.IsAlive(id)) MarkDirty(index.PathOf(id)); continue; }
                        ScheduleScans(index, IndexSync.Reconcile(index, id, disk));
                    }
                });
                AfterIndexChange(keep);
                SelectWhenIndexed();
            });
        });
    }

    void SelectWhenIndexed()
    {
        if (selectWhenIndexed.Count == 0 || ix == null) return;
        var found = selectWhenIndexed.Select(p => ix.Find(p)).Where(i => i != null).Select(i => i!.Value).ToArray();
        if (found.Length == 0) return;
        selectWhenIndexed.Clear();
        sel.Clear(); foreach (var i in found) sel.Add(i);
        selected = found[0]; previewFor = NoId;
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
        if (InArchive) return L.T("read-only");
        if (cur.snapshotAt is { } at) return scanning ? L.F("snapshot of {0}, checking", at.ToLocalTime().ToString("g")) : L.F("snapshot of {0}, not checked", at.ToLocalTime().ToString("g"));
        if (ix is { Partial: true }) return scanning ? L.F("partial, {0:N0} found so far", Interlocked.Read(ref scanItems)) : L.T("partial, the scan was stopped");
        if (!State.WatchChanges) return L.T("not watching");
        if (watcher == null) return watchError != null ? L.F("not watching: {0}", watchError) : L.T("not watching");
        return time - lastChangeAt < 1.5f ? L.T("updating") : L.F("live · {0}", watcher.Method);
    }

    /// <summary>Stops watching and the operation worker; the window calls this when it closes.</summary>
    /// <summary>Another window of the same Explo: it does not save its tabs over the first window's.</summary>
    public bool Secondary { get; set; }

    public void Dispose()
    {
        lock (Sync)
        {
            // A second window does not replace the first one's saved tabs.
            if (!Secondary) SaveTabs();
            foreach (var p in tabs) On(p, KeepChanged);
            foreach (var p in tabs) { On(p, () => { StopWatching(); scanCts?.Cancel(); }); FilesClose(p); }
            thumbCache?.Dispose();
            StopRuleWatches();
            DisposeShreds();
            Ops.Changed -= opsChanged;
            if (opsRouter == null) Ops.Dispose();
            else
            {
                // A shared queue goes on for the other windows; this window's questions go to them. With the last
                // window closed, Explo is ending: its operations stop (a half-written copy is removed).
                opsRouter.Remove(this);
                Ops.Reassign(this, null);
                if (opsRouter.Any == null) Ops.Dispose();
            }
        }
    }

    /// <summary>The camera (tests): world point at the top-left of the view and the zoom.</summary>
    public (double X, double Y, double Zoom) Camera => (camX, camY, z);

    /// <summary>Where an item was drawn in the last frame (tests), or null when it was not drawn.</summary>
    public SkiaSharp.SKRect? DrawnRect(string path)
    {
        if (ix?.Find(path) is not uint id) return null;
        foreach (var (d, r) in drawn) if (d == id) return r;
        return null;
    }

    // ---------- headless helpers ----------

    /// <summary>Changes applied since the index was loaded (tests).</summary>
    public long LiveChanges => liveChanges;
    public string? WatchMethod => watcher?.Method;
    /// <summary>The focused item's id and path (tests).</summary>
    public uint SelectedId => selected;
    public string? SelectedPath => ix != null && ix.IsAlive(selected) ? ix.PathOf(selected) : null;
}
