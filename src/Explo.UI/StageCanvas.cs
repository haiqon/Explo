// Explo, MIT License. See LICENSE.
// Camera and canvas mechanics follow Chop (https://github.com/whostea/chop), Stage.cs (UpdateCamera,
//   Zoom, pan inertia). Copyright (c) 2026 whostea, MIT License.

using Explo.Analytics;
using Explo.Animation;
using Explo.Rendering;
using Explo.StorageEngine;
using Explo.Visualization;
using SkiaSharp;

namespace Explo.UI;

public sealed partial class Stage
{
    const uint NoId = uint.MaxValue;
    static readonly Box World = new(0, 0, 1600, 1000);
    const int MaxCards = 6000;

    // Camera: world point at the screen's top-left, zoom in pixels per world unit.
    ref double camX => ref cur.camX;
    ref double camY => ref cur.camY;
    ref double z => ref cur.z;
    ref double tgtZ => ref cur.tgtZ;
    ref double anchorX => ref cur.anchorX;
    ref double anchorY => ref cur.anchorY;
    ref float anchorSx => ref cur.anchorSx;
    ref float anchorSy => ref cur.anchorSy;
    ref bool fly => ref cur.fly;
    ref double flyX => ref cur.flyX;
    ref double flyY => ref cur.flyY;
    ref float velX => ref cur.velX;
    ref float velY => ref cur.velY;

    enum Mode { None, Press, Pan, Marquee, Node }
    Mode mode; int panButton; float downX, downY, panX, panY;

    ref uint hover => ref cur.hover;
    ref uint hoverDraw => ref cur.hoverDraw;
    ref uint hoverDirDraw => ref cur.hoverDirDraw;
    ref uint pressedOn => ref cur.pressedOn;
    int cardsDrawn;
    readonly Spring hoverFade = new(0, 600, 1);

    float Sx(double wx) => (float)((wx - camX) * z);
    float Sy(double wy) => (float)((wy - camY) * z);
    double Wx(float sx) => camX + sx / z;
    double Wy(float sy) => camY + sy / z;
    SKRect ToScreen(Box b) => new(Sx(b.X), Sy(b.Y), Sx(b.X + b.W), Sy(b.Y + b.H));

    /// <summary>Children of a folder sit inside it below a header; proportions are constant so every level looks alike.</summary>
    static Box Inner(Box b)
    {
        float m = Math.Min(b.W, b.H);
        float pad = m * 0.014f, hdr = m * 0.07f;
        return b.Inset(pad, hdr, pad, pad);
    }

    // ---------- camera ----------

    void UpdateCamera()
    {
        if (fly)
        {
            z = Math.Exp(Anim.To(Math.Log(z), Math.Log(tgtZ), 8, dt, 1e-4));
            camX = Anim.To(camX, flyX, 8, dt, 0.2 / z);
            camY = Anim.To(camY, flyY, 8, dt, 0.2 / z);
            // While zooming, aim the camera so the target box centre stays where it is heading.
            if (Math.Abs(Math.Log(z / tgtZ)) < 1e-3 && Math.Abs(camX - flyX) * z < 0.5 && Math.Abs(camY - flyY) * z < 0.5)
            { fly = false; z = tgtZ; camX = flyX; camY = flyY; }
            return;
        }
        // Zoom eases towards its target while keeping the point under the cursor fixed.
        if (Math.Abs(Math.Log(z / tgtZ)) > 1e-4)
        {
            z = Math.Exp(Anim.To(Math.Log(z), Math.Log(tgtZ), 20, dt, 1e-5));
            camX = anchorX - anchorSx / z;
            camY = anchorY - anchorSy / z;
        }
        else z = tgtZ;
        // Inertia after a pan.
        if (mode != Mode.Pan && State.InertialPan && (Math.Abs(velX) > 2 || Math.Abs(velY) > 2))
        {
            camX -= velX * dt / z; camY -= velY * dt / z;
            float k = MathF.Exp(-7 * dt);
            velX *= k; velY *= k;
            Anim.Busy = true;
        }
    }

