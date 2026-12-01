// Explo, MIT License. See LICENSE.
// Marks that belong to a path (not to a drawn node), so an item keeps its colour and note across scans,
// tabs and views, follow UltraExplorer (https://github.com/So2K/UltraExplorer),
//   src/UltraExplorer/Services/FolderMarkService.cs (FolderMark: accent and note, both optional).
//   Copyright (c) 2026 UltraExplorer contributors, MIT License.
// Named workspaces of tabs, and places with their camera, are Explo's own.

using System.Text.Json;
using Explo.Core;

namespace Explo.Workspaces;

/// <summary>A colour label and a note on one item; either may be empty.</summary>
public sealed record ItemMark(int Color, string Note)
{
    /// <summary>The colours a mark can have (index 0 is "no colour", a note only).</summary>
    public static readonly string[] ColorNames = { "None", "Red", "Amber", "Green", "Blue", "Violet" };
    public bool IsEmpty => Color == 0 && string.IsNullOrWhiteSpace(Note);
}

/// <summary>A folder to come back to: which root it lives under, and how it was framed.</summary>
public sealed class Place
{
    public string Label { get; set; } = "";
    public string Root { get; set; } = "";
    public string Path { get; set; } = "";
    public int View { get; set; }
    public double? CamX { get; set; }
    public double? CamY { get; set; }
    public double? Zoom { get; set; }
}

/// <summary>A named set of tabs, with the split between them, to reopen as it was.</summary>
public sealed class NamedWorkspace
{
    public string Name { get; set; } = "";
    public DateTime SavedUtc { get; set; }
    public List<TabState> Tabs { get; set; } = new();
    public int ActiveTab { get; set; }
    public int SplitTab { get; set; } = -1;
    public double SplitAt { get; set; } = 0.5;
}

/// <summary>
/// Workspaces, places and marks, kept in one file in the state folder (written atomically). Marks are keyed by
/// full path and follow renames and moves Explo makes itself (<see cref="MoveMarks"/>).
/// </summary>
public sealed class SpacesStore
{
    public List<NamedWorkspace> Workspaces { get; set; } = new();
    public List<Place> Places { get; set; } = new();
    public Dictionary<string, ItemMark> Marks { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Incremented by every change, so views can cache what they draw from it.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public int Version { get; private set; }

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    string file = ExploPaths.File("spaces.json");

    public static SpacesStore Load(string? path = null)
    {
        path ??= ExploPaths.File("spaces.json");
        SpacesStore s;
        try { s = JsonSerializer.Deserialize<SpacesStore>(File.ReadAllText(path), Json) ?? new(); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { s = new(); }
        s.file = path;
        // JSON gives an ordinal dictionary: paths compare like the file system does.
        s.Marks = new Dictionary<string, ItemMark>(s.Marks, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        return s;
    }

    public void Save()
    {
        try
        {
            var tmp = file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    void Changed() { Version++; Save(); }

    static string Key(string path) => System.IO.Path.TrimEndingDirectorySeparator(path);

    public ItemMark? MarkOf(string path) => Marks.TryGetValue(Key(path), out var m) ? m : null;

    public void SetMark(string path, ItemMark? mark)
    {
        if (mark == null || mark.IsEmpty) Marks.Remove(Key(path));
        else Marks[Key(path)] = mark with { Note = mark.Note.Trim() };
        Changed();
    }

    /// <summary>An item (and everything under it) was renamed or moved: its marks go with it.</summary>
    public void MoveMarks(string from, string to)
    {
        from = Key(from); to = Key(to);
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var moved = Marks.Where(kv => kv.Key.Equals(from, cmp) || kv.Key.StartsWith(from + System.IO.Path.DirectorySeparatorChar, cmp)).ToList();
        if (moved.Count == 0) return;
        foreach (var (k, m) in moved) { Marks.Remove(k); Marks[to + k[from.Length..]] = m; }
        Changed();
    }

    public void SaveWorkspace(NamedWorkspace w)
    {
        Workspaces.RemoveAll(x => x.Name.Equals(w.Name, StringComparison.OrdinalIgnoreCase));
        Workspaces.Add(w);
        Workspaces.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        Changed();
    }

    public void DeleteWorkspace(string name) { Workspaces.RemoveAll(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); Changed(); }

    public void AddPlace(Place p)
    {
        Places.RemoveAll(x => x.Path.Equals(p.Path, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        Places.Add(p);
        Changed();
    }

    public void RemovePlace(Place p) { Places.Remove(p); Changed(); }
}
