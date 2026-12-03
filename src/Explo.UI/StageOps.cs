// Explo, MIT License. See LICENSE.
using Explo.Animation;
using Explo.FileSystem;
using Explo.Indexer;
using Explo.Rendering;
using Explo.StorageEngine;
using Explo.Visualization;
using SkiaSharp;

namespace Explo.UI;

/// <summary>File commands, the background operation panel, and keeping the map in step with what operations did.</summary>
public sealed partial class Stage
{
    readonly Dictionary<int, float> opFinishedAt = new();
    readonly HashSet<int> opSynced = new();
    HashSet<uint> pendingScans => cur.pendingScans;
    SKRect opsR;

    bool OpsActive => Ops.Operations.Any(o => !o.Finished) || opFinishedAt.Values.Any(t => time - t < 2);

    // ---------- keyboard ----------

    /// <summary>File shortcuts, Explorer's. True when the key was one.</summary>
    bool FileKey(Keys k)
    {
        if (ix == null) return false;
        switch (k)
        {
            case Keys.C when ctrl && shift: CopyPaths(); return true;
            case Keys.C when ctrl: ToClipboard(cut: false); return true;
            case Keys.X when ctrl: ToClipboard(cut: true); return true;
            case Keys.V when ctrl: Paste(); return true;
            case Keys.D when ctrl: Duplicate(); return true;
            case Keys.Z when ctrl: Undo(); return true;
            case Keys.A when ctrl: SelectAll(); return true;
            case Keys.N when ctrl && shift: NewItem(folder: true); return true;
            case Keys.F2: BeginRename(); return true;
            case Keys.Delete when shift: AskDeletePermanently(); return true;
            case Keys.Delete: TrashSelection(); return true;
            case Keys.Enter when alt: ShowProperties(); return true;
            case Keys.Enter: OpenSelection(); return true;
            case Keys.Apps:
            case Keys.F10 when shift: OpenMenuForSelection(); return true;
        }
        return false;
    }

    // ---------- commands ----------

    void OpenSelection()
    {
        var items = SelectedItems();
        if (items.Length == 1) { Activate(items[0]); return; }
        foreach (var i in items.Take(16)) if (!ix!.IsDir(i)) OpenFile(ix.PathOf(i), archiveAsTab: false);
    }

    void CopyPaths()
    {
        var paths = SelectedPaths();
        if (paths.Length == 0 && ix != null) paths = new[] { ix.PathOf(selected) };
        Host?.CopyText(string.Join(Environment.NewLine, paths));
        Toast(L.P(paths.Length, "Path copied|{0} paths copied"));
    }

    void ToClipboard(bool cut)
    {
        var items = SelectedItems();
        if (items.Length == 0) return;
        var paths = items.Select(i => ix!.PathOf(i)).ToArray();
        if (InArchive) { if (cut) ReadOnlyHere(); else CopyFromArchive(paths); return; }
        if (!clipboard.SetFiles(paths, cut)) { Toast(L.T("The clipboard is busy; try again.")); return; }
        cutIds.Clear();
        if (cut) foreach (var i in items) cutIds.Add(i);
        cutSequence = clipboard.Sequence;
        Toast(cut ? L.P(items.Length, "Cut {0:N0} item|Cut {0:N0} items") : L.P(items.Length, "Copied {0:N0} item|Copied {0:N0} items"));
    }

    bool CanPaste => ix != null && clipboard.GetFiles() is { Paths.Count: > 0 };

    void Paste()
    {
        if (ix == null || ReadOnlyHere()) return;
        if (PasteData() is not { } data) return;
        EnqueuePaste(data, ix.PathOf(TargetFolder()));
        if (data.Cut) cutIds.Clear();
    }

    /// <summary>The files on the clipboard, or null (with a notice) when there are none.</summary>
    (IReadOnlyList<string> Paths, bool Cut, uint Sequence)? PasteData()
    {
        uint seq = clipboard.Sequence;
        if (clipboard.GetFiles() is { Paths.Count: > 0 } d) return (d.Paths, d.Cut, seq);
        DiagLog.Write("paste", $"nothing to paste: no files on the clipboard (sequence {seq})");
        Toast(L.T("Nothing to paste"));
        return null;
    }

