// Explo, MIT License. See LICENSE.
// City follows WarpTree (https://github.com/So2K/WarpTree): src/city.cpp (the city, its camera and picking) and the
//   box shader in src/gfx.cpp (box lighting, contact shadow). Copyright (c) 2026 So2K, MIT License.
// WarpTree draws it on the GPU with a depth buffer; Explo draws the city as back-to-front triangles.
// The Tree view (a graph of links, GraphLayout) is Explo's own.

using Explo.Animation;
using Explo.Rendering;
using Explo.StorageEngine;
using Explo.Visualization;
using SkiaSharp;

namespace Explo.UI;

public sealed partial class Stage
{
    // ---------- tree (graph of links) ----------

    GraphLayout graph => cur.graph;
    int gDrag = -1;
    int gHoverIndex = -1;
    float gHoverSince;
    float[] gx = Array.Empty<float>(), gy = Array.Empty<float>(), gr = Array.Empty<float>();
    bool[] gLit = Array.Empty<bool>(), gOnSel = Array.Empty<bool>();

    void LTreeFly(uint id, bool animate)
    {
        if (ix == null) return;
        var v = ViewArea;
        graph.Ensure(ix, 0);
        if (!graph.Fitted) graph.FitAll(v.Width, v.Height, true);
        if (id == 0 || !graph.FlyTo(ix, id, v.Width, v.Height)) graph.FitAll(v.Width, v.Height, !animate);
        if (!animate) { graph.CamX = graph.TX; graph.CamY = graph.TY; graph.CamS = graph.TS; }
    }

    /// <summary>Tree view: folders and the biggest files as glowing nodes joined to their folder, laid out by a
    /// force simulation. Pointing at a node lights it, its links and its neighbours and sends pulses along them.</summary>
    void DrawLTree()
    {
        var ix = this.ix!;
        var v = ViewArea;
        graph.Ensure(ix, 0);
        if (!graph.Fitted) graph.FitAll(v.Width, v.Height, true);
        if (gDrag >= 0)
        {
            var (wx, wy) = graph.ToWorld(mx, my, v.MidX, v.MidY);
            graph.Drag(gDrag, wx, wy);
        }
        if (graph.Tick()) Anim.Busy = true;

        var nodes = graph.Nodes;
        int n = nodes.Count;
        if (gx.Length < n) { gx = new float[n * 2]; gy = new float[n * 2]; gr = new float[n * 2]; gLit = new bool[n * 2]; gOnSel = new bool[n * 2]; }
        float cx = v.MidX, cy = v.MidY;
        float s = (float)graph.CamS;
        for (int i = 0; i < n; i++)
        {
            var nd = nodes[i];
            (gx[i], gy[i]) = graph.ToScreen(nd.X, nd.Y, cx, cy);
            gr[i] = Math.Max(1.3f, nd.R * s);
            gLit[i] = false; gOnSel[i] = false;
        }

        // What is pointed at: the node, its folder and everything linked to it.
        int hi = hover == NoId ? -1 : graph.IndexOf(hover);
        if (hi != gHoverIndex) { gHoverIndex = hi; gHoverSince = time; }
        if (hi >= 0)
        {
            gLit[hi] = true;
            if (nodes[hi].Parent >= 0) gLit[nodes[hi].Parent] = true;
            for (int i = 0; i < n; i++) if (nodes[i].Parent == hi) gLit[i] = true;
        }
        for (int i = selected == NoId ? -1 : graph.IndexOf(selected); i >= 0; i = nodes[i].Parent) gOnSel[i] = true;
        float focusT = ui.Sp("graphFocus", 0, 260, 1).To(hi >= 0 ? 1 : 0, dt);
        bool pulsing = hi >= 0 && time - gHoverSince < 6;
        if (pulsing) Anim.Busy = true;

        P.C.Save();
        P.C.ClipRect(v);
        float margin = 60;
        bool On(int i) => gx[i] + gr[i] > v.Left - margin && gx[i] - gr[i] < v.Right + margin && gy[i] + gr[i] > v.Top - margin && gy[i] - gr[i] < v.Bottom + margin;

        // Links, added light on light so where many meet the web glows.
        using (var lp = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, BlendMode = SKBlendMode.Plus })
        {
            for (int i = 1; i < n; i++)
            {
                var nd = nodes[i];
                int p = nd.Parent;
                if (p < 0 || !On(i) && !On(p)) continue;
                bool lit = (i == hi || p == hi) && hi >= 0;
                bool onSel = gOnSel[i] && gOnSel[p];
                var c = BranchColor(nd.Branch);
                float w = Math.Clamp(gr[i] * 0.16f, 0.7f, 3.2f);
                float a = 0.36f * (1 - 0.82f * focusT);
                if (lit) { c = Theme.Mix(c, SKColors.White, 0.45f); a = 0.95f; w += 1.1f; }
                else if (onSel) { c = Theme.Mix(c, Theme.Accent, 0.7f); a = Math.Max(a, 0.7f); w += 0.6f; }
                lp.StrokeWidth = w; lp.Color = c.A(a);
                P.C.DrawLine(gx[p], gy[p], gx[i], gy[i], lp);
                if (lit && w > 1)
                {
                    lp.StrokeWidth = w * 4; lp.Color = c.A(0.10f);   // a soft glow around a lit link
                    P.C.DrawLine(gx[p], gy[p], gx[i], gy[i], lp);
                }
            }
        }

