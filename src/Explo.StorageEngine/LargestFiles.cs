// Explo, MIT License. See LICENSE.
namespace Explo.StorageEngine;

/// <summary>
/// The largest files under a folder, straight from the index. Folder sizes are sums and children are sorted by size,
/// so a best-first walk meets files in order and stops after the first <c>limit</c> of them: it never visits the rest
/// of a big disk, and takes milliseconds where sorting every file would stall the map.
/// </summary>
public static class LargestFiles
{
    /// <summary>File ids, largest first; <paramref name="more"/> when there are further files. Empty files are left out.</summary>
    public static List<uint> Find(StorageIndex index, uint scope, int limit, out bool more)
    {
        using var _ = index.ReadLock();
        more = false;
        var found = new List<uint>();
        if (!index.IsAlive(scope)) return found;
        if (!index.IsDir(scope)) { found.Add(scope); return found; }
        // Each entry is the next child to look at in one folder: its later siblings are no larger.
        var next = new PriorityQueue<(uint Folder, int At), (ulong Size, uint Id)>(Comparer<(ulong Size, uint Id)>.Create(
            (a, b) => a.Size != b.Size ? b.Size.CompareTo(a.Size) : a.Id.CompareTo(b.Id)));
        void Push(uint folder, int at)
        {
            var kids = index.ChildIds(folder);
            while (at < kids.Count && !index.IsAlive(kids[at])) at++;
            if (at < kids.Count && index.Size[kids[at]] > 0) next.Enqueue((folder, at), (index.Size[kids[at]], kids[at]));
        }
        Push(scope, 0);
        while (next.TryDequeue(out var e, out var key))
        {
            Push(e.Folder, e.At + 1);
            if (index.IsDir(key.Id)) Push(key.Id, 0);
            else if (found.Count < limit) found.Add(key.Id);
            else { more = true; break; }
        }
        return found;
    }
}
