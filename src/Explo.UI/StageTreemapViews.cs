// Explo, MIT License. See LICENSE.
// Classic (folder list beside a treemap) and Tiles (the treemap filling the view) follow WarpTree
//   (https://github.com/So2K/WarpTree), src/app.cpp (views 0 and 2) and src/views.cpp (Treemap), with WarpTree's
//   cushion lighting from src/gfx.cpp. Copyright (c) 2026 So2K, MIT License.

using System.Runtime.InteropServices;
using Explo.Animation;
using Explo.Rendering;
using Explo.StorageEngine;
using Explo.Visualization;
using SkiaSharp;

namespace Explo.UI;

public sealed partial class Stage
{
    CushionTreemap tm => cur.tm;
    ref SKBitmap? tmBmp => ref cur.tmBmp;
    ref string? tmKey => ref cur.tmKey;
    ref uint[] tmPixels => ref cur.tmPixels;

    /// <summary>Zoom transition: the bitmap grows from <see cref="tilesFrom"/> to the full rect as this goes 0 → 1.</summary>
    ref float tilesT => ref cur.tilesT;
    ref SKRect tilesFrom => ref cur.tilesFrom;
    ref SKRect classicListR => ref cur.classicListR;
    ref float classicScroll => ref cur.classicScroll;
    ref float classicScrollShown => ref cur.classicScrollShown;

    SKRect TreemapRect()
    {
        var v = ViewArea;
        if (view == ViewMode.Classic) v.Left += ClassicListW + 12;
        return v;
    }

    const float ClassicListW = 280;

    void TilesGo(uint folder, bool animate)
    {
        if (ix == null) return;
        if (folder == focus || !animate || tmBmp == null) { focus = folder; tilesT = 1; classicScroll = 0; return; }
        var r = TreemapRect();
        int i = tm.Find(folder);
        if (i >= 0 && tm.Root == focus && tm.Rects[i].Node == folder)
        {
            // Zooming in: the new map grows out of the folder's tile.
            var t = tm.Rects[i];
            tilesFrom = new SKRect(t.X0, t.Y0, t.X1, t.Y1);
        }
        else
        {
            // Zooming out (or sideways): the old focus shrinks to its place in the new map, which needs that layout.
            uint old = focus;
            focus = folder;
            tm.Build(ix, folder, r.Left, r.Top, r.Right, r.Bottom);
            int j = tm.Find(old);
            if (j >= 0 && tm.Rects[j].Node == old)
            {
                var t = tm.Rects[j];
                float sx = r.Width / Math.Max(1, t.X1 - t.X0), sy = r.Height / Math.Max(1, t.Y1 - t.Y0);
                tilesFrom = new SKRect(r.Left - (t.X0 - r.Left) * sx, r.Top - (t.Y0 - r.Top) * sy, 0, 0);
                tilesFrom.Right = tilesFrom.Left + r.Width * sx; tilesFrom.Bottom = tilesFrom.Top + r.Height * sy;
            }
            else tilesFrom = r;
        }
        focus = folder;
        tilesT = 0;
        classicScroll = 0;
    }

    bool TilesAnimate()
    {
        if (tilesT < 1) { tilesT = Anim.To(tilesT, 1.02f, 9, dt); if (tilesT >= 0.999f) tilesT = 1; }
        classicScrollShown = Anim.To(classicScrollShown, classicScroll, 18, dt);
        if (Math.Abs(classicScrollShown - classicScroll) < 0.5f) classicScrollShown = classicScroll;
        return tilesT < 1 || classicScrollShown != classicScroll;
    }

    uint TileColor(TmTile t)
    {
        var ix = this.ix!;
        uint n = ix.IsDir(t.ColorNode) ? CushionTreemap.Dominant(ix, t.ColorNode) : t.ColorNode;
        if (ix.IsDir(n)) return 0x5A6070;
        return Rgb(TypeColor(n));
    }

    bool TileDimmed(TmTile t) => Dimmed(t.ColorNode) || cutIds.Contains(t.Node);

    /// <summary>Lays out and paints the cushion treemap of the focus into a device-resolution bitmap, when anything it shows changed.</summary>
    void EnsureTreemap(SKRect r)
    {
        var ix = this.ix!;
        if (!ix.IsAlive(focus)) focus = 0;
        if (!tm.IsCurrent(ix, focus, r.Left, r.Top, r.Right, r.Bottom)) tm.Build(ix, focus, r.Left, r.Top, r.Right, r.Bottom);
        float s = DevScale;
        int pw = Math.Max(1, (int)Math.Ceiling(r.Width * s)), ph = Math.Max(1, (int)Math.Ceiling(r.Height * s));
        string key = $"{tm.BuiltVersion}|{focus}|{r}|{s}|{State.ColorByType}|{query}|{searchHits.Count}|{cutIds.Count}|{cutSequence}";
        if (key == tmKey && tmBmp != null) return;
        tmKey = key;
        if (tmPixels.Length < pw * ph) tmPixels = new uint[pw * ph];
        tm.Render(tmPixels, pw, ph, s, TileColor, TileDimmed);
        if (tmBmp == null || tmBmp.Width != pw || tmBmp.Height != ph)
        {
            tmBmp?.Dispose();
            tmBmp = new SKBitmap(new SKImageInfo(pw, ph, SKColorType.Bgra8888, SKAlphaType.Premul));
        }
        var dst = tmBmp.GetPixels();
        for (int y = 0; y < ph; y++)
            Marshal.Copy((int[])(object)tmPixels, y * pw, dst + y * tmBmp.RowBytes, pw);
        tmBmp.NotifyPixelsChanged();
    }