        // Pulses run out along the lit links, like signals between neurons.
        if (pulsing)
        {
            for (int i = 1; i < n; i++)
            {
                int p = nodes[i].Parent;
                if (p < 0 || !(i == hi || p == hi)) continue;
                for (int k = 0; k < 2; k++)
                {
                    float t = (time * 0.7f + ((nodes[i].Id * 2654435761u) >> 20) / 4096f + k * 0.5f) % 1f;
                    bool outward = p == hi;   // from the pointed node out to its neighbours
                    float a = outward ? t : 1 - t;
                    float px = gx[p] + (gx[i] - gx[p]) * a, py = gy[p] + (gy[i] - gy[p]) * a;
                    P.GlowDot(px, py, 7, SKColors.White, 0.55f * MathF.Sin(t * MathF.PI));
                    P.Circle(px, py, 1.6f, SKColors.White.A(0.9f * MathF.Sin(t * MathF.PI)));
                }
            }
        }

        // Nodes: folders as glowing hubs in their branch's colour, files as lit spheres in their type's colour.
        for (int i = 0; i < n; i++)
        {
            if (!On(i)) continue;
            var nd = nodes[i];
            float x = gx[i], y = gy[i], r = gr[i];
            bool lit = gLit[i];
            float a = lit || gOnSel[i] ? 1 : 1 - 0.78f * focusT;
            bool cut = cutIds.Contains(nd.Id), dim = Dimmed(nd.Id);
            if (cut || dim) a *= 0.4f;
            var col = i == 0 ? Theme.Accent : nd.Dir ? BranchColor(nd.Branch) : TypeColor(nd.Id);
            P.GlowDot(x, y, nd.Dir ? r * 3.4f + 8 : r * 2.8f + 5, col, (lit ? 0.7f : nd.Dir ? 0.45f : 0.38f) * a);
            if (nd.Dir)
            {
                P.Circle(x, y, r, Theme.Mix(col, Theme.Bg, 0.72f).A(a));
                P.C.DrawCircle(x, y, r, P.Stroker(Math.Clamp(r * 0.14f, 1f, 3.5f), col.A(0.95f * a)));
                P.Circle(x, y, Math.Max(1f, r * 0.34f), Theme.Mix(col, SKColors.White, 0.35f).A(a));
            }
            else if (r > 3) { if (a > 0.99f) P.Ball(x, y, r, col); else P.Circle(x, y, r, col.A(a)); }
            else P.Circle(x, y, r, col.A(a));
            if (nd.Id == selected || sel.Contains(nd.Id)) P.C.DrawCircle(x, y, r + 3, P.Stroker(2.2f, Theme.Accent));
            else if (i == hi) P.C.DrawCircle(x, y, r + 2.5f, P.Stroker(1.5f, SKColors.White.A(0.9f)));
            if (dragOver && nd.Id == dropTarget) P.C.DrawCircle(x, y, r + 3, P.Stroker(2.2f, Theme.Ok));
            if (drawn.Count < 4000) drawn.Add((nd.Id, new SKRect(x - r, y - r, x + r, y + r)));
        }

