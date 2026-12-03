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

    /// <summary>The desktop asks apps for less motion (Windows: "Animation effects" off; GNOME: animations off).</summary>
    bool PrefersReducedMotion => false;

    /// <summary>Explo runs with administrator rights (Windows: elevated by UAC).</summary>
    bool IsElevated => false;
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
/// <summary>Whether files can be put into a folder, asked without writing anything.</summary>
public interface IFolderAccess
{
    bool CanAddFiles(string folder);
}

public interface IFileClipboard
{
    bool SetFiles(IReadOnlyList<string> paths, bool cut);
    (IReadOnlyList<string> Paths, bool Cut)? GetFiles();
    /// <summary>
    /// Empties the clipboard after cut files were pasted, so a second paste does not look for them again. Does nothing
    /// when the clipboard changed since <paramref name="sequence"/> (it then holds something else).
    /// </summary>
    void Clear(uint sequence);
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
    public void Clear(uint sequence) { if (sequence == seq) { content = null; seq++; } }
    public uint Sequence => seq;
}

/// <summary>Developer tools found on this machine: a terminal, and VS Code when it is installed.</summary>
public static class DevTools
{
    static string? code; static bool codeLooked;

    public static string? FindOnPath(params string[] names)
    {
        foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (var n in names)
            {
                try { var p = Path.Combine(d.Trim('"'), n); if (File.Exists(p)) return p; }
                catch (ArgumentException) { }
            }
        return null;
    }

    /// <summary>VS Code's command-line launcher, when installed.</summary>
    public static string? VsCode
    {
        get
        {
            if (codeLooked) return code;
            codeLooked = true;
            code = OperatingSystem.IsWindows() ? FindOnPath("code.cmd", "code.exe") : FindOnPath("code");
            if (code == null && OperatingSystem.IsWindows())
            {
                var user = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Microsoft VS Code", "bin", "code.cmd");
                if (File.Exists(user)) code = user;
            }
            return code;
        }
    }

    /// <summary>Opens a folder (or a file) in VS Code. False when it is not installed or did not start.</summary>
    public static bool OpenInVsCode(string path)
    {
        if (VsCode is not { } c) return false;
        try
        {
            var psi = new ProcessStartInfo(c) { UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add(path);
            Process.Start(psi)?.Dispose();
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return false; }
    }

    /// <summary>
    /// A terminal in <paramref name="folder"/>: Windows Terminal or PowerShell on Windows; $TERMINAL or a known
    /// terminal elsewhere. False when none could be started.
    /// </summary>
    public static bool OpenTerminal(string folder)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (FindOnPath("wt.exe") is { } wt) { Start(wt, folder, "-d", folder); return true; }
                var ps = FindOnPath("pwsh.exe") ?? FindOnPath("powershell.exe") ?? "powershell.exe";
                Start(ps, folder, "-NoExit"); return true;
            }
            if (OperatingSystem.IsMacOS()) { Start("open", folder, "-a", "Terminal", folder); return true; }
            var term = Environment.GetEnvironmentVariable("TERMINAL") is { Length: > 0 } t ? t
                : FindOnPath("x-terminal-emulator", "gnome-terminal", "konsole", "xfce4-terminal", "kitty", "alacritty", "xterm");
            if (term == null) return false;
            Start(term, folder);
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return false; }
    }

    static void Start(string exe, string dir, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = dir };
        foreach (var a in args) psi.ArgumentList.Add(a);
        Process.Start(psi)?.Dispose();
    }
}
