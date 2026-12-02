// Explo, MIT License. See LICENSE.
// The set of views and the view switcher's icons follow WarpTree (https://github.com/So2K/WarpTree),
//   src/app.cpp (App::ViewIcon, the toolbar's view buttons). Copyright (c) 2026 So2K, MIT License.

using Explo.Animation;
using Explo.Rendering;
using Explo.StorageEngine;
using SkiaSharp;

namespace Explo.UI;

/// <summary>The ways Explo can draw the same index.</summary>
public enum ViewMode { Map, Classic, Tiles, Bubbles, Sunburst, Flame, LTree, City }

/// <summary>
/// View modes other than the map. All of them read the same index, selection, hover, search hits, cut marks and
/// drop target, and share one navigation context: the folder in focus (<see cref="focus"/>), which every view
/// zooms to in its own way. <see cref="FitTo"/> sends "show this item" to whichever view is on.
/// </summary>
public sealed partial class Stage
{
    static readonly string[] ViewNames = { "Map", "Classic", "Tiles", "Bubbles", "Sunburst", "Flame graph", "Tree", "City" };
    ViewMode view => (ViewMode)Math.Clamp(cur.view, 0, ViewNames.Length - 1);

    /// <summary>The name of view <paramref name="i"/> in the interface language (<see cref="ViewNames"/> stays English).</summary>
    static string ViewTitle(int i) => i switch
    {
        0 => L.T("Map"),
        1 => L.T("Classic"),
        2 => L.T("Tiles"),
        3 => L.T("Bubbles"),
        4 => L.T("Sunburst"),
        5 => L.T("Flame graph"),
        6 => L.T("Tree"),
        7 => L.T("City"),
        _ => L.T(ViewNames[i]),
    };
    /// <summary>The view on screen (tests, shots).</summary>
    public ViewMode View => view;
    /// <summary>The folder the views are on.</summary>
    ref uint focus => ref cur.focus;
    ref bool viewFresh => ref cur.viewFresh;
    SKRect viewsR;

    public void SetView(ViewMode v)
    {
        if (v == view) return;
        cur.view = State.View = (int)v;
        mode = Mode.None; hover = NoId;
        viewFresh = true;
        Host?.Frame();
    }

    public void SetViewForShot(ViewMode v) => Later(() => SetView(v));

    /// <summary>The folder the views are on (tests).</summary>
    public string? FocusPath => ix != null && ix.IsAlive(focus) ? ix.PathOf(focus) : null;

    /// <summary>Shows an item: the map flies to it, the other views zoom to it their own way.</summary>
    void FitTo(uint id, bool animate)
    {
        if (view == ViewMode.Map) MapFitTo(id, animate);
        else ViewFocus(id, animate);
    }

    void ResetViews()
    {
        focus = 0;
        bubbles.Clear(); bCamS = bTS = 0;
        slices.Reset(0);
        graph.Reset(); GraphDrop();
        tmKey = null; tilesT = 1;
        cityFitted = false;
        viewFresh = true;
    }

    void ViewFocus(uint id, bool animate)
    {
        if (ix == null) return;
        if (!ix.IsAlive(id)) id = 0;
        uint folder = id == 0 || ix.IsDir(id) ? id : ix.Parent[id];
        switch (view)
        {
            case ViewMode.Classic:
            case ViewMode.Tiles: TilesGo(folder, animate); break;
            case ViewMode.Bubbles: BubblesFly(id, animate); break;
            case ViewMode.Sunburst:
            case ViewMode.Flame:
                slices.ZoomTo(ix, folder);
                if (!animate) { slices.V0 = slices.T0; slices.V1 = slices.T1; slices.Vd = slices.Td; }
                break;
            case ViewMode.LTree: LTreeFly(id, animate); break;
            case ViewMode.City: CityFly(id, animate); break;
        }
        focus = folder;
    }

    float DevScale => P.C.TotalMatrix.ScaleX <= 0 ? 1 : P.C.TotalMatrix.ScaleX;

