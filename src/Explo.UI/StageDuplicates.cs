// Explo, MIT License. See LICENSE.
using Explo.Animation;
using Explo.Core;
using Explo.FileSystem;
using Explo.Rendering;
using SkiaSharp;

namespace Explo.UI;

/// <summary>
/// Duplicate finder: files with identical contents under a folder, grouped, largest waste first. Marked copies
/// go to the Recycle Bin through the operation queue (Undo works); every group always keeps at least one file,
/// and a file that changed since it was read is left alone.
/// </summary>
public sealed partial class Stage
{
    sealed class DupesState
    {
        public required Pane Pane;
        public required uint Scope;
        public required string ScopePath;
        public CancellationTokenSource Cts = new();
        public DuplicateProgress Progress;
        public DuplicateReport? Report;
        public string? Error;
        public bool Busy = true;
        public readonly HashSet<string> Marked = new(StringComparer.OrdinalIgnoreCase);
        public float Scroll;
        public int MinSizeStep = 1;
        public bool Closing;
    }

    DupesState? dupes;
    static readonly long[] MinSizes = { 1, 1024, 100 * 1024, 1024 * 1024, 10 * 1024 * 1024 };
    const float DupGroupRow = 34, DupFileRow = 28;

    /// <summary>Looks for duplicate files under <paramref name="folder"/> of the current tab.</summary>
    void FindDuplicates(uint folder)
    {
        if (ix == null) return;
        if (InArchive) { Toast(L.T("Duplicates are found on disk: extract the archive first.")); return; }
        if (MapUnfinished()) return;
        if (!ix.IsDir(folder)) folder = ix.Parent[folder];
        var d = dupes = new DupesState { Pane = cur, Scope = folder, ScopePath = ix.PathOf(folder), MinSizeStep = dupes?.MinSizeStep ?? 1 };
        RunDuplicates(d);
    }

    void RunDuplicates(DupesState d)
    {
        d.Cts.Cancel();
        d.Cts = new CancellationTokenSource();
        d.Busy = true; d.Report = null; d.Error = null; d.Marked.Clear(); d.Scroll = 0;
        var index = d.Pane.ix!;
        var candidates = new List<DuplicateCandidate>();
        long min = MinSizes[d.MinSizeStep];
        // Files under the folder, from the index (no disk access yet).
        var stack = new Stack<uint>(); stack.Push(d.Scope);
        while (stack.Count > 0)
        {
            var id = stack.Pop();
            foreach (var k in index.ChildIds(id))
            {
                if (!index.IsAlive(k)) continue;
                if (index.IsDir(k)) stack.Push(k);
                else if ((long)index.Size[k] >= min) candidates.Add(new DuplicateCandidate(k, index.PathOf(k), (long)index.Size[k]));
            }
        }
        var ct = d.Cts.Token;
        var identity = PlatformServices.Get<IFileIdentity>();
        var progress = new SyncProgressOf<DuplicateProgress>(p => { d.Progress = p; Host?.Frame(); });
        Task.Run(() =>
        {
            try
            {
                var report = DuplicateFinder.Find(candidates, min, identity, progress, ct);
                Later(() => { if (dupes == d && !ct.IsCancellationRequested) { d.Report = report; d.Busy = false; } });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Later(() => { if (dupes == d) { d.Error = ex.Message; d.Busy = false; } }); }
        });
    }

    sealed class SyncProgressOf<T>(Action<T> a) : IProgress<T> { public void Report(T v) => a(v); }

    void CloseDuplicates()
    {
        if (dupes == null) return;
        dupes.Cts.Cancel();
        dupes.Closing = true;
    }

    /// <summary>Marks every file but one in each group; <paramref name="keep"/> picks the one that stays.</summary>
    void MarkAllButOne(Func<IReadOnlyList<DuplicateFile>, DuplicateFile> keep)
    {
        if (dupes?.Report is not { } r) return;
        dupes.Marked.Clear();
        foreach (var g in r.Groups)
        {
            var stay = keep(g.Files);
            foreach (var f in g.Files) if (!ReferenceEquals(f, stay)) dupes.Marked.Add(f.Path);
        }
    }