        // Names under the nodes: the big ones always, the rest as you zoom in; the pointed one and its neighbours on top.
        gLabelOrder.Clear();
        for (int i = 0; i < n; i++) if (On(i)) gLabelOrder.Add(i);
        gLabelOrder.Sort((a, b) => { int c = (gLit[b] ? 1 : 0) - (gLit[a] ? 1 : 0); return c != 0 ? c : gr[b].CompareTo(gr[a]); });
        int shown = 0;
        foreach (int i in gLabelOrder)
        {
            if (shown > 260) break;
            var nd = nodes[i];
            float r = gr[i];
            float vis = gLit[i] || gOnSel[i] ? 1 : Math.Clamp((r - 4.5f) / 5f, 0, 1) * (1 - 0.8f * focusT);
            if (vis < 0.05f) continue;
            string name = i == 0 ? ix.RootPath : ix.Name[nd.Id];
            float fs = i == 0 ? 13.5f : Math.Clamp(9.5f + r * 0.12f, 10, 14);
            var t = P.Fit(name, 190, fs, nd.Dir);
            float ty = gy[i] + r + fs * 0.9f + 2;
            if (t.Length < 2 || !LabelRoom(gx[i], ty, P.Measure(t, fs, nd.Dir), fs, 0)) continue;
            P.Text(t, gx[i] + 0.8f, ty + 0.8f, fs, new SKColor(0, 0, 0, (byte)(180 * vis)), nd.Dir, 0);
            P.Text(t, gx[i], ty, fs, (gLit[i] ? SKColors.White : Theme.Text).A(0.95f * vis), nd.Dir, 0);
            if ((gLit[i] || i == 0 || r > 14) && vis > 0.5f)
                P.Text(Theme.Bytes(ix.Size[nd.Id]), gx[i], ty + fs + 1, fs - 2, Theme.Dim.A(vis), false, 0);
            shown++;
        }
        P.C.Restore();