    static SKColor Rgb(uint c, float a = 1) => new((byte)(c >> 16), (byte)(c >> 8), (byte)c, (byte)Math.Clamp(a * 255, 0, 255));
    static uint Rgb(SKColor c) => ((uint)c.Red << 16) | ((uint)c.Green << 8) | c.Blue;

    /// <summary>The colour of a file by its type (or the neutral colour when colouring by type is off).</summary>
    SKColor TypeColor(uint id)
    {
        if (!State.ColorByType || ix == null) return new SKColor(110, 120, 140);
        return Theme.Hues[CategoryHue(ix.Name[id])];
    }

    /// <summary>Dimmed by the search filter (a search is on and this file isn't a hit) or cut to the clipboard.</summary>
    bool Dimmed(uint id) => searchHits.Count > 0 && !searchHits.Contains(id) && ix != null && !ix.IsDir(id) || cutIds.Contains(id);

    // ---------- frame ----------

    void ViewFrame(bool interactive)
    {
        if (ix == null) { DrawEmpty(); return; }
        if (viewFresh && W > 0)
        {
            viewFresh = false;
            uint f = selected;
            if (!ix.IsAlive(f)) f = 0;
            ViewFocus(f, animate: false);
        }
        hoverDraw = NoId; hoverDirDraw = NoId;
        drawn.Clear(); labelRects.Clear();
        if (interactive) ViewInput();
        ViewAnimate();
        switch (view)
        {
            case ViewMode.Classic: DrawClassic(); break;
            case ViewMode.Tiles: DrawTiles(); break;
            case ViewMode.Bubbles: DrawBubbles(); break;
            case ViewMode.Sunburst: DrawSunburst(); break;
            case ViewMode.Flame: DrawFlame(); break;
            case ViewMode.LTree: DrawLTree(); break;
            case ViewMode.City: DrawCity(); break;
        }
        bool blocked = ui.PointerOverUi || !ui.Enabled;
        if (mode == Mode.None || mode == Mode.Press) hover = blocked ? NoId : hoverDraw;
        if (dragOver)
        {
            uint t = hoverDraw == NoId ? NoId : ix.IsDir(hoverDraw) ? hoverDraw : ix.Parent[hoverDraw];
            dropTarget = t; DropTargetPath = t != NoId ? ix.PathOf(t) : null;
        }
        if (hover != NoId && mode == Mode.None && !blocked && view is not (ViewMode.Classic or ViewMode.Tiles)) DrawHoverTip(hover);
    }

    void ViewAnimate()
    {
        bool moving = view switch
        {
            ViewMode.Classic or ViewMode.Tiles => TilesAnimate(),
            ViewMode.Bubbles => BubblesAnimate(),
            ViewMode.Sunburst or ViewMode.Flame => slices.Animate(dt),
            ViewMode.LTree => graph.Animate(dt),
            ViewMode.City => city.Animate(dt),
            _ => false,
        };
        if (moving) Anim.Busy = true;
    }

    /// <summary>Name and size of the item under the pointer, in a small glass pill next to it.</summary>
    void DrawHoverTip(uint id)
    {
        var ix = this.ix!;
        string name = id == 0 ? ix.RootPath : ix.Name[id];
        string size = Theme.Bytes(ix.Size[id]);
        float nw = Math.Min(320, P.Measure(name, 12.5f, true)), sw = P.Measure(size, 11.5f);
        var r = new SKRect(mx + 16, my + 18, mx + 16 + nw + sw + 48, my + 18 + 30);
        if (r.Right > W - 8) r.Offset(-(r.Width + 32), 0);
        if (r.Bottom > H - 8) r.Offset(0, -(r.Height + 40));
        P.Glass(r, 15);
        P.Circle(r.Left + 13, r.MidY, 3.5f, ix.IsDir(id) ? Theme.Accent : TypeColor(id));
        P.Text(P.Fit(name, nw, 12.5f, true), r.Left + 24, r.MidY, 12.5f, Theme.Text, true);
        P.Text(size, r.Right - 12, r.MidY, 11.5f, Theme.Dim, false, 1);
    }

