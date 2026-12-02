// Explo, MIT License. See LICENSE.
using Explo.Core;
using Explo.StorageEngine;

namespace Explo.Analytics;

/// <summary>How sure Explo is that removing a category loses nothing.</summary>
public enum CleanupSafety
{
    /// <summary>Junk or caches that programs make again by themselves.</summary>
    Safe,
    /// <summary>Build output and installed packages: rebuilt by a command, at the cost of time (and a download).</summary>
    Rebuildable,
    /// <summary>Possibly wanted: only listed, for a person to decide.</summary>
    Review,
}

/// <summary>One kind of reclaimable item, found in an index.</summary>
public sealed class CleanupCategory
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    /// <summary>What these are and what removing them costs.</summary>
    public required string Why { get; init; }
    public required CleanupSafety Safety { get; init; }
    /// <summary>Checked when the cleanup opens: only <see cref="CleanupSafety.Safe"/> categories are.</summary>
    public bool DefaultOn => Safety == CleanupSafety.Safe;
    public List<uint> Items { get; } = new();
    public ulong Bytes { get; set; }
    /// <summary><see cref="Title"/> in the interface language (Title stays English).</summary>
    public string DisplayTitle => Id switch
    {
        "node_modules" => L.T("node_modules folders"),
        "dotnet-build" => L.T(".NET build output (bin, obj)"),
        "rust-target" => L.T("Rust build output (target)"),
        "gradle" => L.T("Gradle and Java build output"),
        "web-build" => L.T("Web framework caches (.next, .nuxt, .parcel-cache, .turbo)"),
        "python-cache" => L.T("Python caches (__pycache__, .pytest_cache, .mypy_cache)"),
        "vs-cache" => L.T("Visual Studio caches (.vs)"),
        "empty" => L.T("Empty folders"),
        "os-junk" => L.T("Thumbnail and Finder caches"),
        "office-locks" => L.T("Office lock files (~$…)"),
        "temp" => L.T("Temporary files older than a week"),
        "dumps" => L.T("Crash dumps older than a week"),
        "logs" => L.T("Log files older than a month"),
        "installers" => L.T("Installers in Downloads older than a month"),
        "large-old" => L.T("Large files untouched for a year"),
        _ => Title,
    };
    /// <summary><see cref="Why"/> in the interface language (Why stays English).</summary>
    public string DisplayWhy => Id switch
    {
        "node_modules" => L.T("Installed JavaScript packages. Rebuilt by npm / yarn / pnpm install (downloads them again)."),
        "dotnet-build" => L.T("Compiled output of .NET projects. Rebuilt by building the project."),
        "rust-target" => L.T("Cargo's build folder. Rebuilt by cargo build."),
        "gradle" => L.T("Build folders of Gradle / Maven projects. Rebuilt by building."),
        "web-build" => L.T("Build caches of web tools. Rebuilt on the next build."),
        "python-cache" => L.T("Compiled Python files and tool caches. Python makes them again when needed."),
        "vs-cache" => L.T("Visual Studio's per-solution cache (IntelliSense database, open files). Made again when the solution opens."),
        "empty" => L.T("Folders with nothing in them."),
        "os-junk" => L.T("Thumbs.db and .DS_Store: thumbnail and view caches the system writes again."),
        "office-locks" => L.T("Left behind when Office closed without cleaning up. Safe once the document is closed."),
        "temp" => L.T("*.tmp, unfinished downloads and the like, untouched for 7 days."),
        "dumps" => L.T("Memory dumps written when a program crashed. Only useful for reporting that crash."),
        "logs" => L.T("Old logs. Usually safe, unless you keep them for records."),
        "installers" => L.T("Setup files already run (or not). Download again if needed."),
        "large-old" => L.F("Files over {0} MB not modified in 12 months. Only you can say if they are still wanted.", CleanupScanner.LargeFile >> 20),
        _ => Why,
    };
}

/// <summary>
/// Finds what can be cleaned up under a folder of an index: rules on names and places (node_modules beside a
/// package.json, bin/obj beside a project file, __pycache__, caches, OS clutter), on dates read from disk for
/// the few candidates that need one (old temp files, logs, installers, big files untouched for a year), and
/// empty folders. A folder matched by a rule is not looked into for other rules; nothing inside .git, and
/// nothing in Windows' own system folders, is ever offered.
/// </summary>
public static class CleanupScanner
{
    sealed record FolderRule(string Id, string Title, string Why, CleanupSafety Safety, string Name, string[]? Beside);

