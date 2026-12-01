// Explo, MIT License. See LICENSE.
using Explo.FileSystem;
using Explo.StorageEngine;

namespace Explo.Indexer;

/// <summary>
/// Brings a <see cref="StorageIndex"/> back in line with the disk after something changed: Explo's own file
/// operations and the change watchers both end here. Runs on the index's owner thread; new folders with
/// content are returned so the caller can scan them in the background and graft them with
/// <see cref="StorageIndex.FillFolder"/>.
/// </summary>
public static class IndexSync
{
    /// <summary>
    /// A rename or move whose source and target are known: the node keeps its id. A target folder that exists on
    /// disk but not yet in the index (made in the same burst of changes) is added first; folders added that way
    /// go to <paramref name="added"/>, to be read in full later.
    /// </summary>
    public static bool ApplyMove(StorageIndex ix, string from, string to, List<uint>? added = null)
    {
        var id = ix.Find(from);
        if (id is not uint node || node == 0) return false;
        var parentPath = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(to));
        var newParent = parentPath == null ? null : EnsureFolder(ix, parentPath, added);
        if (newParent is not uint p) { ix.Remove(node); return true; }   // moved out of the indexed tree
        ix.Relocate(node, p, Path.GetFileName(Path.TrimEndingDirectorySeparator(to)));
        return ix.IsAlive(node) && ix.Parent[node] == p;
    }

    /// <summary>
    /// For a rename known only by the folder it left: the one item of that folder that is gone from disk and
    /// matches what appeared at <paramref name="newPath"/> (a folder, or a file of the same size). Null when no
    /// item, or more than one, fits: then nothing is guessed.
    /// </summary>
    public static string? VanishedFrom(StorageIndex ix, string oldFolder, string newPath)
    {
        if (ix.Find(oldFolder) is not uint f || !ix.IsDir(f)) return null;
        bool dir = Directory.Exists(newPath);
        long size = -1;
        if (!dir) { try { size = new FileInfo(newPath).Length; } catch (IOException) { return null; } catch (UnauthorizedAccessException) { return null; } }
        string? found = null;
        foreach (var k in ix.ChildIds(f))
        {
            if (ix.IsDir(k) != dir || (!dir && (long)ix.Size[k] != size)) continue;
            var p = ix.PathOf(k);
            if (dir ? Directory.Exists(p) : File.Exists(p)) continue;
            if (found != null) return null;
            found = p;
        }
        return found;
    }

    /// <summary>
    /// The folder's node, adding it (and any missing folders above it) when it exists on disk under the root.
    /// Added folders are empty until read; they are listed in <paramref name="added"/>.
    /// </summary>
    public static uint? EnsureFolder(StorageIndex ix, string folderPath, List<uint>? added = null)
    {
        var p = Path.TrimEndingDirectorySeparator(folderPath);
        if (ix.Find(p) is uint have) return ix.IsDir(have) ? have : null;
        if (!Directory.Exists(p)) return null;
        var up = Path.GetDirectoryName(p);
        if (up == null || up.Length >= p.Length) return null;
        if (EnsureFolder(ix, up, added) is not uint parent) return null;
        uint id = ix.Add(parent, Path.GetFileName(p), dir: true, 0);
        added?.Add(id);
        return id;
    }

    /// <summary>
    /// Compares one folder's direct contents with the disk: adds what is new, removes what is gone, updates
    /// file sizes. Sub-folders that already exist are not descended into. Returns new folders that need scanning.
    /// </summary>
    public static List<uint> Reconcile(StorageIndex ix, uint folder)
    {
        if (!ix.IsAlive(folder) || !ix.IsDir(folder)) return new List<uint>();
        var path = ix.PathOf(folder);
        return Reconcile(ix, folder, Directory.Exists(path) ? FsReader.List(path) : null);
    }

    /// <summary>
    /// <see cref="Reconcile(StorageIndex, uint)"/> with the folder's listing read beforehand (on another thread, so
    /// the thread that owns the index never waits on the disk). A null listing means the folder is gone.
    /// </summary>
    public static List<uint> Reconcile(StorageIndex ix, uint folder, List<FsEntry>? disk)
    {
        var scan = new List<uint>();
        if (!ix.IsAlive(folder) || !ix.IsDir(folder)) return scan;
        if (disk == null)
        {
            if (folder != 0) ix.Remove(folder);
            return scan;
        }
        var onDisk = new HashSet<string>(disk.Select(e => e.Name), NameRules.PathComparer);
        foreach (var k in ix.ChildIds(folder).ToArray())
            if (!onDisk.Contains(ix.Name[k])) ix.Remove(k);
        foreach (var e in disk)
        {
            var existing = ix.ChildByName(folder, e.Name);
            if (existing is uint id && ix.IsDir(id) != e.IsDirectory) { ix.Remove(id); existing = null; }
            if (existing is uint keep)
            {
                if (!e.IsDirectory) ix.SetSize(keep, (ulong)Math.Max(0, e.Size));
                continue;
            }
            uint added = ix.Add(folder, e.Name, e.IsDirectory, e.IsDirectory ? 0 : (ulong)Math.Max(0, e.Size));
            if (e.IsDirectory && !e.IsLink) scan.Add(added);
        }
        return scan;
    }

    /// <summary>The nearest folder of the index at or above a path (memory only: no disk access).</summary>
    public static uint? NearestFolder(StorageIndex ix, string folderPath)
    {
        var p = Path.TrimEndingDirectorySeparator(folderPath);
        while (true)
        {
            if (ix.Find(p) is uint id && ix.IsDir(id)) return id;
            var up = Path.GetDirectoryName(p);
            if (up == null || up.Length >= p.Length) return null;
            p = up;
        }
    }

    /// <summary>Reconciles the folder at a path, or its nearest indexed ancestor when the folder itself is new.</summary>
    public static List<uint> ReconcilePath(StorageIndex ix, string folderPath)
    {
        var p = Path.TrimEndingDirectorySeparator(folderPath);
        while (true)
        {
            if (ix.Find(p) is uint id && ix.IsDir(id)) return Reconcile(ix, id);
            var up = Path.GetDirectoryName(p);
            if (up == null || up.Length >= p.Length) return new List<uint>();
            p = up;
        }
    }
}
