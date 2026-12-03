// Explo, MIT License. See LICENSE.
using System.Collections.Concurrent;
using System.Globalization;
using Explo.Animation;
using Explo.FileSystem;
using Explo.Rendering;
using Explo.Shell;
using SkiaSharp;

namespace Explo.UI;

/// <summary>
/// Drawing and pointer input of a Files tab: toolbar (history, breadcrumb address bar, search), command bar,
/// navigation pane, the folder in details / list / thumbnails, the preview pane and the status bar. Readability
/// first: plain rows, real icons and thumbnails; the glass and accent stay on the frames and controls.
/// </summary>
public sealed partial class Stage
{
    const float FRow = 28, FHeader = 30, FToolbar = 36, FStatus = 26;
    static readonly SKColor FolderTint = new(236, 190, 92);

    // ---------- layout ----------

    void DrawFiles(Pane p, bool interactive)
    {
        var f = p.files!;
        if (navLoadedAt < -50 || time - navLoadedAt > 20) RefreshPlaces();
        var a = p.Area;
        float y = a.Top;
        var toolbar = new SKRect(a.Left, y, a.Right, y + FToolbar);
        y += FToolbar + 8;
        var commands = new SKRect(a.Left, y, a.Right, y + 34);
        y += 34 + 8;
        var status = new SKRect(a.Left, a.Bottom - FStatus, a.Right, a.Bottom);
        float navW = (float)Math.Clamp(State.NavWidth, 160, Math.Max(160, a.Width * 0.35f));
        bool showPreview = State.PreviewPane && a.Width > 760;
        float pvW = showPreview ? (float)Math.Clamp(State.PreviewWidth, 220, Math.Max(220, a.Width * 0.4f)) : 0;
        var nav = new SKRect(a.Left, y, a.Left + navW, status.Top - 8);
        var list = new SKRect(nav.Right + 8, y, a.Right - (showPreview ? pvW + 8 : 0), status.Top - 8);
        var prev = showPreview ? new SKRect(list.Right + 8, y, a.Right, status.Top - 8) : SKRect.Empty;

        // The task list sits over the window; under it nothing of the tab reacts to the pointer.
        bool underTasks = tasksOpen && tasksR.Contains(mx, my);
        bool wasEnabled = ui.Enabled;
        if (underTasks) { ui.Enabled = false; interactive = false; }
        if (heavyPick != null)
        {
            // Picking the destination for "Heaviest files": a bar over the status bar.
            var bar = new SKRect(a.Left, status.Top - 52, a.Right, status.Top - 8);
            nav.Bottom = list.Bottom = bar.Top - 8;
            if (showPreview) prev.Bottom = bar.Top - 8;
            DrawHeaviestPick(f, bar);
            if (active != p) { ui.Enabled = wasEnabled; return; }   // back to the list
        }
        DrawFilesToolbar(f, toolbar);
        DrawFilesCommands(f, commands);
        DrawFilesNav(f, nav);
        if (p.Dual) DrawFilesDual(p, list, interactive);
        else DrawFilesList(f, list, interactive);
        if (showPreview) DrawFilesPreview(f, prev);
        ui.Enabled = wasEnabled;
        DrawFilesStatus(f, status);
        // The edges between panes can be dragged.
        if (underTasks) return;
        FilesSplitter("navsplit", new SKRect(nav.Right, nav.Top, list.Left, nav.Bottom), v => State.NavWidth = Math.Clamp(v - a.Left, 160, a.Width * 0.35f));
        if (showPreview) FilesSplitter("pvsplit", new SKRect(list.Right, prev.Top, prev.Left, prev.Bottom), v => State.PreviewWidth = Math.Clamp(a.Right - v, 220, a.Width * 0.4f));
        if (f.SearchFocus || f.Editing) ui.NextWake = Math.Min(ui.NextWake, 0.5f);
    }

    void FilesSplitter(string id, SKRect r, Action<float> set)
    {
        bool hot = ui.Hot(r);
        if (hot) ui.Cursor = 3;
        if (hot && ui.Pressed) ui.Active = id;
        if (ui.Active == id && ui.Down) { set(mx); ui.Cursor = 3; }
    }

    // ---------- toolbar ----------

    void DrawFilesToolbar(FilesView f, SKRect r)
    {
        float x = r.Left, y0 = r.Top, y1 = r.Bottom;
        SKRect B(float w) { var b = new SKRect(x, y0, x + w, y1); x += w + 6; return b; }
        var back = B(36); var fwd = B(36); var up = B(36); var refresh = B(36);
        if (ui.Button("f-back", back, "", enabled: f.History.CanBack)) FilesBack();
        Arrow(back, -1, f.History.CanBack);
        if (ui.Button("f-fwd", fwd, "", enabled: f.History.CanForward)) FilesForward();
        Arrow(fwd, 1, f.History.CanForward);
        bool canUp = f.SearchMode || !f.IsBin && AddressBar.Parent(f.Location) != null;
        if (ui.Button("f-up", up, "", enabled: canUp)) FilesUp();
        ArrowUp(up, canUp);
        if (ui.Button("f-refresh", refresh, "")) { if (f.SearchMode) FilesStartSearch(); else FilesLoad(); RefreshPlaces(); }
        RefreshGlyph(refresh, f.Loading);
        if (ui.Hot(back)) Tip(back, L.T("Back  Alt+←"));
        else if (ui.Hot(fwd)) Tip(fwd, L.T("Forward  Alt+→"));
        else if (ui.Hot(up)) Tip(up, L.T("Up  Alt+↑"));
        else if (ui.Hot(refresh)) Tip(refresh, L.T("Refresh  F5"));
        // History menus on right-click, as in Explorer.
        if (ui.Hot(back) && rPressed && f.History.CanBack) HistoryMenu(back, -1);
        if (ui.Hot(fwd) && rPressed && f.History.CanForward) HistoryMenu(fwd, 1);

        float searchW = Math.Clamp(r.Width * 0.24f, 180, 320);
        var addr = new SKRect(x + 4, y0, r.Right - searchW - 8, y1);
        var search = new SKRect(addr.Right + 8, y0, r.Right, y1);
        DrawAddressBar(f, addr);
        DrawFilesSearch(f, search);
    }

    void HistoryMenu(SKRect at, int dir)
    {
        var f = fv!;
        var m = new MenuState { X = at.Left, Y = at.Bottom + 4 };
        var list = dir < 0 ? f.History.BackList.Reverse().Take(12).ToList() : f.History.ForwardList.Take(12).ToList();
        for (int i = 0; i < list.Count; i++)
        {
            int steps = dir * (i + 1);
            string label = list[i] == Places.RecycleBin ? Bin : P.Fit(list[i], MenuW - 30, 12.5f);
            m.Items.Add(new MenuItem { Label = label, Run = () => { if (f.History.Go(steps) is { } p) FilesGo(p, record: false); } });
        }
        menu = m;
    }

    void Arrow(SKRect b, int dir, bool on)
    {
        var c = on ? (ui.Hot(b) ? Theme.Text : Theme.Text.A(0.85f)) : Theme.Dim.A(0.5f);
        float cx = b.MidX, cy = b.MidY;
        float tip = cx + 6 * dir;
        P.Line(cx - 6 * dir, cy, tip, cy, c, 1.6f);
        P.Line(tip, cy, tip - 5 * dir, cy - 5, c, 1.6f);
        P.Line(tip, cy, tip - 5 * dir, cy + 5, c, 1.6f);
    }

    void ArrowUp(SKRect b, bool on)
    {
        var c = on ? Theme.Text.A(0.85f) : Theme.Dim.A(0.5f);
        float cx = b.MidX, cy = b.MidY;
        P.Line(cx, cy + 6, cx, cy - 6, c, 1.6f);
        P.Line(cx, cy - 6, cx - 5, cy - 1, c, 1.6f);
        P.Line(cx, cy - 6, cx + 5, cy - 1, c, 1.6f);
    }

    void RefreshGlyph(SKRect b, bool busy)
    {
        float cx = b.MidX, cy = b.MidY;
        float start = busy ? time * 360 % 360 : -60;
        if (busy) Anim.Busy = true;
        var pen = P.Stroker(1.6f, Theme.Text.A(0.85f), SKStrokeCap.Round);
        P.C.DrawArc(new SKRect(cx - 6, cy - 6, cx + 6, cy + 6), start, 290, false, pen);
        double a = (start + 290) * Math.PI / 180;
        float ex = cx + 6 * (float)Math.Cos(a), ey = cy + 6 * (float)Math.Sin(a);
        P.Circle(ex, ey, 2, Theme.Text.A(0.85f));
    }

