// Explo, MIT License. See LICENSE.
// Tabs and split view. The tab strip's look (glass pills, a sliding accent, springs) follows Chop
//   (https://github.com/whostea/chop), StageDraw.cs. Copyright (c) 2026 whostea, MIT License.

using Explo.FileSystem;
using Explo.Animation;
using Explo.Rendering;
using SkiaSharp;

namespace Explo.UI;

/// <summary>
/// Every tab is a <see cref="Pane"/> with its own root, index, watcher, selection, search, camera and view.
/// The Stage's per-pane members read and write the current pane (<see cref="cur"/>); drawing a pane, running
/// a background result for it, or handling input in it all happen with that pane current. Split view shows
/// two tabs side by side; input goes to the side that was last pressed, scrolled or dropped on.
/// </summary>
public sealed partial class Stage
{
    readonly List<Pane> tabs = new();
    /// <summary>The pane the per-pane members refer to right now.</summary>
    Pane cur = null!;
    /// <summary>The pane that has the keyboard, the dock and the info panel.</summary>
    Pane active = null!;
    /// <summary>Split view: the two panes on screen, left and right; null when there is one.</summary>
    Pane? splitLeft, splitRight;
    float splitAt = 0.5f;
    bool draggingDivider;
    SKRect tabsR, dividerR;
    Pane? tabDrag; float tabGrab; bool tabMoved;
    Pane? dragTabHover; float dragTabSince;
    float nextTabSave;

    void InitPanes()
    {
        var first = new Pane { view = State.View };
        tabs.Add(first);
        cur = active = first;
        splitAt = (float)Math.Clamp(State.SplitAt, 0.2, 0.8);
    }

    /// <summary>Runs with another pane current.</summary>
    void On(Pane p, Action a)
    {
        var old = cur; var oldSide = filesCtx;
        cur = p;
        filesCtx = null;   // inside another pane, Files work goes to that pane's active side
        try { a(); }
        finally { cur = old; filesCtx = oldSide; }
    }

    /// <summary>Like <see cref="Later(Action)"/>, for work that belongs to one pane (dropped if the tab was closed).</summary>
    void Later(Pane p, Action a) => Later(() => { if (tabs.Contains(p)) On(p, a); });

    bool IsSplit => splitLeft != null && splitRight != null;

    IEnumerable<Pane> VisiblePanes()
    {
        if (IsSplit) { yield return splitLeft!; yield return splitRight!; }
        else yield return active;
    }

    /// <summary>The area of the current pane that the glass panels leave free.</summary>
    SKRect ViewArea => cur.Area.Width > 10 && cur.Area.Height > 10 ? cur.Area : new SKRect(0, 0, Math.Max(W, 10), Math.Max(H, 10));

    void LayoutPanes()
    {
        bool files = active.files != null;
        float right = W - (!files && infoOpen && active.ix != null ? InfoW + 32 : 16);
        var area = new SKRect(16, 106, Math.Max(17, right), Math.Max(107, H - (files ? 16 : 84)));
        foreach (var p in tabs) { p.Clip = SKRect.Empty; p.Area = SKRect.Empty; }
        if (IsSplit)
        {
            float div = area.Left + area.Width * splitAt;
            splitLeft!.Clip = new SKRect(0, 0, div, H);
            splitLeft.Area = new SKRect(area.Left, area.Top, div - 8, area.Bottom);
            splitRight!.Clip = new SKRect(div, 0, W, H);
            splitRight.Area = new SKRect(div + 8, area.Top, area.Right, area.Bottom);
            dividerR = new SKRect(div - 5, area.Top, div + 5, area.Bottom);
        }
        else
        {
            active.Clip = new SKRect(0, 0, W, H);
            active.Area = area;
            dividerR = SKRect.Empty;
        }
    }

    /// <summary>A press, wheel or drop inside the other side of the split gives that side the input.</summary>
    void PointAt(float x, float y)
    {
        if (!IsSplit || dialogs.Count > 0 || settingsOpen || menu != null || mode != Mode.None || draggingDivider) return;
        foreach (var p in VisiblePanes())
            if (p != active && p.Area.Contains(x, y) && !infoR.Contains(x, y)) { active = cur = p; return; }
    }

