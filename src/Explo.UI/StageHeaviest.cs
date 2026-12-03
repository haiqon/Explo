// Explo, MIT License. See LICENSE.
using Explo.Animation;
using Explo.FileSystem;
using Explo.Rendering;
using Explo.Shell;
using Explo.StorageEngine;
using SkiaSharp;

namespace Explo.UI;

/// <summary>
/// "Heaviest files" of the map: the largest files of a folder or drive and its subfolders, from the finished scan,
/// with the Files preview beside them, and a move of the selected ones to the other pane of the two-pane Files tab
/// through the shared queue. The list is a <see cref="FilesView"/>, so selection, keyboard, preview and Quick Look
/// are the ones of Files.
/// </summary>
public sealed partial class Stage
{
    /// <summary>At most this many files are listed.</summary>
    public const int HeaviestLimit = 1000;

    internal sealed class HeaviestState
    {
        public required Pane Pane;
        public required string ScopePath;
        public readonly FilesView View = new() { Heaviest = true, SearchMode = true };
        public StorageIndex? Index;
        public int Version = -1, Gen;
        public float BuiltAt = -10, StatAt = -10;
        public bool Building, StatBusy, More, ScopeGone, Closing;
        /// <summary>The destination picked in the two-pane Files tab (else the pane opposite the active one is used).</summary>
        public string? Picked;
    }

    HeaviestState? heavy;
    /// <summary>The list that waits while its destination is picked in a Files tab.</summary>
    HeaviestState? heavyPick;
    readonly Dictionary<string, (bool Ok, float At)> destAccess = new(NameRules.PathComparer);
    readonly HashSet<string> destAsking = new(NameRules.PathComparer);
    readonly IFolderAccess? folderAccess = PlatformServices.Get<IFolderAccess>();
    int shownSeq;

    // ---------- opening ----------

    /// <summary>Opens the list for a folder of the current map (a file: its folder; nothing indexed yet: the whole root).</summary>
    void OpenHeaviest(uint id)
    {
        if (InArchive) { Toast(L.T("Heaviest files are found on disk: extract the archive first.")); return; }
        string? path = ix != null && ix.IsAlive(id) ? ix.PathOf(ix.IsDir(id) ? id : ix.Parent[id]) : scanRoot;
        if (path == null) return;
        var pane = cur;
        // The same folder again: the list comes back as it was, with its selection.
        if (pane.heavy is not { } h || !SamePath(h.ScopePath, path))
        {
            if (pane.heavy != null) FilesCloseSide(pane.heavy.View);
            h = pane.heavy = new HeaviestState { Pane = pane, ScopePath = path };
            h.View.Location = h.View.SearchRoot = path;
            h.View.View.Sort = (int)SortKey.Size;
            h.View.View.Descending = true;
        }
        ShowHeaviest(h);
    }

    void ShowHeaviest(HeaviestState h)
    {
        if (!tabs.Contains(h.Pane)) return;
        if (active != h.Pane) ShowTab(h.Pane);
        heavyPick = null;
        h.Closing = false;
        h.Version = -1;
        heavy = h;
        tasksOpen = false;
    }

    /// <summary>Closes the list; its tab keeps it, with the selection, for the next time.</summary>
    void CloseHeaviest()
    {
        if (heavy == null) return;
        heavy.Closing = true;
        tasksOpen = false;
    }

    // ---------- contents ----------

    /// <summary>Keeps the list in step with the map: the index changes after a move, a delete or a rescan.</summary>
    void HeaviestTick(HeaviestState h)
    {
        var index = h.Pane.ix;
        if (index == null || h.Building) return;
        bool stale = h.Index != index || h.Version != index.Version;
        if (stale && h.Index == index && h.Version >= 0 && time - h.BuiltAt < 0.25f) { WakeAt(h.BuiltAt + 0.26f); return; }
        if (stale) HeaviestBuild(h, index);
        HeaviestStat(h);
    }