    static readonly FolderRule[] FolderRules =
    {
        new("node_modules", "node_modules folders", "Installed JavaScript packages. Rebuilt by npm / yarn / pnpm install (downloads them again).",
            CleanupSafety.Rebuildable, "node_modules", new[] { "package.json" }),
        new("dotnet-build", ".NET build output (bin, obj)", "Compiled output of .NET projects. Rebuilt by building the project.",
            CleanupSafety.Rebuildable, "bin|obj", new[] { "*.csproj", "*.fsproj", "*.vbproj", "*.vcxproj" }),
        new("rust-target", "Rust build output (target)", "Cargo's build folder. Rebuilt by cargo build.",
            CleanupSafety.Rebuildable, "target", new[] { "Cargo.toml" }),
        new("gradle", "Gradle and Java build output", "Build folders of Gradle / Maven projects. Rebuilt by building.",
            CleanupSafety.Rebuildable, "build|.gradle", new[] { "build.gradle", "build.gradle.kts", "settings.gradle", "pom.xml" }),
        new("web-build", "Web framework caches (.next, .nuxt, .parcel-cache, .turbo)", "Build caches of web tools. Rebuilt on the next build.",
            CleanupSafety.Rebuildable, ".next|.nuxt|.parcel-cache|.turbo|.svelte-kit", null),
        new("python-cache", "Python caches (__pycache__, .pytest_cache, .mypy_cache)", "Compiled Python files and tool caches. Python makes them again when needed.",
            CleanupSafety.Safe, "__pycache__|.pytest_cache|.mypy_cache|.ruff_cache", null),
        new("vs-cache", "Visual Studio caches (.vs)", "Visual Studio's per-solution cache (IntelliSense database, open files). Made again when the solution opens.",
            CleanupSafety.Rebuildable, ".vs", new[] { "*.sln", "*.slnx" }),
    };

    static readonly HashSet<string> JunkFiles = new(StringComparer.OrdinalIgnoreCase) { "Thumbs.db", "ehthumbs.db", ".DS_Store", "desktop.ini.bak" };
    static readonly HashSet<string> TempExt = new(StringComparer.OrdinalIgnoreCase) { ".tmp", ".temp", ".bak~", ".crdownload", ".part", ".partial" };
    static readonly HashSet<string> DumpExt = new(StringComparer.OrdinalIgnoreCase) { ".dmp", ".mdmp", ".hdmp" };
    static readonly HashSet<string> InstallerExt = new(StringComparer.OrdinalIgnoreCase) { ".msi", ".msix", ".exe", ".dmg", ".pkg", ".deb", ".rpm", ".appimage" };
    /// <summary>Never offered, and never looked into.</summary>
    static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    { ".git", ".svn", ".hg", "$Recycle.Bin", "System Volume Information", "Windows", "WinSxS", "Program Files", "Program Files (x86)", "ProgramData" };

    public const long LargeFile = 500L << 20;

