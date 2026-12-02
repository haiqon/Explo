// Explo, MIT License. See LICENSE.
using System.Runtime.Versioning;
using Explo.Core;
using Explo.FileSystem;
using Explo.Shell;

namespace Explo.Platform.Windows;

/// <summary>
/// The whole Recycle Bin of the current user, read straight from each local drive's $Recycle.Bin\&lt;SID&gt;
/// folder: a $I record (original path, deletion time, size) beside the $R data it describes. Restore moves the
/// data back and removes the record, as Explorer does; other users' bins are never read.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsRecycleBin : IRecycleBin
{
    public IReadOnlyList<BinItem> List()
    {
        var items = new List<BinItem>();
        if (WindowsTrash.Sid.Length == 0) return items;
        DriveInfo[] drives;
        try { drives = DriveInfo.GetDrives(); }
        catch (IOException) { return items; }
        foreach (var d in drives)
        {
            if (d.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;
            try
            {
                if (!d.IsReady) continue;
                var bin = Path.Combine(d.RootDirectory.FullName, "$Recycle.Bin", WindowsTrash.Sid);
                if (!Directory.Exists(bin)) continue;
                foreach (var info in new DirectoryInfo(bin).EnumerateFiles("$I*"))
                {
                    if (WindowsTrash.ReadInfo(info.FullName) is not var (original, deleted, size)) continue;
                    var data = Path.Combine(bin, "$R" + info.Name[2..]);
                    bool dir = Directory.Exists(data);
                    if (!dir && !File.Exists(data)) continue;   // a stale record without its data
                    var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(original));
                    items.Add(new BinItem(name.Length > 0 ? name : original, original, deleted, size, dir, data));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { /* an unreadable bin is skipped */ }
        }
        items.Sort((a, b) => b.DeletedUtc.CompareTo(a.DeletedUtc));
        return items;
    }

    public string Restore(BinItem item)
    {
        var info = InfoPathOf(item);
        bool dir = Directory.Exists(item.DataPath);
        if (!dir && !File.Exists(item.DataPath)) throw new IOException(L.T("The item is no longer there."));
        var original = Path.GetFullPath(item.OriginalPath);
        var parent = Path.GetDirectoryName(original);
        var name = Path.GetFileName(original);
        if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(name)) throw Failed(item, null);
        string target;
        try
        {
            Directory.CreateDirectory(parent);
            target = NameRules.Unique(parent, name);
            if (dir) Directory.Move(item.DataPath, target);
            else File.Move(item.DataPath, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw Failed(item, ex);
        }
        try { File.Delete(info); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        ShellNative.Notify(dir ? ShellNative.SHCNE_RMDIR : ShellNative.SHCNE_DELETE, item.DataPath);
        ShellNative.Notify(dir ? ShellNative.SHCNE_MKDIR : ShellNative.SHCNE_CREATE, target);
        ShellNative.Notify(ShellNative.SHCNE_UPDATEDIR, Path.GetDirectoryName(item.DataPath)!);
        return target;
    }

    public void Delete(BinItem item)
    {
        var info = InfoPathOf(item);
        bool dir = Directory.Exists(item.DataPath);
        if (dir) DeleteTree(item.DataPath);
        else if (File.Exists(item.DataPath))
        {
            File.SetAttributes(item.DataPath, FileAttributes.Normal);
            File.Delete(item.DataPath);
        }
        if (File.Exists(info)) File.Delete(info);
        ShellNative.Notify(dir ? ShellNative.SHCNE_RMDIR : ShellNative.SHCNE_DELETE, item.DataPath);
        ShellNative.Notify(ShellNative.SHCNE_UPDATEDIR, Path.GetDirectoryName(item.DataPath)!);
    }

    static void DeleteTree(string path)
    {
        try { Directory.Delete(path, true); }
        catch (UnauthorizedAccessException)
        {
            // Read-only items stop Directory.Delete; clear the attribute and try once more.
            foreach (var e in new DirectoryInfo(path).EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
                if ((e.Attributes & FileAttributes.ReadOnly) != 0 && (e.Attributes & FileAttributes.ReparsePoint) == 0) e.Attributes &= ~FileAttributes.ReadOnly;
            Directory.Delete(path, true);
        }
    }

    /// <summary>
    /// The $I record beside an item's $R data. Refuses any path that is not a $R entry directly inside the current
    /// user's own bin folder, so a forged <see cref="BinItem"/> can't make Restore or Delete touch anything else.
    /// </summary>
    static string InfoPathOf(BinItem item)
    {
        var data = Path.GetFullPath(item.DataPath);
        var bin = Path.GetDirectoryName(data);
        var name = Path.GetFileName(data);
        if (bin is null || !name.StartsWith("$R", StringComparison.OrdinalIgnoreCase) || name.Length <= 2
            || !string.Equals(Path.GetFileName(bin), WindowsTrash.Sid, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetFileName(Path.GetDirectoryName(bin)), "$Recycle.Bin", StringComparison.OrdinalIgnoreCase))
            throw new IOException($"\"{item.DataPath}\" is not an item of this user's Recycle Bin.");
        return Path.Combine(bin, "$I" + name[2..]);
    }

    static IOException Failed(BinItem item, Exception? inner) =>
        new(L.F("\"{0}\" could not be restored from the {1} (it was removed there, or its place is taken).", item.Name, L.T("Recycle Bin"))
            + (inner != null ? " " + inner.Message : ""), inner);
}
