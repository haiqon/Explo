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
        DrawTreeGround(v);

        // The way from the trunk to what is under the pointer (and to the selection) lights up, so it reads which
        // boughs a folder sits on; the rest of the crown steps back a little while something is pointed at.
        ltHoverPath.Clear(); ltSelPath.Clear();
        for (uint n = hover; n != NoId && ix.IsAlive(n); n = n == 0 ? NoId : ix.Parent[n]) ltHoverPath.Add(n);
        for (uint n = selected; n != NoId && n != 0 && ix.IsAlive(n); n = ix.Parent[n]) ltSelPath.Add(n);
        bool pointing = ltHoverPath.Count > 1;
        using (var p = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round })
        {
            foreach (var s in ltree.Segs)
            {
                var c = Rgb(s.Color);
                float w = Math.Max(0.6f, s.R0 + s.R1);
                bool onHover = s.Node != NoId && s.Node != 0 && ltHoverPath.Contains(s.Node);
                bool onSel = s.Node != NoId && ltSelPath.Contains(s.Node);
                if (dragOver && s.Node == dropTarget && s.Node != NoId) c = Theme.Ok;
                else if (onSel) { c = Theme.Mix(c, Theme.Accent, (s.Flags & 16) != 0 ? 0.95f : 0.6f); w += 0.8f; }
                else if (onHover) { c = Theme.Mix(c, SKColors.White, 0.55f); w += 0.8f; }
                else if (s.Node != NoId && cutIds.Contains(s.Node)) c = c.A(0.35f);
                else if (pointing) c = c.A(0.62f);
                // Fine twigs fade out instead of drawing a hairline net.
                if (w < 1.4f && !onHover && !onSel) c = c.A(0.45f + 0.4f * Math.Clamp((w - 0.6f) / 0.8f, 0, 1));
                if (w > 5)
                {
                    // A rounded bough: a darker rim under it and a soft light along its upper-left side.
                    p.StrokeWidth = w + 2.2f; p.Color = Mul(c, 0.45f).WithAlpha(c.Alpha);
                    P.C.DrawLine(s.X0, s.Y0, s.X1, s.Y1, p);
                    p.StrokeWidth = w; p.Color = c;
                    P.C.DrawLine(s.X0, s.Y0, s.X1, s.Y1, p);
                    float dx = s.X1 - s.X0, dy = s.Y1 - s.Y0, len = MathF.Max(1e-3f, MathF.Sqrt(dx * dx + dy * dy));
                    float nx = -dy / len, ny = dx / len;
                    if (nx + ny > 0) { nx = -nx; ny = -ny; }   // towards the upper left
                    float o = w * 0.22f;
                    p.StrokeWidth = w * 0.26f; p.Color = SKColors.White.A(0.16f * c.Alpha / 255f);
                    P.C.DrawLine(s.X0 + nx * o, s.Y0 + ny * o, s.X1 + nx * o, s.Y1 + ny * o, p);
                }
                else
                {
                    p.StrokeWidth = w; p.Color = c;
                    P.C.DrawLine(s.X0, s.Y0, s.X1, s.Y1, p);
                }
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
        // The trunk's own label stands at its foot: the root and its total size.
        if (ltree.BaseY > v.Top && ltree.BaseY < v.Bottom + 40 && ltree.BaseX > v.Left && ltree.BaseX < v.Right)
            TreeTag(ix.RootPath, Theme.Bytes(ix.Size[0]), ltree.BaseX, Math.Min(ltree.BaseY, v.Bottom) - 64, 13, true, Theme.Accent);
        foreach (var l in ltree.Labels)
        {
            if (l.Node == 0) continue;
            string name = ix.Name[l.Node];
            if (l.Fruit)
            {
                float fs = Math.Clamp(l.Size * 0.3f, 9, 13);
                var t = P.Fit(name, l.Size * 1.7f, fs);
                if (t.Length < 2 || !LabelRoom(l.X, l.Y, P.Measure(t, fs), fs, 0)) continue;
                P.Text(t, l.X + 0.8f, l.Y + 0.8f, fs, new SKColor(0, 0, 0, 170), false, 0);
                P.Text(t, l.X, l.Y, fs, SKColors.White.A(0.95f), false, 0);
                if (l.Size > 34) P.Text(Theme.Bytes(ix.Size[l.Node]), l.X, l.Y + fs + 2, fs - 1.5f, SKColors.White.A(0.7f), false, 0);
            }
            else TreeTag(name, Theme.Bytes(ix.Size[l.Node]), l.X, l.Y, 11.5f, false,
                         ltSelPath.Contains(l.Node) ? Theme.Accent : ltHoverPath.Contains(l.Node) ? SKColors.White : null);
        }
        P.C.Restore();
        P.Text(L.T("Thickness = folder size · fruit = files, coloured by type · wheel zooms, drag pans, double-click flies in"),
               v.Left + 8, v.Bottom - 12, 11, Theme.Dim.A(0.8f));
        if (v.Contains(mx, my))
        {
            uint h = ltree.Hit(mx, my);
            if (h != NoId) { hoverDraw = h; hoverDirDraw = ix.IsDir(h) ? h : ix.Parent[h]; }
        }
    }

    readonly HashSet<uint> ltHoverPath = new(), ltSelPath = new();

    /// <summary>A bough's name and size in a small dark pill, centred on (x, cy); skipped where it would overlap another.</summary>
    void TreeTag(string name, string size, float x, float cy, float fs, bool big, SKColor? mark)
    {
        var t = P.Fit(name, big ? 320 : 200, fs, true);
        if (t.Length < 2) return;
        float nw = P.Measure(t, fs, true), sw = P.Measure(size, fs - 1.5f);
        float w = nw + sw + (mark != null ? 40 : 30), h = fs + (big ? 14 : 10);
        if (!LabelRoom(x, cy, w, h / 1.4f, 0)) return;
        var r = new SKRect(x - w / 2, cy - h / 2, x + w / 2, cy + h / 2);
        P.Fill(r, h / 2, new SKColor(12, 14, 20, 205));
        P.Stroke(r, h / 2, mark is { } m ? m.A(0.7f) : SKColors.White.A(0.10f));
        float tx = r.Left + 11;
        if (mark is { } mc) { P.Circle(tx + 1, cy, 3, mc); tx += 10; }
        P.Text(t, tx, cy, fs, Theme.Text, true);
        P.Text(size, r.Right - 11, cy, fs - 1.5f, Theme.Dim, false, 1);
    }

    /// <summary>A soft glow behind the crown and a shadow where the trunk meets the ground.</summary>
    void DrawTreeGround(SKRect v)
    {
        if (ltree.CrownR > ltree.CrownL)
        {
            float ccx = (ltree.CrownL + ltree.CrownR) / 2, ccy = ltree.CrownT + (ltree.BaseY - ltree.CrownT) * 0.38f;
            float rad = Math.Max(ltree.CrownR - ltree.CrownL, ltree.BaseY - ltree.CrownT) * 0.62f;
            if (rad > 20 && rad < 20000) P.Halo(ccx, ccy, rad, new SKColor(120, 150, 255), 0.07f);
        }
        float br = Math.Max(ltree.BaseR * 9, 40);
        if (br < 20000 && ltree.BaseY > v.Top - br && ltree.BaseY < v.Bottom + br)
        {
            P.C.Save();
            P.C.Translate(ltree.BaseX, ltree.BaseY);
            P.C.Scale(1, 0.16f);
            P.Halo(0, 0, br, SKColors.Black, 0.85f);
            P.Halo(0, 0, br * 0.9f, new SKColor(180, 150, 110), 0.10f);
            P.C.Restore();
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
