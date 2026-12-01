// Explo, MIT License. See LICENSE.
namespace Explo.Plugins;

/// <summary>
/// Contract for Explo plugins. Draft: plugins are not loaded yet; the loader and sandboxing rules
/// will be designed before any third-party code runs inside Explo.
/// </summary>
public interface IExploPlugin
{
    string Id { get; }
    string DisplayName { get; }
    Version Version { get; }
    void Initialize(IPluginHost host);
}

public interface IPluginHost
{
    string ApiVersion { get; }
    void Log(string message);
}
