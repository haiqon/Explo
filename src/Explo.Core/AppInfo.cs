// Explo, MIT License. See LICENSE.
using System.Reflection;

namespace Explo.Core;

/// <summary>Product identity, read once from the entry assembly's metadata (set in Directory.Build.props).</summary>
public static class AppInfo
{
    public const string Name = "Explo";
    public const string Tagline = "Next-generation spatial file explorer and storage intelligence platform.";
    /// <summary>The tagline in the interface language.</summary>
    public static string TaglineText => L.T("Next-generation spatial file explorer and storage intelligence platform.");

    /// <summary>Explo's own repository: its releases are where updates come from.</summary>
    public static readonly string? RepositoryUrl = "https://github.com/haiqon/Explo";

    public static string Version { get; }
    public static string Build { get; }
    public static string Commit { get; }

    static AppInfo()
    {
        var asm = Assembly.GetEntryAssembly() ?? typeof(AppInfo).Assembly;
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        int plus = info.IndexOf('+');                 // the SDK appends "+<SourceRevisionId>"
        Version = plus >= 0 ? info[..plus] : info;
        string? Meta(string key) => asm.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value;
        Build = Meta("ExploBuild") ?? "dev";
        Commit = Meta("ExploCommit") ?? "unknown";
    }
}
