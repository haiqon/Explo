// Explo, MIT License. See LICENSE.
using Explo.Core;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using Explo.FileSystem;

namespace Explo.Platform.Windows;

/// <summary>
/// The Windows Recycle Bin. Items go in through the Shell (as Explorer sends them, so Explorer can restore
/// them too); the $I record Windows writes is then found, so Explo can put the item back itself for undo:
/// the $R data is moved back to its original path and the $I record removed, which is what a restore does.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsTrash : ITrash
{
    public string DisplayName => L.T("Recycle Bin");
    /// <summary>The current user's SID: the name of their folder in each drive's $Recycle.Bin.</summary>
    internal static readonly string Sid = WindowsIdentity.GetCurrent().User?.Value ?? "";

    public bool CanTrash(string path)
    {
        if (!NameRules.Exists(path) || Sid.Length == 0) return false;
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\")) return false;   // network shares have no Recycle Bin
            var drive = new DriveInfo(root);
            return drive.DriveType is DriveType.Fixed or DriveType.Removable && drive.IsReady;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException) { return false; }
    }

    static string BinOf(string path) => Path.Combine(Path.GetPathRoot(Path.GetFullPath(path))!, "$Recycle.Bin", Sid);

    public TrashToken MoveToTrash(string path)
    {
        var full = Path.GetFullPath(path);
        bool dir = Directory.Exists(full);
        var before = DateTime.UtcNow.AddSeconds(-2);
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FoDelete,
            pFrom = full + "\0\0",
            // WANTNUKEWARNING: if the item is too big for the bin, Windows asks before destroying it.
            fFlags = FofAllowUndo | FofNoConfirmation | FofNoErrorUi | FofSilent | FofWantNukeWarning,
        };
        int rc = SHFileOperationW(ref op);
        // 5 ERROR_ACCESS_DENIED, 0x78 DE_ACCESSDENIEDSRC: administrator rights can get past these.
        if (rc is 5 or 0x78) throw new UnauthorizedAccessException(L.F("Windows could not move \"{0}\" to the Recycle Bin (code 0x{1:X}).", Path.GetFileName(full), rc));
        if (rc != 0 || op.fAnyOperationsAborted) throw new IOException(L.F("Windows could not move \"{0}\" to the Recycle Bin (code 0x{1:X}).", Path.GetFileName(full), rc));
        if (NameRules.Exists(full)) throw new IOException(L.F("\"{0}\" is still there; the Recycle Bin did not take it.", Path.GetFileName(full)));
        var token = FindRecord(full, before, dir);
        return token ?? throw new IOException(L.F("\"{0}\" was deleted permanently (it did not fit in the Recycle Bin), so it cannot be restored.", Path.GetFileName(full)));
    }

    /// <summary>The newest $I record (since <paramref name="since"/>) whose original path is <paramref name="original"/>.</summary>
    TrashToken? FindRecord(string original, DateTime since, bool dir)
    {
        var bin = BinOf(original);
        if (!Directory.Exists(bin)) return null;
        TrashToken? best = null;
        foreach (var info in new DirectoryInfo(bin).EnumerateFiles("$I*"))
        {
            if (info.LastWriteTimeUtc < since) continue;
            if (ReadRecord(info.FullName) is not var (path, deleted) || !string.Equals(path, original, StringComparison.OrdinalIgnoreCase)) continue;
            var stored = Path.Combine(bin, "$R" + info.Name[2..]);
            if (!NameRules.Exists(stored)) continue;
            if (best == null || deleted > best.DeletedUtc) best = new TrashToken(original, stored, info.FullName, deleted, dir);
        }
        return best;
    }

    /// <summary>Reads a $I record: version 1 (fixed 260-char path) or 2 (length-prefixed path).</summary>
    internal static (string Path, DateTime Deleted)? ReadRecord(string file) =>
        ReadInfo(file) is var (path, deleted, _) ? (path, deleted) : null;

    /// <summary>A $I record with the size Windows stored for the item (bytes 8..16; a folder's total size).</summary>
    internal static (string Path, DateTime Deleted, long Size)? ReadInfo(string file)
    {
        try
        {
            var b = File.ReadAllBytes(file);
            if (b.Length < 28) return null;
            long version = BitConverter.ToInt64(b, 0);
            var deleted = DateTime.FromFileTimeUtc(BitConverter.ToInt64(b, 16));
            string path;
            if (version == 2)
            {
                int chars = BitConverter.ToInt32(b, 24);
                if (chars <= 0 || 28 + chars * 2 > b.Length) return null;
                path = Encoding.Unicode.GetString(b, 28, chars * 2);
            }
            else if (version == 1) path = Encoding.Unicode.GetString(b, 24, Math.Min(520, b.Length - 24));
            else return null;
            return (path.TrimEnd('\0'), deleted, BitConverter.ToInt64(b, 8));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    public bool Restore(TrashToken t)
    {
        if (!NameRules.Exists(t.StoredPath) || NameRules.Exists(t.OriginalPath)) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(t.OriginalPath)!);
        if (Directory.Exists(t.StoredPath)) Directory.Move(t.StoredPath, t.OriginalPath);
        else File.Move(t.StoredPath, t.OriginalPath);
        if (t.InfoPath != null) try { File.Delete(t.InfoPath); } catch (IOException) { }
        // Tell the Shell the bin changed so an open Recycle Bin window refreshes.
        var dirPtr = Marshal.StringToHGlobalUni(Path.GetDirectoryName(t.StoredPath));
        try { SHChangeNotify(ShcneUpdateDir, ShcnfPathW | ShcnfFlush, dirPtr, IntPtr.Zero); }
        finally { Marshal.FreeHGlobal(dirPtr); }
        return true;
    }

    const uint FoDelete = 3;
    const ushort FofSilent = 0x4, FofNoConfirmation = 0x10, FofAllowUndo = 0x40, FofNoErrorUi = 0x400, FofWantNukeWarning = 0x4000;
    const int ShcneUpdateDir = 0x1000;
    const uint ShcnfPathW = 0x5, ShcnfFlush = 0x1000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHFileOperationW(ref SHFILEOPSTRUCT op);

    [DllImport("shell32.dll")]
    static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
