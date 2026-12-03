// Explo, MIT License. See LICENSE.
using Explo.FileSystem;
using Explo.Rendering;
using Explo.Shell;
using SkiaSharp;

namespace Explo.UI;

/// <summary>
/// Two panes in one Files tab: each side has its own folder, history, selection, sorting and view; one is active
/// (F6 switches) and the address bar, commands, search and preview work on it. Copy or move to the other pane,
/// or drag between them; the operations go to the shared queue with their paths fixed.
/// </summary>
public sealed partial class Stage
{
    /// <summary>Two panes in the active Files tab (tests).</summary>
    public bool FilesDual => active.Dual;
    /// <summary>The active side of a two-pane tab: 0 left, 1 right (tests).</summary>
    public int FilesSide => active.side;
    /// <summary>The folder of the other pane (tests).</summary>
    public string? FilesOtherLocation => active.FilesOther?.Location;
    public IReadOnlyList<string> FilesOtherNames => active.FilesOther?.Items.Select(i => i.Name).ToArray() ?? Array.Empty<string>();
    public bool FilesOtherBusy => active.FilesOther is { } f && f.Loading;
    public void FilesToggleDualForTest() => Later(() => { if (InFiles) FilesToggleDual(); });
    /// <summary>Adds an item of the active pane to its selection (shots).</summary>
    public void FilesAddToSelectionForShot(string name) => Later(() =>
    {
        if (fv?.Items.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase)) is { } it) { fv.Sel.Add(it.Path); fv.Focus = it.Path; }
    });
    public void FilesToOtherForTest(bool move) => Later(() => { if (InFiles) FilesToOther(move); });

    /// <summary>Opens or closes the second pane. Closing keeps the active pane's folder on screen.</summary>
    void FilesToggleDual()
    {
        var p = cur;
        if (p.filesA == null) return;
        if (!p.Dual)
        {
            var from = p.files!;
            string loc = from.IsBin ? from.Location : from.SearchMode ? from.SearchRoot : from.Location;
            var b = new FilesView();
            p.files2 = b;
            OnFiles(p, b, () => FilesGo(loc));
            // The new pane is where the user goes next (to pick the destination).
            p.side = 1;
            return;
        }
        var keep = p.files!;
        var drop = p.FilesOther!;
        FilesCloseSide(drop);
        p.filesA = keep;
        p.files2 = null;
        p.side = 0;
    }

    /// <summary>F6: the other pane becomes the active one.</summary>
    void FilesSwitchSide()
    {
        var p = cur;
        if (!p.Dual) return;
        var f = p.files!;
        f.Editing = false; f.SearchFocus = false;
        p.side ^= 1;
    }

    /// <summary>Copies or moves the selection of the active pane into the other pane's folder.</summary>
    void FilesToOther(bool move)
    {
        var f = fv!;
        var o = cur.FilesOther;
        if (o == null || f.IsBin) return;
        var paths = FilesSelectedPaths();
        if (paths.Length == 0) { Toast(L.T("Select the items to copy or move first")); return; }
        if (o.IsBin || o.SearchMode || AddressBar.IsServer(o.Location) || o.Error != FolderError.None)
        {
            Toast(L.T("The other pane does not show a folder to put them in"));
            return;
        }
        if (move && FilesReadOnly()) return;
        string target = o.Location;
        // A folder never goes into itself or one of its own subfolders.
        if (paths.FirstOrDefault(s => SamePath(s, target) || NameRules.IsInside(target, s)) is { } inside)
        {
            Toast(L.F("\"{0}\" cannot be put inside itself.", Path.GetFileName(Path.TrimEndingDirectorySeparator(inside))));
            return;
        }
        // Both panes on the same folder: moving there does nothing; copying makes copies beside them, as Explorer does.
        if (move && paths.All(s => AddressBar.Parent(s) is { } d && SamePath(d, target)))
        {
            Toast(L.T("Both panes show the same folder: nothing to move"));
            return;
        }
        var op = EnqueueOp(move ? OpKind.Move : OpKind.Copy, paths, target);
        filesOps[op.Id] = cur;
    }

    // ---------- drawing ----------

    /// <summary>The ids of controls inside a list, kept apart for the two panes.</summary>
    string FSide => filesCtx != null && cur.Dual ? (ReferenceEquals(filesCtx, cur.files2) ? "#2" : "#1") : "";

    void DrawFilesDual(Pane p, SKRect r, bool interactive)
    {
        const float gap = 10;
        float w = r.Width - gap;
        float lw = Math.Clamp(w * p.dualSplit, 220, Math.Max(220, w - 220));
        var left = new SKRect(r.Left, r.Top, r.Left + lw, r.Bottom);
        var right = new SKRect(left.Right + gap, r.Top, r.Right, r.Bottom);
        for (int side = 0; side < 2; side++)
        {
            var s = side == 0 ? p.filesA! : p.files2!;
            var rect = side == 0 ? left : right;
            // A press anywhere in a pane makes it the active one (before the list sees the press).
            if (interactive && ui.Hot(rect) && (ui.Pressed || rPressed || mPressed) && p.side != side)
            {
                p.files!.Editing = false; p.files.SearchFocus = false;
                p.side = side;
            }
            int k = side;
            OnFiles(p, s, () => DrawFilesSide(p, s, k, rect, interactive));
        }
        FilesSplitter("dualsplit", new SKRect(left.Right, r.Top, right.Left, r.Bottom), v => p.dualSplit = Math.Clamp((v - r.Left - gap / 2) / w, 0.2f, 0.8f));
    }

    void DrawFilesSide(Pane p, FilesView s, int side, SKRect r, bool interactive)
    {
        bool act = p.side == side;
        var head = new SKRect(r.Left, r.Top, r.Right, r.Top + 30);
        var body = new SKRect(r.Left, head.Bottom + 4, r.Right, r.Bottom);
        P.Glass(head, 10, 1, act ? Theme.Accent.A(0.75f) : null);
        float cy = head.MidY, x = head.Left + 12;
        FolderGlyph(x + 7, cy, 8, s.IsBin ? Theme.Dim : FolderTint);
        x += 22;
        string count = L.P(s.Items.Count, "{0:N0} item|{0:N0} items");
        float cw = P.Measure(count, 11);
        P.Text(count, head.Right - 12, cy, 11, Theme.Dim, false, 1);
        string title = s.Title;
        float tw = P.Text(P.Fit(title, Math.Max(40, (head.Right - 24 - cw - x) * 0.5f), 12.5f, true), x, cy, 12.5f, act ? Theme.Text : Theme.Text.A(0.7f), true);
        // The full path after the name, its end kept when it does not fit.
        if (!s.IsBin)
        {
            string where = s.SearchMode ? s.SearchRoot : s.Location;
            float room = head.Right - 24 - cw - (x + tw + 10);
            if (room > 40) P.Text(FitStart(where, room, 11), x + tw + 10, cy, 11, Theme.Dim.A(act ? 1 : 0.7f));
        }
        if (act) P.Fill(new SKRect(head.Left + 10, head.Bottom - 2.5f, head.Right - 10, head.Bottom - 1), 1, Theme.AccentHot.A(0.9f));
        // Files dropped on the pane's title go into its folder.
        if (dragOver && head.Contains(mx, my) && !s.IsBin && !s.SearchMode && !AddressBar.IsServer(s.Location)) DropTargetPath = s.Location;
        DrawFilesList(s, body, interactive);
        if (act) P.Stroke(body, 14, Theme.Accent.A(0.5f), 1.4f);
    }

    /// <summary>A path cut at its start ("…\Projects\Explo") when it does not fit.</summary>
    string FitStart(string s, float maxW, float size)
    {
        if (P.Measure(s, size) <= maxW) return s;
        // The shortest cut that fits: the width falls with every character, so halving finds it.
        int lo = 1, hi = s.Length;
        while (lo < hi)
        {
            int m = (lo + hi) / 2;
            if (P.Measure("…" + s[m..], size) <= maxW) hi = m; else lo = m + 1;
        }
        return "…" + s[lo..];
    }
}
