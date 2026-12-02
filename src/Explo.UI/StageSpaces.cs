// Explo, MIT License. See LICENSE.
// Marks drawn on items and kept by path follow UltraExplorer (https://github.com/So2K/UltraExplorer),
//   src/UltraExplorer/Services/FolderMarkService.cs. Copyright (c) 2026 UltraExplorer contributors, MIT License.

using Explo.Animation;
using Explo.FileSystem;
using Explo.Rendering;
using Explo.Workspaces;
using SkiaSharp;

namespace Explo.UI;

/// <summary>
/// Spatial workspaces: named sets of tabs (roots, views, selections, cameras, split) to switch between; places,
/// folders pinned with the camera they were seen with; and marks, a colour and a note on any item, drawn on the
/// map. Ctrl+B or "Spaces…" opens the card that lists all three.
/// </summary>
public sealed partial class Stage
{
    SpacesStore? spacesStore;
    SpacesStore Spaces => spacesStore ??= SpacesStore.Load();

    static readonly SKColor[] MarkColors =
    {
        new(200, 200, 210), new(240, 84, 84), new(245, 170, 60), new(90, 200, 120), new(80, 160, 245), new(170, 110, 240),
    };

    // ---------- tabs as data ----------

    List<TabState> CurrentTabs() => tabs.Where(Saveable).Select(p => p.filesA is { } f ? new TabState
    {
        Root = FilesRoot(f), Files = true, Selected = p.files!.Focus, View = p.view,
        Second = p.files2 is { } f2 ? FilesRoot(f2) : null, Side = p.Dual ? p.side : 0, DualSplit = p.dualSplit,
    } : new TabState
    {
        Root = p.scanRoot!, View = p.view, Selected = SelectedPathOf(p) ?? p.selectOnLoad,
        CamX = p.ix != null ? p.camX : p.cameraOnLoad?.x, CamY = p.ix != null ? p.camY : p.cameraOnLoad?.y, Zoom = p.ix != null ? p.tgtZ : p.cameraOnLoad?.z,
    }).ToList();

    static string FilesRoot(FilesView f) => f.IsBin ? f.Location : f.SearchMode ? f.SearchRoot : f.Location;

    /// <summary>Replaces every tab with <paramref name="saved"/> (each indexes its root when first shown).</summary>
    void RestoreTabs(IReadOnlyList<TabState> saved, int activeTab, int splitTab, double splitAtValue)
    {
        var usable = saved.Where(Usable).ToList();
        if (usable.Count == 0) return;
        foreach (var p in tabs.ToArray())
        {
            On(p, () => { StopWatching(); scanCts?.Cancel(); searchCts?.Cancel(); tmBmp?.Dispose(); tmBmp = null; preview?.Dispose(); preview = null; });
            FilesClose(p);
        }
        tabs.Clear();
        splitLeft = splitRight = null;
        foreach (var t in usable)
        {
            if (t.Files)
            {
                var fp = new Pane { files = new FilesView(), view = t.View };
                tabs.Add(fp);
                if (t.Second is { Length: > 0 })
                {
                    fp.files2 = new FilesView();
                    fp.dualSplit = (float)Math.Clamp(t.DualSplit, 0.2, 0.8);
                    fp.side = Math.Clamp(t.Side, 0, 1);
                }
                OnFiles(fp, fp.filesA!, () => FilesGo(t.Root, select: fp.side == 0 ? t.Selected : null));
                if (fp.files2 != null) OnFiles(fp, fp.files2, () => FilesGo(t.Second!, select: fp.side == 1 ? t.Selected : null));
                continue;
            }
            tabs.Add(new Pane
            {
                scanRoot = t.Root, view = t.View, selectOnLoad = t.Selected,
                cameraOnLoad = t.CamX is { } x && t.CamY is { } y && t.Zoom is { } z ? (x, y, z) : null,
            });
        }
        active = cur = tabs[Math.Clamp(activeTab, 0, tabs.Count - 1)];
        if (splitTab >= 0 && splitTab < tabs.Count && tabs[splitTab] != active) { splitLeft = active; splitRight = tabs[splitTab]; }
        splitAt = (float)Math.Clamp(splitAtValue, 0.2, 0.8);
        mode = Mode.None;
    }

    NamedWorkspace Snapshot(string name)
    {
        var list = tabs.Where(Saveable).ToList();
        var other = IsSplit ? (active == splitLeft ? splitRight : splitLeft) : null;
        return new NamedWorkspace
        {
            Name = name, SavedUtc = DateTime.UtcNow, Tabs = CurrentTabs(), ActiveTab = Math.Max(0, list.IndexOf(active)),
            SplitTab = other != null ? list.IndexOf(other) : -1, SplitAt = splitAt,
        };
    }

