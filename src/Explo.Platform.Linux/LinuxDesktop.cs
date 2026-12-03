// Explo, MIT License. See LICENSE.
using System.Diagnostics;
using System.Text;
using Explo.Shell;

namespace Explo.Platform.Linux;

/// <summary>Runs a desktop tool (xdg-open, dbus-send, wl-copy, xclip…) as its own process, with a time limit.</summary>
static class Tool
{
    public static string? Find(string name) => DevTools.FindOnPath(name);

    /// <summary>Exit code and standard output; null when it could not start or took too long.</summary>
    public static (int Code, string Out)? Run(string exe, IEnumerable<string> args, string? input = null, int timeoutMs = 2000)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = input != null, StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi);
            if (p == null) return null;
            if (input != null) { p.StandardInput.Write(input); p.StandardInput.Close(); }
            var output = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch (InvalidOperationException) { } return null; }
            return (p.ExitCode, output.Wait(timeoutMs) ? output.Result : "");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return null; }
    }

    public static bool Start(string exe, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            Process.Start(psi)?.Dispose();
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return false; }
    }
}

/// <summary>file:// URIs as file managers write them (RFC 8089: UTF-8, percent-encoded).</summary>
public static class FileUri
{
    public static string From(string path)
    {
        var sb = new StringBuilder("file://");
        foreach (var b in Encoding.UTF8.GetBytes(path))
        {
            char c = (char)b;
            bool plain = b < 0x80 && (char.IsAsciiLetterOrDigit(c) || "/-_.~!$&'()*+,;=:@".Contains(c));
            if (plain) sb.Append(c); else sb.Append('%').Append(b.ToString("X2"));
        }
        return sb.ToString();
    }

    /// <summary>The local path of a file:// URI (with or without a host part), or null.</summary>
    public static string? ToPath(string uri)
    {
        uri = uri.Trim();
        if (!uri.StartsWith("file://", StringComparison.OrdinalIgnoreCase)) return null;
        var rest = uri[7..];
        if (!rest.StartsWith('/'))
        {
            int slash = rest.IndexOf('/');
            if (slash < 0) return null;
            var host = rest[..slash];
            if (host.Length > 0 && host != "localhost") return null;   // another machine's file
            rest = rest[slash..];
        }
        var bytes = new List<byte>(rest.Length);
        for (int i = 0; i < rest.Length; i++)
        {
            if (rest[i] == '%' && i + 2 < rest.Length && IsHex(rest[i + 1]) && IsHex(rest[i + 2]))
            {
                bytes.Add(Convert.ToByte(rest.Substring(i + 1, 2), 16));
                i += 2;
            }
            else bytes.AddRange(Encoding.UTF8.GetBytes(rest[i].ToString()));
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    static bool IsHex(char c) => char.IsAsciiHexDigit(c);
}

/// <summary>
/// The formats file managers put files on the clipboard in: GNOME, Cinnamon, MATE and Xfce read
/// <c>x-special/gnome-copied-files</c> ("copy" or "cut", then one URI per line); KDE reads
/// <c>text/uri-list</c> with <c>application/x-kde-cutselection</c> = "1" for a cut.
/// </summary>
public static class ClipboardFormats
{
    public const string Gnome = "x-special/gnome-copied-files", UriList = "text/uri-list", KdeCut = "application/x-kde-cutselection";

    public static string ToGnome(IReadOnlyList<string> paths, bool cut) => (cut ? "cut" : "copy") + "\n" + string.Join("\n", paths.Select(FileUri.From));

    public static (IReadOnlyList<string> Paths, bool Cut)? FromGnome(string text)
    {
        var lines = text.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 2 || lines[0] is not ("copy" or "cut")) return null;
        var paths = lines.Skip(1).Select(FileUri.ToPath).Where(p => p != null).Cast<string>().ToList();
        return paths.Count == 0 ? null : (paths, lines[0] == "cut");
    }

    public static string ToUriList(IReadOnlyList<string> paths) => string.Join("\r\n", paths.Select(FileUri.From)) + "\r\n";

    public static IReadOnlyList<string>? FromUriList(string text)
    {
        var paths = text.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries)
                        .Where(l => !l.StartsWith('#')).Select(FileUri.ToPath).Where(p => p != null).Cast<string>().ToList();
        return paths.Count == 0 ? null : paths;
    }
}

/// <summary>
/// Opening, revealing: xdg-open for files and folders; "Show in folder" asks the file manager over D-Bus
/// (org.freedesktop.FileManager1.ShowItems, which Nautilus, Dolphin, Nemo, Caja and Thunar answer) to
/// select the item, and opens the folder when no file manager answers.
/// </summary>
public sealed class LinuxShellService : IShellService
{
    // GNOME and desktops built on its settings: org.gnome.desktop.interface enable-animations. Read once.
    static readonly Lazy<bool> reducedMotion = new(() =>
        Tool.Find("gsettings") is { } g && Tool.Run(g, new[] { "get", "org.gnome.desktop.interface", "enable-animations" }) is { Code: 0 } r
        && r.Out.Trim() == "false");
    public bool PrefersReducedMotion => reducedMotion.Value;