    public static IReadOnlyList<CleanupCategory> Scan(StorageIndex ix, uint folder, DateTime now, CancellationToken ct)
    {
        var cats = new Dictionary<string, CleanupCategory>();
        CleanupCategory Cat(string id, string title, string why, CleanupSafety safety)
        {
            if (!cats.TryGetValue(id, out var c)) cats[id] = c = new CleanupCategory { Id = id, Title = title, Why = why, Safety = safety };
            return c;
        }
        void Put(CleanupCategory c, uint id) { c.Items.Add(id); c.Bytes += ix.Size[id]; }

        var dated = new List<(uint id, string kind)>();
        string[] paths;
        using (ix.ReadLock())
        {
            var stack = new Stack<uint>();
            stack.Push(folder);
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                uint dir = stack.Pop();
                var kids = ix.ChildIds(dir);
                foreach (var k in kids)
                {
                    if (!ix.IsAlive(k)) continue;
                    string name = ix.Name[k];
                    if (ix.IsDir(k))
                    {
                        if (Protected.Contains(name)) continue;
                        if (Rule(ix, dir, name) is { } rule)
                        {
                            Put(Cat(rule.Id, rule.Title, rule.Why, rule.Safety), k);
                            continue;   // what is inside goes with it
                        }
                        if (ix.ChildCount(k) == 0 || !ix.ChildIds(k).Any(ix.IsAlive)) { Put(Cat("empty", "Empty folders", "Folders with nothing in them.", CleanupSafety.Review), k); continue; }
                        stack.Push(k);
                        continue;
                    }
                    var ext = Path.GetExtension(name);
                    if (JunkFiles.Contains(name))
                        Put(Cat("os-junk", "Thumbnail and Finder caches", "Thumbs.db and .DS_Store: thumbnail and view caches the system writes again.", CleanupSafety.Safe), k);
                    else if (name.StartsWith("~$", StringComparison.Ordinal) && ix.Size[k] < 4096)
                        Put(Cat("office-locks", "Office lock files (~$…)", "Left behind when Office closed without cleaning up. Safe once the document is closed.", CleanupSafety.Safe), k);
                    else if (TempExt.Contains(ext)) dated.Add((k, "temp"));
                    else if (DumpExt.Contains(ext)) dated.Add((k, "dump"));
                    else if (ext.Equals(".log", StringComparison.OrdinalIgnoreCase)) dated.Add((k, "log"));
                    else if (InstallerExt.Contains(ext) && IsDownloads(ix, dir)) dated.Add((k, "installer"));
                    else if ((long)ix.Size[k] >= LargeFile) dated.Add((k, "large"));
                }
            }
            paths = dated.Select(d => ix.PathOf(d.id)).ToArray();
        }

        // Dates from disk, only for the few that need one.
        var times = new DateTime?[dated.Count];
        Parallel.For(0, dated.Count, new ParallelOptions { CancellationToken = ct }, i =>
        {
            try { var fi = new FileInfo(paths[i]); if (fi.Exists) times[i] = fi.LastWriteTime; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        });
        for (int i = 0; i < dated.Count; i++)
        {
            if (times[i] is not { } t) continue;
            var age = now - t;
            var (id, kind) = dated[i];
            switch (kind)
            {
                case "temp" when age.TotalDays >= 7:
                    Put(Cat("temp", "Temporary files older than a week", "*.tmp, unfinished downloads and the like, untouched for 7 days.", CleanupSafety.Safe), id); break;
                case "dump" when age.TotalDays >= 7:
                    Put(Cat("dumps", "Crash dumps older than a week", "Memory dumps written when a program crashed. Only useful for reporting that crash.", CleanupSafety.Safe), id); break;
                case "log" when age.TotalDays >= 30:
                    Put(Cat("logs", "Log files older than a month", "Old logs. Usually safe, unless you keep them for records.", CleanupSafety.Review), id); break;
                case "installer" when age.TotalDays >= 30:
                    Put(Cat("installers", "Installers in Downloads older than a month", "Setup files already run (or not). Download again if needed.", CleanupSafety.Review), id); break;
                case "large" when age.TotalDays >= 365:
                    Put(Cat("large-old", "Large files untouched for a year", $"Files over {LargeFile >> 20} MB not modified in 12 months. Only you can say if they are still wanted.", CleanupSafety.Review), id); break;
            }
        }

        foreach (var c in cats.Values) c.Items.Sort((a, b) => ix.Size[b].CompareTo(ix.Size[a]));
        return cats.Values.OrderBy(c => c.Safety).ThenByDescending(c => c.Bytes).ToList();
    }

    static bool IsDownloads(StorageIndex ix, uint dir) =>
        ix.Name[dir].Equals("Downloads", StringComparison.OrdinalIgnoreCase) || dir == 0 && ix.RootPath.TrimEnd('\\', '/').EndsWith("Downloads", StringComparison.OrdinalIgnoreCase);

    /// <summary>The folder rule for a folder of this name in <paramref name="parent"/>, when its project marker is there.</summary>
    static FolderRule? Rule(StorageIndex ix, uint parent, string name)
    {
        foreach (var r in FolderRules)
        {
            if (!r.Name.Split('|').Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            if (r.Beside == null) return r;
            foreach (var sib in ix.ChildIds(parent))
            {
                if (!ix.IsAlive(sib) || ix.IsDir(sib)) continue;
                var sn = ix.Name[sib];
                foreach (var marker in r.Beside)
                    if (marker.StartsWith('*') ? sn.EndsWith(marker[1..], StringComparison.OrdinalIgnoreCase) : sn.Equals(marker, StringComparison.OrdinalIgnoreCase))
                        return r;
            }
        }
        return null;
    }
}