    /// <summary>Draws one pane into its own part of the window.</summary>
    void DrawPane(Pane p, bool interactive)
    {
        P.C.Save();
        P.C.ClipRect(p.Clip);
        if (p.files != null)
        {
            DrawFiles(p, interactive);
            DrawSplitAccent(p);
            P.C.Restore();
            return;
        }
        // A restored or new tab indexes its root once it is shown.
        if (ix == null && !scanning && scanError == null && scanRoot != null) Scan(scanRoot);
        if (firstFit && ix != null && W > 0) { FitTo(0, animate: false); firstFit = false; }
        if (view == ViewMode.Map)
        {
            DrawGrid();
            if (interactive) CanvasInput();
            UpdateCamera();
            DrawCanvas();
        }
        else ViewFrame(interactive);
        if (!p.Clip.Contains(mx, my)) { hoverDraw = hoverDirDraw = NoId; if (mode == Mode.None) hover = NoId; }
        DrawSplitAccent(p);
        P.C.Restore();
    }

    void DrawSplitAccent(Pane p)
    {
        if (IsSplit && p == active)
        {
            // The side with the keyboard gets a thin accent line along its top.
            var a = p.Area;
            var line = new SKRect(a.Left + 24, a.Top - 6, a.Right - 24, a.Top - 4);
            using var sh = SKShader.CreateLinearGradient(new SKPoint(line.Left, 0), new SKPoint(line.Right, 0),
                new[] { Theme.Accent.A(0), Theme.Accent.A(0.9f), Theme.AccentTo.A(0.9f), Theme.AccentTo.A(0) }, new[] { 0f, 0.2f, 0.8f, 1f }, SKShaderTileMode.Clamp);
            using var paint = new SKPaint { IsAntialias = true, Shader = sh };
            P.C.DrawRoundRect(line, 1, 1, paint);
        }
    }

    // ---------- tab operations ----------

    Pane NewTab(string root, bool show = true, int? viewMode = null, string? select = null)
    {
        var p = new Pane { view = viewMode ?? active.view, scanRoot = root, selectOnLoad = select };
        int at = tabs.IndexOf(active);
        tabs.Insert(at < 0 ? tabs.Count : at + 1, p);
        if (show) ShowTab(p);
        return p;
    }

    void ShowTab(Pane p)
    {
        if (!tabs.Contains(p)) return;
        if (IsSplit && p != splitLeft && p != splitRight)
        {
            if (active == splitLeft) splitLeft = p; else splitRight = p;
        }
        active = cur = p;
        p.shownAt = ++shownSeq;
        mode = Mode.None;
        searchFocus = false;
    }

    void CloseTab(Pane p)
    {
        if (tabs.Count <= 1 || !tabs.Contains(p)) return;
        int at = tabs.IndexOf(p);
        On(p, () =>
        {
            StopWatching();
            scanCts?.Cancel();
            searchCts?.Cancel();
            tmBmp?.Dispose(); tmBmp = null;
            preview?.Dispose(); preview = null;
        });
        FilesClose(p);
        if (p.heavy != null) FilesCloseSide(p.heavy.View);
        tabs.Remove(p);
        var next = tabs[Math.Min(at, tabs.Count - 1)];
        if (IsSplit && (p == splitLeft || p == splitRight))
        {
            var other = p == splitLeft ? splitRight! : splitLeft!;
            var fill = tabs.FirstOrDefault(t => t != other && t == next) ?? tabs.FirstOrDefault(t => t != other);
            if (fill == null) { splitLeft = splitRight = null; active = cur = other; return; }
            if (p == splitLeft) splitLeft = fill; else splitRight = fill;
            active = cur = p == active ? fill : active;
            return;
        }
        if (p == active) active = cur = next;
    }

    /// <summary>Split view: a new tab on this folder, shown on the side that doesn't have the input.</summary>
    void OpenOnOtherSide(string folder)
    {
        if (!IsSplit) return;
        var p = NewTab(folder, show: false);
        if (active == splitLeft) splitRight = p; else splitLeft = p;
    }

    void ToggleSplit()
    {
        if (IsSplit) { splitLeft = splitRight = null; return; }
        int at = tabs.IndexOf(active);
        var other = tabs.Count > 1 ? tabs[(at + 1) % tabs.Count] : NewTab(active.scanRoot ?? "", show: false, select: SelectedPathOf(active));
        splitLeft = active; splitRight = other;
    }

