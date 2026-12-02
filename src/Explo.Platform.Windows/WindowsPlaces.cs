// Explo, MIT License. See LICENSE.
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Explo.Shell;
using Microsoft.Win32;

namespace Explo.Platform.Windows;

/// <summary>
/// The navigation pane's places on Windows: known folders (with the Shell's localized names), OneDrive, the
/// drives of "This PC", the user's network locations and a server's shares. Nothing here waits on an
/// unreachable network drive or server for more than a moment.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsPlaces : IShellPlaces
{
    static readonly Guid[] Known =
    {
        new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641"),   // Desktop
        new("374DE290-123F-4565-9164-39C4925E467B"),   // Downloads
        new("FDD39AD0-238F-46AF-ADB4-6C85480369C7"),   // Documents
        new("33E28130-4E1E-4676-835A-98395C3BC3BB"),   // Pictures
        new("4BD8D571-6D19-48D3-BE97-422220080E43"),   // Music
        new("18989B1D-99B5-455B-841C-AB7C74E4DDFC"),   // Videos
    };
    static readonly Guid SkyDrive = new("A52BBA46-E9E1-435F-B3D9-28DAA648C0F6");

    /// <summary>How long one drive may take to answer (label, readiness, space) before it is shown as not ready.</summary>
    public static TimeSpan DriveTimeout { get; set; } = TimeSpan.FromSeconds(1.5);

    public IReadOnlyList<NavPlace> KnownFolders()
    {
        var list = new List<NavPlace>();
        foreach (var id in Known)
        {
            if (KnownFolderPath(id) is not { } path || !Directory.Exists(path)) continue;
            list.Add(new NavPlace(ShellWorker.Invoke(() => ShellNative.DisplayName(path), null) ?? Path.GetFileName(path), path, PlaceKind.KnownFolder));
        }
        foreach (var (name, path) in OneDriveFolders())
            list.Add(new NavPlace(name, path, PlaceKind.OneDrive));
        return list;
    }

    /// <summary>
    /// OneDrive folders of the signed-in accounts (personal and work or school), from OneDrive's own registry
    /// settings; the OneDrive known folder when those are missing. Named like Explorer: the folder's own name
    /// ("OneDrive", "OneDrive - Contoso").
    /// </summary>
    static List<(string Name, string Path)> OneDriveFolders()
    {
        var found = new List<(string, string)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            path = Path.TrimEndingDirectorySeparator(path);
            if (!Directory.Exists(path) || !seen.Add(path)) return;
            found.Add((Path.GetFileName(path), path));
        }
        try
        {
            using var accounts = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\OneDrive\Accounts");
            if (accounts != null)
            {
                // "Personal" first, then "Business1", "Business2"…
                foreach (var name in accounts.GetSubKeyNames().OrderBy(n => n.StartsWith("Personal", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(n => n, StringComparer.OrdinalIgnoreCase))
                {
                    using var k = accounts.OpenSubKey(name);
                    Add(k?.GetValue("UserFolder") as string);
                }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        if (found.Count == 0) Add(KnownFolderPath(SkyDrive));
        return found;
    }

    static string? KnownFolderPath(Guid id)
    {
        if (SHGetKnownFolderPath(id, 0, IntPtr.Zero, out var p) < 0 || p == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUni(p); }
        finally { Marshal.FreeCoTaskMem(p); }
    }

    public IReadOnlyList<NavPlace> Drives()
    {
        DriveInfo[] drives;
        try { drives = DriveInfo.GetDrives(); }
        catch (IOException) { return Array.Empty<NavPlace>(); }
        var wanted = drives.Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.CDRom or DriveType.Network).ToArray();
        // Every drive is asked at once on a thread of its own; one that hasn't answered by the deadline (a
        // disconnected network drive, a spinning-up optical disc) is listed as not ready.
        var tasks = wanted.Select(d => Task.Factory.StartNew(() => Query(d), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        var deadline = DateTime.UtcNow + DriveTimeout;
        var list = new List<NavPlace>(wanted.Length);
        for (int i = 0; i < wanted.Length; i++)
        {
            var left = deadline - DateTime.UtcNow;
            bool done = left > TimeSpan.Zero ? tasks[i].Wait(left) : tasks[i].IsCompleted;
            list.Add(done && tasks[i].Status == TaskStatus.RanToCompletion ? tasks[i].Result : Fallback(wanted[i]));
        }
        return list;
    }

    static NavPlace Query(DriveInfo d)
    {
        var root = d.Name;
        var kind = d.DriveType == DriveType.Network ? PlaceKind.NetworkDrive : PlaceKind.Drive;
        bool ready = d.IsReady;
        long? total = null, free = null;
        string? label = null;
        if (ready)
        {
            try { total = d.TotalSize; free = d.AvailableFreeSpace; label = d.VolumeLabel; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ready = false; }
        }
        // The Shell's name is localized and matches Explorer ("Local Disk (C:)", "DVD RW Drive (E:)",
        // "share (\\server) (Z:)").
        var name = ShellNative.DisplayName(root) ?? FallbackName(d, label);
        return new NavPlace(name, root, kind, total, free, ready);
    }

    static NavPlace Fallback(DriveInfo d) =>
        new(FallbackName(d, null), d.Name, d.DriveType == DriveType.Network ? PlaceKind.NetworkDrive : PlaceKind.Drive, Ready: false);

    /// <summary>Used only when the Shell gives no name: not localized.</summary>
    static string FallbackName(DriveInfo d, string? label)
    {
        var letter = d.Name.TrimEnd('\\');
        if (!string.IsNullOrWhiteSpace(label)) return $"{label} ({letter})";
        if (d.DriveType == DriveType.Network && RemoteName(letter) is { } unc)
        {
            int cut = unc.LastIndexOf('\\');
            return cut > 2 ? $"{unc[(cut + 1)..]} ({unc[..cut]}) ({letter})" : $"{unc} ({letter})";
        }
        var type = d.DriveType switch
        {
            DriveType.Fixed => "Local Disk",
            DriveType.Removable => "USB Drive",
            DriveType.CDRom => "CD Drive",
            DriveType.Network => "Network Drive",
            _ => "Drive",
        };
        return $"{type} ({letter})";
    }

    /// <summary>The UNC path a mapped drive letter stands for (from the remembered connection; no network access).</summary>
    static string? RemoteName(string letter)
    {
        var sb = new StringBuilder(512);
        int len = sb.Capacity;
        return WNetGetConnectionW(letter, sb, ref len) == 0 ? sb.ToString() : null;
    }

    public IReadOnlyList<NavPlace> NetworkLocations()
    {
        var list = new List<NavPlace>();
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "Network Shortcuts");
        if (!Directory.Exists(folder)) return list;
        try
        {
            // A network location is a folder holding target.lnk (and a desktop.ini), or a plain .lnk.
            foreach (var dir in Directory.EnumerateDirectories(folder))
            {
                var lnk = Path.Combine(dir, "target.lnk");
                if (File.Exists(lnk) && WindowsLinkResolver.RawTarget(lnk) is { } t && t.StartsWith(@"\\"))
                    list.Add(new NavPlace(Path.GetFileName(dir), t, PlaceKind.NetworkLocation, Ready: true));
            }
            foreach (var lnk in Directory.EnumerateFiles(folder, "*.lnk"))
                if (WindowsLinkResolver.RawTarget(lnk) is { } t && t.StartsWith(@"\\"))
                    list.Add(new NavPlace(Path.GetFileNameWithoutExtension(lnk), t, PlaceKind.NetworkLocation, Ready: true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return list;
    }

    /// <summary>How long <see cref="SharesOf"/> waits for a server before giving up.</summary>
    public static TimeSpan ShareTimeout { get; set; } = TimeSpan.FromSeconds(5);

    public IReadOnlyList<string> SharesOf(string server, CancellationToken ct)
    {
        var name = server.Trim().TrimEnd('\\');
        if (name.Length == 0 || ct.IsCancellationRequested) return Array.Empty<string>();
        if (!name.StartsWith(@"\\")) name = @"\\" + name.TrimStart('\\');
        // NetShareEnum can't be cancelled; it runs on a thread of its own and is abandoned on timeout or cancel.
        var task = Task.Factory.StartNew(() => Enumerate(name), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try { return task.Wait((int)ShareTimeout.TotalMilliseconds, ct) ? task.Result : Array.Empty<string>(); }
        catch (OperationCanceledException) { return Array.Empty<string>(); }
        catch (AggregateException) { return Array.Empty<string>(); }
    }

    static IReadOnlyList<string> Enumerate(string server)
    {
        var shares = new List<string>();
        int resume = 0;
        int rc;
        do
        {
            rc = NetShareEnum(server, 1, out var buf, -1, out int read, out _, ref resume);
            try
            {
                if (rc != 0 && rc != ErrorMoreData) break;
                int size = Marshal.SizeOf<SHARE_INFO_1>();
                for (int i = 0; i < read; i++)
                {
                    var info = Marshal.PtrToStructure<SHARE_INFO_1>(buf + i * size);
                    // Disk shares only: no printers, IPC$, or hidden and administrative shares (C$, ADMIN$).
                    if ((info.shi1_type & 0xFF) != StypeDiskTree || (info.shi1_type & StypeSpecial) != 0) continue;
                    if (string.IsNullOrEmpty(info.shi1_netname) || info.shi1_netname.EndsWith('$')) continue;
                    shares.Add(info.shi1_netname);
                }
            }
            finally { if (buf != IntPtr.Zero) NetApiBufferFree(buf); }
        } while (rc == ErrorMoreData);
        shares.Sort(StringComparer.OrdinalIgnoreCase);
        return shares;
    }

    const int ErrorMoreData = 234;
    const uint StypeDiskTree = 0, StypeSpecial = 0x80000000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHARE_INFO_1
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string shi1_netname;
        public uint shi1_type;
        [MarshalAs(UnmanagedType.LPWStr)] public string shi1_remark;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    static extern int NetShareEnum(string server, int level, out IntPtr buf, int prefMaxLen, out int entriesRead, out int totalEntries, ref int resume);
    [DllImport("netapi32.dll")]
    static extern int NetApiBufferFree(IntPtr buf);
    [DllImport("shell32.dll")]
    static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    static extern int WNetGetConnectionW(string local, StringBuilder remote, ref int length);
}
