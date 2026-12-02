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
    /// <summary>What deleting an item looks like: 0 shredder, 1 fade, 2 none.</summary>
    public int DeleteAnimation { get; set; }
    /// <summary>Interface language (a code from L.Languages); empty follows the system.</summary>
    public string Language { get; set; } = "";
    /// <summary>Windows: ask for administrator rights at every start (fast NTFS scan of whole drives).</summary>
    public bool RunAsAdmin { get; set; } = true;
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
}