    /// <summary>Queues a paste; cut files leave the clipboard, as Explorer does (a second paste would look for them in vain).</summary>
    FileOperation EnqueuePaste((IReadOnlyList<string> Paths, bool Cut, uint Sequence) data, string target)
    {
        var op = EnqueueOp(data.Cut ? OpKind.Move : OpKind.Copy, data.Paths, target);
        DiagLog.Write("paste", $"task {op.Id}: {(data.Cut ? "move" : "copy")} {DiagLog.Paths(data.Paths)} to \"{target}\" (clipboard sequence {data.Sequence})");
        if (data.Cut) clipboard.Clear(data.Sequence);
        return op;
    }

    void Duplicate()
    {
        if (ReadOnlyHere()) return;
        var paths = SelectedPaths();
        if (paths.Length > 0) EnqueueOp(OpKind.Duplicate, paths);
    }

    void Undo()
    {
        var last = Ops.LastUndoable;
        if (last == null) { Toast(L.T("Nothing to undo")); return; }
        Ops.UndoLast(this);
    }

    /// <summary>What the platform calls its trash: Recycle Bin on Windows, Trash elsewhere.</summary>
    string Bin => Ops.Trash?.DisplayName ?? (OperatingSystem.IsWindows() ? L.T("Recycle Bin") : L.T("Trash"));

    void TrashSelection()
    {
        if (ReadOnlyHere()) return;
        var paths = SelectedPaths();
        if (paths.Length == 0) return;
        if (Ops.Trash == null || !paths.All(Ops.Trash.CanTrash)) { AskDeletePermanently(noTrash: true); return; }
        DeleteWithEffect(paths, ps => EnqueueOp(OpKind.Trash, ps));
    }

    void AskDeletePermanently(bool noTrash = false)
    {
        if (ReadOnlyHere()) return;
        var paths = SelectedPaths();
        if (paths.Length == 0) return;
        string body = paths.Length == 1
            ? L.F("\"{0}\" will be deleted permanently. This cannot be undone.", Path.GetFileName(paths[0]))
            : L.P(paths.Length, "{0:N0} item will be deleted permanently. This cannot be undone.|{0:N0} items will be deleted permanently. This cannot be undone.");
        Confirm(noTrash ? L.F("This can't go to the {0}", Bin) : L.T("Delete permanently?"),
                body,
                L.T("Delete"), danger: true, () => DeleteWithEffect(paths, ps => EnqueueOp(OpKind.Delete, ps)));
    }

    void BeginRename()
    {
        if (ReadOnlyHere()) return;
        var items = SelectedItems();
        if (items.Length != 1) { if (items.Length > 1) Toast(L.T("Select one item to rename")); return; }
        var id = items[0];
        var path = ix!.PathOf(id);
        var name = ix.Name[id];
        bool dir = ix.IsDir(id);
        Input(L.T("Rename"), dir ? L.T("Folder name") : L.T("File name"), name, selectStem: !dir,
              n => n == name ? null : NameRules.Validate(n),
              n => { if (n != name) EnqueueOp(OpKind.Rename, new[] { path }, newName: n); });
    }

    void NewItem(bool folder)
    {
        if (ix == null || ReadOnlyHere()) return;
        var target = ix.PathOf(TargetFolder());
        string where = Path.GetFileName(Path.TrimEndingDirectorySeparator(target));
        if (where.Length == 0) where = target;
        Input(folder ? L.T("New folder") : L.T("New text file"), L.F("In {0}", where),
              folder ? L.T("New folder") : L.T("New text file.txt"), selectStem: !folder,
              n => NameRules.Validate(folder ? n.Trim() : NameRules.NoteFileName(n)),
              n => EnqueueOp(folder ? OpKind.NewFolder : OpKind.NewFile, Array.Empty<string>(), target, n));
    }

    void OpenWith()
    {
        var items = SelectedItems();
        if (items.Length != 1 || ix!.IsDir(items[0])) return;
        var path = ix.PathOf(items[0]);
        if (ArchiveCache.IsInside(path)) WithLocal(path, "Opening", local => Host?.OpenWith(local));
        else Host?.OpenWith(path);
    }