    void DrawAddressBar(FilesView f, SKRect r)
    {
        bool hot = ui.Hot(r);
        float focus = ui.Sp("f-addr").To(f.Editing ? 1 : 0, dt);
        P.Well(r, 10, hot ? 1 : 0, focus);
        float cy = r.MidY, x = r.Left + 10;
        if (f.Editing)
        {
            if (hot) ui.Cursor = 2;
            string shown = P.Fit(f.EditText, r.Width - 30, 12.5f);
            if (filesEditAll && f.EditText.Length > 0)
            {
                float w = P.Measure(shown, 12.5f);
                P.Fill(new SKRect(x - 2, cy - 9, x + w + 2, cy + 9), 3, Theme.Accent.A(0.35f));
            }
            float tw = P.Text(shown, x, cy, 12.5f, Theme.Text);
            ui.Caret("f-addr", x + tw + 1, cy, 15, Theme.AccentHot);
            // A click elsewhere ends editing.
            if (ui.Pressed && !r.Contains(mx, my)) f.Editing = false;
            return;
        }
        // Breadcrumbs: the place's icon, then each folder, the last ones kept when it does not fit.
        FolderGlyph(x + 8, cy, 9, f.IsBin ? Theme.Dim : FolderTint);
        x += 24;
        var crumbs = f.IsBin ? new List<Crumb> { new(Bin, Places.RecycleBin) } :
                     f.SearchMode ? AddressBar.Crumbs(f.SearchRoot).Append(new Crumb(L.F("Search results for \"{0}\"", f.Query), "")).ToList() :
                     AddressBar.Crumbs(f.Location).ToList();
        float room = r.Right - 10 - x;
        float sep = 18;
        var widths = crumbs.Select((c, i) => P.Measure(c.Label, 12.5f, i == crumbs.Count - 1) + 14).ToList();
        int first = 0;
        float total = widths.Sum() + sep * Math.Max(0, crumbs.Count - 1);
        while (first < crumbs.Count - 1 && total > room - 24) { total -= widths[first] + sep; first++; }
        if (first > 0) { x += P.Text("…", x, cy, 12.5f, Theme.Dim) + 6; }
        bool onCrumb = false;
        for (int i = first; i < crumbs.Count; i++)
        {
            var c = crumbs[i];
            float w = Math.Min(widths[i], r.Right - 10 - x);
            if (w < 20) break;
            var cr = new SKRect(x, r.Top + 4, x + w, r.Bottom - 4);
            bool last = i == crumbs.Count - 1;
            bool ch = ui.Hot(cr) && c.Path.Length > 0;
            if (ch)
            {
                onCrumb = true;
                ui.Cursor = 1;
                P.Fill(cr, 6, Theme.CtlHot.A(0.8f));
                if (ui.Pressed) ui.Active = "crumb" + i;
            }
            if (ui.Active == "crumb" + i && ui.Released && ch) { if (c.Path == Places.RecycleBin) FilesGo(Places.RecycleBin); else FilesGo(c.Path); return; }
            // Files dragged onto a crumb drop into that folder.
            if (dragOver && cr.Contains(mx, my) && c.Path.Length > 0 && c.Path != Places.RecycleBin) DropTargetPath = c.Path;
            P.Text(P.Fit(c.Label, w - 12, 12.5f, last), x + 6, cy, 12.5f, last ? Theme.Text : Theme.Text.A(0.8f), last);
            x += w;
            if (!last)
            {
                P.Line(x + 6, cy - 4, x + 10, cy, Theme.Dim, 1.3f);
                P.Line(x + 10, cy, x + 6, cy + 4, Theme.Dim, 1.3f);
                x += sep;
            }
        }
        // A click on the bar but not on a crumb edits the address (Explorer's way to type a path).
        if (hot && !onCrumb && ui.Pressed) ui.Active = "f-addr-edit";
        if (ui.Active == "f-addr-edit" && ui.Released && hot) FilesEditAddress();
        if (hot && !onCrumb) ui.Cursor = 2;
    }

    void DrawFilesSearch(FilesView f, SKRect r)
    {
        bool hot = ui.Hot(r);
        if (hot) ui.Cursor = 2;
        if (hot && ui.Pressed) { f.SearchFocus = true; f.Editing = false; }
        else if (ui.Pressed && !r.Contains(mx, my) && f.SearchFocus && f.Query.Length == 0) f.SearchFocus = false;
        float fo = ui.Sp("f-searchf").To(f.SearchFocus ? 1 : 0, dt);
        P.Well(r, 10, hot ? 1 : 0, fo);
        float cy = r.MidY, cx = r.Left + 16;
        var pen = P.Stroker(1.6f, Theme.Mix(Theme.Dim, Theme.AccentHot, fo), SKStrokeCap.Round);
        pen.Style = SKPaintStyle.Stroke;
        P.C.DrawCircle(cx - 1, cy - 1, 5, pen);
        P.C.DrawLine(cx + 2.7f, cy + 2.7f, cx + 6, cy + 6, pen);
        float tx = r.Left + 30, right = r.Right - 8;
        if (f.Query.Length > 0)
        {
            var xr = new SKRect(right - 20, cy - 10, right, cy + 10);
            bool xh = ui.Hot(xr);
            if (xh) { ui.Cursor = 1; P.Circle(xr.MidX, cy, 9, Theme.CtlHot); if (ui.Pressed) ui.Active = "f-searchx"; }
            if (ui.Active == "f-searchx" && ui.Released && xh) { FilesStopSearch(clear: true); }
            var xc = xh ? Theme.Text : Theme.Dim;
            P.Line(xr.MidX - 3.5f, cy - 3.5f, xr.MidX + 3.5f, cy + 3.5f, xc, 1.5f);
            P.Line(xr.MidX - 3.5f, cy + 3.5f, xr.MidX + 3.5f, cy - 3.5f, xc, 1.5f);
            right = xr.Left - 6;
            if (f.Searching) { P.Circle(right - 4, cy, 3 + MathF.Sin(time * 6), Theme.AccentHot); right -= 14; Working(); }
        }
        string where = f.IsBin ? Bin : Pane.TitleOf(f.SearchMode ? f.SearchRoot : f.Location);
        if (f.Query.Length == 0 && !f.SearchFocus) P.Text(P.Fit(L.F("Search {0}", where), right - tx, 12.5f), tx, cy, 12.5f, Theme.Dim);
        else
        {
            float w = P.Text(P.Fit(f.Query, right - tx, 12.5f), tx, cy, 12.5f, Theme.Text);
            if (f.SearchFocus) ui.Caret("f-search", tx + w + 1, cy, 15, Theme.AccentHot);
        }
    }

    // ---------- command bar ----------

    void DrawFilesCommands(FilesView f, SKRect r)
    {
        P.Glass(r, 12);
        float x = r.Left + 6, y0 = r.Top + 4, y1 = r.Bottom - 4;
        float right = r.Right - 6;
        bool any = f.Sel.Count > 0, one = f.Sel.Count == 1;
        bool writable = !f.IsBin && !AddressBar.IsServer(f.Location);

        // Right side first (it must always fit): settings, preview, disk map, view.
        SKRect RB(float w) { var b = new SKRect(right - w, y0, right, y1); right -= w + 6; return b; }
        float BW(string s) => P.Measure(s, 12.5f) + 24;
        var gear = RB(34);
        if (ui.Button("f-settings", gear, "")) settingsOpen = !settingsOpen;
        GearGlyph(gear.MidX, gear.MidY, ui.Hot(gear) ? Theme.Text : Theme.Text.A(0.8f));
        if (ui.Hot(gear)) Tip(gear, L.T("Settings  Ctrl+,"));
        string pv = L.T("Preview");
        if (ui.Button("f-preview", RB(BW(pv)), pv, on: State.PreviewPane)) State.PreviewPane = !State.PreviewPane;
        string dual = L.T("Two panes");
        var dualB = RB(BW(dual));
        if (ui.Button("f-dual", dualB, dual, on: cur.Dual)) FilesToggleDual();
        if (ui.Hot(dualB)) Tip(dualB, cur.Dual ? L.T("Close the second pane (the active one stays)  ·  F6 switches panes") : L.T("Show a second folder beside this one"));
        string map = L.T("Disk map");
        if (ui.Button("f-map", RB(BW(map)), map, enabled: !f.IsBin && !AddressBar.IsServer(f.Location))) FilesOpenMap();
        string[] modes = { L.T("Details"), L.T("List"), L.T("Thumbnails") };
        float segW = modes.Length * modes.Max(m => P.Measure(m, 12, true) + 20);
        var seg = RB(segW);
        int mode = ui.Segments("f-mode", seg, modes, Math.Clamp(f.View.Mode, 0, 2));
        if (mode != f.View.Mode) { f.View.Mode = mode; FilesSaveView(); }

        // Left side: the commands, as many as fit.
        float limit = right - 8;
        bool Cmd(string id, string label, bool enabled)
        {
            float w = BW(label);
            if (x + w > limit) return false;
            var b = new SKRect(x, y0, x + w, y1);
            x += w + 6;
            return ui.Button(id, b, label, enabled: enabled);
        }
        void Sep() { if (x + 12 < limit) { P.Line(x + 3, y0 + 6, x + 3, y1 - 6, Theme.Line); x += 12; } }
        if (f.IsBin)
        {
            if (Cmd("f-restore", L.T("Restore"), any && recycleBin != null)) BinRestore();
            if (Cmd("f-bindel", L.T("Delete permanently"), any && recycleBin != null)) BinDelete();
            Sep();
        }
        else
        {
            if (Cmd("f-new", L.T("New folder"), writable && !f.SearchMode)) FilesNewFolder();
            Sep();
            if (Cmd("f-cut", L.T("Cut"), any && writable)) FilesToClipboard(cut: true);
            if (Cmd("f-copy", L.T("Copy"), any)) FilesToClipboard(cut: false);
            if (Cmd("f-paste", L.T("Paste"), writable && !f.SearchMode && CanPasteFiles)) FilesPaste();
            if (Cmd("f-rename", L.T("Rename"), one && writable)) FilesRename();
            if (Cmd("f-delete", L.T("Delete"), any && writable)) FilesDelete(permanent: false);
            Sep();
            if (cur.Dual)
            {
                if (Cmd("f-copyother", L.T("Copy to other pane"), any)) FilesToOther(move: false);
                if (Cmd("f-moveother", L.T("Move to other pane"), any && writable)) FilesToOther(move: true);
                Sep();
            }
        }
        string sortLabel = L.T("Sort") + "  ▾", groupLabel = L.T("Group") + "  ▾", viewLabel = L.T("View") + "  ▾";
        var sortAt = new SKRect(x, y0, x + BW(sortLabel), y1);
        if (Cmd("f-sort", sortLabel, true)) SortMenu(sortAt);
        var groupAt = new SKRect(x, y0, x + BW(groupLabel), y1);
        if (!f.IsBin && Cmd("f-group", groupLabel, true)) GroupMenu(groupAt);
        var viewAt = new SKRect(x, y0, x + BW(viewLabel), y1);
        if (Cmd("f-view", viewLabel, true)) ViewMenu(viewAt);
    }

