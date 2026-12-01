// Explo, MIT License. See LICENSE.
// The flat CSR layout follows WarpTree's index (https://github.com/So2K/WarpTree, src/model.h):
//   one array per field, children of a folder contiguous, folder sizes summed bottom-up.
//   Copyright (c) 2026 So2K, MIT License.

namespace Explo.StorageEngine;

public enum ScanMethod { None = 0, Mft = 1, Walk = 2, ManagedWalk = 3 }

/// <summary>
/// Immutable index of one scanned tree. Node 0 is the root. Children of node i are
/// FirstChild[i] .. FirstChild[i] + ChildCount[i] - 1, sorted by size descending.
/// </summary>
public sealed class StorageIndex
{
    public const uint NoParent = uint.MaxValue;
    public const uint DirFlag = 1;

    public required string RootPath { get; init; }
    public required ScanMethod Method { get; init; }
    public required uint[] Parent { get; init; }
    public required uint[] FirstChild { get; init; }
    public required uint[] ChildCount { get; init; }
    public required uint[] Flags { get; init; }
    public required ulong[] Size { get; init; }
    public required string[] Name { get; init; }
    public TimeSpan Elapsed { get; init; }

    public int Count => Parent.Length;
    public bool IsDir(uint id) => (Flags[id] & DirFlag) != 0;

    public IEnumerable<uint> ChildIds(uint id)
    {
        uint f = FirstChild[id], n = ChildCount[id];
        for (uint i = 0; i < n; i++) yield return f + i;
    }

    public string PathOf(uint id)
    {
        if (id == 0) return RootPath;
        var parts = new Stack<string>();
        for (uint i = id; i != 0 && i != NoParent; i = Parent[i]) parts.Push(Name[i]);
        return System.IO.Path.Combine(RootPath, System.IO.Path.Combine(parts.ToArray()));
    }

    public int FileCount { get { int n = 0; for (int i = 0; i < Flags.Length; i++) if ((Flags[i] & DirFlag) == 0) n++; return n; } }
}

/// <summary>A scanner that produces a <see cref="StorageIndex"/>. Platform backends implement this.</summary>
public interface IScanBackend
{
    string Name { get; }
    /// <summary>True when this backend can scan the given path on this machine right now.</summary>
    bool CanScan(string root);
    StorageIndex Scan(string root, IProgress<long>? progress, CancellationToken ct);
}
