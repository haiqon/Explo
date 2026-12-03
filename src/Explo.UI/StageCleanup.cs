// Explo, MIT License. See LICENSE.
using Explo.Analytics;
using Explo.Animation;
using Explo.FileSystem;
using Explo.Rendering;
using SkiaSharp;

namespace Explo.UI;

/// <summary>
/// Smart cleanup: what can go under a folder, by category (caches and junk checked, rebuildable build output
/// and things to review not), with what each costs to remove. Checked categories go to the Recycle Bin
/// through the operation queue, after a confirmation that names anything that has to be rebuilt.
/// </summary>
public sealed partial class Stage
{
    sealed class CleanupState
    {
        public required Pane Pane;
        public required uint Scope;
        public required string ScopePath;
        public CancellationTokenSource Cts = new();
        public IReadOnlyList<CleanupCategory>? Categories;
        public readonly HashSet<string> On = new();
        public string? Shown;
        public float Scroll;
        public bool Busy = true, Closing;
        public string? Error;
    }

    CleanupState? cleanup;
    const float CleanCatRow = 58, CleanItemRow = 26;

    void OpenCleanup(uint folder)
    {
        if (ix == null) return;
        if (InArchive) { Toast(L.T("Archives open read-only: there is nothing to clean up inside one.")); return; }
        if (MapUnfinished()) return;
        if (!ix.IsDir(folder)) folder = ix.Parent[folder];
        var c = cleanup = new CleanupState { Pane = cur, Scope = folder, ScopePath = ix.PathOf(folder) };
        RunCleanup(c);
    }