    void CycleTab(int step)
    {
        int at = tabs.IndexOf(active);
        ShowTab(tabs[((at + step) % tabs.Count + tabs.Count) % tabs.Count]);
    }

    static string? SelectedPathOf(Pane p) => p.ix != null && p.ix.IsAlive(p.selected) ? p.ix.PathOf(p.selected) : null;

    /// <summary>Keys for tabs: Ctrl+T duplicate, Ctrl+W close, Ctrl+Tab / Ctrl+Shift+Tab cycle, Ctrl+\ split.</summary>
    bool TabKey(Keys k)
    {
        if (!ctrl) return false;
        switch (k)
        {
            case Keys.T:
                if (active.files is { } af) NewFilesTab(af.IsBin ? ExploPaths.DefaultRoot : af.SearchMode ? af.SearchRoot : af.Location, select: af.Focus);
                else if (active.scanRoot != null) NewTab(active.scanRoot, select: SelectedPathOf(active));
                return true;
            case Keys.W: if (tabs.Count > 1) CloseTab(active); else Toast(L.T("This is the last tab")); return true;
            case Keys.Tab: CycleTab(shift ? -1 : 1); return true;
            case Keys.Backslash: ToggleSplit(); return true;
        }
        return false;
    }

    /// <summary>Keeps the workspace's saved tabs current (cheap; done about once a second and on exit).</summary>
    void SaveTabs()
    {
        State.Tabs = CurrentTabs();
        var saved = tabs.Where(Saveable).ToList();
        State.ActiveTab = Math.Max(0, saved.IndexOf(active));
        var other = IsSplit ? (active == splitLeft ? splitRight : splitLeft) : null;
        State.SplitTab = other != null ? saved.IndexOf(other) : -1;
        State.SplitAt = splitAt;
        if (active.scanRoot != null) State.Root = active.scanRoot;
    }

    /// <summary>
    /// First thing the window does: restores the saved tabs (each indexes its root when it is first shown), or,
    /// when a folder was given on the command line or nothing was saved, opens one tab on <paramref name="root"/>.
    /// </summary>
    public void Start(string root, bool restoreTabs)
    {
        var saved = restoreTabs ? State.Tabs.Where(Usable).ToList() : new();
        // Nothing saved (a first start): Files, as a file manager opens.
        if (saved.Count == 0) { if (restoreTabs) StartFiles(Directory.Exists(root) ? root : ExploPaths.DefaultRoot); else Scan(root); return; }
        RestoreTabs(saved, State.ActiveTab, State.SplitTab, State.SplitAt);
    }

    static bool Saveable(Pane p) => p.scanRoot != null || p.files != null;

    static bool Usable(Explo.Workspaces.TabState t) => t.Files
        ? t.Root == Explo.Shell.Places.RecycleBin || Directory.Exists(t.Root) || Explo.FileSystem.AddressBar.IsUnc(t.Root)
        : Directory.Exists(t.Root) || File.Exists(t.Root) && ArchiveFormats.IsBrowsable(t.Root);

    /// <summary>Starts with one Files tab (a first start, a new window).</summary>
    public void StartFiles(string folder)
    {
        var first = tabs.Count == 1 && tabs[0].files == null && tabs[0].scanRoot == null ? tabs[0] : null;
        var p = NewFilesTab(folder);
        if (first != null) tabs.Remove(first);
        active = cur = p;
    }

    // ---------- drawing ----------

    const float TabH = 30;

    void LayoutTabs()
    {
        float w = 0;
        foreach (var p in tabs) w += TabW(p) + 6;
        w += 2 * (TabH + 6);
        tabsR = new SKRect(16, 68, Math.Min(W - 16, 16 + w), 68 + TabH);
        ui.Block(tabsR);
        if (IsSplit) ui.Block(dividerR);
    }

    float TabW(Pane p) => Math.Clamp(P.Measure(p.Title, 12.5f, p == active) + 64, 110, 230);

