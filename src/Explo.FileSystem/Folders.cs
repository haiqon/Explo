// Explo, MIT License. See LICENSE.
using System.Runtime.CompilerServices;

namespace Explo.FileSystem;

// The model under the Explorer-style file view (Files mode): one folder listed at a time, streamed in batches,
// with the history, address parsing, sorting and grouping Windows Explorer has. Nothing here draws or touches
// Windows APIs, so all of it is unit-tested on every platform.

/// <summary>One item of a folder listing.</summary>
public sealed record FileItem(string Name, string Path, bool IsDirectory, long Size, DateTime ModifiedUtc, DateTime CreatedUtc,
                              FileAttributes Attributes)
{
    public bool IsHidden => (Attributes & FileAttributes.Hidden) != 0 || Name.StartsWith('.') && !OperatingSystem.IsWindows();
    public bool IsSystem => (Attributes & FileAttributes.System) != 0;
    public bool IsLink => (Attributes & FileAttributes.ReparsePoint) != 0;
    /// <summary>The extension without the dot, lower case; empty for folders and names without one.</summary>
    public string Extension => IsDirectory ? "" : FolderSort.ExtensionOf(Name);
}

/// <summary>Why a folder could not be listed.</summary>
public enum FolderError { None, AccessDenied, NotFound, NotReady, NetworkUnreachable, NotAFolder, Other }

/// <summary>The result of listing a folder.</summary>
public sealed record FolderLoadResult(FolderError Error, string? Message, int Count);

/// <summary>Lists one folder, streaming items in batches so the first ones show at once on big or slow folders.</summary>
public static class FolderLoader
{
    static readonly EnumerationOptions Options = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
    };

    /// <summary>
    /// Reads <paramref name="dir"/>, handing items to <paramref name="batch"/> in groups (the first group small, so
    /// it shows quickly). Never throws for file-system errors: they come back classified in the result.
    /// Cancelling stops the listing between items.
    /// </summary>
    public static FolderLoadResult Load(string dir, Action<IReadOnlyList<FileItem>> batch, CancellationToken ct, int firstBatch = 64, int batchSize = 2048)
    {
        var pending = new List<FileItem>(firstBatch);
        int count = 0, limit = firstBatch;
        try
        {
            var info = new DirectoryInfo(dir);
            if (!info.Exists)
            {
                if (File.Exists(dir)) return new(FolderError.NotAFolder, null, 0);
                return new(Classify(dir, null), null, 0);
            }
            foreach (var e in info.EnumerateFileSystemInfos("*", Options))
            {
                ct.ThrowIfCancellationRequested();
                FileItem item;
                try
                {
                    var a = e.Attributes;
                    bool isDir = (a & FileAttributes.Directory) != 0;
                    item = new FileItem(e.Name, e.FullName, isDir, !isDir && e is FileInfo fi ? fi.Length : 0,
                                        e.LastWriteTimeUtc, e.CreationTimeUtc, a);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                pending.Add(item);
                count++;
                if (pending.Count >= limit)
                {
                    batch(pending.ToArray());
                    pending.Clear();
                    limit = batchSize;
                }
            }
            if (pending.Count > 0 || count == 0) batch(pending.ToArray());
            return new(FolderError.None, null, count);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            if (pending.Count > 0) batch(pending.ToArray());
            return new(Classify(dir, ex), ex.Message, count);
        }
    }

    /// <summary>Turns an exception (or a missing folder when null) into what the user is told.</summary>
    public static FolderError Classify(string dir, Exception? ex)
    {
        if (ex is UnauthorizedAccessException or System.Security.SecurityException) return FolderError.AccessDenied;
        int win = ex == null ? 0 : ex.HResult & 0xFFFF;
        switch (win)
        {
            case 5: return FolderError.AccessDenied;                 // ERROR_ACCESS_DENIED
            case 21: return FolderError.NotReady;                    // ERROR_NOT_READY (no disc, locked BitLocker drive)
            case 53: case 64: case 67: case 1203: case 1231: case 1222:
                return FolderError.NetworkUnreachable;               // bad net path, name deleted, bad net name, no net…
            case 2: case 3: return MissingKind(dir);
        }
        if (ex is DirectoryNotFoundException or FileNotFoundException || ex == null) return MissingKind(dir);
        if (ex is DriveNotFoundException) return FolderError.NotReady;
        return FolderError.Other;
    }

    static FolderError MissingKind(string dir)
    {
        if (AddressBar.IsUnc(dir))
        {
            // \\server\share\... that does not exist: is it the share that is gone?
            var root = Path.GetPathRoot(dir);
            try { if (root != null && !Directory.Exists(root)) return FolderError.NetworkUnreachable; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return FolderError.NetworkUnreachable; }
        }
        else if (OperatingSystem.IsWindows() && Path.GetPathRoot(dir) is { Length: >= 2 } root && root[1] == ':')
        {
            try
            {
                var d = new DriveInfo(root);
                if (d.DriveType == DriveType.NoRootDirectory) return FolderError.NotFound;
                if (!d.IsReady) return FolderError.NotReady;
            }
            catch (ArgumentException) { }
        }
        return FolderError.NotFound;
    }
}

