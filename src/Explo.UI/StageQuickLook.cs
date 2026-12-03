// Explo, MIT License. See LICENSE.
// Quick Look follows UltraExplorer (https://github.com/So2K/UltraExplorer), src/UltraExplorer/QuickPreviewWindow.cs
//   (the file sequence and its previous / next navigation, image zoom about the pointer, the open and open-with
//   actions) and Controls/HoverPreviewCard.cs ("Tap Space for Quick Look"). Copyright (c) 2026 UltraExplorer
//   contributors, MIT License. The glass card and its spring follow Chop (https://github.com/whostea/chop),
//   StageDraw.cs. Copyright (c) 2026 whostea, MIT License.

using Explo.FileSystem;
using Explo.Analytics;
using Explo.Animation;
using Explo.Preview;
using Explo.Rendering;
using SkiaSharp;

namespace Explo.UI;

/// <summary>
/// Space shows the selected item large, over everything, without opening anything: images (zoom and pan),
/// text and code, archive listings, the raw bytes of anything else, a picture from the platform's thumbnail
/// handlers (PDF, video, documents), and a summary for folders. Arrow keys walk through the item's siblings.
/// </summary>
public sealed partial class Stage
{
    sealed class QuickLook
    {
        public Pane Pane = null!;
        public uint Id;
        public string Path = "";
        public PreviewResult? Result;
        public bool Busy;
        public int Gen;
        public CancellationTokenSource? Cts;
        public SKRect From;
        public DateTime? Modified;
        // image
        public double Zoom;
        /// <summary>The image follows the card's size until it is zoomed or panned by hand.</summary>
        public bool Fit = true;
        public float PanX, PanY;
        // text, hex, archives, folders
        public float Scroll, ScrollShown;
        public bool Closing;
        /// <summary>Files: the folder's items in the order shown, and where in them Quick Look is (null on the map).</summary>
        public List<FileItem>? Seq;
        /// <summary>The list Quick Look walks through and selects in (Files, or "Heaviest files" of a map).</summary>
        public FilesView? View;
        public int At;
    }

    QuickLook? ql;
    SKRect qlCard;
    /// <summary>The item Quick Look shows (tests), or null when it is closed.</summary>
    public string? QuickLookPath => ql is { Closing: false } q ? q.Path : null;
    public string? QuickLookKind => ql?.Result?.Kind ?? (ql?.Seq != null ? (ql.Seq[ql.At].IsDirectory ? "folder" : null) : ql != null && ql.Pane.ix != null && ql.Pane.ix.IsDir(ql.Id) ? "folder" : null);
    public bool QuickLookBusy => ql?.Busy == true;

    public void QuickLookForShot() => Later(ToggleQuickLook);

    void ToggleQuickLook()
    {
        if (ql is { Closing: false }) { CloseQuickLook(); return; }
        if (fv is { } fq)
        {
            var seq = fq.Items.ToList();
            int at = fq.IndexOf(fq.Focus);
            if (at < 0) return;
            var fr = at < fq.Rects.Length ? fq.Rects[at] : SKRect.Empty;
            float ox = fq.View.Mode == 1 ? fq.ScrollShown : 0, oy = fq.View.Mode == 1 ? 0 : fq.ScrollShown;
            var from2 = fr.IsEmpty ? new SKRect(W / 2 - 40, H / 2 - 30, W / 2 + 40, H / 2 + 30)
                : new SKRect(fq.Body.Left + fr.Left - ox, fq.Body.Top + fr.Top - oy, fq.Body.Left + fr.Right - ox, fq.Body.Top + fr.Bottom - oy);
            ql = new QuickLook { Pane = cur, From = from2, Seq = seq, View = fq };
            ui.Sp("ql", 0, 380, 0.72f).Snap(0);
            ShowFileInQuickLook(at);
            return;
        }
        if (ix == null) return;
        uint id = selected;
        if (!ix.IsAlive(id)) return;
        var from = drawn.FirstOrDefault(d => d.id == id).r;
        if (from.Width <= 0) from = new SKRect(W / 2 - 40, H / 2 - 30, W / 2 + 40, H / 2 + 30);
        ql = new QuickLook { Pane = cur, From = from };
        ui.Sp("ql", 0, 380, 0.72f).Snap(0);
        ShowInQuickLook(id);
    }

