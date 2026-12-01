// Explo, MIT License. See LICENSE.
namespace Explo.UI;

/// <summary>One thing the command palette can do: what it is called, where it belongs, its key, and when it applies.</summary>
public sealed class Command
{
    /// <summary>Stable id, kept in the recent list ("view.map", "tab.3f2…").</summary>
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string Group { get; init; } = "";
    public string Shortcut { get; init; } = "";
    /// <summary>Other words it should be found by ("delete" for "Move to Recycle Bin").</summary>
    public string Keywords { get; init; } = "";
    public required Action Run { get; init; }
    /// <summary>False: listed greyed out (a selection is needed, nothing to paste…).</summary>
    public bool Enabled { get; init; } = true;
}

/// <summary>
/// Fuzzy matching for the palette: every query character must appear in order. Matches at the start, at word
/// starts and in runs score higher; gaps cost a little. Space-separated words match independently.
/// </summary>
public static class Fuzzy
{
    /// <summary>The score of <paramref name="text"/> for <paramref name="query"/>, or null when it doesn't match.
    /// <paramref name="hits"/> receives the matched character positions.</summary>
    public static int? Score(string query, string text, List<int>? hits = null)
    {
        hits?.Clear();
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return 0;
        int total = 0;
        var mine = new List<int>();
        foreach (var w in words)
        {
            if (Word(w, text, mine) is not int s) { hits?.Clear(); return null; }
            total += s;
            hits?.AddRange(mine);
        }
        if (hits != null) { hits.Sort(); var d = hits.Distinct().ToList(); hits.Clear(); hits.AddRange(d); }
        return total;
    }

    static bool WordStart(string t, int i) => i == 0 || !char.IsLetterOrDigit(t[i - 1]) || (char.IsUpper(t[i]) && char.IsLower(t[i - 1]));

    /// <summary>Best placement of one word: from each occurrence of its first letter, a run that prefers word
    /// starts and adjacent letters, and an earliest-letter run as the fallback that always fits when anything does.</summary>
    static int? Word(string w, string t, List<int> hits)
    {
        hits.Clear();
        int? best = null;
        var tmp = new List<int>();
        for (int start = 0; start < t.Length; start++)
        {
            if (char.ToLowerInvariant(t[start]) != char.ToLowerInvariant(w[0])) continue;
            foreach (bool prefer in new[] { true, false })
            {
                if (Place(w, t, start, prefer, tmp) is int score && (best == null || score > best)) { best = score; hits.Clear(); hits.AddRange(tmp); }
            }
        }
        if (best is int b) return b - t.Length / 16;   // shorter titles win ties
        return null;
    }

    static int? Place(string w, string t, int start, bool prefer, List<int> at)
    {
        at.Clear();
        int score = 0, ti = start, prev = -2;
        for (int k = 0; k < w.Length; k++)
        {
            char lc = char.ToLowerInvariant(w[k]);
            int pick = -1;
            for (int j = ti; j < t.Length; j++)
            {
                if (char.ToLowerInvariant(t[j]) != lc) continue;
                if (pick < 0) pick = j;
                if (!prefer || j == prev + 1) { pick = j; break; }
                if (WordStart(t, j)) { pick = j; break; }
            }
            if (pick < 0 || (k == 0 && pick != start)) return null;
            score += 1;
            if (pick == prev + 1) score += 6;
            if (WordStart(t, pick)) score += 8;
            if (pick == 0) score += 10;
            if (prev >= 0) score -= Math.Min(4, pick - prev - 1);
            at.Add(pick);
            prev = pick; ti = pick + 1;
        }
        return score;
    }
}
