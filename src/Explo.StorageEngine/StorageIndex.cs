// Explo, MIT License. See LICENSE.
// The flat layout follows WarpTree's index (https://github.com/So2K/WarpTree, src/model.h):
//   one array per field, folder sizes summed bottom-up, children sorted by size.
//   Copyright (c) 2026 So2K, MIT License.

namespace Explo.StorageEngine;

public enum ScanMethod { None = 0, Mft = 1, Walk = 2, ManagedWalk = 3, Archive = 4 }

/// <summary>
/// Index of one scanned tree that can be updated in place. Node 0 is the root. A node id is a stable
/// identity: it never changes while the item exists, also across renames and moves, and is never reused.
/// Children of a folder are kept sorted by size, largest first.
///
/// Threading: one owner thread (the UI's render thread) mutates and may read without locking; other
/// threads read under <see cref="ReadLock"/>. Mutations take the write lock themselves.
/// </summary>
public sealed class StorageIndex
{
    public const uint NoParent = uint.MaxValue;
    public const uint DirFlag = 1;
    public const uint DeadFlag = 0x8000_0000;

    public string RootPath { get; }
    public ScanMethod Method { get; }
    public TimeSpan Elapsed { get; init; }
    /// <summary>Why the fastest scanner was not used, if a backend said so (e.g. "no admin: walking").</summary>
    public string? Note { get; init; }
    /// <summary>Folders the scan could not read (no access, or an error); their contents are not counted.</summary>
    public int Denied { get; init; }
    /// <summary>Where the scan's time went, as the engine measured it (the bench prints it).</summary>
    public string? Timing { get; init; }
    /// <summary>The scan runs on: sizes and lists are what was found so far (<see cref="MergePartial"/>).</summary>
    public bool Partial { get; init; }

    public readonly Column<uint> Parent;
    public readonly Column<uint> Flags;
    public readonly Column<ulong> Size;
    public readonly Column<string> Name;
    readonly List<List<uint>?> kids;

    /// <summary>Incremented by every change; caches compare against it.</summary>
    public int Version { get; private set; }
    public int LiveCount { get; private set; }

    readonly ReaderWriterLockSlim rw = new(LockRecursionPolicy.SupportsRecursion);
    static readonly StringComparer NameCmp = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    static readonly StringComparison PathCmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>Builds the index from a flat CSR scan: children of i are first[i] .. first[i] + count[i] - 1.</summary>
    public StorageIndex(string rootPath, ScanMethod method, uint[] parent, uint[] firstChild, uint[] childCount, uint[] flags, ulong[] size, string[] name)
    {
        RootPath = rootPath; Method = method;
        int n = parent.Length;
        Parent = new(parent); Flags = new(flags); Size = new(size); Name = new(name);
        kids = new List<List<uint>?>(n);
        for (int i = 0; i < n; i++)
        {
            if (childCount[i] == 0) { kids.Add(null); continue; }
            var l = new List<uint>((int)childCount[i]);
            for (uint j = 0; j < childCount[i]; j++) l.Add(firstChild[i] + j);
            kids.Add(l);
        }
        // Backends sort by different keys (WarpTree: allocated size); Explo's order is logical size.
        foreach (var l in kids) l?.Sort((a, b) => Size[(int)b].CompareTo(Size[(int)a]));
        LiveCount = n;
    }

    public int Count => Parent.Count;
    public bool IsDir(uint id) => (Flags[(int)id] & DirFlag) != 0;
    public bool IsAlive(uint id) => id < Count && (Flags[(int)id] & DeadFlag) == 0;
    public int ChildCount(uint id) => kids[(int)id]?.Count ?? 0;

    /// <summary>A folder's children, largest first. A struct: <c>foreach</c> over it allocates nothing.</summary>
    public ChildList ChildIds(uint id) => new(kids[(int)id]);

    public int FileCount
    {
        get
        {
            int n = 0;
            for (int i = 0; i < Flags.Count; i++) if ((Flags[i] & (DirFlag | DeadFlag)) == 0) n++;
            return n;
        }
    }

    public IDisposable ReadLock() { rw.EnterReadLock(); return new Releaser(rw, false); }
    IDisposable WriteLock() { rw.EnterWriteLock(); return new Releaser(rw, true); }

    sealed class Releaser(ReaderWriterLockSlim l, bool write) : IDisposable
    {
        bool done;
        public void Dispose() { if (done) return; done = true; if (write) l.ExitWriteLock(); else l.ExitReadLock(); }
    }

