// Explo, MIT License. See LICENSE.
using Explo.Core;
using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Explo.FileSystem;

/// <summary>Tells when two paths are the same file on disk (hard links), so they are not offered as duplicates.</summary>
public interface IFileIdentity
{
    /// <summary>A key unique to the file's data on its volume, or null when it can't be told.</summary>
    string? IdOf(string path);
}

/// <summary>A file the finder was asked to look at. <see cref="Key"/> is the caller's own id for it.</summary>
public readonly record struct DuplicateCandidate(uint Key, string Path, long Size);

/// <summary>One file of a group, with what it looked like when it was read (checked again before it is removed).</summary>
public sealed record DuplicateFile(uint Key, string Path, long Size, DateTime ModifiedUtc);

/// <summary>Files with the same size and the same SHA-256 of their whole contents.</summary>
public sealed record DuplicateGroup(long Size, string Hash, IReadOnlyList<DuplicateFile> Files)
{
    /// <summary>What keeping one copy would free.</summary>
    public long Reclaimable => Size * (Files.Count - 1);
}

public sealed class DuplicateReport
{
    public IReadOnlyList<DuplicateGroup> Groups { get; init; } = Array.Empty<DuplicateGroup>();
    public int FilesLooked { get; init; }
    public long BytesHashed { get; init; }
    /// <summary>Online-only cloud files: reading them would download them, so they were left out.</summary>
    public int CloudSkipped { get; init; }
    /// <summary>Files that could not be read (locked, no access, gone).</summary>
    public int Unreadable { get; init; }
    /// <summary>Extra names of a file already counted (hard links): the same data, not a copy.</summary>
    public int HardLinks { get; init; }
    public long Reclaimable => Groups.Sum(g => g.Reclaimable);
}

/// <summary>Progress of a search for duplicates: what it is doing, and how far (bytes).</summary>
public readonly record struct DuplicateProgress(string Phase, long Done, long Total)
{
    /// <summary><see cref="Phase"/> in the interface language (Phase stays English); no phase yet is "Grouping by size".</summary>
    public string PhaseText => Phase switch
    {
        null => L.T("Grouping by size"),
        "Grouping by size" => L.T("Grouping by size"),
        "Comparing beginnings and ends" => L.T("Comparing beginnings and ends"),
        "Comparing whole files" => L.T("Comparing whole files"),
        _ => Phase,
    };
}

/// <summary>
/// Finds files with identical contents in three passes, each only over what the last one left: equal sizes,
/// then a SHA-256 of the first and last 16 KB, then a SHA-256 of the whole file. Never reads an online-only
/// cloud file; counts hard links to one file once.
/// </summary>
public static class DuplicateFinder
{
    const int Edge = 16 * 1024;
    // FILE_ATTRIBUTE_OFFLINE, RECALL_ON_OPEN, RECALL_ON_DATA_ACCESS: placeholders that download on read.
    const FileAttributes CloudOnly = (FileAttributes)0x1000 | (FileAttributes)0x40000 | (FileAttributes)0x400000;

