// Explo, MIT License. See LICENSE.
// Glass dock and panel style follow Chop (https://github.com/whostea/chop), StageDraw.cs.
//   Copyright (c) 2026 whostea, MIT License.

using Explo.FileSystem;
using Explo.Analytics;
using Explo.Animation;
using Explo.Preview;
using Explo.Rendering;
using Explo.StorageEngine;
using SkiaSharp;

namespace Explo.UI;

public sealed partial class Stage
{
    const float InfoW = 300;
    bool infoOpen = true;
    SKRect headerR, dockR, infoR, resultsR;

    // search
    bool searchFocus;
    ref string query => ref cur.query;
    ref bool searchBusy => ref cur.searchBusy;
    ref List<uint> searchResults => ref cur.searchResults;
    ref CancellationTokenSource? searchCts => ref cur.searchCts;
    HashSet<uint> searchHits => cur.searchHits;

    // details of the selected item
    Dictionary<uint, IReadOnlyList<TypeStat>> categories => cur.categories;
    HashSet<uint> categoriesPending => cur.categoriesPending;
    ref uint previewFor => ref cur.previewFor;
    ref PreviewResult? preview => ref cur.preview;
    ref bool previewBusy => ref cur.previewBusy;

    void SetQuery(string q)
    {
        query = q;
        searchCts?.Cancel();
        if (search == null || q.Trim().Length == 0) { searchHits.Clear(); searchResults.Clear(); searchBusy = false; return; }
        var cts = searchCts = new CancellationTokenSource();
        var s = search;
        searchBusy = true;
        var pane = cur;
        Task.Run(() =>
        {
            try
            {
                var found = s.Find(q, 2000, cts.Token);
                Later(pane, () =>
                {
                    if (cts != searchCts) return;
                    searchHits.Clear(); foreach (var id in found) searchHits.Add(id);
                    searchResults = found.Take(8).ToList(); searchBusy = false;
                });
            }
            catch (OperationCanceledException) { }
        });
    }

    void LayoutPanels()
    {
        headerR = new SKRect(16, 16, Math.Min(W - 16, 16 + Math.Max(360, W * 0.45f)), 60);
        float dw = Math.Min(W - 32, 720);
        dockR = new SKRect(W / 2 - dw / 2, H - 68, W / 2 + dw / 2, H - 16);
        infoR = new SKRect(W - InfoW - 16, 76, W - 16, Math.Min(H - 84, 76 + 520));
        LayoutViewSwitcher();
        LayoutTabs();
        ui.Block(headerR); ui.Block(dockR);
        if (infoOpen && ix != null) ui.Block(infoR);
        resultsR = SKRect.Empty;
        if (query.Length > 0 && searchFocus)
        {
            float rh = 30 * Math.Max(1, searchResults.Count) + 12;
            resultsR = new SKRect(dockR.MidX - 180, dockR.Top - 10 - rh, dockR.MidX + 180, dockR.Top - 10);
            ui.Block(resultsR);
        }
    }

    void DrawPanels()
    {
        DrawHeader();
        DrawViewSwitcher();
        DrawTabs();
        if (infoOpen && ix != null) DrawInfo();
        DrawDock();
        if (resultsR.Width > 0) DrawResults();
    }

    void DrawHeader()
    {
        var r = headerR;
        P.Glass(r, 16);
        DrawLogo(r.Left + 24, r.MidY, 24);
        float x = r.Left + 46;
        x += P.Text("Explo", x, r.MidY, 15, Theme.Text, true) + 12;
        P.Line(x, r.Top + 12, x, r.Bottom - 12, Theme.Line);
        x += 12;
        string path = ix == null ? (scanning ? "Indexing…" : "No folder") : ix.PathOf(hover != NoId ? hover : selected);
        P.Text(P.Fit(path, r.Right - x - 14, 12.5f), x, r.MidY, 12.5f, Theme.Dim);

        if (ix != null)
        {
            string stat = $"{MethodName(ix.Method)} · {ix.LiveCount:N0} items · {WatchStatus()}";
            float sw = P.Measure(stat, 11.5f) + 28;
            var sr = new SKRect(W - 16 - sw, 22, W - 16, 54);
            if (sr.Left > viewsR.Right + 8)
            {
                P.Glass(sr, 16);
                P.Circle(sr.Left + 14, sr.MidY, 3.5f, ix.Method == ScanMethod.Mft ? Theme.Ok : Theme.Warn);
                P.Text(stat, sr.Left + 22, sr.MidY, 11.5f, Theme.Dim);
            }
        }
    }

