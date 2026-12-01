// Explo, MIT License. See LICENSE.
// The signature prefilter follows WarpTree's search (https://github.com/So2K/WarpTree, src/search.cpp):
//   a 64-bit mask of characters and character pairs per name rejects most names with one AND.
//   Copyright (c) 2026 So2K, MIT License.
// The result order (here, then below, then elsewhere; noisy places such as node_modules after the rest; then
// match quality, nearness, folders first, depth and name) follows UltraExplorer
//   (https://github.com/So2K/UltraExplorer), src/UltraExplorer/Services/Search/SearchRanking.cs.
//   Copyright (c) 2026 UltraExplorer contributors, MIT License.

using System.Collections.Concurrent;
using Explo.StorageEngine;

namespace Explo.Search;

/// <summary>The outcome of one search.</summary>
public sealed class SearchResult
{
    /// <summary>Every match, best first.</summary>
    public IReadOnlyList<uint> Hits { get; init; } = Array.Empty<uint>();
    /// <summary>How the order was made, and anything the search could not do (shown under the results).</summary>
    public string? Note { get; init; }
    /// <summary>Items whose dates or contents were checked on disk.</summary>
    public int CheckedOnDisk { get; init; }
    /// <summary>Files content search could not read as text (too large, binary, unreadable).</summary>
    public int SkippedFiles { get; init; }
}

/// <summary>
/// Search over a <see cref="StorageIndex"/> with <see cref="SearchQuery"/>'s language: names, paths, sizes, types
/// and depth straight from the index; dates and contents from the disk for what passes those. Safe to call from
/// any thread: it reads the index under its read lock and keeps name signatures current as the index changes.
/// </summary>
public sealed class NameSearch
{
    readonly StorageIndex ix;
    ulong[] sig = Array.Empty<ulong>();
    string[] signedName = Array.Empty<string>();
    readonly object gate = new();

    /// <summary>Above this many matches, results are ordered by size only (ranking each would take too long).</summary>
    public const int RankLimit = 200_000;

    public NameSearch(StorageIndex index)
    {
        ix = index;
        using (ix.ReadLock()) Refresh();
    }

    /// <summary>Signs new nodes and re-signs renamed ones. Caller holds the read lock.</summary>
    void Refresh()
    {
        lock (gate)
        {
            int n = ix.Count;
            if (sig.Length < n)
            {
                Array.Resize(ref sig, Math.Max(n, sig.Length * 5 / 4));
                Array.Resize(ref signedName, sig.Length);
            }
            var s = sig; var names = signedName;
            Parallel.For(0, n, i =>
            {
                string name = ix.Name[i];
                if (!ReferenceEquals(names[i], name)) { s[i] = Signature(name); names[i] = name; }
            });
        }
    }

    static int Bucket(char c) => char.ToLowerInvariant(c) % 37;

    /// <summary>Bits 0..36 mark characters, 37..63 mark adjacent pairs (hashed).</summary>
    public static ulong Signature(string s)
    {
        ulong m = 0;
        for (int i = 0; i < s.Length; i++)
        {
            m |= 1UL << Bucket(s[i]);
            if (i > 0) m |= 1UL << (37 + (Bucket(s[i - 1]) * 31 + Bucket(s[i])) % 27);
        }
        return m;
    }

    /// <summary>The ids matching <paramref name="query"/>, best first, at most <paramref name="max"/>.</summary>
    public IReadOnlyList<uint> Find(string query, int max = 500, CancellationToken ct = default) =>
        Search(SearchQuery.Parse(query), 0, ct).Hits.Take(max).ToArray();