    // ---------- paths ----------

    public string PathOf(uint id)
    {
        if (id == 0) return RootPath;
        var parts = new Stack<string>();
        for (uint i = id; i != 0 && i != NoParent; i = Parent[(int)i]) parts.Push(Name[(int)i]);
        return Path.Combine(RootPath, Path.Combine(parts.ToArray()));
    }

    /// <summary>The live node for a full path under the root, or null.</summary>
    public uint? Find(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(path);
        var root = Path.TrimEndingDirectorySeparator(RootPath);
        if (full.Equals(root, PathCmp)) return 0;
        if (!full.StartsWith(root, PathCmp)) return null;
        // "C:\Data" must not match "C:\Database".
        if (!IsSep(root[^1]) && !IsSep(full[root.Length])) return null;
        var rest = full[root.Length..].TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (rest.Length == 0) return 0;
        uint cur = 0;
        foreach (var part in rest.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            var found = ChildByName(cur, part);
            if (found == null) return null;
            cur = found.Value;
        }
        return cur;
    }

    static bool IsSep(char c) => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar;

    public uint? ChildByName(uint parent, string name)
    {
        var l = kids[(int)parent];
        if (l == null) return null;
        foreach (var k in l) if (NameCmp.Equals(Name[(int)k], name)) return k;
        return null;
    }

    public bool IsAncestor(uint ancestor, uint id)
    {
        for (uint i = id; i != NoParent; i = Parent[(int)i]) if (i == ancestor) return true;
        return false;
    }

    // ---------- mutation (owner thread) ----------

    /// <summary>Adds a child, or updates it when a live child of that name exists. Returns its id.</summary>
    public uint Add(uint parent, string name, bool dir, ulong size)
    {
        using var _ = WriteLock();
        if (ChildByName(parent, name) is uint existing)
        {
            if (!dir && !IsDir(existing)) SetSizeLocked(existing, size);
            return existing;
        }
        uint id = (uint)Parent.Count;
        Parent.L.Add(parent); Name.L.Add(name); Size.L.Add(0); Flags.L.Add(dir ? DirFlag : 0); kids.Add(null);
        (kids[(int)parent] ??= new List<uint>()).Add(id);
        LiveCount++;
        SetSizeLocked(id, size);
        Resort(parent, id);
        Version++;
        return id;
    }

    /// <summary>Grafts a scanned subtree (its root becomes a child named <paramref name="name"/>). Returns the new id.</summary>
    public uint AddSubtree(uint parent, string name, StorageIndex sub)
    {
        using var _ = WriteLock();
        if (ChildByName(parent, name) is uint old) RemoveLocked(old);
        var map = new uint[sub.Count];
        var order = new Queue<uint>();
        order.Enqueue(0);
        while (order.Count > 0)
        {
            uint s = order.Dequeue();
            if (!sub.IsAlive(s)) continue;
            uint p = s == 0 ? parent : map[sub.Parent[(int)s]];
            uint id = (uint)Parent.Count;
            map[s] = id;
            Parent.L.Add(p); Name.L.Add(s == 0 ? name : sub.Name[(int)s]); Size.L.Add(sub.Size[(int)s]);
            Flags.L.Add(sub.Flags[(int)s] & DirFlag); kids.Add(null);
            if (s != 0) (kids[(int)p] ??= new List<uint>()).Add(id);
            LiveCount++;
            foreach (var c in sub.ChildIds(s)) order.Enqueue(c);
        }
        uint top = map[0];
        (kids[(int)parent] ??= new List<uint>()).Add(top);
        PropagateLocked(parent, (long)Size[(int)top]);
        Resort(parent, top);
        Version++;
        return top;
    }

    /// <summary>
    /// Replaces the contents of an existing folder with a scanned tree of it (the folder keeps its id, so a
    /// selection on it survives). Children of <paramref name="sub"/>'s root become children of <paramref name="dirId"/>.
    /// </summary>
    /// <summary>
    /// Brings an existing folder in line with a scanned tree of it. Items present in both keep their ids (so a
    /// selection, or an item moved in meanwhile, survives); the rest are added or removed.
    /// </summary>
    public void FillFolder(uint dirId, StorageIndex sub)
    {
        if (!IsAlive(dirId) || !IsDir(dirId)) return;
        using var _ = WriteLock();
        ulong total = MergeLocked(dirId, sub, 0);
        // Everything below the folder has its size already; the folder's own change goes up to the root.
        SetSizeLocked(dirId, total);
        Version++;
    }