    public void Open(string path)
    {
        if (Tool.Find("xdg-open") is { } x) Tool.Start(x, path);
    }

    public void Reveal(string path)
    {
        if (Tool.Find("dbus-send") is { } dbus)
        {
            var r = Tool.Run(dbus, new[]
            {
                "--session", "--print-reply", "--dest=org.freedesktop.FileManager1", "--type=method_call",
                "/org/freedesktop/FileManager1", "org.freedesktop.FileManager1.ShowItems",
                "array:string:" + FileUri.From(path), "string:",
            }, timeoutMs: 3000);
            if (r is { Code: 0 }) return;
        }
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

/// <summary>
/// The system file clipboard through wl-clipboard (Wayland) or xclip (X11), run as processes. Files copied in
/// Explo paste in the desktop's file manager and the other way round. KDE gets text/uri-list (its cut flag
/// is a second format these tools can't set at once, so a cut made here is remembered by Explo itself).
/// </summary>
public sealed class LinuxClipboard : IFileClipboard
{
    readonly bool wayland;
    readonly string copyExe, pasteExe;
    readonly bool kde = (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "").Contains("KDE", StringComparison.OrdinalIgnoreCase);
    (string Text, bool Cut)? ownCut;
    uint seq;
    string lastSeen = "";
    long lastCheck;

    LinuxClipboard(bool wayland, string copy, string paste) { this.wayland = wayland; copyExe = copy; pasteExe = paste; }

    /// <summary>The clipboard for this session, or null when neither tool is installed (Explo then keeps its own).</summary>
    public static LinuxClipboard? TryCreate()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))
            && Tool.Find("wl-copy") is { } wc && Tool.Find("wl-paste") is { } wp) return new LinuxClipboard(true, wc, wp);
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) && Tool.Find("xclip") is { } xc) return new LinuxClipboard(false, xc, xc);
        return null;
    }

    public bool SetFiles(IReadOnlyList<string> paths, bool cut)
    {
        string type = kde ? ClipboardFormats.UriList : ClipboardFormats.Gnome;
        string text = kde ? ClipboardFormats.ToUriList(paths) : ClipboardFormats.ToGnome(paths, cut);
        var args = wayland ? new[] { "--type", type } : new[] { "-selection", "clipboard", "-t", type, "-i" };
        var r = Tool.Run(copyExe, args, text, 3000);
        if (r is not { Code: 0 }) return false;
        ownCut = kde && cut ? (text, true) : null;
        seq++;
        lastSeen = text;
        return true;
    }

    public void Clear(uint sequence)
    {
        lastCheck = 0;   // look again now, not at the last answer
        if (Sequence == sequence) SetFiles(Array.Empty<string>(), false);
    }

    string[] Types()
    {
        var r = wayland ? Tool.Run(pasteExe, new[] { "--list-types" }) : Tool.Run(pasteExe, new[] { "-selection", "clipboard", "-t", "TARGETS", "-o" });
        return r is { Code: 0 } ? r.Value.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : Array.Empty<string>();
    }

    string? Read(string type)
    {
        var r = wayland ? Tool.Run(pasteExe, new[] { "--no-newline", "--type", type }) : Tool.Run(pasteExe, new[] { "-selection", "clipboard", "-t", type, "-o" });
        return r is { Code: 0 } ? r.Value.Out : null;
    }

    public (IReadOnlyList<string> Paths, bool Cut)? GetFiles()
    {
        var types = Types();
        if (types.Contains(ClipboardFormats.Gnome) && Read(ClipboardFormats.Gnome) is { } g && ClipboardFormats.FromGnome(g) is { } gf) return gf;
        if (types.Contains(ClipboardFormats.UriList) && Read(ClipboardFormats.UriList) is { } u && ClipboardFormats.FromUriList(u) is { } list)
        {
            bool cut = (types.Contains(ClipboardFormats.KdeCut) && Read(ClipboardFormats.KdeCut)?.Trim() == "1")
                       || (ownCut is { } oc && oc.Text.Replace("\r", "").Trim() == u.Replace("\r", "").Trim());
            return (list, cut);
        }
        return null;
    }

    /// <summary>Changes when the clipboard's files change (checked at most twice a second).</summary>
    public uint Sequence
    {
        get
        {
            long now = Environment.TickCount64;
            if (now - lastCheck < 500) return seq;
            lastCheck = now;
            var types = Types();
            string text = types.Contains(ClipboardFormats.Gnome) ? Read(ClipboardFormats.Gnome) ?? ""
                        : types.Contains(ClipboardFormats.UriList) ? Read(ClipboardFormats.UriList) ?? "" : string.Join(",", types);
            if (text != lastSeen) { lastSeen = text; seq++; }
            return seq;
        }
    }
}