    void Zoom(float steps, float atX, float atY)
    {
        fly = false;
        anchorSx = atX; anchorX = Wx(atX);
        anchorSy = atY; anchorY = Wy(atY);
        tgtZ = Math.Clamp(tgtZ * Math.Pow(1.25, steps), 0.05, 1e9);
    }

    /// <summary>The world box of a node: the layout of each ancestor, from the root down.</summary>
    Box BoxOf(uint id)
    {
        if (ix == null || map == null || id == 0) return World;
        var chain = new Stack<uint>();
        for (uint i = id; i != 0; i = ix.Parent[i]) chain.Push(i);
        var b = World; uint parent = 0;
        while (chain.Count > 0)
        {
            uint next = chain.Pop();
            var items = map.Layout(parent, Inner(b));
            var found = Array.FindIndex(items, it => it.id == next);
            if (found < 0) return b; // too small to have a box (beyond the layout cap): stop at its ancestor
            b = items[found].b; parent = next;
        }
        return b;
    }


    void MapFitTo(uint id, bool animate)
    {
        var b = BoxOf(id);
        var v = ViewArea;
        if (v.Width < 10 || v.Height < 10) v = new SKRect(0, 0, Math.Max(W, 10), Math.Max(H, 10));
        double nz = Math.Min(v.Width / (b.W * 1.06), v.Height / (b.H * 1.06));
        double nx = b.X + b.W / 2 - (v.MidX) / nz, ny = b.Y + b.H / 2 - (v.MidY) / nz;
        velX = velY = 0;
        if (!animate) { z = tgtZ = nz; camX = nx; camY = ny; fly = false; return; }
        tgtZ = nz; flyX = nx; flyY = ny; fly = true;
    }

    // ---------- input ----------

    /// <summary>
    /// Pointer on the map (Chop's canvas rules): left-drag on an item drags it (move/copy, also out of the
    /// window), left-drag on the root's open space draws a selection box, right/middle-drag (or Alt+left) pans,
    /// a right click without moving opens the menu.
    /// </summary>
    void CanvasInput()
    {
        bool overUi = ui.PointerOverUi;
        if (wheel != 0 && !overUi) { Zoom(wheel, mx, my); }

        switch (mode)
        {
            case Mode.None:
                if (overUi) break;
                if (ui.Pressed)
                {
                    downX = panX = mx; downY = panY = my; velX = velY = 0; fly = false;
                    pressedOn = hover;
                    if (searchFocus && query.Length == 0) searchFocus = false;
                    if (alt) { mode = Mode.Pan; panButton = 0; }
                    else mode = Mode.Press;
                }
                else if (rPressed || mPressed)
                {
                    mode = Mode.Pan; panButton = rPressed ? 1 : 2; panX = downX = mx; panY = downY = my; velX = velY = 0; fly = false;
                    rMoved = false; pressedOn = hover;
                }
                break;
            case Mode.Press:
                if (Math.Abs(mx - downX) + Math.Abs(my - downY) > 6)
                {
                    if (ix != null && pressedOn != NoId && pressedOn != 0)
                    {
                        if (!sel.Contains(pressedOn)) Select(pressedOn);
                        mode = Mode.None;
                        if (InArchive) Toast(L.T("Items in an archive can't be dragged out yet: use right-click › Extract to…"));
                        else Host?.StartDrag(SelectedPaths());
                    }
                    else { mode = Mode.Marquee; marqueeBase = ctrl ? new HashSet<uint>(sel) : new HashSet<uint>(); }
                }
                else if (ui.Released)
                {
                    mode = Mode.None;
                    if (pressedOn != NoId && ix != null)
                    {
                        if (clicks >= 2) Activate(pressedOn);
                        else Click(pressedOn);
                    }
                }
                break;
            case Mode.Marquee:
                {
                    var r = new SKRect(Math.Min(downX, mx), Math.Min(downY, my), Math.Max(downX, mx), Math.Max(downY, my));
                    var next = new HashSet<uint>(marqueeBase);
                    foreach (var (id, s) in drawn) if (id != 0 && r.Contains(s)) next.Add(id);
                    sel.Clear(); foreach (var i in next) sel.Add(i);
                    if (sel.Count > 0 && !sel.Contains(selected)) { selected = sel.First(); previewFor = NoId; }
                    if (!lmb) { mode = Mode.None; if (sel.Count == 0) Select(0); }
                }
                break;
            case Mode.Pan:
                {
                    float dx = mx - panX, dy = my - panY;
                    if (Math.Abs(mx - downX) + Math.Abs(my - downY) > 4) rMoved = true;
                    camX -= dx / z; camY -= dy / z;
                    if (dt > 0) { velX = velX * 0.7f + dx / dt * 0.3f; velY = velY * 0.7f + dy / dt * 0.3f; }
                    panX = mx; panY = my;
                    bool up = panButton == 0 ? !lmb : panButton == 1 ? rReleased : mReleased;
                    if (up)
                    {
                        mode = Mode.None;
                        if (panButton == 1 && !rMoved) { velX = velY = 0; OpenMenuAt(mx, my, pressedOn); }
                    }
                    else if (rMoved) ui.Cursor = 3;
                }
                break;
        }
    }