/// <summary>Back and forward, as in a browser: going somewhere new drops the forward list.</summary>
public sealed class NavHistory
{
    readonly List<string> back = new(), forward = new();
    public string? Current { get; private set; }
    public IReadOnlyList<string> BackList => back;
    public IReadOnlyList<string> ForwardList => forward;
    public bool CanBack => back.Count > 0;
    public bool CanForward => forward.Count > 0;
    public int Limit { get; init; } = 100;

    /// <summary>Records a visit. Visiting the current place again changes nothing.</summary>
    public void Visit(string path)
    {
        if (Current != null && NameRules.PathComparer.Equals(Current, path)) return;
        if (Current != null) { back.Add(Current); if (back.Count > Limit) back.RemoveAt(0); }
        forward.Clear();
        Current = path;
    }

    public string? Back()
    {
        if (!CanBack) return null;
        forward.Insert(0, Current!);
        Current = back[^1];
        back.RemoveAt(back.Count - 1);
        return Current;
    }

    public string? Forward()
    {
        if (!CanForward) return null;
        back.Add(Current!);
        Current = forward[0];
        forward.RemoveAt(0);
        return Current;
    }

    /// <summary>Jumps <paramref name="steps"/> back (negative) or forward (positive), as a history menu does.</summary>
    public string? Go(int steps)
    {
        string? r = null;
        for (; steps < 0 && CanBack; steps++) r = Back();
        for (; steps > 0 && CanForward; steps--) r = Forward();
        return r;
    }
}

/// <summary>One clickable part of the breadcrumb.</summary>
public readonly record struct Crumb(string Label, string Path);

/// <summary>What the address bar accepts and how a path splits into breadcrumbs.</summary>
public static class AddressBar
{
    public static bool IsUnc(string p) => p.Length > 2 && (p[0] == '\\' || p[0] == '/') && (p[1] == '\\' || p[1] == '/');

