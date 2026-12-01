// Explo, MIT License. See LICENSE.
// The query language (tokens split at spaces outside quotes, OR bars joined across spaces, '!' to exclude,
// wildcards matched against the whole name, ext: / file: / folder: / path: / wfn:, the match quality used for
// ranking and the highlight spans) is derived from UltraExplorer (https://github.com/So2K/UltraExplorer),
//   src/UltraExplorer/Services/Search/SearchQuery.cs. Copyright (c) 2026 UltraExplorer contributors, MIT License.
// Explo adds filters it answers from its own index (size:, type:, depth:, regex:), filters it checks on disk
// for the items that pass those (dm: / dc: dates, content:) and sort:.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Explo.Search;

public enum SearchSort { Relevance, Size, Name, Modified }

/// <summary>
/// What was typed into the search box, read once. Plain words must all appear in the name; the rest is
/// Everything-like syntax:
/// <list type="bullet">
/// <item><c>"two words"</c> a phrase; <c>*.jpg</c>, <c>IMG_????</c> wildcards (whole name); <c>a|b</c> either;
///   <c>!word</c> not; a word with <c>\</c> or <c>/</c> is looked for in the whole path</item>
/// <item><c>ext:jpg;png</c>, <c>file:</c>, <c>folder:</c>, <c>path:"C:\Photos\"</c>, <c>wfn:name.txt</c> (whole name)</item>
/// <item><c>size:&gt;10mb</c>, <c>size:1mb..1gb</c>, <c>size:empty|tiny|small|medium|large|huge|gigantic</c></item>
/// <item><c>type:image|video|audio|document|archive|code|binary|3d|other</c></item>
/// <item><c>depth:&lt;=2</c> (1 = directly in the root), <c>regex:^IMG_\d+</c></item>
/// <item><c>dm:today</c>, <c>dm:last7days</c>, <c>dm:&gt;2026-01-01</c>, <c>dm:2026-03</c>; <c>dc:</c> the same for created</item>
/// <item><c>content:"some text"</c> inside files (text, up to 64 MB each)</item>
/// <item><c>sort:size|name|date|relevance</c></item>
/// </list>
/// </summary>
public sealed partial class SearchQuery
{
    static readonly char[] Wildcards = ['*', '?'];
    readonly List<Term> terms = new();
    readonly List<string> errors = new();

    SearchQuery(string text, DateTime now)
    {
        Text = text;
        Now = now;
        Parse();
    }

    public string Text { get; }
    /// <summary>The time "today" and "last 7 days" are measured from.</summary>
    public DateTime Now { get; }
    public bool IsEmpty => terms.Count == 0;
    /// <summary>The words a name is measured against for ranking and highlighting, longest first.</summary>
    public IReadOnlyList<string> Words { get; private set; } = Array.Empty<string>();
    public SearchSort Sort { get; private set; } = SearchSort.Relevance;
    /// <summary>Parts of the text that could not be read (a bad size, date or pattern). They match nothing.</summary>
    public IReadOnlyList<string> Errors => errors;
    /// <summary>Some term needs each candidate's dates from the disk.</summary>
    public bool NeedsDates => terms.Any(t => t.Kind is TermKind.Modified or TermKind.Created) || Sort == SearchSort.Modified;
    /// <summary>Some term reads the files themselves.</summary>
    public bool NeedsContent => terms.Any(t => t.Kind == TermKind.Content);
    /// <summary>What each term does, in words, for the chips under the search box.</summary>
    public IReadOnlyList<string> Describe() => terms.Select(t => (t.Excluded ? "not " : "") + t.Describe()).ToList();

    /// <summary>Every name-contains term that must hold (none excluded): the signature prefilter can use them.</summary>
    public IEnumerable<string> RequiredSubstrings => terms.Where(t => t.Kind == TermKind.Contains && !t.Excluded).Select(t => t.Value);

    public static SearchQuery Parse(string? text, DateTime? now = null) => new((text ?? "").Trim(), now ?? DateTime.Now);

    // ---------- matching ----------

