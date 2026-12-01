// Explo, MIT License. See LICENSE.
using Explo.Animation;
using Explo.Rendering;
using Explo.Search;
using Explo.Shell;
using SkiaSharp;

namespace Explo.UI;

/// <summary>
/// The command palette (Ctrl+K or Ctrl+Shift+P): every command Explo has, plus the open tabs, saved workspaces,
/// places, repositories and recent searches, found by typing a few letters of their name. Recently used
/// commands come first while nothing is typed; a path that exists can be gone to directly.
/// </summary>
public sealed partial class Stage
{
    sealed class PaletteState
    {
        public string Query = "";
        public int Pick;
        public float Scroll;
        public bool Closing;
        public List<Command> All = new();
        /// <summary>The tab's git generation the list was built with: repositories read later are added.</summary>
        public int GitGen;
        public List<(Command c, List<int> hits)> Shown = new();
    }

    PaletteState? palette;
    const int RecentCommandsKept = 12;

    void OpenPalette()
    {
        menu = null;
        searchFocus = false;
        var p = palette = new PaletteState { All = BuildCommands(), GitGen = cur.gitGen };
        FilterPalette(p);
    }

    void ClosePalette() { if (palette != null) palette.Closing = true; }

    /// <summary>Everything the palette lists, as it applies right now (greyed out when it needs what isn't there).</summary>
    List<Command> BuildCommands()
    {
        var L = new List<Command>();
        bool has = ix != null, disk = has && !InArchive, any = has && sel.Count > 0 && (selected != 0 || sel.Count > 1);
        bool one = has && sel.Count <= 1;
        string? folder = has ? FolderOf(selected) : null;
        void Add(string id, string title, string group, Action run, string key = "", bool enabled = true, string words = "") =>
            L.Add(new Command { Id = id, Title = title, Group = group, Run = run, Shortcut = key, Enabled = enabled, Keywords = words });

        // Files
        Add("file.open-folder", "Open folder…", "File", PickRoot, "Ctrl+O", words: "root browse");
        Add("file.rescan", "Rescan", "File", () => { if (scanRoot != null) Scan(scanRoot); }, "F5", scanRoot != null, "refresh reload");
        Add("file.open", "Open selection", "File", OpenSelection, "Enter", has);
        Add("file.quicklook", "Quick Look", "File", ToggleQuickLook, "Space", has && one, "preview");
        Add("file.show", "Show in folder", "File", () => shell.Reveal(InArchive ? ArchiveRoot : ix!.PathOf(selected)), "", has && one, "reveal explorer");
        Add("file.new-folder", "New folder", "File", () => NewItem(folder: true), "Ctrl+Shift+N", disk, "create directory");
        Add("file.new-text", "New text file", "File", () => NewItem(folder: false), "", disk, "create");
        Add("file.copy", "Copy", "Edit", () => ToClipboard(cut: false), "Ctrl+C", any);
        Add("file.cut", "Cut", "Edit", () => ToClipboard(cut: true), "Ctrl+X", any && disk);
        Add("file.paste", "Paste", "Edit", Paste, "Ctrl+V", disk && CanPaste);
        Add("file.copy-path", "Copy path", "Edit", CopyPaths, "Ctrl+Shift+C", has);
        Add("file.duplicate", "Duplicate", "Edit", Duplicate, "Ctrl+D", any && disk);
        Add("file.rename", "Rename", "Edit", BeginRename, "F2", any && disk && one);
        Add("file.trash", "Move to Recycle Bin", "Edit", TrashSelection, "Del", any && disk, "delete remove trash");
        Add("file.delete", "Delete permanently…", "Edit", () => AskDeletePermanently(), "Shift+Del", any && disk, "remove erase");
        Add("file.undo", "Undo", "Edit", Undo, "Ctrl+Z", Ops.LastUndoable != null);
        Add("file.select-all", "Select all", "Edit", SelectAll, "Ctrl+A", has);
        Add("file.properties", "Properties", "File", ShowProperties, "Alt+Enter", has);
        Add("file.terminal", "Open terminal here", "Developer", () => { if (folder != null) OpenTerminalIn(folder); }, "", folder != null, "shell console powershell cmd");
        if (DevTools.VsCode != null) Add("file.vscode", "Open in VS Code", "Developer", () => OpenInCode(ix!.PathOf(selected)), "", disk, "editor code");
        Add("dev.repos", "Repositories…", "Developer", OpenRepos, "", disk && cur.repos.Count > 0, "git branch");

        // Views and navigation
        for (int i = 0; i < ViewNames.Length; i++) { var v = (ViewMode)i; Add("view." + v.ToString().ToLowerInvariant(), ViewNames[i] + " view", "View", () => SetView(v), (i + 1).ToString(), has); }
        Add("view.fit", "Fit selection", "View", () => FitTo(selected, true), "F", has, "zoom");
        Add("view.root", "Go to root", "View", () => { Select(0); FitTo(0, true); }, "Home", has, "top");
        Add("view.up", "Up one folder", "View", () => { if (selected != 0) { Select(ix!.Parent[selected]); FitTo(selected, true); } }, "Backspace", has && selected != 0, "parent");
        Add("view.info", infoOpen ? "Hide info panel" : "Show info panel", "View", () => infoOpen = !infoOpen, "", true, "details sidebar");
        Add("view.fullscreen", "Full screen", "View", () => Host?.ToggleFullscreen(), "F11");

        // Tabs
        Add("tab.new", "New tab", "Tabs", () => { if (active.scanRoot != null) NewTab(active.scanRoot, select: SelectedPathOf(active)); }, "Ctrl+T", active.scanRoot != null, "duplicate");
        Add("tab.close", "Close tab", "Tabs", () => CloseTab(active), "Ctrl+W", tabs.Count > 1);
        Add("tab.next", "Next tab", "Tabs", () => CycleTab(1), "Ctrl+Tab", tabs.Count > 1);
        Add("tab.prev", "Previous tab", "Tabs", () => CycleTab(-1), "Ctrl+Shift+Tab", tabs.Count > 1);
        Add("tab.split", IsSplit ? "Close split view" : "Split view", "Tabs", ToggleSplit, "Ctrl+\\", true, "side by side dual pane");

        // Tools
        Add("tool.search", "Search", "Tools", () => searchFocus = true, "Ctrl+F", has, "find filter");
        Add("tool.dupes", "Find duplicates…", "Tools", () => FindDuplicates(0), "", disk, "same identical copies");
        Add("tool.cleanup", "Clean up…", "Tools", () => OpenCleanup(0), "", disk, "junk cache free space");
        Add("tool.timeline", "Disk timeline…", "Tools", OpenTimeline, "", disk, "history growth snapshot");
        Add("tool.spaces", "Spaces…", "Tools", OpenSpaces, "Ctrl+B", true, "workspaces places marks");
        Add("tool.automation", "Automation…", "Tools", () => OpenAutomation(), "", true, "rules sort organize organise batch rename watch");
        foreach (var rule in Rules.Rules.Where(x => x.Enabled)) { var rr = rule; Add("rule." + rr.Id, "Run rule: " + rr.Name, "Automation", () => { var plan = AutomationPlanner.Plan(rr.Clone(), DateTime.Now); if (plan.Errors.Count > 0 && plan.RunnableCount == 0) Toast(plan.Errors[0]); else if (rr.Action == RuleAction.Trash) Confirm("Send to the Recycle Bin?", $"{plan.RunnableCount:N0} files matched by \"{rr.Name}\" go to the Recycle Bin.", "Move to Recycle Bin", true, () => RunPlan(plan)); else RunPlan(plan); }, "", true, rr.Folder); }
        Add("tool.save-workspace", "Save workspace…", "Tools", AskSaveWorkspace, "", has);
        Add("tool.pin", "Pin to places", "Tools", () => PinPlace(selected), "", disk && ix!.IsDir(selected), "bookmark favourite");
        Add("tool.mark", "Mark…", "Tools", () => AskMark(selected), "", disk && one, "color colour note label tag");
        Add("app.settings", "Settings", "Explo", () => { settingsOpen = true; settingsTab = 0; }, "Ctrl+,", true, "preferences options");
        Add("app.about", "About Explo", "Explo", () => { settingsOpen = true; settingsTab = 1; }, "F1", true, "help keys shortcuts version");
        Add("app.watch", State.WatchChanges ? "Stop watching for changes" : "Watch for changes", "Explo", () => SetWatching(!State.WatchChanges), "", true, "live");

        // Things to go to
        for (int i = 0; i < tabs.Count; i++)
        {
            var t = tabs[i];
            if (t == active || t.scanRoot == null) continue;
            Add("go.tab." + t.Id, "Tab: " + t.Title, "Go to", () => ShowTab(t), "", true, t.scanRoot);
        }
        foreach (var w in Spaces.Workspaces) Add("go.ws." + w.Name, "Workspace: " + w.Name, "Go to", () => OpenWorkspace(w), "", true, "open");
        foreach (var pl in Spaces.Places) Add("go.place." + pl.Path, "Place: " + pl.Label, "Go to", () => GoToPlace(pl), "", true, pl.Path);
        foreach (var r in cur.repos) { var root = r.Root; Add("go.repo." + root, "Repository: " + Pane.TitleOf(root), "Go to", () => GoToPath(root), "", true, (r.Status.Branch ?? "") + " " + root); }
        foreach (var q in State.RecentSearches.Take(8)) { var qq = q; Add("go.search." + q, "Search: " + q, "Recent search", () => { searchFocus = true; SetQuery(qq); }, "", has); }
        return L;
    }