    void CloseQuickLook()
    {
        if (ql == null) return;
        ql.Closing = true;
        ql.Cts?.Cancel();
    }

    void ShowInQuickLook(uint id)
    {
        var q = ql!;
        var index = q.Pane.ix;
        if (index == null || !index.IsAlive(id)) return;
        q.Cts?.Cancel();
        q.Result?.Dispose(); q.Result = null;
        q.Id = id; q.Path = index.PathOf(id); q.Zoom = 0; q.Fit = true; q.PanX = q.PanY = 0; q.Scroll = q.ScrollShown = 0; q.Modified = null;
        int gen = ++q.Gen;
        // Walking through Quick Look moves the selection with it, as in a file list.
        On(q.Pane, () => Select(id));
        string path = q.Path;
        bool dir = index.IsDir(id);
        var cts = q.Cts = new CancellationTokenSource();
        q.Busy = true;
        Task.Run(() =>
        {
            PreviewResult? r = null;
            DateTime? when = null;
            try
            {
                var local = dir ? path : ArchiveCache.Local(path, cts.Token, 256L << 20);
                when = dir ? Directory.GetLastWriteTime(path) : local != null ? File.GetLastWriteTime(local) : null;
                if (!dir && local != null) r = previews.Load(local, 2048, cts.Token, full: true);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
            Later(() =>
            {
                if (ql != q || q.Gen != gen) { r?.Dispose(); return; }
                q.Result = r; q.Modified = when; q.Busy = false;
            });
        });
    }

    /// <summary>Files: shows item <paramref name="at"/> of the sequence (and selects it in the tab).</summary>
    void ShowFileInQuickLook(int at)
    {
        var q = ql!;
        if (q.Seq == null || at < 0 || at >= q.Seq.Count) return;
        var it = q.Seq[at];
        q.Cts?.Cancel();
        q.Result?.Dispose(); q.Result = null;
        q.At = at; q.Path = it.Path; q.Zoom = 0; q.Fit = true; q.PanX = q.PanY = 0; q.Scroll = q.ScrollShown = 0;
        q.Modified = it.ModifiedUtc == default ? null : it.ModifiedUtc.ToLocalTime();
        int gen = ++q.Gen;
        OnFiles(q.Pane, q.View!, () => FilesSelectPath(it.Path, reveal: true));
        if (it.IsDirectory) { q.Busy = false; return; }
        string path = it.Path;
        var cts = q.Cts = new CancellationTokenSource();
        q.Busy = true;
        Task.Run(() =>
        {
            PreviewResult? r = null;
            try { r = previews.Load(path, 2048, cts.Token, full: true); }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
            Later(() =>
            {
                if (ql != q || q.Gen != gen) { r?.Dispose(); return; }
                q.Result = r; q.Busy = false;
            });
        });
    }

    /// <summary>The item's siblings in the order they are drawn (largest first).</summary>
    IReadOnlyList<uint> QuickLookSequence(QuickLook q)
    {
        var index = q.Pane.ix!;
        if (q.Id == 0 || !index.IsAlive(q.Id)) return new[] { q.Id };
        return index.ChildIds(index.Parent[q.Id]);
    }

    void QuickLookStep(int dir)
    {
        if (ql is not { Closing: false } q) return;
        if (q.Seq != null) { int to = q.At + dir; if (to >= 0 && to < q.Seq.Count) ShowFileInQuickLook(to); return; }
        if (q.Pane.ix == null) return;
        var seq = QuickLookSequence(q);
        int i = IndexOf(seq, q.Id);
        int n = i + dir;
        if (i < 0 || n < 0 || n >= seq.Count) return;
        ShowInQuickLook(seq[n]);
    }

    bool QuickLookKey(Keys k)
    {
        if (ql is not { Closing: false } q) return false;
        float page = Math.Max(60, qlCard.Height - 160);
        switch (k)
        {
            case Keys.Escape: case Keys.Space: CloseQuickLook(); return true;
            case Keys.Left: case Keys.Up when q.Result?.Kind is not ("text" or "hex" or "archive"): QuickLookStep(-1); return true;
            case Keys.Right: case Keys.Down when q.Result?.Kind is not ("text" or "hex" or "archive"): QuickLookStep(1); return true;
            case Keys.Up: q.Scroll -= 60; return true;
            case Keys.Down: q.Scroll += 60; return true;
            case Keys.PageUp: q.Scroll -= page; return true;
            case Keys.PageDown: q.Scroll += page; return true;
            case Keys.Home: q.Scroll = 0; return true;
            case Keys.End: q.Scroll = float.MaxValue; return true;
            case Keys.Enter when q.Seq != null:
            {
                var it = q.Seq[q.At];
                var pane = q.Pane;
                CloseQuickLook();
                OnFiles(pane, q.View!, () => FilesOpen(it));
                return true;
            }
            case Keys.Enter:
                if (q.Pane.ix != null && q.Pane.ix.IsDir(q.Id)) { var id = q.Id; CloseQuickLook(); On(q.Pane, () => { Select(id); FitTo(id, true); }); }
                else { var path = q.Path; var pane = q.Pane; CloseQuickLook(); On(pane, () => OpenFile(path)); }
                return true;
            case Keys.C when ctrl: Host?.CopyText(q.Path); Toast(L.T("Path copied")); return true;
        }
        return true;   // Quick Look is modal for the keyboard
    }

    void DrawQuickLook()
    {
        if (ql == null) return;
        var q = ql;
        var spr = ui.Sp("ql", 0, 380, 0.72f);
        spr.T = q.Closing ? 0 : 1;
        float t = spr.Step(dt);
        if (Math.Abs(spr.X - spr.T) > 0.002f || Math.Abs(spr.V) > 0.01f) Anim.Busy = true;
        if (q.Closing && t < 0.02f) { q.Result?.Dispose(); ql = null; return; }
        if (q.Busy) Working();
        float a = Math.Clamp(t, 0, 1);

        P.Fill(new SKRect(0, 0, W, H), 0, new SKColor(0, 0, 0, (byte)(120 * a)));
        float cw = Math.Clamp(W * 0.74f, Math.Min(W - 32, 560), 1500), ch = Math.Clamp(H * 0.80f, Math.Min(H - 32, 420), 1100);
        var final = new SKRect(W / 2 - cw / 2, H / 2 - ch / 2, W / 2 + cw / 2, H / 2 + ch / 2);
        // The card grows out of the item it shows, with the spring's overshoot.
        var r = new SKRect(Lerp(q.From.Left, final.Left, t), Lerp(q.From.Top, final.Top, t), Lerp(q.From.Right, final.Right, t), Lerp(q.From.Bottom, final.Bottom, t));
        qlCard = final;
        ui.Block(new SKRect(0, 0, W, H));
        P.Glow(r, 22, 40, 14, new SKColor(0, 0, 0, (byte)(160 * a)));
        P.Glass(r, 22, a);
        if (t < 0.6f || q.Closing) return;
        float ca = Math.Clamp((t - 0.6f) / 0.3f, 0, 1);

        var index = q.Pane.ix;
        bool dir; string name; ulong itemBytes;
        if (q.Seq != null)
        {
            var fit = q.Seq[q.At];
            dir = fit.IsDirectory; name = fit.Name; itemBytes = (ulong)Math.Max(0, fit.Size);
        }
        else
        {
            if (index == null || !index.IsAlive(q.Id)) { CloseQuickLook(); return; }
            dir = index.IsDir(q.Id);
            name = q.Id == 0 ? index.RootPath : index.Name[q.Id];
            itemBytes = index.Size[q.Id];
        }

        // Header: what it is, how big, when it changed; actions on the right.
        float x = r.Left + 22, y = r.Top + 30;
        var dot = dir ? Theme.Accent : q.Seq != null ? Theme.Hues[CategoryHue(name)] : TypeColor(q.Id);
        P.Circle(x + 5, y, 5, dot.A(ca));
        float bx = r.Right - 16;
        SKRect Btn(float w) { var b = new SKRect(bx - w, r.Top + 14, bx, r.Top + 46); bx -= w + 8; return b; }
        if (ui.Button("ql-close", Btn(38), "×", size: 18)) { CloseQuickLook(); return; }
        if (q.Seq == null && ui.Button("ql-reveal", Btn(116), L.T("Show in folder"))) shell.Reveal(q.Pane.isArchive ? q.Pane.scanRoot! : q.Path);
        if (q.Result?.Image != null && ui.Button("ql-fit", Btn(58), L.T("Fit"), on: q.Fit)) { q.Fit = true; q.Zoom = 0; }
        if (!dir && shell.CanOpenWith && ui.Button("ql-openwith", Btn(100), L.T("Open with…"))) { var path = q.Path; if (ArchiveCache.IsInside(path)) WithLocal(path, "Opening", local => Host?.OpenWith(local)); else Host?.OpenWith(path); }
        if (ui.Button("ql-open", Btn(dir ? 92 : 70), dir ? L.T("Go there") : L.T("Open"), primary: true)) { QuickLookKey(Keys.Enter); if (ql == null || ql.Closing) return; }
        int count = q.Seq?.Count ?? QuickLookSequence(q).Count;
        int at = q.Seq != null ? q.At : IndexOf(QuickLookSequence(q), q.Id);
        if (count > 1)
        {
            if (ui.Button("ql-next", Btn(38), "›", enabled: at >= 0 && at + 1 < count, size: 18)) QuickLookStep(1);
            if (ui.Button("ql-prev", Btn(38), "‹", enabled: at > 0, size: 18)) QuickLookStep(-1);
        }
        float nameW = bx - x - 30;
        P.Text(P.Fit(name, nameW, 16, true), x + 18, y - 2, 16, Theme.Text.A(ca), true);
        string dims = q.Seq != null && q.Result?.Image is { } qi ? "  ·  " + (Thumbs.Dimensions(q.Path) is { } dd ? $"{dd.Width} × {dd.Height}" : $"{qi.Width} × {qi.Height}") : "";
        string kind = dir ? L.T("Folder") : q.Seq != null ? TypeOf(q.Seq[q.At]) : TypeStats.Display(TypeStats.CategoryOf(name));
        string sub = (dir && q.Seq != null ? kind : $"{Theme.Bytes(itemBytes)}  ·  {kind}") + dims +
                     (q.Modified is { } m ? "  ·  " + L.F("modified {0:yyyy-MM-dd HH:mm}", m) : "") + (count > 1 && at >= 0 ? "  ·  " + L.F("{0} of {1:N0}", at + 1, count) : "");
        P.Text(P.Fit(sub, nameW, 11.5f), x + 18, y + 17, 11.5f, Theme.Dim.A(ca));

        var body = new SKRect(r.Left + 16, r.Top + 66, r.Right - 16, r.Bottom - 44);
        P.Fill(body, 14, new SKColor(0, 0, 0, (byte)(90 * ca)));
        bool overBody = body.Contains(mx, my);
        P.C.Save();
        P.ClipCard(body, 14);
        if (dir && q.Seq != null) P.Text(L.T("Folder: press Enter to open it"), body.MidX, body.MidY, 13, Theme.Dim, false, 0);
        else if (dir) DrawQuickLookFolder(q, body);
        else if (q.Result?.Image is { } img) DrawQuickLookImage(q, img, body, overBody);
        else if (q.Result?.Text is { } text) DrawQuickLookLines(q, body, overBody, TextLines(q, text), mono: true, numbers: true);
        else if (q.Result?.Entries is { } entries) DrawQuickLookArchive(q, entries, body, overBody);
        else if (q.Result?.Bytes is { } bytes) DrawQuickLookLines(q, body, overBody, HexLines(q, bytes), mono: true, numbers: false);
        else P.Text(q.Busy ? L.T("Loading…") : L.T("No preview for this file"), body.MidX, body.MidY, 13, Theme.Dim, false, 0);
        P.C.Restore();

        // Footer: facts about the file, and the keys.
        float fx = r.Left + 24, fy = r.Bottom - 22;
        if (q.Result != null)
            foreach (var (k, v) in q.Result.Details)
            {
                fx += P.Text(L.T(k), fx, fy, 11, Theme.Dim) + 6;
                fx += P.Text(v, fx, fy, 11, Theme.Text, true) + 18;
            }
        if (q.Result?.Truncated == true) fx += P.Text(L.T("beginning of the file"), fx, fy, 11, Theme.Warn) + 18;
        P.Text(L.T("Space / Esc close  ·  ← → previous / next  ·  Enter open"), r.Right - 22, fy, 11, Theme.Dim.A(0.8f), false, 1);

        // A click outside the card closes it.
        if (ui.Pressed && !r.Contains(mx, my)) CloseQuickLook();
    }

    static float Lerp(float a, float b, float t) => a + (b - a) * t;

    void DrawQuickLookImage(QuickLook q, SKImage img, SKRect body, bool over)
    {
        float fit = Math.Min((body.Width - 24) / img.Width, (body.Height - 24) / img.Height);
        fit = Math.Min(fit, 4);
        if (q.Fit || q.Zoom <= 0) { q.Zoom = fit; q.PanX = q.PanY = 0; }
        if (over && wheel != 0)
        {
            q.Fit = false;
            // Zoom about the pointer (UltraExplorer's ZoomAt): the point under it stays put.
            double nz = Math.Clamp(q.Zoom * Math.Pow(1.25, wheel), fit * 0.5, 16);
            float cx = body.MidX + q.PanX, cy = body.MidY + q.PanY;
            float rx = (float)((mx - cx) / q.Zoom), ry = (float)((my - cy) / q.Zoom);
            q.PanX += (float)(rx * q.Zoom - rx * nz); q.PanY += (float)(ry * q.Zoom - ry * nz);
            q.Zoom = nz;
            wheel = 0;
        }
        if (over && ui.Down && ui.Active == null) { if (ui.Pressed) ui.Active = "ql-pan"; }
        if (ui.Active == "ql-pan" && ui.Down && (mx != qlPanX || my != qlPanY)) { q.Fit = false; q.PanX += mx - qlPanX; q.PanY += my - qlPanY; ui.Cursor = 3; }
        // Double-click: actual pixels, or back to fitting the card.
        if (over && ui.Double) { bool toFit = !q.Fit && Math.Abs(q.Zoom - 1) < 1e-3; q.Fit = toFit; q.Zoom = toFit ? fit : 1; q.PanX = q.PanY = 0; }
        qlPanX = mx; qlPanY = my;
        float w = (float)(img.Width * q.Zoom), h = (float)(img.Height * q.Zoom);
        var dst = new SKRect(body.MidX + q.PanX - w / 2, body.MidY + q.PanY - h / 2, body.MidX + q.PanX + w / 2, body.MidY + q.PanY + h / 2);
        // A checkerboard shows where the picture is transparent.
        P.C.Save();
        P.C.ClipRect(dst);
        for (float yy = dst.Top; yy < dst.Bottom; yy += 12)
            for (float xx = dst.Left + (((int)((yy - dst.Top) / 12)) % 2) * 12; xx < dst.Right; xx += 24)
                if (xx + 12 > body.Left && xx < body.Right && yy + 12 > body.Top && yy < body.Bottom)
                    P.Fill(new SKRect(xx, yy, xx + 12, yy + 12), 0, new SKColor(255, 255, 255, 14));
        P.C.Restore();
        using var paint = new SKPaint { FilterQuality = q.Zoom > 2 ? SKFilterQuality.None : SKFilterQuality.High, IsAntialias = true };
        P.C.DrawImage(img, dst, paint);
        P.Text($"{q.Zoom * 100:0}%", body.Right - 12, body.Bottom - 14, 11, Theme.Dim, false, 1);
    }

    float qlPanX, qlPanY;
    string[]? qlLines; object? qlLinesFor;

    string[] TextLines(QuickLook q, string text)
    {
        if (qlLinesFor != (object)text) { qlLines = text.Replace("\t", "    ").Replace("\r\n", "\n").Split('\n'); qlLinesFor = text; }
        return qlLines!;
    }

    string[] HexLines(QuickLook q, byte[] b)
    {
        if (qlLinesFor == (object)b) return qlLines!;
        var lines = new string[(b.Length + 15) / 16];
        var sb = new System.Text.StringBuilder(80);
        for (int i = 0; i < lines.Length; i++)
        {
            sb.Clear();
            sb.Append((i * 16).ToString("X8")).Append("  ");
            for (int j = 0; j < 16; j++)
            {
                int k = i * 16 + j;
                sb.Append(k < b.Length ? b[k].ToString("X2") : "  ").Append(j == 7 ? "  " : " ");
            }
            sb.Append(' ');
            for (int j = 0; j < 16 && i * 16 + j < b.Length; j++) { byte c = b[i * 16 + j]; sb.Append(c is >= 32 and < 127 ? (char)c : '·'); }
            lines[i] = sb.ToString();
        }
        qlLines = lines; qlLinesFor = b;
        return lines;
    }

    void ScrollQuickLook(QuickLook q, SKRect body, bool over, float contentH)
    {
        if (over && wheel != 0) { q.Scroll -= wheel * 60; wheel = 0; }
        q.Scroll = Math.Clamp(q.Scroll, 0, Math.Max(0, contentH - body.Height + 24));
        q.ScrollShown = Anim.To(q.ScrollShown, q.Scroll, 20, dt);
        if (Math.Abs(q.ScrollShown - q.Scroll) < 0.5f) q.ScrollShown = q.Scroll; else Anim.Busy = true;
        if (contentH > body.Height)
        {
            // A thin scroll thumb on the right.
            float th = Math.Max(24, body.Height * body.Height / contentH);
            float ty = body.Top + (body.Height - th) * (q.ScrollShown / Math.Max(1, contentH - body.Height + 24));
            P.Fill(new SKRect(body.Right - 6, ty, body.Right - 3, ty + th), 2, SKColors.White.A(0.18f));
        }
    }

    void DrawQuickLookLines(QuickLook q, SKRect body, bool over, string[] lines, bool mono, bool numbers)
    {
        const float LineH = 18, Fs = 12.5f;
        ScrollQuickLook(q, body, over, lines.Length * LineH + 20);
        float gutter = numbers ? P.MonoWidth(11) * Math.Max(3, lines.Length.ToString().Length) + 24 : 14;
        int first = Math.Max(0, (int)((q.ScrollShown - 10) / LineH));
        float maxChars = (body.Width - gutter - 16) / P.MonoWidth(Fs);
        for (int i = first; i < lines.Length; i++)
        {
            float y = body.Top + 18 + i * LineH - q.ScrollShown;
            if (y > body.Bottom + LineH) break;
            if (numbers) P.Mono((i + 1).ToString(), body.Left + 12, y, 11, Theme.Dim.A(0.6f));
            var s = lines[i];
            if (s.Length > maxChars) s = s[..Math.Max(0, (int)maxChars - 1)] + "…";
            P.Mono(s, body.Left + gutter, y, Fs, Theme.Text.A(0.92f));
        }
    }

    void DrawQuickLookArchive(QuickLook q, IReadOnlyList<ArchiveEntry> entries, SKRect body, bool over)
    {
        const float RowH = 26;
        ScrollQuickLook(q, body, over, (entries.Count + 1) * RowH + 16);
        float colSize = body.Right - 200, colPacked = body.Right - 90;
        float hy = body.Top + 18 - q.ScrollShown;
        P.Text(L.T("NAME"), body.Left + 16, hy, 10.5f, Theme.Dim, true);
        P.Text(L.T("SIZE"), colSize + 70, hy, 10.5f, Theme.Dim, true, 1);
        P.Text(L.T("PACKED"), colPacked + 70, hy, 10.5f, Theme.Dim, true, 1);
        int first = Math.Max(0, (int)(q.ScrollShown / RowH) - 1);
        for (int i = first; i < entries.Count; i++)
        {
            float y = body.Top + 18 + (i + 1) * RowH - q.ScrollShown;
            if (y > body.Bottom + RowH) break;
            var e = entries[i];
            // The folder part of the entry's path dim, its own name bright (archives need not list their folders).
            string full = e.Name.TrimEnd('/');
            int cut = full.LastIndexOf('/');
            string folder = cut >= 0 ? full[..(cut + 1)] : "", leaf = full[(cut + 1)..];
            float lx = body.Left + 16;
            if (e.IsFolder) P.Fill(new SKRect(lx, y - 5, lx + 12, y + 5), 2, Theme.Accent.A(0.8f));
            else P.Circle(lx + 6, y, 4, Theme.Hues[CategoryHue(leaf)]);
            float room = colSize - lx - 40, tx = lx + 20;
            if (folder.Length > 0)
            {
                string f = P.Fit(folder, Math.Max(0, room * 0.6f), 12.5f);
                tx += P.Text(f, tx, y, 12.5f, Theme.Dim);
            }
            P.Text(P.Fit(leaf, lx + 20 + room - tx, 12.5f, e.IsFolder), tx, y, 12.5f, Theme.Text, e.IsFolder);
            if (!e.IsFolder)
            {
                P.Text(Theme.Bytes((ulong)Math.Max(0, e.Size)), colSize + 70, y, 11.5f, Theme.Dim, false, 1);
                P.Text(e.Packed < 0 ? "—" : Theme.Bytes((ulong)e.Packed), colPacked + 70, y, 11.5f, Theme.Dim, false, 1);
            }
        }
    }

    /// <summary>A folder: its size, what it holds by type, and its largest items (a click looks at one).</summary>
    void DrawQuickLookFolder(QuickLook q, SKRect body)
    {
        var index = q.Pane.ix!;
        uint id = q.Id;
        float x = body.Left + 24, y = body.Top + 34, w = Math.Min(420, body.Width * 0.4f);
        P.Text(Theme.Bytes(index.Size[id]), x, y, 30, Theme.Text, true);
        y += 30;
        int count = index.ChildCount(id);
        P.Text(L.P(count, "{0:N0} item directly inside|{0:N0} items directly inside"), x, y, 12, Theme.Dim);
        y += 30;
        On(q.Pane, () => DrawCategories(id, x, ref y, w, body.Bottom - 20));

        float lx = x + w + 40, lw = body.Right - 24 - lx, ly = body.Top + 26;
        if (lw < 160) return;
        P.Text(L.T("LARGEST INSIDE"), lx, ly, 10.5f, Theme.Dim, true);
        ly += 20;
        ulong top = Math.Max(1UL, index.Size[id]);
        foreach (var c in index.ChildIds(id))
        {
            if (ly > body.Bottom - 24) break;
            var row = new SKRect(lx - 8, ly - 13, lx + lw, ly + 13);
            bool hot = row.Contains(mx, my);
            if (hot) { P.Fill(row, 8, Theme.CtlHot.A(0.7f)); ui.Cursor = 1; if (ui.Pressed) ui.Active = "ql-row" + c; }
            if (ui.Active == "ql-row" + c && ui.Released && hot) { ShowInQuickLook(c); return; }
            bool cdir = index.IsDir(c);
            float frac = (float)((double)index.Size[c] / top);
            P.Fill(new SKRect(lx, ly + 8, lx + (lw - 8) * frac, ly + 10), 1, (cdir ? Theme.Accent : TypeColor(c)).A(0.7f));
            if (cdir) P.Fill(new SKRect(lx, ly - 5, lx + 12, ly + 5), 2, Theme.Accent.A(0.85f));
            else P.Circle(lx + 6, ly, 4, TypeColor(c));
            string size = Theme.Bytes(index.Size[c]);
            float sw = P.Measure(size, 11);
            P.Text(P.Fit(index.Name[c], lw - sw - 40, 12.5f, cdir), lx + 20, ly - 1, 12.5f, Theme.Text, cdir);
            P.Text(size, lx + lw - 8, ly - 1, 11, Theme.Dim, false, 1);
            ly += 30;
        }
    }
}
