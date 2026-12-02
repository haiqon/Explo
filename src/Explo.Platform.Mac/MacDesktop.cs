// Explo, MIT License. See LICENSE.
// macOS integration through the system's own tools, run as processes: `open` (Launch Services), Finder via
// `osascript` (trash with Put Back, reveal) and `defaults` (accessibility settings). No native code to build.
using System.Diagnostics;
using System.Text;
using Explo.Core;
using Explo.FileSystem;
using Explo.Shell;

namespace Explo.Platform.Mac;

/// <summary>Runs a system tool with a time limit.</summary>
static class Tool
{
    /// <summary>Exit code, standard output and error; null when it could not start or took too long.</summary>
    public static (int Code, string Out, string Err)? Run(string exe, IEnumerable<string> args, int timeoutMs = 5000)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi);
            if (p == null) return null;
            var output = p.StandardOutput.ReadToEndAsync();
            var error = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch (InvalidOperationException) { } return null; }
            return (p.ExitCode, output.Wait(timeoutMs) ? output.Result : "", error.Wait(timeoutMs) ? error.Result : "");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return null; }
    }

    public static void Start(string exe, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            Process.Start(psi)?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { }
    }

    /// <summary>A string as an AppleScript literal.</summary>
    public static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}

/// <summary>Open with the default app, reveal in Finder, and the "Reduce motion" accessibility setting.</summary>
public sealed class MacShellService : IShellService
{
    // System Settings → Accessibility → Display → Reduce motion. Read once.
    static readonly Lazy<bool> reducedMotion = new(() =>
        Tool.Run("/usr/bin/defaults", new[] { "read", "com.apple.universalaccess", "reduceMotion" }) is { Code: 0 } r && r.Out.Trim() == "1");
    public bool PrefersReducedMotion => reducedMotion.Value;

    public void Open(string path) => Tool.Start("/usr/bin/open", path);

    /// <summary>Finder opens the enclosing folder with the item selected.</summary>
    public void Reveal(string path) => Tool.Start("/usr/bin/open", "-R", path);

    public bool CanOpenWith => false;
    public void OpenWith(string path, IntPtr owner) => throw new PlatformNotSupportedException();
    public bool CanShowProperties => true;
    /// <summary>Finder's Get Info window.</summary>
    public void ShowProperties(string path, IntPtr owner) =>
        Tool.Start("/usr/bin/osascript", "-e", $"tell application \"Finder\" to open information window of (POSIX file {Tool.Quote(path)} as alias)",
                   "-e", "tell application \"Finder\" to activate");
    public bool CanShowContextMenu => false;
    public ShellMenuResult ShowContextMenu(IReadOnlyList<string> paths, bool background, IntPtr owner, int x, int y, bool extended) => default;
}

/// <summary>
/// The Trash through Finder, so trashed items keep Finder's Put Back. Finder answers with where it put the item,
/// which is what undo moves back. The first use asks the user to let Explo control Finder (Automation).
/// </summary>
public sealed class MacTrash : ITrash
{
    public string DisplayName => L.T("Trash");

    public bool CanTrash(string path) => NameRules.Exists(path);

    public TrashToken MoveToTrash(string path)
    {
        bool dir = Directory.Exists(path);
        var r = Tool.Run("/usr/bin/osascript", new[]
        {
            "-e", $"tell application \"Finder\" to set t to delete (POSIX file {Tool.Quote(path)} as alias)",
            "-e", "POSIX path of (t as alias)",
        }, 30_000);
        if (r is not { Code: 0 } ok) throw new IOException(r is { } f && f.Err.Trim().Length > 0 ? f.Err.Trim() : L.T("Finder did not move the item to the Trash."));
        string stored = ok.Out.Trim();
        if (stored.Length > 1 && stored.EndsWith('/')) stored = stored[..^1];
        return new TrashToken(path, stored, null, DateTime.UtcNow, dir);
    }

    public bool Restore(TrashToken token)
    {
        if (NameRules.Exists(token.OriginalPath) || !NameRules.Exists(token.StoredPath)) return false;
        try
        {
            if (token.IsDirectory) Directory.Move(token.StoredPath, token.OriginalPath);
            else File.Move(token.StoredPath, token.OriginalPath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
