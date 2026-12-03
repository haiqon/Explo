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

    void LayoutPanels()
    {
        headerR = new SKRect(16, 16, Math.Min(W - 16, 16 + Math.Max(360, W * 0.45f)), 60);
        // Wider when translated button labels are longer than the English, so the search box keeps its room.
        float extra = 0;
        foreach (var (label, min) in new[] { (L.T("Open folder"), 96f), (L.T("Rescan"), 72f), (L.T("Fit"), 52f), (L.T("Up"), 44f), (L.T("Info"), 58f), (L.T("Settings"), 92f) })
            extra += Math.Max(0, P.Measure(label, 12.5f) + 26 - min);
        float dw = Math.Min(W - 32, 720 + extra);
        dockR = new SKRect(W / 2 - dw / 2, H - 68, W / 2 + dw / 2, H - 16);
        infoR = new SKRect(W - InfoW - 16, 76, W - 16, Math.Min(H - 84, 76 + 520));
        bool files = active.files != null;
        if (files) viewsR = SKRect.Empty; else LayoutViewSwitcher();
        LayoutTabs();
        ui.Block(headerR);
        if (!files) ui.Block(dockR);
        if (!files && infoOpen && ix != null) ui.Block(infoR);
        LayoutResults();
    }

    void DrawPanels()
    {
        DrawHeader();
        DrawTabs();
        if (active.files != null) return;
        DrawViewSwitcher();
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
        string path = cur.files is { } fvw ? (fvw.IsBin ? Bin : fvw.SearchMode ? fvw.SearchRoot : fvw.Location)
            : ix == null ? (scanning ? L.T("Indexing…") : L.T("No folder")) : ix.PathOf(hover != NoId ? hover : selected);
        P.Text(P.Fit(path, r.Right - x - 14, 12.5f), x, r.MidY, 12.5f, Theme.Dim);

        if (ix != null)
        {
            string stat = L.P(ix.LiveCount, "{1} · {0:N0} item · {2}|{1} · {0:N0} items · {2}", MethodName(ix.Method), WatchStatus());
            float sw = P.Measure(stat, 11.5f) + 28;
            var sr = new SKRect(W - 16 - sw, 22, W - 16, 54);
            if (sr.Left > viewsR.Right + 8)
            {
                P.Glass(sr, 16);
                P.Circle(sr.Left + 14, sr.MidY, 3.5f, !ix.Partial && cur.snapshotAt == null && ix.Method == ScanMethod.Mft ? Theme.Ok : Theme.Warn);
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
        // Buttons grow with their label (translations are often longer than the English); the search box takes the rest.
        float W(string label, float min) => Math.Max(min, P.Measure(label, 12.5f) + 26);

        string open = L.T("Open folder"), rescan = L.T("Rescan"), fit = L.T("Fit"), up = L.T("Up"), info = L.T("Info"), settings = L.T("Settings");
        if (ui.Button("open", Btn(W(open, 96)), open)) PickRoot();
        string stop = L.T("Stop");
        if (ui.Button("rescan", Btn(Math.Max(W(rescan, 72), W(stop, 72))), scanning ? stop : rescan, enabled: scanRoot != null) && scanRoot != null) { if (scanning) StopScan(); else Scan(scanRoot); }
        if (ui.Button("fit", Btn(W(fit, 52)), fit, enabled: ix != null)) FitTo(selected, true);
        if (ui.Button("up", Btn(W(up, 44)), up, enabled: ix != null && selected != 0) && ix != null) { Select(ix.Parent[selected]); FitTo(selected, true); }

        float settingsW = W(settings, 92), infoW = W(info, 58);
        var sr = new SKRect(x, y0, r.Right - 10 - settingsW - infoW - 16, y1);
        DrawSearchBox(sr);
        x = sr.Right + 8;
        if (ui.Button("info", Btn(infoW), info, on: infoOpen)) infoOpen = !infoOpen;
        if (ui.Button("settings", Btn(settingsW), settings, on: settingsOpen)) { settingsOpen = !settingsOpen; }
    }

    void DrawSearchBox(SKRect r)
    {
        if (r.Width < 60) return;
        bool hot = ui.Hot(r);
        if (hot) ui.Cursor = 2;
        if (hot && ui.Pressed) searchFocus = true;
        float f = ui.Sp("searchf").To(searchFocus ? 1 : 0, dt);
        float hv = ui.Sp("searchh").To(hot ? 1 : 0, dt);
        float rad = r.Height / 2, cy = r.MidY;
        P.Well(r, rad, hv, f);

        // Magnifier: dim at rest, lit in the accent colour while typing.
        float cx = r.Left + 17;
        using (var pen = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.7f, StrokeCap = SKStrokeCap.Round,
                   Color = Theme.Mix(Theme.Mix(Theme.Dim, Theme.Text, hv * 0.5f), Theme.AccentHot, f) })
        {
            P.C.DrawCircle(cx - 1, cy - 1, 5, pen);
            P.C.DrawLine(cx + 2.7f, cy + 2.7f, cx + 6, cy + 6, pen);
        }
        float tx = r.Left + 32, right = r.Right - 8;
        if (query.Length == 0)
        {
            if (searchFocus)
            {
                P.Text(P.Fit(L.T("Name, *.ext, size:>1gb, dm:today…"), r.Width - 50, 12), tx, cy, 12, Theme.Dim.A(0.8f));
                ui.TypedText("search", "", tx, cy, 12.5f, Theme.Text);   // so the first letter typed animates
                ui.Caret("search", tx, cy, 15, Theme.AccentHot);
            }
            else
            {
                P.Text(L.T("Search"), tx, cy, 12.5f, Theme.Mix(Theme.Dim, Theme.Text, hv * 0.4f));
                if (r.Width > 150) P.KeyCap("/", right, cy, 11, 0.9f);
            }
        }
        else
        {
            // Clear (×), then the number of hits as a badge, then the query.
            var xr = new SKRect(right - 20, cy - 10, right, cy + 10);
            bool xh = ui.Hot(xr);
            if (xh) { ui.Cursor = 1; if (ui.Pressed) ui.Active = "searchclear"; }
            if (ui.Active == "searchclear" && ui.Released && xh) { SetQuery(""); searchFocus = true; }
            float xa = ui.Sp("searchx").To(xh ? 1 : 0, dt);
            if (xa > 0.01f) P.Circle(xr.MidX, xr.MidY, 9, Theme.CtlHot.A(xa));
            var xc = Theme.Mix(Theme.Dim, Theme.Text, xa);
            P.Line(xr.MidX - 3.5f, cy - 3.5f, xr.MidX + 3.5f, cy + 3.5f, xc, 1.5f);
            P.Line(xr.MidX - 3.5f, cy + 3.5f, xr.MidX + 3.5f, cy - 3.5f, xc, 1.5f);
            right = xr.Left - 6;

            string count = searchBusy ? "…" : query.Trim().Length == 0 ? "" : $"{searchHits.Count:N0}";
            if (count.Length > 0)
            {
                float bw = P.Measure(count, 10.5f, true) + 14;
                var br = new SKRect(right - bw, cy - 9, right, cy + 9);
                bool any = !searchBusy && searchHits.Count > 0;
                if (any) P.FillGradient(br, 9, Theme.Accent.A(0.85f), Theme.AccentTo.A(0.85f), horizontal: true);
                else P.Fill(br, 9, Theme.CtlHot);
                P.Text(count, br.MidX, cy, 10.5f, any ? Theme.OnAccent : Theme.Dim, true, 0);
                right = br.Left - 8;
            }
            float w = ui.TypedText("search", P.Fit(query, right - tx, 12.5f), tx, cy, 12.5f, Theme.Text);
            if (searchFocus) ui.Caret("search", tx + w + 2, cy, 15, Theme.AccentHot);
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
        P.Text(dir ? (id == 0 ? L.T("ROOT") : L.T("FOLDER")) : L.T("FILE"), x, y, 10.5f, Theme.Accent, true);
        y += 22;
        foreach (var line in P.Wrap(id == 0 ? ix.RootPath : ix.Name[id], w, 15, true).Take(3)) { P.Text(line, x, y, 15, Theme.Text, true); y += 20; }
        y += 4;
        P.Text(Theme.Bytes(ix.Size[id]), x, y, 22, Theme.Text, true);
        y += 22;
        if (id != 0)
        {
            double share = ix.Size[0] == 0 ? 0 : (double)ix.Size[id] / ix.Size[0];
            P.Text(L.F("{0:P1} of {1}", share, P.Fit(ix.Name[0], 140, 11.5f)), x, y, 11.5f, Theme.Dim);
            y += 18;
        }
        if (dir)
            foreach (var line in P.Wrap(ix.Partial ? L.T("Partial result: only the largest items are listed") : L.P(ix.ChildCount(id), "{0:N0} item inside|{0:N0} items inside"), w, 11.5f).Take(3))
            { P.Text(line, x, y, 11.5f, Theme.Dim); y += 18; }
        if (id == 0 && ix.Denied > 0) { P.Text(P.Fit(L.F("Folders that could not be read: {0:N0}", ix.Denied), w, 11.5f), x, y, 11.5f, Theme.Warn); y += 18; }
        if (MarkFor(id) is { } mark)
        {
            P.Circle(x + 5, y, 4.5f, MarkColors[Math.Clamp(mark.Color, 0, MarkColors.Length - 1)]);
            var note = mark.Note.Length > 0 ? mark.Note : L.F("{0} mark", MarkColorName(mark.Color));
            foreach (var line in P.Wrap(note, w - 16, 11.5f).Take(3)) { P.Text(line, x + 16, y, 11.5f, Theme.Text.A(0.9f)); y += 17; }
            y += 2;
        }
        DrawGitInfo(id, x, ref y, w);
        y += 8;

        bool heaviest = dir && !InArchive;
        bool fast = id == 0 && CanFastScan;
        if (dir && ix.Partial) { }   // types would be those of the largest files only
        else if (dir) DrawCategories(id, x, ref y, w, r.Bottom - (heaviest ? 110 : 70) - (fast ? 40 : 0));
        else DrawPreview(id, x, ref y, w, r.Bottom - 70);

        float by = r.Bottom - 50;
        float bw = (w - 8) / 2;
        if (heaviest && ui.Button("heaviest", new SKRect(x, by - 40, x + w, by - 8), L.T("Heaviest files…"))) OpenHeaviest(id);
        if (fast && ui.Button("fastscan", new SKRect(x, by - 80, x + w, by - 48), L.T("Fast scan (administrator)"))) FastScan();
        if (ui.Button("reveal", new SKRect(x, by, x + bw, by + 32), dir ? L.T("Open") : L.T("Open file")))
        {
            if (InArchive && dir) FitTo(id, true);
            else if (dir) shell.Open(ix.PathOf(id));
            else OpenFile(ix.PathOf(id));
        }
        if (ui.Button("showin", new SKRect(x + bw + 8, by, x + w, by + 32), L.T("Show in folder")))
            shell.Reveal(InArchive ? ArchiveRoot : ix.PathOf(id));
    }

    void DrawCategories(uint id, float x, ref float y, float w, float bottom)
    {
        P.Text(L.T("BY TYPE"), x, y, 10.5f, Theme.Dim, true);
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
            P.Text(L.T("Counting…"), x, y + 4, 11.5f, Theme.Dim);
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
            P.Text(TypeStats.Display(c.Category), x + 16, y, 12, Theme.Text);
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
        else P.Text(previewBusy ? L.T("Loading preview…") : L.T("No preview"), box.MidX, box.MidY, 11.5f, Theme.Dim, false, 0);
        y = box.Bottom;
    }

    void DrawToasts()
    {
        for (int i = toasts.Count - 1; i >= 0; i--)
        {
            var t = toasts[i];
            // A toast with an action (Undo) stays longer, and does not fade while the pointer is on it. Its age comes
            // from the clock (the window sleeps while it just sits there).
            float life = t.Action != null ? 8 : 4;
            if (t.Born < 0) t.Born = time;
            if (t.Action != null && t.R.Contains(ui.Mx, ui.My)) t.Born = Math.Min(time, t.Born + dt);
            t.T = time - t.Born;
            if (t.T > life) { toasts.RemoveAt(i); continue; }
            if (t.T < 0.2f || t.T > life - 0.5f) Anim.Busy = true;     // fading
            else WakeIn(life - 0.5f - t.T);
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
