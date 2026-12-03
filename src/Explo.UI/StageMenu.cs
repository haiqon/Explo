// Explo, MIT License. See LICENSE.
// The menu is drawn as Chop's glass panels (https://github.com/whostea/chop, StageDraw.cs Glass) with
//   spring-eased hover. Copyright (c) 2026 whostea, MIT License.

using Explo.Rendering;
using SkiaSharp;

namespace Explo.UI;

/// <summary>Explo's own context menu, with "More options" opening the system's menu where the platform has one.</summary>
public sealed partial class Stage
{
    sealed class MenuItem
    {
        public string Label = "";
        public string Shortcut = "";
        public Action? Run;
        public bool Enabled = true, Danger, Separator;
        public static MenuItem Line => new() { Separator = true };
    }

    sealed class MenuState
    {
        public List<MenuItem> Items = new();
        public float X, Y;
        public SKRect R;
        public int Keyboard = -1;
        public bool Background;
        public uint Target;
    }

    MenuState? menu;
    const float MenuRow = 30, MenuSep = 9, MenuW = 250;

    void OpenMenuForSelection()
    {
        if (ix == null) return;
        var b = drawn.FirstOrDefault(d => d.id == selected).r;
        if (b.IsEmpty) b = new SKRect(W / 2, H / 2, W / 2, H / 2);
        OpenMenuAt(Math.Clamp(b.MidX, 0, W), Math.Clamp(b.MidY, 0, H), selected);
    }

