// Explo, MIT License. See LICENSE.
using Explo.Analytics;
using Explo.FileSystem;
using Explo.Preview;
using Explo.Search;
using Explo.StorageEngine;
using Explo.Visualization;
using SkiaSharp;

namespace Explo.UI;

/// <summary>
/// One tab: its own index of its own root, with its watcher, selection, search, camera and view. The Stage draws
/// a pane by making it current (<see cref="Stage"/>'s per-pane members forward to the current pane), so the map
/// and view code is the same for one pane or two side by side.
/// </summary>
sealed class Pane
{
    static int nextId;
    public readonly int Id = Interlocked.Increment(ref nextId);

    /// <summary>Where the pane draws (it may run under the glass panels) and the part of it not covered by them.</summary>
    public SKRect Clip, Area;

    /// <summary>
    /// A Files tab (the Explorer-style view) instead of a map tab; null for map tabs. With two panes it is the active
    /// side: the address bar, commands, search and preview work on it.
    /// </summary>
    public FilesView? files
    {
        get => side == 1 && files2 != null ? files2 : filesA;
        set => filesA = value;
    }
    /// <summary>The left (or only) side of a Files tab, and the right side when the tab shows two panes.</summary>
    public FilesView? filesA, files2;
    /// <summary>Which side is active (0 left, 1 right).</summary>
    public int side;
    /// <summary>When the tab was shown last (a running number): the last used two-pane tab is the destination of "Heaviest files".</summary>
    public int shownAt;
    /// <summary>The map tab's "Heaviest files" list, kept with its selection while it is closed.</summary>
    internal Stage.HeaviestState? heavy;
    /// <summary>Where the divider between the two panes sits (a fraction of the list area).</summary>
    public float dualSplit = 0.5f;
    public bool Dual => files2 != null && filesA != null;
    /// <summary>The side that is not active (two panes only).</summary>
    public FilesView? FilesOther => !Dual ? null : side == 1 ? filesA : files2;
    public bool HasFiles(FilesView f) => ReferenceEquals(filesA, f) || ReferenceEquals(files2, f);
    public IEnumerable<FilesView> FilesSides { get { if (filesA != null) yield return filesA; if (files2 != null) yield return files2; } }

    // index
    public StorageIndex? ix;
    public Treemap? map;
    public NameSearch? search;
    public string? scanRoot, scanError;
    public bool scanning;
    // the fast scan with administrator rights: under way (or asking), and whether the root is a drive it can read
    public bool adminScanning, fastScanOk;
    public string? fastScanFor;
    public long scanItems;
    /// <summary>The map is a kept scan from this time; null once the disk was read again.</summary>
    public DateTime? snapshotAt;
    /// <summary>Folders that changed while a scan ran (read again in its index), and since the last kept scan.</summary>
    public readonly HashSet<string> duringScan = new(NameRules.PathComparer), sinceSaved = new(NameRules.PathComparer);
    public CancellationTokenSource? scanCts;
    public bool firstFit;
    /// <summary>A restored or duplicated tab selects this path once its index is in.</summary>
    public string? selectOnLoad;
    /// <summary>The root is an archive file: its contents, read-only.</summary>
    public bool isArchive;
    // Git: the repositories found under (or around) the root, what git said about them, and the map's badges.
    public List<string> repoRoots = new();
    public IReadOnlyList<RepoInfo> repos = Array.Empty<RepoInfo>();
    public bool gitBusy, gitAgain;
    public float gitDue = -1;
    public int gitGen, gitIdsGen, gitIxVersion;
    public Dictionary<uint, Explo.FileSystem.GitChange>? gitIds, gitInside;
    public Explo.StorageEngine.StorageIndex? gitIx;
    /// <summary>A restored tab puts its map camera back here once its index is in.</summary>
    public (double x, double y, double z)? cameraOnLoad;
    // Marks by node id, rebuilt when the index or the marks change.
    public Dictionary<uint, Explo.Workspaces.ItemMark>? markIds;
    public Explo.StorageEngine.StorageIndex? markIx;
    public int markIxVersion, markSpaces;

    // map camera
    public double camX = -40, camY = -40, z = 0.5, tgtZ = 0.5;
    public double anchorX, anchorY; public float anchorSx, anchorSy;
    public bool fly; public double flyX, flyY; public float velX, velY;
    public uint hover = uint.MaxValue, hoverDraw, hoverDirDraw = uint.MaxValue, pressedOn = uint.MaxValue;
    public readonly List<(uint id, SKRect r)> drawn = new();
    /// <summary>Items on their way out (the delete animation plays in their place): not drawn while still indexed.</summary>
    public readonly HashSet<uint> shredHide = new();
    /// <summary>Where items were drawn just before a deleted one left the layout; the rest move from there (FLIP).</summary>
    public Dictionary<uint, SKRect>? flipFrom;
    public float flipStart;
    public uint dropTarget = uint.MaxValue;

    // selection
    public readonly HashSet<uint> sel = new() { 0 };
    public uint selected;
    public readonly HashSet<uint> cutIds = new();
    public uint cutSequence;

    // search and details
    public string query = "";
    public bool searchBusy;
    public readonly HashSet<uint> searchHits = new();
    public List<uint> searchResults = new();
    public CancellationTokenSource? searchCts;
    public Explo.Search.SearchQuery? parsedQuery;
    public string? searchNote;
    public (int done, int total) searchProgress;
    public int resultSel, resultScroll;
    public readonly Dictionary<uint, IReadOnlyList<TypeStat>> categories = new();
    public readonly HashSet<uint> categoriesPending = new();
    public uint previewFor = uint.MaxValue;
    public PreviewResult? preview;
    public bool previewBusy;
    public readonly HashSet<uint> pendingScans = new();

    // views
    public int view;
    public uint focus;
    public bool viewFresh;
    public readonly CushionTreemap tm = new();
    public SKBitmap? tmBmp;
    public string? tmKey;
    public uint[] tmPixels = Array.Empty<uint>();
    public float tilesT = 1;
    public SKRect tilesFrom, classicListR;
    public float classicScroll, classicScrollShown;
    public readonly BubblePack bubbles = new();
    public double bCamX, bCamY, bCamS, bTX, bTY, bTS;
    public readonly SliceGeometry slices = new();
    public readonly GraphLayout graph = new();
    public readonly CityLayout city = new();
    public bool cityFitted;

    // live changes
    public IChangeWatcher? watcher;
    public string? watchError;
    public readonly List<FsChange> earlyChanges = new();
    public readonly List<string> dirtyFolders = new();
    public readonly HashSet<string> dirtySet = new(NameRules.PathComparer);
    public long liveChanges;
    public float lastChangeAt = -10;
    public uint seenClipboard;
    public float nextClipboardCheck;
    public bool readingDirty;
    public readonly List<string> selectWhenIndexed = new();

    /// <summary>The tab's title: the root folder's name (a drive keeps its letter).</summary>
    public string Title
    {
        get
        {
            if (files != null) return files.Title;
            if (scanRoot == null) return L.T("New tab");
            return TitleOf(scanRoot);
        }
    }

    /// <summary>A folder's name for a title; a drive keeps its letter.</summary>
    public static string TitleOf(string path)
    {
        var n = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return string.IsNullOrEmpty(n) ? path : n;
    }
}