    /// <summary>
    /// Makes the children of <paramref name="dst"/> match those of <paramref name="s"/> in <paramref name="sub"/>,
    /// by name: items that are in both keep their ids. Sets the sizes below <paramref name="dst"/> and returns its total.
    /// </summary>
    ulong MergeLocked(uint dst, StorageIndex sub, uint s)
    {
        var want = new Dictionary<string, uint>(NameCmp);
        foreach (var c in sub.ChildIds(s)) if (sub.IsAlive(c)) want[sub.Name[c]] = c;
        foreach (var k in ChildIds(dst).ToArray())
            if (!want.TryGetValue(Name[k], out var sc) || sub.IsDir(sc) != IsDir(k)) RemoveLocked(k);
        ulong total = 0;
        foreach (var (name, sc) in want)
        {
            bool dir = sub.IsDir(sc);
            uint d;
            if (ChildByName(dst, name) is uint have) d = have;
            else
            {
                d = (uint)Parent.Count;
                Parent.L.Add(dst); Name.L.Add(name); Size.L.Add(0); Flags.L.Add(dir ? DirFlag : 0); kids.Add(null);
                (kids[(int)dst] ??= new List<uint>()).Add(d);
                LiveCount++;
            }
            ulong size = dir ? MergeLocked(d, sub, sc) : sub.Size[sc];
            Size[(int)d] = size;
            total += size;
        }
        kids[(int)dst]?.Sort((a, b) => Size[(int)b].CompareTo(Size[(int)a]));
        return total;
    }

    /// <summary>
    /// Takes over a newer view of a scan that still runs: items keep their ids, new ones are added and sizes are the
    /// scan's. A view lists only what is large, so a folder's size is more than its listed children, and nothing goes.
    /// </summary>
    public void MergePartial(StorageIndex sub)
    {
        using var _ = WriteLock();
        var map = new uint[sub.Count];
        for (uint s = 0; s < sub.Count; s++)
        {
            uint id = 0;
            if (s != 0)
            {
                uint p = map[sub.Parent[s]];
                if (p == NoParent) { map[s] = NoParent; continue; }
                if (newHere.TryGetValue((p, sub.Name[s]), out var have))
                {
                    // Removed meanwhile (the user deleted or moved it): it does not come back.
                    if (!IsAlive(have)) { map[s] = NoParent; continue; }
                    id = have;
                }
                else
                {
                    id = (uint)Parent.Count;
                    Parent.L.Add(p); Name.L.Add(sub.Name[s]); Size.L.Add(0); Flags.L.Add(sub.Flags[s] & DirFlag); kids.Add(null);
                    (kids[(int)p] ??= new List<uint>()).Add(id);
                    newHere[(p, sub.Name[s])] = id;
                    LiveCount++;
                }
            }
            map[s] = id;
            Size[id] = Math.Max(Size[id], sub.Size[s]);
        }
        foreach (var l in kids) l?.Sort((a, b) => Size[b].CompareTo(Size[a]));
        Version++;
    }

    /// <summary>Names of a partial index by parent: looked up for every item of every view.</summary>
    readonly Dictionary<(uint Parent, string Name), uint> newHere = new();

    /// <summary>An index of a scan that still runs, filled by <see cref="MergePartial"/>.</summary>
    public static StorageIndex ForPartial(string rootPath, ScanMethod method) =>
        new(rootPath, method, new[] { NoParent }, new uint[] { 0 }, new uint[] { 0 }, new[] { DirFlag }, new ulong[] { 0 }, new[] { rootPath }) { Partial = true };

    public void Remove(uint id)
    {
        if (id == 0 || !IsAlive(id)) return;
        using var _ = WriteLock();
        RemoveLocked(id);
        Version++;
    }

    void RemoveLocked(uint id)
    {
        uint p = Parent[(int)id];
        kids[(int)p]?.Remove(id);
        PropagateLocked(p, -(long)Size[(int)id]);
        var stack = new Stack<uint>(); stack.Push(id);
        while (stack.Count > 0)
        {
            uint x = stack.Pop();
            Flags[(int)x] |= DeadFlag; LiveCount--;
            if (kids[(int)x] is { } l) { foreach (var c in l) stack.Push(c); kids[(int)x] = null; }
        }
    }

