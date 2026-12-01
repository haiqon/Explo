// Explo, MIT License. See LICENSE.
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Explo.StorageEngine;

namespace Explo.Analytics;

/// <summary>The sizes of a folder tree at one moment: the total, and every folder large enough to matter.</summary>
public sealed class SizeSnapshot
{
    public string Root { get; set; } = "";
    public DateTime TakenUtc { get; set; }
    public ulong Total { get; set; }
    public int Files { get; set; }
    /// <summary>Folder path relative to the root ('/'-separated) → its size. The root itself is "".</summary>
    public Dictionary<string, ulong> Folders { get; set; } = new();
    /// <summary>Taken by hand ("Take snapshot now") rather than after a scan.</summary>
    public bool Manual { get; set; }
}

/// <summary>A folder whose size changed between two snapshots.</summary>
public readonly record struct FolderChange(string Path, ulong Before, ulong After)
{
    public long Delta => (long)After - (long)Before;
    public bool Appeared => Before == 0 && After > 0;
    public bool Vanished => After == 0 && Before > 0;
}

/// <summary>
/// Disk timeline: snapshots of folder sizes kept per root (compressed JSON in the state folder), so the
/// growth of a tree can be followed over days and months, and two moments compared folder by folder.
/// Snapshots are small: only folders at least <see cref="MinShare"/> of the total, down to <see cref="MaxDepth"/>.
/// </summary>
public sealed class TimelineStore
{
    readonly string dir;
    public const int MaxDepth = 6;
    public const double MinShare = 0.0005;
    /// <summary>Folders this near the root are always recorded, whatever their size.</summary>
    public const int AlwaysDepth = 2;
    /// <summary>Automatic snapshots are taken at most this often per root.</summary>
    public static readonly TimeSpan AutoInterval = TimeSpan.FromHours(1);
    public const int Keep = 400;

    public TimelineStore(string stateDir) { dir = Path.Combine(stateDir, "timeline"); }

    string RootDir(string root) => Path.Combine(dir, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(root))))[..16]);
    static string Normalize(string root) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)).ToLowerInvariant();

    /// <summary>The sizes in an index now (read under its lock).</summary>
    public static SizeSnapshot Capture(StorageIndex ix, DateTime nowUtc, bool manual = false)
    {
        var s = new SizeSnapshot { Root = ix.RootPath, TakenUtc = nowUtc, Manual = manual };
        using (ix.ReadLock())
        {
            s.Total = ix.Size[0];
            s.Files = ix.FileCount;
            ulong min = (ulong)(ix.Size[0] * MinShare);
            var stack = new Stack<(uint id, string path, int depth)>();
            stack.Push((0, "", 0));
            while (stack.Count > 0)
            {
                var (id, path, depth) = stack.Pop();
                s.Folders[path] = ix.Size[id];
                if (depth >= MaxDepth) continue;
                foreach (var k in ix.ChildIds(id))
                    if (ix.IsAlive(k) && ix.IsDir(k) && (depth < AlwaysDepth || ix.Size[k] >= Math.Max(1, min)))
                        stack.Push((k, path.Length == 0 ? ix.Name[k] : path + "/" + ix.Name[k], depth + 1));
            }
        }
        return s;
    }

    /// <summary>Saves a snapshot; an automatic one only when the last is older than <see cref="AutoInterval"/>. True when saved.</summary>
    public bool Save(SizeSnapshot s)
    {
        var d = RootDir(s.Root);
        Directory.CreateDirectory(d);
        if (!s.Manual && List(s.Root).LastOrDefault() is { } last && s.TakenUtc - last < AutoInterval) return false;
        var file = Path.Combine(d, s.TakenUtc.ToString("yyyyMMdd-HHmmss-fff") + ".json.gz");
        var tmp = file + ".tmp";
        using (var f = File.Create(tmp))
        using (var g = new GZipStream(f, CompressionLevel.Optimal))
            JsonSerializer.Serialize(g, s);
        File.Move(tmp, file, overwrite: true);
        // Old snapshots go first; the very first one is kept as the start of the history.
        var all = Directory.GetFiles(d, "*.json.gz").OrderBy(x => x, StringComparer.Ordinal).ToList();
        for (int i = 1; all.Count - (i - 1) > Keep && i < all.Count; i++) File.Delete(all[i]);
        return true;
    }

    /// <summary>When each snapshot of a root was taken, oldest first.</summary>
    public IReadOnlyList<DateTime> List(string root)
    {
        var d = RootDir(root);
        if (!Directory.Exists(d)) return Array.Empty<DateTime>();
        return Directory.GetFiles(d, "*.json.gz")
            .Select(f => DateTime.TryParseExact(Path.GetFileName(f)[..19], "yyyyMMdd-HHmmss-fff", null, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var t) ? t : (DateTime?)null)
            .Where(t => t != null).Select(t => t!.Value).OrderBy(t => t).ToList();
    }

    public SizeSnapshot? Load(string root, DateTime takenUtc)
    {
        var file = Path.Combine(RootDir(root), takenUtc.ToString("yyyyMMdd-HHmmss-fff") + ".json.gz");
        try
        {
            using var f = File.OpenRead(file);
            using var g = new GZipStream(f, CompressionMode.Decompress);
            return JsonSerializer.Deserialize<SizeSnapshot>(g);
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException) { return null; }
    }

    public IReadOnlyList<SizeSnapshot> LoadAll(string root) => List(root).Select(t => Load(root, t)).Where(s => s != null).ToList()!;

    static ulong Threshold(SizeSnapshot s) => (ulong)(s.Total * MinShare);

    /// <summary>
    /// Folders whose size changed from <paramref name="a"/> to <paramref name="b"/>, largest change first. A folder
    /// is listed only when its parent's change is not all its own (so a growing leaf is named, not every ancestor).
    /// </summary>
    public static IReadOnlyList<FolderChange> Diff(SizeSnapshot a, SizeSnapshot b, int max = 200)
    {
        var keys = a.Folders.Keys.Union(b.Folders.Keys).Where(k => k.Length > 0).ToList();
        var changes = new Dictionary<string, FolderChange>();
        foreach (var k in keys)
        {
            bool inA = a.Folders.TryGetValue(k, out var x), inB = b.Folders.TryGetValue(k, out var y);
            // Deeper folders are recorded only above a share of the total: missing on one side may just mean
            // "small there". Report it only when the other side's size could not have been left out.
            int depth = k.Count(ch => ch == '/') + 1;
            if (depth > AlwaysDepth && (!inA && y < Threshold(a) || !inB && x < Threshold(b))) continue;
            if (x != y) changes[k] = new FolderChange(k, x, y);
        }
        // Drop an ancestor whose whole change is explained by one child.
        var listed = new List<FolderChange>();
        foreach (var c in changes.Values)
        {
            var kids = changes.Values.Where(o => o.Path.StartsWith(c.Path + "/", StringComparison.Ordinal) && o.Path.IndexOf('/', c.Path.Length + 1) < 0).ToList();
            if (kids.Any(k => k.Delta == c.Delta)) continue;
            listed.Add(c);
        }
        return listed.OrderByDescending(c => Math.Abs(c.Delta)).ThenBy(c => c.Path, StringComparer.Ordinal).Take(max).ToList();
    }
}
