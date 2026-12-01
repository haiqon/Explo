// Explo, MIT License. See LICENSE.
using System.Diagnostics;

namespace Explo.Shell;

/// <summary>
/// Operating-system file manager integration. Shared code depends only on this interface; the Windows
/// backend (Explo.Platform.Windows) adds Open With, the Properties sheet and the native context menu.
/// Capabilities a platform lacks report false, and the UI does not offer them.
/// </summary>
public interface IShellService
{
    void Open(string path);
    /// <summary>Shows the item selected in the system file manager.</summary>
    void Reveal(string path);

    bool CanOpenWith { get; }
    void OpenWith(string path, IntPtr owner);

    bool CanShowProperties { get; }
    void ShowProperties(string path, IntPtr owner);

    bool CanShowContextMenu { get; }
    /// <summary>
    /// Shows the system's context menu for items (or, with <paramref name="background"/>, for the open space of one
    /// folder) at a screen point and runs what is picked. Verbs the app handles itself so they can be undone
    /// (<c>delete</c>, <c>rename</c>) are not run: the one picked is returned instead.
    /// </summary>
    ShellMenuResult ShowContextMenu(IReadOnlyList<string> paths, bool background, IntPtr owner, int screenX, int screenY, bool extended);
}

public readonly record struct ShellMenuResult(bool Shown, string? InterceptedVerb);

/// <summary>Cross-platform defaults: open with the desktop's default handler, reveal = open the parent folder.</summary>
public sealed class DefaultShellService : IShellService
{
    public void Open(string path)
    {
        try
        {
            if (OperatingSystem.IsLinux()) Process.Start(new ProcessStartInfo("xdg-open") { ArgumentList = { path }, UseShellExecute = false });
            else Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { }
    }

    public void Reveal(string path)
    {
        var dir = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
        if (dir != null) Open(dir);
    }

    public bool CanOpenWith => false;
    public void OpenWith(string path, IntPtr owner) => throw new PlatformNotSupportedException();
    public bool CanShowProperties => false;
    public void ShowProperties(string path, IntPtr owner) => throw new PlatformNotSupportedException();
    public bool CanShowContextMenu => false;
    public ShellMenuResult ShowContextMenu(IReadOnlyList<string> paths, bool background, IntPtr owner, int x, int y, bool extended) => default;
}

/// <summary>Files on the clipboard, with Explorer's cut/copy flag.</summary>
public interface IFileClipboard
{
    bool SetFiles(IReadOnlyList<string> paths, bool cut);
    (IReadOnlyList<string> Paths, bool Cut)? GetFiles();
    /// <summary>Changes whenever the clipboard changes (to notice another program's copy).</summary>
    uint Sequence { get; }
}

/// <summary>A clipboard inside Explo only: the fallback where no system file clipboard backend exists.</summary>
public sealed class InProcessClipboard : IFileClipboard
{
    (IReadOnlyList<string>, bool)? content;
    uint seq;
    public bool SetFiles(IReadOnlyList<string> paths, bool cut) { content = (paths.ToArray(), cut); seq++; return true; }
    public (IReadOnlyList<string> Paths, bool Cut)? GetFiles() => content;
    public uint Sequence => seq;
}