    /// <param name="here">The folder searched from: what is in it ranks first, then what is below it.</param>
    /// <param name="progress">Items checked on disk so far, and how many there are to check.</param>
    public SearchResult Search(SearchQuery q, uint here, CancellationToken ct = default, Action<int, int>? progress = null)
    {
        if (q.Errors.Count > 0) return new SearchResult { Note = "Not understood: " + string.Join(", ", q.Errors) };
        if (q.IsEmpty) return new SearchResult();
        ulong need = 0;
        foreach (var w in q.RequiredSubstrings) need |= Signature(w);

        List<uint> found;
        string root;
        bool archive;
        using (ix.ReadLock())
        {
            Refresh();
            var s = sig;
            root = ix.RootPath;
            archive = ix.Method == ScanMethod.Archive;
            var hits = new ConcurrentBag<uint>();
            Parallel.For(1, ix.Count, new ParallelOptions { CancellationToken = ct }, i =>
            {
                if ((s[i] & need) != need) return;
                uint flags = ix.Flags[i];
                if ((flags & StorageIndex.DeadFlag) != 0) return;
                uint id = (uint)i;
                if (q.Matches(ix.Name[i], (flags & StorageIndex.DirFlag) != 0, ix.Size[i], Depth(id), () => ix.PathOf(id))) hits.Add(id);
            });
            found = hits.ToList();
        }

        // Dates and contents: only for what the index let through, in parallel, cancellable.
        int checkedOnDisk = 0, skipped = 0;
        var facts = new ConcurrentDictionary<uint, DiskFacts>();
        if ((q.NeedsDates || q.NeedsContent) && !archive && found.Count > 0)
        {
            string[] paths; bool[] dirs;
            using (ix.ReadLock()) { paths = found.Select(ix.PathOf).ToArray(); dirs = found.Select(ix.IsDir).ToArray(); }
            var keep = new bool[found.Count];
            int done = 0;
            Parallel.For(0, found.Count, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount / 2) }, i =>
            {
                var f = new DiskFacts();
                if (q.NeedsDates)
                {
                    try
                    {
                        FileSystemInfo fi = dirs[i] ? new DirectoryInfo(paths[i]) : new FileInfo(paths[i]);
                        if (fi.Exists) { f.Modified = fi.LastWriteTime; f.Created = fi.CreationTime; }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
                keep[i] = q.MatchesOnDisk(paths[i], dirs[i], f, ct);
                if (f.Skipped != null) Interlocked.Increment(ref skipped);
                facts[found[i]] = f;
                int d = Interlocked.Increment(ref done);
                if ((d & 255) == 0) progress?.Invoke(d, found.Count);
            });
            checkedOnDisk = found.Count;
            found = found.Where((_, i) => keep[i]).ToList();
        }
        else if ((q.NeedsDates || q.NeedsContent) && archive)
        {
            return new SearchResult { Note = "Dates and contents can't be searched inside an archive: extract it first." };
        }
        ct.ThrowIfCancellationRequested();

        string note;
        using (ix.ReadLock())
        {
            switch (q.Sort)
            {
                case SearchSort.Size:
                    found.Sort((a, b) => ix.Size[b].CompareTo(ix.Size[a]));
                    note = "largest first";
                    break;
                case SearchSort.Name:
                    found.Sort((a, b) => string.Compare(ix.Name[a], ix.Name[b], StringComparison.OrdinalIgnoreCase));
                    note = "by name";
                    break;
                case SearchSort.Modified:
                    found.Sort((a, b) => (facts.TryGetValue(b, out var fb) ? fb.Modified : null).GetValueOrDefault().CompareTo(
                                         (facts.TryGetValue(a, out var fa) ? fa.Modified : null).GetValueOrDefault()));
                    note = "newest first";
                    break;
                default:
                    if (found.Count > RankLimit)
                    {
                        found.Sort((a, b) => ix.Size[b].CompareTo(ix.Size[a]));
                        note = $"more than {RankLimit:N0} matches: largest first";
                    }
                    else { Rank(found, q, here); note = "best matches first"; }
                    break;
            }
        }
        if (skipped > 0) note += $" · {skipped:N0} files not read (binary, over 64 MB or locked)";
        return new SearchResult { Hits = found, Note = note, CheckedOnDisk = checkedOnDisk, SkippedFiles = skipped };
    }

    int Depth(uint id)
    {
        int d = 0;
        for (uint i = id; i != 0 && i != StorageIndex.NoParent; i = ix.Parent[(int)i]) d++;
        return d;
    }

    // ---------- ranking ----------

    /// <summary>Folder names whose contents sink below the rest: not hidden, since sometimes that is what is wanted.</summary>
    static readonly HashSet<string> Noisy = new(StringComparer.OrdinalIgnoreCase)
    {
        "$Recycle.Bin", "System Volume Information", "WinSxS", "servicing", "Installer", "SoftwareDistribution", "assembly",
        "Microsoft.NET", "node_modules", ".git", "__pycache__", "site-packages", "packages", "AppData", "obj", ".cache", ".vs",
    };

    /// <summary>Caller holds the read lock.</summary>
    void Rank(List<uint> hits, SearchQuery q, uint here)
    {
        if (!ix.IsAlive(here) || !ix.IsDir(here)) here = 0;
        var hereChain = new HashSet<uint>();
        for (uint i = here; i != StorageIndex.NoParent; i = ix.Parent[(int)i]) hereChain.Add(i);
        var noisyFolder = new Dictionary<uint, bool>();
        bool IsNoisy(uint folder)
        {
            if (folder == 0 || folder == StorageIndex.NoParent) return false;
            if (noisyFolder.TryGetValue(folder, out var v)) return v;
            v = Noisy.Contains(ix.Name[(int)folder]) || IsNoisy(ix.Parent[(int)folder]);
            noisyFolder[folder] = v;
            return v;
        }
        var keys = new Dictionary<uint, (int place, int noise, int quality, int near, int folder, int depth)>(hits.Count);
        foreach (var id in hits)
        {
            uint parent = ix.Parent[(int)id];
            int place = parent == here ? 0 : ix.IsAncestor(here, id) ? 1 : 2;
            int depth = 0, near = 0;
            for (uint i = id; i != 0 && i != StorageIndex.NoParent; i = ix.Parent[(int)i])
            {
                depth++;
                if (near == 0 && hereChain.Contains(ix.Parent[(int)i])) near = -Depth(ix.Parent[(int)i]) - 1;
            }
            keys[id] = (place, IsNoisy(parent) ? 1 : 0, q.Quality(ix.Name[(int)id]), place == 2 ? near : 0, ix.IsDir(id) ? 0 : 1, depth);
        }
        hits.Sort((a, b) =>
        {
            var x = keys[a]; var y = keys[b];
            int c = x.place.CompareTo(y.place); if (c != 0) return c;
            c = x.noise.CompareTo(y.noise); if (c != 0) return c;
            c = x.quality.CompareTo(y.quality); if (c != 0) return c;
            c = x.near.CompareTo(y.near); if (c != 0) return c;
            c = x.folder.CompareTo(y.folder); if (c != 0) return c;
            c = x.depth.CompareTo(y.depth); if (c != 0) return c;
            c = string.Compare(ix.Name[(int)a], ix.Name[(int)b], StringComparison.OrdinalIgnoreCase);
            return c != 0 ? c : a.CompareTo(b);
        });
    }
}