    static string Check(bool on, string label) => (on ? "✓  " : "     ") + label;

    void SortMenu(SKRect at)
    {
        var f = fv!;
        var m = new MenuState { X = at.Left, Y = at.Bottom + 4 };
        string[] names = f.IsBin ? new[] { L.T("Name"), L.T("Date deleted"), L.T("Original location"), L.T("Size") }
                                 : new[] { L.T("Name"), L.T("Date modified"), L.T("Type"), L.T("Size") };
        for (int i = 0; i < 4; i++)
        {
            int k = i;
            m.Items.Add(new MenuItem { Label = Check(f.View.Sort == k, names[k]), Run = () => { f.View.Sort = k; FilesSaveView(); } });
        }
        m.Items.Add(MenuItem.Line);
        m.Items.Add(new MenuItem { Label = Check(!f.View.Descending, L.T("Ascending")), Run = () => { f.View.Descending = false; FilesSaveView(); } });
        m.Items.Add(new MenuItem { Label = Check(f.View.Descending, L.T("Descending")), Run = () => { f.View.Descending = true; FilesSaveView(); } });
        menu = m;
    }

    void GroupMenu(SKRect at)
    {
        var f = fv!;
        var m = new MenuState { X = at.Left, Y = at.Bottom + 4 };
        string[] names = { L.T("None"), L.T("Type"), L.T("Date modified"), L.T("Size"), L.T("Name") };
        for (int i = 0; i < names.Length; i++)
        {
            int k = i;
            m.Items.Add(new MenuItem { Label = Check(f.View.Group == k, names[k]), Run = () => { f.View.Group = k; FilesSaveView(); } });
        }
        menu = m;
    }

    void ViewMenu(SKRect at)
    {
        var f = fv!;
        var m = new MenuState { X = at.Left, Y = at.Bottom + 4 };
        void Mode(int mode, int size, string label) =>
            m.Items.Add(new MenuItem { Label = Check(f.View.Mode == mode && (mode != 2 || Math.Abs(f.View.IconSize - size) < 8), label), Run = () => { f.View.Mode = mode; if (size > 0) f.View.IconSize = size; FilesSaveView(); } });
        Mode(2, 256, L.T("Extra large icons"));
        Mode(2, 160, L.T("Large icons"));
        Mode(2, 112, L.T("Medium icons"));
        Mode(2, 72, L.T("Small icons"));
        Mode(1, 0, L.T("List"));
        Mode(0, 0, L.T("Details"));
        m.Items.Add(MenuItem.Line);
        m.Items.Add(new MenuItem { Label = Check(State.ShowHidden, L.T("Hidden items")), Run = () => { State.ShowHidden = !State.ShowHidden; FilesDirtyAll(); } });
        m.Items.Add(new MenuItem { Label = Check(State.ShowExtensions, L.T("File name extensions")), Run = () => { State.ShowExtensions = !State.ShowExtensions; } });
        m.Items.Add(new MenuItem { Label = Check(State.PreviewPane, L.T("Preview pane")), Shortcut = "Alt+P", Run = () => State.PreviewPane = !State.PreviewPane });
        m.Items.Add(MenuItem.Line);
        m.Items.Add(new MenuItem { Label = L.T("Use this view for all folders"), Run = () => { State.DefaultFolderView = f.View.Copy(); State.FolderViews.Clear(); } });
        menu = m;
    }

    void FilesDirtyAll() { foreach (var t in tabs) if (t.files != null) t.files.Dirty = true; }

    void GearGlyph(float cx, float cy, SKColor c)
    {
        for (int i = 0; i < 8; i++)
        {
            double a = i * Math.PI / 4;
            P.Line(cx + 5 * (float)Math.Cos(a), cy + 5 * (float)Math.Sin(a), cx + 7.5f * (float)Math.Cos(a), cy + 7.5f * (float)Math.Sin(a), c, 2.2f);
        }
        P.Ring(cx, cy, 4.6f, c, 1.6f);
    }

    // ---------- navigation pane ----------

    readonly HashSet<string> navOpen = new(NameRules.PathComparer);
    readonly Dictionary<string, string[]> navKids = new(NameRules.PathComparer);
    readonly HashSet<string> navKidsPending = new(NameRules.PathComparer);
    float navScroll, navScrollShown;

    readonly record struct NavRow(string? Header, string Path, string Label, int Depth, PlaceKind Kind, NavPlace? Place, bool CanOpen);

    List<NavRow> NavRows()
    {
        var rows = new List<NavRow>();
        void Tree(string path, string label, int depth, PlaceKind kind, NavPlace? place)
        {
            bool open = navOpen.Contains(path);
            rows.Add(new NavRow(null, path, label, depth, kind, place, true));
            if (!open) return;
            if (!navKids.TryGetValue(path, out var kids)) { NavLoadKids(path); return; }
            foreach (var k in kids) Tree(k, Pane.TitleOf(k), depth + 1, PlaceKind.KnownFolder, null);
        }
        rows.Add(new NavRow(L.T("Quick access"), "", "", 0, PlaceKind.KnownFolder, null, false));
        foreach (var fav in State.Favorites.Where(Directory.Exists)) Tree(fav, Pane.TitleOf(fav), 0, PlaceKind.KnownFolder, null);
        foreach (var k in navKnown) if (!State.Favorites.Any(x => SamePath(x, k.Path))) Tree(k.Path, k.Name, 0, k.Kind, k);
        rows.Add(new NavRow(OperatingSystem.IsWindows() ? L.T("This PC") : L.T("Drives"), "", "", 0, PlaceKind.Drive, null, false));
        foreach (var d in navDrives) Tree(d.Path, d.Name, 0, d.Kind, d);
        if (navNet.Count > 0)
        {
            rows.Add(new NavRow(L.T("Network"), "", "", 0, PlaceKind.NetworkLocation, null, false));
            foreach (var n in navNet) Tree(n.Path, n.Name, 0, n.Kind, n);
        }
        if (recycleBin != null || Ops.Trash != null)
        {
            rows.Add(new NavRow("", "", "", 0, PlaceKind.RecycleBin, null, false));
            rows.Add(new NavRow(null, Places.RecycleBin, Bin, 0, PlaceKind.RecycleBin, null, false));
        }
        return rows;
    }

