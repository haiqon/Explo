// Explo, MIT License. See LICENSE.
// The signature prefilter follows WarpTree's search (https://github.com/So2K/WarpTree, src/search.cpp):
//   a 64-bit mask of characters and character pairs per name rejects most names with one AND.
//   Copyright (c) 2026 So2K, MIT License.

using Explo.StorageEngine;

namespace Explo.Search;

/// <summary>
/// Name search over a <see cref="StorageIndex"/>. Query: space-separated words, all must appear in the name
/// (case-insensitive); a word like <c>*.ext</c> matches the extension. Results come sorted by size.
/// </summary>
public sealed class NameSearch
{
    readonly StorageIndex ix;
    readonly ulong[] sig;

    public NameSearch(StorageIndex index)
    {
        ix = index;
        sig = new ulong[index.Count];
        Parallel.For(0, index.Count, i => sig[i] = Signature(index.Name[i]));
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

    public IReadOnlyList<uint> Find(string query, int max = 500, CancellationToken ct = default)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return Array.Empty<uint>();
        var exts = words.Where(w => w.StartsWith("*.")).Select(w => w[1..]).ToArray();
        var plain = words.Where(w => !w.StartsWith("*.")).ToArray();
        ulong need = 0;
        foreach (var w in plain) need |= Signature(w);

        var hits = new System.Collections.Concurrent.ConcurrentBag<uint>();
        Parallel.For(1, ix.Count, new ParallelOptions { CancellationToken = ct }, i =>
        {
            if ((sig[i] & need) != need) return;
            string n = ix.Name[i];
            foreach (var w in plain) if (n.IndexOf(w, StringComparison.OrdinalIgnoreCase) < 0) return;
            foreach (var e in exts) if (!n.EndsWith(e, StringComparison.OrdinalIgnoreCase)) return;
            hits.Add((uint)i);
        });
        return hits.OrderByDescending(i => ix.Size[i]).Take(max).ToArray();
    }
}
