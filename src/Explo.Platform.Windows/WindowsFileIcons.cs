// Explo, MIT License. See LICENSE.
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Explo.Shell;
using static Explo.Platform.Windows.ShellNative;

namespace Explo.Platform.Windows;

/// <summary>
/// File icons from the system image list (the pictures Explorer shows) and Explorer's type names. Plain types are
/// looked up by extension alone (no disk access) and cached per extension; .exe, .lnk, .ico, .url and drive roots
/// have icons of their own and are cached per path; every folder shares one icon. All Shell calls run on
/// <see cref="ShellWorker"/>'s STA thread, so any thread may call in.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsFileIcons : IFileIcons
{
    static readonly HashSet<string> OwnIcon = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".lnk", ".ico", ".url", ".cpl", ".msc", ".scr" };
    const int PerPathLimit = 4096;

    readonly ConcurrentDictionary<(string Key, int Size), IconImage?> byType = new();
    readonly ConcurrentDictionary<(string Path, int Size), IconImage?> byPath = new(new PathSize());
    readonly ConcurrentDictionary<string, string> typeNames = new(StringComparer.OrdinalIgnoreCase);

    public IconImage? Icon(string path, bool isDirectory, int size)
    {
        int list = ImageListFor(size);
        if (isDirectory)
        {
            if (IsLocalRoot(path)) return PerPath(path, list, directory: true);
            return byType.GetOrAdd(("<folder>", list), k => ShellWorker.Invoke(() => Load("folder", FILE_ATTRIBUTE_DIRECTORY, true, k.Size), null));
        }
        var ext = Path.GetExtension(path);
        if (OwnIcon.Contains(ext)) return PerPath(path, list, directory: false);
        return byType.GetOrAdd((ext.ToLowerInvariant(), list), k => ShellWorker.Invoke(() => Load("x" + k.Key, FILE_ATTRIBUTE_NORMAL, true, k.Size), null));
    }

    IconImage? PerPath(string path, int list, bool directory)
    {
        if (byPath.TryGetValue((path, list), out var hit)) return hit;
        // The per-path cache is a convenience: dropping it all now and then keeps it bounded.
        if (byPath.Count > PerPathLimit) byPath.Clear();
        var img = ShellWorker.Invoke(() => Load(path, 0, false, list), null, 3000);
        // A file that can't be read (a broken shortcut, an exe on a share that went away) gets its type's icon.
        img ??= directory ? null : ShellWorker.Invoke(() => Load("x" + Path.GetExtension(path), FILE_ATTRIBUTE_NORMAL, true, list), null);
        byPath[(path, list)] = img;
        return img;
    }

    public string TypeName(string path, bool isDirectory)
    {
        string key = isDirectory ? "<folder>" : Path.GetExtension(path).ToLowerInvariant();
        if (typeNames.TryGetValue(key, out var hit)) return hit;
        var name = ShellWorker.Invoke(() =>
        {
            var fi = new SHFILEINFOW();
            uint attr = isDirectory ? FILE_ATTRIBUTE_DIRECTORY : FILE_ATTRIBUTE_NORMAL;
            string probe = isDirectory ? "folder" : "x" + key;
            return SHGetFileInfoW(probe, attr, ref fi, (uint)Marshal.SizeOf<SHFILEINFOW>(), SHGFI_TYPENAME | SHGFI_USEFILEATTRIBUTES) != IntPtr.Zero
                ? fi.szTypeName : null;
        }, (string?)null);
        if (string.IsNullOrWhiteSpace(name))
            // Not cached: the Shell may answer next time. Explorer's own fallback is "EXT File".
            return isDirectory ? "File folder" : key.Length > 1 ? key[1..].ToUpperInvariant() + " File" : "File";
        typeNames[key] = name;
        return name;
    }

    static bool IsLocalRoot(string path)
    {
        try
        {
            var root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\") || !string.Equals(Path.TrimEndingDirectorySeparator(path), Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase)) return false;
            // Network drive roots would make the Shell touch the network; they get the folder icon.
            return new DriveInfo(root).DriveType is DriveType.Fixed or DriveType.Removable or DriveType.CDRom;
        }
        catch (ArgumentException) { return false; }
    }

    // ---- system image list -------------------------------------------------------------------------------------

    const int SHIL_LARGE = 0, SHIL_SMALL = 1, SHIL_EXTRALARGE = 2, SHIL_JUMBO = 4;
    const int ILD_TRANSPARENT = 0x1;

    /// <summary>The system image list nearest the size asked for (at 96 DPI: 16, 32, 48, 256).</summary>
    static int ImageListFor(int size) => size <= 16 ? SHIL_SMALL : size <= 32 ? SHIL_LARGE : size <= 48 ? SHIL_EXTRALARGE : SHIL_JUMBO;

    static readonly ConcurrentDictionary<int, IImageList?> Lists = new();

    /// <summary>Runs on the Shell thread: the item's icon index, then the picture from the image list.</summary>
    static IconImage? Load(string path, uint attributes, bool byAttributes, int list)
    {
        var fi = new SHFILEINFOW();
        uint flags = SHGFI_SYSICONINDEX | (byAttributes ? SHGFI_USEFILEATTRIBUTES : 0);
        if (SHGetFileInfoW(path, attributes, ref fi, (uint)Marshal.SizeOf<SHFILEINFOW>(), flags) == IntPtr.Zero) return null;
        var images = Lists.GetOrAdd(list, l =>
        {
            var iid = typeof(IImageList).GUID;
            return SHGetImageList(l, ref iid, out var il) >= 0 ? il : null;
        });
        if (images is null || images.GetIcon(fi.iIcon, ILD_TRANSPARENT, out var hIcon) < 0 || hIcon == IntPtr.Zero) return null;
        try { return IconPixels.FromHicon(hIcon); }
        finally { DestroyIcon(hIcon); }
    }

    [ComImport, Guid("46EB5926-582E-4017-9FDF-E8998DAA0950"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IImageList
    {
        [PreserveSig] int Add(IntPtr image, IntPtr mask, out int index);
        [PreserveSig] int ReplaceIcon(int i, IntPtr icon, out int index);
        [PreserveSig] int SetOverlayImage(int image, int overlay);
        [PreserveSig] int Replace(int i, IntPtr image, IntPtr mask);
        [PreserveSig] int AddMasked(IntPtr image, int mask, out int index);
        [PreserveSig] int Draw(IntPtr drawParams);
        [PreserveSig] int Remove(int i);
        [PreserveSig] int GetIcon(int i, int flags, out IntPtr icon);
    }

    [DllImport("shell32.dll")]
    static extern int SHGetImageList(int list, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IImageList? images);

    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);

    /// <summary>(path, size) keys, the path compared ignoring case.</summary>
    sealed class PathSize : IEqualityComparer<(string, int)>
    {
        public bool Equals((string, int) a, (string, int) b) => a.Item2 == b.Item2 && StringComparer.OrdinalIgnoreCase.Equals(a.Item1, b.Item1);
        public int GetHashCode((string, int) k) => HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(k.Item1), k.Item2);
    }
}