    void DrawTabs()
    {
        float x = tabsR.Left;
        float y0 = tabsR.Top, y1 = tabsR.Bottom;
        // Dragging a tab: it follows the pointer, and the others make room where it would land.
        if (tabDrag != null)
        {
            if (!ui.Down) { if (!tabMoved && tabs.Contains(tabDrag)) ShowTab(tabDrag); tabDrag = null; }
            else
            {
                if (!tabMoved && Math.Abs(mx - (tabGrab + TabSlotX(tabDrag))) > 6) tabMoved = true;
                if (tabMoved)
                {
                    ui.Cursor = 3;
                    float left = mx - tabGrab, mid = left + TabW(tabDrag) / 2;
                    tabs.Remove(tabDrag);
                    int at = 0; float sx = tabsR.Left;
                    foreach (var t in tabs) { if (mid > sx + (TabW(t) + 6) / 2) at++; sx += TabW(t) + 6; }
                    tabs.Insert(Math.Min(at, tabs.Count), tabDrag);
                }
            }
        }
        Pane? close = null;
        foreach (var p in tabs)
        {
            float w = TabW(p);
            var spr = ui.Sp("tabx" + p.Id, x, 520, 0.9f);
            spr.T = x;
            float px = spr.Step(dt);
            if (Math.Abs(spr.X - spr.T) > 0.2f) Anim.Busy = true;
            if (tabDrag == p && tabMoved) px = mx - tabGrab;
            var r = new SKRect(px, y0, px + w, y1);
            bool hot = ui.Hot(r), on = p == active, shown = VisiblePanes().Contains(p);
            var cr = new SKRect(r.Right - 24, r.MidY - 9, r.Right - 6, r.MidY + 9);
            bool closeHot = tabs.Count > 1 && ui.Hot(cr);
            if (hot) { ui.Cursor = 1; ui.PointerOverUi = true; }
            if (hot && ui.Pressed && !closeHot) { tabDrag = p; tabGrab = mx - x; tabMoved = false; }
            if (hot && mPressed && tabs.Count > 1) close = p;
            if (closeHot && ui.Pressed) ui.Active = "tabclose" + p.Id;
            if (ui.Active == "tabclose" + p.Id && ui.Released && closeHot) close = p;

            float o = ui.Sp("tabon" + p.Id, on ? 1 : 0, 520, 0.85f).To(on ? 1 : 0, dt);
            P.Glass(r, 12, 1);
            // Active: the accent wash with a lit rim; shown in the other half of the split: a faint one.
            P.Highlight(r, 12, Math.Max(o, shown ? 0.4f : 0));
            if (o < 0.5f && hot) P.Fill(r, 12, Theme.CtlHot.A(0.35f));
            if (p.files != null) FolderGlyph(r.Left + 16, r.MidY, 7, Theme.Mix(FolderTint.A(0.75f), FolderTint, o));
            else ViewIcon(p.view, r.Left + 16, r.MidY, Theme.Mix(Theme.Dim, Theme.AccentHot, o));
            // Files dragged over a tab for a moment switch to it (to drop into another tab's folder).
            if (dragOver && r.Contains(mx, my) && p != active)
            {
                if (dragTabHover != p) { dragTabHover = p; dragTabSince = time; }
                else if (time - dragTabSince > 0.6f) { ShowTab(p); dragTabHover = null; }
                WakeIn(0.1f);
            }
            float tw = w - 64;
            P.Text(P.Fit(p.Title, tw, 12.5f, on), r.Left + 32, r.MidY, 12.5f, on ? Theme.Text : Theme.Mix(Theme.Dim, Theme.Text, hot ? 0.6f : 0.3f), on);
            if (p.scanning) { P.Circle(r.Right - 15, r.MidY, 3 + 1.2f * MathF.Sin(time * 6), Theme.Warn); WakeIn(1 / 20f); }
            else if (tabs.Count > 1 && (hot || on))
            {
                if (closeHot) P.Fill(cr, 9, Theme.CtlHot);
                var xc = closeHot ? Theme.Text : Theme.Dim;
                P.Line(cr.MidX - 3.5f, cr.MidY - 3.5f, cr.MidX + 3.5f, cr.MidY + 3.5f, xc, 1.4f);
                P.Line(cr.MidX + 3.5f, cr.MidY - 3.5f, cr.MidX - 3.5f, cr.MidY + 3.5f, xc, 1.4f);
            }
            x += w + 6;
        }
        if (close != null) { CloseTab(close); tabDrag = null; }

        // New tab (pick a folder) and split view.
        var nb = new SKRect(x, y0, x + TabH, y1);
        if (ui.Button("tab+", nb, "+", size: 16))
            NewFilesTab(active.files is { IsBin: false, SearchMode: false } af ? af.Location : active.scanRoot is { } sr && Directory.Exists(sr) ? sr : ExploPaths.DefaultRoot);
        x += TabH + 6;
        var sb = new SKRect(x, y0, x + TabH, y1);
        if (ui.Button("split", sb, "", on: IsSplit)) ToggleSplit();
        var ic = IsSplit ? Theme.OnAccent : ui.Hot(sb) ? Theme.Text : Theme.Dim;
        P.Stroke(new SKRect(sb.MidX - 7, sb.MidY - 6, sb.MidX + 7, sb.MidY + 6), 2, ic, 1.4f);
        P.Line(sb.MidX, sb.MidY - 6, sb.MidX, sb.MidY + 6, ic, 1.4f);
        if (ui.Hot(sb)) Tip(sb, IsSplit ? L.T("Close split view  Ctrl+\\") : L.T("Split view  Ctrl+\\"));
        else if (ui.Hot(nb)) Tip(nb, L.T("New Files tab  (Ctrl+T duplicates)"));
    }

