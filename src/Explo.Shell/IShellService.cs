// Explo, MIT License. See LICENSE.
using System.Diagnostics;

namespace Explo.Shell;

/// <summary>
/// Operating-system file manager integration. Shared code depends only on this interface; the Windows
/// backend (Explo.Platform.Windows) adds Recycle Bin, Explorer selection and Shell menus.
/// </summary>
public interface IShellService
{
    void Open(string pathOrUrl);
    /// <summary>Shows the item selected in the system file manager.</summary>
    void Reveal(string path);
    /// <summary>Moves to the Recycle Bin / Trash. Returns false when not supported or refused.</summary>
    bool MoveToTrash(string path);
    bool SupportsTrash { get; }
}

/// <summary>Cross-platform defaults: open with the desktop's default handler, reveal = open the parent folder.</summary>
public sealed class DefaultShellService : IShellService
{
    public void Open(string pathOrUrl)
    {
        try
        {
            if (OperatingSystem.IsLinux()) Process.Start(new ProcessStartInfo("xdg-open") { ArgumentList = { pathOrUrl }, UseShellExecute = false });
            else Process.Start(new ProcessStartInfo(pathOrUrl) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { }
    }

    public void Reveal(string path)
    {
        var dir = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
        if (dir != null) Open(dir);
    }

    public bool SupportsTrash => false;
    public bool MoveToTrash(string path) => false;
}
