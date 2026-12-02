// Explo, MIT License. See LICENSE.
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Explo.Analytics;
using Explo.Core;

namespace Explo.Search;

/// <summary>What a rule does with each file it matches.</summary>
public enum RuleAction { MoveTo, CopyTo, Rename, Trash }

/// <summary>
/// A file rule: the files in <see cref="Folder"/> that match <see cref="Condition"/> (the search language) are
/// moved, copied, renamed or sent to the trash. Targets and names take tokens, so one rule can sort a folder.
/// </summary>
public sealed class AutomationRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = L.T("New rule");
    public bool Enabled { get; set; } = true;
    public string Folder { get; set; } = "";
    public bool IncludeSubfolders { get; set; }
    /// <summary>Search-language condition: <c>ext:pdf dm:&gt;30days size:&gt;1mb</c>. Empty matches every file.</summary>
    public string Condition { get; set; } = "";
    public RuleAction Action { get; set; } = RuleAction.MoveTo;
    /// <summary>Move/copy: the destination folder, with tokens (<c>{type}</c>, <c>{ext}</c>, <c>{yyyy}</c>, <c>{MM}</c>, <c>{dd}</c>).</summary>
    public string Target { get; set; } = "";
    /// <summary>Rename: the new name, with tokens (<c>{name}</c>, <c>{ext}</c>, <c>{n}</c>, <c>{n:000}</c>, <c>{date:yyyy-MM-dd}</c>, <c>{parent}</c>, <c>{type}</c>).</summary>
    public string Pattern { get; set; } = "{name}{ext}";
    /// <summary>Runs by itself shortly after files arrive in the folder (move, copy and rename only).</summary>
    public bool RunOnChange { get; set; }
    public DateTime? LastRunUtc { get; set; }
    public int LastCount { get; set; }

    public AutomationRule Clone() => (AutomationRule)MemberwiseClone();
}

/// <summary>One planned step: a file and where it goes (null for Trash), or why it is left alone.</summary>
public sealed record PlannedStep(string Source, string? Destination, string? Skipped = null)
{
    /// <summary><see cref="Skipped"/> in the interface language (Skipped stays English: tests and the UI compare it).</summary>
    public string? SkippedText => Skipped switch
    {
        null => null,
        "the new name is not valid" => L.T("the new name is not valid"),
        "already named so" => L.T("already named so"),
        "another file gets this name" => L.T("another file gets this name"),
        "a file with this name exists" => L.T("a file with this name exists"),
        "already there" => L.T("already there"),
        "another file goes to the same place" => L.T("another file goes to the same place"),
        "a file with this name is there" => L.T("a file with this name is there"),
        "still being written" => L.T("still being written"),
        _ => Skipped,
    };
}

public sealed record AutomationPlan(AutomationRule Rule, IReadOnlyList<PlannedStep> Steps, IReadOnlyList<string> Errors)
{
    public IEnumerable<PlannedStep> Runnable => Steps.Where(s => s.Skipped == null);
    public int RunnableCount => Steps.Count(s => s.Skipped == null);
}

/// <summary>Works out what a rule would do, without touching anything. Execution goes through the operation queue.</summary>
public static class AutomationPlanner
{
    /// <summary>At most this many files are looked at per run.</summary>
    public const int MaxFiles = 20_000;
    static readonly Regex Token = new(@"\{([a-zA-Z]+)(?::([^}]*))?\}", RegexOptions.Compiled);
    static readonly string[] Never = { ".git", ".svn", ".hg", "$RECYCLE.BIN", "System Volume Information" };