    void TrashMarked()
    {
        var d = dupes;
        if (d?.Report is not { } r || d.Marked.Count == 0) return;
        // Every group keeps at least one copy: never offer to remove all of them.
        foreach (var g in r.Groups)
            if (g.Files.All(f => d.Marked.Contains(f.Path)))
            {
                Toast(L.F("Every copy of \"{0}\" is marked: leave at least one.", Path.GetFileName(g.Files[0].Path)));
                return;
            }
        var marked = r.Groups.SelectMany(g => g.Files).Where(f => d.Marked.Contains(f.Path)).ToList();
        var changed = marked.Where(f => !DuplicateFinder.Unchanged(f)).ToList();
        var go = marked.Except(changed).Select(f => f.Path).ToArray();
        if (changed.Count > 0) Toast(L.P(changed.Count, "{0:N0} item changed since it was compared and was left alone.|{0:N0} items changed since they were compared and were left alone."));
        if (go.Length == 0) return;
        long freed = marked.Except(changed).Sum(f => f.Size);
        void Done()
        {
            // The removed copies leave the list; groups with one file left are no longer duplicates.
            d.Report = new DuplicateReport
            {
                Groups = r.Groups.Select(g => g with { Files = g.Files.Where(f => !go.Contains(f.Path, NameRules.PathComparer)).ToList() })
                                 .Where(g => g.Files.Count > 1).ToList(),
                FilesLooked = r.FilesLooked, BytesHashed = r.BytesHashed, CloudSkipped = r.CloudSkipped, Unreadable = r.Unreadable, HardLinks = r.HardLinks,
            };
            d.Marked.Clear();
        }
        if (Ops.Trash != null && go.All(Ops.Trash.CanTrash))
        {
            EnqueueOp(OpKind.Trash, go);
            Toast(L.P(go.Length, "Moving {0:N0} item ({1}) to the {2}|Moving {0:N0} items ({1}) to the {2}", Theme.Bytes((ulong)freed), Ops.Trash.DisplayName));
            Done();
        }
        else
            Confirm(L.T("Delete duplicates permanently?"), L.P(go.Length, "{0:N0} item ({1}) can't go to the {2} and will be deleted permanently. This cannot be undone.|{0:N0} items ({1}) can't go to the {2} and will be deleted permanently. This cannot be undone.", Theme.Bytes((ulong)freed), Bin),
                    L.T("Delete"), danger: true, () => { EnqueueOp(OpKind.Delete, go); Done(); });
    }

    bool DupesKey(Keys k)
    {
        if (dupes == null || dupes.Closing) return false;
        if (k == Keys.Escape) CloseDuplicates();
        return true;   // modal for the keyboard
    }