    /// <summary>The name the automatic workspace is saved under (English, kept in spaces.json; shown through <see cref="WorkspaceName"/>).</summary>
    const string AutoName = "Before switching (automatic)";

    /// <summary>A workspace's name as shown: the automatic one in the interface language.</summary>
    static string WorkspaceName(string name) => name == AutoName ? L.T("Before switching (automatic)") : name;

    /// <summary>The name of mark colour <paramref name="i"/> in the interface language.</summary>
    static string MarkColorName(int i) => i switch
    {
        0 => L.T("None"),
        1 => L.T("Red"),
        2 => L.T("Amber"),
        3 => L.T("Green"),
        4 => L.T("Blue"),
        5 => L.T("Violet"),
        _ => L.T(ItemMark.ColorNames[i]),
    };

    void OpenWorkspace(NamedWorkspace w)
    {
        if (w.Tabs.Count == 0) return;
        if (w.Name != AutoName) Spaces.SaveWorkspace(Snapshot(AutoName));
        RestoreTabs(w.Tabs, w.ActiveTab, w.SplitTab, w.SplitAt);
        Toast(L.P(w.Tabs.Count, "Workspace \"{1}\": {0:N0} tab|Workspace \"{1}\": {0:N0} tabs", WorkspaceName(w.Name)));
    }

    void AskSaveWorkspace()
    {
        Input(L.T("Save workspace"), L.P(tabs.Count(p => p.scanRoot != null), "Name for this {0} tab (an existing name is replaced)|Name for these {0} tabs (an existing name is replaced)"), L.T("Workspace"), selectStem: false,
              n => n.Trim().Length == 0 ? L.T("Give it a name") : n.Trim() == AutoName ? L.T("That name is used for the automatic one") : null,
              n => { Spaces.SaveWorkspace(Snapshot(n.Trim())); Toast(L.F("Saved \"{0}\"", n.Trim())); });
    }

    // ---------- places ----------

    void PinPlace(uint id)
    {
        if (ix == null || scanRoot == null) return;
        if (!ix.IsDir(id)) id = ix.Parent[id];
        var path = ix.PathOf(id);
        string label = id == 0 ? Pane.TitleOf(ix.RootPath) : ix.Name[id];
        Spaces.AddPlace(new Place { Label = label, Root = scanRoot, Path = path, View = (int)view, CamX = camX, CamY = camY, Zoom = tgtZ });
        Toast(L.F("Pinned \"{0}\" to places", label));
    }

    void GoToPlace(Place pl)
    {
        var tab = tabs.FirstOrDefault(p => p.scanRoot != null && NameRules.PathsEqual(p.scanRoot, pl.Root));
        if (tab == null)
        {
            if (!Directory.Exists(pl.Root) && !File.Exists(pl.Root)) { Toast(L.F("\"{0}\" is not there any more", pl.Root)); return; }
            tab = NewTab(pl.Root, viewMode: pl.View, select: pl.Path);
            tab.cameraOnLoad = pl.CamX is { } x && pl.CamY is { } y && pl.Zoom is { } z ? (x, y, z) : null;
            return;
        }
        ShowTab(tab);
        On(tab, () =>
        {
            if (ix?.Find(pl.Path) is not uint id) { Toast(L.F("\"{0}\" is not in this tab any more", pl.Label)); return; }
            Select(id);
            if (view == ViewMode.Map && pl.CamX is { } x && pl.CamY is { } y && pl.Zoom is { } z) FlyCamera(x, y, z);
            else FitTo(id, true);
        });
    }

    /// <summary>Goes to a path: in the tab whose root holds it, or a new tab on its folder.</summary>
    void GoToPath(string path)
    {
        foreach (var p in tabs)
        {
            if (p.ix?.Find(path) is not uint id) continue;
            ShowTab(p);
            On(p, () => Reveal(id));
            return;
        }
        bool dir = Directory.Exists(path);
        var folder = dir ? path : Path.GetDirectoryName(path);
        if (folder == null || !Directory.Exists(folder)) { Toast(L.F("\"{0}\" is not there any more", path)); return; }
        NewTab(folder, select: dir ? null : path);
    }

    void FlyCamera(double x, double y, double zoom) { tgtZ = zoom; flyX = x; flyY = y; fly = true; }

    // ---------- marks ----------