    /// <summary>Renames in place and/or moves under another folder; the id stays the same.</summary>
    public void Relocate(uint id, uint newParent, string newName)
    {
        if (id == 0 || !IsAlive(id) || !IsAlive(newParent) || IsAncestor(id, newParent)) return;
        using var _ = WriteLock();
        if (ChildByName(newParent, newName) is uint clash && clash != id) RemoveLocked(clash);
        uint old = Parent[(int)id];
        Name[(int)id] = newName;
        if (old != newParent)
        {
            kids[(int)old]?.Remove(id);
            PropagateLocked(old, -(long)Size[(int)id]);
            Parent[(int)id] = newParent;
            (kids[(int)newParent] ??= new List<uint>()).Add(id);
            PropagateLocked(newParent, (long)Size[(int)id]);
        }
        Resort(newParent, id);
        Version++;
    }

    public void SetSize(uint fileId, ulong size)
    {
        if (!IsAlive(fileId) || IsDir(fileId) || Size[(int)fileId] == size) return;
        using var _ = WriteLock();
        SetSizeLocked(fileId, size);
        Version++;
    }

    void SetSizeLocked(uint id, ulong size)
    {
        long delta = (long)size - (long)Size[(int)id];
        Size[(int)id] = size;
        if (delta != 0 && id != 0) PropagateLocked(Parent[(int)id], delta);
    }

    void PropagateLocked(uint from, long delta)
    {
        for (uint i = from; i != NoParent; i = Parent[(int)i])
        {
            Size[(int)i] = (ulong)Math.Max(0, (long)Size[(int)i] + delta);
            if (i != 0) Resort(Parent[(int)i], i);
        }
    }

    /// <summary>Moves one child to its place by size (the rest of the list is already sorted).</summary>
    void Resort(uint parent, uint child)
    {
        var l = kids[(int)parent];
        if (l == null) return;
        int at = l.IndexOf(child);
        if (at < 0) return;
        l.RemoveAt(at);
        ulong s = Size[(int)child];
        int lo = 0, hi = l.Count;
        while (lo < hi) { int m = (lo + hi) / 2; if (Size[(int)l[m]] >= s) lo = m + 1; else hi = m; }
        l.Insert(lo, child);
    }
}

/// <summary>One field of every node, indexable by node id.</summary>
public sealed class Column<T>
{
    internal readonly List<T> L;
    internal Column(IEnumerable<T> items) { L = new List<T>(items); }
    public T this[uint i] { get => L[(int)i]; internal set => L[(int)i] = value; }
    public T this[int i] { get => L[i]; internal set => L[i] = value; }
    public int Count => L.Count;
}

/// <summary>A faster scan of a whole drive that needs administrator rights, asked for each time.</summary>
public interface IAdminScan
{
    /// <summary>The path is a drive this helper can read faster with administrator rights.</summary>
    bool CanScan(string root);
    /// <summary>Asks for permission and scans. Null when the user said no.</summary>
    StorageIndex? Scan(string root, IProgress<long>? progress, CancellationToken ct);
}

/// <summary>A scanner that produces a <see cref="StorageIndex"/>. Platform backends implement this.</summary>
public interface IScanBackend
{
    string Name { get; }
    /// <summary>True when this backend can scan the given path on this machine right now.</summary>
    bool CanScan(string root);
    StorageIndex Scan(string root, IProgress<long>? progress, CancellationToken ct);
}

/// <summary>A scanner that also tells what it has found so far while it runs.</summary>
public interface IPartialScanBackend : IScanBackend
{
    /// <param name="partial">
    /// Gets what is large enough to see, every second or two, on a thread of the scan (never after it returned): folders
    /// with their totals so far and the largest files, parents before children. Merge it with <see cref="StorageIndex.MergePartial"/>.
    /// </param>
    StorageIndex Scan(string root, IProgress<long>? progress, Action<StorageIndex>? partial, CancellationToken ct);
}

/// <summary>
/// The children of one folder, as the index holds them. Hot drawing loops walk these for every visible node
/// every frame; as an interface the enumerator would be boxed each time, as this struct it is not.
/// </summary>
public readonly struct ChildList : IReadOnlyList<uint>
{
    readonly List<uint>? list;
    public ChildList(List<uint>? list) => this.list = list;
    public int Count => list?.Count ?? 0;
    public uint this[int i] => list![i];
    public List<uint>.Enumerator GetEnumerator() => (list ?? Empty).GetEnumerator();
    IEnumerator<uint> IEnumerable<uint>.GetEnumerator() => GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    static readonly List<uint> Empty = new();
}