    readonly List<SKRect> labelRects = new();

    /// <summary>Reserves room for a label; false when it would overlap one already drawn this frame.</summary>
    bool LabelRoom(float x, float cy, float w, float size, int align)
    {
        float l = align == 0 ? x - w / 2 : align > 0 ? x - w : x;
        var r = new SKRect(l - 2, cy - size * 0.7f, l + w + 2, cy + size * 0.7f);
        foreach (var o in labelRects) if (o.IntersectsWith(r)) return false;
        labelRects.Add(r);
        return true;
    }

    // ---------- input ----------

    /// <summary>
    /// Pointer in the views, the map's rules where they apply: click selects (Ctrl / Shift as on the map), double
    /// click opens (a folder becomes the focus), left-drag on an item starts a drag of the selection, left-drag on
    /// empty space and right/middle drag move the camera, a right click opens the menu, the wheel zooms.
    /// In the tree (a graph), left-drag on a node moves the node.
    /// In the city, left-drag orbits and right/middle drag pans.
    /// </summary>
    void ViewInput()
    {
        bool overUi = ui.PointerOverUi;
        if (wheel != 0 && !overUi) ViewWheel(wheel);
        switch (mode)
        {
            case Mode.None:
                if (overUi) break;
                if (ui.Pressed)
                {
                    downX = panX = mx; downY = panY = my;
                    pressedOn = hover;
                    if (searchFocus && query.Length == 0) searchFocus = false;
                    if (alt) { mode = Mode.Pan; panButton = 0; rMoved = true; }
                    else mode = Mode.Press;
                }
                else if (rPressed || mPressed)
                {
                    mode = Mode.Pan; panButton = rPressed ? 1 : 2; panX = downX = mx; panY = downY = my;
                    rMoved = false; pressedOn = hover;
                }
                break;
            case Mode.Press:
                if (Math.Abs(mx - downX) + Math.Abs(my - downY) > 6)
                {
                    // Tree: dragging a node moves it in the graph (Ctrl+drag still drags the file out).
                    if (view == ViewMode.LTree && !ctrl && GraphGrab(pressedOn)) { mode = Mode.Node; Anim.Busy = true; }
                    else if (view != ViewMode.City && pressedOn != NoId && pressedOn != 0)
                    {
                        if (!sel.Contains(pressedOn)) Select(pressedOn);
                        mode = Mode.None;
                        if (InArchive) Toast(L.T("Items in an archive can't be dragged out yet: use right-click › Extract to…"));
                        else Host?.StartDrag(SelectedPaths());
                    }
                    else
                    {
                        mode = Mode.Pan; panButton = 0; rMoved = true;
                        // The city turns round the point that was grabbed, not round the middle of the ground.
                        if (view == ViewMode.City) { city.Dragging = true; city.VelYaw = city.VelPitch = 0; city.SetPivot(downX, downY); }
                    }
                }
                else if (ui.Released)
                {
                    mode = Mode.None;
                    if (pressedOn != NoId)
                    {
                        if (clicks >= 2) ViewActivate(pressedOn);
                        else Click(pressedOn);
                    }
                }
                break;
            case Mode.Node:
                ui.Cursor = 3;
                if (!lmb) { GraphDrop(); mode = Mode.None; }
                break;
            case Mode.Pan:
                {
                    float dx = mx - panX, dy = my - panY;
                    if (Math.Abs(mx - downX) + Math.Abs(my - downY) > 4) rMoved = true;
                    if (dx != 0 || dy != 0) ViewPan(dx, dy, panButton);
                    panX = mx; panY = my;
                    bool up = panButton == 0 ? !lmb : panButton == 1 ? rReleased : mReleased;
                    if (up)
                    {
                        mode = Mode.None; if (city.Dragging) city.Release();
                        if (panButton == 1 && !rMoved) OpenMenuAt(mx, my, pressedOn);
                    }
                    else if (rMoved) ui.Cursor = 3;
                }
                break;
        }
    }

