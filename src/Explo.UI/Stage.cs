// Explo, MIT License. See LICENSE.
// The frame loop, queued input and camera (zoom at cursor, eased log-zoom, pan inertia, fly-to) follow
//   Chop (https://github.com/whostea/chop), Stage.cs. Copyright (c) 2026 whostea, MIT License.
// Nested folder cards on one zoomable map follow UltraExplorer (https://github.com/So2K/UltraExplorer),
//   Controls/NestedCanvas.*. Copyright (c) 2026 UltraExplorer contributors, MIT License.

using System.Diagnostics;
using Explo.Animation;
using Explo.FileSystem;
using Explo.Indexer;
using Explo.Preview;
using Explo.Rendering;
using Explo.Search;
using Explo.Shell;
using Explo.StorageEngine;
using Explo.Visualization;
using Explo.Workspaces;
using SkiaSharp;

namespace Explo.UI;

/// <summary>
/// The whole Explo window, drawn with Skia: a zoomable map where every folder is a card holding its
/// children (laid out as a treemap by size), plus glass panels, menus and dialogs on top. Input arrives as
/// queued events and is consumed once per frame on the render thread, so all state lives on one thread;
/// background work (scans, searches, file operations) hands results back through <see cref="Later"/>.
/// </summary>
public sealed partial class Stage : IDisposable
{
    public readonly object Sync = new();
    public IHost? Host;
    /// <summary>Fixed frame step for headless rendering (screenshots, tests). Null in the live window.</summary>
    public float? FixedDt;

    readonly Ui ui = new();
    Painter P => ui.P;
    readonly Queue<In> queue = new();
    readonly List<Action> later = new();
    readonly Stopwatch clock = Stopwatch.StartNew();
    double lastTime; float dt, W, H, time;

    readonly IndexService indexer;
    readonly IShellService shell;
    readonly IFileClipboard clipboard;
    readonly PreviewService previews = new();
    public readonly FileOperationQueue Ops;
    public readonly WorkspaceState State;

    readonly IChangeWatcherFactory watchers;

    /// <summary>The queue's questions router when the queue is shared by the windows of one Explo; null when this Stage owns its queue.</summary>
    readonly PromptRouter? opsRouter;
    readonly Action<FileOperation> opsChanged;

    /// <param name="sharedOps">
    /// The operation queue of the running Explo, shared by its windows: an operation started in one window runs on
    /// while another is used, and every window shows it. Null: a queue of this Stage's own (tests, shots).
    /// </param>
    public Stage(IndexService indexer, IShellService shell, WorkspaceState state, IFileClipboard? clipboard = null, ITrash? trash = null,
                 IChangeWatcherFactory? watchers = null, (FileOperationQueue Queue, PromptRouter Router)? sharedOps = null)
    {
        this.indexer = indexer; this.shell = shell; State = state;
        L.Use(state.Language);
        this.watchers = watchers ?? new DefaultChangeWatcherFactory();
        this.clipboard = clipboard ?? new InProcessClipboard();
        InitPanes();
        if (sharedOps is { } so) { Ops = so.Queue; opsRouter = so.Router; opsRouter.Add(this); }
        else Ops = new FileOperationQueue(trash, this);
        opsChanged = op => Later(() => OnOpChanged(op));
        Ops.Changed += opsChanged;
        // Copies taken out of archives for opening and previews are kept a day.
        Task.Run(() => { try { ArchiveCache.Clean(TimeSpan.FromDays(1)); } catch (IOException) { } catch (UnauthorizedAccessException) { } });
    }

    // ---------- threading ----------

    public void Push(In e) { lock (queue) queue.Enqueue(e); Host?.Frame(); }

    /// <summary>Runs on the render thread at the start of the next frame.</summary>
    public void Later(Action a) { lock (later) later.Add(a); Host?.Frame(); }