    void HeaviestBuild(HeaviestState h, StorageIndex index)
    {
        h.Building = true;
        h.BuiltAt = time;
        h.Index = index;
        h.Version = index.Version;
        int gen = ++h.Gen;
        string scope = h.ScopePath;
        Task.Run(() =>
        {
            var list = new List<(string Path, string Name, long Size)>();
            bool more = false, gone = false;
            try
            {
                using (index.ReadLock())
                {
                    if (index.Find(scope) is uint id)
                        foreach (var f in LargestFiles.Find(index, id, HeaviestLimit, out more))
                            list.Add((index.PathOf(f), index.Name[f], (long)index.Size[f]));
                    else gone = true;
                }
            }
            catch (Exception ex) { Later(() => { h.Building = false; Toast(ex.Message); }); return; }
            // Type names of new extensions are asked off the render thread, as for a folder listing.
            if (fileIcons != null)
                foreach (var name in list.Select(f => f.Name))
                {
                    var ext = FolderSort.ExtensionOf(name);
                    if (!typeNames.ContainsKey(ext)) typeNames[ext] = SafeTypeName(fileIcons, new FileItem(name, name, false, 0, default, default, FileAttributes.Normal));
                }
            Later(() =>
            {
                h.Building = false;
                if (h.Gen != gen || !tabs.Contains(h.Pane)) return;
                h.More = more; h.ScopeGone = gone;
                var v = h.View;
                var known = new Dictionary<string, FileItem>(NameRules.PathComparer);
                foreach (var i in v.Found) if (i.ModifiedUtc != default) known[i.Path] = i;
                v.Found.Clear();
                foreach (var (path, name, size) in list)
                    v.Found.Add(known.TryGetValue(path, out var k) && k.Size == size ? k : new FileItem(name, path, false, size, default, default, FileAttributes.Normal));
                // Sorts, and drops what is no longer listed from the selection.
                OnFiles(h.Pane, v, FilesAfterLoad);
            });
        });
    }