    /// <summary>
    /// The terms the index can answer: name, path, kind, size, type, depth, pattern. Date and content terms
    /// pass here and are checked by <see cref="MatchesOnDisk"/>.
    /// </summary>
    public bool Matches(string name, bool isFolder, ulong size, int depth, Func<string> fullPath)
    {
        if (errors.Count > 0) return false;
        foreach (var t in terms)
        {
            if (t.OnDisk) continue;
            if (t.Matches(name, isFolder, size, depth, fullPath) == t.Excluded) return false;
        }
        return true;
    }

    /// <summary>The date and content terms, for one item that passed <see cref="Matches"/>.</summary>
    public bool MatchesOnDisk(string fullPath, bool isFolder, DiskFacts facts, CancellationToken ct)
    {
        foreach (var t in terms)
        {
            if (!t.OnDisk) continue;
            bool m = t.Kind switch
            {
                TermKind.Modified => facts.Modified is { } d && t.InDates(d),
                TermKind.Created => facts.Created is { } d && t.InDates(d),
                TermKind.Content => !isFolder && ContentSearch.Contains(fullPath, t.Value, facts, ct),
                _ => true,
            };
            if (m == t.Excluded) return false;
        }
        return true;
    }

    /// <summary>
    /// How well a name matches: 0 it is one of the words (with or without its extension), 1 it starts with
    /// one, 2 one starts a word inside it, 3 one is somewhere inside it, 4 none is.
    /// </summary>
    public int Quality(string name)
    {
        int best = 4;
        foreach (var w in Words)
        {
            int q = QualityOf(name, w);
            if (q < best) { best = q; if (best == 0) break; }
        }
        return best;
    }