    /// <summary>
    /// The folder typed text means: environment variables expanded (%USERPROFILE%, ~), quotes trimmed, relative
    /// paths resolved against <paramref name="current"/>, "C:" made "C:\", forward slashes made native.
    /// Null when the text can't be a path.
    /// </summary>
    public static string? Resolve(string text, string? current)
    {
        var t = text.Trim().Trim('"').Trim();
        if (t.Length == 0) return null;
        t = Environment.ExpandEnvironmentVariables(t);
        if (t == "~" || t.StartsWith("~/") || t.StartsWith("~\\"))
            t = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), t.Length > 2 ? t[2..] : "");
        if (OperatingSystem.IsWindows())
        {
            t = t.Replace('/', '\\');
            if (t.Length == 2 && char.IsLetter(t[0]) && t[1] == ':') t += "\\";
            if (t.StartsWith(@"\\"))
            {
                // \\server or \\server\share\...: keep as typed, minus a trailing separator past the share.
                var parts = t[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) return null;
                return @"\\" + string.Join('\\', parts);
            }
        }
        if (t.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return null;
        try
        {
            var full = Path.IsPathRooted(t) || current == null ? Path.GetFullPath(t) : Path.GetFullPath(Path.Combine(current, t));
            return Trim(full);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    /// <summary>A path without a trailing separator, except a root keeps its own ("C:\", "/").</summary>
    public static string Trim(string p)
    {
        var root = Path.GetPathRoot(p);
        if (!string.IsNullOrEmpty(root) && p.Length <= root.Length) return root.Length == 2 && root[1] == ':' ? root + Path.DirectorySeparatorChar : root;
        return Path.TrimEndingDirectorySeparator(p);
    }

    /// <summary>"\\server" with no share: the address is a server whose shares are listed.</summary>
    public static bool IsServer(string p) => IsUnc(p) && p[2..].Split('\\', '/').Count(s => s.Length > 0) == 1;

    /// <summary>
    /// The breadcrumbs of a path, root first: "C:\Users\me" → "C:\", "Users", "me"; "\\srv\share\a" → "\\srv",
    /// "share", "a" (the server crumb lists the shares).
    /// </summary>
    public static IReadOnlyList<Crumb> Crumbs(string path)
    {
        var list = new List<Crumb>();
        if (IsUnc(path))
        {
            var parts = path[2..].Split('\\', '/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return list;
            string acc = @"\\" + parts[0];
            list.Add(new Crumb(acc, acc));
            for (int i = 1; i < parts.Length; i++) { acc += "\\" + parts[i]; list.Add(new Crumb(parts[i], acc)); }
            return list;
        }
        var root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root)) { list.Add(new Crumb(path, path)); return list; }
        list.Add(new Crumb(Trim(root), Trim(root)));
        var rest = path[root.Length..].Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        string at = Trim(root);
        foreach (var s in rest) { at = Path.Combine(at, s); list.Add(new Crumb(s, at)); }
        return list;
    }

    /// <summary>The folder above, or null at a root (a share's parent is its server).</summary>
    public static string? Parent(string path)
    {
        if (IsServer(path)) return null;
        if (IsUnc(path))
        {
            var parts = path[2..].Split('\\', '/', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length <= 1 ? null : @"\\" + string.Join('\\', parts.Take(parts.Length - 1));
        }
        var d = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path));
        return string.IsNullOrEmpty(d) ? null : Trim(d);
    }
}

public enum SortKey { Name, Modified, Type, Size }
public enum GroupKey { None, Type, Modified, Size, Name }

/// <summary>Explorer's ordering: folders first, names compared as people read numbers ("2" before "10").</summary>
public static class FolderSort
{
    public static string ExtensionOf(string name)
    {
        int dot = name.LastIndexOf('.');
        return dot <= 0 || dot == name.Length - 1 ? "" : name[(dot + 1)..].ToLowerInvariant();
    }

    static int AsciiRank(char c)
    {
        if (c >= 'a' && c <= 'z') return 1000 + (c - 'a') * 2;
        if (c >= 'A' && c <= 'Z') return 1000 + (c - 'A') * 2;
        if (c >= '0' && c <= '9') return 500 + c;
        return c;   // space and punctuation first
    }