    void DrawDock()
    {
        var r = dockR;
        P.Glass(r, r.Height / 2);
        float x = r.Left + 10, y0 = r.Top + 9, y1 = r.Bottom - 9;
        SKRect Btn(float w) { var b = new SKRect(x, y0, x + w, y1); x += w + 8; return b; }

        if (ui.Button("open", Btn(96), "Open folder")) PickRoot();
        if (ui.Button("rescan", Btn(72), "Rescan", enabled: scanRoot != null && !scanning) && scanRoot != null) Scan(scanRoot);
        if (ui.Button("fit", Btn(52), "Fit", enabled: ix != null)) FitTo(selected, true);
        if (ui.Button("up", Btn(44), "Up", enabled: ix != null && selected != 0) && ix != null) { Select(ix.Parent[selected]); FitTo(selected, true); }

        float settingsW = 92, infoW = 58;
        var sr = new SKRect(x, y0, r.Right - 10 - settingsW - infoW - 16, y1);
        DrawSearchBox(sr);
        x = sr.Right + 8;
        if (ui.Button("info", Btn(infoW), "Info", on: infoOpen)) infoOpen = !infoOpen;
        if (ui.Button("settings", Btn(settingsW), "Settings", on: settingsOpen)) { settingsOpen = !settingsOpen; }
    }