    void ViewActivate(uint id)
    {
        if (ix == null) return;
        Select(id);
        if (ix.IsDir(id)) ViewFocus(id, true);
        else OpenFile(ix.PathOf(id));
    }

    void ViewWheel(float steps)
    {
        var v = ViewArea;
        switch (view)
        {
            case ViewMode.Classic:
            case ViewMode.Tiles:
                if (view == ViewMode.Classic && classicListR.Contains(mx, my)) { classicScroll -= steps * 28 * 3; break; }
                StepFocus(steps);
                break;
            case ViewMode.Bubbles: BubblesZoomAt(Math.Pow(1.25, steps), mx, my); break;
            case ViewMode.Sunburst: StepFocus(steps); break;
            case ViewMode.Flame: slices.ZoomAt(Math.Pow(1.25, steps), Math.Clamp((mx - v.Left) / Math.Max(1, v.Width), 0, 1)); break;
            case ViewMode.LTree: graph.ZoomAt(Math.Pow(1.25, steps), mx - v.Left, my - v.Top, v.Width, v.Height); break;
            case ViewMode.City: city.ZoomAt(Math.Pow(0.8, steps), mx, my); break;
        }
    }

    /// <summary>Wheel in the views that zoom by folder: one level towards the pointer, or one level out.</summary>
    void StepFocus(float steps)
    {
        if (ix == null) return;
        uint cur = view is ViewMode.Sunburst ? (slices.Focus == NoId ? 0 : slices.Focus) : focus;
        if (steps > 0)
        {
            if (hover == NoId || hover == cur) return;
            // The child of the focus on the way to the item under the pointer.
            uint c = hover, next = NoId;
            for (; c != StorageIndex.NoParent && c != 0; c = ix.Parent[c]) { if (ix.Parent[c] == cur) { next = c; break; } }
            if (next == NoId || !ix.IsDir(next)) return;
            ViewFocus(next, true);
        }
        else if (cur != 0) ViewFocus(ix.Parent[cur], true);
    }

    void ViewPan(float dx, float dy, int button)
    {
        var v = ViewArea;
        switch (view)
        {
            case ViewMode.Bubbles: BubblesPan(dx, dy); break;
            case ViewMode.Flame: slices.Pan(dx / Math.Max(1, v.Width)); break;
            case ViewMode.LTree: graph.Pan(dx, dy); break;
            case ViewMode.City:
                if (button == 0 && !shift) city.Orbit(dx, dy, dt);
                else city.PanPx(dx, dy);
                break;
        }
    }

    // ---------- view switcher ----------

    const float ViewBtn = 34;

    void LayoutViewSwitcher()
    {
        float w = ViewNames.Length * ViewBtn + 12;
        // The header gives up room for the switcher when the window is narrow.
        if (headerR.Right + 8 + w > W - 16) headerR.Right = Math.Max(headerR.Left + 200, W - 16 - w - 8);
        viewsR = new SKRect(headerR.Right + 8, headerR.Top, headerR.Right + 8 + w, headerR.Bottom);
        ui.Block(viewsR);
    }

