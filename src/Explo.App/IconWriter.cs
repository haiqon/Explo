// Explo, MIT License. See LICENSE.
using SkiaSharp;

namespace Explo.App;

/// <summary>
/// Writes the Windows .ico from the icon artwork in icons/ (icon_16x16.png, icon_32x32@2x.png, ...). A size the
/// folder has is used as it is; another is resampled from the smallest larger image. The 256 px image is stored
/// as PNG, the smaller ones as 32-bit bitmaps: GDI+ and some older Windows code paths read a PNG entry below
/// 256 px as garbage.
///   Explo --icon assets\explo.ico icons
/// </summary>
static class IconWriter
{
    static readonly int[] Sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };

    public static int Write(string path, string sourceDir)
    {
        var sources = new SortedDictionary<int, byte[]>();
        foreach (var f in Directory.EnumerateFiles(sourceDir, "*.png"))
        {
            var bytes = File.ReadAllBytes(f);
            using var codec = SKCodec.Create(new SKMemoryStream(bytes));
            if (codec == null || codec.Info.Width != codec.Info.Height) continue;
            sources[codec.Info.Width] = bytes;
        }
        if (sources.Count == 0) { Console.Error.WriteLine($"No square PNG images in {sourceDir}"); return 1; }

        var images = new List<byte[]>();
        foreach (int s in Sizes)
        {
            using var bmp = Pixels(sources, s);
            images.Add(s >= 256 ? Png(bmp) : Dib(bmp));
        }

        using var file = File.Create(path);
        using var w = new BinaryWriter(file);
        w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)Sizes.Length);   // ICONDIR
        int offset = 6 + 16 * Sizes.Length;
        for (int i = 0; i < Sizes.Length; i++)
        {
            int s = Sizes[i];
            w.Write((byte)(s >= 256 ? 0 : s)); w.Write((byte)(s >= 256 ? 0 : s));   // 0 means 256
            w.Write((byte)0); w.Write((byte)0);                                      // palette, reserved
            w.Write((ushort)1); w.Write((ushort)32);                                 // planes, bits per pixel
            w.Write(images[i].Length); w.Write(offset);
            offset += images[i].Length;
        }
        foreach (var png in images) w.Write(png);
        Console.WriteLine($"{path}: {Sizes.Length} sizes, {offset:N0} bytes");
        return 0;
    }

    /// <summary>The image at <paramref name="s"/> px (GetPixel gives unpremultiplied colours for the bitmap entries).</summary>
    static SKBitmap Pixels(SortedDictionary<int, byte[]> sources, int s)
    {
        if (!sources.TryGetValue(s, out var png))
        {
            var from = sources.FirstOrDefault(kv => kv.Key > s);
            if (from.Value == null) from = sources.Last();
            png = from.Value;
            Console.WriteLine($"  {s} px resampled from {from.Key} px");
        }
        var src = SKBitmap.Decode(png);
        if (src.Width == s) return src;
        using (src) return src.Resize(new SKImageInfo(s, s, SKColorType.Bgra8888, SKAlphaType.Premul), SKFilterQuality.High);
    }

    static byte[] Png(SKBitmap b)
    {
        using var img = SKImage.FromBitmap(b);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>A classic icon entry: BITMAPINFOHEADER (height doubled for the mask), BGRA rows bottom-up, 1-bit AND mask.</summary>
    static byte[] Dib(SKBitmap b)
    {
        int s = b.Width, maskStride = (s + 31) / 32 * 4;
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(40); w.Write(s); w.Write(s * 2); w.Write((ushort)1); w.Write((ushort)32);
        w.Write(0); w.Write(s * s * 4 + maskStride * s); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
        for (int y = s - 1; y >= 0; y--)
            for (int x = 0; x < s; x++) { var c = b.GetPixel(x, y); w.Write(c.Blue); w.Write(c.Green); w.Write(c.Red); w.Write(c.Alpha); }
        for (int y = s - 1; y >= 0; y--)
        {
            var row = new byte[maskStride];
            for (int x = 0; x < s; x++) if (b.GetPixel(x, y).Alpha == 0) row[x / 8] |= (byte)(0x80 >> (x % 8));
            w.Write(row);
        }
        return ms.ToArray();
    }
}
