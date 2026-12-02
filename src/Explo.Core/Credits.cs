// Explo, MIT License. See LICENSE.
namespace Explo.Core;

/// <summary>
/// Attribution data shown in Settings → About. Mirrors AUTHORS.md, CONTRIBUTORS.md and
/// THIRD-PARTY-NOTICES.md; keep them in sync. Upstream authors are credited for their original
/// work only: they are not Explo team members and have not endorsed Explo.
/// </summary>
public static class Credits
{
    public sealed record Contributor(string Login, int Commits, string Note)
    {
        public string Profile => $"https://github.com/{Login}";
        /// <summary><see cref="Note"/> in the interface language.</summary>
        public string NoteText => Note switch
        {
            "author" => L.T("author"),
            "owner, main author" => L.T("owner, main author"),
            "contributor" => L.T("contributor"),
            "credited by GitHub" => L.T("credited by GitHub"),
            _ => Note,
        };
    }

    public sealed record UpstreamProject(
        string Name, string Version, string Owner, string Repository, string License, string Copyright,
        string Used, IReadOnlyList<Contributor> Contributors)
    {
        /// <summary><see cref="Used"/> (what Explo took from the project) in the interface language.</summary>
        public string UsedText => Name switch
        {
            "Chop" => L.T("Rendering architecture, spring animations, canvas mechanics, glass components and interaction design."),
            "WarpTree" => L.T("NTFS MFT scanner, flat storage index, name search and disk visualizations."),
            "UltraExplorer" => L.T("Spatial file manager, nested canvas navigation, Windows integration, file operations and previews."),
            _ => Used,
        };
    }

    public sealed record Library(string Name, string Version, string License, string Use)
    {
        /// <summary><see cref="Use"/> in the interface language.</summary>
        public string UseText => Name switch
        {
            "Avalonia" => L.T("Cross-platform window and input host"),
            "SkiaSharp / Skia" => L.T("2D rendering"),
            ".NET" => L.T("Runtime"),
            _ => Use,
        };
    }

    /// <summary>Explo's own contributors. Empty until the first contribution is recorded.</summary>
    public static readonly IReadOnlyList<Contributor> ExploTeam = Array.Empty<Contributor>();

    public static readonly IReadOnlyList<UpstreamProject> Upstream = new[]
    {
        new UpstreamProject("Chop", "0.5.8", "whostea", "https://github.com/whostea/chop", "MIT", "Copyright (c) 2026 whostea",
            "Rendering architecture, spring animations, canvas mechanics, glass components and interaction design.",
            new[] { new Contributor("whostea", 16, "author") }),
        new UpstreamProject("WarpTree", "0.3.0", "So2K", "https://github.com/So2K/WarpTree", "MIT", "Copyright (c) 2026 So2K",
            "NTFS MFT scanner, flat storage index, name search and disk visualizations.",
            new[] { new Contributor("So2K", 10, "author") }),
        new UpstreamProject("UltraExplorer", "1.3.0", "So2K", "https://github.com/So2K/UltraExplorer", "MIT", "Copyright (c) 2026 UltraExplorer contributors",
            "Spatial file manager, nested canvas navigation, Windows integration, file operations and previews.",
            new[]
            {
                new Contributor("So2K", 248, "owner, main author"),
                new Contributor("whostea", 8, "contributor"),
                new Contributor("claude", 15, "credited by GitHub"),
                new Contributor("codex", 6, "credited by GitHub"),
            }),
    };

    public static readonly IReadOnlyList<Library> Libraries = new[]
    {
        new Library("Avalonia", "11.3.23", "MIT", "Cross-platform window and input host"),
        new Library("SkiaSharp / Skia", "2.88.9", "MIT / BSD-3-Clause", "2D rendering"),
        new Library(".NET", "10", "MIT", "Runtime"),
    };

    public const string ExploCopyright = "Copyright (c) 2026 Explo contributors";
    public const string ExploLicense = "MIT";
}
