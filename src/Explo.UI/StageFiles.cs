// Explo, MIT License. See LICENSE.
using System.Collections.Concurrent;
using Explo.FileSystem;
using Explo.Preview;
using Explo.Rendering;
using Explo.Shell;
using Explo.Workspaces;
using SkiaSharp;

namespace Explo.UI;

/// <summary>
/// Files: the Explorer-style tab. Navigation (history, address bar, places), the folder listing (streamed, sorted,
/// grouped, filtered), selection by path, file commands on the selection, the Recycle Bin, live refresh and search.
/// Drawing is in StageFilesDraw.cs.
/// </summary>
public sealed partial class Stage
{
    readonly IShellPlaces places = PlatformServices.Get<IShellPlaces>() ?? new DefaultShellPlaces();
    readonly IFileIcons? fileIcons = PlatformServices.Get<IFileIcons>();
    readonly ILinkResolver? links = PlatformServices.Get<ILinkResolver>();
    readonly IRecycleBin? recycleBin = PlatformServices.Get<IRecycleBin>();
    ThumbnailCache? thumbCache;
    /// <summary>Type column text by extension ("\u0001" for folders), filled off the render thread.</summary>
    static readonly ConcurrentDictionary<string, string> typeNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The side being worked on: while one side of a two-pane tab is drawn or its background work lands, that side
    /// (<see cref="OnFiles"/>); otherwise the active side, which commands, the address bar and the preview use.
    /// </summary>
    FilesView? filesCtx;
    FilesView? fv => filesCtx ?? cur.files;

    /// <summary>Runs <paramref name="a"/> for one side of a Files tab.</summary>
    void OnFiles(Pane p, FilesView f, Action a)
    {
        On(p, () =>
        {
            filesCtx = f;
            try { a(); } finally { filesCtx = null; }
        });
    }

    /// <summary>Like <see cref="Later(Pane, Action)"/>, for one side (dropped if that side or its tab was closed).</summary>
    void LaterF(Pane p, FilesView f, Action a) => Later(() => { if (tabs.Contains(p) && p.HasFiles(f)) OnFiles(p, f, a); });

    /// <summary>Same path, by the platform's case rule (no normalising: Files keeps full paths, and some are pseudo paths).</summary>
    static bool SamePath(string? a, string? b) => a != null && b != null && NameRules.PathComparer.Equals(a, b);
    bool InFiles => cur.files != null;

    ThumbnailCache Thumbs
    {
        get
        {
            if (thumbCache == null)
            {
                thumbCache = new ThumbnailCache(PlatformServices.Get<IPreviewProvider[]>());
                thumbCache.Ready += () => Host?.Frame();
            }
            return thumbCache;
        }
    }

    // ---------- tabs ----------

    /// <summary>A Files tab on <paramref name="location"/>, after the current one.</summary>
    Pane NewFilesTab(string location, bool show = true, string? select = null)
    {
        var p = new Pane { files = new FilesView(), view = active?.view ?? 0 };
        int at = active == null ? -1 : tabs.IndexOf(active);
        tabs.Insert(at < 0 ? tabs.Count : at + 1, p);
        On(p, () => FilesGo(location, select: select));
        if (show) ShowTab(p);
        return p;
    }

    /// <summary>Opens <paramref name="path"/>'s folder in Files with the item selected (from the map, search, Quick Look).</summary>
    void ShowInFiles(string path)
    {
        string? folder = Directory.Exists(path) && !File.Exists(path) ? AddressBar.Parent(path) ?? path : AddressBar.Parent(path);
        if (folder == null) { NewFilesTab(path); return; }
        var existing = tabs.FirstOrDefault(t => t.files is { SearchMode: false } f && SamePath(f.Location, folder));
        if (existing != null)
        {
            ShowTab(existing);
            On(existing, () => FilesSelectPath(path, reveal: true));
            return;
        }
        NewFilesTab(folder, select: path);
    }

