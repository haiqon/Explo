// Explo, MIT License. See LICENSE.
using System.Runtime.InteropServices;
using Explo.FileSystem;
using Microsoft.Win32.SafeHandles;

namespace Explo.Platform.Windows;

/// <summary>
/// A file's identity on Windows: its volume serial number and file index. Hard links to one file share it,
/// so the duplicate finder counts them once instead of offering to delete "copies" that free nothing.
/// </summary>
public sealed class WindowsFileIdentity : IFileIdentity
{
    public string? IdOf(string path)
    {
        // Opened for attributes only (no read access), never following a reparse point.
        using var h = CreateFileW(path, 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, 0x00200000 /* OPEN_REPARSE_POINT */, IntPtr.Zero);
        if (h.IsInvalid) return null;
        if (!GetFileInformationByHandle(h, out var info)) return null;
        return $"{info.VolumeSerialNumber:X8}:{info.FileIndexHigh:X8}{info.FileIndexLow:X8}";
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BY_HANDLE_FILE_INFORMATION
    {
        public uint FileAttributes;
        public long CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share, IntPtr security, FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle h, out BY_HANDLE_FILE_INFORMATION info);
}
