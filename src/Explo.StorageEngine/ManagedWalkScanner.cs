// Explo, MIT License. See LICENSE.
using Explo.Core;
using System.Collections.Concurrent;
using System.Diagnostics;
using Explo.FileSystem;

namespace Explo.StorageEngine;

/// <summary>
/// Cross-platform fallback: a parallel directory walk (the same strategy WarpTree uses when raw MFT
/// reads are not possible). Links and junctions are listed but never followed.
/// </summary>
public sealed class ManagedWalkScanner : IScanBackend
{
    public string Name => L.T("Managed walk");
    public bool CanScan(string root) => Directory.Exists(root);

    sealed class Tmp
    {
        public string Name = "";
        public bool Dir;
        public ulong Size;
        public List<Tmp>? Kids;
    }

    public StorageIndex Scan(string root, IProgress<long>? progress, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        long items = 0, lastReport = 0;
        var top = new Tmp { Name = root, Dir = true };
        // Linux: /proc, /sys, /dev and other pseudo filesystems are listed but not walked.
        var skip = Mounts.VirtualMountPoints();

        void Walk(Tmp node, string path, int depth)
        {
            ct.ThrowIfCancellationRequested();
            var entries = FsReader.List(path);
            var kids = new List<Tmp>(entries.Count);
            var subdirs = new List<(Tmp, string)>();
            foreach (var e in entries)
            {
                var k = new Tmp { Name = e.Name, Dir = e.IsDirectory, Size = (ulong)Math.Max(0, e.Size) };
                kids.Add(k);
                if (e.IsDirectory && !e.IsLink)
                {
                    var sub = Path.Combine(path, e.Name);
                    if (skip.Count == 0 || !skip.Contains(sub)) subdirs.Add((k, sub));
                }
            }
            node.Kids = kids;
            long n = Interlocked.Add(ref items, entries.Count);
            if (progress != null && n - Interlocked.Read(ref lastReport) > 2000) { Interlocked.Exchange(ref lastReport, n); progress.Report(n); }
            if (depth < 3 && subdirs.Count > 1)
                Parallel.ForEach(subdirs, new ParallelOptions { CancellationToken = ct }, s => Walk(s.Item1, s.Item2, depth + 1));
            else
                foreach (var (k, p) in subdirs) Walk(k, p, depth + 1);
        }

        Walk(top, root, 0);
        progress?.Report(items);

        // Totals bottom-up, then sort children by size.
        ulong Total(Tmp t)
        {
            if (t.Kids == null) return t.Size;
            ulong s = 0;
            foreach (var k in t.Kids) s += Total(k);
            t.Size = s;
            t.Kids.Sort((a, b) => b.Size.CompareTo(a.Size));
            return s;
        }
        Total(top);

        // Flatten breadth-first so each folder's children are contiguous (CSR).
        int count = (int)items + 1;
        var parent = new uint[count]; var first = new uint[count]; var nkids = new uint[count];
        var flags = new uint[count]; var size = new ulong[count]; var name = new string[count];
        var queue = new Queue<(Tmp t, uint id)>();
        parent[0] = StorageIndex.NoParent; name[0] = root; flags[0] = StorageIndex.DirFlag; size[0] = top.Size;
        queue.Enqueue((top, 0));
        uint next = 1;
        while (queue.Count > 0)
        {
            var (t, id) = queue.Dequeue();
            if (t.Kids == null || t.Kids.Count == 0) { first[id] = next; continue; }
            first[id] = next; nkids[id] = (uint)t.Kids.Count;
            foreach (var k in t.Kids)
            {
                uint c = next++;
                parent[c] = id; name[c] = k.Name; size[c] = k.Size; flags[c] = k.Dir ? StorageIndex.DirFlag : 0;
                queue.Enqueue((k, c));
            }
        }

        int m = (int)next;
        return new StorageIndex(root, ScanMethod.ManagedWalk, parent[..m], first[..m], nkids[..m], flags[..m], size[..m], name[..m])
        {
            Elapsed = sw.Elapsed,
        };
    }
}