    bool rMoved;
    HashSet<uint> marqueeBase = new();
    /// <summary>Cards drawn last frame with their screen rects (for the selection box).</summary>
    List<(uint id, SKRect r)> drawn => cur.drawn;

    /// <summary>Double-click / Enter: fly into a folder, open a file.</summary>
    void Activate(uint id)
    {
        if (ix == null) return;
        Select(id);
        if (ix.IsDir(id)) FitTo(id, true);
        else OpenFile(ix.PathOf(id));
    }

    void Reveal(uint id)
    {
        if (ix == null) return;
        Select(id);
        FitTo(ix.IsDir(id) || id == 0 ? id : ix.Parent[id], true);
    }

    // ---------- drawing ----------

    void DrawGrid()
    {
        // Dot grid that scales with the camera, Chop's node-editor feel. Step snaps to powers of 4.
        double step = 40;
        double px = step * z;
        while (px < 18) { step *= 4; px = step * z; }
        while (px > 72) { step /= 4; px = step * z; }
        float a = (float)Math.Clamp((px - 18) / 30, 0, 1);
        double x0 = Math.Floor(camX / step) * step, y0 = Math.Floor(camY / step) * step;
        var col = Theme.GridMajor.A(0.5f + 0.5f * a);
        P.DotGrid(new SKRect(0, 0, W, H), (float)px, Sx(x0), Sy(y0), 1.1f, col);
    }

    void DrawCanvas()
    {
        if (ix == null || map == null)
        {
            DrawEmpty();
            return;
        }
        hoverDraw = NoId; hoverDirDraw = NoId; cardsDrawn = 0;
        drawn.Clear();
        DrawNode(0, World, 0);
        bool blocked = ui.PointerOverUi || !ui.Enabled;
        if (mode == Mode.None) hover = blocked ? NoId : hoverDraw;
        if (dragOver) { dropTarget = hoverDirDraw; DropTargetPath = dropTarget != NoId ? ix.PathOf(dropTarget) : null; }
    }

