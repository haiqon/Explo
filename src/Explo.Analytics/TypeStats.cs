// Explo, MIT License. See LICENSE.
using Explo.Core;
using Explo.StorageEngine;

namespace Explo.Analytics;

public sealed record TypeStat(string Extension, string Category, int Files, ulong Bytes)
{
    /// <summary><see cref="Category"/> in the interface language.</summary>
    public string CategoryText => TypeStats.Display(Category);
    /// <summary><see cref="Extension"/> for display: "(none)" translated.</summary>
    public string ExtensionText => Extension == "(none)" ? L.T("(none)") : Extension;
}

/// <summary>Storage broken down by file extension and category.</summary>
public static class TypeStats
{
    static readonly Dictionary<string, string> Categories = new(StringComparer.OrdinalIgnoreCase);
    // Looked up by a span of the name: every view asks this for every visible file, every frame.
    static readonly Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> ExtLookup = Categories.GetAlternateLookup<ReadOnlySpan<char>>();

    static TypeStats()
    {
        void Add(string cat, params string[] exts) { foreach (var e in exts) Categories["." + e] = cat; }
        Add("Images", "png", "jpg", "jpeg", "gif", "bmp", "webp", "tif", "tiff", "psd", "svg", "heic", "raw", "exr", "hdr");
        Add("Video", "mp4", "mkv", "mov", "avi", "webm", "wmv", "m4v");
        Add("Audio", "mp3", "wav", "flac", "ogg", "m4a", "aac", "opus", "aiff");
        Add("Documents", "pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "txt", "md", "rtf", "odt");
        Add("Archives", "zip", "7z", "rar", "tar", "gz", "xz", "bz2", "iso", "cab");
        Add("Code", "cs", "cpp", "h", "hpp", "c", "js", "ts", "py", "rs", "go", "java", "json", "xml", "yaml", "yml", "toml", "html", "css", "sln", "csproj");
        Add("Binaries", "exe", "dll", "so", "sys", "msi", "lib", "pdb", "obj", "o", "a");
        Add("3D", "fbx", "obj", "blend", "gltf", "glb", "stl", "usd", "usdz", "uasset", "umap");
    }

    public static string CategoryOf(string name)
    {
        return ExtLookup.TryGetValue(Path.GetExtension(name.AsSpan()), out var c) ? c : "Other";
    }

    /// <summary>A category from <see cref="CategoryOf"/> ("Images", "Other"...) in the interface language. The English
    /// name stays the identifier (colors, type: search, automation folders); translate only where it is shown.</summary>
    public static string Display(string category) => category switch
    {
        "Images" => L.T("Images"),
        "Video" => L.T("Video"),
        "Audio" => L.T("Audio"),
        "Documents" => L.T("Documents"),
        "Archives" => L.T("Archives"),
        "Code" => L.T("Code"),
        "Binaries" => L.T("Binaries"),
        "3D" => L.T("3D"),
        "Other" => L.T("Other"),
        _ => category,
    };

    public static IReadOnlyList<TypeStat> ByExtension(StorageIndex ix, uint root = 0)
    {
        var map = new Dictionary<string, (int n, ulong b)>(StringComparer.OrdinalIgnoreCase);
        using var _ = ix.ReadLock();
        if (!ix.IsAlive(root)) return Array.Empty<TypeStat>();
        var stack = new Stack<uint>(); stack.Push(root);
        while (stack.Count > 0)
        {
            uint id = stack.Pop();
            if (ix.IsDir(id)) { foreach (var c in ix.ChildIds(id)) stack.Push(c); continue; }
            var ext = Path.GetExtension(ix.Name[id]).ToLowerInvariant();
            if (ext.Length == 0) ext = "(none)";
            var cur = map.GetValueOrDefault(ext);
            map[ext] = (cur.n + 1, cur.b + ix.Size[id]);
        }
        return map.Select(kv => new TypeStat(kv.Key, CategoryOf("x" + kv.Key), kv.Value.n, kv.Value.b))
                  .OrderByDescending(s => s.Bytes).ToArray();
    }

    public static IReadOnlyList<TypeStat> ByCategory(StorageIndex ix, uint root = 0) =>
        ByExtension(ix, root).GroupBy(s => s.Category)
            .Select(g => new TypeStat("", g.Key, g.Sum(s => s.Files), (ulong)g.Sum(s => (decimal)s.Bytes)))
            .OrderByDescending(s => s.Bytes).ToArray();
}