    void DrawTreemap(SKRect r)
    {
        var ix = this.ix!;
        EnsureTreemap(r);
        P.Glow(r, 14, 26, 8, new SKColor(0, 0, 0, 120));
        P.C.Save();
        P.ClipCard(r, 14);
        var dest = r;
        if (tilesT < 1)
        {
            float t = Math.Clamp(tilesT, 0, 1);
            dest = new SKRect(tilesFrom.Left + (r.Left - tilesFrom.Left) * t, tilesFrom.Top + (r.Top - tilesFrom.Top) * t,
                              tilesFrom.Right + (r.Right - tilesFrom.Right) * t, tilesFrom.Bottom + (r.Bottom - tilesFrom.Bottom) * t);
            P.Fill(r, 0, Theme.Bg);
        }
        using (var paint = new SKPaint { FilterQuality = SKFilterQuality.Medium })
            P.C.DrawBitmap(tmBmp!, dest, paint);

        bool under = r.Contains(mx, my);
        if (tilesT >= 1)
        {
            if (under)
            {
                int hi = tm.Hit(mx, my);
                if (hi >= 0)
                {
                    hoverDraw = tm.Rects[hi].Node;
                    for (int k = hi; k >= 0; k--) { var n = tm.Rects[k].Node; if (ix.IsDir(n) && TmContains(k, mx, my)) { hoverDirDraw = n; break; } }
                }
            }
            // Folder names on the tiles big enough to carry them.
            int labels = 0;
            for (int i = 0; i < tm.Rects.Count && labels < 400; i++)
            {
                var t = tm.Rects[i];
                float w = t.X1 - t.X0, h = t.Y1 - t.Y0;
                if (i < 2000) drawn.Add((t.Node, new SKRect(t.X0, t.Y0, t.X1, t.Y1)));
                if (t.Depth == 0 || w < 70 || h < 22) continue;
                bool dir = ix.IsDir(t.Node);
                if (dir && t.Depth > 2) continue;
                if (!dir && (w < 90 || h < 34)) continue;
                float fs = dir ? 12 : 11;
                string name = P.Fit(ix.Name[t.Node], w - 12, fs, dir);
                float tx = t.X0 + 6, ty = t.Y0 + (dir ? 11 : h / 2 - 6);
                if (!LabelRoom(tx, dir ? ty : ty + 7, P.Measure(name, fs, dir), dir ? fs : 30, -1)) continue;
                if (dir)
                {
                    // A folder's name is where the folder itself is picked: its tiles are all its children's.
                    var lr = new SKRect(tx - 4, ty - 9, tx + P.Measure(name, fs, true) + 4, ty + 9);
                    if (under && lr.Contains(mx, my)) { hoverDraw = hoverDirDraw = t.Node; }
                    if (t.Node == hover || sel.Contains(t.Node)) P.Fill(lr, 6, (sel.Contains(t.Node) ? Theme.Accent : SKColors.Black).A(0.55f));
                }
                P.Text(name, tx + 0.8f, ty + 0.8f, fs, new SKColor(0, 0, 0, 170), dir);
                P.Text(name, tx, ty, fs, SKColors.White.A(dir ? 0.95f : 0.85f), dir);
                if (!dir) P.Text(Theme.Bytes(ix.Size[t.Node]), tx, ty + 14, 10.5f, SKColors.White.A(0.7f));
                labels++;
            }
            void Outline(uint id, SKColor c, float wdt)
            {
                if (id == NoId) return;
                int i = tm.Find(id);
                if (i < 0 || tm.Rects[i].Node != id) return;
                var t = tm.Rects[i];
                var rr = new SKRect(t.X0 + wdt / 2, t.Y0 + wdt / 2, t.X1 - wdt / 2, t.Y1 - wdt / 2);
                if (rr.Width < 1 || rr.Height < 1) rr = new SKRect(t.X0 - 2, t.Y0 - 2, t.X1 + 2, t.Y1 + 2);
                P.Stroke(rr, 2, c, wdt);
            }
            foreach (var s in sel) if (s != focus) Outline(s, Theme.Accent, 2);
            if (hover != NoId && hover != focus) Outline(hover, SKColors.White.A(0.85f), 1.5f);
            if (dragOver && dropTarget != NoId) Outline(dropTarget, Theme.Ok, 2.5f);
        }
        else Anim.Busy = true;
        P.C.Restore();
        P.Stroke(r, 14, new SKColor(255, 255, 255, 26), 1);
    }