/// <summary>HICON to premultiplied BGRA: 32-bit icons carry alpha; older ones use the AND mask for transparency.</summary>
[SupportedOSPlatform("windows")]
internal static class IconPixels
{
    public static IconImage? FromHicon(IntPtr hIcon)
    {
        if (!GetIconInfo(hIcon, out var ii)) return null;
        try
        {
            if (ii.hbmColor == IntPtr.Zero) return null;   // monochrome icon: not worth supporting
            if (GetObjectW(ii.hbmColor, Marshal.SizeOf<BITMAP>(), out var bm) == 0 || bm.bmWidth <= 0 || bm.bmHeight <= 0) return null;
            int w = bm.bmWidth, h = bm.bmHeight;
            var px = Bits(ii.hbmColor, w, h);
            if (px is null) return null;
            bool hasAlpha = false;
            for (int i = 3; i < px.Length; i += 4) if (px[i] != 0) { hasAlpha = true; break; }
            if (hasAlpha)
            {
                for (int i = 0; i < px.Length; i += 4)
                {
                    int a = px[i + 3];
                    if (a == 255) continue;
                    px[i] = (byte)(px[i] * a / 255); px[i + 1] = (byte)(px[i + 1] * a / 255); px[i + 2] = (byte)(px[i + 2] * a / 255);
                }
            }
            else
            {
                // The AND mask: white (1) is transparent, black (0) shows the color pixel.
                var mask = ii.hbmMask != IntPtr.Zero ? Bits(ii.hbmMask, w, h) : null;
                for (int i = 0; i < px.Length; i += 4)
                {
                    bool clear = mask != null && mask[i] != 0;
                    if (clear) { px[i] = px[i + 1] = px[i + 2] = px[i + 3] = 0; }
                    else px[i + 3] = 255;
                }
            }
            return new IconImage(w, h, px);
        }
        finally
        {
            if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
            if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
        }
    }

    static byte[]? Bits(IntPtr hbm, int w, int h)
    {
        var bi = new BITMAPINFO { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32, colors = new int[256] };
        var px = new byte[w * h * 4];
        IntPtr dc = GetDC(IntPtr.Zero);
        try { return GetDIBits(dc, hbm, 0, (uint)h, px, ref bi, 0) == 0 ? null : px; }
        finally { ReleaseDC(IntPtr.Zero, dc); }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ICONINFO { public bool fIcon; public int xHotspot, yHotspot; public IntPtr hbmMask, hbmColor; }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public short bmPlanes, bmBitsPixel; public IntPtr bmBits; }
    // BITMAPINFOHEADER followed by room for a colour table (GetDIBits may write one for palette bitmaps).
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFO
    {
        public int biSize, biWidth, biHeight; public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)] public int[] colors;
    }

    [DllImport("user32.dll")] static extern bool GetIconInfo(IntPtr icon, out ICONINFO info);
    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")] static extern int GetObjectW(IntPtr h, int size, out BITMAP bm);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
    [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr dc, IntPtr hbm, uint start, uint lines, [Out] byte[] bits, ref BITMAPINFO bi, uint usage);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
}
