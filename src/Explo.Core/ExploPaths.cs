// Explo, MIT License. See LICENSE.
namespace Explo.Core;

/// <summary>
/// Per-user folders. The state folder is, in order: EXPLO_STATE_DIR (tests, scripted runs); a "Data" folder
/// beside the executable when the portable marker sits there (the portable zip ships it); otherwise
/// %LOCALAPPDATA%\Explo (Windows) or ~/.local/share/Explo (Linux).
/// </summary>
public static class ExploPaths
{
    /// <summary>A file of this name beside Explo's executable makes the copy portable.</summary>
    public const string PortableMarker = "Explo.portable";

    public static string State { get; } = Create(Resolve(Environment.GetEnvironmentVariable("EXPLO_STATE_DIR"), AppContext.BaseDirectory,
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));

    /// <summary>True when this copy keeps its state beside itself.</summary>
    public static bool Portable => IsPortable(AppContext.BaseDirectory) && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("EXPLO_STATE_DIR"));

    public static bool IsPortable(string exeDir) => System.IO.File.Exists(Path.Combine(exeDir, PortableMarker));

    /// <summary>The state folder for the given environment value, executable folder and per-user data folder.</summary>
    public static string Resolve(string? env, string exeDir, string localAppData)
    {
        if (!string.IsNullOrWhiteSpace(env)) return env;
        if (IsPortable(exeDir)) return Path.Combine(exeDir, "Data");
        return Path.Combine(localAppData, "Explo");
    }

    static string Create(string dir)
    {
        try { Directory.CreateDirectory(dir); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return dir;
    }

    public static string File(string name) => Path.Combine(State, name);

    /// <summary>A sensible first folder to show: the user's home.</summary>
    public static string DefaultRoot => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
}