    void RunCleanup(CleanupState c)
    {
        c.Cts.Cancel();
        c.Cts = new CancellationTokenSource();
        c.Busy = true; c.Categories = null; c.Error = null;
        var index = c.Pane.ix!;
        var ct = c.Cts.Token;
        Task.Run(() =>
        {
            try
            {
                var cats = CleanupScanner.Scan(index, c.Scope, DateTime.Now, ct);
                Later(() =>
                {
                    if (cleanup != c || ct.IsCancellationRequested) return;
                    c.Categories = cats; c.Busy = false;
                    c.On.Clear();
                    foreach (var k in cats) if (k.DefaultOn) c.On.Add(k.Id);
                    c.Shown = cats.FirstOrDefault()?.Id;
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Later(() => { if (cleanup == c) { c.Error = ex.Message; c.Busy = false; } }); }
        });
    }

    void CloseCleanup()
    {
        if (cleanup == null) return;
        cleanup.Cts.Cancel();
        cleanup.Closing = true;
    }

    bool CleanupKey(Keys k)
    {
        if (cleanup == null || cleanup.Closing) return false;
        if (k == Keys.Escape) CloseCleanup();
        return true;
    }

    void RemoveChecked()
    {
        var c = cleanup;
        if (c?.Categories is not { } cats || c.Pane.ix is not { } index) return;
        var chosen = cats.Where(k => c.On.Contains(k.Id) && k.Items.Count > 0).ToList();
        if (chosen.Count == 0) return;
        var ids = chosen.SelectMany(k => k.Items).Distinct().Where(index.IsAlive).ToList();
        var paths = ids.Select(index.PathOf).Where(NameRules.Exists).ToArray();
        if (paths.Length == 0) { Toast(L.T("Those items are already gone.")); return; }
        ulong bytes = 0; foreach (var i in ids) bytes += index.Size[i];
        void Go()
        {
            if (Ops.Trash != null && paths.All(Ops.Trash.CanTrash)) EnqueueOp(OpKind.Trash, paths);
            else EnqueueOp(OpKind.Delete, paths);
            foreach (var k in chosen) { k.Items.Clear(); k.Bytes = 0; }
            c.On.Clear();
        }
        var rebuild = chosen.Where(k => k.Safety != CleanupSafety.Safe).Select(k => k.DisplayTitle).ToList();
        bool toTrash = Ops.Trash != null && paths.All(Ops.Trash.CanTrash);
        string body = toTrash
            ? L.P(paths.Length, "{0:N0} item ({1}) will be moved to the {2} (Undo brings them back).|{0:N0} items ({1}) will be moved to the {2} (Undo brings them back).", Theme.Bytes(bytes), Ops.Trash!.DisplayName)
            : L.P(paths.Length, "{0:N0} item ({1}) will be moved permanently: this cannot be undone.|{0:N0} items ({1}) will be moved permanently: this cannot be undone.", Theme.Bytes(bytes));
        if (rebuild.Count > 0) body += " " + L.F("Includes: {0}.", string.Join(", ", rebuild));
        if (rebuild.Count == 0 && toTrash) Go();
        else Confirm(toTrash ? L.T("Clean up?") : L.T("Delete permanently?"), body, toTrash ? L.F("Move to {0}", Ops.Trash!.DisplayName) : L.T("Delete"), danger: !toTrash || rebuild.Count > 0, Go);
    }

    void DrawCleanup()
    {
        if (cleanup == null) return;
        var c = cleanup;
        var spr = ui.Sp("cleanup", 0, 380, 0.8f);
        spr.T = c.Closing ? 0 : 1;
        float t = spr.Step(dt);
        if (Math.Abs(spr.X - spr.T) > 0.002f || Math.Abs(spr.V) > 0.01f) Anim.Busy = true;
        if (c.Busy) Working();
        if (c.Closing && t < 0.02f) { cleanup = null; return; }
        float a = Math.Clamp(t, 0, 1);
        P.Fill(new SKRect(0, 0, W, H), 0, new SKColor(0, 0, 0, (byte)(120 * a)));
        float cw = Math.Clamp(W * 0.74f, Math.Min(W - 32, 700), 1400), ch = Math.Clamp(H * 0.8f, Math.Min(H - 32, 440), 1000);
        var r = new SKRect(W / 2 - cw / 2, H / 2 - ch / 2 + (1 - t) * 24, W / 2 + cw / 2, H / 2 + ch / 2 + (1 - t) * 24);
        ui.Block(new SKRect(0, 0, W, H));
        P.Glow(r, 22, 40, 14, new SKColor(0, 0, 0, (byte)(160 * a)));
        P.Glass(r, 22, a);
        if (t < 0.5f || c.Closing) return;
        var index = c.Pane.ix;
        if (index == null) { CloseCleanup(); return; }

        float x = r.Left + 22, y = r.Top + 30, bx = r.Right - 16;
        SKRect Btn(float w) { var b = new SKRect(bx - w, r.Top + 14, bx, r.Top + 46); bx -= w + 8; return b; }
        if (ui.Button("cl-close", Btn(38), "×", size: 18)) { CloseCleanup(); return; }
        if (ui.Button("cl-rescan", Btn(84), L.T("Rescan"), enabled: !c.Busy)) RunCleanup(c);
        P.Text(L.T("Clean up"), x, y - 2, 16, Theme.Text, true);
        P.Text(P.Fit(c.ScopePath, bx - x - 10, 11.5f), x, y + 17, 11.5f, Theme.Dim);

        var body = new SKRect(r.Left + 16, r.Top + 66, r.Right - 16, r.Bottom - 64);
        if (c.Busy) { P.Text(L.T("Looking for what can go…"), body.MidX, body.MidY, 14, Theme.Dim, false, 0); return; }
        if (c.Error != null) { P.Text(L.F("Could not finish: {0}", c.Error), body.MidX, body.MidY, 13, Theme.Warn, false, 0); return; }
        var cats = c.Categories!;
        if (cats.All(k => k.Items.Count == 0)) { P.Text(L.T("Nothing to clean up here"), body.MidX, body.MidY, 14, Theme.Dim, false, 0); return; }

        // Categories on the left, the items of the one picked on the right.
        float split = body.Left + Math.Min(460, body.Width * 0.46f);
        var left = new SKRect(body.Left, body.Top, split - 8, body.Bottom);
        var right = new SKRect(split + 8, body.Top, body.Right, body.Bottom);
        float cy = left.Top;
        foreach (var k in cats)
        {
            var row = new SKRect(left.Left, cy, left.Right, cy + CleanCatRow - 6);
            if (row.Bottom > left.Bottom) break;
            bool shown = c.Shown == k.Id, on = c.On.Contains(k.Id), empty = k.Items.Count == 0;
            bool hot = ui.Hot(row);
            P.Fill(row, 12, hot && !shown ? Theme.CtlHot.A(0.7f) : new SKColor(0, 0, 0, 70));
            if (shown) P.Highlight(row, 12, 1);
            var box = new SKRect(row.Left + 12, row.Top + 12, row.Left + 26, row.Top + 26);
            P.Stroke(box, 3, on ? Theme.Accent : Theme.Dim, 1.3f);
            if (on)
            {
                P.FillGradient(box, 3, Theme.Accent, Theme.AccentTo, horizontal: true);
                P.Line(box.Left + 3, box.MidY, box.Left + 6, box.Bottom - 3, Theme.Bg, 2);
                P.Line(box.Left + 6, box.Bottom - 3, box.Right - 3, box.Top + 3, Theme.Bg, 2);
            }
            var tag = k.Safety switch { CleanupSafety.Safe => (L.T("safe"), Theme.Ok), CleanupSafety.Rebuildable => (L.T("rebuildable"), Theme.Warn), _ => (L.T("review"), Theme.Dim) };
            string size = empty ? L.T("cleaned") : Theme.Bytes(k.Bytes);
            float sw = P.Measure(size, 12.5f, true);
            P.Text(P.Fit(k.DisplayTitle, row.Width - sw - 60, 12.5f, true), row.Left + 36, row.Top + 19, 12.5f, empty ? Theme.Dim : Theme.Text, true);
            P.Text(size, row.Right - 12, row.Top + 19, 12.5f, Theme.Text, true, 1);
            float tw = P.Measure(tag.Item1, 10.5f) + 12;
            var tr = new SKRect(row.Left + 36, row.Top + 31, row.Left + 36 + tw, row.Top + 45);
            P.Fill(tr, 7, tag.Item2.A(0.18f));
            P.Text(tag.Item1, tr.MidX, tr.MidY, 10.5f, tag.Item2, false, 0);
            P.Text(Items(k.Items.Count), tr.Right + 8, tr.MidY, 11, Theme.Dim);
            if (hot) ui.Cursor = 1;
            if (hot && ui.Pressed) ui.Active = "clc" + k.Id;
            if (ui.Active == "clc" + k.Id && ui.Released && hot)
            {
                if (mx < box.Right + 8 && !empty) { if (!c.On.Remove(k.Id)) c.On.Add(k.Id); }
                else { c.Shown = k.Id; c.Scroll = 0; }
            }
            cy += CleanCatRow;
        }

        // The picked category: what it is, then its items, largest first.
        if (cats.FirstOrDefault(k => k.Id == c.Shown) is { } sk)
        {
            P.Fill(right, 12, new SKColor(0, 0, 0, 70));
            float ty = right.Top + 20;
            foreach (var line in P.Wrap(sk.DisplayWhy, right.Width - 28, 12).Take(3)) { P.Text(line, right.Left + 14, ty, 12, Theme.Dim); ty += 18; }
            var list = new SKRect(right.Left + 6, ty + 4, right.Right - 6, right.Bottom - 6);
            float total = sk.Items.Count * CleanItemRow;
            float maxScroll = Math.Max(0, total - list.Height);
            if (list.Contains(mx, my) && ui.Wheel != 0) { c.Scroll = Math.Clamp(c.Scroll - ui.Wheel * 60, 0, maxScroll); ui.Wheel = 0; }
            c.Scroll = Math.Clamp(c.Scroll, 0, maxScroll);
            P.C.Save();
            P.C.ClipRect(list);
            int first = (int)(c.Scroll / CleanItemRow);
            for (int i = first; i < sk.Items.Count && i < first + (int)(list.Height / CleanItemRow) + 2; i++)
            {
                uint id = sk.Items[i];
                if (!index.IsAlive(id)) continue;
                float ry = list.Top + i * CleanItemRow - c.Scroll;
                var row = new SKRect(list.Left, ry, list.Right, ry + CleanItemRow);
                bool hot = ui.Hot(row) && list.Contains(mx, my);
                if (hot) { P.Fill(row, 6, Theme.CtlHot.A(0.7f)); ui.Cursor = 1; }
                string rel = Path.GetRelativePath(c.ScopePath, index.PathOf(id));
                string sz = Theme.Bytes(index.Size[id]);
                P.Text(P.Fit(rel, row.Width - P.Measure(sz, 11) - 30, 11.5f), row.Left + 8, row.MidY, 11.5f, Theme.Text);
                P.Text(sz, row.Right - 8, row.MidY, 11, Theme.Dim, false, 1);
                if (hot && ui.Pressed) ui.Active = "cli" + id;
                if (ui.Active == "cli" + id && ui.Released && hot)
                {
                    var pane = c.Pane;
                    CloseCleanup();
                    On(pane, () => { if (index.IsAlive(id)) Reveal(id); });
                }
            }
            P.C.Restore();
        }

        // Footer: what the checked categories add up to, and the one action.
        ulong sel = 0; int n = 0;
        foreach (var k in cats) if (c.On.Contains(k.Id)) { sel += k.Bytes; n += k.Items.Count; }
        float fy = r.Bottom - 32;
        P.Text(n == 0 ? L.T("Check the categories to clean up") : L.P(n, "{0:N0} item checked · {1}|{0:N0} items checked · {1}", Theme.Bytes(sel)), r.Left + 24, fy, 12.5f, Theme.Text, true);
        string label = Ops.Trash != null ? L.F("Move to {0}", Ops.Trash.DisplayName) : L.T("Delete…");
        var gb = new SKRect(r.Right - 16 - (P.Measure(label, 12.5f) + 32), r.Bottom - 48, r.Right - 16, r.Bottom - 16);
        if (ui.Button("cl-go", gb, label, primary: n > 0, enabled: n > 0)) RemoveChecked();
    }

    // ---------- headless helpers (tests, screenshots) ----------

    public void CleanupForShot() => Later(() => OpenCleanup(0));
    public bool CleanupBusy { get { lock (Sync) return cleanup?.Busy ?? false; } }
    public IReadOnlyList<(string Id, int Items, ulong Bytes, bool On)> CleanupCategories
    {
        get { lock (Sync) return cleanup?.Categories?.Select(k => (k.Id, k.Items.Count, k.Bytes, cleanup.On.Contains(k.Id))).ToList() ?? new(); }
    }
    public void CleanupToggleForTest(string id) => Later(() => { if (cleanup != null && !cleanup.On.Remove(id)) cleanup.On.Add(id); });
    public void CleanupRemoveForTest() => Later(RemoveChecked);
    public bool DialogOpen { get { lock (Sync) return dialogs.Count > 0; } }
}
