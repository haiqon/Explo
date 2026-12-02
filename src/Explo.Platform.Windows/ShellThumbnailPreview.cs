// Explo, MIT License. See LICENSE.
// Derived from UltraExplorer (https://github.com/So2K/UltraExplorer),
//   src/UltraExplorer/Services/FileThumbnailService.cs (ExtractShellThumbnail, the STA worker, the COM
//   declarations, ThumbnailFileStamp.CanReadContent). Copyright (c) 2026 UltraExplorer contributors, MIT License.

using Explo.Core;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Explo.Preview;
using SkiaSharp;

namespace Explo.Platform.Windows;

/// <summary>
/// Quick Look for formats Explo doesn't read itself (PDF, video, Office documents, PSD…): the picture the
/// installed Windows thumbnail handler makes, through the thumbnail cache. Handlers run in Windows' surrogate
/// process, never in Explo; the work happens on one STA thread of its own; cloud placeholders are not
/// downloaded just to be previewed.
/// </summary>
public sealed class ShellThumbnailPreview : IPreviewProvider, IDisposable
{
    readonly BlockingCollection<Action> work = new();
    readonly Thread thread;

    /// <summary>Formats Explo previews by itself, or which only ever yield a type icon here.</summary>
    static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".dll", ".sys", ".lnk", ".url", ".tmp" };

    public ShellThumbnailPreview()
    {
        thread = new Thread(Run) { IsBackground = true, Name = "Explo thumbnails" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    void Run()
    {
        foreach (var a in work.GetConsumingEnumerable())
            try { a(); } catch (Exception) { /* a failing handler fails one preview, never the worker */ }
    }

    public bool CanPreview(string path) => !Skip.Contains(Path.GetExtension(path)) && File.Exists(path);

    public PreviewResult? Load(string path, int maxSide, bool full, CancellationToken ct)
    {
        var attrs = (uint)File.GetAttributes(path);
        // Offline, recall-on-open and recall-on-access files are cloud placeholders: reading them downloads them.
        if ((attrs & (0x1000u | 0x40000u | 0x400000u)) != 0) return null;
        var done = new TaskCompletionSource<(byte[] px, int w, int h)?>();
        uint size = (uint)Math.Clamp(maxSide, 32, 2048);
        work.Add(() => done.TrySetResult(ct.IsCancellationRequested ? null : Extract(path, size)));
        if (!done.Task.Wait(TimeSpan.FromSeconds(6), ct)) return null;
        if (done.Task.Result is not { } r) return null;
        var info = new SKImageInfo(r.w, r.h, SKColorType.Bgra8888, SKAlphaType.Premul);
        var img = SKImage.FromPixelCopy(info, r.px, r.w * 4);
        if (img == null) return null;
        return new PreviewResult
        {
            Image = img, Kind = "image",
            Details = new List<(string, string)> { ("Picture", L.T("Windows thumbnail handler")), ("Size", $"{r.w} × {r.h}") },
        };
    }

    static (byte[] px, int w, int h)? Extract(string path, uint size)
    {
        IShellItem? item = null;
        IThumbnailCache? cache = null;
        ISharedBitmap? shared = null;
        IntPtr bitmap = IntPtr.Zero;
        try
        {
            var iid = typeof(IShellItem).GUID;
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out item) < 0 || item is null) return null;
            var clsid = new Guid("50ef4544-ac9f-4a8e-b21b-8a26180db13f");   // CLSID_LocalThumbnailCache
            iid = typeof(IThumbnailCache).GUID;
            if (CoCreateInstance(ref clsid, IntPtr.Zero, 1, ref iid, out cache) < 0 || cache is null) return null;
            // WTS_REQUIRESURROGATE: no handler that refuses process isolation, so none runs inside Explo.
            // The cache never substitutes a file type icon.
            if (cache.GetThumbnail(item, size, 0x800, out shared, out _, out _) < 0 || shared is null) return null;
            if (shared.GetFormat(out var alphaType) < 0 || shared.GetSize(out var sz) < 0
                || sz.Width <= 0 || sz.Height <= 0 || sz.Width > 4096 || sz.Height > 4096) return null;
            if (shared.Detach(out bitmap) < 0 || bitmap == IntPtr.Zero) return null;
            return Pixels(bitmap, sz.Width, sz.Height, opaque: alphaType == 1);
        }
        finally
        {
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            Release(shared); Release(cache); Release(item);
        }
    }

    /// <summary>The bitmap's pixels, top row first, as premultiplied BGRA.</summary>
    static (byte[] px, int w, int h)? Pixels(IntPtr hbm, int w, int h, bool opaque)
    {
        var bi = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        var px = new byte[w * h * 4];
        IntPtr dc = GetDC(IntPtr.Zero);
        try { if (GetDIBits(dc, hbm, 0, (uint)h, px, ref bi, 0) == 0) return null; }
        finally { ReleaseDC(IntPtr.Zero, dc); }
        // WTSAT_RGB leaves the alpha bytes unused (often zero): the picture is opaque.
        if (opaque) for (int i = 3; i < px.Length; i += 4) px[i] = 255;
        return (px, w, h);
    }

    static void Release(object? o) { if (o is not null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); }

    public void Dispose() => work.CompleteAdding();

    [StructLayout(LayoutKind.Sequential)]
    struct NativeSize { public int Width, Height; }
    [StructLayout(LayoutKind.Sequential)]
    struct NativeThumbnailId { public uint A, B, C, D; }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight; public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr bc, ref Guid handler, ref Guid iid, out IntPtr result);
        [PreserveSig] int GetParent(out IShellItem parent);
        [PreserveSig] int GetDisplayName(uint kind, out IntPtr name);
        [PreserveSig] int GetAttributes(uint mask, out uint attributes);
        [PreserveSig] int Compare(IShellItem other, uint hint, out int order);
    }

    [ComImport, Guid("f676c15d-596a-4ce2-8234-33996f445db1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IThumbnailCache
    {
        [PreserveSig] int GetThumbnail(IShellItem item, uint size, uint flags, out ISharedBitmap? bitmap, out uint cacheFlags, out NativeThumbnailId id);
        [PreserveSig] int GetThumbnailByID(NativeThumbnailId id, uint size, out ISharedBitmap? bitmap, out uint cacheFlags);
    }

    [ComImport, Guid("091162a4-bc96-411f-aae8-c5122cd03363"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISharedBitmap
    {
        [PreserveSig] int GetSharedBitmap(out IntPtr bitmap);
        [PreserveSig] int GetSize(out NativeSize size);
        [PreserveSig] int GetFormat(out uint format);
        [PreserveSig] int InitializeBitmap(IntPtr bitmap, uint format);
        [PreserveSig] int Detach(out IntPtr bitmap);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    static extern int SHCreateItemFromParsingName(string path, IntPtr bc, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItem? item);
    [DllImport("ole32.dll", PreserveSig = true)]
    static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint ctx, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IThumbnailCache? cache);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
    [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr dc, IntPtr hbm, uint start, uint lines, [Out] byte[] bits, ref BITMAPINFOHEADER bi, uint usage);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
}