    /// <param name="limit">Cards may be drawn while fewer than this many are: a folder's children share what is left of
    /// it by their area, so one folder of 30,000 folders (WinSxS) cannot leave its larger siblings blank.</param>
    void DrawNode(uint id, Box b, int depth, int limit = MaxCards)
    {
        var raw = ToScreen(b);
        var clip = cur.Clip;
        if (!snapshotting && cur.shredHide.Contains(id)) return;   // the delete animation plays in its place
        var s = snapshotting ? raw : Flip(id, raw);
        if (s.Right < clip.Left || s.Bottom < clip.Top || s.Left > clip.Right || s.Top > clip.Bottom) return;
        if (s.Width < 1.2f || s.Height < 1.2f) return;
        var ix = this.ix!;
        bool dir = ix.IsDir(id);
        // What is big enough on screen to carry its name is always a card: there are only so many of those.
        if (cardsDrawn >= limit && (s.Width < 54 || s.Height < 22))
        {
            // Over the card budget: the rest are plain tiles in their colour (no labels, no children), so a
            // dense folder never shows holes where its later siblings would be.
            if (cardsDrawn++ >= MaxCards * 4) return;
            var quick = dir ? Theme.Mix(Theme.Card, new SKColor(36, 40, 50), Math.Min(1, depth * 0.12f))
                            : Theme.Mix(new SKColor(30, 33, 41), State.ColorByType ? Theme.Hues[CategoryHue(ix.Name[id])] : new SKColor(90, 100, 120), 0.42f);
            P.Fill(s, 0, quick);
            if (dir && Math.Min(s.Width, s.Height) > 6) P.Stroke(s, 0, new SKColor(255, 255, 255, 22), 1);
            if (s.Contains(mx, my) && clip.Contains(mx, my)) { hoverDraw = id; if (dir) hoverDirDraw = id; }
            return;
        }
        cardsDrawn++;
        bool under = s.Contains(mx, my) && clip.Contains(mx, my);
        if (under) { hoverDraw = id; if (ix.IsDir(id)) hoverDirDraw = id; }
        drawn.Add((id, s));

        float m = Math.Min(s.Width, s.Height);
        float rad = Math.Clamp(m * 0.05f, 0, 12);
        // A picture for the delete animation leaves out what only marks the item on screen.
        bool isHover = !snapshotting && id == hover, isSel = !snapshotting && sel.Contains(id), isHit = !snapshotting && searchHits.Contains(id);
        bool isDrop = !snapshotting && dragOver && id == dropTarget;
        bool dimmed = searchHits.Count > 0 && !isHit && !dir || cutIds.Contains(id);

        SKColor fill;
        if (dir) fill = Theme.Mix(Theme.Card, new SKColor(36, 40, 50), Math.Min(1, depth * 0.12f));
        else
        {
            var hue = State.ColorByType ? Theme.Hues[CategoryHue(ix.Name[id])] : new SKColor(90, 100, 120);
            fill = Theme.Mix(new SKColor(30, 33, 41), hue, 0.42f);
        }
        if (dimmed) fill = fill.A(0.35f);
        if (isHover) fill = Theme.Mix(fill, SKColors.White, 0.07f);
        if (isDrop) fill = Theme.Mix(fill, Theme.Ok, 0.18f);

        if (dir && depth <= 1 && m > 60) P.Glow(s, rad, 22, 6, new SKColor(0, 0, 0, 90));
        P.Fill(s, rad, fill);
        if (m > 6) P.Stroke(s, rad, isDrop ? Theme.Ok : isSel ? Theme.Accent : isHit ? Theme.Warn : new SKColor(255, 255, 255, (byte)(dir ? 22 : 14)), isSel || isHit || isDrop ? 2 : 1);
        if ((isSel || isDrop) && m > 20) P.Glow(s, rad, 14, 0, (isDrop ? Theme.Ok : Theme.Accent).A(0.35f));
        if (MarkFor(id) is { } mark) DrawMarkBadge(s, rad, mark);
        if (GitFor(id) is { } git) DrawGitBadge(s, git);

        if (dir)
        {
            var inner = Inner(b);
            float hdr = Sy(inner.Y) - raw.Top;
            if (hdr >= 11 && s.Width > 40)
            {
                float fs = Math.Clamp(hdr * 0.5f, 9, 15);
                float y = s.Top + hdr * 0.55f, x = s.Left + Math.Max(6, hdr * 0.35f);
                string size = Theme.Bytes(ix.Size[id]);
                float sw = P.Measure(size, fs * 0.9f);
                float avail = s.Width - (x - s.Left) * 2 - sw - 8;
                if (avail > 20)
                {
                    P.Text(P.Fit(id == 0 ? ix.RootPath : ix.Name[id], avail, fs, true), Math.Max(x, Math.Min(x, W)), y, fs, Theme.Text, true);
                    P.Text(size, s.Right - (x - s.Left), y, fs * 0.9f, Theme.Dim, false, 1);
                }
            }
            if (s.Width > 26 && s.Height > 26)
            {
                P.C.Save();
                P.ClipCard(s, rad);
                var kids = map!.Layout(id, inner);
                double area = 0;
                foreach (var (_, kb) in kids) area += (double)kb.W * kb.H;
                foreach (var (kid, kb) in kids)
                {
                    double a = (double)kb.W * kb.H;
                    int share = area > 0 ? (int)Math.Ceiling((limit - cardsDrawn) * a / area) : 0;
                    area -= a;
                    DrawNode(kid, kb, depth + 1, Math.Min(limit, cardsDrawn + Math.Max(1, share)));
                }
                P.C.Restore();
            }
        }
        else if (s.Width > 54 && s.Height > 22)
        {
            float fs = Math.Clamp(Math.Min(s.Height * 0.28f, s.Width * 0.09f), 9, 14);
            float x = s.Left + 8;
            var name = P.Fit(ix.Name[id], s.Width - 16, fs, false);
            if (s.Height > fs * 3.2f)
            {
                P.Text(name, x, s.Top + fs * 1.3f, fs, Theme.Text.A(dimmed ? 0.4f : 0.95f));
                P.Text(Theme.Bytes(ix.Size[id]), x, s.Top + fs * 2.7f, fs * 0.85f, Theme.Dim.A(dimmed ? 0.4f : 1));
            }
            else P.Text(name, x, s.MidY, fs, Theme.Text.A(dimmed ? 0.4f : 0.95f));
        }
    }

