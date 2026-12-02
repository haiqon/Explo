// Explo, MIT License. See LICENSE.
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using System.Text;
using Explo.Shell;

namespace Explo.Platform.Windows;

/// <summary>
/// Reads .lnk shortcuts through the Shell's ShellLink object (on <see cref="ShellWorker"/>'s STA thread). The
/// shortcut is only loaded, never resolved: resolving can search the disk or show UI.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsLinkResolver : ILinkResolver
{
    /// <summary>
    /// The target path, or null when the shortcut can't be read, has no file-system target (a shell: or virtual
    /// folder target) or its local target is gone. A UNC target is returned without touching the network.
    /// </summary>
    public string? Target(string lnkPath)
    {
        var target = RawTarget(lnkPath);
        if (target is null) return null;
        if (target.StartsWith(@"\\")) return target;
        return File.Exists(target) || Directory.Exists(target) ? target : null;
    }

    /// <summary>The path stored in the shortcut, whether or not it still exists.</summary>
    internal static string? RawTarget(string lnkPath) => ShellWorker.Invoke(() =>
    {
        object? link = null;
        try
        {
            link = new ShellLink();
            ((IPersistFile)link).Load(lnkPath, 0);   // STGM_READ
            var sb = new StringBuilder(32768);
            if (((IShellLinkW)link).GetPath(sb, sb.Capacity, IntPtr.Zero, 0) != 0) return null;   // S_FALSE: no path
            var path = sb.ToString();
            return string.IsNullOrWhiteSpace(path) ? null : Environment.ExpandEnvironmentVariables(path);
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or FileNotFoundException) { return null; }
        finally { if (link != null) Marshal.ReleaseComObject(link); }
    }, (string?)null);

    /// <summary>Writes a shortcut to <paramref name="target"/> (used by tests and "Create shortcut").</summary>
    internal static void Create(string lnkPath, string target, string? description = null)
    {
        var ok = ShellWorker.Invoke(() =>
        {
            object link = new ShellLink();
            try
            {
                var sl = (IShellLinkW)link;
                Marshal.ThrowExceptionForHR(sl.SetPath(target));
                if (Path.GetDirectoryName(target) is { } dir) sl.SetWorkingDirectory(dir);
                if (description != null) sl.SetDescription(description);
                ((IPersistFile)link).Save(lnkPath, true);
                return true;
            }
            finally { Marshal.ReleaseComObject(link); }
        }, false);
        if (!ok) throw new IOException($"Could not write the shortcut \"{lnkPath}\".");
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    class ShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int cch, IntPtr findData, uint flags);
        [PreserveSig] int GetIDList(out IntPtr pidl);
        [PreserveSig] int SetIDList(IntPtr pidl);
        [PreserveSig] int GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int cch);
        [PreserveSig] int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int cch);
        [PreserveSig] int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        [PreserveSig] int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int cch);
        [PreserveSig] int SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        [PreserveSig] int GetHotkey(out short hotkey);
        [PreserveSig] int SetHotkey(short hotkey);
        [PreserveSig] int GetShowCmd(out int cmd);
        [PreserveSig] int SetShowCmd(int cmd);
        [PreserveSig] int GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int cch, out int index);
        [PreserveSig] int SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        [PreserveSig] int SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        [PreserveSig] int Resolve(IntPtr hwnd, uint flags);
        [PreserveSig] int SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }
}
