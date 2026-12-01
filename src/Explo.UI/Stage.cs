// Explo, MIT License. See LICENSE.
// The frame loop, queued input and camera (zoom at cursor, eased log-zoom, pan inertia, fly-to) follow
//   Chop (https://github.com/whostea/chop), Stage.cs. Copyright (c) 2026 whostea, MIT License.
// Nested folder cards on one zoomable map follow UltraExplorer (https://github.com/So2K/UltraExplorer),
//   Controls/NestedCanvas.*. Copyright (c) 2026 UltraExplorer contributors, MIT License.

using System.Diagnostics;
using Explo.Animation;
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
/// children (laid out as a treemap by size), plus glass panels on top. Input arrives as queued events and
/// is consumed once per frame on the render thread, so all state lives on one thread.
/// </summary>
public sealed partial class Stage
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
    readonly PreviewService previews = new();
    public readonly WorkspaceState State;

    public Stage(IndexService indexer, IShellService shell, WorkspaceState state)
    {
        this.indexer = indexer; this.shell = shell; State = state;
    }

    // ---------- threading ----------

    public void Push(In e) { lock (queue) queue.Enqueue(e); Host?.Frame(); }

    /// <summary>Runs on the render thread at the start of the next frame.</summary>
    public void Later(Action a) { lock (later) later.Add(a); Host?.Frame(); }

    void RunLater()
    {
        Action[] run;
        lock (later) { if (later.Count == 0) return; run = later.ToArray(); later.Clear(); }
        foreach (var a in run)
            try { a(); } catch (Exception ex) { Toast(ex.Message); }
    }

    // ---------- index ----------

    StorageIndex? ix;
    Treemap? map;
    NameSearch? search;
    string? scanRoot, scanError;
    volatile bool scanning;
    long scanItems;
    CancellationTokenSource? scanCts;
    bool firstFit;

    public bool Ready => ix != null && !scanning;
    public StorageIndex? Index => ix;

    public void Scan(string root)
    {
        scanCts?.Cancel();
        var cts = scanCts = new CancellationTokenSource();
        scanRoot = root; scanning = true; scanError = null; scanItems = 0;
        State.Root = root;
        var progressSync = new SyncProgress(n => { Interlocked.Exchange(ref scanItems, n); Host?.Frame(); });
        Task.Run(async () =>
        {
            try
            {
                var index = await indexer.ScanAsync(root, progressSync, cts.Token, State.PreferNativeEngine);
                var s = new NameSearch(index);
                Later(() =>
                {
                    if (cts != scanCts) return;
                    ix = index; map = new Treemap(index); search = s; scanning = false;
                    selected = 0; hover = NoId; searchHits.Clear(); categories.Clear();
                    firstFit = true;
                    Toast($"{index.Count:N0} items in {index.Elapsed.TotalSeconds:0.00} s ({MethodName(index.Method)})");
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Later(() => { if (cts == scanCts) { scanning = false; scanError = ex.Message; } }); }
        });
    }

    /// <summary>Reports synchronously (Progress&lt;T&gt; would post to a context the render thread doesn't have).</summary>
    sealed class SyncProgress(Action<long> a) : IProgress<long> { public void Report(long v) => a(v); }

    static string MethodName(ScanMethod m) => m switch
    {
        ScanMethod.Mft => "NTFS MFT",
        ScanMethod.Walk => "native walk",
        ScanMethod.ManagedWalk => "managed walk",
        _ => "unknown",
    };

    // ---------- frame ----------

    public bool Frame(SKCanvas c, float w, float h, SKSurface? surface = null)
    {
        lock (Sync)
        {
            double now = clock.Elapsed.TotalSeconds;
            dt = FixedDt ?? (float)Math.Clamp(now - lastTime, 0.0005, 0.05); lastTime = now; time += dt;
            W = w; H = h;
            Anim.Busy = false;
            P.C = c; P.Surface = surface; ui.Dt = dt;
            ui.BeginFrame();

            RunLater();
            PumpInput();
            if (firstFit && W > 0) { FitTo(0, animate: false); firstFit = false; }

            c.Clear(Theme.Bg);
            DrawGrid();
            // Panels are laid out before the canvas takes the pointer, so a click on glass never reaches a card.
            LayoutPanels();
            CanvasInput();
            UpdateCamera();
            DrawCanvas();
            DrawPanels();
            DrawSettings();
            DrawToasts();
            ui.EndFrame();
            Host?.SetCursor(ui.Cursor);
            P.Surface = null;
            return Anim.Busy || scanning || queue.Count > 0 || toasts.Count > 0 || mode != Mode.None || searchBusy || previewBusy;
        }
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
                    case InKind.Wheel: mx = e.X; my = e.Y; wheel += e.DY; break;
                    case InKind.Key: OnKey(e.Key); break;
                    case InKind.Text: TypeText(e.Text); break;
                }
            }
        }
        ui.Mx = mx; ui.My = my; ui.Down = lmb; ui.Wheel = wheel;
    }

    void OnKey(Keys k)
    {
        if (settingsOpen)
        {
            if (k == Keys.Escape) settingsOpen = false;
            return;
        }
        if (searchFocus)
        {
            switch (k)
            {
                case Keys.Escape: if (query.Length > 0) SetQuery(""); else searchFocus = false; return;
                case Keys.Back: if (query.Length > 0) SetQuery(ctrl ? "" : query[..^1]); return;
                case Keys.Enter: if (searchResults.Count > 0) Reveal(searchResults[0]); return;
                case Keys.Down: if (searchResults.Count > 0) Reveal(searchResults[0]); return;
                // While typing, letters are text: only Ctrl shortcuts and function keys act.
                default: if (!ctrl && k is not (Keys.F5 or Keys.F11)) return; break;
            }
        }
        switch (k)
        {
            case Keys.F when ctrl: searchFocus = true; break;
            case Keys.Slash: searchFocus = true; break;
            case Keys.F: if (ix != null) FitTo(selected, true); break;
            case Keys.Home: if (ix != null) { selected = 0; FitTo(0, true); } break;
            case Keys.Back: if (ix != null && selected != 0) { selected = ix.Parent[selected]; FitTo(selected, true); } break;
            case Keys.Enter: if (ix != null) Activate(selected); break;
            case Keys.O when ctrl: PickRoot(); break;
            case Keys.F5: if (scanRoot != null) Scan(scanRoot); break;
            case Keys.Comma when ctrl: settingsOpen = true; settingsTab = 0; break;
            case Keys.F1: settingsOpen = true; settingsTab = 1; break;
            case Keys.F11: Host?.ToggleFullscreen(); break;
            case Keys.Escape: if (query.Length > 0) SetQuery(""); break;
        }
    }

    void TypeText(string? s)
    {
        // Letters are shortcuts on the map; they become text only once the search box has focus (/, Ctrl+F or a click).
        if (string.IsNullOrEmpty(s) || settingsOpen || !searchFocus) return;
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
            if (string.Equals(ix.Name[i], name, StringComparison.OrdinalIgnoreCase)) { Reveal(i); selected = i; return; }
    });

    public void TypeForShot(string text) => Later(() => { searchFocus = true; SetQuery(text); });

    public void ScrollAboutForShot(float px) => Later(() => aboutScrollTarget = px);

    // ---------- toasts ----------

    readonly List<(string text, float t)> toasts = new();
    public void Toast(string s) { toasts.Add((s, 0)); if (toasts.Count > 4) toasts.RemoveAt(0); }
}
