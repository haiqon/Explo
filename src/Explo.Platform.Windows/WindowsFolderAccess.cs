// Explo, MIT License. See LICENSE.
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Explo.Shell;
using Microsoft.Win32.SafeHandles;

namespace Explo.Platform.Windows;

/// <summary>
/// Asks Windows for the right to add files to a folder by opening the folder with exactly that right. Nothing is
/// written, so folder dates stay as they are and no watcher wakes up.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsFolderAccess : IFolderAccess
{
    const uint FileAddFile = 0x2, ShareAll = 0x7, OpenExisting = 3, BackupSemantics = 0x02000000;

    public bool CanAddFiles(string folder)
    {
        if (!Directory.Exists(folder)) return false;
        using var h = CreateFileW(folder, FileAddFile, ShareAll, IntPtr.Zero, OpenExisting, BackupSemantics, IntPtr.Zero);
        return !h.IsInvalid;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);
}