    void FilterPalette(PaletteState p)
    {
        p.Shown.Clear();
        p.Scroll = 0; p.Pick = 0;
        var q = p.Query.Trim();
        if (q.Length == 0)
        {
            // Recent first, then the rest in their order.
            var recent = State.RecentCommands.Select(id => p.All.FirstOrDefault(c => c.Id == id)).Where(c => c != null).Cast<Command>().ToList();
            foreach (var c in recent) p.Shown.Add((c, new List<int>()));
            foreach (var c in p.All) if (!recent.Contains(c) && !c.Id.StartsWith("go.search.", StringComparison.Ordinal)) p.Shown.Add((c, new List<int>()));
        }
        else
        {
            var scored = new List<(Command c, List<int> hits, int score)>();
            foreach (var c in p.All)
            {
                var hits = new List<int>();
                int? s = Fuzzy.Score(q, c.Title, hits);
                if (s == null && KeywordsMatch(q, c.Keywords)) { s = 4; hits.Clear(); }
                if (s == null && Fuzzy.Score(q, c.Group + " " + c.Title) is int gs) { s = gs - 8; hits.Clear(); }
                if (s is not int score) continue;
                int r = State.RecentCommands.IndexOf(c.Id);
                if (r >= 0) score += Math.Max(2, 12 - r);
                if (!c.Enabled) score -= 20;
                scored.Add((c, hits, score));
            }
            foreach (var (c, h, _) in scored.OrderByDescending(x => x.score)) p.Shown.Add((c, h));
            // A path typed in: go there.
            if (LooksLikePath(q) && (Directory.Exists(q) || File.Exists(q)))
            {
                var path = q;
                p.Shown.Insert(0, (new Command { Id = "go.path", Title = "Go to " + path, Group = "Path", Run = () => GoToPath(Path.GetFullPath(path)) }, new List<int>()));
            }
        }
        p.Pick = p.Shown.FindIndex(x => x.c.Enabled);
        if (p.Pick < 0) p.Pick = 0;
    }