    /// <summary>Problems that stop a rule from running (shown in the editor).</summary>
    public static List<string> Check(AutomationRule r)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(r.Folder)) errors.Add(L.T("Choose a folder."));
        else if (!Path.IsPathFullyQualified(r.Folder)) errors.Add(L.T("The folder must be a full path."));
        else if (!Directory.Exists(r.Folder)) errors.Add(L.T("The folder does not exist."));
        var q = SearchQuery.Parse(r.Condition);
        errors.AddRange(q.Errors);
        switch (r.Action)
        {
            case RuleAction.MoveTo or RuleAction.CopyTo:
                if (string.IsNullOrWhiteSpace(r.Target)) errors.Add(L.T("Choose where the files go."));
                else if (!Path.IsPathFullyQualified(FixedPart(r.Target).Length > 0 ? FixedPart(r.Target) : r.Target)) errors.Add(L.T("The destination must be a full path."));
                else if (TokenErrors(r.Target, forName: false) is { } te) errors.Add(te);
                break;
            case RuleAction.Rename:
                if (string.IsNullOrWhiteSpace(r.Pattern)) errors.Add(L.T("Give a name pattern."));
                else if (TokenErrors(r.Pattern, forName: true) is { } pe) errors.Add(pe);
                else if (r.Pattern.IndexOfAny(new[] { '/', '\\' }) >= 0) errors.Add(L.T("A name pattern can't contain / or \\."));
                break;
        }
        if (r.RunOnChange && r.Action == RuleAction.Trash) errors.Add(L.T("Rules that send files to the trash run only when you start them."));
        return errors;
    }

    static string? TokenErrors(string s, bool forName)
    {
        foreach (Match m in Token.Matches(s))
        {
            var t = m.Groups[1].Value.ToLowerInvariant();
            bool ok = t is "ext" or "type" or "yyyy" or "mm" or "dd" or "date" or "parent" || (forName && t is "name" or "n");
            if (!ok) return L.F("Unknown token {0}.", m.Value);
            if (m.Groups[2].Success && t is "date")
                try { _ = DateTime.Now.ToString(m.Groups[2].Value, CultureInfo.InvariantCulture); } catch (FormatException) { return L.F("Bad date format in {0}.", m.Value); }
        }
        return null;
    }

    /// <summary>The part of a target before its first token (files below it are never picked up again).</summary>
    public static string FixedPart(string target)
    {
        int i = target.IndexOf('{');
        var head = i < 0 ? target : target[..i];
        if (i >= 0) { int sep = head.LastIndexOfAny(new[] { '\\', '/' }); head = sep >= 0 ? head[..sep] : ""; }
        return head.TrimEnd('\\', '/');
    }

    public static AutomationPlan Plan(AutomationRule rule, DateTime now, CancellationToken ct = default)
    {
        var errors = Check(rule);
        var steps = new List<PlannedStep>();
        if (errors.Count > 0) return new AutomationPlan(rule, steps, errors);
        var q = SearchQuery.Parse(rule.Condition, now);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rule.Folder));
        string? exclude = rule.Action is RuleAction.MoveTo or RuleAction.CopyTo ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(FixedPart(rule.Target).Length > 0 ? FixedPart(rule.Target) : rule.Target)) : null;
        var taken = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        int n = 0;
        foreach (var (file, depth) in Files(root, rule.IncludeSubfolders, exclude, ct))
        {
            ct.ThrowIfCancellationRequested();
            if (n >= MaxFiles) { errors.Add(L.P(MaxFiles, "Stopped after {0:N0} file.|Stopped after {0:N0} files.")); break; }
            FileInfo fi;
            try { fi = new FileInfo(file); if (!fi.Exists) continue; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (!q.IsEmpty)
            {
                if (!q.Matches(fi.Name, false, (ulong)fi.Length, depth, () => file)) continue;
                if (q.NeedsDates || q.NeedsContent)
                {
                    var facts = new DiskFacts { Modified = fi.LastWriteTime, Created = fi.CreationTime };
                    if (!q.MatchesOnDisk(file, false, facts, ct)) continue;
                }
            }
            n++;
            steps.Add(Step(rule, fi, n, taken));
        }
        return new AutomationPlan(rule, steps, errors);
    }

    static PlannedStep Step(AutomationRule rule, FileInfo fi, int n, HashSet<string> taken)
    {
        string src = fi.FullName;
        switch (rule.Action)
        {
            case RuleAction.Trash:
                return new PlannedStep(src, null);
            case RuleAction.Rename:
                {
                    var name = Expand(rule.Pattern, fi, n, forName: true).Trim();
                    if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return new PlannedStep(src, null, "the new name is not valid");
                    var dest = Path.Combine(fi.DirectoryName!, name);
                    if (string.Equals(dest, src, StringComparison.Ordinal)) return new PlannedStep(src, dest, "already named so");
                    bool caseOnly = string.Equals(dest, src, Explo.FileSystem.NameRules.PathComparison);   // Windows: a change of case only
                    if (!taken.Add(dest)) return new PlannedStep(src, dest, "another file gets this name");
                    if (!caseOnly && (File.Exists(dest) || Directory.Exists(dest))) return new PlannedStep(src, dest, "a file with this name exists");
                    return new PlannedStep(src, dest);
                }
            default:
                {
                    var dir = Path.GetFullPath(Expand(rule.Target, fi, n, forName: false));
                    if (string.Equals(Path.TrimEndingDirectorySeparator(dir), Path.TrimEndingDirectorySeparator(fi.DirectoryName!), Explo.FileSystem.NameRules.PathComparison))
                        return new PlannedStep(src, Path.Combine(dir, fi.Name), "already there");
                    var dest = Path.Combine(dir, fi.Name);
                    if (!taken.Add(dest)) return new PlannedStep(src, dest, "another file goes to the same place");
                    if (File.Exists(dest) || Directory.Exists(dest)) return new PlannedStep(src, dest, "a file with this name is there");
                    return new PlannedStep(src, dest);
                }
        }
    }

    /// <summary>Fills in a pattern's tokens for one file.</summary>
    public static string Expand(string pattern, FileInfo fi, int n, bool forName)
    {
        var when = fi.LastWriteTime;
        var ext = fi.Extension;
        return Token.Replace(pattern, m =>
        {
            var arg = m.Groups[2].Success ? m.Groups[2].Value : null;
            string v = m.Groups[1].Value.ToLowerInvariant() switch
            {
                "name" => Path.GetFileNameWithoutExtension(fi.Name),
                "ext" => forName ? ext : (ext.Length > 1 ? ext[1..].ToLowerInvariant() : "no extension"),
                "type" => TypeStats.CategoryOf(fi.Name),
                "yyyy" => when.ToString("yyyy", CultureInfo.InvariantCulture),
                "mm" => when.ToString("MM", CultureInfo.InvariantCulture),
                "dd" => when.ToString("dd", CultureInfo.InvariantCulture),
                "date" => when.ToString(arg ?? "yyyy-MM-dd", CultureInfo.InvariantCulture),
                "parent" => fi.Directory?.Name ?? "",
                "n" => arg != null ? n.ToString(arg, CultureInfo.InvariantCulture) : n.ToString(CultureInfo.InvariantCulture),
                _ => m.Value,
            };
            if (!forName) v = Sanitize(v);
            return v;
        });
    }

    static string Sanitize(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s) sb.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), ch) >= 0 ? '_' : ch);
        return sb.ToString();
    }

    static IEnumerable<(string path, int depth)> Files(string root, bool deep, string? exclude, CancellationToken ct)
    {
        var stack = new Stack<(string dir, int depth)>();
        stack.Push((root, 1));
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, depth) = stack.Pop();
            string[] files, dirs;
            try { files = Directory.GetFiles(dir); dirs = deep ? Directory.GetDirectories(dir) : Array.Empty<string>(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (var f in files) yield return (f, depth);
            foreach (var d in dirs.OrderByDescending(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(d);
                if (Never.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                if (exclude != null && (d.Equals(exclude, cmp) || d.StartsWith(exclude + Path.DirectorySeparatorChar, cmp))) continue;
                try { if (new DirectoryInfo(d).Attributes.HasFlag(FileAttributes.ReparsePoint)) continue; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                stack.Push((d, depth + 1));
            }
        }
    }
}

/// <summary>The saved rules (rules.json in the state folder).</summary>
public sealed class AutomationStore
{
    public List<AutomationRule> Rules { get; set; } = new();
    string file = "";
    /// <summary>Bumped on every change (the UI rebuilds what depends on the rules).</summary>
    public int Version { get; private set; }
    /// <summary>Why the saved rules could not be loaded, for the UI to say once.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string? LoadError { get; private set; }

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    public static AutomationStore Load(string file)
    {
        AutomationStore s;
        try { s = File.Exists(file) ? JsonSerializer.Deserialize<AutomationStore>(File.ReadAllText(file), Json) ?? new() : new(); }
        catch (JsonException ex)
        {
            // Never lose rules to a file that can't be read: it is kept beside, and said so.
            s = new();
            var keep = file + ".unreadable";
            try { File.Copy(file, keep, true); s.LoadError = L.F("The saved rules could not be read ({0}); the file was kept as {1}.", ex.Message, Path.GetFileName(keep)); }
            catch (Exception ex2) when (ex2 is IOException or UnauthorizedAccessException)
            {
                s.LoadError = L.T("The saved rules could not be read, and could not be kept aside: changes are not saved this session.");
                file = "";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            s = new() { LoadError = L.F("The saved rules could not be opened ({0}): changes are not saved this session.", ex.Message) };
            file = "";
        }
        s.file = file;
        return s;
    }

    public void Save()
    {
        Version++;
        if (file.Length == 0) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var tmp = file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, file, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public void Put(AutomationRule r)
    {
        int i = Rules.FindIndex(x => x.Id == r.Id);
        if (i >= 0) Rules[i] = r; else Rules.Add(r);
        Save();
    }

    public void Remove(string id) { Rules.RemoveAll(r => r.Id == id); Save(); }
}