    ItemMark? MarkFor(uint id)
    {
        var p = cur;
        if (p.ix == null) return null;
        if (p.markIds == null || p.markIx != p.ix || p.markIxVersion != p.ix.Version || p.markSpaces != Spaces.Version)
        {
            var m = new Dictionary<uint, ItemMark>();
            foreach (var (path, mark) in Spaces.Marks)
                if (p.ix.Find(path) is uint mid) m[mid] = mark;
            p.markIds = m; p.markIx = p.ix; p.markIxVersion = p.ix.Version; p.markSpaces = Spaces.Version;
        }
        return p.markIds.TryGetValue(id, out var mk) ? mk : null;
    }

    /// <summary>The mark on a card: a coloured corner and edge, and a note pin when there is a note.</summary>
    void DrawMarkBadge(SKRect s, float rad, ItemMark mark)
    {
        var c = MarkColors[Math.Clamp(mark.Color, 0, MarkColors.Length - 1)];
        float m = Math.Min(s.Width, s.Height);
        if (m < 8) return;
        if (mark.Color > 0) P.Stroke(s, rad, c.A(0.9f), 2);
        float k = Math.Clamp(m * 0.16f, 6, 18);
        using (var path = new SKPath())
        {
            path.MoveTo(s.Right - k - rad * 0.3f, s.Top);
            path.LineTo(s.Right, s.Top);
            path.LineTo(s.Right, s.Top + k + rad * 0.3f);
            path.Close();
            P.C.Save();
            P.ClipCard(s, rad);
            using var paint = new SKPaint { IsAntialias = true, Color = c };
            P.C.DrawPath(path, paint);
            P.C.Restore();
        }
        if (!string.IsNullOrWhiteSpace(mark.Note) && m > 30) P.Circle(s.Right - k * 0.32f, s.Top + k * 0.32f, Math.Max(1.5f, k * 0.12f), Theme.Bg);
    }

    void AskMark(uint id)
    {
        if (ix == null || id == NoId) return;
        if (InArchive) { Toast(L.T("Items inside an archive can't be marked.")); return; }
        var path = ix.PathOf(id);
        var old = Spaces.MarkOf(path);
        string name = id == 0 ? ix.RootPath : ix.Name[id];
        var d = new Dialog
        {
            Title = L.F("Mark \"{0}\"", name), HasField = true, FieldLabel = L.T("Note (optional)"), Text = old?.Note ?? "",
            EscapeResult = -1, EnterResult = Math.Max(1, old?.Color ?? 4),
        };
        d.Caret = d.Text.Length;
        for (int i = 1; i < ItemMark.ColorNames.Length; i++) d.Buttons.Add(new DialogButton { Label = MarkColorName(i), Result = i, Primary = i == (old?.Color ?? 4) });
        d.Buttons.Insert(0, new DialogButton { Label = L.T("Cancel"), Result = -1 });
        d.Buttons.Add(new DialogButton { Label = L.T("Note only"), Result = 0 });
        if (old != null) d.Buttons.Add(new DialogButton { Label = L.T("Remove"), Result = 100, Danger = true });
        d.Done = r =>
        {
            if (r < 0) return;
            if (r == 100) { Spaces.SetMark(path, null); Toast(L.T("Mark removed")); return; }
            var mark = new ItemMark(r, d.Text);
            if (mark.IsEmpty) { Toast(L.T("A mark needs a colour or a note")); return; }
            Spaces.SetMark(path, mark);
        };
        dialogs.Add(d);
    }

    /// <summary>After Explo renames or moves items, their marks follow (and go back on Undo).</summary>
    void MarksAfter(FileOperation op)
    {
        if (op.State is not (OpState.Done or OpState.Cancelled)) return;
        var moves = op.Kind == OpKind.Undo && op.Reverses != null
            ? op.Reverses.UndoStepsView.OfType<UndoMoved>().Select(m => (from: m.To, to: m.From))
            : op.UndoStepsView.OfType<UndoMoved>().Select(m => (from: m.From, to: m.To));
        if (spacesStore == null && !File.Exists(Explo.Core.ExploPaths.File("spaces.json"))) return;
        foreach (var (from, to) in moves) Spaces.MoveMarks(from, to);
    }

    // ---------- the card ----------

    bool spacesOpen, spacesClosing;
    float spacesScroll0, spacesScroll1, spacesScroll2;

    void OpenSpaces() { spacesOpen = true; spacesClosing = false; }
    void CloseSpaces() => spacesClosing = true;

    bool SpacesKey(Keys k)
    {
        if (!spacesOpen || spacesClosing) return false;
        if (k == Keys.Escape || k == Keys.B && ctrl) CloseSpaces();
        return true;
    }

