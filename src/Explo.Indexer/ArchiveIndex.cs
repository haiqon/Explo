// Explo, MIT License. See LICENSE.
// Reading an archive's list once and keeping every folder inside it listed like a folder on disk (folders
// that the archive only implies by its paths included) follows UltraExplorer
//   (https://github.com/So2K/UltraExplorer), src/UltraExplorer/Services/Archives/ArchiveIndex.cs.
//   Copyright (c) 2026 UltraExplorer contributors, MIT License.

using Explo.Core;
using System.Diagnostics;
using Explo.FileSystem;
using Explo.StorageEngine;

namespace Explo.Indexer;

/// <summary>An archive's contents as a <see cref="StorageIndex"/>, so every view shows it like a folder.</summary>
public static class ArchiveIndex
{
    sealed class Node(string name, bool dir)
    {
        public readonly string Name = name;
        public bool Dir = dir;
        public ulong Size;
        public Dictionary<string, Node>? Kids;
        public Node Child(string name, bool dir)
        {
            Kids ??= new(StringComparer.Ordinal);
            if (!Kids.TryGetValue(name, out var n)) Kids[name] = n = new Node(name, dir);
            else if (dir) n.Dir = true;
            return n;
        }
    }

    public static StorageIndex Build(string archive, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var reader = Archives.ReaderFor(archive) ?? throw new IOException(
            L.F("Explo cannot read \"{0}\": install 7-Zip (7-zip.org) for this format.", Path.GetFileName(archive)));
        var items = reader.List(archive, ct);
        return FromItems(archive, items, reader.Name, sw.Elapsed);
    }

    public static StorageIndex FromItems(string archive, IReadOnlyList<ArchiveItem> items, string readerName, TimeSpan elapsed)
    {
        var top = new Node(archive, true);
        foreach (var i in items)
        {
            var parts = i.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || parts.Any(p => p is "." or "..")) continue;
            var n = top;
            for (int k = 0; k < parts.Length - 1; k++) n = n.Child(parts[k], true);
            var leaf = n.Child(parts[^1], i.IsFolder);
            if (!i.IsFolder) leaf.Size = (ulong)Math.Max(0, i.Size);
        }
        static ulong Total(Node n)
        {
            if (n.Kids == null) return n.Size;
            ulong s = 0;
            foreach (var k in n.Kids.Values) s += Total(k);
            return n.Size = s;
        }
        Total(top);

        // Breadth-first so each folder's children are contiguous (CSR), as the scanners produce.
        var parent = new List<uint>(); var first = new List<uint>(); var count = new List<uint>();
        var flags = new List<uint>(); var size = new List<ulong>(); var name = new List<string>();
        void Add(uint p, Node n) { parent.Add(p); first.Add(0); count.Add(0); flags.Add(n.Dir ? StorageIndex.DirFlag : 0); size.Add(n.Size); name.Add(n.Name); }
        Add(StorageIndex.NoParent, top);
        var queue = new Queue<(Node n, int id)>();
        queue.Enqueue((top, 0));
        while (queue.Count > 0)
        {
            var (n, id) = queue.Dequeue();
            first[id] = (uint)parent.Count;
            if (n.Kids == null) continue;
            count[id] = (uint)n.Kids.Count;
            foreach (var k in n.Kids.Values.OrderByDescending(k => k.Size))
            {
                int c = parent.Count;
                Add((uint)id, k);
                queue.Enqueue((k, c));
            }
        }
        return new StorageIndex(archive, ScanMethod.Archive, parent.ToArray(), first.ToArray(), count.ToArray(), flags.ToArray(), size.ToArray(), name.ToArray())
        {
            Elapsed = elapsed,
            Note = $"archive, read by {readerName}",
        };
    }
}