    static readonly string[] CategoryOrder = { "Images", "Video", "Audio", "Documents", "Archives", "Code", "Binaries", "3D", "Other" };
    static int CategoryHue(string name)
    {
        int i = Array.IndexOf(CategoryOrder, TypeStats.CategoryOf(name));
        return (i < 0 ? CategoryOrder.Length - 1 : i) % Theme.Hues.Length;
    }

    void DrawEmpty()
    {
        float cx = ViewArea.MidX, cy = ViewArea.MidY - 20;
        var r = new SKRect(cx - 220, cy - 90, cx + 220, cy + 90);
        P.Glass(r, 20);
        DrawLogo(cx, cy - 34, 40);
        if (scanning)
        {
            P.Text(L.F("Indexing {0}", P.Fit(scanRoot ?? "", 300, 13)), cx, cy + 22, 13, Theme.Text, true, 0);
            P.Text(L.P(Interlocked.Read(ref scanItems), "{0:N0} item|{0:N0} items"), cx, cy + 46, 12, Theme.Dim, false, 0);
            float t = time * 2.2f % 1;
            P.Fill(new SKRect(cx - 120, cy + 66, cx + 120, cy + 70), 2, Theme.Ctl);
            P.Fill(new SKRect(cx - 120 + 200 * t, cy + 66, cx - 80 + 200 * t, cy + 70), 2, Theme.Accent);
            WakeIn(1 / 30f);
            if (CanFastScan && ui.Button("fastscan0", new SKRect(cx - 130, r.Bottom + 14, cx + 130, r.Bottom + 48), L.T("Fast scan (administrator)"))) FastScan();
        }
        else if (scanError != null)
        {
            P.Text(L.T("Could not index this folder"), cx, cy + 22, 13, Theme.Warn, true, 0);
            P.Text(P.Fit(scanError, 400, 12), cx, cy + 46, 12, Theme.Dim, false, 0);
        }
        else
        {
            P.Text(L.T("Open a folder or drive to map it"), cx, cy + 22, 13, Theme.Text, true, 0);
            P.Text("Ctrl+O", cx, cy + 46, 12, Theme.Dim, false, 0);
        }
    }

    /// <summary>The Explo mark: nested rounded squares (folders inside folders) on an accent tile.</summary>
    void DrawLogo(float cx, float cy, float size) => P.Logo(cx, cy, size);
}