    /// <summary>
    /// The index holds names and sizes only: dates of the focused and selected files are read in the background, and
    /// so is whether they are still there (checked again while the list is open).
    /// </summary>
    void HeaviestStat(HeaviestState h)
    {
        var v = h.View;
        bool fresh = v.Focus != null && v.IndexOf(v.Focus) is var at and >= 0 && v.Items[at].ModifiedUtc == default && !v.Gone.Contains(v.Focus);
        if (h.StatBusy || !fresh && time - h.StatAt < 1.5f) { WakeAt(h.StatAt + 1.5f); return; }
        var ask = new List<string>();
        if (v.Focus != null) ask.Add(v.Focus);
        ask.AddRange(v.Sel.Where(s => !SamePath(s, v.Focus)).Take(64));
        h.StatAt = time;
        if (ask.Count == 0) return;
        h.StatBusy = true;
        Task.Run(() =>
        {
            var got = new List<(string Path, DateTime Modified, DateTime Created, bool Exists)>();
            foreach (var p in ask)
            {
                try { var f = new FileInfo(p); got.Add((p, f.Exists ? f.LastWriteTimeUtc : default, f.Exists ? f.CreationTimeUtc : default, f.Exists)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
            }
            Later(() =>
            {
                h.StatBusy = false;
                foreach (var g in got)
                {
                    if (!g.Exists) { v.Gone.Add(g.Path); continue; }
                    v.Gone.Remove(g.Path);
                    int i = v.IndexOf(g.Path);
                    if (i < 0 || v.Items[i].ModifiedUtc == g.Modified) continue;
                    var item = v.Items[i] with { ModifiedUtc = g.Modified, CreatedUtc = g.Created };
                    v.Items[i] = item;
                    int j = v.Found.FindIndex(x => SamePath(x.Path, g.Path));
                    if (j >= 0) v.Found[j] = item;
                    if (v.PreviewFor != null && SamePath(v.PreviewFor, g.Path)) v.PreviewFor = null;   // changed on disk
                }
            });
        });
    }

    // ---------- destination and move ----------

    /// <summary>The two-pane Files tab used last.</summary>
    Pane? LastDualTab() => tabs.Where(t => t.Dual).OrderByDescending(t => t.shownAt).FirstOrDefault();

    /// <summary>A folder files can be put into (not the Recycle Bin, search results, a server's share list or an error).</summary>
    static string? FolderShown(FilesView? f) =>
        f == null || f.IsBin || f.SearchMode || f.Location.Length == 0 || AddressBar.IsServer(f.Location) || f.Error != FolderError.None ? null : f.Location;

    /// <summary>Where a move would go, and why it cannot (null: it can).</summary>
    (string? Path, string? Problem) HeaviestDestination(HeaviestState h)
    {
        string? path = h.Picked ?? FolderShown(LastDualTab()?.FilesOther);
        if (path == null) return (null, LastDualTab() == null ? L.T("No two-pane Files tab is open") : L.T("The other pane does not show a folder to put them in"));
        return FolderWritable(path) switch
        {
            null => (path, L.T("Checking the folder…")),
            false => (path, L.T("This folder is not available for writing")),
            _ => (path, null),
        };
    }

    /// <summary>Whether files can be put into a folder; null while it is being asked off the render thread.</summary>
    bool? FolderWritable(string path)
    {
        bool known = destAccess.TryGetValue(path, out var c);
        if ((!known || time - c.At > 3) && destAsking.Add(path))
        {
            Task.Run(() =>
            {
                bool ok;
                try { ok = folderAccess?.CanAddFiles(path) ?? Directory.Exists(path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ok = false; }
                Later(() => { destAsking.Remove(path); destAccess[path] = (ok, time); });
            });
        }
        return known ? c.Ok : null;
    }

    /// <summary>The selected files that can be moved: not already on their way, still there.</summary>
    string[] HeaviestMovable(HeaviestState h)
    {
        string[] sel = Array.Empty<string>();
        OnFiles(h.Pane, h.View, () => sel = FilesSelectedPaths());
        return sel.Where(p => !h.View.Busy.Contains(p) && !h.View.Gone.Contains(p)).ToArray();
    }

    /// <summary>Queues the move. The source paths and the destination are fixed here: browsing on does not change them.</summary>
    bool HeaviestMove(HeaviestState h, string target)
    {
        var paths = HeaviestMovable(h);
        if (paths.Length == 0) { Toast(L.T("Select the items to copy or move first")); return false; }
        var go = paths.Where(p => !SamePath(AddressBar.Parent(p), target)).ToArray();
        if (go.Length == 0) { Toast(L.T("The selected files are already in that folder")); return false; }
        var op = EnqueueOp(OpKind.Move, go, target);
        // The pane that shows the destination selects the files when they arrive.
        if (LastDualTab() is { } dual) filesOps[op.Id] = dual;
        foreach (var p in go) { h.View.Busy.Add(p); h.View.Sel.Remove(p); }
        return true;
    }

    /// <summary>Opens the two-pane Files tab to pick the destination; the list waits with its selection.</summary>
    void HeaviestPickDestination(HeaviestState h)
    {
        var dual = LastDualTab();
        string? start = h.Picked ?? FolderShown(dual?.FilesOther);
        if (dual == null)
        {
            dual = NewFilesTab(h.ScopePath);
            On(dual, FilesToggleDual);   // the new pane is the active one
        }
        else
        {
            ShowTab(dual);
            // The pane to browse in is the destination, so it becomes the active one.
            On(dual, FilesSwitchSide);
        }
        if (start != null && !SamePath(dual.files!.Location, start)) On(dual, () => FilesGo(start));
        CloseHeaviest();
        heavy = null;
        heavyPick = h;
    }

    /// <summary>The bar of a Files tab while the destination is being picked.</summary>
    void DrawHeaviestPick(FilesView f, SKRect r)
    {
        var h = heavyPick!;
        if (!tabs.Contains(h.Pane)) { heavyPick = null; return; }
        P.Glass(r, 12, 1, Theme.Accent.A(0.6f));
        string? here = FolderShown(f);
        bool ok = here != null && FolderWritable(here) == true;
        int n = HeaviestMovable(h).Length;
        float x = r.Right - 8, y0 = r.Top + 6, y1 = r.Bottom - 6;
        bool Btn(string id, string label, bool primary, bool enabled)
        {
            float w = P.Measure(label, 12.5f) + 26;
            var b = new SKRect(x - w, y0, x, y1);
            x -= w + 8;
            return ui.Button(id, b, label, primary: primary, enabled: enabled);
        }
        if (Btn("hp-cancel", L.T("Cancel"), false, true)) { ShowHeaviest(h); return; }
        if (Btn("hp-back", L.T("Use it and return to the list"), false, ok)) { h.Picked = here; ShowHeaviest(h); return; }
        if (Btn("hp-move", L.P(n, "Move {0:N0} file here|Move {0:N0} files here"), true, ok && n > 0))
        {
            h.Picked = here;
            if (HeaviestMove(h, here!)) { heavyPick = null; tasksOpen = true; }
            return;
        }
        float tx = r.Left + 14;
        tx += P.Text(L.T("Destination:"), tx, r.MidY, 12.5f, Theme.Dim) + 8;
        float room = x - tx - 8;
        if (here == null) P.Text(P.Fit(L.T("Open a folder in the active pane"), room, 12.5f), tx, r.MidY, 12.5f, Theme.Warn);
        else
        {
            string why = ok || FolderWritable(here) == null ? "" : "  ·  " + L.T("This folder is not available for writing");
            float ww = why.Length > 0 ? P.Measure(why, 12) : 0;
            float pw = P.Text(FitStart(here, Math.Max(40, room - ww), 12.5f), tx, r.MidY, 12.5f, Theme.Text, true);
            if (why.Length > 0) P.Text(why, tx + pw, r.MidY, 12, Theme.Warn);
        }
    }

    // ---------- keyboard and menu ----------

    bool HeaviestKey(Keys k)
    {
        if (heavy is not { Closing: false } h) return false;
        if (k == Keys.Escape) { if (tasksOpen) tasksOpen = false; else CloseHeaviest(); return true; }
        OnFiles(h.Pane, h.View, () =>
        {
            switch (k)
            {
                case Keys.Space when !ctrl && !alt: ToggleQuickLook(); break;
                case Keys.Space when ctrl: if (h.View.Focus != null && !h.View.Sel.Remove(h.View.Focus)) h.View.Sel.Add(h.View.Focus); break;
                case Keys.A when ctrl: FilesSelectAll(); break;
                case Keys.C when ctrl && shift: FilesCopyPaths(); break;
                case Keys.C when ctrl: FilesToClipboard(cut: false); break;
                case Keys.Z when ctrl: Undo(); break;
                case Keys.Enter when !alt: if (FilesFocusItem() is { } it) FilesOpen(it); break;
                case Keys.Up: case Keys.Down: case Keys.Home: case Keys.End: case Keys.PageUp: case Keys.PageDown: FilesMoveFocus(k); break;
            }
        });
        return true;   // modal for the keyboard
    }

    void HeaviestMenu(FilesView f, float x, float y)
    {
        if (heavy is not { } h || !ReferenceEquals(h.View, f)) return;
        var paths = FilesSelectedPaths();
        if (paths.Length == 0) return;
        bool one = paths.Length == 1;
        string first = paths[0];
        var m = new MenuState { X = x, Y = y };
        void Add(string label, string key, Action run, bool enabled = true) => m.Items.Add(new MenuItem { Label = label, Shortcut = key, Run = run, Enabled = enabled });
        void In(Action a) => OnFiles(h.Pane, f, a);
        Add(L.T("Open"), "Enter", () => In(() => { if (FilesFocusItem() is { } it) FilesOpen(it); }), one);
        Add(L.T("Quick Look"), "Space", () => In(ToggleQuickLook), one);
        m.Items.Add(MenuItem.Line);
        Add(L.T("Show in Files"), "", () => HeaviestShowInFiles(first), one);
        Add(L.T("Show on the map"), "", () => HeaviestShowOnMap(h, first), one);
        m.Items.Add(MenuItem.Line);
        var (dest, problem) = HeaviestDestination(h);
        Add(L.T("Move to other pane"), "", () => HeaviestMove(h, dest!), dest != null && problem == null);
        Add(one ? L.T("Copy path") : L.T("Copy paths"), "Ctrl+Shift+C", () => In(FilesCopyPaths));
        menu = m;
    }

    void HeaviestShowInFiles(string path)
    {
        CloseHeaviest();
        ShowInFiles(path);
    }

    void HeaviestShowOnMap(HeaviestState h, string path)
    {
        if (h.Pane.ix?.Find(path) is not uint id) { Toast(L.F("\"{0}\" is not there any more", Path.GetFileName(path))); return; }
        CloseHeaviest();
        On(h.Pane, () => Reveal(id));
    }

    // ---------- drawing ----------

    void DrawHeaviest()
    {
        if (heavy == null) return;
        var h = heavy;
        var spr = ui.Sp("heaviest", 0, 380, 0.8f);
        spr.T = h.Closing ? 0 : 1;
        float t = spr.Step(dt);
        if (Math.Abs(spr.X - spr.T) > 0.002f || Math.Abs(spr.V) > 0.01f) Anim.Busy = true;
        if (h.Closing && (t < 0.02f || active != h.Pane) || !tabs.Contains(h.Pane)) { spr.Snap(0); heavy = null; return; }
        float a = Math.Clamp(t, 0, 1);
        P.Fill(new SKRect(0, 0, W, H), 0, new SKColor(0, 0, 0, (byte)(120 * a)));
        // Room is left under the card for notices (with their "Retry failed" and Undo buttons).
        float cw = Math.Clamp(W * 0.86f, Math.Min(W - 32, 640), 1700);
        float top = Math.Clamp(H * 0.06f, 16, 80), bottom = Math.Max(top + 340, Math.Min(H - 130, dockR.Top > 0 ? dockR.Top - 60 : H));
        var r = new SKRect(W / 2 - cw / 2, top + (1 - t) * 24, W / 2 + cw / 2, Math.Min(bottom, H - 16) + (1 - t) * 24);
        ui.Block(new SKRect(0, 0, W, H));
        P.Glow(r, 22, 40, 14, new SKColor(0, 0, 0, (byte)(160 * a)));
        P.Glass(r, 22, a);
        if (t < 0.5f || h.Closing) return;

        HeaviestTick(h);
        var v = h.View;
        // Files on their way: shown dimmed until the operation ends, and not moved twice.
        v.Busy.Clear();
        foreach (var op in Ops.Operations) if (!op.Finished && op.Kind == OpKind.Move) foreach (var s in op.Sources) v.Busy.Add(s);

        // The open task list sits over the card; nothing under it reacts to the pointer.
        bool enabled = ui.Enabled;
        if (tasksOpen && tasksR.Contains(mx, my)) ui.Enabled = false;
        OnFiles(h.Pane, v, () => DrawHeaviestCard(h, r));
        ui.Enabled = enabled;
        if (dragOver) { DropTargetPath = null; h.Pane.dropTarget = NoId; }
    }

    void DrawHeaviestCard(HeaviestState h, SKRect r)
    {
        var v = h.View;
        // Header: what is listed and how complete it is.
        float x = r.Left + 22, y = r.Top + 30;
        if (ui.Button("hv-close", new SKRect(r.Right - 54, r.Top + 14, r.Right - 16, r.Top + 46), "×", size: 18)) { CloseHeaviest(); return; }
        float titleW = P.Text(L.T("Heaviest files"), x, y - 2, 16, Theme.Text, true);
        bool rescan = h.Pane.scanning, updating = h.Pane.pendingScans.Count > 0 || h.Pane.readingDirty || h.Pane.dirtyFolders.Count > 0;
        long seen = Interlocked.Read(ref h.Pane.scanItems);
        string state = rescan ? L.P((int)Math.Min(int.MaxValue, seen), "Scanning… {0:N0} item so far|Scanning… {0:N0} items so far") + (h.Pane.ix == null ? "" : "  ·  " + (h.Pane.ix.Partial ? L.T("partial list") : L.T("showing the previous scan")))
                     : h.Pane.ix is { Partial: true } ? L.T("partial, the scan was stopped")
                     : updating || h.Building && v.Items.Count == 0 ? L.T("Updating…")
                     : h.More ? L.F("The {0:N0} largest are shown", v.Items.Count) : L.P(v.Items.Count, "{0:N0} file|{0:N0} files");
        P.Text(P.Fit(state, r.Right - 70 - (x + titleW + 16), 12), x + titleW + 16, y - 1, 12, rescan || updating ? Theme.AccentHot : Theme.Dim);
        if (rescan || updating || h.Building) Working();
        P.Text(FitStart(h.ScopePath, r.Width - 110, 11.5f), x, y + 17, 11.5f, Theme.Dim);

        var body = new SKRect(r.Left + 16, r.Top + 66, r.Right - 16, r.Bottom - 94);
        float pw = body.Width > 620 ? Math.Clamp(body.Width * 0.34f, 240, 460) : 0;
        var list = new SKRect(body.Left, body.Top, body.Right - (pw > 0 ? pw + 10 : 0), body.Bottom);
        v.EmptyText = h.Pane.ix == null ? h.Pane.scanError ?? L.T("The list appears when the scan is finished")
                    : h.ScopeGone ? L.T("This folder doesn't exist (it may have been moved or deleted)")
                    : h.Building ? L.T("Loading…") : L.T("No files here");
        if (v.Dirty) FilesRebuild();
        DrawFilesList(v, list, ui.Enabled);
        if (heavy == null || h.Closing) return;
        if (pw > 0) DrawFilesPreview(v, new SKRect(list.Right + 10, body.Top, body.Right, body.Bottom));
        if (heavy == null || h.Closing) return;

        DrawHeaviestFooter(h, new SKRect(r.Left + 22, body.Bottom + 8, r.Right - 16, r.Bottom - 10));
    }

    /// <summary>What is selected, the full destination, and the buttons; the shared task indicator at the right.</summary>
    void DrawHeaviestFooter(HeaviestState h, SKRect r)
    {
        var v = h.View;
        var items = FilesSelectedItems().ToList();
        var (dest, problem) = HeaviestDestination(h);
        float row1 = r.Top + 14;
        string what = items.Count == 0 ? L.T("Select files to move") : L.P(items.Count, "{0:N0} item selected|{0:N0} items selected") + "  ·  " + Theme.Bytes((ulong)items.Sum(i => i.Size));
        float left = DrawTasksIndicator(new SKRect(r.Left, r.Top, r.Right, r.Top + 28));
        float x = r.Left;
        x += P.Text(what, x, row1, 12, items.Count > 0 ? Theme.Text : Theme.Dim, items.Count > 0) + 18;
        // The whole path is shown before anything runs; cut at its start only when the window is too narrow.
        x += P.Text(L.T("Destination:"), x, row1, 12, Theme.Dim) + 6;
        string why = problem == null ? "" : (dest == null ? "" : "  ·  ") + problem;
        float ww = why.Length > 0 ? P.Measure(why, 12) : 0;
        if (dest != null)
        {
            string shown = FitStart(dest, Math.Max(40, left - x - ww - 8), 12);
            float tw = P.Text(shown, x, row1, 12, Theme.Text, true);
            if (shown != dest && ui.Hot(new SKRect(x, r.Top, x + tw, r.Top + 28))) Tip(new SKRect(x, r.Top, x + tw, r.Top + 28), dest);
            x += tw;
        }
        if (why.Length > 0) P.Text(P.Fit(why, left - x - 4, 12), x, row1, 12, Theme.Warn);

        float bx = r.Left, y0 = r.Bottom - 36, y1 = r.Bottom - 4;
        bool Btn(string id, string label, bool primary, bool enabled)
        {
            float w = P.Measure(label, 12.5f) + 28;
            var b = new SKRect(bx, y0, bx + w, y1);
            bx += w + 8;
            return ui.Button(id, b, label, primary: primary, enabled: enabled);
        }
        bool canMove = dest != null && problem == null && items.Any(i => !v.Busy.Contains(i.Path) && !v.Gone.Contains(i.Path));
        bool ready = dest != null && problem == null;
        if (Btn("hv-move", L.T("Move to other pane"), ready, canMove)) HeaviestMove(h, dest!);
        if (Btn("hv-pick", ready ? L.T("Another destination…") : L.T("Choose the destination…"), !ready, true)) { HeaviestPickDestination(h); return; }
        if (Btn("hv-files", L.T("Show in Files"), false, items.Count == 1)) { HeaviestShowInFiles(items[0].Path); return; }
        if (Btn("hv-map", L.T("Show on the map"), false, items.Count == 1)) { HeaviestShowOnMap(h, items[0].Path); return; }
        string keys = L.T("Space Quick Look  ·  Ctrl / Shift select more  ·  Esc close");
        if (r.Right - bx > P.Measure(keys, 11) + 12) P.Text(keys, r.Right, (y0 + y1) / 2, 11, Theme.Dim.A(0.8f), false, 1);
    }

    // ---------- headless helpers (tests, screenshots) ----------

    public void OpenHeaviestForTest(string? folder = null) => Later(() => OpenHeaviest(folder != null && ix?.Find(folder) is uint id ? id : 0));
    public bool HeaviestOpen { get { lock (Sync) return heavy is { Closing: false }; } }
    public bool HeaviestPicking { get { lock (Sync) return heavyPick != null; } }
    public bool HeaviestBusy { get { lock (Sync) return heavy is not { } h || h.Building || h.Index != h.Pane.ix || h.Pane.ix != null && h.Version != h.Pane.ix.Version; } }
    /// <summary>The listed files as paths, in the order shown.</summary>
    public IReadOnlyList<string> HeaviestPaths { get { lock (Sync) return (heavy ?? heavyPick)?.View.Items.Select(i => i.Path).ToArray() ?? Array.Empty<string>(); } }
    public IReadOnlyList<string> HeaviestSelection { get { lock (Sync) return (heavy ?? heavyPick)?.View.Sel.ToArray() ?? Array.Empty<string>(); } }
    public bool HeaviestFocusGone { get { lock (Sync) return heavy?.View is { Focus: { } f } v && v.Gone.Contains(f); } }
    public (string? Path, string? Problem) HeaviestDestinationForTest { get { lock (Sync) return heavy == null ? (null, "closed") : HeaviestDestination(heavy); } }
    public void HeaviestSelectForTest(params string[] paths) => Later(() =>
    {
        if (heavy is not { } h) return;
        OnFiles(h.Pane, h.View, () =>
        {
            h.View.Sel.Clear();
            foreach (var p in paths) if (h.View.IndexOf(p) >= 0) { h.View.Sel.Add(p); h.View.Focus = h.View.Anchor = p; }
        });
    });
    public void HeaviestMoveForTest() => Later(() => { if (heavy is { } h && HeaviestDestination(h) is { Path: { } d, Problem: null }) HeaviestMove(h, d); });
    public void HeaviestPickForTest() => Later(() => { if (heavy is { } h) HeaviestPickDestination(h); });
    public void HeaviestPickedForTest(bool move) => Later(() =>
    {
        if (heavyPick is not { } h || FolderShown(active.files) is not { } here) return;
        h.Picked = here;
        if (move) { if (HeaviestMove(h, here)) heavyPick = null; } else ShowHeaviest(h);
    });
}
