// Explo, MIT License. See LICENSE.
using Explo.Analytics;
using Explo.Animation;
using Explo.Core;
using Explo.Rendering;
using Explo.StorageEngine;
using SkiaSharp;

namespace Explo.UI;

/// <summary>
/// Disk timeline: the size of the tab's root over time, from the snapshots Explo keeps after scans (at most
/// hourly) or takes on request; pick two moments to see which folders grew or shrank in between.
/// </summary>
public sealed partial class Stage
{
    TimelineStore? timelineStore;
    TimelineStore Timeline => timelineStore ??= new TimelineStore(ExploPaths.State);

    sealed class TimelineState
    {
        public required Pane Pane;
        public required string Root;
        public List<SizeSnapshot> Points = new();
        public int A, B;                 // indices into Points; B is usually "now"
        public IReadOnlyList<FolderChange> Changes = Array.Empty<FolderChange>();
        public bool Busy = true, Closing;
        public float Scroll;
        public int Dragging = -1;
    }

    TimelineState? timeline;

    /// <summary>After a scan: keeps a snapshot of the sizes (at most one an hour per root).</summary>
    void SnapshotAfterScan(StorageIndex index)
    {
        if (!State.KeepTimeline || index.Method == ScanMethod.Archive) return;
        var store = Timeline;
        Task.Run(() =>
        {
            try { store.Save(TimelineStore.Capture(index, DateTime.UtcNow)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        });
    }

    void OpenTimeline()
    {
        if (ix == null || scanRoot == null) return;
        if (InArchive) { Toast(L.T("The timeline follows folders on disk, not archives.")); return; }
        if (MapUnfinished()) return;
        var t = timeline = new TimelineState { Pane = cur, Root = ix.RootPath };
        LoadTimeline(t);
    }

    void LoadTimeline(TimelineState t)
    {
        t.Busy = true;
        var index = t.Pane.ix!;
        var store = Timeline;
        Task.Run(() =>
        {
            var points = store.LoadAll(t.Root).ToList();
            var now = TimelineStore.Capture(index, DateTime.UtcNow);
            Later(() =>
            {
                if (timeline != t) return;
                // The live index is the last point, unless the newest snapshot is the same moment's.
                if (points.Count == 0 || points[^1].Total != now.Total || points[^1].Files != now.Files) points.Add(now);
                t.Points = points;
                t.B = points.Count - 1;
                t.A = Math.Max(0, points.Count - 2);
                t.Busy = false;
                CompareTimeline(t);
            });
        });
    }

    void CompareTimeline(TimelineState t)
    {
        if (t.Points.Count < 2) { t.Changes = Array.Empty<FolderChange>(); return; }
        int a = Math.Min(t.A, t.B), b = Math.Max(t.A, t.B);
        t.Changes = TimelineStore.Diff(t.Points[a], t.Points[b]);
        t.Scroll = 0;
    }

    void SnapshotNow(TimelineState t)
    {
        var index = t.Pane.ix;
        if (index == null) return;
        var s = TimelineStore.Capture(index, DateTime.UtcNow, manual: true);
        try { Timeline.Save(s); Toast(L.T("Snapshot saved")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Toast(L.F("Could not save the snapshot: {0}", ex.Message)); return; }
        LoadTimeline(t);
    }

    void CloseTimeline() { if (timeline != null) timeline.Closing = true; }

    bool TimelineKey(Keys k)
    {
        if (timeline == null || timeline.Closing) return false;
        var t = timeline;
        switch (k)
        {
            case Keys.Escape: CloseTimeline(); break;
            case Keys.Left: if (t.A > 0) { t.A--; CompareTimeline(t); } break;
            case Keys.Right: if (t.A < t.Points.Count - 1) { t.A++; CompareTimeline(t); } break;
        }
        return true;
    }

    void DrawTimeline()
    {
        if (timeline == null) return;
        var t = timeline;
        var spr = ui.Sp("timeline", 0, 380, 0.8f);
        spr.T = t.Closing ? 0 : 1;
        float s = spr.Step(dt);
        if (Math.Abs(spr.X - spr.T) > 0.002f || Math.Abs(spr.V) > 0.01f) Anim.Busy = true;
        if (t.Busy) Working();
        if (t.Closing && s < 0.02f) { timeline = null; return; }
        float a = Math.Clamp(s, 0, 1);
        P.Fill(new SKRect(0, 0, W, H), 0, new SKColor(0, 0, 0, (byte)(120 * a)));
        float cw = Math.Clamp(W * 0.74f, Math.Min(W - 32, 700), 1400), ch = Math.Clamp(H * 0.82f, Math.Min(H - 32, 460), 1000);
        var r = new SKRect(W / 2 - cw / 2, H / 2 - ch / 2 + (1 - s) * 24, W / 2 + cw / 2, H / 2 + ch / 2 + (1 - s) * 24);
        ui.Block(new SKRect(0, 0, W, H));
        P.Glow(r, 22, 40, 14, new SKColor(0, 0, 0, (byte)(160 * a)));
        P.Glass(r, 22, a);
        if (s < 0.5f || t.Closing) return;

        float x = r.Left + 22, y = r.Top + 30, bx = r.Right - 16;
        SKRect Btn(float w) { var b = new SKRect(bx - w, r.Top + 14, bx, r.Top + 46); bx -= w + 8; return b; }
        if (ui.Button("tl-close", Btn(38), "×", size: 18)) { CloseTimeline(); return; }
        if (ui.Button("tl-snap", Btn(150), L.T("Take snapshot now"), enabled: !t.Busy)) SnapshotNow(t);
        P.Text(L.T("Disk timeline"), x, y - 2, 16, Theme.Text, true);
        P.Text(P.Fit(t.Root, bx - x - 10, 11.5f), x, y + 17, 11.5f, Theme.Dim);
        if (t.Busy) { P.Text(L.T("Reading the history…"), r.MidX, r.MidY, 14, Theme.Dim, false, 0); return; }

        // The chart: total size at each snapshot.
        var chart = new SKRect(r.Left + 24, r.Top + 70, r.Right - 24, r.Top + 70 + Math.Min(220, r.Height * 0.32f));
        P.Fill(chart, 12, new SKColor(0, 0, 0, 80));
        var pts = t.Points;
        if (pts.Count == 1)
            P.Text(L.T("One point so far: Explo keeps a snapshot after each scan (at most hourly), or take one now. Changes show from the second."),
                   chart.MidX, chart.MidY, 12, Theme.Dim, false, 0);
        var plot = new SKRect(chart.Left + 64, chart.Top + 16, chart.Right - 16, chart.Bottom - 26);
        ulong lo = pts.Min(p => p.Total), hi = pts.Max(p => p.Total);
        if (hi == lo) { lo = lo > hi / 10 ? lo - hi / 10 : 0; hi += Math.Max(1, hi / 10); }
        long t0 = pts[0].TakenUtc.Ticks, t1 = Math.Max(t0 + 1, pts[^1].TakenUtc.Ticks);
        float X(int i) => pts.Count == 1 ? plot.MidX : plot.Left + plot.Width * (pts[i].TakenUtc.Ticks - t0) / (float)(t1 - t0);
        float Y(ulong v) => plot.Bottom - plot.Height * (float)((v - lo) / (double)(hi - lo));
        P.Text(Theme.Bytes(hi), plot.Left - 8, plot.Top, 10.5f, Theme.Dim, false, 1);
        P.Text(Theme.Bytes(lo), plot.Left - 8, plot.Bottom, 10.5f, Theme.Dim, false, 1);
        P.Line(plot.Left, plot.Bottom, plot.Right, plot.Bottom, Theme.Line);
        if (pts.Count > 1)
        {
            using var path = new SKPath();
            path.MoveTo(X(0), Y(pts[0].Total));
            for (int i = 1; i < pts.Count; i++) path.LineTo(X(i), Y(pts[i].Total));
            using var pen = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2, Color = Theme.Accent, StrokeJoin = SKStrokeJoin.Round };
            P.C.DrawPath(path, pen);
            // The span compared, shaded.
            int ia = Math.Min(t.A, t.B), ib = Math.Max(t.A, t.B);
            P.Fill(new SKRect(X(ia), plot.Top, Math.Max(X(ia) + 2, X(ib)), plot.Bottom), 0, Theme.Accent.A(0.10f));
        }
        P.Text(pts[0].TakenUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), plot.Left, chart.Bottom - 12, 10.5f, Theme.Dim);
        if (pts.Count > 1) P.Text(pts[^1].TakenUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), plot.Right, chart.Bottom - 12, 10.5f, Theme.Dim, false, 1);
        for (int i = 0; i < pts.Count; i++)
        {
            float px = X(i), py = Y(pts[i].Total);
            bool picked = i == t.A || i == t.B;
            var hit = new SKRect(px - 8, plot.Top, px + 8, plot.Bottom);
            bool hot = ui.Hot(hit);
            P.Circle(px, py, picked ? 5.5f : hot ? 4.5f : 3, picked ? Theme.Accent : pts[i].Manual ? Theme.Ok : Theme.Text.A(0.8f));
            if (hot)
            {
                ui.Cursor = 1;
                var tip = L.P(pts[i].Files, "{1:yyyy-MM-dd HH:mm} · {2} · {0:N0} file|{1:yyyy-MM-dd HH:mm} · {2} · {0:N0} files", pts[i].TakenUtc.ToLocalTime(), Theme.Bytes(pts[i].Total));
                float tw = P.Measure(tip, 11) + 20;
                var tr = new SKRect(Math.Clamp(px - tw / 2, chart.Left, chart.Right - tw), plot.Top - 2, 0, plot.Top + 20);
                tr.Right = tr.Left + tw;
                P.Fill(tr, 10, new SKColor(20, 20, 28, 230));
                P.Text(tip, tr.MidX, tr.MidY, 11, Theme.Text, false, 0);
                // A click picks the earlier moment of the comparison (the later stays the newest point).
                if (ui.Pressed && i != t.B) { t.A = i; CompareTimeline(t); }
            }
        }

        // The comparison: which folders changed between the two moments.
        float ly = chart.Bottom + 26;
        if (pts.Count > 1)
        {
            var pa = pts[Math.Min(t.A, t.B)]; var pb = pts[Math.Max(t.A, t.B)];
            long delta = (long)pb.Total - (long)pa.Total;
            string head = $"{pa.TakenUtc.ToLocalTime():yyyy-MM-dd HH:mm}  →  {pb.TakenUtc.ToLocalTime():yyyy-MM-dd HH:mm}   ·   " +
                          $"{(delta >= 0 ? "+" : "−")}{Theme.Bytes((ulong)Math.Abs(delta))}   ·   " +
                          L.P(Math.Abs(pb.Files - pa.Files), "{1}{0:N0} file|{1}{0:N0} files", pb.Files - pa.Files >= 0 ? "+" : "−");
            P.Text(head, r.Left + 24, ly, 12.5f, Theme.Text, true);
            P.Text(L.T("click a point or ← → for the earlier moment"), r.Right - 24, ly, 11, Theme.Dim, false, 1);
        }
        var list = new SKRect(r.Left + 16, ly + 16, r.Right - 16, r.Bottom - 16);
        P.Fill(list, 12, new SKColor(0, 0, 0, 70));
        if (pts.Count > 1 && t.Changes.Count == 0) P.Text(L.T("No folder changed size between these two moments"), list.MidX, list.MidY, 12.5f, Theme.Dim, false, 0);
        long maxAbs = t.Changes.Count == 0 ? 1 : t.Changes.Max(c => Math.Abs(c.Delta));
        const float Row = 28;
        float maxScroll = Math.Max(0, t.Changes.Count * Row - list.Height + 8);
        if (list.Contains(mx, my) && ui.Wheel != 0) { t.Scroll = Math.Clamp(t.Scroll - ui.Wheel * 60, 0, maxScroll); ui.Wheel = 0; }
        t.Scroll = Math.Clamp(t.Scroll, 0, maxScroll);
        P.C.Save();
        P.C.ClipRect(list);
        var index = t.Pane.ix;
        for (int i = (int)(t.Scroll / Row); i < t.Changes.Count; i++)
        {
            float ry = list.Top + 4 + i * Row - t.Scroll;
            if (ry > list.Bottom) break;
            var c = t.Changes[i];
            var row = new SKRect(list.Left + 6, ry, list.Right - 6, ry + Row);
            bool hot = ui.Hot(row) && list.Contains(mx, my);
            if (hot) { P.Fill(row, 6, Theme.CtlHot.A(0.7f)); ui.Cursor = 1; }
            bool grew = c.Delta > 0;
            var col = grew ? Theme.Warn : Theme.Ok;
            float barMax = row.Width * 0.22f, bw = Math.Max(2, barMax * (float)(Math.Abs(c.Delta) / (double)maxAbs));
            float mid = row.Left + 8 + barMax;
            P.Fill(grew ? new SKRect(mid, row.MidY - 5, mid + bw * 0.5f, row.MidY + 5) : new SKRect(mid - bw * 0.5f, row.MidY - 5, mid, row.MidY + 5), 3, col.A(0.8f));
            bool known = c.Path.Count(ch => ch == '/') + 1 <= TimelineStore.AlwaysDepth;   // always recorded at this depth
            string label = c.Appeared ? "  " + (known ? L.T("(new)") : L.T("(new, or newly large)")) : c.Vanished ? "  " + (known ? L.T("(gone)") : L.T("(gone, or now small)")) : "";
            P.Text(P.Fit(c.Path.Replace('/', Path.DirectorySeparatorChar) + label, row.Width - barMax * 1.5f - 200, 12), mid + barMax * 0.6f, row.MidY, 12, Theme.Text);
            P.Text($"{(grew ? "+" : "−")}{Theme.Bytes((ulong)Math.Abs(c.Delta))}", row.Right - 110, row.MidY, 12, col, true, 1);
            P.Text(Theme.Bytes(c.After), row.Right - 10, row.MidY, 11, Theme.Dim, false, 1);
            if (hot && ui.Pressed) ui.Active = "tlc" + c.Path;
            if (ui.Active == "tlc" + c.Path && ui.Released && hot && index != null
                && index.Find(Path.Combine(t.Root, c.Path.Replace('/', Path.DirectorySeparatorChar))) is uint id)
            {
                var pane = t.Pane;
                CloseTimeline();
                On(pane, () => Reveal(id));
            }
        }
        P.C.Restore();
    }

    // ---------- headless helpers (tests, screenshots) ----------

    public void TimelineForShot() => Later(OpenTimeline);
    public bool TimelineBusy { get { lock (Sync) return timeline?.Busy ?? false; } }
    public int TimelinePoints { get { lock (Sync) return timeline?.Points.Count ?? -1; } }
    public IReadOnlyList<FolderChange> TimelineChanges { get { lock (Sync) return timeline?.Changes ?? Array.Empty<FolderChange>(); } }
    public void TimelineSnapshotForTest() => Later(() => { if (timeline != null) SnapshotNow(timeline); });
}
