// Explo, MIT License. See LICENSE.
using Explo.Rendering;
using SkiaSharp;

namespace Explo.App;

/// <summary>Writes the logo as a Windows .ico: one PNG image per size (16 to 256 px), as Vista and later read them.</summary>
static class IconWriter
{
    static readonly int[] Sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };

    public static int Write(string path)
    {
        if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            File.WriteAllBytes(path, Render(256));
            Console.WriteLine($"{path}: 256 px");
            return 0;
        }
        var images = new List<byte[]>();
        foreach (int s in Sizes) images.Add(Render(s));
        using var f = File.Create(path);
        using var w = new BinaryWriter(f);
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

    static byte[] Render(int s)
    {
        using var surface = SKSurface.Create(new SKImageInfo(s, s, SKColorType.Bgra8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.Transparent);
        var painter = new Painter { C = surface.Canvas };
        // Small sizes fill more of the square (no room for a margin); no glow, the icon sits on any background.
        float size = s <= 24 ? s : s * 0.94f;
        painter.Logo(s / 2f, s / 2f, size, glow: false);
        using var img = surface.Snapshot();
        using var png = img.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }
}