    void DrawSearchBox(SKRect r)
    {
        if (r.Width < 60) return;
        bool hot = ui.Hot(r);
        if (hot) ui.Cursor = 2;
        if (hot && ui.Pressed) searchFocus = true;
        float f = ui.Sp("searchf").To(searchFocus ? 1 : 0, dt);
        P.Fill(r, r.Height / 2, Theme.Mix(Theme.Ctl, Theme.CtlHot, Math.Max(f, hot ? 0.5f : 0)));
        if (f > 0.01f) P.Stroke(r, r.Height / 2, Theme.Accent.A(0.7f * f), 1.2f);
        // Magnifier
        float cx = r.Left + 16, cy = r.MidY;
        using (var pen = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.6f, Color = Theme.Dim })
        {
            P.C.DrawCircle(cx - 1, cy - 1, 5, pen);
            P.C.DrawLine(cx + 2.6f, cy + 2.6f, cx + 6, cy + 6, pen);
        }
        float tx = r.Left + 30;
        if (query.Length == 0)
            P.Text(searchFocus ? "Type a name or *.ext" : "Search  ( / )", tx, cy, 12, Theme.Dim.A(0.8f));
        else
        {
            float w = P.Text(P.Fit(query, r.Width - 90, 12.5f), tx, cy, 12.5f, Theme.Text);
            string count = searchBusy ? "…" : $"{searchHits.Count:N0}";
            P.Text(count, r.Right - 14, cy, 11, Theme.Dim, false, 1);
            if (searchFocus && (int)(time * 2) % 2 == 0) P.Line(tx + w + 2, cy - 7, tx + w + 2, cy + 7, Theme.Accent, 1.4f);
        }
        if (searchFocus) Anim.Busy = true; // caret blink
    }

    void DrawResults()
    {
        var r = resultsR;
        P.Glass(r, 14);
        if (ix == null) return;
        if (searchResults.Count == 0)
        {
            P.Text(searchBusy ? "Searching…" : "No matches", r.MidX, r.MidY, 12, Theme.Dim, false, 0);
            return;
        }
        float y = r.Top + 6;
        foreach (var id in searchResults)
        {
            var row = new SKRect(r.Left + 6, y, r.Right - 6, y + 30);
            bool hot = ui.Hot(row);
            if (hot) { ui.Cursor = 1; P.Fill(row, 8, Theme.CtlHot.A(0.8f)); }
            if (hot && ui.Pressed) ui.Active = "res" + id;
            if (ui.Active == "res" + id && ui.Released && hot) Reveal(id);
            P.Circle(row.Left + 12, row.MidY, 4, Theme.Hues[CategoryHue(ix.Name[id])]);
            string size = Theme.Bytes(ix.Size[id]);
            float sw = P.Measure(size, 11);
            P.Text(P.Fit(ix.Name[id], row.Width - sw - 44, 12.5f), row.Left + 24, row.MidY, 12.5f, Theme.Text);
            P.Text(size, row.Right - 10, row.MidY, 11, Theme.Dim, false, 1);
            y += 30;
        }
    }

    void DrawInfo()
    {
        var ix = this.ix!;
        var r = infoR;
        P.Glass(r, 18);
        uint id = selected;
        float x = r.Left + 18, y = r.Top + 24, w = r.Width - 36;
        bool dir = ix.IsDir(id);
        P.Text(dir ? (id == 0 ? "ROOT" : "FOLDER") : "FILE", x, y, 10.5f, Theme.Accent, true);
        y += 22;
        foreach (var line in P.Wrap(id == 0 ? ix.RootPath : ix.Name[id], w, 15, true).Take(3)) { P.Text(line, x, y, 15, Theme.Text, true); y += 20; }
        y += 4;
        P.Text(Theme.Bytes(ix.Size[id]), x, y, 22, Theme.Text, true);
        y += 22;
        if (id != 0)
        {
            double share = ix.Size[0] == 0 ? 0 : (double)ix.Size[id] / ix.Size[0];
            P.Text($"{share:P1} of {P.Fit(ix.Name[0], 140, 11.5f)}", x, y, 11.5f, Theme.Dim);
            y += 18;
        }
        if (dir) { P.Text($"{ix.ChildCount(id):N0} items inside", x, y, 11.5f, Theme.Dim); y += 18; }
        y += 8;

        if (dir) DrawCategories(id, x, ref y, w, r.Bottom - 70);
        else DrawPreview(id, x, ref y, w, r.Bottom - 70);

        float by = r.Bottom - 50;
        float bw = (w - 8) / 2;
        if (ui.Button("reveal", new SKRect(x, by, x + bw, by + 32), dir ? "Open" : "Open file"))
        {
            if (InArchive && dir) FitTo(id, true);
            else if (dir) shell.Open(ix.PathOf(id));
            else OpenFile(ix.PathOf(id));
        }
        if (ui.Button("showin", new SKRect(x + bw + 8, by, x + w, by + 32), "Show in folder"))
            shell.Reveal(InArchive ? ArchiveRoot : ix.PathOf(id));
    }

    void DrawCategories(uint id, float x, ref float y, float w, float bottom)
    {
        P.Text("BY TYPE", x, y, 10.5f, Theme.Dim, true);
        y += 18;
        if (!categories.TryGetValue(id, out var cats))
        {
            if (categoriesPending.Add(id))
            {
                var index = ix!;
                var pane = cur;
                Task.Run(() =>
                {
                    var c = TypeStats.ByCategory(index, id);
                    Later(pane, () => { if (index == ix) { categories[id] = c; categoriesPending.Remove(id); } });
                });
            }
            P.Text("Counting…", x, y + 4, 11.5f, Theme.Dim);
            Anim.Busy = true;
            return;
        }
        ulong total = Math.Max(1UL, ix!.Size[id]);
        // Stacked bar, then a legend.
        float bx = x;
        var bar = new SKRect(x, y, x + w, y + 10);
        P.Fill(bar, 5, Theme.Ctl);
        P.C.Save();
        using (var rr = new SKRoundRect(bar, 5)) P.C.ClipRoundRect(rr, SKClipOperation.Intersect, true);
        foreach (var c in cats)
        {
            float cw = (float)(w * (c.Bytes / (double)total));
            P.Fill(new SKRect(bx, y, bx + cw, y + 10), 0, Theme.Hues[Math.Max(0, Array.IndexOf(CategoryOrder, c.Category)) % Theme.Hues.Length]);
            bx += cw;
        }
        P.C.Restore();
        y += 26;
        foreach (var c in cats.Take(7))
        {
            if (y > bottom) break;
            var col = Theme.Hues[Math.Max(0, Array.IndexOf(CategoryOrder, c.Category)) % Theme.Hues.Length];
            P.Circle(x + 5, y, 4, col);
            P.Text(c.Category, x + 16, y, 12, Theme.Text);
            P.Text($"{c.Files:N0}", x + w * 0.58f, y, 11, Theme.Dim, false, 1);
            P.Text(Theme.Bytes(c.Bytes), x + w, y, 12, Theme.Text, false, 1);
            y += 22;
        }
    }

    void DrawPreview(uint id, float x, ref float y, float w, float bottom)
    {
        var ix = this.ix!;
        P.Text(TypeStats.CategoryOf(ix.Name[id]).ToUpperInvariant(), x, y, 10.5f, Theme.Dim, true);
        y += 16;
        if (previewFor != id)
        {
            previewFor = id;
            preview?.Dispose(); preview = null;
            previewBusy = true;
            string path = ix.PathOf(id);
            var pane = cur;
            Task.Run(() =>
            {
                PreviewResult? res = null;
                try { if (ArchiveCache.Local(path, default, 64L << 20) is { } local) res = previews.Load(local, 600); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
                Later(pane, () => { if (previewFor == id) { preview = res; previewBusy = false; } else res?.Dispose(); });
            });
        }
        var box = new SKRect(x, y, x + w, Math.Max(y + 40, bottom - 4));
        P.Fill(box, 12, new SKColor(0, 0, 0, 70));
        if (preview?.Image is { } img)
        {
            float s = Math.Min(box.Width / img.Width, box.Height / img.Height);
            float iw = img.Width * s, ih = img.Height * s;
            var dst = new SKRect(box.MidX - iw / 2, box.MidY - ih / 2, box.MidX + iw / 2, box.MidY + ih / 2);
            P.C.Save(); P.ClipCard(box, 12);
            using var paint = new SKPaint { FilterQuality = SKFilterQuality.Medium, IsAntialias = true };
            P.C.DrawImage(img, dst, paint);
            P.C.Restore();
        }
        else if (preview?.Text is { } text)
        {
            P.C.Save(); P.ClipCard(box, 12);
            float ty = box.Top + 14;
            foreach (var line in text.Replace("\t", "    ").Split('\n'))
            {
                if (ty > box.Bottom - 6) break;
                P.Text(P.Fit(line.TrimEnd('\r'), box.Width - 20, 10.5f), box.Left + 10, ty, 10.5f, Theme.Dim);
                ty += 14;
            }
            P.C.Restore();
        }
        else P.Text(previewBusy ? "Loading preview…" : "No preview", box.MidX, box.MidY, 11.5f, Theme.Dim, false, 0);
        y = box.Bottom;
    }

    void DrawToasts()
    {
        for (int i = toasts.Count - 1; i >= 0; i--)
        {
            var t = toasts[i];
            // A toast with an action (Undo) stays longer, and does not fade while the pointer is on it.
            float life = t.Action != null ? 8 : 4;
            if (!(t.Action != null && t.R.Contains(ui.Mx, ui.My))) t.T += dt;
            if (t.T > life) toasts.RemoveAt(i);
        }
        float y = dockR.Top - 16;
        if (resultsR.Width > 0) y = resultsR.Top - 10;
        if (opsR.Width > 0) y = Math.Min(y, H - 84 - 4);
        for (int i = toasts.Count - 1; i >= 0; i--)
        {
            var t = toasts[i];
            float life = t.Action != null ? 8 : 4;
            float a = Math.Clamp(Math.Min(t.T * 5, (life - t.T) * 2), 0, 1);
            string s = P.Fit(t.Text, Math.Min(640, W - 80), 12);
            float bw = t.ActionLabel != null ? P.Measure(t.ActionLabel, 12, true) + 24 : 0;
            float tw = P.Measure(s, 12) + 32 + (bw > 0 ? bw + 10 : 0);
            var r = new SKRect(W / 2 - tw / 2, y - 34 + (1 - a) * 8, W / 2 + tw / 2, y + (1 - a) * 8);
            t.R = r;
            ui.Block(r);
            P.Glass(r, 17, a);
            P.Text(s, r.Left + 16, r.MidY, 12, Theme.Text.A(a));
            if (t.ActionLabel != null && t.Action != null)
            {
                var br = new SKRect(r.Right - 6 - bw, r.Top + 5, r.Right - 6, r.Bottom - 5);
                if (ui.Button("toast" + t.GetHashCode(), br, t.ActionLabel, primary: true, size: 12))
                {
                    var act = t.Action;
                    toasts.Remove(t);
                    act();
                }
            }
            y -= 42;
        }
    }
}