    void OpenMenuAt(float x, float y, uint target)
    {
        if (ix == null) return;
        if (target == NoId || !ix.IsAlive(target)) target = 0;
        if (!sel.Contains(target)) Select(target);
        var m = new MenuState { X = x, Y = y, Target = target, Background = target == 0 && sel.Count == 1 };
        var items = SelectedItems();
        bool one = items.Length == 1, dir = one && ix.IsDir(items[0]), any = items.Length > 0;
        var list = m.Items;
        void Add(string label, string shortcut, Action run, bool enabled = true, bool danger = false) =>
            list.Add(new MenuItem { Label = label, Shortcut = shortcut, Run = run, Enabled = enabled, Danger = danger });

        if (m.Background)
        {
            if (!InArchive)
            {
                Add(L.T("New folder"), "Ctrl+Shift+N", () => NewItem(folder: true));
                Add(L.T("New text file"), "", () => NewItem(folder: false));
                Add(L.T("Paste"), "Ctrl+V", Paste, CanPaste);
                list.Add(MenuItem.Line);
            }
            if (!InArchive) { var rootPath = ix.RootPath; Add(L.T("Open in Files"), "", () => NewFilesTab(rootPath)); Add(L.T("Open in file manager"), "", () => shell.Open(rootPath)); }
            AddArchiveItems((l, s, r, e) => Add(l, s, r, e), items, background: true);
            list.Add(MenuItem.Line);
            Add(L.T("Copy path"), "Ctrl+Shift+C", CopyPaths);
            if (!InArchive) { Add(L.T("Heaviest files…"), "", () => OpenHeaviest(0)); Add(L.T("Find duplicates…"), "", () => FindDuplicates(0)); Add(L.T("Clean up…"), "", () => OpenCleanup(0)); Add(L.T("Disk timeline…"), "", OpenTimeline); }
            Add(L.T("Spaces…"), "Ctrl+B", OpenSpaces);
            if (!InArchive && cur.repos.Count > 0) Add(L.T("Repositories…"), "", OpenRepos);
            Add(L.T("Automation…"), "", () => OpenAutomation());
            if (!InArchive) { var rp = ix.RootPath; Add(L.T("Open terminal here"), "", () => OpenTerminalIn(rp)); if (Explo.Shell.DevTools.VsCode != null) Add(L.T("Open in VS Code"), "", () => OpenInCode(rp)); }
            Add(L.T("Rescan"), "F5", () => { if (scanRoot != null) Scan(scanRoot); });
            Add(L.T("Properties"), "Alt+Enter", ShowProperties);
        }
        else
        {
            Add(dir ? L.T("Open (fly in)") : L.T("Open"), "Enter", OpenSelection);
            Add(L.T("Quick Look"), "Space", ToggleQuickLook, one);
            if (dir && !InArchive)
            {
                var folder = ix.PathOf(items[0]);
                Add(L.T("Open in new tab"), "", () => NewTab(folder));
                if (IsSplit) Add(L.T("Open on the other side"), "", () => OpenOnOtherSide(folder));
            }
            if (dir) { var fid = items[0]; Add(L.T("Search in this folder"), "", () => SearchIn(fid)); if (!InArchive) { Add(L.T("Heaviest files…"), "", () => OpenHeaviest(fid)); Add(L.T("Find duplicates in this folder"), "", () => FindDuplicates(fid)); Add(L.T("Clean up this folder…"), "", () => OpenCleanup(fid)); } }
            if (one && !dir && shell.CanOpenWith) Add(L.T("Open with…"), "", OpenWith);
            if (!InArchive) { var mid = items.Length == 1 ? items[0] : selected; Add(MarkFor(mid) != null ? L.T("Edit mark…") : L.T("Mark…"), "", () => AskMark(mid), one); }
            if (dir && !InArchive) { var pid = items[0]; Add(L.T("Pin to places"), "", () => PinPlace(pid)); var af = ix.PathOf(items[0]); Add(L.T("New rule for this folder…"), "", () => OpenAutomation(af)); }
            if (one && FolderOf(items[0]) is { } tf) { Add(L.T("Open terminal here"), "", () => OpenTerminalIn(tf)); if (Explo.Shell.DevTools.VsCode != null) { var cp = ix.PathOf(items[0]); Add(L.T("Open in VS Code"), "", () => OpenInCode(cp)); } }
            if (!InArchive && one) { var sp = ix.PathOf(items[0]); Add(L.T("Show in Files"), "", () => ShowInFiles(sp)); }
            Add(InArchive ? L.T("Show archive in folder") : L.T("Show in folder"), "", () => shell.Reveal(InArchive ? ArchiveRoot : ix.PathOf(selected)), one);
            list.Add(MenuItem.Line);
            int before = list.Count;
            AddArchiveItems((l, s, r, e) => Add(l, s, r, e), items, background: false);
            if (list.Count > before) list.Add(MenuItem.Line);
            if (InArchive)
            {
                // Read-only: copying out is the one change-free action.
                Add(L.T("Copy"), "Ctrl+C", () => ToClipboard(cut: false), any);
            }
            else
            {
                Add(L.T("Cut"), "Ctrl+X", () => ToClipboard(cut: true), any);
                Add(L.T("Copy"), "Ctrl+C", () => ToClipboard(cut: false), any);
                Add(dir ? L.T("Paste into folder") : L.T("Paste"), "Ctrl+V", Paste, CanPaste);
                Add(L.T("Duplicate"), "Ctrl+D", Duplicate, any);
                Add(L.T("Rename"), "F2", BeginRename, one);
                if (dir)
                {
                    list.Add(MenuItem.Line);
                    Add(L.T("New folder inside"), "Ctrl+Shift+N", () => NewItem(folder: true));
                    Add(L.T("New text file inside"), "", () => NewItem(folder: false));
                }
                list.Add(MenuItem.Line);
                if (Ops.Trash != null) Add(L.F("Move to {0}", Ops.Trash.DisplayName), "Del", TrashSelection, any);
                Add(L.T("Delete permanently…"), "Shift+Del", () => AskDeletePermanently(), any, danger: true);
            }
            list.Add(MenuItem.Line);
            Add(items.Length > 1 ? L.T("Copy paths") : L.T("Copy path"), "Ctrl+Shift+C", CopyPaths, any);
            Add(L.T("Properties"), "Alt+Enter", ShowProperties);
        }
        if (shell.CanShowContextMenu && !InArchive)
        {
            list.Add(MenuItem.Line);
            bool bg = m.Background;
            var paths = bg ? new[] { ix.RootPath } : SelectedPaths();
            float mx0 = x, my0 = y;
            Add(L.T("More options (Windows)…"), "", () => Host?.ShowSystemMenu(paths, bg, mx0, my0, shift, verb => Later(() =>
            {
                if (verb == "delete") TrashSelection();
                else if (verb == "rename") BeginRename();
            })), paths.Length > 0);
        }
        menu = m;
    }