    static string Items(int n) => L.P(n, "{0:N0} item|{0:N0} items");

    /// <summary>Queues an operation that this window answers questions for (conflicts, errors).</summary>
    FileOperation EnqueueOp(OpKind kind, IEnumerable<string> sources, string? targetDir = null, string? newName = null, IReadOnlyList<string>? entries = null) =>
        Ops.Enqueue(kind, sources, targetDir, newName, entries, asker: this);

    /// <summary>The operation was started in this window (or its window has closed and this one is the main one now).</summary>
    bool MineOp(FileOperation op) => ReferenceEquals(op.Asker, this) || op.Asker == null && (opsRouter == null || ReferenceEquals(opsRouter.Any, this));

    // ---------- operation results ----------

    void OnOpChanged(FileOperation op)
    {
        if (!op.Finished || !opSynced.Add(op.Id)) return;
        opFinishedAt[op.Id] = time;
        if (op.Kind is OpKind.Copy or OpKind.Move && MineOp(op))
            DiagLog.Write("task", $"task {op.Id} {op.Kind} to \"{op.TargetDir}\": {op.State}, done {op.Completed.Count}, skipped {op.Skipped}, failed {op.FailureCount}" +
                                  (op.Error != null ? $", error: {op.Error}" : "") + string.Concat(op.Failures.Take(3).Select(x => $"; \"{x.Source}\": {x.Error}")));
        // Every window brings its maps and folder lists up to date; only the one that started it tells about it.
        foreach (var p in tabs.ToArray()) On(p, () => { if (ix != null) SyncAfter(op); });
        FilesAfterOp(op);
        if (!MineOp(op)) return;
        MarksAfter(op);
        if (op.HasFailures && op.Kind is OpKind.Copy or OpKind.Move)
        {
            Toast(L.P(op.FailureCount, "{1}: {0} item failed|{1}: {0} items failed", op.Title), L.T("Retry failed"), () => Ops.RetryFailed(op, this));
            return;
        }
        switch (op.State)
        {
            case OpState.Done:
                string msg = op.Skipped > 0 ? L.P(op.Skipped, "{1} ({0} skipped)|{1} ({0} skipped)", op.Title) : op.Title;
                if (op.Kind == OpKind.TestArchive) Toast(L.F("{0}: no errors found", op.Title));
                else if (op.Kind == OpKind.Undo) Toast(L.F("Undone: {0}", op.Reverses?.Title));
                else if (op.CanUndo) Toast(msg, L.T("Undo"), () => { if (op.CanUndo && Ops.LastUndoable == op) Ops.UndoLast(this); else Toast(L.T("Only the most recent operation can be undone")); });
                else Toast(msg);
                if (op.Irreversible) Toast(L.F("A replaced item could not go to the {0} and was deleted.", Bin));
                break;
            case OpState.Failed: Toast(L.F("{0} failed: {1}", op.Title, op.Error)); break;
            case OpState.Cancelled:
                if (op.CanUndo) Toast(L.F("{0} cancelled", op.Title), L.T("Undo part done"), () => { if (Ops.LastUndoable == op) Ops.UndoLast(this); });
                else Toast(L.F("{0} cancelled", op.Title));
                break;
        }
    }