    void NavLoadKids(string path)
    {
        if (!navKidsPending.Add(path)) return;
        Task.Run(() =>
        {
            string[] kids;
            try
            {
                var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
                kids = new DirectoryInfo(path).EnumerateDirectories("*", opts).Select(d => d.FullName).ToArray();
                Array.Sort(kids, (a, b) => FolderSort.CompareNames(Path.GetFileName(a), Path.GetFileName(b)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { kids = Array.Empty<string>(); }
            Later(() => { navKids[path] = kids; navKidsPending.Remove(path); });
        });
    }

    void DrawFilesNav(FilesView f, SKRect r)
    {
        P.Glass(r, 14);
        var rows = NavRows();
        const float RowH = 28, HeadH = 30;
        float content = rows.Sum(x => x.Header != null ? (x.Header.Length == 0 ? 10 : HeadH) : RowH) + 12;
        bool over = ui.Hot(r);
        if (over && wheel != 0) { navScroll -= wheel * 60; wheel = 0; }
        navScroll = Math.Clamp(navScroll, 0, Math.Max(0, content - r.Height));
        navScrollShown = Anim.To(navScrollShown, navScroll, 22, dt);
        if (Math.Abs(navScrollShown - navScroll) > 0.5f) Anim.Busy = true; else navScrollShown = navScroll;
        P.C.Save();
        P.ClipCard(r, 14);
        float y = r.Top + 8 - navScrollShown;
        string here = f.IsBin ? Places.RecycleBin : f.SearchMode ? "" : f.Location;
        foreach (var row in rows)
        {
            if (row.Header != null)
            {
                if (row.Header.Length == 0) { P.Line(r.Left + 14, y + 5, r.Right - 14, y + 5, Theme.Line.A(0.7f)); y += 10; continue; }
                if (y > r.Top - HeadH && y < r.Bottom) P.Text(row.Header.ToUpperInvariant(), r.Left + 16, y + HeadH / 2 + 2, 10.5f, Theme.Dim, true);
                y += HeadH;
                continue;
            }
            var rr = new SKRect(r.Left + 6, y, r.Right - 6, y + RowH);
            y += RowH;
            if (rr.Bottom < r.Top || rr.Top > r.Bottom) continue;
            bool on = SamePath(row.Path, here) || row.Path == here;
            bool hot = ui.Hot(rr) && ui.Hot(r);
            bool drop = dragOver && rr.Contains(mx, my) && r.Contains(mx, my) && row.Path != Places.RecycleBin;
            if (drop) DropTargetPath = row.Path;
            float hv = ui.Sp("nav" + row.Path).To(hot || drop ? 1 : 0, dt);
            if (on) P.Highlight(rr, 8, 0.8f);
            else if (hv > 0.01f) P.Fill(rr, 8, Theme.CtlHot.A(0.7f * hv));
            float ix = rr.Left + 8 + row.Depth * 14;
            // Chevron: folders open in place.
            var chev = new SKRect(ix, rr.Top, ix + 16, rr.Bottom);
            bool expandable = row.CanOpen && row.Kind != PlaceKind.RecycleBin && (row.Place?.Ready ?? true);
            bool open = navOpen.Contains(row.Path);
            if (expandable && (hot || open) && !(navKids.TryGetValue(row.Path, out var ks) && ks.Length == 0))
            {
                var cc = ui.Hot(chev) ? Theme.Text : Theme.Dim;
                if (open) { P.Line(chev.MidX - 3.5f, rr.MidY - 1.5f, chev.MidX, rr.MidY + 2, cc, 1.4f); P.Line(chev.MidX, rr.MidY + 2, chev.MidX + 3.5f, rr.MidY - 1.5f, cc, 1.4f); }
                else { P.Line(chev.MidX - 1.5f, rr.MidY - 3.5f, chev.MidX + 2, rr.MidY, cc, 1.4f); P.Line(chev.MidX + 2, rr.MidY, chev.MidX - 1.5f, rr.MidY + 3.5f, cc, 1.4f); }
            }
            float gx = ix + 26;
            PlaceGlyph(row, gx, rr.MidY);
            float tx = gx + 14;
            var tc = on ? Theme.OnAccent : row.Place?.Ready == false ? Theme.Dim : Theme.Text.A(0.92f);
            // Drives show how full they are under the name.
            if (row.Place is { TotalBytes: > 0 } d && row.Depth == 0 && row.Kind is PlaceKind.Drive or PlaceKind.NetworkDrive)
            {
                P.Text(P.Fit(row.Label, rr.Right - tx - 8, 12), tx, rr.MidY - 4, 12, tc, on);
                float used = 1 - (float)(d.FreeBytes ?? 0) / d.TotalBytes!.Value;
                var bar = new SKRect(tx, rr.MidY + 6, rr.Right - 12, rr.MidY + 9);
                P.Fill(bar, 1.5f, (on ? Theme.OnAccent : SKColors.White).A(0.15f));
                P.Fill(new SKRect(bar.Left, bar.Top, bar.Left + bar.Width * Math.Clamp(used, 0, 1), bar.Bottom), 1.5f, used > 0.9f ? Theme.Danger : on ? Theme.OnAccent.A(0.8f) : Theme.Accent.A(0.85f));
            }
            else P.Text(P.Fit(row.Label, rr.Right - tx - 8, 12.5f), tx, rr.MidY, 12.5f, tc, on);
            if (hot)
            {
                ui.Cursor = 1;
                if (ui.Pressed) ui.Active = "navrow" + row.Path;
                if (mPressed && row.Path != Places.RecycleBin) NewFilesTab(row.Path, show: false);
                if (rPressed && row.Path != Places.RecycleBin) { var p = row.Path; NavMenu(p, mx, my); }
            }
            if (ui.Active == "navrow" + row.Path && ui.Released && hot)
            {
                if (expandable && chev.Contains(mx, my)) { if (!navOpen.Remove(row.Path)) { navOpen.Add(row.Path); navKids.Remove(row.Path); } }
                else if (row.Path == Places.RecycleBin) FilesGo(Places.RecycleBin);
                else if (row.Place?.Ready == false) Toast(L.F("{0} is not ready", row.Label));
                else FilesGo(row.Path);
            }
        }
        P.C.Restore();
        if (over) ui.PointerOverUi = true;
    }

    void NavMenu(string path, float x, float y)
    {
        var m = new MenuState { X = x, Y = y };
        bool pinned = State.Favorites.Any(p => SamePath(p, path));
        m.Items.Add(new MenuItem { Label = L.T("Open"), Run = () => FilesGo(path) });
        m.Items.Add(new MenuItem { Label = L.T("Open in new tab"), Run = () => NewFilesTab(path, show: false) });
        m.Items.Add(new MenuItem { Label = L.T("Open in new window"), Run = () => Host?.NewWindow(path) });
        m.Items.Add(new MenuItem { Label = pinned ? L.T("Unpin from Quick access") : L.T("Pin to Quick access"), Run = () => TogglePin(path) });
        m.Items.Add(MenuItem.Line);
        m.Items.Add(new MenuItem { Label = L.T("Disk map of this folder"), Run = () => NewTab(path, viewMode: 0) });
        m.Items.Add(new MenuItem { Label = L.T("Paste"), Enabled = CanPasteFiles, Run = () => FilesPaste(path) });
        m.Items.Add(new MenuItem { Label = L.T("Properties"), Run = () => Host?.SystemProperties(path) });
        menu = m;
    }

    void PlaceGlyph(NavRow row, float cx, float cy)
    {
        if (row.Kind is PlaceKind.Drive or PlaceKind.NetworkDrive && row.Depth == 0)
        {
            if (FileIconImage(row.Path, true, 32, keyOverride: "drive|" + row.Path) is { } di) { DrawIcon(di, new SKRect(cx - 8, cy - 8, cx + 8, cy + 8)); return; }
            var rr = new SKRect(cx - 8, cy - 5, cx + 8, cy + 5);
            P.Fill(rr, 2.5f, new SKColor(150, 160, 178));
            P.Circle(cx + 5, cy + 1.5f, 1.2f, row.Kind == PlaceKind.NetworkDrive ? Theme.Ok : new SKColor(60, 220, 140));
            return;
        }
        if (row.Kind == PlaceKind.RecycleBin)
        {
            var c = Theme.Text.A(0.8f);
            P.Line(cx - 6, cy - 5, cx + 6, cy - 5, c, 1.4f);
            P.Stroke(new SKRect(cx - 4.5f, cy - 4, cx + 4.5f, cy + 7), 1.5f, c, 1.3f);
            P.Line(cx - 2, cy - 7, cx + 2, cy - 7, c, 1.4f);
            return;
        }
        if (row.Kind == PlaceKind.OneDrive)
        {
            var c = new SKColor(80, 160, 245);
            P.Circle(cx - 3, cy + 1, 4, c); P.Circle(cx + 2, cy - 1, 5, c); P.Fill(new SKRect(cx - 7, cy + 1, cx + 7, cy + 5), 2, c);
            return;
        }
        if (row.Depth == 0 && row.Place != null && FileIconImage(row.Path, true, 32, keyOverride: "place|" + row.Path) is { } img) { DrawIcon(img, new SKRect(cx - 8, cy - 8, cx + 8, cy + 8)); return; }
        FolderGlyph(cx, cy, 8, FolderTint);
    }

    /// <summary>A folder drawn as lines (when the system has no icon to give).</summary>
    void FolderGlyph(float cx, float cy, float r, SKColor c)
    {
        var back = new SKRect(cx - r, cy - r * 0.75f, cx + r, cy + r * 0.8f);
        P.Fill(new SKRect(back.Left, back.Top - r * 0.2f, back.Left + r * 0.9f, back.Top + r * 0.3f), r * 0.2f, Theme.Mix(c, SKColors.Black, 0.2f));
        P.Fill(back, r * 0.2f, Theme.Mix(c, SKColors.Black, 0.12f));
        P.Fill(new SKRect(back.Left, back.Top + r * 0.3f, back.Right, back.Bottom), r * 0.2f, c);
    }

    void DocGlyph(float cx, float cy, float r, string name)
    {
        var page = new SKRect(cx - r * 0.75f, cy - r, cx + r * 0.75f, cy + r);
        P.Fill(page, r * 0.15f, new SKColor(220, 225, 235));
        var hue = Theme.Hues[CategoryHue(name)];
        P.Fill(new SKRect(page.Left, page.Bottom - r * 0.55f, page.Right, page.Bottom), r * 0.15f, hue);
    }

    // ---------- icons ----------

    readonly Dictionary<string, SKImage?> iconCache = new();
    readonly ConcurrentStack<(string Key, string Path, bool Dir, int Size)> iconWants = new();
    readonly HashSet<string> iconPending = new();
    int iconWorkers;

    static readonly HashSet<string> OwnIcon = new(StringComparer.OrdinalIgnoreCase) { "exe", "lnk", "ico", "url", "cpl", "msc", "scr", "appref-ms" };

    /// <summary>The system icon for an item at about <paramref name="size"/> pixels, or null while it loads (or when there is none).</summary>
    SKImage? FileIconImage(string path, bool dir, int size, string? keyOverride = null)
    {
        if (fileIcons == null) return null;
        string ext = dir ? "" : FolderSort.ExtensionOf(Path.GetFileName(path));
        string key = keyOverride != null ? keyOverride + "|" + size : dir ? "<dir>|" + size : OwnIcon.Contains(ext) ? path + "|" + size : "." + ext + "|" + size;
        if (iconCache.TryGetValue(key, out var img)) return img;
        if (iconPending.Add(key))
        {
            iconWants.Push((key, path, dir, size));
            if (iconWorkers < 2) { iconWorkers++; Task.Run(IconWork); }
        }
        return null;
    }

    void IconWork()
    {
        try
        {
            while (iconWants.TryPop(out var w))
            {
                SKImage? img = null;
                try
                {
                    var icon = fileIcons!.Icon(w.Path, w.Dir, w.Size);
                    if (icon != null && icon.Width > 0 && icon.Height > 0)
                    {
                        var info = new SKImageInfo(icon.Width, icon.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                        img = SKImage.FromPixelCopy(info, icon.Bgra, icon.Width * 4);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException) { }
                var done = img;
                Later(() =>
                {
                    if (iconCache.Count > 6000)
                        foreach (var k in iconCache.Keys.Where(k => !k.StartsWith('.') && !k.StartsWith('<')).ToList()) { iconCache[k]?.Dispose(); iconCache.Remove(k); }
                    iconCache[w.Key] = done;
                    iconPending.Remove(w.Key);
                });
            }
        }
        finally { Later(() => iconWorkers--); }
    }

    void DrawIcon(SKImage img, SKRect r)
    {
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
        P.C.DrawImage(img, FitInto(img.Width, img.Height, r), paint);
    }

    static SKRect FitInto(float w, float h, SKRect r)
    {
        float s = Math.Min(r.Width / Math.Max(1, w), r.Height / Math.Max(1, h));
        float dw = w * s, dh = h * s;
        return new SKRect(r.MidX - dw / 2, r.MidY - dh / 2, r.MidX + dw / 2, r.MidY + dh / 2);
    }

    /// <summary>An item's icon in a square of <paramref name="side"/> pixels centred at (cx, cy).</summary>
    void ItemIcon(FileItem it, float cx, float cy, float side)
    {
        int ask = side <= 20 ? 32 : side <= 40 ? 48 : 256;
        var img = FileIconImage(it.Path, it.IsDirectory, ask);
        var r = new SKRect(cx - side / 2, cy - side / 2, cx + side / 2, cy + side / 2);
        if (img != null) { DrawIcon(img, r); return; }
        if (it.IsDirectory) FolderGlyph(cx, cy, side * 0.45f, FolderTint);
        else DocGlyph(cx, cy, side * 0.42f, it.Name);
    }

    // ---------- the list ----------

    /// <summary>The name as shown: without the extension when extensions are hidden (and never ".lnk"), as Explorer does.</summary>
    string DisplayName(FileItem it)
    {
        if (it.IsDirectory || fv?.IsBin == true) return it.Name;
        string ext = it.Extension;
        if (ext.Length == 0) return it.Name;
        if (ext is "lnk" or "url" || !State.ShowExtensions) return it.Name[..^(ext.Length + 1)];
        return it.Name;
    }

    void FilesLayout(FilesView f, SKRect body)
    {
        int mode = Math.Clamp(f.View.Mode, 0, 2);
        int size = Math.Clamp(f.View.IconSize, 48, 256);
        string key = $"{f.RowsVersion}|{f.Rows.Count}|{mode}|{size}|{body.Width:0}|{body.Height:0}";
        if (key == f.LayoutKey) return;
        f.LayoutKey = key;
        var rects = new SKRect[f.Items.Count];
        f.Headers.Clear();
        int k = 0;
        if (mode == 0)
        {
            float y = 0;
            f.CellH = FRow;
            foreach (var row in f.Rows)
            {
                if (row.Item == null) { y += row == f.Rows[0] ? 0 : 6; f.Headers.Add((row.Group!, row.Count, new SKRect(0, y, body.Width, y + 30))); y += 32; continue; }
                rects[k++] = new SKRect(0, y, body.Width, y + FRow);
                y += FRow;
            }
            f.Content = y + 8;
            f.Cols = 1;
        }
        else if (mode == 1)
        {
            const float RowH = 26;
            float colW = 270;
            int per = Math.Max(1, (int)((body.Height - 8) / RowH));
            float x = 0; int inCol = 0;
            f.CellH = RowH; f.CellW = colW;
            foreach (var row in f.Rows)
            {
                if (row.Item == null)
                {
                    if (inCol > 0) { x += colW; inCol = 0; }
                    f.Headers.Add((row.Group!, row.Count, new SKRect(x, 0, x + colW - 8, RowH)));
                    inCol = 1;
                    continue;
                }
                if (inCol >= per) { x += colW; inCol = 0; }
                rects[k++] = new SKRect(x, 4 + inCol * RowH, x + colW - 8, 4 + (inCol + 1) * RowH);
                inCol++;
            }
            f.Content = x + colW;
            f.Cols = 0;
        }
        else
        {
            float cellW = size + 28, cellH = size + 50;
            int cols = Math.Max(1, (int)((body.Width - 8) / cellW));
            cellW = (body.Width - 8) / cols;
            f.CellW = cellW; f.CellH = cellH; f.Cols = cols;
            float y = 4; int c = 0;
            foreach (var row in f.Rows)
            {
                if (row.Item == null)
                {
                    if (c > 0) { y += cellH; c = 0; }
                    f.Headers.Add((row.Group!, row.Count, new SKRect(0, y, body.Width, y + 30)));
                    y += 34;
                    continue;
                }
                rects[k++] = new SKRect(4 + c * cellW, y, 4 + (c + 1) * cellW, y + cellH);
                if (++c >= cols) { c = 0; y += cellH; }
            }
            if (c > 0) y += cellH;
            f.Content = y + 8;
        }
        f.Rects = rects;
    }

    void DrawFilesList(FilesView f, SKRect r, bool interactive)
    {
        P.Glass(r, 14);
        int mode = Math.Clamp(f.View.Mode, 0, 2);
        bool details = mode == 0;
        var header = details ? new SKRect(r.Left + 6, r.Top + 4, r.Right - 6, r.Top + 4 + FHeader) : SKRect.Empty;
        var body = new SKRect(r.Left + 6, details ? header.Bottom + 2 : r.Top + 6, r.Right - 6, r.Bottom - 6);
        f.Body = body;
        FilesLayout(f, body);
        bool horizontal = mode == 1;
        float extent = horizontal ? body.Width : body.Height;

        // Scrolling: the wheel (Ctrl+wheel sizes thumbnails), and keeping the focused item in view.
        bool over = interactive && ui.Hot(body);
        if (over && wheel != 0)
        {
            if (ctrl && mode == 2) { f.View.IconSize = Math.Clamp(f.View.IconSize + (int)(wheel * 16), 48, 256); FilesSaveView(); }
            else f.Scroll -= wheel * (horizontal ? 120 : 84);
            wheel = 0;
        }
        if (f.ScrollToFocus && f.Focus != null)
        {
            f.ScrollToFocus = false;
            int i = f.IndexOf(f.Focus);
            if (i >= 0 && i < f.Rects.Length)
            {
                var rr = f.Rects[i];
                float lo = horizontal ? rr.Left : rr.Top, hi = horizontal ? rr.Right : rr.Bottom;
                if (lo < f.Scroll) f.Scroll = lo - 8;
                else if (hi > f.Scroll + extent) f.Scroll = hi - extent + 8;
            }
        }
        f.Scroll = Math.Clamp(f.Scroll, 0, Math.Max(0, f.Content - extent));
        f.ScrollShown = Anim.To(f.ScrollShown, f.Scroll, 22, dt);
        if (Math.Abs(f.ScrollShown - f.Scroll) > 0.5f) Anim.Busy = true; else f.ScrollShown = f.Scroll;
        float sx = horizontal ? f.ScrollShown : 0, sy = horizontal ? 0 : f.ScrollShown;
        SKRect Screen(SKRect c) => new(body.Left + c.Left - sx, body.Top + c.Top - sy, body.Left + c.Right - sx, body.Top + c.Bottom - sy);

        if (details) DrawColumnHeaders(f, header);

        // Which item is under the pointer.
        FileItem? hit = null; int hitIndex = -1;
        int first = 0, last = f.Items.Count - 1;
        if (!horizontal && f.Rects.Length > 0)
        {
            first = LowerBound(f.Rects, sy - f.CellH);
            last = Math.Min(f.Rects.Length - 1, LowerBound(f.Rects, sy + body.Height + 1) + Math.Max(1, f.Cols));
        }
        if (body.Contains(mx, my))
            for (int i = first; i <= last && i < f.Rects.Length; i++)
            {
                var sr = Screen(f.Rects[i]);
                if (details ? sr.Top <= my && my < sr.Bottom : sr.Contains(mx, my)) { hit = f.Items[i]; hitIndex = i; break; }
            }
        f.HoverPath = hit?.Path;

        // Dropping files: onto a folder under the pointer, else into the folder shown.
        if (dragOver && body.Contains(mx, my))
            DropTargetPath = hit is { IsDirectory: true } ? hit.Path : f.IsBin || f.SearchMode || AddressBar.IsServer(f.Location) ? null : f.Location;

        if (interactive) FilesPointer(f, body, hit, Screen);

        P.C.Save();
        P.C.ClipRect(body);
        foreach (var (label, count, hr) in f.Headers)
        {
            var s = Screen(hr);
            if (s.Bottom < body.Top || s.Top > body.Bottom || s.Right < body.Left || s.Left > body.Right) continue;
            float tw = P.Text(label, s.Left + 10, s.MidY, 13, Theme.AccentHot, true);
            P.Text($"{count:N0}", s.Left + 18 + tw, s.MidY, 11.5f, Theme.Dim);
            if (!horizontal) P.Line(s.Left + 28 + tw + P.Measure($"{count:N0}", 11.5f), s.MidY, s.Right - 10, s.MidY, Theme.Line.A(0.6f));
        }
        var cols = ColumnXs(f, header.IsEmpty ? body : header);
        f.Drawn.Clear();
        for (int i = 0; i < f.Items.Count && i < f.Rects.Length; i++)
        {
            if (!horizontal && (i < first || i > last)) continue;
            var it = f.Items[i];
            if (f.Hide.Contains(it.Path)) continue;   // its delete animation plays in its place
            // After a delete the rest slide into the gap, from where they were drawn before.
            var s = FilesFlip(f, it.Path, Screen(f.Rects[i]));
            if (s.Bottom < body.Top || s.Top > body.Bottom || s.Right < body.Left || s.Left > body.Right) continue;
            f.Drawn[it.Path] = s;
            bool sel = f.Sel.Contains(it.Path), hot = i == hitIndex, focus = f.Focus != null && SamePath(f.Focus, it.Path);
            bool drop = dragOver && it.IsDirectory && DropTargetPath != null && SamePath(DropTargetPath, it.Path);
            float alpha = filesCut.Contains(it.Path) || it.IsHidden || f.Heaviest && (f.Busy.Contains(it.Path) || f.Gone.Contains(it.Path)) ? 0.5f : 1;
            var cell = details ? new SKRect(s.Left, s.Top + 1, s.Right, s.Bottom - 1) : new SKRect(s.Left + 2, s.Top + 2, s.Right - 2, s.Bottom - 2);
            if (sel) P.Fill(cell, 8, Theme.Accent.A(focus ? 0.34f : 0.26f));
            else if (drop) P.Fill(cell, 8, Theme.Ok.A(0.25f));
            else if (hot) P.Fill(cell, 8, Theme.CtlHot.A(0.75f));
            if (sel && focus) P.Stroke(cell, 8, Theme.AccentHot.A(0.7f), 1);
            else if (focus) P.Stroke(cell, 8, Theme.Line, 1);
            var rowBin = f.IsBin ? f.BinBy.GetValueOrDefault(it.Path) : null;
            if (mode == 0) DrawDetailsRow(f, it, rowBin, s, cols, alpha);
            else if (mode == 1)
            {
                ItemIcon(it, s.Left + 16, s.MidY, 18);
                P.Text(P.Fit(DisplayName(it), s.Width - 40, 12.5f), s.Left + 32, s.MidY, 12.5f, Theme.Text.A(alpha));
            }
            else DrawThumbCell(f, it, s, alpha);
        }
        // Marquee rectangle.
        if (f.Marquee)
        {
            var m = new SKRect(Math.Min(f.MarqueeX0 - sx, mx), Math.Min(f.MarqueeY0 - sy, my), Math.Max(f.MarqueeX0 - sx, mx), Math.Max(f.MarqueeY0 - sy, my));
            P.Fill(m, 2, Theme.Accent.A(0.14f));
            P.Stroke(m, 2, Theme.Accent.A(0.8f), 1);
        }
        // Empty folder, loading, errors.
        if (f.Items.Count == 0) DrawFilesEmpty(f, body);
        P.C.Restore();

        // Scroll thumb.
        if (f.Content > extent + 1)
        {
            float frac = extent / f.Content, pos = f.ScrollShown / Math.Max(1, f.Content - extent);
            if (horizontal)
            {
                float tw = Math.Max(30, body.Width * frac), tx = body.Left + (body.Width - tw) * pos;
                P.Fill(new SKRect(tx, body.Bottom - 4, tx + tw, body.Bottom - 1), 2, SKColors.White.A(0.22f));
            }
            else
            {
                float th = Math.Max(30, body.Height * frac), ty = body.Top + (body.Height - th) * pos;
                P.Fill(new SKRect(body.Right - 4, ty, body.Right - 1, ty + th), 2, SKColors.White.A(0.22f));
            }
        }
        if (ui.Hot(r)) ui.PointerOverUi = true;
    }

    /// <summary>The first rect whose bottom is below <paramref name="y"/> (rects are in order top to bottom).</summary>
    static int LowerBound(SKRect[] rects, float y)
    {
        int lo = 0, hi = rects.Length;
        while (lo < hi) { int m = (lo + hi) / 2; if (rects[m].Bottom < y) lo = m + 1; else hi = m; }
        return Math.Min(lo, Math.Max(0, rects.Length - 1));
    }

    float[] ColumnXs(FilesView f, SKRect r)
    {
        // Heaviest files: name, folder and size (the date column has no width).
        if (f.Heaviest)
        {
            float nameTo = r.Left + (r.Width - 110) * 0.45f;
            return new[] { r.Left, nameTo, nameTo, r.Right - 110, r.Right };
        }
        var w = State.Columns.Count >= 4 ? State.Columns : new List<double> { 320, 160, 150, 90 };
        float x0 = r.Left;
        // The name column takes what the others leave when the pane is wide.
        float others = (float)(w[1] + w[2] + w[3]);
        float name = Math.Max((float)w[0], r.Width - others - 8);
        return new[] { x0, x0 + name, x0 + name + (float)w[1], x0 + name + (float)w[1] + (float)w[2], x0 + name + (float)(w[1] + w[2] + w[3]) };
    }

    void DrawColumnHeaders(FilesView f, SKRect r)
    {
        var xs = ColumnXs(f, r);
        string[] names = f.IsBin ? new[] { L.T("Name"), L.T("Date deleted"), L.T("Original location"), L.T("Size") }
                       : f.SearchMode ? new[] { L.T("Name"), L.T("Date modified"), L.T("Folder"), L.T("Size") }
                       : new[] { L.T("Name"), L.T("Date modified"), L.T("Type"), L.T("Size") };
        for (int i = 0; i < 4; i++)
        {
            var c = new SKRect(xs[i], r.Top, Math.Min(xs[i + 1], r.Right), r.Bottom);
            if (c.Width < 8) continue;
            bool hot = ui.Hot(c);
            if (hot) { P.Fill(c, 6, Theme.CtlHot.A(0.6f)); ui.Cursor = 1; if (ui.Pressed) ui.Active = "fcol" + FSide + i; }
            if (ui.Active == "fcol" + FSide + i && ui.Released && hot)
            {
                if (f.View.Sort == i) f.View.Descending = !f.View.Descending;
                else { f.View.Sort = i; f.View.Descending = i is 1 or 3; }
                FilesSaveView();
            }
            bool right = i == 3;
            float tx = right ? c.Right - 12 : c.Left + 10;
            P.Text(P.Fit(names[i], c.Width - 24, 11.5f, true), tx, c.MidY, 11.5f, f.View.Sort == i ? Theme.Text : Theme.Dim, true, right ? 1 : -1);
            if (f.View.Sort == i)
            {
                float ax = right ? c.Left + 10 : c.Right - 12, ay = c.MidY;
                float d = f.View.Descending ? 1 : -1;
                P.Line(ax - 3.5f, ay - 1.5f * d, ax, ay + 2 * d, Theme.AccentHot, 1.4f);
                P.Line(ax, ay + 2 * d, ax + 3.5f, ay - 1.5f * d, Theme.AccentHot, 1.4f);
            }
            // Resize by dragging the edge on the right of a column.
            if (i < 3 && !f.Heaviest)
            {
                var edge = new SKRect(xs[i + 1] - 4, r.Top, xs[i + 1] + 4, r.Bottom);
                P.Line(xs[i + 1], r.Top + 7, xs[i + 1], r.Bottom - 7, Theme.Line.A(0.7f));
                if (ui.Hot(edge)) { ui.Cursor = 3; if (ui.Pressed) ui.Active = "fcolw" + FSide + i; }
                if (ui.Active == "fcolw" + FSide + i && ui.Down)
                {
                    ui.Cursor = 3;
                    while (State.Columns.Count < 4) State.Columns.Add(120);
                    State.Columns[i] = Math.Clamp(mx - xs[i], 60, 900);
                }
            }
        }
        P.Line(r.Left + 4, r.Bottom + 1, r.Right - 4, r.Bottom + 1, Theme.Line.A(0.6f));
    }

    void DrawDetailsRow(FilesView f, FileItem it, BinItem? bin, SKRect s, float[] xs, float alpha)
    {
        float cy = s.MidY;
        var text = Theme.Text.A(alpha);
        var dim = Theme.Dim.A(Math.Max(0.6f, alpha));
        ItemIcon(it, xs[0] + 18, cy, 18);
        P.Text(P.Fit(DisplayName(it), xs[1] - xs[0] - 44, 12.5f), xs[0] + 34, cy, 12.5f, text);
        string date = it.ModifiedUtc == default ? "" : it.ModifiedUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
        if (f.Heaviest)
        {
            // The end of the folder tells files of the same name apart, so a long one loses its start.
            P.Text(FitStart(SearchFolder(f, it), xs[3] - xs[2] - 16, 12), xs[2] + 10, cy, 12, dim);
            P.Text(Theme.Bytes((ulong)Math.Max(0, it.Size)), xs[4] - 12, cy, 12, text, false, 1);
            return;
        }
        P.Text(P.Fit(date, xs[2] - xs[1] - 16, 12), xs[1] + 10, cy, 12, dim);
        string third = f.IsBin ? Path.GetDirectoryName(bin?.OriginalPath ?? "") ?? "" : f.SearchMode ? SearchFolder(f, it) : TypeOf(it);
        P.Text(P.Fit(third, xs[3] - xs[2] - 16, 12), xs[2] + 10, cy, 12, dim);
        if (!it.IsDirectory || f.IsBin) P.Text(FileSize(it.Size), xs[4] - 12, cy, 12, dim, false, 1);
    }

    /// <summary>Where a search result is, relative to the folder searched ("." for that folder itself).</summary>
    static string SearchFolder(FilesView f, FileItem it)
    {
        var dir = Path.GetDirectoryName(it.Path) ?? "";
        var rel = Path.GetRelativePath(f.SearchRoot, dir);
        return rel == "." ? Pane.TitleOf(f.SearchRoot) : Pane.TitleOf(f.SearchRoot) + Path.DirectorySeparatorChar + rel;
    }

    /// <summary>Explorer's size column: whole kilobytes, rounded up ("1 KB" for a 1-byte file).</summary>
    static string FileSize(long b) => b < 0 ? "" : b == 0 ? "0 KB" : L.F("{0:N0} KB", (b + 1023) / 1024);

    void DrawThumbCell(FilesView f, FileItem it, SKRect s, float alpha)
    {
        float size = Math.Clamp(f.View.IconSize, 48, 256);
        var pic = new SKRect(s.MidX - size / 2, s.Top + 8, s.MidX + size / 2, s.Top + 8 + size);
        SKImage? thumb = null;
        if (!it.IsDirectory && !f.IsBin && size >= 64) thumb = Thumbs.Get(it.Path, (int)size, it.ModifiedUtc);
        if (thumb != null)
        {
            var dst = FitInto(thumb.Width, thumb.Height, pic);
            P.Glow(dst, 3, 8, 2, SKColors.Black.A(0.35f * alpha));
            using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true, Color = SKColors.White.WithAlpha((byte)(255 * alpha)) };
            P.C.DrawImage(thumb, dst, paint);
        }
        else ItemIcon(it, pic.MidX, pic.MidY, Math.Min(size, Math.Max(48, size * 0.8f)));
        // Up to two lines of name under the picture.
        var lines = P.Wrap(DisplayName(it), s.Width - 12, 12);
        float ty = pic.Bottom + 14;
        for (int i = 0; i < Math.Min(2, lines.Count); i++)
        {
            string line = i == 1 && lines.Count > 2 ? P.Fit(lines[1] + "…", s.Width - 12, 12) : lines[i];
            P.Text(line, s.MidX, ty + i * 15, 12, Theme.Text.A(alpha), false, 0);
        }
    }

    void DrawFilesEmpty(FilesView f, SKRect body)
    {
        float cy = body.Top + Math.Min(120, body.Height / 2);
        if (f.EmptyText != null) { P.Text(P.Fit(f.EmptyText, body.Width - 40, 13), body.MidX, cy, 13, Theme.Dim, false, 0); return; }
        if (f.Loading || f.Searching) { P.Text(f.Searching ? L.T("Searching…") : L.T("Loading…"), body.MidX, cy, 13, Theme.Dim, false, 0); return; }
        string? title = f.Error switch
        {
            FolderError.AccessDenied => L.T("You don't have permission to open this folder"),
            FolderError.NotFound => L.T("This folder doesn't exist (it may have been moved or deleted)"),
            FolderError.NotReady => L.T("The drive isn't ready: insert a disc or unlock the drive"),
            FolderError.NetworkUnreachable => L.T("The network location can't be reached"),
            FolderError.NotAFolder => L.T("This is a file, not a folder"),
            FolderError.Other => L.T("This folder couldn't be opened"),
            _ => null,
        };
        if (title == null)
        {
            P.Text(f.SearchMode ? L.T("No items match your search") : f.IsBin ? L.F("The {0} is empty", Bin) : L.T("This folder is empty"), body.MidX, cy, 13, Theme.Dim, false, 0);
            return;
        }
        P.Text(title, body.MidX, cy, 14, Theme.Warn, true, 0);
        if (f.ErrorText != null) P.Text(P.Fit(f.ErrorText, body.Width - 60, 11.5f), body.MidX, cy + 24, 11.5f, Theme.Dim, false, 0);
        float bw = 110;
        var retry = new SKRect(body.MidX - bw - 4, cy + 46, body.MidX - 4, cy + 78);
        var upb = new SKRect(body.MidX + 4, cy + 46, body.MidX + bw + 4, cy + 78);
        if (ui.Button("f-retry" + FSide, retry, L.T("Try again"), primary: true)) FilesLoad();
        if (ui.Button("f-errup" + FSide, upb, L.T("Go up"), enabled: AddressBar.Parent(f.Location) != null)) FilesUp();
    }

    // ---------- pointer ----------

    void FilesPointer(FilesView f, SKRect body, FileItem? hit, Func<SKRect, SKRect> screen)
    {
        bool inBody = ui.Hot(body);
        bool horizontal = f.View.Mode == 1;
        float sx = horizontal ? f.ScrollShown : 0, sy = horizontal ? 0 : f.ScrollShown;
        if (inBody && ui.Pressed)
        {
            f.SearchFocus = false;
            f.Editing = false;
            f.DownX = mx; f.DownY = my;
            if (hit != null)
            {
                if (ui.Double && !ctrl && !shift) { f.Pressing = false; FilesSelectPath(hit.Path); FilesOpen(hit, newTab: false); return; }
                f.PressedOn = hit.Path; f.Pressing = true;
                f.PressWasSelected = f.Sel.Contains(hit.Path) && !ctrl && !shift;
                if (!f.PressWasSelected) FilesClick(hit);
                else f.Focus = hit.Path;
            }
            else
            {
                // Empty space: a marquee (Ctrl keeps what was selected).
                f.Pressing = false;
                f.Marquee = true;
                f.MarqueeBase = ctrl ? new HashSet<string>(f.Sel, NameRules.PathComparer) : new HashSet<string>(NameRules.PathComparer);
                if (!ctrl) f.Sel.Clear();
                f.MarqueeX0 = mx + sx; f.MarqueeY0 = my + sy;
                ui.Active = "f-marquee" + FSide;
            }
        }
        if (f.Pressing)
        {
            if (!ui.Down)
            {
                // A click on an item that was already selected selects only it (unless it became a drag).
                if (f.PressWasSelected && f.PressedOn != null) { f.Sel.Clear(); f.Sel.Add(f.PressedOn); f.Focus = f.Anchor = f.PressedOn; }
                f.Pressing = false;
            }
            else if (Math.Abs(mx - f.DownX) + Math.Abs(my - f.DownY) > 6 && f.PressedOn != null)
            {
                f.Pressing = false;
                if (!f.IsBin)
                {
                    if (!f.Sel.Contains(f.PressedOn)) { f.Sel.Clear(); f.Sel.Add(f.PressedOn); }
                    var paths = FilesSelectedPaths();
                    if (paths.Length > 0) Host?.StartDrag(paths);
                }
            }
        }
        if (f.Marquee)
        {
            if (!ui.Down) { f.Marquee = false; f.MarqueeBase = null; }
            else
            {
                // Scroll while the marquee is held at an edge.
                if (horizontal) { if (mx > body.Right - 20) f.Scroll += 14; else if (mx < body.Left + 20) f.Scroll -= 14; }
                else { if (my > body.Bottom - 20) f.Scroll += 14; else if (my < body.Top + 20) f.Scroll -= 14; }
                Anim.Busy = true;
                var m = new SKRect(Math.Min(f.MarqueeX0, mx + sx), Math.Min(f.MarqueeY0, my + sy), Math.Max(f.MarqueeX0, mx + sx), Math.Max(f.MarqueeY0, my + sy));
                m.Offset(-body.Left, -body.Top);
                f.Sel.Clear();
                if (f.MarqueeBase != null) foreach (var b in f.MarqueeBase) f.Sel.Add(b);
                for (int i = 0; i < f.Rects.Length && i < f.Items.Count; i++)
                {
                    var rr = f.Rects[i];
                    if (f.View.Mode == 0) rr = new SKRect(0, rr.Top, Math.Min(rr.Right, 340), rr.Bottom);
                    if (rr.IntersectsWith(m)) { f.Sel.Add(f.Items[i].Path); f.Focus = f.Items[i].Path; }
                }
            }
        }
        if (inBody && rPressed)
        {
            if (f.Heaviest)
            {
                if (hit != null) { if (!f.Sel.Contains(hit.Path)) FilesSelectPath(hit.Path); HeaviestMenu(f, mx, my); }
            }
            else if (hit != null && shift && shell.CanShowContextMenu && !f.IsBin)
            {
                if (!f.Sel.Contains(hit.Path)) FilesSelectPath(hit.Path);
                FilesSystemMenu(FilesSelectedPaths(), false, mx, my, extended: true);
            }
            else if (hit != null) { if (!f.Sel.Contains(hit.Path)) FilesSelectPath(hit.Path); FilesMenu(mx, my, background: false); }
            else { f.Sel.Clear(); FilesMenu(mx, my, background: true); }
        }
        if (inBody && mPressed && hit is { IsDirectory: true }) NewFilesTab(hit.Path, show: false);
    }

    // ---------- preview pane ----------

    void DrawFilesPreview(FilesView f, SKRect r)
    {
        P.Glass(r, 14);
        P.C.Save();
        P.ClipCard(r, 14);
        float x = r.Left + 16, w = r.Width - 32, y = r.Top + 16;
        var items = FilesSelectedItems().ToList();
        var it = items.Count == 1 ? items[0] : items.Count == 0 ? null : FilesFocusItem();
        if (items.Count > 1)
        {
            P.Text(L.P(items.Count, "{0:N0} item selected|{0:N0} items selected"), x, y + 10, 15, Theme.Text, true);
            long total = items.Where(i => !i.IsDirectory).Sum(i => i.Size);
            P.Text(Theme.Bytes((ulong)total), x, y + 36, 12.5f, Theme.Dim);
            int folders = items.Count(i => i.IsDirectory);
            if (folders > 0) P.Text(L.P(folders, "{0:N0} folder (size not counted)|{0:N0} folders (size not counted)"), x, y + 56, 11.5f, Theme.Dim);
            P.C.Restore();
            return;
        }
        if (it == null)
        {
            ItemIconBig(null, new SKRect(r.MidX - 48, y + 20, r.MidX + 48, y + 116));
            P.Text(P.Fit(f.Title, w, 15, true), r.MidX, y + 140, 15, Theme.Text, true, 0);
            P.Text(L.P(f.Items.Count, "{0:N0} item|{0:N0} items"), r.MidX, y + 162, 12, Theme.Dim, false, 0);
            P.Text(L.T("Select a file to preview it"), r.MidX, y + 190, 11.5f, Theme.Dim.A(0.8f), false, 0);
            P.C.Restore();
            return;
        }
        // The picture: a photo or thumbnail, a text excerpt, else the big icon.
        float picH = Math.Min(w, r.Height * 0.48f);
        var pic = new SKRect(x, y, x + w, y + picH);
        // Gone from the disk (checked by "Heaviest files"): said in place of the picture; name, size and folder stay.
        bool gone = f.Gone.Contains(it.Path), dated = !f.Heaviest || it.ModifiedUtc != default;
        if (!gone) FilesPreviewLoad(f, it);
        var thumb = !gone && dated && !it.IsDirectory && !f.IsBin ? Thumbs.Get(it.Path, 512, it.ModifiedUtc) : null;
        if (thumb != null)
        {
            var dst = FitInto(thumb.Width, thumb.Height, pic);
            P.Glow(dst, 4, 14, 4, SKColors.Black.A(0.45f));
            using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
            P.C.DrawImage(thumb, dst, paint);
        }
        else if (f.Preview?.Image is { } pimg)
        {
            var dst = FitInto(pimg.Width, pimg.Height, pic);
            using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
            P.C.DrawImage(pimg, dst, paint);
        }
        else if (f.Preview?.Text is { } text)
        {
            P.Fill(pic, 10, new SKColor(0, 0, 0, 70));
            float ly = pic.Top + 14;
            foreach (var line in text.Replace("\t", "    ").Replace("\r\n", "\n").Split('\n'))
            {
                if (ly > pic.Bottom - 8) break;
                P.Mono(P.Fit(line, w - 20, 11), pic.Left + 10, ly, 11, Theme.Text.A(0.85f));
                ly += 15;
            }
        }
        else
        {
            ItemIconBig(it, new SKRect(r.MidX - 64, pic.MidY - 64, r.MidX + 64, pic.MidY + 64));
            bool picture = PictureExts.Contains(it.Extension);
            string? note = gone ? L.T("This file is no longer there")
                         : it.IsDirectory || f.IsBin ? null
                         : picture ? Thumbs.Failed(it.Path, it.ModifiedUtc) ? L.T("No preview for this file") : L.T("Loading preview…")
                         : f.PreviewBusy ? L.T("Loading preview…") : L.T("No preview for this file");
            if (note != null) P.Text(P.Fit(note, w, 12), r.MidX, Math.Min(pic.Bottom - 8, pic.MidY + 84), 12, gone ? Theme.Warn : Theme.Dim, false, 0);
        }
        y = pic.Bottom + 22;
        foreach (var line in P.Wrap(DisplayName(it), w, 15, true).Take(3)) { P.Text(line, x, y, 15, Theme.Text, true); y += 20; }
        P.Text(P.Fit(f.IsBin ? (it.IsDirectory ? L.T("File folder") : TypeOf(it)) : TypeOf(it), w, 12), x, y + 2, 12, Theme.Dim);
        y += 28;
        void Fact(string k, string v)
        {
            if (y > r.Bottom - 56 || v.Length == 0) return;
            P.Text(k, x, y, 11.5f, Theme.Dim);
            P.Text(P.Fit(v, w - 110, 11.5f), x + 110, y, 11.5f, Theme.Text);
            y += 20;
        }
        if (!it.IsDirectory) Fact(L.T("Size"), L.P(it.Size, "{1} ({0:N0} byte)|{1} ({0:N0} bytes)", Theme.Bytes((ulong)Math.Max(0, it.Size))));
        if (thumb != null && Thumbs.Dimensions(it.Path) is { } dim) Fact(L.T("Dimensions"), $"{dim.Width} × {dim.Height}");
        else if (f.Preview != null) foreach (var (k, v) in f.Preview.Details) if (k is "Dimensions" or "Pages" or "Duration" or "Lines") Fact(L.T(k), v);
        if (f.IsBin && f.BinBy.GetValueOrDefault(it.Path) is { } b)
        {
            Fact(L.T("Original location"), Path.GetDirectoryName(b.OriginalPath) ?? "");
            Fact(L.T("Date deleted"), b.DeletedUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture));
        }
        else
        {
            if (dated) Fact(L.T("Date modified"), it.ModifiedUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture));
            if (it.CreatedUtc != default) Fact(L.T("Date created"), it.CreatedUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture));
            if (it.IsDirectory && f.FolderInfo is { } fi) Fact(L.T("Contains"), L.P(fi.files, "{0:N0} file|{0:N0} files") + ", " + L.P(fi.folders, "{0:N0} folder|{0:N0} folders"));
            if (f.Heaviest)
            {
                // The whole path, over as many lines as it takes.
                y += 4;
                string rest = it.Path;
                while (rest.Length > 0 && y < r.Bottom - 56)
                {
                    int n = rest.Length;
                    while (n > 1 && P.Measure(rest[..n], 11.5f) > w) n -= Math.Max(1, n / 16);
                    P.Text(rest[..n], x, y, 11.5f, Theme.Text.A(0.85f));
                    rest = rest[n..];
                    y += 16;
                }
            }
            else if (f.SearchMode) Fact(L.T("Folder"), Path.GetDirectoryName(it.Path) ?? "");
        }
        P.C.Restore();
        // Actions along the bottom.
        float by = r.Bottom - 46, bw = (w - 8) / 2;
        if (f.IsBin)
        {
            if (ui.Button("pv-restore", new SKRect(x, by, x + w, by + 32), L.T("Restore"), primary: true)) BinRestore();
        }
        else
        {
            if (ui.Button("pv-open", new SKRect(x, by, x + bw, by + 32), L.T("Open"), primary: true, enabled: !gone)) FilesOpen(it);
            if (it.IsDirectory ? ui.Button("pv-map", new SKRect(x + bw + 8, by, x + w, by + 32), L.T("Disk map")) : ui.Button("pv-ql", new SKRect(x + bw + 8, by, x + w, by + 32), L.T("Quick Look"), enabled: !gone))
            {
                if (it.IsDirectory) NewTab(it.Path, viewMode: 0);
                else ToggleQuickLook();
            }
        }
    }

    void ItemIconBig(FileItem? it, SKRect r)
    {
        if (it == null) { FolderGlyph(r.MidX, r.MidY, r.Width * 0.42f, FolderTint); return; }
        var img = FileIconImage(it.Path, it.IsDirectory, 256);
        if (img != null) DrawIcon(img, r);
        else if (it.IsDirectory) FolderGlyph(r.MidX, r.MidY, r.Width * 0.42f, FolderTint);
        else DocGlyph(r.MidX, r.MidY, r.Width * 0.4f, it.Name);
    }

    static readonly HashSet<string> PictureExts = new(StringComparer.OrdinalIgnoreCase) { "jpg", "jpeg", "png", "webp", "gif", "bmp" };

    /// <summary>Loads the preview pane's text or picture (anything the thumbnail cache doesn't cover) off the render thread.</summary>
    void FilesPreviewLoad(FilesView f, FileItem it)
    {
        if (f.PreviewFor != null && SamePath(f.PreviewFor, it.Path)) return;
        f.PreviewFor = it.Path;
        f.PreviewCts?.Cancel();
        f.Preview?.Dispose(); f.Preview = null; f.FolderInfo = null;
        var cts = f.PreviewCts = new CancellationTokenSource();
        var pane = cur;
        string path = it.Path;
        if (it.IsDirectory)
        {
            Task.Run(() =>
            {
                int files = 0, folders = 0;
                try
                {
                    foreach (var e in new DirectoryInfo(path).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true }))
                    {
                        if (cts.IsCancellationRequested) return;
                        if ((e.Attributes & FileAttributes.Directory) != 0) folders++; else files++;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return; }
                Later(pane, () => { if (f.PreviewCts == cts) f.FolderInfo = (files, folders, 0); });
            });
            return;
        }
        if (PictureExts.Contains(it.Extension) || f.IsBin) return;
        f.PreviewBusy = true;
        Task.Run(() =>
        {
            Explo.Preview.PreviewResult? res = null;
            try { res = previews.Load(path, 512, cts.Token, full: false); }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
            Later(pane, () =>
            {
                if (f.PreviewCts != cts) { res?.Dispose(); return; }
                f.Preview = res; f.PreviewBusy = false;
            });
        });
    }