    void DrawSpaces()
    {
        if (!spacesOpen) return;
        var spr = ui.Sp("spaces", 0, 380, 0.8f);
        spr.T = spacesClosing ? 0 : 1;
        float t = spr.Step(dt);
        if (Math.Abs(spr.X - spr.T) > 0.002f || Math.Abs(spr.V) > 0.01f) Anim.Busy = true;
        if (spacesClosing && t < 0.02f) { spacesOpen = false; return; }
        float a = Math.Clamp(t, 0, 1);
        P.Fill(new SKRect(0, 0, W, H), 0, new SKColor(0, 0, 0, (byte)(120 * a)));
        float cw = Math.Clamp(W * 0.78f, Math.Min(W - 32, 760), 1400), ch = Math.Clamp(H * 0.78f, Math.Min(H - 32, 420), 900);
        var r = new SKRect(W / 2 - cw / 2, H / 2 - ch / 2 + (1 - t) * 24, W / 2 + cw / 2, H / 2 + ch / 2 + (1 - t) * 24);
        ui.Block(new SKRect(0, 0, W, H));
        P.Glow(r, 22, 40, 14, new SKColor(0, 0, 0, (byte)(160 * a)));
        P.Glass(r, 22, a);
        if (t < 0.5f || spacesClosing) return;
        if (ui.Button("sp-close", new SKRect(r.Right - 54, r.Top + 14, r.Right - 16, r.Top + 46), "×", size: 18)) { CloseSpaces(); return; }
        P.Text(L.T("Spaces"), r.Left + 22, r.Top + 28, 16, Theme.Text, true);
        P.Text(L.T("Workspaces of tabs, pinned places and marked items"), r.Left + 22, r.Top + 47, 11.5f, Theme.Dim);

        float colW = (r.Width - 32 - 2 * 12) / 3;
        var c0 = new SKRect(r.Left + 16, r.Top + 70, r.Left + 16 + colW, r.Bottom - 16);
        var c1 = new SKRect(c0.Right + 12, c0.Top, c0.Right + 12 + colW, c0.Bottom);
        var c2 = new SKRect(c1.Right + 12, c0.Top, r.Right - 16, c0.Bottom);

        // Workspaces
        var ws = Spaces.Workspaces.ToList();
        Column(c0, "WORKSPACES", L.T("WORKSPACES"), L.T("Save current tabs…"), true, AskSaveWorkspace, ws.Count, ref spacesScroll0, (i, row, hot) =>
        {
            var w = ws[i];
            P.Text(P.Fit(WorkspaceName(w.Name), row.Width - 60, 12.5f, true), row.Left + 12, row.Top + 15, 12.5f, Theme.Text, true);
            string sub = w.SplitTab >= 0
                ? L.P(w.Tabs.Count, "{0} tab, split · {1:yyyy-MM-dd HH:mm}|{0} tabs, split · {1:yyyy-MM-dd HH:mm}", w.SavedUtc.ToLocalTime())
                : L.P(w.Tabs.Count, "{0} tab · {1:yyyy-MM-dd HH:mm}|{0} tabs · {1:yyyy-MM-dd HH:mm}", w.SavedUtc.ToLocalTime());
            P.Text(P.Fit(sub, row.Width - 60, 11), row.Left + 12, row.Top + 33, 11, Theme.Dim);
            return () => { CloseSpaces(); OpenWorkspace(w); };
        }, i => { var w = ws[i]; Confirm(L.T("Delete workspace?"), L.F("\"{0}\" will be forgotten (no files are touched).", WorkspaceName(w.Name)), L.T("Delete"), false, () => Spaces.DeleteWorkspace(w.Name)); });

        // Places
        var places = Spaces.Places.ToList();
        Column(c1, "PLACES", L.T("PLACES"), L.T("Pin the selected folder"), ix != null && !InArchive, () => PinPlace(selected), places.Count, ref spacesScroll1, (i, row, hot) =>
        {
            var pl = places[i];
            P.Text(P.Fit(pl.Label, row.Width - 60, 12.5f, true), row.Left + 12, row.Top + 15, 12.5f, Theme.Text, true);
            P.Text(P.Fit(pl.Path, row.Width - 60, 11), row.Left + 12, row.Top + 33, 11, Theme.Dim);
            return () => { CloseSpaces(); GoToPlace(pl); };
        }, i => Spaces.RemovePlace(places[i]));

        // Marks
        var marks = Spaces.Marks.OrderBy(kv => kv.Value.Color == 0 ? 99 : kv.Value.Color).ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).ToList();
        Column(c2, "MARKS", L.T("MARKS"), L.T("Mark the selection…"), ix != null && !InArchive && selected != NoId, () => AskMark(selected), marks.Count, ref spacesScroll2, (i, row, hot) =>
        {
            var (path, mk) = (marks[i].Key, marks[i].Value);
            P.Circle(row.Left + 16, row.Top + 15, 5, MarkColors[Math.Clamp(mk.Color, 0, MarkColors.Length - 1)]);
            P.Text(P.Fit(Path.GetFileName(path) is { Length: > 0 } n ? n : path, row.Width - 70, 12.5f, true), row.Left + 28, row.Top + 15, 12.5f, Theme.Text, true);
            P.Text(P.Fit(mk.Note.Length > 0 ? mk.Note : path, row.Width - 70, 11), row.Left + 28, row.Top + 33, 11, mk.Note.Length > 0 ? Theme.Text.A(0.85f) : Theme.Dim);
            return () => { CloseSpaces(); GoToPath(path); };
        }, i => Spaces.SetMark(marks[i].Key, null));
    }

    /// <summary>One column of the card: a title, an action button, rows (click to use, × to remove), scrolling.
    /// <paramref name="id"/> (English) names its controls; <paramref name="title"/> is the shown heading.</summary>
    void Column(SKRect c, string id, string title, string action, bool actionEnabled, Action onAction, int count, ref float scroll,
                Func<int, SKRect, bool, Action> drawRow, Action<int> remove)
    {
        P.Fill(c, 14, new SKColor(0, 0, 0, 70));
        P.Text(title, c.Left + 14, c.Top + 20, 10.5f, Theme.Dim, true);
        if (ui.Button("sp-act" + id, new SKRect(c.Left + 10, c.Top + 36, c.Right - 10, c.Top + 66), action, enabled: actionEnabled)) onAction();
        var list = new SKRect(c.Left + 6, c.Top + 76, c.Right - 6, c.Bottom - 6);
        const float Row = 48;
        if (count == 0) { P.Text(L.T("Nothing yet"), list.MidX, list.Top + 30, 12, Theme.Dim, false, 0); return; }
        float maxScroll = Math.Max(0, count * Row - list.Height);
        if (list.Contains(mx, my) && ui.Wheel != 0) { scroll = Math.Clamp(scroll - ui.Wheel * 60, 0, maxScroll); ui.Wheel = 0; }
        scroll = Math.Clamp(scroll, 0, maxScroll);
        P.C.Save();
        P.C.ClipRect(list);
        for (int i = (int)(scroll / Row); i < count; i++)
        {
            var row = new SKRect(list.Left, list.Top + i * Row - scroll, list.Right, list.Top + i * Row - scroll + Row - 4);
            if (row.Top > list.Bottom) break;
            bool hot = ui.Hot(row) && list.Contains(mx, my);
            if (hot) P.Fill(row, 10, Theme.CtlHot.A(0.7f));
            var use = drawRow(i, row, hot);
            var x = new SKRect(row.Right - 34, row.MidY - 13, row.Right - 8, row.MidY + 13);
            if (hot && ui.Button("sp-x" + id + i, x, "×", size: 15)) { remove(i); break; }
            if (hot && !x.Contains(mx, my)) ui.Cursor = 1;
            if (hot && ui.Pressed && !x.Contains(mx, my)) ui.Active = "sp-row" + id + i;
            if (ui.Active == "sp-row" + id + i && ui.Released && hot && !x.Contains(mx, my)) { use(); break; }
        }
        P.C.Restore();
    }

    // ---------- headless helpers (tests, screenshots) ----------

    public void SpacesForShot() => Later(OpenSpaces);
    public void SaveWorkspaceForTest(string name) => Later(() => Spaces.SaveWorkspace(Snapshot(name)));
    public void OpenWorkspaceForTest(string name) => Later(() => { if (Spaces.Workspaces.FirstOrDefault(w => w.Name == name) is { } w) OpenWorkspace(w); });
    public void MarkForTest(string path, int color, string note) => Later(() => Spaces.SetMark(path, new ItemMark(color, note)));
    public void PinSelectedForTest() => Later(() => PinPlace(selected));
    public void GoToPlaceForTest(int i) => Later(() => { if (i < Spaces.Places.Count) GoToPlace(Spaces.Places[i]); });
    public SpacesStore SpacesForTest { get { lock (Sync) return Spaces; } }
    public (double x, double y, double z) CameraForTest { get { lock (Sync) return (active.camX, active.camY, active.tgtZ); } }
}
