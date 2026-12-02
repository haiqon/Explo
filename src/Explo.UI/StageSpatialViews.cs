// Explo, MIT License. See LICENSE.
// Tree and City follow WarpTree (https://github.com/So2K/WarpTree): src/ltree.cpp (the plant and its drawing data),
//   src/city.cpp (the city, its camera and picking) and the segment and box shaders in src/gfx.cpp (box lighting,
//   contact shadow). Copyright (c) 2026 So2K, MIT License.
// WarpTree draws both on the GPU with a depth buffer; Explo draws the tree with Skia lines and the city as
// back-to-front triangles.

using Explo.Animation;
using Explo.Rendering;
using Explo.StorageEngine;
using Explo.Visualization;
using SkiaSharp;

namespace Explo.UI;

public sealed partial class Stage
{
    // ---------- tree ----------

    LTreeLayout ltree => cur.ltree;
    ref uint ltPending => ref cur.ltPending;
    ref int ltPendingFrames => ref cur.ltPendingFrames;

    void LTreeFly(uint id, bool animate)
    {
        var v = ViewArea;
        if (!ltree.Fitted) ltree.FitAll(v.Width, v.Height, true);
        if (id == 0) { ltree.FitAll(v.Width, v.Height, !animate); ltPending = NoId; return; }
        if (ltree.FlyTo(id, v.Height)) { ltPending = NoId; if (!animate) Snap(); return; }
        // Not on screen in the last frame: pull back to the whole tree, then fly once it shows.
        ltree.FitAll(v.Width, v.Height, !animate);
        ltPending = id; ltPendingFrames = 0;
        void Snap() { ltree.CamX = ltree.TX; ltree.CamY = ltree.TY; ltree.CamS = ltree.TS; }
    }

    void DrawLTree()
    {
        var ix = this.ix!;
        var v = ViewArea;
        if (ltree.Root != 0) ltree.Reset(0);
        if (!ltree.Fitted) ltree.FitAll(v.Width, v.Height, true);
        ltree.Frame(ix, v.Left, v.Top, v.Right, v.Bottom, hover, selected, 1f);
        if (ltPending != NoId)
        {
            if (ltree.FlyTo(ltPending, v.Height) || ++ltPendingFrames > 90) ltPending = NoId;
            Anim.Busy = true;
        }
        P.C.Save();
        P.C.ClipRect(v);
        using (var p = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round })
        {
            foreach (var s in ltree.Segs)
            {
                var c = Rgb(s.Color);
                if ((s.Flags & 16) != 0 || (dragOver && s.Node == dropTarget && s.Node != NoId)) c = (s.Flags & 16) != 0 ? Theme.Accent : Theme.Ok;
                else if ((s.Flags & 32) != 0) c = Theme.Mix(c, SKColors.White, 0.35f);
                else if (s.Node != NoId && cutIds.Contains(s.Node)) c = c.A(0.35f);
                p.Color = c;
                p.StrokeWidth = Math.Max(0.6f, s.R0 + s.R1);
                P.C.DrawLine(s.X0, s.Y0, s.X1, s.Y1, p);
            }
        }
        foreach (var f in ltree.Fruits)
        {
            var col = TypeColor(f.Node);
            if (Dimmed(f.Node)) col = Theme.Mix(col, Theme.Bg, 0.7f);
            if (f.R > 3) P.Ball(f.X, f.Y, f.R, col);
            else P.Circle(f.X, f.Y, f.R, col);
            if ((f.Flags & 48) != 0)
                P.C.DrawCircle(f.X, f.Y, f.R + 1, P.Stroker((f.Flags & 16) != 0 ? 2.2f : 1.4f, (f.Flags & 16) != 0 ? Theme.Accent : SKColors.White.A(0.8f)));
            if (drawn.Count < 4000) drawn.Add((f.Node, new SKRect(f.X - f.R, f.Y - f.R, f.X + f.R, f.Y + f.R)));
        }
        foreach (var l in ltree.Labels)
        {
            string name = l.Node == 0 ? ix.RootPath : ix.Name[l.Node];
            float fs = l.Fruit ? Math.Clamp(l.Size * 0.3f, 9, 13) : 11.5f;
            float room = l.Fruit ? l.Size * 1.7f : Math.Min(220, l.Size * 0.8f);
            var t = P.Fit(name, room, fs, !l.Fruit);
            if (t.Length < 2 || !LabelRoom(l.X, l.Y, P.Measure(t, fs, !l.Fruit), fs, 0)) continue;
            P.Text(t, l.X + 0.8f, l.Y + 0.8f, fs, new SKColor(0, 0, 0, 170), !l.Fruit, 0);
            P.Text(t, l.X, l.Y, fs, SKColors.White.A(0.92f), !l.Fruit, 0);
        }
        P.C.Restore();
        if (v.Contains(mx, my))
        {
            uint h = ltree.Hit(mx, my);
            if (h != NoId) { hoverDraw = h; hoverDirDraw = ix.IsDir(h) ? h : ix.Parent[h]; }
        }
    }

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
