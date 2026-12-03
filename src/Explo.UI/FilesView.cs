// Explo, MIT License. See LICENSE.
using Explo.FileSystem;
using Explo.Preview;
using Explo.Shell;
using Explo.Workspaces;

namespace Explo.UI;

/// <summary>
/// A Files tab: one folder listed the way Windows Explorer lists it (details, list or thumbnails), with its own
/// history, selection (by path, so it survives a reload), search and view settings. Files tabs never index; the map
/// of the same folder is one click away ("Disk map").
/// </summary>
sealed class FilesView
{
    /// <summary>The folder shown, or <see cref="Places.RecycleBin"/>.</summary>
    public string Location = "";
    public readonly NavHistory History = new();
    public bool IsBin => Location == Places.RecycleBin;

    // listing
    public readonly List<FileItem> All = new();
    public List<FileItem> Items = new();
    /// <summary>Where each path is in <see cref="Items"/> (rebuilt with it).</summary>
    public Dictionary<string, int> Pos = new(NameRules.PathComparer);
    public int IndexOf(string? path) => path != null && Pos.TryGetValue(path, out var i) ? i : -1;
    public List<Row> Rows = new();
    public bool Loading, Dirty;
    public float SortedAt = -10;
    public FolderError Error;
    public string? ErrorText;
    public CancellationTokenSource? LoadCts;
    public int Gen;
    public IReadOnlyList<BinItem> Bin = Array.Empty<BinItem>();
    public Dictionary<string, BinItem> BinBy = new(NameRules.PathComparer);
    public IReadOnlyList<string> Shares = Array.Empty<string>();
    /// <summary>After a reload, select these (new folder, paste, rename, "show in files").</summary>
    public readonly List<string> SelectWhenLoaded = new();
    public bool ScrollToFocus;

    // "Heaviest files" of the map: search-like results with their folder, no dates until asked
    public bool Heaviest;
    /// <summary>Shown instead of the usual text when there is nothing to list.</summary>
    public string? EmptyText;
    /// <summary>Files a queued or running move takes away (drawn dimmed), and files that are no longer on disk.</summary>
    public readonly HashSet<string> Busy = new(NameRules.PathComparer), Gone = new(NameRules.PathComparer);

    // view
    public FolderViewState View = new();
    public float Scroll, ScrollShown;
    public int Cols = 1;
    public float CellW, CellH;
    public SkiaSharp.SKRect Body;
    /// <summary>Where each item of <see cref="Items"/> sits in the content (before scrolling), and the group headers.</summary>
    public SkiaSharp.SKRect[] Rects = Array.Empty<SkiaSharp.SKRect>();
    public readonly List<(string Label, int Count, SkiaSharp.SKRect R)> Headers = new();
    /// <summary>The content's height (its width in the list view, which scrolls sideways).</summary>
    public float Content;
    public string? LayoutKey;
    public int RowsVersion;

    // delete animation
    /// <summary>Where each item was drawn this frame, on screen (the delete animation takes its picture from there).</summary>
    public readonly Dictionary<string, SkiaSharp.SKRect> Drawn = new(NameRules.PathComparer);
    /// <summary>Items left out while their delete animation plays in their place.</summary>
    public readonly HashSet<string> Hide = new(NameRules.PathComparer);
    /// <summary>After a deleted item goes, the rest move from these places to their new ones.</summary>
    public Dictionary<string, SkiaSharp.SKRect>? FlipFrom;
    public float FlipStart;

    // selection
    public readonly HashSet<string> Sel = new(NameRules.PathComparer);
    public string? Focus, Anchor;
    public string Typed = "";
    public float TypedAt = -10;

    // pointer
    public string? PressedOn;
    public float DownX, DownY;
    public bool Pressing, Marquee, PressWasSelected;
    public HashSet<string>? MarqueeBase;
    public float MarqueeX0, MarqueeY0;
    public string? HoverPath;

    // address bar
    public bool Editing;
    public string EditText = "";

    // search
    public string Query = "";
    public bool Searching, SearchMode, SearchFocus;
    public string SearchRoot = "";
    public CancellationTokenSource? SearchCts;
    public int SearchSkipped;
    public readonly List<FileItem> Found = new();

    // live changes
    public FileSystemWatcher? Watcher;
    public float ChangedAt = -10;
    public bool ChangePending;

    // preview pane
    public string? PreviewFor;
    public PreviewResult? Preview;
    public bool PreviewBusy;
    public CancellationTokenSource? PreviewCts;
    public (int files, int folders, long bytes)? FolderInfo;

    public string Title
    {
        get
        {
            if (Heaviest) return Pane.TitleOf(Location);
            if (SearchMode) return L.F("Search: {0}", Query);
            if (IsBin) return OperatingSystem.IsWindows() ? L.T("Recycle Bin") : L.T("Trash");
            return Pane.TitleOf(Location);
        }
    }
}

/// <summary>A row of the list: a group header or an item.</summary>
readonly record struct Row(FileItem? Item, string? Group, int Count, BinItem? BinEntry = null);