    float MenuHeight(MenuState m) => m.Items.Sum(i => i.Separator ? MenuSep : MenuRow) + 12;

    void DrawMenu()
    {
        if (menu == null) return;
        var m = menu;
        float h = MenuHeight(m);
        float x = Math.Min(m.X, W - MenuW - 8), y = m.Y + h > H - 8 ? Math.Max(8, m.Y - h) : m.Y;
        m.R = new SKRect(x, y, x + MenuW, y + h);
        float o = ui.Sp("menuOpen", 0, 700, 0.85f).To(1, dt);
        ui.PointerOverUi = true;

        // A click outside closes it (and does nothing else).
        if ((ui.Pressed || ui.RPressed) && !m.R.Contains(ui.Mx, ui.My)) { menu = null; ui.Sp("menuOpen").Snap(0); ui.Pressed = ui.RPressed = false; return; }

        P.C.Save();
        P.C.Translate(0, (1 - o) * -6);
        P.Glass(m.R, 14, Math.Clamp(o, 0, 1));
        float ry = m.R.Top + 6;
        for (int i = 0; i < m.Items.Count; i++)
        {
            var it = m.Items[i];
            if (it.Separator) { P.Line(m.R.Left + 12, ry + MenuSep / 2, m.R.Right - 12, ry + MenuSep / 2, Theme.Line.A(0.8f)); ry += MenuSep; continue; }
            var row = new SKRect(m.R.Left + 6, ry, m.R.Right - 6, ry + MenuRow);
            bool hot = it.Enabled && (ui.Hot(row) || m.Keyboard == i);
            if (ui.Hot(row)) { m.Keyboard = -1; if (it.Enabled) ui.Cursor = 1; }
            float hv = ui.Sp("mi" + i, 0, 600, 1).To(hot ? 1 : 0, dt);
            P.Highlight(row, 8, hv, it.Danger);
            var tc = !it.Enabled ? Theme.Dim.A(0.5f) : it.Danger ? new SKColor(255, 130, 130) : Theme.Text;
            P.Text(it.Label, row.Left + 12, row.MidY, 12.5f, tc);
            if (it.Shortcut.Length > 0) P.Text(it.Shortcut, row.Right - 10, row.MidY, 11, Theme.Dim.A(it.Enabled ? 0.9f : 0.4f), false, 1);
            if (it.Enabled && ui.Hot(row) && ui.Pressed) ui.Active = "menu" + i;
            if (ui.Active == "menu" + i && ui.Released && ui.Hot(row)) { Run(it); P.C.Restore(); return; }
            ry += MenuRow;
        }
        P.C.Restore();
    }

    void Run(MenuItem it)
    {
        menu = null;
        ui.Sp("menuOpen").Snap(0);
        it.Run?.Invoke();
    }

    void MenuKey(Keys k)
    {
        var m = menu!;
        int n = m.Items.Count;
        int Step(int from, int d)
        {
            for (int i = 1; i <= n; i++)
            {
                int j = ((from + d * i) % n + n) % n;
                if (!m.Items[j].Separator && m.Items[j].Enabled) return j;
            }
            return -1;
        }
        switch (k)
        {
            case Keys.Escape: menu = null; ui.Sp("menuOpen").Snap(0); break;
            case Keys.Down: m.Keyboard = Step(m.Keyboard < 0 ? -1 : m.Keyboard, 1); break;
            case Keys.Up: m.Keyboard = Step(m.Keyboard < 0 ? n : m.Keyboard, -1); break;
            case Keys.Enter: if (m.Keyboard >= 0) Run(m.Items[m.Keyboard]); break;
        }
    }
}