    /// <summary>Updates the index for what an operation changed, keeping ids (and so the selection) where it can.</summary>
    void SyncAfter(FileOperation op)
    {
        var index = ix!;
        if (index.Partial)
        {
            // Nothing is read into a part of the map; what is gone leaves it, and the folders are read again in the finished scan.
            foreach (var s in op.Sources)
            {
                if (Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(s)) is { } d) MarkDirty(d);
                if (index.Find(s) is uint gone && gone != 0 && !File.Exists(s) && !Directory.Exists(s)) index.Remove(gone);
            }
            foreach (var r in op.Results) if (Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(r)) is { } d) MarkDirty(d);
            if (op.TargetDir != null) MarkDirty(op.TargetDir);
            PruneSelection(0);
            return;
        }
        PreserveView(() =>
        {
            var folders = new HashSet<string>(NameRules.PathComparer);
            void Parent(string p) { if (Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(p)) is { } d) folders.Add(d); }

            // Renames and moves first, by their known source and target: the nodes keep their ids.
            var moves = op.Kind == OpKind.Undo && op.Reverses != null
                ? op.Reverses.UndoStepsView.OfType<UndoMoved>().Select(m => (from: m.To, to: m.From)).ToArray()
                : op.UndoStepsView.OfType<UndoMoved>().Select(m => (from: m.From, to: m.To)).ToArray();
            foreach (var (from, to) in moves)
                if (!IndexSync.ApplyMove(index, from, to)) { Parent(from); Parent(to); }

            foreach (var s in op.Sources) Parent(s);
            foreach (var r in op.Results) { Parent(r); if (Directory.Exists(r)) folders.Add(r); }
            if (op.TargetDir != null) folders.Add(op.TargetDir);
            if (op.Reverses != null) foreach (var s in op.Reverses.Sources.Concat(op.Reverses.Results)) Parent(s);
            // The folders are re-read off this thread, like changes from the watcher.
            foreach (var f in folders) MarkDirty(f);
        });

        // Select what the operation made (copies, new items, restored items) once it is in the index.
        if (op.Kind != OpKind.Trash && op.Results.Count > 0)
        {
            selectWhenIndexed.Clear();
            selectWhenIndexed.AddRange(op.Results);
            SelectWhenIndexed();
        }
        PruneSelection(TargetFolder());
        categories.Clear();
    }

    /// <summary>Scans new folders with content in the background and grafts them in (ids of the folders stay).</summary>
    void ScheduleScans(StorageIndex index, List<uint> ids)
    {
        foreach (var id in ids)
        {
            if (!pendingScans.Add(id)) continue;
            var path = index.PathOf(id);
            var pane = cur;
            Task.Run(() =>
            {
                StorageIndex? sub = null;
                try { sub = new ManagedWalkScanner().Scan(path, null, default); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                Later(pane, () =>
                {
                    pendingScans.Remove(id);
                    if (sub == null || index != ix || !index.IsAlive(id)) return;
                    PreserveView(() => index.FillFolder(id, sub));
                    categories.Clear();
                });
            });
        }
    }

    // ---------- keeping the view still while the map changes ----------

    /// <summary>
    /// Runs a change to the index without the view jumping: the deepest folder that fills the view is the anchor,
    /// and the camera is adjusted so that folder stays where it was on screen.
    /// </summary>
    void PreserveView(Action change)
    {
        if (ix == null || map == null || W <= 0) { change(); return; }
        uint anchor = ViewAnchor();
        var before = ToScreen(BoxOf(anchor));
        change();
        if (!ix.IsAlive(anchor)) return;
        var after = BoxOf(anchor);
        if (after.W <= 0 || before.Width <= 0) return;
        double nz = before.Width / after.W;
        fly = false; velX = velY = 0;
        z = tgtZ = nz;
        camX = after.X - before.Left / nz;
        camY = after.Y - before.Top / nz;
    }

    /// <summary>The deepest folder containing the view centre whose card is still at least half the window wide.</summary>
    uint ViewAnchor()
    {
        if (ix == null || map == null) return 0;
        uint cur = 0; var box = World;
        float cx = W / 2, cy = H / 2;
        while (true)
        {
            uint next = NoId; Box nb = default;
            foreach (var (k, kb) in map.Layout(cur, Inner(box)))
            {
                var s = ToScreen(kb);
                if (ix.IsDir(k) && s.Contains(cx, cy) && s.Width >= W * 0.5f) { next = k; nb = kb; break; }
            }
            if (next == NoId) return cur;
            cur = next; box = nb;
        }
    }

    // ---------- operations panel ----------

    void DrawOps()
    {
        // A Files tab shows its operations in the task list (the status bar's indicator opens it).
        if (active.files != null) { opsR = SKRect.Empty; DrawTasks(); return; }
        // "Heaviest files" shows the same task list over its card (Stage.Frame).
        if (heavy != null) { opsR = SKRect.Empty; return; }
        tasksR = SKRect.Empty;
        var list = Ops.Operations.Where(o => !o.Finished || (opFinishedAt.TryGetValue(o.Id, out var t) && time - t < 2)).TakeLast(4).ToArray();
        opsR = SKRect.Empty;
        if (list.Length == 0) return;
        float w = 360, rowH = 62, h = list.Length * rowH + 16;
        var r = new SKRect(16, H - 84 - h, 16 + w, H - 84);
        opsR = r;
        ui.Block(r);
        P.Glass(r, 16);
        float y = r.Top + 8;
        foreach (var op in list)
        {
            float a = op.Finished && opFinishedAt.TryGetValue(op.Id, out var ft) ? Math.Clamp(1 - (time - ft - 1.2f) / 0.8f, 0, 1) : 1;
            var row = new SKRect(r.Left + 14, y, r.Right - 14, y + rowH);
            string state = op.State switch
            {
                OpState.Queued => L.T("Waiting"),
                OpState.Done => L.T("Done"),
                OpState.Failed => L.T("Failed"),
                OpState.Cancelled => L.T("Cancelled"),
                _ => "",
            };
            P.Text(P.Fit(op.Title, row.Width - 40, 12.5f, true), row.Left, row.Top + 14, 12.5f, Theme.Text.A(a), true);
            if (!op.Finished && ui.Button("cancel" + op.Id, new SKRect(row.Right - 26, row.Top + 3, row.Right, row.Top + 25), "✕", size: 11)) op.Cancel();

            // While it runs the bar shows the fraction as it is (it changes ten times a second); easing it would
            // keep the window drawing every frame for the whole copy.
            var fs = ui.Sp("opf" + op.Id, 0, 260, 1);
            float f = op.State == OpState.Running ? (float)op.Fraction : fs.To((float)op.Fraction, dt);
            if (op.State == OpState.Running) fs.Snap(f);
            var bar = new SKRect(row.Left, row.Top + 28, row.Right, row.Top + 33);
            P.Fill(bar, 2.5f, Theme.Ctl.A(a));
            var col = op.State == OpState.Failed ? Theme.Warn : op.State == OpState.Done ? Theme.Ok : Theme.Accent;
            if (f > 0.002f) P.Fill(new SKRect(bar.Left, bar.Top, bar.Left + bar.Width * f, bar.Bottom), 2.5f, col.A(a));
            else if (op.State == OpState.Running)
            {
                float t0 = time * 1.4f % 1;   // indeterminate while measuring
                P.Fill(new SKRect(bar.Left + bar.Width * t0 * 0.8f, bar.Top, bar.Left + bar.Width * (t0 * 0.8f + 0.2f), bar.Bottom), 2.5f, col.A(0.7f * a));
                WakeIn(1 / 30f);
            }

            string detail;
            if (state.Length > 0 && op.State != OpState.Running) detail = state + (op.Error != null ? ": " + op.Error : "");
            else if (op.TotalBytes > 0)
            {
                double secs = Math.Max(0.05, op.Clock.Elapsed.TotalSeconds);
                double speed = op.DoneBytes / secs;
                double left = speed > 0 ? (op.TotalBytes - op.DoneBytes) / speed : 0;
                detail = left >= 1
                    ? L.F("{0} of {1} · {2}/s · {3:0} s left", Theme.Bytes((ulong)Math.Max(0, op.DoneBytes)), Theme.Bytes((ulong)op.TotalBytes), Theme.Bytes((ulong)speed), left)
                    : L.F("{0} of {1} · {2}/s", Theme.Bytes((ulong)Math.Max(0, op.DoneBytes)), Theme.Bytes((ulong)op.TotalBytes), Theme.Bytes((ulong)speed));
            }
            else detail = op.TotalItems > 0 ? L.P(op.TotalItems, "{1:N0} of {0:N0} item|{1:N0} of {0:N0} items", op.DoneItems) : L.T("Working…");
            if (op.Current != null && op.State == OpState.Running) detail = P.Fit(detail + "  " + Path.GetFileName(op.Current), row.Width, 11);
            P.Text(P.Fit(detail, row.Width, 11), row.Left, row.Top + 47, 11, (op.State == OpState.Failed ? Theme.Warn : Theme.Dim).A(a));
            y += rowH;
        }
        // Finished rows fade out over their last moments; running ones refresh with Working() (Stage.Frame).
        if (opFinishedAt.Count > 0) WakeIn(1 / 30f);
    }
}