    /// <summary>Natural, case-insensitive name order: runs of digits compare by value.</summary>
    public static int CompareNames(string a, string b)
    {
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            char ca = a[i], cb = b[j];
            if (char.IsAsciiDigit(ca) && char.IsAsciiDigit(cb))
            {
                int si = i, sj = j;
                while (si < a.Length && a[si] == '0') si++;
                while (sj < b.Length && b[sj] == '0') sj++;
                int ei = si, ej = sj;
                while (ei < a.Length && char.IsAsciiDigit(a[ei])) ei++;
                while (ej < b.Length && char.IsAsciiDigit(b[ej])) ej++;
                int la = ei - si, lb = ej - sj;
                if (la != lb) return la.CompareTo(lb);
                for (int k = 0; k < la; k++) if (a[si + k] != b[sj + k]) return a[si + k].CompareTo(b[sj + k]);
                // Equal value: fewer leading zeros first ("1" before "01").
                int za = si - i, zb = sj - j;
                if (za != zb) return za.CompareTo(zb);
                i = ei; j = ej;
                continue;
            }
            if (ca < 128 && cb < 128)
            {
                // ASCII: case-insensitive by code, but punctuation before digits before letters as Explorer sorts.
                int ra = AsciiRank(ca), rb = AsciiRank(cb);
                if (ra != rb) return ra.CompareTo(rb);
            }
            else
            {
                int c = string.Compare(a, i, b, j, 1, StringComparison.CurrentCultureIgnoreCase);
                if (c != 0) return c;
            }
            i++; j++;
        }
        int r = (a.Length - i).CompareTo(b.Length - j);
        return r != 0 ? r : string.CompareOrdinal(a, b);
    }

    /// <summary>
    /// Sorts in place. Folders always come before files (as in Explorer, also when descending); ties fall back to
    /// the name. <paramref name="typeName"/> gives the Type column text when sorting by type (the extension otherwise).
    /// </summary>
    public static void Sort(List<FileItem> items, SortKey key, bool descending, Func<FileItem, string>? typeName = null)
    {
        Comparison<FileItem> by = key switch
        {
            SortKey.Modified => (x, y) => x.ModifiedUtc.CompareTo(y.ModifiedUtc),
            SortKey.Size => (x, y) => x.Size.CompareTo(y.Size),
            SortKey.Type => typeName == null
                ? (x, y) => string.Compare(x.Extension, y.Extension, StringComparison.OrdinalIgnoreCase)
                : (x, y) => string.Compare(typeName(x), typeName(y), StringComparison.CurrentCultureIgnoreCase),
            _ => (x, y) => CompareNames(x.Name, y.Name),
        };
        items.Sort((x, y) =>
        {
            if (x.IsDirectory != y.IsDirectory) return x.IsDirectory ? -1 : 1;
            int c = by(x, y);
            if (c == 0 && key != SortKey.Name) c = CompareNames(x.Name, y.Name);
            return descending ? -c : c;
        });
    }

    /// <summary>The date group of a time, as Explorer names them.</summary>
    public enum DateBucket { Today, Yesterday, EarlierThisWeek, LastWeek, EarlierThisMonth, LastMonth, EarlierThisYear, LongAgo, Future }

    public static DateBucket BucketOf(DateTime localTime, DateTime localNow)
    {
        var today = localNow.Date;
        var d = localTime.Date;
        if (d > today) return DateBucket.Future;
        if (d == today) return DateBucket.Today;
        if (d == today.AddDays(-1)) return DateBucket.Yesterday;
        int dow = ((int)today.DayOfWeek + 6) % 7;              // Monday = 0
        var weekStart = today.AddDays(-dow);
        if (d >= weekStart) return DateBucket.EarlierThisWeek;
        if (d >= weekStart.AddDays(-7)) return DateBucket.LastWeek;
        var monthStart = new DateTime(today.Year, today.Month, 1);
        if (d >= monthStart) return DateBucket.EarlierThisMonth;
        if (d >= monthStart.AddMonths(-1)) return DateBucket.LastMonth;
        if (d.Year == today.Year) return DateBucket.EarlierThisYear;
        return DateBucket.LongAgo;
    }

    /// <summary>Explorer's size groups.</summary>
    public enum SizeBucket { Folder, Empty, Tiny, Small, Medium, Large, Huge, Gigantic }

    public static SizeBucket SizeBucketOf(FileItem i) => i.IsDirectory ? SizeBucket.Folder : i.Size switch
    {
        0 => SizeBucket.Empty,
        < 16 * 1024 => SizeBucket.Tiny,
        < 1024 * 1024 => SizeBucket.Small,
        < 128L * 1024 * 1024 => SizeBucket.Medium,
        < 1024L * 1024 * 1024 => SizeBucket.Large,
        < 4L * 1024 * 1024 * 1024 => SizeBucket.Huge,
        _ => SizeBucket.Gigantic,
    };

    /// <summary>
    /// Splits sorted items into groups (keeping their order inside each group). The key is a stable id the view
    /// turns into a label: a <see cref="DateBucket"/>/<see cref="SizeBucket"/> name, a type name or a first letter.
    /// Groups come in their natural order (newest dates first, smallest sizes first, letters A–Z).
    /// </summary>
    public static List<(string Key, List<FileItem> Items)> Group(IReadOnlyList<FileItem> sorted, GroupKey key, DateTime localNow,
                                                                  Func<FileItem, string>? typeName = null, bool descending = false)
    {
        var result = new List<(string, List<FileItem>)>();
        if (key == GroupKey.None) { result.Add(("", sorted.ToList())); return result; }
        var map = new Dictionary<string, List<FileItem>>(StringComparer.CurrentCultureIgnoreCase);
        var order = new List<(string key, IComparable rank)>();
        foreach (var i in sorted)
        {
            string k; IComparable rank;
            switch (key)
            {
                case GroupKey.Modified: { var b = BucketOf(i.ModifiedUtc.ToLocalTime(), localNow); k = b.ToString(); rank = (int)b; break; }
                case GroupKey.Size: { var b = SizeBucketOf(i); k = b.ToString(); rank = (int)b; break; }
                case GroupKey.Name:
                {
                    char c = i.Name.Length > 0 ? char.ToUpperInvariant(i.Name[0]) : '#';
                    k = char.IsLetter(c) ? c.ToString() : "#";
                    rank = k == "#" ? "\0" : k;
                    break;
                }
                default: k = i.IsDirectory ? "\u0001folder" : typeName?.Invoke(i) ?? i.Extension; rank = i.IsDirectory ? "\0" : k; break;
            }
            if (!map.TryGetValue(k, out var l)) { map[k] = l = new(); order.Add((k, rank)); }
            l.Add(i);
        }
        order.Sort((a, b) => a.rank is string sa && b.rank is string sb ? string.Compare(sa, sb, StringComparison.CurrentCultureIgnoreCase) : a.rank.CompareTo(b.rank));
        if (descending) order.Reverse();
        foreach (var (k, _) in order) result.Add((k, map[k]));
        return result;
    }
}

