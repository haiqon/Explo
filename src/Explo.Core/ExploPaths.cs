// Explo, MIT License. See LICENSE.
namespace Explo.Core;

/// <summary>Per-user folders. EXPLO_STATE_DIR overrides the state folder (tests, portable runs).</summary>
public static class ExploPaths
{
    public static string State { get; } = Resolve();

    static string Resolve()
    {
        var env = Environment.GetEnvironmentVariable("EXPLO_STATE_DIR");
        string dir = !string.IsNullOrWhiteSpace(env)
            ? env
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Explo");
        try { Directory.CreateDirectory(dir); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return dir;
    }

    public static string File(string name) => Path.Combine(State, name);

    /// <summary>A sensible first folder to show: the user's home.</summary>
    public static string DefaultRoot => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
}