    /// <summary>Every typed word starts one of the command's other words ("del" finds "delete").</summary>
    static bool KeywordsMatch(string q, string keywords)
    {
        if (keywords.Length == 0) return false;
        var kw = keywords.Split(new[] { ' ', '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        return q.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => kw.Any(k => k.StartsWith(w, StringComparison.OrdinalIgnoreCase)));
    }

    static bool LooksLikePath(string s) =>
        s.StartsWith('/') || s.StartsWith('\\') || s.StartsWith('~') || (s.Length >= 2 && s[1] == ':' && char.IsLetter(s[0]));

    void RunPaletteItem(int i)
    {
        var p = palette;
        if (p == null || i < 0 || i >= p.Shown.Count) return;
        var c = p.Shown[i].c;
        if (!c.Enabled) return;
        ClosePalette();
        if (c.Id != "go.path")
        {
            State.RecentCommands.Remove(c.Id);
            State.RecentCommands.Insert(0, c.Id);
            if (State.RecentCommands.Count > RecentCommandsKept) State.RecentCommands.RemoveRange(RecentCommandsKept, State.RecentCommands.Count - RecentCommandsKept);
        }
        c.Run();
    }

    void MovePick(PaletteState p, int step)
    {
        if (p.Shown.Count == 0) return;
        int i = p.Pick;
        for (int n = 0; n < p.Shown.Count; n++)
        {
            i = Math.Clamp(i + step, 0, p.Shown.Count - 1);
            if (p.Shown[i].c.Enabled) { p.Pick = i; break; }
            if (i == 0 || i == p.Shown.Count - 1) break;
        }
        EnsurePickVisible(p);
    }

    const float PaletteRow = 34;
    int paletteVisible = 10;

    void EnsurePickVisible(PaletteState p)
    {
        float top = p.Pick * PaletteRow, bottom = top + PaletteRow, view = paletteVisible * PaletteRow;
        if (top < p.Scroll) p.Scroll = top;
        if (bottom > p.Scroll + view) p.Scroll = bottom - view;
    }

    bool PaletteKey(Keys k)
    {
        if (palette == null || palette.Closing) return false;
        var p = palette;
        switch (k)
        {
            case Keys.Escape: ClosePalette(); break;
            case Keys.Enter: RunPaletteItem(p.Pick); break;
            case Keys.Up: MovePick(p, -1); break;
            case Keys.Down: MovePick(p, 1); break;
            case Keys.PageUp: MovePick(p, -paletteVisible); break;
            case Keys.PageDown: MovePick(p, paletteVisible); break;
            case Keys.Back:
                if (p.Query.Length > 0) { p.Query = ctrl ? "" : p.Query[..^1]; FilterPalette(p); }
                break;
            case Keys.K when ctrl: ClosePalette(); break;
            case Keys.P when ctrl && shift: ClosePalette(); break;
        }
        return true;
    }

    bool PaletteText(string s)
    {
        if (palette == null || palette.Closing) return false;
        var clean = new string(s.Where(ch => !char.IsControl(ch)).ToArray());
        if (clean.Length > 0) { palette.Query += clean; FilterPalette(palette); }
        return true;
    }

    void DrawPalette()
    {
        if (palette == null) return;
        var p = palette;
        var spr = ui.Sp("palette", 0, 520, 0.85f);
        spr.T = p.Closing ? 0 : 1;
        float s = spr.Step(dt);
        if (Math.Abs(spr.X - spr.T) > 0.002f || Math.Abs(spr.V) > 0.01f) Anim.Busy = true;
        if (p.Closing && s < 0.02f) { palette = null; return; }
        if (!p.Closing && p.GitGen != cur.gitGen)
        {
            p.GitGen = cur.gitGen;
            p.All = BuildCommands();
            var keep = p.Pick < p.Shown.Count ? p.Shown[p.Pick].c.Id : null;
            FilterPalette(p);
            if (keep != null && p.Shown.FindIndex(x => x.c.Id == keep) is int at and >= 0) { p.Pick = at; EnsurePickVisible(p); }
        }
        float a = Math.Clamp(s, 0, 1);
        P.Fill(new SKRect(0, 0, W, H), 0, new SKColor(0, 0, 0, (byte)(90 * a)));
        ui.Block(new SKRect(0, 0, W, H));
        float cw = Math.Clamp(W * 0.5f, Math.Min(W - 32, 520), 720);
        paletteVisible = Math.Max(4, Math.Min(12, (int)((H * 0.62f - 70) / PaletteRow)));
        int rows = Math.Max(1, Math.Min(paletteVisible, p.Shown.Count));
        float ch = 62 + rows * PaletteRow + 12;
        float top = Math.Max(16, H * 0.12f) - (1 - s) * 16;
        var r = new SKRect(W / 2 - cw / 2, top, W / 2 + cw / 2, top + ch);
        // A click outside closes it.
        if (ui.Pressed && !r.Contains(mx, my)) { ClosePalette(); return; }
        P.Glow(r, 18, 36, 12, new SKColor(0, 0, 0, (byte)(170 * a)));
        P.Glass(r, 18, a);
        if (s < 0.4f || p.Closing) return;

        // The input line.
        var inp = new SKRect(r.Left + 12, r.Top + 12, r.Right - 12, r.Top + 50);
        P.Fill(inp, 10, new SKColor(0, 0, 0, 90));
        float tx = inp.Left + 14;
        if (p.Query.Length == 0) P.Text("Type a command, a tab, a place, a repository or a path", tx, inp.MidY, 13.5f, Theme.Dim.A(0.85f));
        float qw = P.Text(P.Fit(p.Query, inp.Width - 90, 14), tx, inp.MidY, 14, Theme.Text);
        if ((int)(time * 2) % 2 == 0) P.Line(tx + qw + 2, inp.MidY - 8, tx + qw + 2, inp.MidY + 8, Theme.Accent, 1.4f);
        Anim.Busy = true;   // caret blink
        P.Text($"{p.Shown.Count}", inp.Right - 12, inp.MidY, 11, Theme.Dim, false, 1);

        var list = new SKRect(r.Left + 8, inp.Bottom + 8, r.Right - 8, r.Bottom - 8);
        if (p.Shown.Count == 0) { P.Text("Nothing matches", list.MidX, list.Top + PaletteRow / 2, 12.5f, Theme.Dim, false, 0); return; }
        float maxScroll = Math.Max(0, p.Shown.Count * PaletteRow - list.Height);
        if (list.Contains(mx, my) && ui.Wheel != 0) { p.Scroll = Math.Clamp(p.Scroll - ui.Wheel * 60, 0, maxScroll); ui.Wheel = 0; }
        p.Scroll = Math.Clamp(p.Scroll, 0, maxScroll);
        P.C.Save();
        P.C.ClipRect(list);
        bool recentHead = p.Query.Trim().Length == 0 && State.RecentCommands.Count > 0;
        for (int i = (int)(p.Scroll / PaletteRow); i < p.Shown.Count; i++)
        {
            float ry = list.Top + i * PaletteRow - p.Scroll;
            if (ry > list.Bottom) break;
            var (c, hits) = p.Shown[i];
            var row = new SKRect(list.Left, ry, list.Right, ry + PaletteRow - 2);
            bool hot = ui.Hot(row) && list.Contains(mx, my);
            if (hot && c.Enabled && (Math.Abs(mx - paletteMouse.x) > 0.5f || Math.Abs(my - paletteMouse.y) > 0.5f)) p.Pick = i;
            if (i == p.Pick) P.Fill(row, 8, Theme.Accent.A(0.18f));
            else if (hot && c.Enabled) P.Fill(row, 8, Theme.CtlHot.A(0.5f));
            var col = c.Enabled ? Theme.Text : Theme.Dim.A(0.7f);
            float x = row.Left + 14;
            // The title, with the matched letters in the accent colour.
            if (hits.Count == 0) P.Text(P.Fit(c.Title, row.Width * 0.62f, 13), x, row.MidY, 13, col);
            else
            {
                var title = P.Fit(c.Title, row.Width * 0.62f, 13);
                for (int k = 0; k < title.Length; k++)
                {
                    var chs = title[k].ToString();
                    bool hit = hits.Contains(k) && !(title.EndsWith('…') && k == title.Length - 1);
                    x += P.Text(chs, x, row.MidY, 13, hit && c.Enabled ? Theme.AccentHot : col, hit);
                }
            }
            float rx = row.Right - 12;
            if (c.Shortcut.Length > 0)
            {
                float kw = P.Measure(c.Shortcut, 11) + 14;
                var kr = new SKRect(rx - kw, row.MidY - 10, rx, row.MidY + 10);
                P.Fill(kr, 6, Theme.Ctl);
                P.Text(c.Shortcut, kr.MidX, kr.MidY, 11, Theme.Dim, false, 0);
                rx -= kw + 10;
            }
            string group = recentHead && i < State.RecentCommands.Count && State.RecentCommands.Contains(c.Id) ? "Recent" : c.Group;
            P.Text(group, rx, row.MidY, 11, Theme.Dim.A(0.9f), false, 1);
            if (hot && c.Enabled)
            {
                ui.Cursor = 1;
                if (ui.Pressed) ui.Active = "pal" + i;
                if (ui.Active == "pal" + i && ui.Released) { P.C.Restore(); RunPaletteItem(i); return; }
            }
        }
        P.C.Restore();
        paletteMouse = (mx, my);
    }

    (float x, float y) paletteMouse;

    // ---------- headless helpers (tests, screenshots) ----------

    public void PaletteForShot(string query = "") => Later(() => { OpenPalette(); if (query.Length > 0) { palette!.Query = query; FilterPalette(palette); } });
    public bool PaletteOpen { get { lock (Sync) return palette != null; } }
    public IReadOnlyList<string> PaletteTitles { get { lock (Sync) return palette?.Shown.Select(x => x.c.Title).ToList() ?? new List<string>(); } }
}