    public static DuplicateReport Find(IEnumerable<DuplicateCandidate> candidates, long minSize, IFileIdentity? identity,
                                       IProgress<DuplicateProgress>? progress, CancellationToken ct)
    {
        // 1. Equal sizes (from the index: no disk access).
        var bySize = candidates.Where(c => c.Size >= Math.Max(1, minSize)).GroupBy(c => c.Size).Where(g => g.Count() > 1).ToList();
        int looked = bySize.Sum(g => g.Count());
        int cloud = 0, unreadable = 0, links = 0;
        long hashed = 0;

        // Drop placeholders and second names of one file.
        var stage1 = new List<List<DuplicateFile>>();
        foreach (var g in bySize)
        {
            ct.ThrowIfCancellationRequested();
            var seen = new HashSet<string>();
            var files = new List<DuplicateFile>();
            foreach (var c in g)
            {
                try
                {
                    var fi = new FileInfo(c.Path);
                    if (!fi.Exists || fi.Length != c.Size) { unreadable++; continue; }
                    if ((fi.Attributes & CloudOnly) != 0) { cloud++; continue; }
                    if (identity?.IdOf(c.Path) is { } id && !seen.Add(id)) { links++; continue; }
                    files.Add(new DuplicateFile(c.Key, c.Path, c.Size, fi.LastWriteTimeUtc));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { unreadable++; }
            }
            if (files.Count > 1) stage1.Add(files);
        }

        // 2. The first and last 16 KB.
        long total2 = stage1.Sum(g => g.Count * Math.Min(g[0].Size, 2L * Edge));
        long done2 = 0;
        var stage2 = new ConcurrentBag<(List<DuplicateFile> files, bool whole, string hash)>();
        var po = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 2, 8) };
        Parallel.ForEach(stage1, po, group =>
        {
            bool whole = group[0].Size <= 2L * Edge;   // the edges are the whole file
            var keyed = new List<(string hash, DuplicateFile f)>();
            foreach (var f in group)
            {
                var h = HashEdges(f.Path, f.Size, ct);
                long n = Math.Min(f.Size, 2L * Edge);
                progress?.Report(new DuplicateProgress("Comparing beginnings and ends", Interlocked.Add(ref done2, n), total2));
                if (h == null) { Interlocked.Increment(ref unreadable); continue; }
                Interlocked.Add(ref hashed, n);
                keyed.Add((h, f));
            }
            foreach (var same in keyed.GroupBy(k => k.hash).Where(s => s.Count() > 1))
                stage2.Add((same.Select(s => s.f).ToList(), whole, same.Key));
        });

        // 3. Whole contents, for groups the edges did not settle.
        var result = new ConcurrentBag<DuplicateGroup>();
        long total3 = stage2.Where(s => !s.whole).Sum(s => s.files.Count * s.files[0].Size);
        long done3 = 0;
        Parallel.ForEach(stage2.OrderByDescending(s => s.files[0].Size), po, s =>
        {
            if (s.whole)
            {
                result.Add(new DuplicateGroup(s.files[0].Size, s.hash, Ordered(s.files)));
                return;
            }
            var keyed = new List<(string hash, DuplicateFile f)>();
            foreach (var f in s.files)
            {
                var h = HashAll(f.Path, ct, n => progress?.Report(new DuplicateProgress("Comparing whole files", Interlocked.Add(ref done3, n), total3)));
                if (h == null) { Interlocked.Increment(ref unreadable); continue; }
                Interlocked.Add(ref hashed, f.Size);
                keyed.Add((h, f));
            }
            foreach (var same in keyed.GroupBy(k => k.hash).Where(g => g.Count() > 1))
                result.Add(new DuplicateGroup(s.files[0].Size, same.Key, Ordered(same.Select(x => x.f))));
        });

        return new DuplicateReport
        {
            Groups = result.OrderByDescending(g => g.Reclaimable).ThenBy(g => g.Files[0].Path, StringComparer.OrdinalIgnoreCase).ToList(),
            FilesLooked = looked, BytesHashed = hashed, CloudSkipped = cloud, Unreadable = unreadable, HardLinks = links,
        };
    }

    static List<DuplicateFile> Ordered(IEnumerable<DuplicateFile> files) =>
        files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();

    static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);

    static string? HashEdges(string path, long size, CancellationToken ct)
    {
        try
        {
            using var fs = Open(path);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[Edge];
            int n = fs.ReadAtLeast(buf, (int)Math.Min(Edge, size), throwOnEndOfStream: false);
            sha.AppendData(buf, 0, n);
            if (size > Edge)
            {
                long tailStart = Math.Max(Edge, size - Edge);
                fs.Position = tailStart;
                n = fs.ReadAtLeast(buf, (int)(size - tailStart), throwOnEndOfStream: false);
                sha.AppendData(buf, 0, n);
            }
            ct.ThrowIfCancellationRequested();
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    static string? HashAll(string path, CancellationToken ct, Action<long> read)
    {
        try
        {
            using var fs = Open(path);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[1 << 20];
            int n;
            while ((n = fs.Read(buf, 0, buf.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                sha.AppendData(buf, 0, n);
                read(n);
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Whether a file still is what was read: same size and modified time.</summary>
    public static bool Unchanged(DuplicateFile f)
    {
        try { var fi = new FileInfo(f.Path); return fi.Exists && fi.Length == f.Size && fi.LastWriteTimeUtc == f.ModifiedUtc; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