    float wake = float.PositiveInfinity;
    /// <summary>
    /// Seconds until the Stage needs its next frame for something timed (a notice that starts to fade, the caret's
    /// blink, a refresh that comes due, progress text); infinity when nothing is due. The window sleeps until then
    /// when <see cref="Frame"/> returns false.
    /// </summary>
    public float NextWake { get; private set; } = float.PositiveInfinity;
    /// <summary>Asks for a frame in <paramref name="seconds"/> (the earliest request of a frame wins).</summary>
    void WakeIn(float seconds) { if (seconds < wake) wake = Math.Max(0.001f, seconds); }
    /// <summary>Something works in the background and shows its progress: a frame every tenth of a second.</summary>
    void Working() => WakeIn(0.1f);
    /// <summary>A timed job due at <paramref name="at"/> (Stage time).</summary>
    void WakeAt(float at) => WakeIn(at - time);

    void RunLater()
    {
        Action[] run;
        lock (later) { if (later.Count == 0) return; run = later.ToArray(); later.Clear(); }
        foreach (var a in run)
            try { a(); } catch (Exception ex) { Toast(ex.Message); }
    }

    // ---------- index ----------

    ref StorageIndex? ix => ref cur.ix;
    ref Treemap? map => ref cur.map;
    ref NameSearch? search => ref cur.search;
    ref string? scanRoot => ref cur.scanRoot;
    ref string? scanError => ref cur.scanError;
    ref bool scanning => ref cur.scanning;
    ref long scanItems => ref cur.scanItems;
    ref CancellationTokenSource? scanCts => ref cur.scanCts;
    ref bool firstFit => ref cur.firstFit;

    public bool Ready => ix != null && !scanning;
    public string? ScanError => scanError;
    public StorageIndex? Index => ix;

    /// <summary>Scanning a drive with administrator rights; null when Explo has them already or the platform has no helper.</summary>
    public IAdminScan? AdminScan { get; init; } = PlatformServices.Get<IAdminScan>();

    /// <summary>The tab shows (or is reading) a drive that the fast scan could read, and this index is not from it.</summary>
    public bool CanFastScan
    {
        get
        {
            if (AdminScan == null || scanRoot == null || cur.isArchive || cur.adminScanning || !State.PreferNativeEngine) return false;
            if (!scanning && ix?.Method == ScanMethod.Mft) return false;
            if (cur.fastScanFor != scanRoot) { cur.fastScanFor = scanRoot; cur.fastScanOk = AdminScan.CanScan(scanRoot); }
            return cur.fastScanOk;
        }
    }

    /// <summary>
    /// Reads the drive with administrator rights (one UAC prompt). The map shown, or the scan under way, stays until
    /// the permission is given, so a "No" changes nothing.
    /// </summary>
    void FastScan()
    {
        if (!CanFastScan || scanRoot is not { } root || AdminScan is not { } helper) return;
        var pane = cur;
        var before = scanCts;
        pane.adminScanning = true;
        var cts = new CancellationTokenSource();
        bool started = false;
        var progress = new SyncProgress(n =>
        {
            if (!started)
            {
                started = true;
                Later(pane, () =>
                {
                    if (scanCts != before || scanRoot != root) { cts.Cancel(); return; }   // the tab went elsewhere meanwhile
                    scanCts?.Cancel(); scanCts = cts; scanning = true; scanError = null;
                });
            }
            Interlocked.Exchange(ref pane.scanItems, n); Host?.Frame();
        });
        Task.Run(() =>
        {
            try
            {
                var index = helper.Scan(root, progress, cts.Token);
                if (index == null) { Later(pane, () => { pane.adminScanning = false; Toast(L.T("Administrator permission was not given.")); }); return; }
                var s = new NameSearch(index);
                Later(pane, () =>
                {
                    pane.adminScanning = false;
                    if (scanRoot != root || scanCts != cts && scanCts != before) return;
                    scanCts?.Cancel(); scanCts = cts;
                    ShowIndex(index, s);
                });
            }
            catch (OperationCanceledException) { Later(pane, () => pane.adminScanning = false); }
            catch (Exception ex)
            {
                DiagLog.Write("admin", "fast scan failed: " + ex.Message);
                Later(pane, () =>
                {
                    pane.adminScanning = false;
                    Toast(ex.Message);
                    // The ordinary scan was stopped for this one: start it again.
                    if (scanCts == cts) Scan(root);
                });
            }
        });
    }