        if (v.Contains(mx, my) && gDrag < 0)
        {
            int h = graph.Hit(mx, my, cx, cy);
            if (h >= 0) { hoverDraw = nodes[h].Id; hoverDirDraw = ix.IsDir(hoverDraw) ? hoverDraw : ix.Parent[hoverDraw]; }
        }
        else if (gDrag >= 0) { hoverDraw = nodes[gDrag].Id; hoverDirDraw = ix.IsDir(hoverDraw) ? hoverDraw : ix.Parent[hoverDraw]; }
        P.Text(L.F("{0:N0} of {1:N0} items as nodes · folders coloured by top-level folder, files by type · drag a node, wheel zooms, double-click flies in", n, ix.Count),
               v.Left + 8, v.Bottom - 12, 11, Theme.Dim.A(0.8f));
    }

    readonly List<int> gLabelOrder = new();

    /// <summary>The colour of a top-level folder's branch (by its rank in size), for its folders and links.</summary>
    static SKColor BranchColor(int branch) =>
        branch < 0 ? new SKColor(200, 205, 230) : BranchHues[branch % BranchHues.Length];

    static readonly SKColor[] BranchHues =
    {
        new(120, 170, 255), new(190, 130, 255), new(90, 220, 200), new(255, 140, 190), new(255, 200, 110),
        new(140, 230, 130), new(110, 200, 255), new(255, 150, 110), new(210, 210, 120), new(160, 150, 255),
    };

    /// <summary>Starts moving a node of the graph with the pointer (Tree view); false when nothing is under it.</summary>
    bool GraphGrab(uint id)
    {
        int i = id == NoId ? -1 : graph.IndexOf(id);
        if (i < 0) return false;
        gDrag = i;
        return true;
    }

    void GraphDrop() { if (gDrag >= 0) graph.Release(gDrag); gDrag = -1; }

    // ---------- city ----------

    CityLayout city => cur.city;
    ref bool cityFitted => ref cur.cityFitted;
    SKPoint[] cityPos = Array.Empty<SKPoint>();
    SKColor[] cityCol = Array.Empty<SKColor>();
    /// <summary>How far the last frame filled the vertex buffer (the rest is already degenerate).</summary>
    int cityUsed;
    readonly SKPaint cityPaint = new() { IsAntialias = false };
    // Boxes drawn this frame: index and sort key (terraces level by level first, then buildings far to near),
    // in plain arrays so the sort compares numbers, not boxes.
    int[] visBox = Array.Empty<int>();
    double[] visKey = Array.Empty<double>();
    float[] visPx = Array.Empty<float>();
    int visCount;
    const int CityMaxBoxes = 30_000;
    readonly SKPoint[] cityCorners = new SKPoint[8];

    void EnsureCity()
    {
        var ix = this.ix!;
        if (city.IsCurrent(ix, 0)) return;
        city.Build(ix, 0, TileColor);
        if (!cityFitted) { city.ResetCamera(); city.Yaw = city.GYaw; city.Pitch = city.GPitch; city.Dist = city.GDist; city.Tx = city.GTx; city.Ty = city.GTy; city.Tz = city.GTz; cityFitted = true; }
    }

    void CityFly(uint id, bool animate)
    {
        if (ix == null) return;
        EnsureCity();
        city.FlyTo(ix, id);
        if (!animate) { city.Yaw = city.GYaw; city.Pitch = city.GPitch; city.Dist = city.GDist; city.Tx = city.GTx; city.Ty = city.GTy; city.Tz = city.GTz; }
    }

    void DrawCity()
    {
        var ix = this.ix!;
        var v = ViewArea;
        EnsureCity();
        city.Frame(v.Left, v.Top, v.Width, v.Height);
        P.C.Save();
        P.C.ClipRect(v);

        // Which boxes are big enough on screen to draw: the nearest and largest win when there are too many.
        double focal = v.Height / (2 * Math.Tan(CityLayout.Fov / 2));
        var boxes = city.Boxes;
        var all = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(boxes);
        if (visBox.Length < all.Length) { visBox = new int[all.Length]; visKey = new double[all.Length]; visPx = new float[all.Length]; }
        visCount = 0;
        for (int i = 0; i < all.Length; i++)
        {
            ref readonly var b = ref all[i];
            double cx = (b.X0 + b.X1) * 0.5, cy = (b.Y0 + b.Y1) * 0.5, cz = (b.Z0 + b.Z1) * 0.5;
            double d = city.Depth(cx, cy, cz);
            double size = Math.Max(Math.Max(b.X1 - b.X0, b.Y1 - b.Y0), b.Z1 - b.Z0);
            if (d + size < city.Near) continue;
            float px = (float)(size / Math.Max(d, city.Near) * focal);
            if (px < 1.2f) continue;
            if (!city.Project(cx, cy, cz, out var sx, out var sy)) { if (d > city.Near) continue; }
            else if (sx + px < v.Left || sx - px > v.Right || sy + px < v.Top || sy - px > v.Bottom) continue;
            visBox[visCount] = i;
            visPx[visCount] = -px;   // ascending sort = largest first
            visKey[visCount] = (b.Flags & 64) != 0 ? -1e15 + b.Z0 : -d;
            visCount++;
        }
        if (visCount > CityMaxBoxes)
        {
            // Keep the largest on screen: sort by size, then rebuild the keys of the kept ones.
            Array.Sort(visPx, visBox, 0, visCount);
            visCount = CityMaxBoxes;
            for (int k = 0; k < visCount; k++)
            {
                ref readonly var b = ref all[visBox[k]];
                visKey[k] = (b.Flags & 64) != 0 ? -1e15 + b.Z0 : -city.Depth((b.X0 + b.X1) * 0.5, (b.Y0 + b.Y1) * 0.5, (b.Z0 + b.Z1) * 0.5);
            }
        }
        Array.Sort(visKey, visBox, 0, visCount);

        // Ground under the city.
        DrawCityQuad(0, 0, 0, (float)CityLayout.World, 0, 0, (float)CityLayout.World, (float)CityLayout.World, 0, 0, (float)CityLayout.World, 0, new SKColor(22, 25, 31));

        // The vertex buffer is kept between frames; SKVertices takes whole arrays, so it grows in steps and the
        // part past this frame's triangles is filled with degenerate ones (nothing drawn) instead of copying.
        int need = visCount * 18;
        if (cityPos.Length < need)
        {
            int cap = (need / 6144 + 1) * 6144;
            Array.Resize(ref cityPos, cap); Array.Resize(ref cityCol, cap);
            cityUsed = cap;
        }
        int n = 0;
        var (ex, ey, ez) = city.Eye;
        const double Lx = -0.45, Ly = -0.30, Lz = 0.85;
        double ln = Math.Sqrt(Lx * Lx + Ly * Ly + Lz * Lz);
        float Shade(double nx, double ny, double nz) => (float)(0.40 + 0.70 * Math.Max(0, (nx * Lx + ny * Ly + nz * Lz) / ln));
        for (int vi = 0; vi < visCount; vi++)
        {
            ref readonly var b = ref all[visBox[vi]];
            SKColor col = Rgb(b.Color);
            bool terrace = (b.Flags & 64) != 0;
            if (!terrace && Dimmed(b.Node)) col = Theme.Mix(col, new SKColor(40, 44, 52), 0.75f);
            if (sel.Contains(b.Node)) col = Theme.Mix(col, Theme.Accent, 0.55f);
            else if (dragOver && b.Node == dropTarget) col = Theme.Mix(col, Theme.Ok, 0.5f);
            else if (b.Node == hover) col = Theme.Mix(col, SKColors.White, 0.25f);
            // Corners: the 8 of the box, projected; a box crossing the near plane is skipped.
            var pt = cityCorners;
            bool ok = true;
            for (int k = 0; k < 8 && ok; k++)
            {
                double x = (k & 1) == 0 ? b.X0 : b.X1, y = (k & 2) == 0 ? b.Y0 : b.Y1, z = (k & 4) == 0 ? b.Z0 : b.Z1;
                ok = city.Project(x, y, z, out var sx, out var sy);
                pt[k] = new SKPoint(sx, sy);
            }
            if (!ok) continue;
            void Quad(int a, int bq, int c, int d, float shade, bool wall)
            {
                var top = Mul(col, shade);
                var bottom = wall ? Mul(col, shade * 0.62f) : top;   // contact shadow at the foot of walls
                cityPos[n] = pt[a]; cityCol[n++] = wall ? bottom : top;
                cityPos[n] = pt[bq]; cityCol[n++] = wall ? bottom : top;
                cityPos[n] = pt[c]; cityCol[n++] = top;
                cityPos[n] = pt[a]; cityCol[n++] = wall ? bottom : top;
                cityPos[n] = pt[c]; cityCol[n++] = top;
                cityPos[n] = pt[d]; cityCol[n++] = top;
            }
            // Walls facing the eye (bottom corners first), then the roof.
            if (ex < b.X0) Quad(0, 2, 6, 4, Shade(-1, 0, 0), true);
            else if (ex > b.X1) Quad(1, 3, 7, 5, Shade(1, 0, 0), true);
            if (ey < b.Y0) Quad(0, 1, 5, 4, Shade(0, -1, 0), true);
            else if (ey > b.Y1) Quad(2, 3, 7, 6, Shade(0, 1, 0), true);
            if (ez > b.Z1) Quad(4, 5, 7, 6, Shade(0, 0, 1), false);
        }
        if (n > 0)
        {
            // Shrink what is handed over when this frame needs far less than the buffer holds.
            if (n < cityPos.Length / 4 && cityPos.Length > 6144)
            {
                int cap = (n / 6144 + 1) * 6144;
                Array.Resize(ref cityPos, cap); Array.Resize(ref cityCol, cap);
                cityUsed = Math.Min(cityUsed, cap);
            }
            if (cityUsed > n) { Array.Clear(cityPos, n, cityUsed - n); Array.Clear(cityCol, n, cityUsed - n); }
            cityUsed = n;
            using var verts = SKVertices.CreateCopy(SKVertexMode.Triangles, cityPos, null, cityCol);
            P.C.DrawVertices(verts, SKBlendMode.Dst, cityPaint);
        }
        // Edges of the selected and hovered roofs.
        void Roof(uint id, SKColor c, float w)
        {
            int bi = city.ExactBox(id);
            if (bi < 0) return;
            var b = boxes[bi];
            if (!city.Project(b.X0, b.Y0, b.Z1, out var x0, out var y0) || !city.Project(b.X1, b.Y0, b.Z1, out var x1, out var y1) ||
                !city.Project(b.X1, b.Y1, b.Z1, out var x2, out var y2) || !city.Project(b.X0, b.Y1, b.Z1, out var x3, out var y3)) return;
            var path = P.Scratch();
            path.MoveTo(x0, y0); path.LineTo(x1, y1); path.LineTo(x2, y2); path.LineTo(x3, y3); path.Close();
            var o = P.Stroker(w, c);
            o.StrokeJoin = SKStrokeJoin.Round;
            P.C.DrawPath(path, o);
            o.StrokeJoin = SKStrokeJoin.Miter;
        }
        foreach (var s in sel) Roof(s, Theme.Accent, 2);
        if (hover != NoId) Roof(hover, SKColors.White.A(0.8f), 1.4f);
        CityLabels(focal);
        P.C.Restore();

        if (mode == Mode.None && v.Contains(mx, my) && !ui.PointerOverUi)
        {
            int bi = city.Pick(mx, my);
            if (bi >= 0) { hoverDraw = boxes[bi].Node; hoverDirDraw = ix.IsDir(hoverDraw) ? hoverDraw : ix.Parent[hoverDraw]; }
        }
        else if (mode == Mode.Pan || mode == Mode.Press) hoverDraw = hover;
        P.Text(L.P(city.Boxes.Count, "{0:N0} box · {1:N0} drawn · left-drag orbits, right-drag pans, wheel zooms|{0:N0} boxes · {1:N0} drawn · left-drag orbits, right-drag pans, wheel zooms", visCount),
               v.Left + 8, v.Bottom - 12, 11, Theme.Dim.A(0.8f));
    }

    readonly List<(float px, float x, float y, uint node)> cityLabels = new();

    /// <summary>
    /// Names on the city: each folder's name and size over its district, biggest on screen first, where they don't
    /// overlap; the item under the pointer always gets its own tag.
    /// </summary>
    void CityLabels(double focal)
    {
        var ix = this.ix!;
        var v = ViewArea;
        var all = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(city.Boxes);
        cityLabels.Clear();
        for (int vi = 0; vi < visCount; vi++)
        {
            ref readonly var b = ref all[visBox[vi]];
            if ((b.Flags & 64) == 0 && !ix.IsDir(b.Node)) continue;
            if (b.Node == 0 || b.Node == hover) continue;
            double cx = (b.X0 + b.X1) * 0.5, cy = (b.Y0 + b.Y1) * 0.5, d = city.Depth(cx, cy, b.Z1);
            if (d <= city.Near) continue;
            float px = (float)(Math.Min(b.X1 - b.X0, b.Y1 - b.Y0) / d * focal);
            if (px < 64 || !city.Project(cx, cy, b.Z1, out var sx, out var sy) || !v.Contains(sx, sy)) continue;
            cityLabels.Add((px, sx, sy, b.Node));
        }
        cityLabels.Sort((a, b) => b.px.CompareTo(a.px));
        if (hover != NoId && ix.IsAlive(hover)) CityTag(hover);
        int shown = 0;
        foreach (var (px, x, y, node) in cityLabels)
        {
            if (shown >= 28) break;
            if (CityPill(node, x, y, Math.Min(px * 1.2f, 240), px > 120, false)) shown++;
        }
    }

    /// <summary>
    /// A district's name (and size when there is room) on a small pill of the panels' glass, so it reads over any
    /// colour of roof. False when it would overlap a label already placed.
    /// </summary>
    bool CityPill(uint node, float x, float y, float maxW, bool withSize, bool hot)
    {
        var ix = this.ix!;
        float fs = hot ? 12.5f : 11.5f, ss = fs - 1;
        string name = P.Fit(ix.Name[node], maxW, fs, true);
        if (name.Length < 2) return false;
        string size = withSize ? Theme.Bytes(ix.Size[node]) : "";
        float nw = P.Measure(name, fs, true), sw = size.Length > 0 ? P.Measure(size, ss) + 8 : 0;
        float w = nw + sw + 16, h = fs + 11;
        var v = ViewArea;
        x = Math.Clamp(x, v.Left + w / 2 + 4, v.Right - w / 2 - 4);
        var r = new SKRect(x - w / 2, y - h / 2, x + w / 2, y + h / 2);
        if (!hot)
        {
            var test = r; test.Inflate(2, 2);
            foreach (var o in labelRects) if (o.IntersectsWith(test)) return false;
        }
        labelRects.Add(r);
        bool dim = !hot && Dimmed(node);
        P.Fill(r, h / 2, new SKColor(24, 26, 34, (byte)(hot ? 235 : 200)));
        P.Stroke(r, h / 2, hot ? Theme.Accent.A(0.6f) : new SKColor(255, 255, 255, 40), hot ? 1.2f : 1);
        float tx = r.Left + 8;
        P.Text(name, tx, y, fs, (hot ? SKColors.White : Theme.Text).A(dim ? 0.45f : 1), true);
        if (sw > 0) P.Text(size, tx + nw + 8, y, ss, Theme.Dim.A(dim ? 0.45f : 1));
        return true;
    }

    /// <summary>The name and size of the item under the pointer, on a small glass tag over its roof.</summary>
    void CityTag(uint node)
    {
        int bi = city.ExactBox(node);
        if (bi < 0) return;
        var b = city.Boxes[bi];
        if (!city.Project((b.X0 + b.X1) * 0.5, (b.Y0 + b.Y1) * 0.5, b.Z1, out var x, out var y)) return;
        CityPill(node, x, y - 22, 280, true, true);
    }

    static SKColor Mul(SKColor c, float k) => new((byte)Math.Min(255, c.Red * k), (byte)Math.Min(255, c.Green * k), (byte)Math.Min(255, c.Blue * k), c.Alpha);

    void DrawCityQuad(float x0, float y0, float z0, float x1, float y1, float z1, float x2, float y2, float z2, float x3, float y3, float z3, SKColor c)
    {
        if (!city.Project(x0, y0, z0, out var a, out var b) || !city.Project(x1, y1, z1, out var c1, out var d1) ||
            !city.Project(x2, y2, z2, out var e, out var f) || !city.Project(x3, y3, z3, out var g, out var h)) return;
        var path = P.Scratch();
        path.MoveTo(a, b); path.LineTo(c1, d1); path.LineTo(e, f); path.LineTo(g, h); path.Close();
        P.FillPath(path, c);
    }
}
