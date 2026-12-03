// Explo, MIT License. See LICENSE.
using System.Text.Json;
using Explo.Core;

namespace Explo.Workspaces;

/// <summary>What comes back on the next start: the scanned root and the camera.</summary>
public sealed class WorkspaceState
{
    public string? Root { get; set; }
    public double CamX { get; set; }
    public double CamY { get; set; }
    public double Zoom { get; set; } = 1;
    public List<string> Favorites { get; set; } = new();

    // Preferences (Settings → General)
    public bool ColorByType { get; set; } = true;
    public bool InertialPan { get; set; } = true;
    public bool PreferNativeEngine { get; set; } = true;
    /// <summary>Keep the map up to date with changes on disk while it is shown.</summary>
    public bool WatchChanges { get; set; } = true;
    /// <summary>Keep a history of folder sizes (a snapshot after scans, at most hourly) for the disk timeline.</summary>
    public bool KeepTimeline { get; set; } = true;
    /// <summary>Keep the last finished scan of large roots, so their maps open at once (checked again behind it).</summary>
    public bool KeepSnapshots { get; set; } = true;
    /// <summary>What deleting an item looks like: 0 shredder, 1 fade, 2 none.</summary>
    public int DeleteAnimation { get; set; }
    /// <summary>Interface language (a code from L.Languages); empty follows the system.</summary>
    public string Language { get; set; } = "";
    /// <summary>
    /// Windows: ask for administrator rights at every start. Off by default: single tasks ask when they need them. The
    /// setting before 0.2.3 (RunAsAdmin, on by default and saved by every start) is not read any more.
    /// </summary>
    public bool AlwaysAdmin { get; set; }
    /// <summary>Look for a newer release at most once a day (Settings → General).</summary>
    public bool CheckUpdates { get; set; } = true;
    /// <summary>When the last update check finished (UTC).</summary>
    public DateTime LastUpdateCheck { get; set; }
    /// <summary>The visualization shown: 0 map, 1 classic, 2 tiles, 3 bubbles, 4 sunburst, 5 flame graph, 6 tree, 7 city.</summary>
    public int View { get; set; }

    /// <summary>Open tabs, left to right; empty on a first start.</summary>
    public List<TabState> Tabs { get; set; } = new();
    public int ActiveTab { get; set; }
    /// <summary>Split view: the tab shown beside the active one, or -1.</summary>
    public int SplitTab { get; set; } = -1;
    /// <summary>Where the split divides the window, 0..1.</summary>
    public double SplitAt { get; set; } = 0.5;
    /// <summary>Searches that were used (a result revealed or opened), newest first.</summary>
    public List<string> RecentSearches { get; set; } = new();
    /// <summary>Command palette entries that were run, newest first.</summary>
    public List<string> RecentCommands { get; set; } = new();

    // Files (the Explorer-style view)
    /// <summary>Show hidden and system items in Files.</summary>
    public bool ShowHidden { get; set; }
    /// <summary>Show file name extensions in Files.</summary>
    public bool ShowExtensions { get; set; } = true;
    /// <summary>The preview pane on the right of Files.</summary>
    public bool PreviewPane { get; set; } = true;
    /// <summary>Widths of the navigation pane and the preview pane, in pixels.</summary>
    public double NavWidth { get; set; } = 230;
    public double PreviewWidth { get; set; } = 320;
    /// <summary>Details column widths: name, date, type, size.</summary>
    public List<double> Columns { get; set; } = new() { 320, 160, 150, 90 };
    /// <summary>How folders without their own settings are shown.</summary>
    public FolderViewState DefaultFolderView { get; set; } = new();
    /// <summary>Per-folder view, sort and grouping, by path (the most recently used few hundred).</summary>
    public Dictionary<string, FolderViewState> FolderViews { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The address bar's recent locations, newest first.</summary>
    public List<string> RecentPlaces { get; set; } = new();

    static string FilePath => ExploPaths.File("workspace.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static WorkspaceState Load()
    {
        try { return JsonSerializer.Deserialize<WorkspaceState>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    /// <summary>Written to a temp file and moved over, so a crash never leaves half a file.</summary>
    public void Save()
    {
        try
        {
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>A tab as it is saved: its root, its view and what was selected.</summary>
public sealed class TabState
{
    public string Root { get; set; } = "";
    public int View { get; set; }
    public string? Selected { get; set; }
    /// <summary>The map camera when the tab was saved (null in workspaces written before it was kept).</summary>
    public double? CamX { get; set; }
    public double? CamY { get; set; }
    public double? Zoom { get; set; }
    /// <summary>A Files tab (the Explorer-style view) rather than a map tab; Root is then the folder shown.</summary>
    public bool Files { get; set; }
    /// <summary>A Files tab with two panes: the right pane's folder (Root is the left one's); null with one pane.</summary>
    public string? Second { get; set; }
    /// <summary>The active pane of two (0 left, 1 right) and where the divider sits (a fraction).</summary>
    public int Side { get; set; }
    public double DualSplit { get; set; } = 0.5;
}

/// <summary>How Files shows one folder.</summary>
public sealed class FolderViewState
{
    /// <summary>0 details, 1 list, 2 thumbnails.</summary>
    public int Mode { get; set; }
    /// <summary>Thumbnail size in pixels (Thumbnails mode).</summary>
    public int IconSize { get; set; } = 128;
    /// <summary>0 name, 1 date modified, 2 type, 3 size.</summary>
    public int Sort { get; set; }
    public bool Descending { get; set; }
    /// <summary>0 none, 1 type, 2 date modified, 3 size, 4 name.</summary>
    public int Group { get; set; }
    /// <summary>When it was last used, so the oldest are dropped first.</summary>
    public DateTime Used { get; set; }

    public FolderViewState Copy() => (FolderViewState)MemberwiseClone();
}