/// <summary>Streams names under a folder that match a query, deepest folders last, cancelable.</summary>
public static class FolderSearch
{
    /// <summary>
    /// Every file and folder under <paramref name="root"/> (not following links) whose name contains each word of
    /// <paramref name="query"/> (case-insensitive; "*" and "?" work as wildcards when present). Unreadable folders
    /// are skipped and counted.
    /// </summary>
    public static async IAsyncEnumerable<FileItem> Find(string root, string query, Action<int>? skipped = null,
                                                        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var match = Matcher(query);
        var queue = new Queue<string>();
        queue.Enqueue(root);
        int skips = 0;
        var opts = new EnumerationOptions { IgnoreInaccessible = false, RecurseSubdirectories = false, AttributesToSkip = 0, ReturnSpecialDirectories = false };
        while (queue.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = queue.Dequeue();
            var found = new List<FileItem>();
            try
            {
                foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", opts))
                {
                    ct.ThrowIfCancellationRequested();
                    var a = e.Attributes;
                    bool isDir = (a & FileAttributes.Directory) != 0;
                    if (isDir && (a & FileAttributes.ReparsePoint) == 0) queue.Enqueue(e.FullName);
                    if (match(e.Name))
                        found.Add(new FileItem(e.Name, e.FullName, isDir, !isDir && e is FileInfo fi ? fi.Length : 0, e.LastWriteTimeUtc, e.CreationTimeUtc, a));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                skipped?.Invoke(++skips);
            }
            foreach (var f in found) yield return f;
            await Task.Yield();
        }
    }

    /// <summary>The name test for a query: wildcards when it has * or ?, otherwise every word must appear.</summary>
    public static Func<string, bool> Matcher(string query)
    {
        var q = query.Trim();
        if (q.IndexOfAny(new[] { '*', '?' }) >= 0)
        {
            var rx = new System.Text.RegularExpressions.Regex("^" + System.Text.RegularExpressions.Regex.Escape(q).Replace(@"\*", ".*").Replace(@"\?", ".") + "$",
                                                              System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
            return n => rx.IsMatch(n);
        }
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return n => words.All(w => n.Contains(w, StringComparison.CurrentCultureIgnoreCase));
    }
}