    void DrawViewSwitcher()
    {
        var r = viewsR;
        P.Glass(r, 16);
        float x0 = r.Left + 6;
        var pill = ui.Sp("viewpill", (int)view, 520, 0.8f);
        pill.T = (int)view;
        float px = x0 + pill.Step(dt) * ViewBtn;
        if (Math.Abs(pill.X - pill.T) > 0.001f) Anim.Busy = true;
        var pr = new SKRect(px + 2, r.Top + 6, px + ViewBtn - 2, r.Bottom - 6);
        // Same look as the active buttons: the accent gradient, a lit rim and a soft glow around it.
        P.Glow(pr, 10, 12, 0, Theme.Mix(Theme.Accent, Theme.AccentTo, 0.5f).A(0.28f));
        P.FillGradient(pr, 10, Theme.Accent, Theme.AccentTo, horizontal: true);
        P.Bevel(pr, 10, 1.2f);
        int hot = -1;
        for (int i = 0; i < ViewNames.Length; i++)
        {
            var b = new SKRect(x0 + i * ViewBtn, r.Top + 4, x0 + (i + 1) * ViewBtn, r.Bottom - 4);
            bool h = ui.Hot(b);
            if (h) { hot = i; ui.Cursor = 1; if (ui.Pressed) ui.Active = "view" + i; }
            if (ui.Active == "view" + i && ui.Released && h) SetView((ViewMode)i);
            float on = Math.Clamp(1 - Math.Abs(pill.X - i), 0, 1);
            var col = Theme.Mix(h ? Theme.Text : Theme.Dim, Theme.OnAccent, on);
            ViewIcon(i, b.MidX, b.MidY, col);
        }
        if (hot >= 0)
        {
            string tip = $"{ViewTitle(hot)}  {hot + 1}";
            float tw = P.Measure(tip, 11.5f) + 20;
            float cx = x0 + (hot + 0.5f) * ViewBtn;
            var tr = new SKRect(cx - tw / 2, r.Bottom + 6, cx + tw / 2, r.Bottom + 30);
            P.Glass(tr, 12);
            P.Text(tip, tr.MidX, tr.MidY, 11.5f, Theme.Text, false, 0);
        }
    }

    /// <summary>Small line icons, 14 px across, centred on (x, y); WarpTree's view icons plus one for the map.</summary>
    void ViewIcon(int v, float x, float y, SKColor col)
    {
        var c = P.C;
        using var f = new SKPaint { IsAntialias = true, Color = col, Style = SKPaintStyle.Fill };
        using var s = new SKPaint { IsAntialias = true, Color = col, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };
        SKRect R(float l, float t, float r, float b) => new(x + l, y + t, x + r, y + b);
        switch ((ViewMode)v)
        {
            case ViewMode.Map:          // folders inside folders
                s.StrokeWidth = 1.4f;
                c.DrawRoundRect(R(-7, -7, 7, 7), 2.5f, 2.5f, s);
                c.DrawRoundRect(R(-4, -1, 4.5f, 4.5f), 1.2f, 1.2f, f);
                c.DrawRect(R(-4, -4.5f, 4.5f, -3), f);
                break;
            case ViewMode.Classic:      // list + tiles
                for (int i = 0; i < 3; i++) c.DrawRect(R(-7, -5 + i * 4, -1, -4 + i * 4), f);
                c.DrawRect(R(1, -6, 7, 6), f);
                break;
            case ViewMode.Bubbles:
                s.StrokeWidth = 1.4f;
                c.DrawCircle(x, y, 7, s);
                c.DrawCircle(x - 2, y + 1, 3, f);
                c.DrawCircle(x + 3, y - 2, 1.8f, f);
                break;
            case ViewMode.Tiles:
                c.DrawRect(R(-7, -7, 1, 7), f);
                c.DrawRect(R(2, -7, 7, -1), f);
                c.DrawRect(R(2, 0, 7, 7), f);
                break;
            case ViewMode.Sunburst:
                s.StrokeWidth = 2.2f;
                c.DrawCircle(x, y, 6, s);
                c.DrawCircle(x, y, 2.5f, f);
                break;
            case ViewMode.Flame:
                c.DrawRect(R(-7, -7, 7, -4), f);
                c.DrawRect(R(-7, -2.5f, 2, 0.5f), f);
                c.DrawRect(R(-7, 2, -2, 5), f);
                break;
            case ViewMode.City:
                c.DrawRect(R(-7, -1, -3, 7), f);
                c.DrawRect(R(-2, -7, 2, 7), f);
                c.DrawRect(R(3, -3, 7, 7), f);
                break;
            case ViewMode.LTree:
                s.StrokeWidth = 1.6f; c.DrawLine(x, y + 7, x, y, s);
                s.StrokeWidth = 1.4f; c.DrawLine(x, y, x - 5, y - 6, s); c.DrawLine(x, y, x + 5, y - 6, s);
                c.DrawCircle(x + 5, y - 6, 1.8f, f); c.DrawCircle(x - 5, y - 6, 1.8f, f);
                break;
        }
    }
}