    public void FastScanForTest() => Later(FastScan);

    public void Scan(string root)
    {
        scanCts?.Cancel();
        var cts = scanCts = new CancellationTokenSource();
        bool other = ix == null || scanRoot != root;
        KeepChanged();
        scanRoot = root; scanning = true; scanError = null; scanItems = 0;
        // Nothing to keep on screen, or only part of a map: what the scan finds is shown as it goes.
        bool fresh = other || ix!.Partial;
        if (other) cur.snapshotAt = null;
        State.Root = root;
        bool archive = cur.isArchive = File.Exists(root) && ArchiveFormats.IsBrowsable(root);
        if (archive) StopWatching(); else StartWatching(root);
        var pane = cur;
        var progress = new SyncProgress(n => { Interlocked.Exchange(ref pane.scanItems, n); Host?.Frame(); });
        Task.Run(async () =>
        {
            try
            {
                // The last finished scan is shown at once, and the disk is read behind it.
                bool known = !fresh;
                if (other && !archive && State.KeepSnapshots && Maps.Load(root) is { } kept)
                {
                    var ks = new NameSearch(kept.Index);
                    known = true;
                    Later(pane, () => { if (cts == scanCts) ShowSnapshot(kept, ks); });
                }
                DateTime began = DateTime.UtcNow;
                int waiting = 0;
                Action<StorageIndex>? partial = known ? null : view =>
                {
                    if (Interlocked.Exchange(ref waiting, 1) != 0) return;   // the last one is not on screen yet
                    Later(pane, () => { Interlocked.Exchange(ref waiting, 0); if (cts == scanCts && scanning) ShowPartial(view); });
                };
                var index = archive ? await Task.Run(() => ArchiveIndex.Build(root, cts.Token), cts.Token)
                                    : await indexer.ScanAsync(root, progress, cts.Token, State.PreferNativeEngine, partial);
                var s = new NameSearch(index);
                Later(pane, () =>
                {
                    if (cts != scanCts) return;
                    ShowIndex(index, s, began);
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Later(pane, () =>
            {
                if (cts != scanCts) return;
                scanning = false; scanError = ex.Message;
                // A snapshot or a part of the map stays, marked as such.
                if (ix != null) Toast(L.F("Could not read {0}: {1}", root, ex.Message));
            }); }
        });
    }

    /// <summary>Stops the scan: what was found so far, or the snapshot, stays on screen and says so.</summary>
    void StopScan()
    {
        if (!scanning) return;
        scanCts?.Cancel(); scanCts = null;
        scanning = false;
        if (ix == null) scanError = L.T("The scan was stopped");
    }

    public void StopScanForTest() => Later(StopScan);

    /// <summary>For what would act on items that are not there any more, or call a folder empty that only was not read yet.</summary>
    bool MapUnfinished()
    {
        if (ix is not { Partial: true } && cur.snapshotAt == null) return false;
        Toast(L.T("The map is not complete yet: wait until the scan has finished."));
        return true;
    }

    IndexCache? maps;
    /// <summary>The kept scans. Tests give their own folder.</summary>
    public IndexCache Maps { get => maps ??= new IndexCache(ExploPaths.State); init => maps = value; }
    /// <summary>Smaller maps are read faster than a snapshot is worth.</summary>
    public int SnapshotMinItems { get; init; } = 20_000;

    /// <summary>When the snapshot on screen was taken; null when the map is from the disk (tests).</summary>
    public DateTime? SnapshotAt => cur.snapshotAt;

    void ShowSnapshot(CachedIndex kept, NameSearch s)
    {
        TakeIndex(kept.Index, s);
        cur.snapshotAt = kept.TakenUtc;
        // Folders known to have changed since are read first; the scan behind it checks the rest.
        foreach (var f in kept.Changed) MarkDirty(f);
    }

    /// <summary>What a running scan has found so far. One index takes every view, so ids, selection and camera stay.</summary>
    void ShowPartial(StorageIndex view)
    {
        if (ix is { Partial: true } shown && shown.RootPath == view.RootPath) PreserveView(() => shown.MergePartial(view));
        else if (ix == null || ix.RootPath != view.RootPath)
        {
            var first = StorageIndex.ForPartial(view.RootPath, view.Method);
            first.MergePartial(view);
            TakeIndex(first, new NameSearch(first));
        }
        categories.Clear();
    }

    /// <summary>A finished scan replaces the tab's index.</summary>
    void ShowIndex(StorageIndex index, NameSearch s, DateTime? began = null)
    {
        cur.snapshotAt = null;
        scanning = false;
        cur.sinceSaved.Clear();
        TakeIndex(index, s);
        SnapshotAfterScan(index);
        KeepMap(index, began ?? DateTime.UtcNow - index.Elapsed);
        Toast(L.P(index.Count, "{0:N0} item in {1:0.00} s ({2})|{0:N0} items in {1:0.00} s ({2})", index.Elapsed.TotalSeconds, MethodName(index.Method)));
    }

    Task? keeping;
    /// <summary>Waits until the last finished scan is written (the bench).</summary>
    public void FinishKeeping() => keeping?.Wait();

    /// <summary>Writes the finished scan for the next time this root is opened.</summary>
    void KeepMap(StorageIndex index, DateTime began)
    {
        if (!State.KeepSnapshots || index.Method == ScanMethod.Archive || index.LiveCount < SnapshotMinItems) return;
        var store = Maps;
        keeping = Task.Run(() =>
        {
            try { store.Save(index, began, index.Method == ScanMethod.Mft); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { DiagLog.Write("scan", "snapshot not kept: " + ex.Message); }
        });
    }

    /// <summary>The tab leaves its map: folders changed since the kept scan are noted beside it.</summary>
    void KeepChanged()
    {
        if (cur.sinceSaved.Count == 0 || ix == null || ix.Partial || !State.KeepSnapshots) return;
        Maps.SaveChanged(ix.RootPath, cur.sinceSaved);
        cur.sinceSaved.Clear();
    }

    void TakeIndex(StorageIndex index, NameSearch s)
    {
        // A rescan of the same root keeps what was selected, by path (ids are per index).
        var keep = ix != null && ix.RootPath == index.RootPath ? sel.Select(i => ix.PathOf(i)).ToArray() : Array.Empty<string>();
        ix = index; map = new Treemap(index); search = s; ResetViews();
        sel.Clear(); selected = 0; hover = NoId; searchHits.Clear(); categories.Clear(); pendingScans.Clear();
        foreach (var p in keep) if (index.Find(p) is uint id) { sel.Add(id); selected = id; }
        firstFit = keep.Length == 0;
        OnIndexReplaced();
        if (!index.Partial) FindRepos();
        if (cur.selectOnLoad is { } want && index.Find(want) is uint wid) { sel.Clear(); sel.Add(wid); selected = wid; firstFit = false; viewFresh = true; MapFitTo(index.IsDir(wid) ? wid : index.Parent[wid], animate: false); }
        if (!index.Partial) cur.selectOnLoad = null;
        if (cur.cameraOnLoad is { } cam) { camX = cam.x; camY = cam.y; z = tgtZ = cam.z; fly = false; firstFit = false; cur.cameraOnLoad = null; }
    }

    /// <summary>Reports synchronously (Progress&lt;T&gt; would post to a context the render thread doesn't have).</summary>
    sealed class SyncProgress(Action<long> a) : IProgress<long> { public void Report(long v) => a(v); }

    static string MethodName(ScanMethod m) => m switch
    {
        ScanMethod.Mft => "NTFS MFT",
        ScanMethod.Walk => L.T("native walk"),
        ScanMethod.ManagedWalk => L.T("managed walk"),
        ScanMethod.Archive => L.T("archive listing"),
        _ => L.T("unknown"),
    };

    // ---------- frame ----------

    public bool Frame(SKCanvas c, float w, float h, SKSurface? surface = null)
    {
        lock (Sync)
        {
            double now = clock.Elapsed.TotalSeconds;
            dt = FixedDt ?? (float)Math.Clamp(now - lastTime, 0.0005, 0.05); lastTime = now;
            // Time is the real clock: the window sleeps between frames when nothing moves, and timed things (a
            // notice's life, a caret blink, "refresh git 0.8 s after a change") must still come due. Shots and
            // tests step a fixed amount per frame.
            time = FixedDt != null ? time + dt : (float)now;
            wake = float.PositiveInfinity;
            W = w; H = h;
            Anim.Busy = false;
            P.C = c; P.Surface = surface; ui.Dt = dt; ui.Now = time;
            P.NewLayer();
            ui.BeginFrame();
            prof.Restart(); profAt = 0;

            cur = active;
            RunLater(); Mark("later");
            LayoutPanes();
            PumpInput();
            cur = active;
            LayoutPanes();
            // Every tab stays live, shown or not.
            foreach (var p in tabs.ToArray())
            {
                if (p.files != null) foreach (var side in p.FilesSides.ToArray()) OnFiles(p, side, FilesTick);
                else On(p, () => { WatchTick(); GitTick(); });
            }
            AutomationTick();
            if (time >= nextTabSave && !Secondary) { nextTabSave = time + 1; SaveTabs(); }
            Mark("input+watch");

            bool modal = dialogs.Count > 0 || settingsOpen || ql != null || heavy != null || dupes != null || cleanup != null || timeline != null || spacesOpen || reposCard != null || palette != null || autoCard != null || lab != null;
            c.Clear(Theme.Bg);
            // Everything below a dialog or the settings is drawn, but does not react.
            ui.Enabled = !modal && menu == null;
            LayoutPanels();
            ShredTick();
            foreach (var p in VisiblePanes().ToArray()) On(p, () => DrawPane(p, !modal && menu == null && p == active));
            DrawDivider();
            Mark("canvas");
            // The delete animation sits over the map and under the panels, cards and dialogs.
            DrawShreds(); Mark("shreds");
            DrawDragFeedback();
            P.NewLayer(); DrawPanels(); Mark("panels");
            DrawOps(); Mark("ops");
            DrawTip();
            // Notices sit with the operations panel, under the cards and dialogs: drawn last, they covered the
            // buttons along the bottom of the Duplicates and Automation cards.
            if (heavy == null) DrawToasts();
            if (heavy != null)
            {
                // Under Quick Look, which shows the files of this list.
                ui.Enabled = dialogs.Count == 0 && !settingsOpen && menu == null && ql == null && palette == null;
                P.NewLayer(); DrawHeaviest();
                if (heavy != null) { P.NewLayer(); DrawTasks(); DrawTip(); }
                P.NewLayer(); DrawToasts();
            }
            ui.Enabled = dialogs.Count == 0 && !settingsOpen && menu == null;
            P.NewLayer(); DrawQuickLook();
            P.NewLayer(); DrawDuplicates();
            P.NewLayer(); DrawCleanup();
            P.NewLayer(); DrawTimeline();
            P.NewLayer(); DrawSpaces();
            P.NewLayer(); DrawRepos();
            P.NewLayer(); DrawAutomation();
            P.NewLayer(); DrawLab();
            P.NewLayer(); DrawPalette();
            ui.Enabled = !modal;
            P.NewLayer(); DrawMenu();
            ui.Enabled = dialogs.Count == 0;
            P.NewLayer(); DrawSettings();
            ui.Enabled = true;
            P.NewLayer(); DrawDialogs();
            Mark("overlays");
            if (prof.Elapsed.TotalMilliseconds > SlowFrameMs) SlowFrame = $"{prof.Elapsed.TotalMilliseconds:0} ms: " + string.Join(", ", profParts);
            profParts.Clear();
            ui.EndFrame();
            Host?.SetCursor(ui.Cursor);
            P.Surface = null;
            // Work in the background shows progress ten times a second; its results wake the window anyway (Later).
            if (tabs.Any(p => p.scanning || p.searchBusy || p.previewBusy) || searchBusy || previewBusy || OpsActive) Working();
            WakeIn(ui.NextWake);
            NextWake = wake;
            // Every frame only while something moves. A card, menu, dialog or notice that just sits there costs nothing.
            return Anim.Busy || queue.Count > 0 || mode != Mode.None || dragOver;
        }
    }

    // ---------- frame profile ----------

    readonly Stopwatch prof = new();
    readonly List<string> profParts = new();
    double profAt;
    const double SlowFrameMs = 40;
    /// <summary>Where the time of the last slow frame went (diagnostics and QA).</summary>
    public string? SlowFrame { get; private set; }

    void Mark(string part)
    {
        double now = prof.Elapsed.TotalMilliseconds;
        if (now - profAt >= 1) profParts.Add($"{part} {now - profAt:0}");
        profAt = now;
    }

    // ---------- input ----------

    float mx = -1, my = -1, wheel;
    bool lmb, rPressed, rReleased, mPressed, mReleased, ctrl, shift, alt;
    int clicks;

    void PumpInput()
    {
        ui.Pressed = ui.Released = ui.Double = ui.RPressed = false;
        rPressed = rReleased = mPressed = mReleased = false;
        wheel = 0;
        bool edge = false;
        lock (queue)
        {
            while (queue.Count > 0)
            {
                var e = queue.Peek();
                // At most one button edge per frame, so a fast click is never lost between two frames.
                if ((e.Kind == InKind.Down || e.Kind == InKind.Up) && edge) break;
                queue.Dequeue();
                if (e.Kind != InKind.Text) { ctrl = e.Ctrl; shift = e.Shift; alt = e.Alt; }
                switch (e.Kind)
                {
                    case InKind.Move: mx = e.X; my = e.Y; break;
                    case InKind.Leave: mx = my = -1; break;
                    case InKind.Down:
                        PointAt(e.X, e.Y);
                        mx = e.X; my = e.Y; edge = true;
                        if (e.Button == 0) { lmb = true; ui.Pressed = true; ui.Double = e.Clicks >= 2; clicks = e.Clicks; }
                        else if (e.Button == 1) { rPressed = true; ui.RPressed = true; }
                        else mPressed = true;
                        break;
                    case InKind.Up:
                        mx = e.X; my = e.Y; edge = true;
                        if (e.Button == 0) { lmb = false; ui.Released = true; }
                        else if (e.Button == 1) rReleased = true;
                        else mReleased = true;
                        break;
                    case InKind.Wheel: PointAt(e.X, e.Y); mx = e.X; my = e.Y; wheel += e.DY; break;
                    case InKind.Key: OnKey(e.Key); break;
                    case InKind.Text: TypeText(e.Text); break;
                    case InKind.DragOver: PointAt(e.X, e.Y); mx = e.X; my = e.Y; OnDragOver(e); break;
                    case InKind.Drop: PointAt(e.X, e.Y); mx = e.X; my = e.Y; OnDrop(e); break;
                    case InKind.DragLeave: dragOver = false; dropTarget = NoId; DropTargetPath = null; break;
                }
            }
        }
        ui.Mx = mx; ui.My = my; ui.Down = lmb; ui.Wheel = wheel;
    }

    void OnKey(Keys k)
    {
        if (dialogs.Count > 0) { DialogKey(k); return; }
        if (menu != null) { MenuKey(k); return; }
        if (PaletteKey(k)) return;
        if (QuickLookKey(k)) return;
        if (HeaviestKey(k)) return;
        if (DupesKey(k)) return;
        if (CleanupKey(k)) return;
        if (TimelineKey(k)) return;
        if (SpacesKey(k)) return;
        if (ReposKey(k)) return;
        if (AutomationKey(k)) return;
        if (LabKey(k)) return;
        if (settingsOpen)
        {
            if (k == Keys.Escape) settingsOpen = false;
            return;
        }
        if (cur.files != null)
        {
            if (FilesKey(k)) return;
            if (TabKey(k)) return;
            switch (k)
            {
                case Keys.K when ctrl: OpenPalette(); break;
                case Keys.P when ctrl && shift: OpenPalette(); break;
                case Keys.B when ctrl: OpenSpaces(); break;
                case Keys.Comma when ctrl: settingsOpen = true; settingsTab = 0; break;
                case Keys.F1: settingsOpen = true; settingsTab = 1; break;
                case Keys.F11: Host?.ToggleFullscreen(); break;
            }
            return;
        }
        if (searchFocus)
        {
            if (SearchKey(k)) return;
            // While typing, letters are text: only Ctrl shortcuts and function keys act.
            if (!ctrl && k is not (Keys.F5 or Keys.F11)) return;
        }
        if (TabKey(k)) return;
        if (FileKey(k)) return;
        switch (k)
        {
            case Keys.F when ctrl: searchFocus = true; break;
            case Keys.Slash: searchFocus = true; break;
            case Keys.Space when !ctrl && !alt: ToggleQuickLook(); break;
            case Keys.F: if (ix != null) FitTo(selected, true); break;
            case Keys.Home: if (ix != null) { Select(0); FitTo(0, true); } break;
            case Keys.Back: if (ix != null && selected != 0) { Select(ix.Parent[selected]); FitTo(selected, true); } break;
            case Keys.O when ctrl: PickRoot(); break;
            case Keys.B when ctrl: OpenSpaces(); break;
            case Keys.K when ctrl: OpenPalette(); break;
            case Keys.P when ctrl && shift: OpenPalette(); break;
            case Keys.F5: if (scanRoot != null) Scan(scanRoot); break;
            case Keys.Comma when ctrl: settingsOpen = true; settingsTab = 0; break;
            case Keys.F1: settingsOpen = true; settingsTab = 1; break;
            case Keys.F11: Host?.ToggleFullscreen(); break;
            case >= Keys.D1 and <= Keys.D8 when !ctrl && !alt: SetView((ViewMode)(k - Keys.D1)); break;
            case Keys.Escape: if (query.Length > 0) SetQuery(""); else if (sel.Count > 1) Select(selected); break;
        }
    }

    void TypeText(string? s)
    {
        if (string.IsNullOrEmpty(s)) return;
        if (dialogs.Count > 0) { DialogText(s); return; }
        if (PaletteText(s)) return;
        if (heavy != null) return;
        if (cur.files != null && !settingsOpen && menu == null && ql == null) { FilesText(s); return; }
        // Letters are shortcuts on the map; they become text only once the search box has focus (/, Ctrl+F or a click).
        if (settingsOpen || menu != null || !searchFocus) return;
        if (query.Length == 0 && s == "/") return; // the key that opened the box
        var clean = new string(s.Where(ch => !char.IsControl(ch)).ToArray());
        if (clean.Length > 0) SetQuery(query + clean);
    }

    void PickRoot() => Host?.PickFolder(path => Later(() => Scan(path)));

    // ---------- headless helpers (screenshots, tests) ----------

    public void SelectByName(string name) => Later(() =>
    {
        if (ix == null) return;
        for (uint i = 0; i < ix.Count; i++)
            if (ix.IsAlive(i) && string.Equals(ix.Name[i], name, StringComparison.OrdinalIgnoreCase)) { Reveal(i); return; }
    });

    public void SelectAlsoForShot(string name) => Later(() =>
    {
        if (ix == null) return;
        for (uint i = 0; i < ix.Count; i++)
            if (ix.IsAlive(i) && string.Equals(ix.Name[i], name, StringComparison.OrdinalIgnoreCase)) { sel.Add(i); return; }
    });

    public void TypeForShot(string text) => Later(() => { searchFocus = true; SetQuery(text); });

    public void ScrollAboutForShot(float px) => Later(() => aboutScrollTarget = px);

    public void MenuForShot(float x, float y) => Later(() => OpenMenuAt(x, y, hover != NoId ? hover : selected));

    // ---------- toasts ----------

    sealed class ToastItem
    {
        public string Text = "";
        public float T, Born = -1;
        public string? ActionLabel;
        public Action? Action;
        public SKRect R;
    }

    readonly List<ToastItem> toasts = new();

    /// <summary>Notices on screen (tests).</summary>
    public int ToastCount { get { lock (Sync) return toasts.Count; } }

    public void Toast(string s, string? actionLabel = null, Action? action = null)
    {
        toasts.Add(new ToastItem { Text = s, ActionLabel = actionLabel, Action = action, Born = -1 });
        Host?.Frame();
        if (toasts.Count > 4) toasts.RemoveAt(0);
    }
}