    float TabSlotX(Pane p)
    {
        float x = tabsR.Left;
        foreach (var t in tabs) { if (t == p) return x; x += TabW(t) + 6; }
        return x;
    }

    (SKRect At, string Text)? tip;

    /// <summary>Shows a tooltip by a control; it is drawn after the lists and panels, which would otherwise cover it.</summary>
    void Tip(SKRect at, string text) => tip = (at, text);

    void DrawTip()
    {
        if (tip is not { } t) return;
        tip = null;
        P.NewLayer();
        var (at, text) = t;
        float tw = P.Measure(text, 11.5f) + 20;
        var tr = new SKRect(at.MidX - tw / 2, at.Bottom + 6, at.MidX + tw / 2, at.Bottom + 30);
        // Above the control when there is no room below it (the status bar), and never past a side of the window.
        if (tr.Bottom > H - 4) tr.Offset(0, at.Top - 6 - tr.Bottom);
        if (tr.Right > W - 8) tr.Offset(W - 8 - tr.Right, 0);
        if (tr.Left < 8) tr.Offset(8 - tr.Left, 0);
        P.Glass(tr, 12);
        P.Text(text, tr.MidX, tr.MidY, 11.5f, Theme.Text, false, 0);
    }

    /// <summary>The bar between the two sides; drag it to share the width differently.</summary>
    void DrawDivider()
    {
        if (!IsSplit) return;
        var r = dividerR;
        bool hot = ui.Enabled && r.Contains(mx, my);
        if (hot && ui.Pressed) draggingDivider = true;
        if (draggingDivider)
        {
            if (!ui.Down) draggingDivider = false;
            else
            {
                float right = W - (infoOpen && active.ix != null ? InfoW + 32 : 16);
                splitAt = Math.Clamp((mx - 16) / Math.Max(1, right - 16), 0.2f, 0.8f);
            }
        }
        if (hot || draggingDivider) ui.Cursor = 3;
        float g = ui.Sp("divider").To(hot || draggingDivider ? 1 : 0, dt);
        var bar = new SKRect(r.MidX - 1.5f - g, r.Top + 10, r.MidX + 1.5f + g, r.Bottom - 10);
        P.Fill(bar, 3, Theme.Mix(Theme.Line, Theme.Accent, g));
    }

    // ---------- public (window, shots, tests) ----------

    public int TabCount => tabs.Count;
    public int ActiveTabIndex => tabs.IndexOf(active);
    public bool SplitOn => IsSplit;
    public string? TabRoot(int i) => i >= 0 && i < tabs.Count ? tabs[i].scanRoot : null;
    /// <summary>Every pane on screen has its index.</summary>
    public bool AllReady => VisiblePanes().All(p => p.ix != null && !p.scanning);

    public void OpenTab(string root) => Later(() => NewTab(root));
    public void ShowTabAt(int i) => Later(() => { if (i >= 0 && i < tabs.Count) ShowTab(tabs[i]); });
    public void CloseTabAt(int i) => Later(() => { if (i >= 0 && i < tabs.Count) CloseTab(tabs[i]); });
    public void ToggleSplitView() => Later(ToggleSplit);
}
