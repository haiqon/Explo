// Explo, MIT License. See LICENSE.
namespace Explo.Core;

/// <summary>
/// Registry of platform backends. Shared code asks for a service by interface; the app registers the
/// Windows (or, later, Linux) implementation at start-up, and cross-platform defaults fill the gaps.
/// </summary>
public static class PlatformServices
{
    static readonly Dictionary<Type, object> services = new();

    public static void Register<T>(T service) where T : class { lock (services) services[typeof(T)] = service; }

    public static T? Get<T>() where T : class { lock (services) return services.TryGetValue(typeof(T), out var s) ? (T)s : null; }

    public static string Name =>
        OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsLinux() ? "Linux" : OperatingSystem.IsMacOS() ? "macOS" : "Unknown";
}
