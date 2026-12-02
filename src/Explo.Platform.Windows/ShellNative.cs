// Explo, MIT License. See LICENSE.
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Explo.Platform.Windows;

/// <summary>
/// One STA thread of its own for Shell calls (SHGetFileInfo, the system image list, IShellLink), which want an
/// initialized COM apartment; callers on any thread wait for the result with a timeout.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ShellWorker
{
    static readonly BlockingCollection<Action> Work = new();
    static readonly Thread Worker = Start();

    static Thread Start()
    {
        var t = new Thread(() =>
        {
            foreach (var a in Work.GetConsumingEnumerable())
                try { a(); } catch (Exception) { /* each call reports its own failure */ }
        }) { IsBackground = true, Name = "Explo shell" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return t;
    }

    /// <summary>Runs <paramref name="f"/> on the Shell thread; <paramref name="fallback"/> on failure or timeout.</summary>
    public static T Invoke<T>(Func<T> f, T fallback, int timeoutMs = 5000)
    {
        if (Thread.CurrentThread == Worker)
            try { return f(); } catch (Exception) { return fallback; }
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Work.Add(() =>
        {
            try { done.TrySetResult(f()); }
            catch (Exception) { done.TrySetResult(fallback); }
        });
        return done.Task.Wait(timeoutMs) ? done.Task.Result : fallback;
    }
}

/// <summary>Shell and GDI declarations shared by the Files-mode services.</summary>
[SupportedOSPlatform("windows")]
internal static class ShellNative
{
    public const uint SHGFI_ICON = 0x100, SHGFI_DISPLAYNAME = 0x200, SHGFI_TYPENAME = 0x400, SHGFI_SYSICONINDEX = 0x4000,
        SHGFI_USEFILEATTRIBUTES = 0x10;
    public const uint FILE_ATTRIBUTE_DIRECTORY = 0x10, FILE_ATTRIBUTE_NORMAL = 0x80;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct SHFILEINFOW
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr SHGetFileInfoW(string path, uint attributes, ref SHFILEINFOW info, uint size, uint flags);

    /// <summary>SHGetFileInfo's display name (localized: "Загрузки", "Local Disk (C:)"), or null.</summary>
    public static string? DisplayName(string path)
    {
        var fi = new SHFILEINFOW();
        if (SHGetFileInfoW(path, 0, ref fi, (uint)Marshal.SizeOf<SHFILEINFOW>(), SHGFI_DISPLAYNAME) == IntPtr.Zero) return null;
        return string.IsNullOrWhiteSpace(fi.szDisplayName) ? null : fi.szDisplayName;
    }

    public const int SHCNE_RENAMEITEM = 0x1, SHCNE_CREATE = 0x2, SHCNE_DELETE = 0x4, SHCNE_MKDIR = 0x8, SHCNE_RMDIR = 0x10,
        SHCNE_UPDATEDIR = 0x1000;
    public const uint SHCNF_PATHW = 0x5, SHCNF_FLUSH = 0x1000;

    [DllImport("shell32.dll")]
    static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    /// <summary>Tells the Shell a path changed, so open Explorer windows (and the Recycle Bin view) refresh. Best effort.</summary>
    public static void Notify(int eventId, string path)
    {
        var p = Marshal.StringToHGlobalUni(path);
        try { SHChangeNotify(eventId, SHCNF_PATHW | SHCNF_FLUSH, p, IntPtr.Zero); }
        catch (Exception) { }
        finally { Marshal.FreeHGlobal(p); }
    }
}