    // ---------- status bar ----------

    void DrawFilesStatus(FilesView f, SKRect r)
    {
        // The task indicator at the right; the rest of the status stays left of it.
        r = new SKRect(r.Left, r.Top, DrawTasksIndicator(r), r.Bottom);
        float x = r.Left + 12, cy = r.MidY;
        string count = f.IsBin ? L.P(f.Items.Count, "{0:N0} item|{0:N0} items") : L.P(f.Items.Count, "{0:N0} item|{0:N0} items");
        x += P.Text(count, x, cy, 11.5f, Theme.Dim) + 18;
        var sel = FilesSelectedItems().ToList();
        if (sel.Count > 0)
        {
            string s = L.P(sel.Count, "{0:N0} item selected|{0:N0} items selected");
            long bytes = sel.Where(i => !i.IsDirectory).Sum(i => i.Size);
            if (bytes > 0 || sel.Any(i => !i.IsDirectory)) s += "  ·  " + Theme.Bytes((ulong)bytes);
            x += P.Text(s, x, cy, 11.5f, Theme.Text) + 18;
        }
        if (f.Loading) { x += P.Text(L.T("Loading…"), x, cy, 11.5f, Theme.Warn) + 18; }
        if (f.SearchMode)
        {
            string s = f.Searching ? L.F("Searching in {0}…", Pane.TitleOf(f.SearchRoot)) : L.F("Search finished in {0}", Pane.TitleOf(f.SearchRoot));
            x += P.Text(s, x, cy, 11.5f, f.Searching ? Theme.AccentHot : Theme.Dim) + 18;
            if (f.SearchSkipped > 0) x += P.Text(L.P(f.SearchSkipped, "{0:N0} folder could not be read|{0:N0} folders could not be read"), x, cy, 11.5f, Theme.Warn) + 18;
        }
        if (filesCut.Count > 0) x += P.Text(L.P(filesCut.Count, "{0:N0} item cut|{0:N0} items cut"), x, cy, 11.5f, Theme.Dim) + 18;
        if (!f.IsBin && !f.SearchMode && f.Watcher == null && !AddressBar.IsServer(f.Location) && f.Error == FolderError.None)
            P.Text(L.T("Not watching for changes (press F5 to refresh)"), r.Right - 12, cy, 11, Theme.Dim.A(0.8f), false, 1);
        else if (State.ShowHidden) P.Text(L.T("Hidden items shown"), r.Right - 12, cy, 11, Theme.Dim.A(0.8f), false, 1);
    }
}