    /// <summary>The Files tab's location (tests, shots).</summary>
    public string? FilesLocation => active.files?.Location;
    public IReadOnlyList<string> FilesSelection => active.files?.Sel.ToArray() ?? Array.Empty<string>();
    public IReadOnlyList<string> FilesNames => active.files?.Items.Select(i => i.Name).ToArray() ?? Array.Empty<string>();
    public bool FilesBusy => active.files is { } f && (f.Loading || f.Searching);
    public void OpenFilesTab(string location, string? select = null) => Later(() => NewFilesTab(location, select: select));
    public void FilesNavigate(string location) => Later(() => { if (InFiles) FilesGo(location); });
    public void FilesSelectForShot(string name) => Later(() =>
    {
        if (fv == null) return;
        if (fv.Items.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase)) is { } it) FilesSelectPath(it.Path, reveal: true);
    });
    public void FilesViewForShot(int mode, int iconSize = 0) => Later(() =>
    {
        if (fv == null) return;
        fv.View.Mode = mode;
        if (iconSize > 0) fv.View.IconSize = iconSize;
        FilesSaveView();
    });
    /// <summary>"Show in Files" (the map's menu, tests).</summary>
    public void RevealInFiles(string path) => Later(() => ShowInFiles(path));
    /// <summary>"Disk map" of the Files tab's folder (tests).</summary>
    public void OpenDiskMap() => Later(() => { if (InFiles) FilesOpenMap(); });
    public bool FilesIsSearch => active.files?.SearchMode == true;
    public bool IsFilesTab => active.files != null;
        public void FilesSearchForShot(string q) => Later(() => { if (fv != null) { fv.Query = q; FilesStartSearch(); } });

    // ---------- navigation ----------

    /// <summary>Goes to a folder (or the Recycle Bin, or a server's shares). <paramref name="record"/> false: back/forward.</summary>
    void FilesGo(string location, bool record = true, string? select = null)
    {
        var f = fv!;
        if (location != Places.RecycleBin)
        {
            var resolved = AddressBar.Resolve(location, f.Location.Length > 0 && f.Location != Places.RecycleBin ? f.Location : null);
            if (resolved == null) { Toast(L.F("\"{0}\" is not a valid location", location)); return; }
            location = resolved;
            // A .lnk to a folder opens the folder.
            if (location.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && links?.Target(location) is { } t && Directory.Exists(t)) location = t;
            // A file: its folder, with the file selected.
            if (!AddressBar.IsServer(location) && File.Exists(location)) { select ??= location; location = AddressBar.Parent(location) ?? location; }
        }
        FilesStopSearch(clear: true);
        f.LoadCts?.Cancel();
        bool same = SamePath(f.Location, location);
        if (!same) { f.Sel.Clear(); f.Focus = f.Anchor = null; f.Scroll = f.ScrollShown = 0; }
        f.Location = location;
        if (record) f.History.Visit(location);
        f.Editing = false;
        f.SelectWhenLoaded.Clear();
        if (select != null) f.SelectWhenLoaded.Add(select);
        f.View = FilesViewFor(location);
        FilesWatch();
        FilesLoad();
        if (location != Places.RecycleBin)
        {
            State.RecentPlaces.RemoveAll(p => SamePath(p, location));
            State.RecentPlaces.Insert(0, location);
            if (State.RecentPlaces.Count > 30) State.RecentPlaces.RemoveRange(30, State.RecentPlaces.Count - 30);
        }
    }

    void FilesBack() { if (fv?.History.Back() is { } p) FilesGo(p, record: false); }
    void FilesForward() { if (fv?.History.Forward() is { } p) FilesGo(p, record: false); }

    void FilesUp()
    {
        var f = fv!;
        if (f.SearchMode) { FilesStopSearch(clear: true); return; }
        if (f.IsBin) return;
        if (AddressBar.Parent(f.Location) is { } up) FilesGo(up, select: f.Location);
    }

    // ---------- per-folder view ----------

    static string FolderKey(string loc) => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? loc.ToLowerInvariant() : loc;

    FolderViewState FilesViewFor(string loc)
    {
        if (State.FolderViews.TryGetValue(FolderKey(loc), out var v)) return v.Copy();
        var d = State.DefaultFolderView.Copy();
        // Pictures and the bin look like Explorer's defaults for them.
        if (loc == Places.RecycleBin) { d.Mode = 0; d.Sort = 1; d.Descending = true; }
        else if (places.KnownFolders().FirstOrDefault(k => SamePath(k.Path, loc)) is { } kf &&
                 SamePath(kf.Path, Environment.GetFolderPath(Environment.SpecialFolder.MyPictures))) d.Mode = 2;
        return d;
    }

    /// <summary>Remembers the current folder's view (the most recent 500 folders are kept).</summary>
    void FilesSaveView()
    {
        var f = fv!;
        if (f.SearchMode) return;
        f.View.Used = DateTime.UtcNow;
        State.FolderViews[FolderKey(f.Location)] = f.View.Copy();
        if (State.FolderViews.Count > 500)
            foreach (var old in State.FolderViews.OrderBy(kv => kv.Value.Used).Take(State.FolderViews.Count - 500).Select(kv => kv.Key).ToList())
                State.FolderViews.Remove(old);
        f.Dirty = true;
    }

    // ---------- loading ----------

    void FilesLoad()
    {
        var f = fv!;
        var pane = cur;
        f.LoadCts?.Cancel();
        var cts = f.LoadCts = new CancellationTokenSource();
        int gen = ++f.Gen;
        f.Loading = true; f.Error = FolderError.None; f.ErrorText = null;
        // What was selected stays selected across a reload (by path).
        var fresh = new List<FileItem>();
        bool first = true;
        string loc = f.Location;
        var icons = fileIcons;
        Task.Run(() =>
        {
            try
            {
                if (loc == Places.RecycleBin)
                {
                    var bin = recycleBin?.List() ?? Array.Empty<BinItem>();
                    LaterF(pane, f, () => { if (f.Gen != gen) return; f.Bin = bin; f.All.Clear(); f.Loading = false; f.Dirty = true; FilesAfterLoad(); });
                    return;
                }
                if (AddressBar.IsServer(loc))
                {
                    var shares = places.SharesOf(loc, cts.Token);
                    var items = shares.Select(s => new FileItem(s, loc + "\\" + s, true, 0, default, default, FileAttributes.Directory)).ToList();
                    LaterF(pane, f, () =>
                    {
                        if (f.Gen != gen) return;
                        f.All.Clear(); f.All.AddRange(items); f.Loading = false; f.Dirty = true;
                        if (items.Count == 0) { f.Error = FolderError.NetworkUnreachable; }
                        FilesAfterLoad();
                    });
                    return;
                }
                var res = FolderLoader.Load(loc, batch =>
                {
                    // Type names of new extensions are asked here, off the render thread.
                    if (icons != null)
                        foreach (var i in batch)
                        {
                            string key = i.IsDirectory ? "\u0001" : i.Extension;
                            if (!typeNames.ContainsKey(key)) typeNames[key] = SafeTypeName(icons, i);
                        }
                    var copy = batch.ToArray();
                    bool isFirst = first; first = false;
                    LaterF(pane, f, () =>
                    {
                        if (f.Gen != gen) return;
                        if (isFirst) { fresh.Clear(); }
                        fresh.AddRange(copy);
                        // The first batch replaces the old listing; later ones add to it.
                        f.All.Clear(); f.All.AddRange(fresh);
                        f.Dirty = true;
                    });
                }, cts.Token);
                LaterF(pane, f, () =>
                {
                    if (f.Gen != gen) return;
                    f.Loading = false; f.Error = res.Error; f.ErrorText = res.Message;
                    if (res.Error != FolderError.None && res.Count == 0) f.All.Clear();
                    f.Dirty = true;
                    FilesAfterLoad();
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { LaterF(pane, f, () => { if (f.Gen == gen) { f.Loading = false; f.Error = FolderError.Other; f.ErrorText = ex.Message; f.Dirty = true; } }); }
        });
    }

    static string SafeTypeName(IFileIcons icons, FileItem i)
    {
        try { return icons.TypeName(i.Path, i.IsDirectory); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or InvalidOperationException) { return FallbackType(i); }
    }

    static string FallbackType(FileItem i) => i.IsDirectory ? L.T("File folder") : i.Extension.Length > 0 ? L.F("{0} file", i.Extension.ToUpperInvariant()) : L.T("File");

    /// <summary>The Type column: the shell's name for the type where there is one.</summary>
    static string TypeOf(FileItem i) => typeNames.TryGetValue(i.IsDirectory ? "\u0001" : i.Extension, out var t) && t.Length > 0 ? t : FallbackType(i);

    void FilesAfterLoad()
    {
        var f = fv!;
        FilesRebuild();
        if (f.SelectWhenLoaded.Count > 0)
        {
            var want = f.SelectWhenLoaded.ToList();
            var found = want.Where(w => f.IndexOf(w) >= 0).ToList();
            if (found.Count > 0)
            {
                f.Sel.Clear();
                foreach (var w in found) f.Sel.Add(w);
                f.Focus = f.Anchor = found[^1];
                f.ScrollToFocus = true;
                f.SelectWhenLoaded.Clear();
            }
            // Not there yet (an operation still copying): kept for the next reload.
        }
        // Items that are gone leave the selection.
        var alive = new HashSet<string>(f.IsBin ? f.Bin.Select(b => b.DataPath) : f.Items.Select(i => i.Path), NameRules.PathComparer);
        f.Sel.RemoveWhere(s => !alive.Contains(s));
        if (f.Focus != null && !alive.Contains(f.Focus)) f.Focus = f.Sel.FirstOrDefault();
    }

    /// <summary>Filters, sorts and groups the listing into rows (on the render thread; throttled while loading).</summary>
    void FilesRebuild()
    {
        var f = fv!;
        f.Dirty = false;
        f.SortedAt = time;
        if (f.IsBin)
        {
            IEnumerable<BinItem> bin = f.Bin;
            bin = (SortKey)f.View.Sort switch
            {
                SortKey.Size => f.View.Descending ? bin.OrderByDescending(b => b.Size) : bin.OrderBy(b => b.Size),
                SortKey.Name => f.View.Descending ? bin.OrderByDescending(b => b.Name, NameOrder.Instance) : bin.OrderBy(b => b.Name, NameOrder.Instance),
                SortKey.Type => f.View.Descending ? bin.OrderByDescending(b => b.OriginalPath, StringComparer.CurrentCultureIgnoreCase) : bin.OrderBy(b => b.OriginalPath, StringComparer.CurrentCultureIgnoreCase),
                _ => f.View.Descending ? bin.OrderByDescending(b => b.DeletedUtc) : bin.OrderBy(b => b.DeletedUtc),
            };
            f.Items = bin.Select(b => new FileItem(b.Name, b.DataPath, b.IsDirectory, b.Size, b.DeletedUtc, default, b.IsDirectory ? FileAttributes.Directory : FileAttributes.Normal)).ToList();
            f.BinBy = f.Bin.GroupBy(b => b.DataPath, NameRules.PathComparer).ToDictionary(g => g.Key, g => g.First(), NameRules.PathComparer);
            f.Rows = f.Items.Select(i => new Row(i, null, 0, f.BinBy.GetValueOrDefault(i.Path))).ToList();
            f.Pos = BuildPos(f.Items);
            f.RowsVersion++;
            return;
        }
        var src = f.SearchMode ? f.Found : f.All;
        var list = new List<FileItem>(src.Count);
        foreach (var i in src) if (State.ShowHidden ? !(i.IsHidden && i.IsSystem) : !i.IsHidden) list.Add(i);
        FolderSort.Sort(list, (SortKey)f.View.Sort, f.View.Descending, (SortKey)f.View.Sort == SortKey.Type ? TypeOf : null);
        var groups = FolderSort.Group(list, (GroupKey)f.View.Group, DateTime.Now, TypeOf, descending: false);
        var rows = new List<Row>(list.Count + groups.Count);
        var items = new List<FileItem>(list.Count);
        foreach (var (key, gi) in groups)
        {
            if ((GroupKey)f.View.Group != GroupKey.None) rows.Add(new Row(null, GroupLabel((GroupKey)f.View.Group, key), gi.Count));
            foreach (var i in gi) { rows.Add(new Row(i, null, 0)); items.Add(i); }
        }
        f.Items = items;
        f.Pos = BuildPos(items);
        f.Rows = rows;
        f.RowsVersion++;
    }

    static Dictionary<string, int> BuildPos(List<FileItem> items)
    {
        var d = new Dictionary<string, int>(items.Count, NameRules.PathComparer);
        for (int i = 0; i < items.Count; i++) d.TryAdd(items[i].Path, i);
        return d;
    }

    sealed class NameOrder : IComparer<string>
    {
        public static readonly NameOrder Instance = new();
        public int Compare(string? a, string? b) => FolderSort.CompareNames(a ?? "", b ?? "");
    }

    static string GroupLabel(GroupKey g, string key) => g switch
    {
        GroupKey.Type => key == "\u0001folder" ? L.T("File folder") : typeNames.Values.Contains(key) ? key : key.Length > 0 ? L.F("{0} file", key.ToUpperInvariant()) : L.T("File"),
        GroupKey.Modified => key switch
        {
            nameof(FolderSort.DateBucket.Today) => L.T("Today"),
            nameof(FolderSort.DateBucket.Yesterday) => L.T("Yesterday"),
            nameof(FolderSort.DateBucket.EarlierThisWeek) => L.T("Earlier this week"),
            nameof(FolderSort.DateBucket.LastWeek) => L.T("Last week"),
            nameof(FolderSort.DateBucket.EarlierThisMonth) => L.T("Earlier this month"),
            nameof(FolderSort.DateBucket.LastMonth) => L.T("Last month"),
            nameof(FolderSort.DateBucket.EarlierThisYear) => L.T("Earlier this year"),
            nameof(FolderSort.DateBucket.Future) => L.T("In the future"),
            _ => L.T("A long time ago"),
        },
        GroupKey.Size => key switch
        {
            nameof(FolderSort.SizeBucket.Folder) => L.T("Folders"),
            nameof(FolderSort.SizeBucket.Empty) => L.T("Empty (0 KB)"),
            nameof(FolderSort.SizeBucket.Tiny) => L.T("Tiny (0 – 16 KB)"),
            nameof(FolderSort.SizeBucket.Small) => L.T("Small (16 KB – 1 MB)"),
            nameof(FolderSort.SizeBucket.Medium) => L.T("Medium (1 – 128 MB)"),
            nameof(FolderSort.SizeBucket.Large) => L.T("Large (128 MB – 1 GB)"),
            nameof(FolderSort.SizeBucket.Huge) => L.T("Huge (1 – 4 GB)"),
            _ => L.T("Gigantic (> 4 GB)"),
        },
        _ => key,
    };

    /// <summary>Every frame for each Files tab: re-sorts while loading, reloads after changes on disk settle.</summary>
    void FilesTick()
    {
        var f = fv;
        if (f == null) return;
        if (f.Dirty && (!f.Loading || time - f.SortedAt > 0.25f)) { FilesRebuild(); if (!f.Loading) FilesAfterLoad(); }
        if (f.Loading || f.Dirty) Working();
        if (f.ChangePending && time - f.ChangedAt > 0.35f && !f.Loading)
        {
            f.ChangePending = false;
            if (!f.SearchMode) FilesLoad();
        }
        else if (f.ChangePending) WakeAt(f.ChangedAt + 0.36f);
        // Cut items stop looking cut once the clipboard holds something else.
        if (filesCut.Count > 0 && clipboard.Sequence != filesCutSequence) filesCut.Clear();
    }

    // ---------- live changes ----------

    void FilesWatch()
    {
        var f = fv!;
        f.Watcher?.Dispose();
        f.Watcher = null;
        if (f.IsBin || AddressBar.IsServer(f.Location) || !Directory.Exists(f.Location)) return;
        var pane = cur;
        try
        {
            var w = new FileSystemWatcher(f.Location)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite | NotifyFilters.Attributes,
                InternalBufferSize = 64 * 1024,
            };
            void Changed() => LaterF(pane, f, () => { f.ChangePending = true; f.ChangedAt = time; });
            w.Created += (_, _) => Changed();
            w.Deleted += (_, _) => Changed();
            w.Renamed += (_, _) => Changed();
            w.Changed += (_, _) => Changed();
            w.Error += (_, _) => Changed();
            w.EnableRaisingEvents = true;
            f.Watcher = w;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException) { }
    }

    void FilesClose(Pane p)
    {
        foreach (var f in p.FilesSides) FilesCloseSide(f);
    }

    static void FilesCloseSide(FilesView f)
    {
        f.LoadCts?.Cancel(); f.SearchCts?.Cancel(); f.PreviewCts?.Cancel();
        f.Watcher?.Dispose(); f.Watcher = null;
        f.Preview?.Dispose(); f.Preview = null;
    }

    // ---------- selection ----------

    /// <summary>The selected items in the order shown.</summary>
    IEnumerable<FileItem> FilesSelectedItems()
    {
        var f = fv;
        if (f == null || f.Sel.Count == 0) return Enumerable.Empty<FileItem>();
        var at = new List<int>(f.Sel.Count);
        // Items on their way out (their delete animation is playing) are no longer selectable.
        foreach (var p in f.Sel) { int i = f.IndexOf(p); if (i >= 0 && !f.Hide.Contains(p)) at.Add(i); }
        at.Sort();
        return at.Select(i => f.Items[i]);
    }

    string[] FilesSelectedPaths() => FilesSelectedItems().Select(i => i.Path).ToArray();

    FileItem? FilesFocusItem() => fv is { } f && f.IndexOf(f.Focus) is var i and >= 0 ? f.Items[i] : null;

    void FilesSelectPath(string path, bool reveal = false)
    {
        var f = fv!;
        if (f.IndexOf(path) < 0) { f.SelectWhenLoaded.Clear(); f.SelectWhenLoaded.Add(path); return; }
        f.Sel.Clear(); f.Sel.Add(path); f.Focus = f.Anchor = path;
        if (reveal) f.ScrollToFocus = true;
    }

    /// <summary>A click on an item: plain selects it, Ctrl toggles it, Shift selects the range from the anchor.</summary>
    void FilesClick(FileItem it)
    {
        var f = fv!;
        if (ctrl && !shift)
        {
            if (!f.Sel.Remove(it.Path)) f.Sel.Add(it.Path);
            f.Focus = f.Anchor = it.Path;
        }
        else if (shift) FilesRangeTo(it.Path, add: ctrl);
        else { f.Sel.Clear(); f.Sel.Add(it.Path); f.Focus = f.Anchor = it.Path; }
    }

    void FilesRangeTo(string path, bool add)
    {
        var f = fv!;
        int a = f.IndexOf(f.Anchor);
        int b = f.IndexOf(path);
        if (b < 0) return;
        if (a < 0) a = b;
        if (!add) f.Sel.Clear();
        for (int i = Math.Min(a, b); i <= Math.Max(a, b); i++) f.Sel.Add(f.Items[i].Path);
        f.Focus = path;
    }

    void FilesSelectAll()
    {
        var f = fv!;
        f.Sel.Clear();
        foreach (var i in f.Items) f.Sel.Add(i.Path);
        f.Focus ??= f.Items.FirstOrDefault()?.Path;
    }

    // ---------- opening ----------

    /// <summary>Double-click or Enter: a folder opens here (or in a new tab), a shortcut to a folder too, a file in its app.</summary>
    void FilesOpen(FileItem it, bool newTab = false)
    {
        var f = fv!;
        if (f.IsBin) { FilesShowBinProperties(); return; }
        string path = it.Path;
        if (!it.IsDirectory && it.Extension == "lnk" && links?.Target(path) is { } target && Directory.Exists(target)) path = target;
        else if (!it.IsDirectory) { OpenFile(path, archiveAsTab: false); return; }
        if (newTab) NewFilesTab(path, show: false);
        else FilesGo(path);
    }

    void FilesOpenSelection()
    {
        var items = FilesSelectedItems().ToList();
        if (items.Count == 0) return;
        if (items.Count == 1) { FilesOpen(items[0]); return; }
        // Several: folders open in new tabs, files in their apps (as Explorer does, a few at most).
        foreach (var it in items.Take(16))
        {
            if (it.IsDirectory) NewFilesTab(it.Path, show: false);
            else OpenFile(it.Path, archiveAsTab: false);
        }
    }

    // ---------- commands ----------

    readonly HashSet<string> filesCut = new(NameRules.PathComparer);
    uint filesCutSequence;

    bool FilesReadOnly()
    {
        var f = fv!;
        if (f.IsBin) { Toast(L.T("Use Restore or Delete in the Recycle Bin")); return true; }
        if (AddressBar.IsServer(f.Location)) { Toast(L.T("Open a share to change files")); return true; }
        return false;
    }

    void FilesToClipboard(bool cut)
    {
        var paths = FilesSelectedPaths();
        if (paths.Length == 0 || fv!.IsBin) return;
        if (!clipboard.SetFiles(paths, cut)) { Toast(L.T("The clipboard is busy; try again.")); return; }
        filesCut.Clear();
        if (cut) foreach (var p in paths) filesCut.Add(p);
        filesCutSequence = clipboard.Sequence;
        Toast(cut ? L.P(paths.Length, "Cut {0:N0} item|Cut {0:N0} items") : L.P(paths.Length, "Copied {0:N0} item|Copied {0:N0} items"));
    }

    /// <summary>Pastes into the open folder (as Explorer does), or into <paramref name="into"/>.</summary>
    void FilesPaste(string? into = null)
    {
        var f = fv!;
        if (FilesReadOnly()) return;
        if (f.SearchMode && into == null) { Toast(L.T("Open a folder to paste into")); return; }
        if (clipboard.GetFiles() is not { } data || data.Paths.Count == 0) { Toast(L.T("Nothing to paste")); return; }
        var target = into ?? f.Location;
        var op = EnqueueOp(data.Cut ? OpKind.Move : OpKind.Copy, data.Paths, target);
        filesOps[op.Id] = cur;
        if (data.Cut) { filesCut.Clear(); clipboard.SetFiles(Array.Empty<string>(), false); }
    }

    readonly Dictionary<int, Pane> filesOps = new();

    void FilesNewFolder()
    {
        var f = fv!;
        if (FilesReadOnly() || f.SearchMode) return;
        var target = f.Location;
        var pane = cur;
        Input(L.T("New folder"), L.F("In {0}", f.Title), L.T("New folder"), selectStem: false,
              n => NameRules.Validate(n.Trim()),
              n => { filesOps[EnqueueOp(OpKind.NewFolder, Array.Empty<string>(), target, n.Trim()).Id] = pane; });
    }

    void FilesNewTextFile()
    {
        var f = fv!;
        if (FilesReadOnly() || f.SearchMode) return;
        var target = f.Location;
        var pane = cur;
        Input(L.T("New text file"), L.F("In {0}", f.Title), L.T("New text file.txt"), selectStem: true,
              n => NameRules.Validate(NameRules.NoteFileName(n)),
              n => { filesOps[EnqueueOp(OpKind.NewFile, Array.Empty<string>(), target, n).Id] = pane; });
    }

    void FilesRename()
    {
        var f = fv!;
        if (f.IsBin) return;
        var items = FilesSelectedItems().ToList();
        if (items.Count != 1) { if (items.Count > 1) Toast(L.T("Select one item to rename")); return; }
        var it = items[0];
        var pane = cur;
        Input(L.T("Rename"), it.IsDirectory ? L.T("Folder name") : L.T("File name"), it.Name, selectStem: !it.IsDirectory,
              n => n == it.Name ? null : NameRules.Validate(n),
              n =>
              {
                  if (n == it.Name) return;
                  filesOps[EnqueueOp(OpKind.Rename, new[] { it.Path }, newName: n).Id] = pane;
                  var parent = AddressBar.Parent(it.Path);
                  if (parent != null) On(pane, () => { if (pane.files is { } pf) { pf.SelectWhenLoaded.Clear(); pf.SelectWhenLoaded.Add(Path.Combine(parent, n)); } });
              });
    }

    void FilesDelete(bool permanent)
    {
        var f = fv!;
        if (f.IsBin) { BinDelete(); return; }
        if (FilesReadOnly()) return;
        var paths = FilesSelectedPaths();
        if (paths.Length == 0) return;
        bool canTrash = Ops.Trash != null && paths.All(Ops.Trash.CanTrash);
        if (!permanent && canTrash) { DeleteWithEffect(paths, ps => EnqueueOp(OpKind.Trash, ps)); return; }
        string body = paths.Length == 1
            ? L.F("\"{0}\" will be deleted permanently. This cannot be undone.", Path.GetFileName(paths[0]))
            : L.P(paths.Length, "{0:N0} item will be deleted permanently. This cannot be undone.|{0:N0} items will be deleted permanently. This cannot be undone.");
        Confirm(!permanent ? L.F("This can't go to the {0}", Bin) : L.T("Delete permanently?"), body, L.T("Delete"), danger: true,
                () => DeleteWithEffect(paths, ps => EnqueueOp(OpKind.Delete, ps)));
    }

    void FilesProperties()
    {
        var f = fv!;
        if (f.IsBin) { FilesShowBinProperties(); return; }
        var paths = FilesSelectedPaths();
        string target = paths.Length >= 1 ? paths[0] : f.Location;
        if (shell.CanShowProperties) Host?.SystemProperties(target);
        else Toast(L.T("Properties are not available on this system"));
    }

    void FilesCopyPaths()
    {
        var paths = fv!.IsBin ? FilesSelectedBin().Select(b => b.OriginalPath).ToArray() : FilesSelectedPaths();
        if (paths.Length == 0) paths = new[] { fv!.Location };
        Host?.CopyText(string.Join(Environment.NewLine, paths));
        Toast(L.P(paths.Length, "Path copied|{0} paths copied"));
    }

    void FilesOpenWith()
    {
        var items = FilesSelectedItems().ToList();
        if (items.Count == 1 && !items[0].IsDirectory && shell.CanOpenWith) Host?.OpenWith(items[0].Path);
    }

    /// <summary>"Disk map": a map tab of the folder shown, with the focused item selected.</summary>
    void FilesOpenMap()
    {
        var f = fv!;
        if (f.IsBin || AddressBar.IsServer(f.Location)) return;
        string root = f.SearchMode ? f.SearchRoot : f.Location;
        NewTab(root, viewMode: 0, select: f.Focus);
    }

    // ---------- Recycle Bin ----------

    IEnumerable<BinItem> FilesSelectedBin() => fv!.Rows.Where(r => r.BinEntry != null && fv.Sel.Contains(r.BinEntry.DataPath)).Select(r => r.BinEntry!);

    void BinRestore()
    {
        if (recycleBin == null) return;
        var items = FilesSelectedBin().ToList();
        if (items.Count == 0) return;
        var pane = cur; var f = fv!;
        Task.Run(() =>
        {
            var errors = new List<string>();
            var restored = new List<string>();
            foreach (var b in items)
            {
                try { restored.Add(recycleBin.Restore(b)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors.Add(ex.Message); }
            }
            LaterF(pane, f, () =>
            {
                if (restored.Count > 0) Toast(L.P(restored.Count, "Restored {0:N0} item|Restored {0:N0} items"), L.T("Show"), () => ShowInFiles(restored[0]));
                foreach (var e in errors.Take(3)) Toast(e);
                if (f.IsBin) FilesLoad();
                FilesReloadShowing(restored);
            });
        });
    }

    void BinDelete()
    {
        if (recycleBin == null) return;
        var items = FilesSelectedBin().ToList();
        if (items.Count == 0) return;
        var pane = cur; var f = fv!;
        string body = items.Count == 1 ? L.F("\"{0}\" will be deleted permanently. This cannot be undone.", items[0].Name)
            : L.P(items.Count, "{0:N0} item will be deleted permanently. This cannot be undone.|{0:N0} items will be deleted permanently. This cannot be undone.");
        Confirm(L.T("Delete permanently?"), body, L.T("Delete"), danger: true, () => Task.Run(() =>
        {
            var errors = new List<string>();
            foreach (var b in items)
            {
                try { recycleBin.Delete(b); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors.Add(ex.Message); }
            }
            LaterF(pane, f, () => { foreach (var e in errors.Take(3)) Toast(e); if (f.IsBin) FilesLoad(); });
        }));
    }

    void FilesShowBinProperties()
    {
        var b = FilesSelectedBin().FirstOrDefault();
        if (b == null) return;
        var d = new Dialog { Title = b.Name, EscapeResult = 0, EnterResult = 0 };
        d.Rows.Add((L.T("Original location"), Path.GetDirectoryName(b.OriginalPath) ?? b.OriginalPath));
        d.Rows.Add((L.T("Date deleted"), b.DeletedUtc.ToLocalTime().ToString("g")));
        d.Rows.Add((L.T("Size"), Theme.Bytes((ulong)Math.Max(0, b.Size))));
        d.Buttons.Add(new DialogButton { Label = L.T("Close"), Primary = true, Result = 0 });
        dialogs.Add(d);
    }

    /// <summary>Reloads the Files tabs showing the folders these paths are in.</summary>
    void FilesReloadShowing(IEnumerable<string> paths)
    {
        var folders = paths.Select(p => AddressBar.Parent(p)).Where(p => p != null).Select(p => p!).ToList();
        foreach (var t in tabs)
            foreach (var tf in t.FilesSides.ToArray())
                if (!tf.SearchMode && folders.Any(d => SamePath(d, tf.Location)))
                    OnFiles(t, tf, FilesLoad);
    }

    // ---------- after operations ----------

    void FilesAfterOp(FileOperation op)
    {
        var touched = new List<string>();
        foreach (var s in op.Sources) if (AddressBar.Parent(s) is { } d) touched.Add(d);
        if (op.TargetDir != null) touched.Add(op.TargetDir);
        foreach (var r in op.Results) if (AddressBar.Parent(r) is { } d) touched.Add(d);
        filesOps.Remove(op.Id, out var origin);
        foreach (var t in tabs)
        foreach (var tf in t.FilesSides.ToArray())
        {
            // The side the operation was started from, and the other side it was sent to, select what it made.
            bool mine = origin == t && (op.Kind is OpKind.NewFolder or OpKind.NewFile or OpKind.Rename ? ReferenceEquals(tf, t.files) : true);
            bool shows = !tf.SearchMode && (tf.IsBin ? op.Kind is OpKind.Trash or OpKind.Undo : touched.Any(d => SamePath(d, tf.Location)));
            if (!shows && !mine) continue;
            OnFiles(t, tf, () =>
            {
                // New items made from this tab are selected, as in Explorer (a new folder, a paste, a rename).
                if (mine && op.State == OpState.Done && op.Results.Count > 0 && op.Kind is OpKind.Copy or OpKind.Move or OpKind.NewFolder or OpKind.NewFile or OpKind.Duplicate or OpKind.Rename)
                {
                    tf.SelectWhenLoaded.Clear();
                    tf.SelectWhenLoaded.AddRange(op.Results.Where(r => AddressBar.Parent(r) is { } d && SamePath(d, tf.Location)));
                }
                if (shows || mine) FilesLoad();
            });
        }
    }

    // ---------- search ----------

    void FilesStartSearch()
    {
        var f = fv!;
        f.SearchCts?.Cancel();
        var q = f.Query.Trim();
        if (q.Length == 0) { FilesStopSearch(clear: false); return; }
        if (f.IsBin) { FilesRebuild(); return; }
        if (!f.SearchMode) f.SearchRoot = f.Location;
        f.SearchMode = true;
        f.Searching = true;
        f.Found.Clear(); f.SearchSkipped = 0;
        f.Sel.Clear(); f.Focus = f.Anchor = null; f.Scroll = f.ScrollShown = 0;
        f.Dirty = true;
        var cts = f.SearchCts = new CancellationTokenSource();
        var pane = cur;
        string root = f.SearchRoot;
        Task.Run(async () =>
        {
            var batch = new List<FileItem>();
            long last = Environment.TickCount64;
            void Flush()
            {
                var copy = batch.ToArray(); batch.Clear();
                LaterF(pane, f, () => { if (f.SearchCts != cts) return; f.Found.AddRange(copy); f.Dirty = true; });
            }
            try
            {
                await foreach (var it in FolderSearch.Find(root, q, n => f.SearchSkipped = n, cts.Token))
                {
                    batch.Add(it);
                    if (batch.Count >= 200 || Environment.TickCount64 - last > 150) { Flush(); last = Environment.TickCount64; }
                }
                Flush();
                LaterF(pane, f, () => { if (f.SearchCts == cts) { f.Searching = false; f.Dirty = true; } });
            }
            catch (OperationCanceledException) { LaterF(pane, f, () => { if (f.SearchCts == cts) f.Searching = false; }); }
        });
    }

    void FilesStopSearch(bool clear)
    {
        var f = fv;
        if (f == null) return;
        f.SearchCts?.Cancel();
        f.Searching = false;
        if (clear) { f.Query = ""; f.SearchFocus = false; }
        if (f.SearchMode)
        {
            f.SearchMode = false;
            f.Found.Clear();
            f.Dirty = true;
        }
    }

    // ---------- keyboard ----------

    /// <summary>Files keys (Explorer's). True when the key was handled.</summary>
    bool FilesKey(Keys k)
    {
        var f = fv!;
        if (f.Editing) return FilesAddressKey(k);
        if (f.SearchFocus)
        {
            switch (k)
            {
                case Keys.Escape: if (f.Query.Length > 0) { FilesStopSearch(clear: true); } f.SearchFocus = false; return true;
                case Keys.Enter: f.SearchFocus = false; FilesStartSearch(); return true;
                case Keys.Back: if (f.Query.Length > 0) { f.Query = ctrl ? "" : f.Query[..^1]; if (f.Query.Length == 0) FilesStopSearch(clear: false); else FilesStartSearch(); } return true;
                case Keys.Down: f.SearchFocus = false; if (f.Items.Count > 0) FilesSelectPath(f.Items[0].Path, true); return true;
            }
            if (!ctrl && !alt && k is not (Keys.F5 or Keys.F2 or Keys.F6 or Keys.Tab)) return true;   // letters are text
        }
        if (ctrl && k is Keys.T or Keys.W or Keys.Tab or Keys.Backslash) return false;   // tab keys
        switch (k)
        {
            case Keys.Left when alt: FilesBack(); return true;
            case Keys.Right when alt: FilesForward(); return true;
            case Keys.Up when alt: FilesUp(); return true;
            case Keys.Back: if (f.SearchMode) FilesStopSearch(clear: true); else FilesBack(); return true;
            case Keys.L when ctrl:
            case Keys.D when alt:
                FilesEditAddress(); return true;
            case Keys.E when ctrl:
            case Keys.F when ctrl:
                f.SearchFocus = true; return true;
            case Keys.F5: if (f.SearchMode) FilesStartSearch(); else FilesLoad(); RefreshPlaces(); return true;
            case Keys.F6: FilesSwitchSide(); return true;
            case Keys.A when ctrl: FilesSelectAll(); return true;
            case Keys.C when ctrl && shift: FilesCopyPaths(); return true;
            case Keys.C when ctrl: FilesToClipboard(cut: false); return true;
            case Keys.X when ctrl: FilesToClipboard(cut: true); return true;
            case Keys.V when ctrl: FilesPaste(); return true;
            case Keys.Z when ctrl: Undo(); return true;
            case Keys.N when ctrl && shift: FilesNewFolder(); return true;
            case Keys.N when ctrl: Host?.NewWindow(f.IsBin ? ExploPaths.DefaultRoot : f.Location); return true;
            case Keys.P when alt: State.PreviewPane = !State.PreviewPane; return true;
            case Keys.F2: FilesRename(); return true;
            case Keys.Delete: FilesDelete(permanent: shift); return true;
            case Keys.Enter when alt: FilesProperties(); return true;
            case Keys.Enter:
                if (f.IsBin) { BinRestore(); return true; }
                if (ctrl && FilesFocusItem() is { IsDirectory: true } d) { NewFilesTab(d.Path, show: false); return true; }
                FilesOpenSelection(); return true;
            case Keys.Space when !ctrl && !alt: ToggleQuickLook(); return true;
            case Keys.Space when ctrl: if (f.Focus != null && !f.Sel.Remove(f.Focus)) f.Sel.Add(f.Focus); return true;
            case Keys.Apps:
            case Keys.F10 when shift: FilesMenuAtFocus(); return true;
            case Keys.Escape:
                if (tasksOpen) tasksOpen = false;
                else if (f.SearchMode) FilesStopSearch(clear: true);
                else if (filesCut.Count > 0) filesCut.Clear();
                else { f.Sel.Clear(); }
                return true;
            case Keys.Up: case Keys.Down: case Keys.Left: case Keys.Right:
            case Keys.Home: case Keys.End: case Keys.PageUp: case Keys.PageDown:
                FilesMoveFocus(k); return true;
            case >= Keys.D1 and <= Keys.D8 when ctrl && shift:
                // Ctrl+Shift+2/6/7: Explorer's large icons, details, list (1-4 are icon sizes here).
                switch (k)
                {
                    case Keys.D1: f.View.Mode = 2; f.View.IconSize = 256; break;
                    case Keys.D2: f.View.Mode = 2; f.View.IconSize = 160; break;
                    case Keys.D3: f.View.Mode = 2; f.View.IconSize = 112; break;
                    case Keys.D4: f.View.Mode = 2; f.View.IconSize = 72; break;
                    case Keys.D5: case Keys.D7: f.View.Mode = 1; break;
                    default: f.View.Mode = 0; break;
                }
                FilesSaveView(); return true;
            case >= Keys.D1 and <= Keys.D8: return true;   // typed as text (type-ahead), not the map's view keys
        }
        return false;
    }

    void FilesEditAddress()
    {
        var f = fv!;
        f.Editing = true;
        f.EditText = f.IsBin ? "" : f.SearchMode ? f.SearchRoot : f.Location;
        filesEditAll = true;
    }

    bool filesEditAll;

    bool FilesAddressKey(Keys k)
    {
        var f = fv!;
        switch (k)
        {
            case Keys.Escape: f.Editing = false; return true;
            case Keys.Enter:
                f.Editing = false;
                var text = f.EditText.Trim();
                if (text.Length == 0) return true;
                if (text.Equals("shell:RecycleBinFolder", StringComparison.OrdinalIgnoreCase)) { FilesGo(Places.RecycleBin); return true; }
                var target = AddressBar.Resolve(text, f.IsBin ? null : f.Location);
                if (target == null) { Toast(L.F("\"{0}\" is not a valid location", text)); return true; }
                if (!AddressBar.IsServer(target) && !Directory.Exists(target) && File.Exists(target)) { OpenFile(target, archiveAsTab: false); return true; }
                FilesGo(target);
                return true;
            case Keys.Back:
                if (filesEditAll) { f.EditText = ""; filesEditAll = false; }
                else if (f.EditText.Length > 0) f.EditText = f.EditText[..^1];
                return true;
            case Keys.A when ctrl: filesEditAll = true; return true;
            case Keys.C when ctrl: Host?.CopyText(f.EditText); return true;
            case Keys.Tab:
                // Completes the folder name being typed.
                var done = FilesComplete(f.EditText);
                if (done != null) { f.EditText = done; filesEditAll = false; }
                return true;
        }
        return true;
    }

    /// <summary>Tab in the address bar: the first subfolder that starts with what was typed after the last separator.</summary>
    static string? FilesComplete(string text)
    {
        try
        {
            int cut = text.LastIndexOfAny(new[] { '\\', '/' });
            if (cut < 0) return null;
            var dir = text[..(cut + 1)];
            var start = text[(cut + 1)..];
            if (!Directory.Exists(dir)) return null;
            var match = new DirectoryInfo(dir).EnumerateDirectories(start + "*").Select(d => d.Name).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).FirstOrDefault();
            return match == null ? null : dir + match + Path.DirectorySeparatorChar;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// <summary>Text typed in a Files tab: into the address bar or search box, or type-ahead selection.</summary>
    bool FilesText(string s)
    {
        var f = fv!;
        var clean = new string(s.Where(ch => !char.IsControl(ch)).ToArray());
        if (clean.Length == 0) return true;
        if (f.Editing)
        {
            if (filesEditAll) { f.EditText = ""; filesEditAll = false; }
            f.EditText += clean;
            return true;
        }
        if (f.SearchFocus) { f.Query += clean; FilesStartSearch(); return true; }
        if (ctrl || alt) return true;
        // Type-ahead: letters typed quickly pick the next item whose name starts with them.
        f.Typed = time - f.TypedAt > 1.0f ? clean : f.Typed + clean;
        f.TypedAt = time;
        int start = f.Focus == null ? 0 : f.IndexOf(f.Focus);
        bool same = f.Typed.Length > 1 && f.Typed.All(c => char.ToLowerInvariant(c) == char.ToLowerInvariant(f.Typed[0]));
        string prefix = same ? f.Typed[..1] : f.Typed;
        int from = f.Typed.Length == 1 || same ? start + 1 : Math.Max(0, start);
        for (int n = 0; n < f.Items.Count; n++)
        {
            var it = f.Items[(from + n) % f.Items.Count];
            if (it.Name.StartsWith(prefix, StringComparison.CurrentCultureIgnoreCase)) { FilesSelectPath(it.Path, reveal: true); break; }
        }
        return true;
    }

    /// <summary>Arrow keys, Home/End and Page keys: by rows in details, by the grid in list and thumbnails.</summary>
    void FilesMoveFocus(Keys k)
    {
        var f = fv!;
        if (f.Items.Count == 0) return;
        int at = f.IndexOf(f.Focus);
        int n = f.Items.Count;
        int page = Math.Max(1, (int)(f.Body.Height / Math.Max(1, f.CellH)) - 1);
        int next = at;
        if (at < 0) next = k is Keys.End ? n - 1 : 0;
        else if (f.View.Mode == 0)
        {
            next = k switch
            {
                Keys.Up => at - 1, Keys.Down => at + 1, Keys.Home => 0, Keys.End => n - 1,
                Keys.PageUp => at - page, Keys.PageDown => at + page,
                Keys.Left => at, Keys.Right => at, _ => at,
            };
        }
        else
        {
            next = k switch
            {
                Keys.Home => 0, Keys.End => n - 1,
                _ => FilesNeighbour(at, k, page),
            };
        }
        next = Math.Clamp(next, 0, n - 1);
        var path = f.Items[next].Path;
        if (shift) FilesRangeTo(path, add: ctrl);
        else if (ctrl) f.Focus = path;
        else { f.Sel.Clear(); f.Sel.Add(path); f.Focus = f.Anchor = path; }
        f.ScrollToFocus = true;
    }

    /// <summary>The item next to <paramref name="at"/> in the drawn layout, in the direction of the key.</summary>
    int FilesNeighbour(int at, Keys k, int page)
    {
        var rects = fv!.Rects;
        if (rects.Length != fv!.Items.Count || at >= rects.Length) return at;
        var me = rects[at];
        float cx = me.MidX, cy = me.MidY;
        int best = at; float bestScore = float.MaxValue;
        int steps = k is Keys.PageUp or Keys.PageDown ? page : 1;
        for (int s = 0; s < steps; s++)
        {
            best = at; bestScore = float.MaxValue;
            for (int i = 0; i < rects.Length; i++)
            {
                if (i == at) continue;
                var r = rects[i];
                float dx = r.MidX - cx, dy = r.MidY - cy;
                bool ok = k switch
                {
                    Keys.Left => dx < -1 && Math.Abs(dy) < me.Height * 0.5f,
                    Keys.Right => dx > 1 && Math.Abs(dy) < me.Height * 0.5f,
                    Keys.Up or Keys.PageUp => dy < -1,
                    Keys.Down or Keys.PageDown => dy > 1,
                    _ => false,
                };
                if (!ok) continue;
                // Along the key's direction first, sideways second.
                float score = k is Keys.Left or Keys.Right ? Math.Abs(dx) : Math.Abs(dy) * 4 + Math.Abs(dx);
                if (score < bestScore) { bestScore = score; best = i; }
            }
            // The list view flows down columns: Up/Down step through the order.
            if (fv.View.Mode == 1 && k is Keys.Up or Keys.Down) best = Math.Clamp(at + (k == Keys.Down ? 1 : -1), 0, rects.Length - 1);
            if (best == at) break;
            at = best; cx = rects[at].MidX; cy = rects[at].MidY;
        }
        return best;
    }

    // ---------- context menus ----------

    void FilesMenuAtFocus()
    {
        var f = fv!;
        int i = f.IndexOf(f.Focus);
        var r = i >= 0 && i < f.Rects.Length ? f.Rects[i] : SKRect.Empty;
        float x = r.IsEmpty ? f.Body.MidX : f.Body.Left + r.MidX - (f.View.Mode == 1 ? f.ScrollShown : 0), y = r.IsEmpty ? f.Body.MidY : f.Body.Top + r.MidY - (f.View.Mode == 1 ? 0 : f.ScrollShown);
        FilesMenu(x, y, background: f.Sel.Count == 0);
    }

    /// <summary>Explo's menu for the selection or the folder; "More options" (or Shift+right-click) is Windows' own menu.</summary>
    void FilesMenu(float x, float y, bool background)
    {
        var f = fv!;
        var m = new MenuState { X = x, Y = y, Background = background };
        var list = m.Items;
        void Add(string label, string shortcut, Action run, bool enabled = true, bool danger = false) =>
            list.Add(new MenuItem { Label = label, Shortcut = shortcut, Run = run, Enabled = enabled, Danger = danger });
        var items = FilesSelectedItems().ToList();
        bool one = items.Count == 1, any = items.Count > 0, dir = one && items[0].IsDirectory;

        if (f.IsBin)
        {
            Add(L.T("Restore"), "Enter", BinRestore, any);
            Add(L.T("Delete permanently…"), "Del", BinDelete, any, danger: true);
            list.Add(MenuItem.Line);
            Add(L.T("Copy original path"), "Ctrl+Shift+C", FilesCopyPaths, any);
            Add(L.T("Properties"), "Alt+Enter", FilesShowBinProperties, one);
            Add(L.T("Refresh"), "F5", FilesLoad);
            menu = m;
            return;
        }
        if (background)
        {
            Add(L.T("New folder"), "Ctrl+Shift+N", FilesNewFolder, !f.SearchMode);
            Add(L.T("New text file"), "", FilesNewTextFile, !f.SearchMode);
            Add(L.T("Paste"), "Ctrl+V", () => FilesPaste(), CanPasteFiles && !f.SearchMode);
            list.Add(MenuItem.Line);
            Add(L.T("Select all"), "Ctrl+A", FilesSelectAll, f.Items.Count > 0);
            Add(L.T("Refresh"), "F5", FilesLoad);
            Add(L.T("Disk map of this folder"), "", FilesOpenMap);
            var here = f.SearchMode ? f.SearchRoot : f.Location;
            Add(L.T("Open terminal here"), "", () => OpenTerminalIn(here));
            Add(L.T("Copy path"), "Ctrl+Shift+C", FilesCopyPaths);
            Add(L.T("Properties"), "Alt+Enter", FilesProperties);
        }
        else
        {
            var first = items.FirstOrDefault();
            Add(L.T("Open"), "Enter", FilesOpenSelection, any);
            if (dir) { var p = items[0].Path; Add(L.T("Open in new tab"), "Ctrl+Enter", () => NewFilesTab(p, show: false)); Add(L.T("Open in new window"), "", () => Host?.NewWindow(p)); }
            if (one && !dir && shell.CanOpenWith) Add(L.T("Open with…"), "", FilesOpenWith);
            Add(L.T("Quick Look"), "Space", ToggleQuickLook, one);
            if (f.SearchMode && first != null) { var fp = first.Path; Add(L.T("Open file location"), "", () => ShowInFiles(fp), one); }
            if (one) { var p = first!.Path; Add(L.T("Show on disk map"), "", () => NewTab(dir ? p : AddressBar.Parent(p) ?? p, viewMode: 0, select: p)); }
            if (dir) { var p = items[0].Path; bool pinned = State.Favorites.Any(x => SamePath(x, p)); Add(pinned ? L.T("Unpin from Quick access") : L.T("Pin to Quick access"), "", () => TogglePin(p)); }
            list.Add(MenuItem.Line);
            Add(L.T("Cut"), "Ctrl+X", () => FilesToClipboard(cut: true), any);
            Add(L.T("Copy"), "Ctrl+C", () => FilesToClipboard(cut: false), any);
            if (dir) { var p = items[0].Path; Add(L.T("Paste into folder"), "", () => FilesPaste(p), CanPasteFiles); }
            if (cur.Dual)
            {
                Add(L.T("Copy to other pane"), "", () => FilesToOther(move: false), any);
                Add(L.T("Move to other pane"), "", () => FilesToOther(move: true), any);
            }
            Add(L.T("Rename"), "F2", FilesRename, one);
            list.Add(MenuItem.Line);
            if (Ops.Trash != null) Add(L.F("Move to {0}", Ops.Trash.DisplayName), "Del", () => FilesDelete(false), any);
            Add(L.T("Delete permanently…"), "Shift+Del", () => FilesDelete(true), any, danger: true);
            list.Add(MenuItem.Line);
            Add(items.Count > 1 ? L.T("Copy paths") : L.T("Copy path"), "Ctrl+Shift+C", FilesCopyPaths, any);
            Add(L.T("Properties"), "Alt+Enter", FilesProperties, any);
        }
        if (shell.CanShowContextMenu)
        {
            list.Add(MenuItem.Line);
            var paths = background ? new[] { f.SearchMode ? f.SearchRoot : f.Location } : FilesSelectedPaths();
            float mx0 = x, my0 = y;
            bool bg = background;
            Add(L.T("More options (Windows)…"), "Shift+F10", () => FilesSystemMenu(paths, bg, mx0, my0, false), paths.Length > 0);
        }
        menu = m;
    }

    void FilesSystemMenu(string[] paths, bool background, float x, float y, bool extended)
    {
        var pane = cur; var f = fv!;
        Host?.ShowSystemMenu(paths, background, x, y, extended, verb => LaterF(pane, f, () =>
        {
            if (verb == "delete") FilesDelete(permanent: false);
            else if (verb == "rename") FilesRename();
        }));
    }

    bool CanPasteFiles => clipboard.GetFiles() is { Paths.Count: > 0 };

    void TogglePin(string path)
    {
        if (State.Favorites.RemoveAll(x => SamePath(x, path)) == 0) State.Favorites.Add(path);
    }

    // ---------- places ----------

    IReadOnlyList<NavPlace> navKnown = Array.Empty<NavPlace>(), navDrives = Array.Empty<NavPlace>(), navNet = Array.Empty<NavPlace>();
    bool navLoading;
    float navLoadedAt = -100;

    void RefreshPlaces()
    {
        if (navLoading) return;
        navLoading = true;
        navLoadedAt = time;
        Task.Run(() =>
        {
            IReadOnlyList<NavPlace> k = Array.Empty<NavPlace>(), d = Array.Empty<NavPlace>(), n = Array.Empty<NavPlace>();
            try { k = places.KnownFolders(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
            try { d = places.Drives(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
            try { n = places.NetworkLocations(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
            Later(() => { navKnown = k; navDrives = d; navNet = n; navLoading = false; navLoadedAt = time; });
        });
    }
}