    void DrawDuplicates()
    {
        if (dupes == null) return;
        var d = dupes;
        var spr = ui.Sp("dupes", 0, 380, 0.8f);
        spr.T = d.Closing ? 0 : 1;
        float t = spr.Step(dt);
        if (Math.Abs(spr.X - spr.T) > 0.002f || Math.Abs(spr.V) > 0.01f) Anim.Busy = true;
        if (d.Busy) Working();
        if (d.Closing && t < 0.02f) { dupes = null; return; }
        float a = Math.Clamp(t, 0, 1);
        P.Fill(new SKRect(0, 0, W, H), 0, new SKColor(0, 0, 0, (byte)(120 * a)));
        float cw = Math.Clamp(W * 0.7f, Math.Min(W - 32, 620), 1300), ch = Math.Clamp(H * 0.8f, Math.Min(H - 32, 420), 1000);
        var r = new SKRect(W / 2 - cw / 2, H / 2 - ch / 2 + (1 - t) * 24, W / 2 + cw / 2, H / 2 + ch / 2 + (1 - t) * 24);
        ui.Block(new SKRect(0, 0, W, H));
        P.Glow(r, 22, 40, 14, new SKColor(0, 0, 0, (byte)(160 * a)));
        P.Glass(r, 22, a);
        if (t < 0.5f || d.Closing) return;
        if (d.Pane.ix == null) { CloseDuplicates(); return; }

        // Header
        float x = r.Left + 22, y = r.Top + 30;
        float bx = r.Right - 16;
        SKRect Btn(float w) { var b = new SKRect(bx - w, r.Top + 14, bx, r.Top + 46); bx -= w + 8; return b; }
        if (ui.Button("dup-close", Btn(38), "×", size: 18)) { CloseDuplicates(); return; }
        int marked = d.Marked.Count;
        string trashLabel = marked == 0 ? L.F("Move marked to {0}", Bin) : L.P(marked, "Move {0:N0} to {1}|Move {0:N0} to {1}", Bin);
        if (ui.Button("dup-trash", Btn(P.Measure(trashLabel, 12.5f) + 28), trashLabel, primary: marked > 0, enabled: marked > 0 && !d.Busy)) TrashMarked();
        string minLabel = L.F("Min size: {0}", Theme.Bytes((ulong)MinSizes[d.MinSizeStep]));
        if (ui.Button("dup-min", Btn(P.Measure(minLabel, 12.5f) + 28), minLabel, enabled: true))
        {
            d.MinSizeStep = (d.MinSizeStep + 1) % MinSizes.Length;
            RunDuplicates(d);
        }
        P.Text(L.T("Duplicate files"), x, y - 2, 16, Theme.Text, true);
        P.Text(P.Fit(d.ScopePath, bx - x - 10, 11.5f), x, y + 17, 11.5f, Theme.Dim);

        var body = new SKRect(r.Left + 16, r.Top + 66, r.Right - 16, r.Bottom - 84);
        P.Fill(body, 14, new SKColor(0, 0, 0, 90));
        if (d.Busy)
        {
            var p = d.Progress;
            string phase = p.Phase switch
            {
                null => L.T("Grouping by size…"),
                "Comparing beginnings and ends" => L.T("Comparing beginnings and ends…"),
                "Comparing whole files" => L.T("Comparing whole files…"),
                _ => L.F("{0}…", p.Phase),
            };
            P.Text(phase, body.MidX, body.MidY - 16, 14, Theme.Text, false, 0);
            if (p.Total > 0)
            {
                var bar = new SKRect(body.MidX - 200, body.MidY + 6, body.MidX + 200, body.MidY + 12);
                P.Fill(bar, 3, Theme.Ctl);
                P.Fill(new SKRect(bar.Left, bar.Top, bar.Left + bar.Width * Math.Clamp(p.Done / (float)p.Total, 0, 1), bar.Bottom), 3, Theme.Accent);
                P.Text(L.F("{0} of {1}", Theme.Bytes((ulong)p.Done), Theme.Bytes((ulong)p.Total)), body.MidX, body.MidY + 30, 11.5f, Theme.Dim, false, 0);
            }
            if (ui.Button("dup-cancel", new SKRect(body.MidX - 50, body.MidY + 50, body.MidX + 50, body.MidY + 80), L.T("Cancel"))) CloseDuplicates();
        }
        else if (d.Error != null) P.Text(L.F("Could not finish: {0}", d.Error), body.MidX, body.MidY, 13, Theme.Warn, false, 0);
        else if (d.Report is { } rep)
        {
            if (rep.Groups.Count == 0) P.Text(L.T("No duplicate files here"), body.MidX, body.MidY, 14, Theme.Dim, false, 0);
            else DrawDuplicateList(d, rep, body);
        }

        // Footer: totals, what was left out, and the marking helpers.
        float fy = r.Bottom - 58;
        if (d.Report is { } rr && !d.Busy)
        {
            string sum = rr.Groups.Count == 0 ? L.P(rr.FilesLooked, "{0:N0} file of equal size compared|{0:N0} files of equal size compared")
                : L.P(rr.Groups.Count, "{0:N0} group|{0:N0} groups") + " · " + L.P(rr.Groups.Sum(g => g.Files.Count), "{0:N0} file|{0:N0} files") + " · " + L.F("{0} reclaimable", Theme.Bytes((ulong)rr.Reclaimable));
            if (marked > 0)
            {
                long sel = rr.Groups.SelectMany(g => g.Files).Where(f => d.Marked.Contains(f.Path)).Sum(f => f.Size);
                sum += " · " + L.F("{0} marked", Theme.Bytes((ulong)sel));
            }
            P.Text(sum, r.Left + 24, fy, 12, Theme.Text, true);
            var left = new List<string>();
            if (rr.CloudSkipped > 0) left.Add(L.P(rr.CloudSkipped, "{0:N0} online-only file not downloaded|{0:N0} online-only files not downloaded"));
            if (rr.HardLinks > 0) left.Add(L.P(rr.HardLinks, "{0:N0} hard link counted once|{0:N0} hard links counted once"));
            if (rr.Unreadable > 0) left.Add(L.P(rr.Unreadable, "{0:N0} unreadable|{0:N0} unreadable"));
            if (left.Count > 0) P.Text(string.Join(" · ", left), r.Left + 24, fy + 20, 11, Theme.Dim);

            float hx = r.Right - 16;
            SKRect H2(float w) { var b = new SKRect(hx - w, r.Bottom - 46, hx, r.Bottom - 16); hx -= w + 8; return b; }
            bool any = rr.Groups.Count > 0;
            if (ui.Button("dup-clear", H2(80), L.T("Clear"), enabled: marked > 0)) d.Marked.Clear();
            if (ui.Button("dup-short", H2(150), L.T("Keep shortest path"), enabled: any)) MarkAllButOne(fs => fs.OrderBy(f => f.Path.Length).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).First());
            if (ui.Button("dup-new", H2(116), L.T("Keep newest"), enabled: any)) MarkAllButOne(fs => fs.OrderByDescending(f => f.ModifiedUtc).First());
            if (ui.Button("dup-old", H2(108), L.T("Keep oldest"), enabled: any)) MarkAllButOne(fs => fs.OrderBy(f => f.ModifiedUtc).First());
            P.Text(L.T("Mark all but one:"), hx - 4, r.Bottom - 31, 11.5f, Theme.Dim, false, 1);
        }
    }

    void DrawDuplicateList(DupesState d, DuplicateReport rep, SKRect body)
    {
        var index = d.Pane.ix!;
        float total = rep.Groups.Sum(g => DupGroupRow + g.Files.Count * DupFileRow);
        float maxScroll = Math.Max(0, total - body.Height + 12);
        if (body.Contains(mx, my) && ui.Wheel != 0) { d.Scroll = Math.Clamp(d.Scroll - ui.Wheel * 60, 0, maxScroll); ui.Wheel = 0; }
        d.Scroll = Math.Clamp(d.Scroll, 0, maxScroll);
        P.C.Save();
        P.ClipCard(body, 14);
        float y = body.Top + 6 - d.Scroll;
        int gi = 0;
        foreach (var g in rep.Groups)
        {
            gi++;
            float gh = DupGroupRow + g.Files.Count * DupFileRow;
            if (y + gh < body.Top) { y += gh; continue; }
            if (y > body.Bottom) break;
            var head = new SKRect(body.Left + 8, y, body.Right - 8, y + DupGroupRow);
            P.Text(P.Fit(Path.GetFileName(g.Files[0].Path), head.Width * 0.5f, 12.5f, true), head.Left + 10, head.MidY + 2, 12.5f, Theme.Text, true);
            P.Text(L.P(g.Files.Count, "{0} copy · {1} each · {2} reclaimable|{0} copies · {1} each · {2} reclaimable", Theme.Bytes((ulong)g.Size), Theme.Bytes((ulong)g.Reclaimable)),
                   head.Right - 10, head.MidY + 2, 11.5f, Theme.Dim, false, 1);
            y += DupGroupRow;
            foreach (var f in g.Files)
            {
                var row = new SKRect(body.Left + 8, y, body.Right - 8, y + DupFileRow);
                bool hot = ui.Hot(row) && body.Contains(mx, my);
                bool on = d.Marked.Contains(f.Path);
                if (hot) P.Fill(row, 7, Theme.CtlHot.A(0.7f));
                var box = new SKRect(row.Left + 12, row.MidY - 7, row.Left + 26, row.MidY + 7);
                P.Stroke(box, 3, on ? Theme.Accent : Theme.Dim, 1.3f);
                if (on)
                {
                    P.FillGradient(box, 3, Theme.Accent, Theme.AccentTo, horizontal: true);
                    P.Line(box.Left + 3, box.MidY, box.Left + 6, box.Bottom - 3, Theme.Bg, 2);
                    P.Line(box.Left + 6, box.Bottom - 3, box.Right - 3, box.Top + 3, Theme.Bg, 2);
                }
                string rel = Path.GetRelativePath(d.ScopePath, f.Path);
                var tc = on ? Theme.Dim : Theme.Text;
                float tw = P.Text(P.Fit(rel, row.Width * 0.7f, 12), row.Left + 36, row.MidY, 12, tc);
                if (on) P.Line(row.Left + 36, row.MidY, row.Left + 36 + tw, row.MidY, Theme.Dim.A(0.7f), 1);
                P.Text(f.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), row.Right - 10, row.MidY, 11, Theme.Dim, false, 1);
                if (hot && ui.Pressed) ui.Active = "dupf" + f.Path;
                if (ui.Active == "dupf" + f.Path && ui.Released && hot)
                {
                    if (mx < box.Right + 6) { if (!d.Marked.Remove(f.Path)) d.Marked.Add(f.Path); }
                    else
                    {
                        // Show it on the map: close the list and go to the file.
                        var key = f.Key;
                        CloseDuplicates();
                        On(d.Pane, () => { if (index.IsAlive(key)) Reveal(key); });
                    }
                }
                if (hot) ui.Cursor = 1;
                y += DupFileRow;
            }
        }
        P.C.Restore();
        if (maxScroll > 0)
        {
            float th = Math.Max(24, body.Height * body.Height / total), ty = body.Top + (body.Height - th) * d.Scroll / maxScroll;
            P.Fill(new SKRect(body.Right - 6, ty, body.Right - 3, ty + th), 1.5f, Theme.Dim.A(0.5f));
        }
    }

    // ---------- headless helpers (tests, screenshots) ----------

    public void FindDuplicatesForShot() => Later(() => FindDuplicates(0));
    public bool DuplicatesBusy { get { lock (Sync) return dupes?.Busy ?? false; } }
    public int DuplicateGroupCount { get { lock (Sync) return dupes?.Report?.Groups.Count ?? -1; } }
    public void MarkDuplicatesKeepingShortestForTest() => Later(() => MarkAllButOne(fs => fs.OrderBy(f => f.Path.Length).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).First()));
    public void MarkAllDuplicatesForTest() => Later(() => { if (dupes?.Report is { } r) foreach (var f in r.Groups.SelectMany(g => g.Files)) dupes.Marked.Add(f.Path); });
    public void TrashMarkedDuplicatesForTest() => Later(TrashMarked);
}