    bool TmContains(int i, float x, float y) { var t = tm.Rects[i]; return x >= t.X0 && x < t.X1 && y >= t.Y0 && y < t.Y1; }

    void DrawTiles() => DrawTreemap(TreemapRect());

    void DrawClassic()
    {
        var ix = this.ix!;
        var v = ViewArea;
        var lr = new SKRect(v.Left, v.Top, v.Left + ClassicListW, v.Bottom);
        classicListR = lr;
        P.Glass(lr, 16);
        float x = lr.Left + 14, y = lr.Top + 22, w = lr.Width - 28;
        P.Text(P.Fit(focus == 0 ? ix.RootPath : ix.Name[focus], w - 70, 13.5f, true), x, y, 13.5f, Theme.Text, true);
        P.Text(Theme.Bytes(ix.Size[focus]), lr.Right - 14, y, 11.5f, Theme.Dim, false, 1);
        y += 20;
        const float RowH = 28;
        var kids = ix.ChildIds(focus);
        int rows = kids.Count + (focus != 0 ? 1 : 0);
        var listR = new SKRect(lr.Left + 6, y, lr.Right - 6, lr.Bottom - 8);
        float maxScroll = Math.Max(0, rows * RowH - listR.Height);
        classicScroll = Math.Clamp(classicScroll, 0, maxScroll);
        classicScrollShown = Math.Clamp(classicScrollShown, 0, maxScroll);
        P.C.Save();
        P.C.ClipRect(listR);
        ulong top = Math.Max(1UL, ix.Size[focus]);
        int first = Math.Max(0, (int)(classicScrollShown / RowH));
        for (int i = first; i < rows; i++)
        {
            float ry = listR.Top + i * RowH - classicScrollShown;
            if (ry > listR.Bottom) break;
            var row = new SKRect(listR.Left, ry, listR.Right, ry + RowH - 2);
            bool up = focus != 0 && i == 0;
            uint id = up ? ix.Parent[focus] : kids[i - (focus != 0 ? 1 : 0)];
            if (!up && cur.shredHide.Contains(id)) continue;   // the delete animation plays in its place
            if (!up) row = Flip(id, row);
            bool hot = ui.Enabled && row.Contains(mx, my) && listR.Contains(mx, my) && mode is Mode.None or Mode.Press;
            bool isSel = !up && sel.Contains(id);
            if (hot) { ui.Cursor = 1; if (!up) { hoverDraw = id; if (ix.IsDir(id)) hoverDirDraw = id; } }
            if (isSel) P.Highlight(row, 8, 1);
            else if (hot) P.Fill(row, 8, Theme.CtlHot.A(0.8f));
            if (dragOver && !up && id == dropTarget) P.Stroke(row, 8, Theme.Ok, 1.5f);
            if (hot && ui.Pressed && up) ui.Active = "cl-up";
            if (up)
            {
                if (ui.Active == "cl-up" && ui.Released && hot) { Select(focus); ViewFocus(id, true); }
                P.Text("..", row.Left + 12, row.MidY, 13, Theme.Dim, true);
                P.Text(L.T("Up one level"), row.Left + 34, row.MidY, 12, Theme.Dim);
                continue;
            }
            drawn.Add((id, row));
            bool dir = ix.IsDir(id), dim = Dimmed(id);
            // Size bar behind the name.
            float frac = (float)((double)ix.Size[id] / top);
            if (frac > 0) P.Fill(new SKRect(row.Left + 4, row.Bottom - 4, row.Left + 4 + (row.Width - 8) * frac, row.Bottom - 2), 1, (dir ? Theme.Accent : TypeColor(id)).A(0.7f));
            if (dir) P.Fill(new SKRect(row.Left + 8, row.MidY - 5, row.Left + 20, row.MidY + 5), 2, Theme.Accent.A(dim ? 0.3f : 0.85f));
            else P.Circle(row.Left + 14, row.MidY, 4, TypeColor(id).A(dim ? 0.3f : 1));
            string size = Theme.Bytes(ix.Size[id]);
            float sw = P.Measure(size, 11);
            P.Text(P.Fit(ix.Name[id], row.Width - sw - 44, 12.5f, dir), row.Left + 28, row.MidY - 1, 12.5f, Theme.Text.A(dim ? 0.4f : 1), dir);
            P.Text(size, row.Right - 8, row.MidY - 1, 11, Theme.Dim, false, 1);
        }
        P.C.Restore();
        DrawTreemap(TreemapRect());
    }
}