    internal static int QualityOf(string name, string word)
    {
        if (word.Length == 0) return 4;
        int at = name.IndexOf(word, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return 4;
        if (at == 0)
        {
            if (name.Length == word.Length) return 0;
            int dot = name.LastIndexOf('.');
            return dot == word.Length ? 0 : 1;
        }
        // Anywhere a word can start: after a separator, or where lower case turns to upper (fSpyBlender).
        for (; at >= 0; at = at + 1 < name.Length ? name.IndexOf(word, at + 1, StringComparison.OrdinalIgnoreCase) : -1)
        {
            char before = name[at - 1];
            if (!char.IsLetterOrDigit(before) || char.IsLower(before) && char.IsUpper(name[at])) return 2;
        }
        return 3;
    }

    /// <summary>The parts of a name to highlight: every place a word occurs, merged where they touch.</summary>
    public IReadOnlyList<(int Start, int Length)> Highlights(string name)
    {
        var marks = new bool[name.Length];
        bool any = false;
        foreach (var w in Words)
        {
            if (w.Length == 0) continue;
            for (int at = name.IndexOf(w, StringComparison.OrdinalIgnoreCase); at >= 0;
                 at = at + w.Length < name.Length ? name.IndexOf(w, at + w.Length, StringComparison.OrdinalIgnoreCase) : -1)
            {
                marks.AsSpan(at, w.Length).Fill(true);
                any = true;
            }
        }
        if (!any) return Array.Empty<(int, int)>();
        var spans = new List<(int, int)>();
        for (int i = 0; i < marks.Length;)
        {
            if (!marks[i]) { i++; continue; }
            int s = i;
            while (i < marks.Length && marks[i]) i++;
            spans.Add((s, i - s));
        }
        return spans;
    }

    // ---------- parsing ----------

    void Parse()
    {
        var words = new List<string>();
        foreach (var token in JoinedAtBars(Tokens(Text)))
        {
            var raw = token.Text;
            bool excluded = false;
            while (raw.StartsWith('!')) { excluded = !excluded; raw = raw[1..]; }
            if (raw.Length == 0) continue;

            int colon = raw.IndexOf(':');
            if (colon > 0 && (token.QuoteAt < 0 || token.QuoteAt > colon) && !IsDrivePath(raw))
            {
                var fn = raw[..colon].ToLowerInvariant();
                var arg = raw[(colon + 1)..].Trim('"');
                if (Function(fn, arg, excluded, words)) continue;
            }

            if (!token.Quoted && raw.Contains('|'))
            {
                var alternatives = raw.Split('|', StringSplitOptions.RemoveEmptyEntries);
                if (alternatives.Length == 0) continue;
                terms.Add(new Term(TermKind.AnyOf, raw, excluded) { Alternatives = alternatives });
                if (!excluded) words.AddRange(alternatives.Select(StripWildcards).Where(w => w.Length > 0));
                continue;
            }
            AddPlain(raw, excluded, words, token.Quoted);
        }
        Words = words.Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(w => w.Length).ToArray();
    }

    bool Function(string fn, string arg, bool excluded, List<string> words)
    {
        switch (fn)
        {
            case "ext":
                terms.Add(new Term(TermKind.Extensions, arg, excluded)
                {
                    Alternatives = arg.Split([';', ',', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(e => e.TrimStart('*', '.')).ToArray(),
                });
                return true;
            case "file" or "files":
                terms.Add(new Term(TermKind.FilesOnly, "", excluded));
                if (arg.Length > 0) AddPlain(arg, excluded, words, false);
                return true;
            case "folder" or "folders":
                terms.Add(new Term(TermKind.FoldersOnly, "", excluded));
                if (arg.Length > 0) AddPlain(arg, excluded, words, false);
                return true;
            case "path":
                if (arg.Length > 0) terms.Add(new Term(TermKind.PathContains, Normalize(arg), excluded));
                return true;
            case "wfn" or "wholefilename":
                if (arg.Length > 0) { terms.Add(new Term(TermKind.WholeName, arg, excluded)); if (!excluded) words.Add(arg); }
                return true;
            case "size":
                if (SizeRange(arg) is { } sr) terms.Add(new Term(TermKind.Size, arg, excluded) { Min = sr.min, Max = sr.max });
                else errors.Add($"size:{arg}");
                return true;
            case "type":
                {
                    var cats = arg.Split([';', ',', '|'], StringSplitOptions.RemoveEmptyEntries).Select(CategoryName).ToArray();
                    if (cats.Length == 0 || cats.Any(c => c == null)) { errors.Add($"type:{arg}"); return true; }
                    terms.Add(new Term(TermKind.Type, arg, excluded) { Alternatives = cats! });
                    return true;
                }
            case "depth":
                if (NumberRange(arg) is { } dr) terms.Add(new Term(TermKind.Depth, arg, excluded) { Min = dr.min, Max = dr.max });
                else errors.Add($"depth:{arg}");
                return true;
            case "regex":
                try
                {
                    terms.Add(new Term(TermKind.Regex, arg, excluded)
                    {
                        Pattern = new Regex(arg, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)),
                    });
                }
                catch (ArgumentException) { errors.Add($"regex:{arg}"); }
                return true;
            case "dm" or "datemodified" or "modified":
            case "dc" or "datecreated" or "created":
                {
                    var kind = fn.StartsWith("dm") || fn.StartsWith("datem") || fn == "modified" ? TermKind.Modified : TermKind.Created;
                    if (DateRange(arg, Now) is { } r) terms.Add(new Term(kind, arg, excluded) { From = r.from, To = r.to });
                    else errors.Add($"{fn}:{arg}");
                    return true;
                }
            case "content":
                if (arg.Length > 0) terms.Add(new Term(TermKind.Content, arg, excluded));
                return true;
            case "sort":
                Sort = arg.ToLowerInvariant() switch
                {
                    "size" => SearchSort.Size,
                    "name" => SearchSort.Name,
                    "date" or "modified" or "dm" => SearchSort.Modified,
                    "relevance" or "" => SearchSort.Relevance,
                    _ => Sort,
                };
                if (arg.ToLowerInvariant() is not ("size" or "name" or "date" or "modified" or "dm" or "relevance" or "")) errors.Add($"sort:{arg}");
                return true;
            default:
                return false;   // not a function: "12:30" or "C:x" is searched as text
        }
    }

    void AddPlain(string raw, bool excluded, List<string> words, bool quoted)
    {
        if (raw.Length == 0) return;
        if (raw.Contains('\\') || raw.Contains('/'))
        {
            terms.Add(new Term(TermKind.PathContains, Normalize(raw), excluded));
            if (!excluded && StripWildcards(raw[(raw.LastIndexOfAny(['\\', '/']) + 1)..]) is { Length: > 0 } leaf) words.Add(leaf);
            return;
        }
        if (!quoted && raw.IndexOfAny(Wildcards) >= 0)
        {
            terms.Add(new Term(TermKind.Wildcard, raw, excluded));
            if (!excluded) foreach (var part in raw.Split(Wildcards, StringSplitOptions.RemoveEmptyEntries)) words.Add(part);
            return;
        }
        terms.Add(new Term(TermKind.Contains, raw, excluded));
        if (!excluded) words.Add(raw);
    }

    static string Normalize(string p) => p.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
    static string StripWildcards(string s) => s.Replace("*", "").Replace("?", "");
    static bool IsDrivePath(string s) => s.Length >= 2 && s[1] == ':' && char.IsAsciiLetter(s[0]) && (s.Length == 2 || s[2] is '\\' or '/');

    // ---------- values ----------

    static readonly Dictionary<string, string> Categories = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image"] = "Images", ["images"] = "Images", ["picture"] = "Images", ["pictures"] = "Images", ["photo"] = "Images",
        ["video"] = "Video", ["videos"] = "Video", ["movie"] = "Video",
        ["audio"] = "Audio", ["music"] = "Audio", ["sound"] = "Audio",
        ["document"] = "Documents", ["documents"] = "Documents", ["doc"] = "Documents", ["docs"] = "Documents",
        ["archive"] = "Archives", ["archives"] = "Archives", ["compressed"] = "Archives",
        ["code"] = "Code", ["source"] = "Code",
        ["binary"] = "Binaries", ["binaries"] = "Binaries", ["executable"] = "Binaries", ["exe"] = "Binaries",
        ["3d"] = "3D", ["model"] = "3D", ["models"] = "3D",
        ["other"] = "Other",
    };

    static string? CategoryName(string s) => Categories.TryGetValue(s.Trim(), out var c) ? c : null;

    /// <summary>A byte count with an optional unit (binary: 1 kb = 1024 bytes).</summary>
    internal static ulong? Bytes(string s)
    {
        s = s.Trim().ToLowerInvariant().Replace("_", "");
        int i = 0;
        while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.')) i++;
        if (i == 0 || !double.TryParse(s[..i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return null;
        double mul = s[i..].Trim() switch
        {
            "" or "b" or "bytes" => 1,
            "k" or "kb" or "kib" => 1024d,
            "m" or "mb" or "mib" => 1024d * 1024,
            "g" or "gb" or "gib" => 1024d * 1024 * 1024,
            "t" or "tb" or "tib" => 1024d * 1024 * 1024 * 1024,
            _ => double.NaN,
        };
        if (double.IsNaN(mul)) return null;
        return (ulong)Math.Round(v * mul);
    }

    /// <summary>Everything's size names and comparisons: inclusive bounds.</summary>
    public static (ulong min, ulong max)? SizeRange(string s)
    {
        const ulong K = 1024, M = K * K;
        switch (s.Trim().ToLowerInvariant())
        {
            case "empty": return (0, 0);
            case "tiny": return (0, 10 * K);
            case "small": return (10 * K + 1, 100 * K);
            case "medium": return (100 * K + 1, M);
            case "large": return (M + 1, 16 * M);
            case "huge": return (16 * M + 1, 128 * M);
            case "gigantic": return (128 * M + 1, ulong.MaxValue);
        }
        return Range(s, Bytes);
    }

    internal static (ulong min, ulong max)? NumberRange(string s) =>
        Range(s, v => ulong.TryParse(v.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null);

    static (ulong min, ulong max)? Range(string s, Func<string, ulong?> value)
    {
        s = s.Trim();
        int dots = s.IndexOf("..", StringComparison.Ordinal);
        if (dots >= 0)
        {
            var a = dots == 0 ? 0 : value(s[..dots]);
            var b = dots + 2 >= s.Length ? ulong.MaxValue : value(s[(dots + 2)..]);
            return a is { } lo && b is { } hi && lo <= hi ? (lo, hi) : null;
        }
        if (s.StartsWith(">=")) return value(s[2..]) is { } v1 ? (v1, ulong.MaxValue) : null;
        if (s.StartsWith("<=")) return value(s[2..]) is { } v2 ? (0, v2) : null;
        if (s.StartsWith('>')) return value(s[1..]) is { } v3 && v3 < ulong.MaxValue ? (v3 + 1, ulong.MaxValue) : null;
        if (s.StartsWith('<')) return value(s[1..]) is { } v4 && v4 > 0 ? (0, v4 - 1) : null;
        if (s.StartsWith('=')) s = s[1..];
        return value(s) is { } v5 ? (v5, v5) : null;
    }

    /// <summary>A date range [from, to) for dm: and dc: values, in local time.</summary>
    public static (DateTime from, DateTime to)? DateRange(string s, DateTime now)
    {
        s = s.Trim().ToLowerInvariant();
        var today = now.Date;
        DateTime WeekStart(DateTime d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7));   // Monday
        switch (s)
        {
            case "today": return (today, today.AddDays(1));
            case "yesterday": return (today.AddDays(-1), today);
            case "thisweek": return (WeekStart(today), WeekStart(today).AddDays(7));
            case "lastweek": return (WeekStart(today).AddDays(-7), WeekStart(today));
            case "thismonth": return (new DateTime(today.Year, today.Month, 1), new DateTime(today.Year, today.Month, 1).AddMonths(1));
            case "lastmonth": return (new DateTime(today.Year, today.Month, 1).AddMonths(-1), new DateTime(today.Year, today.Month, 1));
            case "thisyear": return (new DateTime(today.Year, 1, 1), new DateTime(today.Year + 1, 1, 1));
            case "lastyear": return (new DateTime(today.Year - 1, 1, 1), new DateTime(today.Year, 1, 1));
        }
        // last7days, last3hours, last2weeks, last6months, last1year: up to now.
        // older30days, older6months: everything before that moment.
        bool older = s.StartsWith("older", StringComparison.Ordinal);
        var m = LastRegex().Match(older ? "last" + s[5..] : s);
        if (m.Success)
        {
            int n = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            if (n is <= 0 or > 100_000) return null;
            DateTime from = m.Groups[2].Value switch
            {
                "minute" or "minutes" or "min" or "mins" => now.AddMinutes(-n),
                "hour" or "hours" or "h" => now.AddHours(-n),
                "day" or "days" or "d" => now.AddDays(-n),
                "week" or "weeks" or "w" => now.AddDays(-7 * n),
                "month" or "months" => now.AddMonths(-n),
                _ => now.AddYears(-n),
            };
            return older ? (DateTime.MinValue, from) : (from, DateTime.MaxValue);
        }
        int dots = s.IndexOf("..", StringComparison.Ordinal);
        if (dots >= 0)
        {
            var a = dots == 0 ? (DateTime.MinValue, DateTime.MinValue) : Day(s[..dots]);
            var b = dots + 2 >= s.Length ? (DateTime.MaxValue, DateTime.MaxValue) : Day(s[(dots + 2)..]);
            return a is { } lo && b is { } hi && lo.Item1 < hi.Item2 ? (lo.Item1, hi.Item2) : null;
        }
        if (s.StartsWith(">=")) return Day(s[2..]) is { } d1 ? (d1.from, DateTime.MaxValue) : null;
        if (s.StartsWith("<=")) return Day(s[2..]) is { } d2 ? (DateTime.MinValue, d2.to) : null;
        if (s.StartsWith('>')) return Day(s[1..]) is { } d3 ? (d3.to, DateTime.MaxValue) : null;
        if (s.StartsWith('<')) return Day(s[1..]) is { } d4 ? (DateTime.MinValue, d4.from) : null;
        return Day(s.TrimStart('='));
    }

    /// <summary>A year, a month or a day written as 2026, 2026-03 or 2026-03-14: the span it covers.</summary>
    static (DateTime from, DateTime to)? Day(string s)
    {
        s = s.Trim();
        string[] dayFormats = ["yyyy-MM-dd", "yyyy-M-d", "yyyy/MM/dd", "yyyy.MM.dd", "dd.MM.yyyy", "d.M.yyyy"];
        if (DateTime.TryParseExact(s, dayFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return (d.Date, d.Date.AddDays(1));
        if (DateTime.TryParseExact(s, ["yyyy-MM", "yyyy-M", "yyyy/MM"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var mo)) return (mo, mo.AddMonths(1));
        if (s.Length == 4 && int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var y) && y is >= 1601 and <= 9998) return (new DateTime(y, 1, 1), new DateTime(y + 1, 1, 1));
        return null;
    }

    [GeneratedRegex(@"^(?:last|past)(\d+)(minutes?|mins?|hours?|h|days?|d|weeks?|w|months?|years?|y)$")]
    private static partial Regex LastRegex();

    // ---------- tokens ----------

    /// <summary>The text split at spaces outside quotes; a quoted run keeps its spaces and loses its quotes.</summary>
    static IEnumerable<(string Text, bool Quoted, int QuoteAt)> Tokens(string text)
    {
        var b = new StringBuilder();
        int quoteAt = -1;
        bool inQuotes = false;
        foreach (char c in text)
        {
            if (c == '"') { inQuotes = !inQuotes; if (quoteAt < 0) quoteAt = b.Length; continue; }
            if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (b.Length > 0) yield return (b.ToString(), quoteAt >= 0, quoteAt);
                b.Clear(); quoteAt = -1;
                continue;
            }
            b.Append(c);
        }
        if (b.Length > 0) yield return (b.ToString(), quoteAt >= 0, quoteAt);
    }

    /// <summary><c>a | b</c>, <c>a |b</c> and <c>a| b</c> are all <c>a|b</c>: an OR binds tighter than the space.</summary>
    static IEnumerable<(string Text, bool Quoted, int QuoteAt)> JoinedAtBars(IEnumerable<(string Text, bool Quoted, int QuoteAt)> tokens)
    {
        (string Text, bool Quoted, int QuoteAt)? pending = null;
        foreach (var t in tokens)
        {
            if (pending is { } left && !left.Quoted && !t.Quoted && (left.Text.EndsWith('|') || t.Text.StartsWith('|')))
            {
                pending = (left.Text + t.Text, false, -1);
                continue;
            }
            if (pending is { } done) yield return done;
            pending = t;
        }
        if (pending is { } last) yield return last;
    }

    // ---------- terms ----------

    enum TermKind { Contains, Wildcard, WholeName, PathContains, Extensions, FilesOnly, FoldersOnly, AnyOf, Size, Type, Depth, Regex, Modified, Created, Content }

    sealed class Term(TermKind kind, string value, bool excluded)
    {
        public TermKind Kind => kind;
        public string Value => value;
        public bool Excluded => excluded;
        public string[] Alternatives = [];
        public ulong Min, Max;
        public DateTime From, To;
        public Regex? Pattern;
        public bool OnDisk => kind is TermKind.Modified or TermKind.Created or TermKind.Content;

        public bool InDates(DateTime d) => d >= From && d < To;

        public bool Matches(string name, bool isFolder, ulong size, int depth, Func<string> fullPath) => kind switch
        {
            TermKind.Contains => name.Contains(value, StringComparison.OrdinalIgnoreCase),
            TermKind.Wildcard => WildcardMatches(name, value),
            TermKind.WholeName => name.Equals(value, StringComparison.OrdinalIgnoreCase),
            TermKind.PathContains => fullPath().Contains(value, StringComparison.OrdinalIgnoreCase),
            TermKind.Extensions => !isFolder && HasExtension(name),
            TermKind.FilesOnly => !isFolder,
            TermKind.FoldersOnly => isFolder,
            TermKind.AnyOf => Alternatives.Any(a => a.IndexOfAny(Wildcards) >= 0 ? WildcardMatches(name, a) : name.Contains(a, StringComparison.OrdinalIgnoreCase)),
            TermKind.Size => size >= Min && size <= Max,
            TermKind.Type => !isFolder && Alternatives.Contains(Explo.Analytics.TypeStats.CategoryOf(name)),
            TermKind.Depth => (ulong)depth >= Min && (ulong)depth <= Max,
            TermKind.Regex => SafeRegex(name),
            _ => true,
        };

        bool SafeRegex(string name)
        {
            try { return Pattern!.IsMatch(name); }
            catch (RegexMatchTimeoutException) { return false; }
        }

        bool HasExtension(string name)
        {
            int dot = name.LastIndexOf('.');
            if (dot < 0) return false;
            var ext = name.AsSpan(dot + 1);
            foreach (var w in Alternatives) if (ext.Equals(w, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public string Describe() => kind switch
        {
            TermKind.Contains => $"name has “{value}”",
            TermKind.Wildcard => $"name is {value}",
            TermKind.WholeName => $"name is exactly “{value}”",
            TermKind.PathContains => $"path has “{value}”",
            TermKind.Extensions => "." + string.Join(" .", Alternatives),
            TermKind.FilesOnly => "files",
            TermKind.FoldersOnly => "folders",
            TermKind.AnyOf => string.Join(" or ", Alternatives.Select(a => $"“{a}”")),
            TermKind.Size => Min == Max ? $"size {Human(Min)}" : Max == ulong.MaxValue ? $"size ≥ {Human(Min)}" : Min == 0 ? $"size ≤ {Human(Max)}" : $"size {Human(Min)}–{Human(Max)}",
            TermKind.Type => string.Join(" or ", Alternatives).ToLowerInvariant(),
            TermKind.Depth => Min == Max ? $"depth {Min}" : Max == ulong.MaxValue ? $"depth ≥ {Min}" : $"depth {Min}–{Max}",
            TermKind.Regex => $"name matches /{value}/",
            TermKind.Modified => $"modified {value}",
            TermKind.Created => $"created {value}",
            TermKind.Content => $"contains “{value}”",
            _ => value,
        };

        static string Human(ulong b) => b < 1024 ? $"{b} B" : b < 1 << 20 ? $"{b / 1024.0:0.#} KB" : b < 1UL << 30 ? $"{b / 1048576.0:0.#} MB" : $"{b / 1073741824.0:0.##} GB";
    }

    /// <summary>A name against a pattern of <c>*</c> and <c>?</c>, the whole name, ignoring case.</summary>
    public static bool WildcardMatches(ReadOnlySpan<char> name, ReadOnlySpan<char> pattern)
    {
        int n = 0, p = 0, star = -1, mark = 0;
        while (n < name.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(name[n]))) { n++; p++; }
            else if (p < pattern.Length && pattern[p] == '*') { star = p++; mark = n; }
            else if (star >= 0) { p = star + 1; n = ++mark; }
            else return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }
}

/// <summary>What the disk says about one item, read once per search and shared by its terms.</summary>
public sealed class DiskFacts
{
    public DateTime? Modified, Created;
    /// <summary>Set when content search skipped the file (too large, binary, unreadable).</summary>
    public string? Skipped;
}

/// <summary>Looks for text inside files: UTF-8, UTF-16 (by byte-order mark) or the local code page, case-insensitive.</summary>
public static class ContentSearch
{
    public const long MaxBytes = 64L << 20;

    public static bool Contains(string path, string text, DiskFacts facts, CancellationToken ct)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
            if (fs.Length > MaxBytes) { facts.Skipped = "larger than 64 MB"; return false; }
            // Binary files (a zero byte early on, without a UTF-16 mark) are not read as text.
            var head = new byte[Math.Min(4096, (int)fs.Length)];
            int got = fs.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            bool utf16 = got >= 2 && (head[0] == 0xFF && head[1] == 0xFE || head[0] == 0xFE && head[1] == 0xFF);
            if (!utf16 && Array.IndexOf(head, (byte)0, 0, got) >= 0) { facts.Skipped = "binary"; return false; }
            fs.Position = 0;
            using var r = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, 1 << 16);
            var buf = new char[1 << 16];
            int keep = Math.Max(0, text.Length - 1);
            var window = new char[buf.Length + keep];
            int carried = 0, n;
            while ((n = r.Read(buf, 0, buf.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                Array.Copy(buf, 0, window, carried, n);
                int len = carried + n;
                if (window.AsSpan(0, len).IndexOf(text.AsSpan(), StringComparison.OrdinalIgnoreCase) >= 0) return true;
                // The end of this block may hold the start of a match that the next block finishes.
                carried = Math.Min(keep, len);
                Array.Copy(window, len - carried, window, 0, carried);
            }
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            facts.Skipped = "unreadable";
            return false;
        }
    }
}
