// Explo, MIT License. See LICENSE.
// The background thumbnail cache: scaled decodes, EXIF orientation, newest-first queue, invalidation, negative
// entries and the memory budget. Every test writes only inside its own temporary folder.
using System.Diagnostics;
using Explo.Preview;
using SkiaSharp;
using Xunit;

namespace Explo.Tests;

public sealed class ThumbnailCacheTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "explo-thumbs-" + Guid.NewGuid().ToString("N")[..8]);
    string P(string n) => Path.Combine(dir, n);

    public ThumbnailCacheTests() => Directory.CreateDirectory(dir);

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    static byte[] Encode(int w, int h, SKEncodedImageFormat format, Action<SKCanvas>? paint = null)
    {
        using var bmp = new SKBitmap(w, h);
        using (var c = new SKCanvas(bmp))
        {
            if (paint != null) paint(c);
            else
            {
                using var p = new SKPaint { Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(w, h), new[] { SKColors.Navy, SKColors.Gold }, SKShaderTileMode.Clamp) };
                c.DrawRect(0, 0, w, h, p);
            }
        }
        using var data = bmp.Encode(format, 85);
        return data.ToArray();
    }

    static DateTime Mod(string path) => File.GetLastWriteTimeUtc(path);

    static T WaitFor<T>(Func<T?> probe, int timeoutMs = 10_000) where T : class
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            var v = probe();
            if (v != null) return v;
            Thread.Sleep(10);
        }
        throw new TimeoutException("Thumbnail did not arrive in time");
    }

    static void WaitUntil(Func<bool> cond, int timeoutMs = 10_000)
    {
        var sw = Stopwatch.StartNew();
        while (!cond())
        {
            if (sw.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("Condition not met in time");
            Thread.Sleep(10);
        }
    }

    sealed class FakeProvider : IPreviewProvider
    {
        public int Can, Loads;
        public Func<SKImage?> Make = () => null;
        public bool CanPreview(string path) { Interlocked.Increment(ref Can); return true; }
        public PreviewResult? Load(string path, int maxSide, bool full, CancellationToken ct)
        {
            Interlocked.Increment(ref Loads);
            var img = Make();
            return img == null ? null : new PreviewResult { Image = img, Kind = "image" };
        }
    }

    [Fact]
    public void BigJpegAndPngArriveScaledInTheBackground()
    {
        File.WriteAllBytes(P("big.jpg"), Encode(3000, 2000, SKEncodedImageFormat.Jpeg));
        File.WriteAllBytes(P("pic.png"), Encode(600, 300, SKEncodedImageFormat.Png));
        using var cache = new ThumbnailCache();
        int ready = 0;
        cache.Ready += () => Interlocked.Increment(ref ready);

        foreach (var (name, w, h) in new[] { ("big.jpg", 3000, 2000), ("pic.png", 600, 300) })
        {
            var path = P(name);
            Assert.Null(cache.Get(path, 128, Mod(path)));
            var img = WaitFor(() => cache.Get(path, 128, Mod(path)));
            Assert.True(Math.Max(img.Width, img.Height) <= 128, $"{name}: {img.Width}x{img.Height}");
            Assert.Equal(128, Math.Max(img.Width, img.Height));
            Assert.Equal(w / (double)h, img.Width / (double)img.Height, 1);
            Assert.Equal((w, h), cache.Dimensions(path));
        }
        Assert.True(ready >= 2);

        // A smaller request is answered by the cached 128 bucket at once.
        Assert.NotNull(cache.Get(P("big.jpg"), 64, Mod(P("big.jpg"))));
    }

    [Fact]
    public void JpegIsDecodedScaledNotAtFullSize()
    {
        File.WriteAllBytes(P("big.jpg"), Encode(3000, 2000, SKEncodedImageFormat.Jpeg));
        var d = ThumbnailCache.Decode(P("big.jpg"), 128, CancellationToken.None);
        Assert.NotNull(d);
        using (d!.Image)
        {
            Assert.True(d.DecodedWidth <= 375, $"decoded at {d.DecodedWidth}x{d.DecodedHeight}");
            Assert.True(d.DecodedWidth >= 128);
            Assert.Equal((128, 85), (d.Image.Width, d.Image.Height));
            Assert.Equal((3000, 2000), (d.Width, d.Height));
        }
    }

    [Theory]
    [InlineData(SKEncodedOrigin.TopLeft)]
    [InlineData(SKEncodedOrigin.TopRight)]
    [InlineData(SKEncodedOrigin.BottomRight)]
    [InlineData(SKEncodedOrigin.BottomLeft)]
    [InlineData(SKEncodedOrigin.LeftTop)]
    [InlineData(SKEncodedOrigin.RightTop)]
    [InlineData(SKEncodedOrigin.RightBottom)]
    [InlineData(SKEncodedOrigin.LeftBottom)]
    public void OrientationTransformMovesEveryPixel(SKEncodedOrigin origin)
    {
        const int w = 3, h = 2;
        static SKColor C(int x, int y) => new((byte)(20 + x * 80), (byte)(20 + y * 150), 60);
        using var src = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) src.SetPixel(x, y, C(x, y));

        var dst = ThumbnailCache.Orient(src, origin);
        try
        {
            bool swap = ThumbnailCache.SwapsSides(origin);
            Assert.Equal(swap ? (h, w) : (w, h), (dst.Width, dst.Height));
            for (int Y = 0; Y < dst.Height; Y++)
                for (int X = 0; X < dst.Width; X++)
                {
                    var (sx, sy) = origin switch
                    {
                        SKEncodedOrigin.TopRight => (w - 1 - X, Y),
                        SKEncodedOrigin.BottomRight => (w - 1 - X, h - 1 - Y),
                        SKEncodedOrigin.BottomLeft => (X, h - 1 - Y),
                        SKEncodedOrigin.LeftTop => (Y, X),
                        SKEncodedOrigin.RightTop => (Y, h - 1 - X),          // 90° clockwise
                        SKEncodedOrigin.RightBottom => (w - 1 - Y, h - 1 - X),
                        SKEncodedOrigin.LeftBottom => (w - 1 - Y, X),        // 90° counter-clockwise
                        _ => (X, Y),
                    };
                    Assert.Equal(C(sx, sy), dst.GetPixel(X, Y));
                }
        }
        finally { if (dst != src) dst.Dispose(); }
    }

    /// <summary>A JPEG with an EXIF APP1 segment holding only the Orientation tag.</summary>
    static byte[] WithExifOrientation(byte[] jpeg, ushort orientation)
    {
        byte[] app1 =
        {
            0xFF, 0xE1, 0x00, 0x22,
            (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0,
            (byte)'I', (byte)'I', 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00,   // little-endian TIFF, IFD0 at 8
            0x01, 0x00,                                                    // one entry
            0x12, 0x01, 0x03, 0x00, 0x01, 0x00, 0x00, 0x00, (byte)orientation, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00,                                        // no next IFD
        };
        return jpeg.Take(2).Concat(app1).Concat(jpeg.Skip(2)).ToArray();
    }

    [Fact]
    public void ExifRotatedJpegComesOutUpright()
    {
        // Stored 300x200, left half red, right half blue; orientation 6 = turn 90° clockwise to view.
        var jpeg = Encode(300, 200, SKEncodedImageFormat.Jpeg, c =>
        {
            c.Clear(SKColors.Blue);
            using var red = new SKPaint { Color = SKColors.Red };
            c.DrawRect(0, 0, 150, 200, red);
        });
        File.WriteAllBytes(P("rot.jpg"), WithExifOrientation(jpeg, 6));
        using (var codec = SKCodec.Create(P("rot.jpg"))) Assert.Equal(SKEncodedOrigin.RightTop, codec.EncodedOrigin);

        using var cache = new ThumbnailCache();
        var img = WaitFor(() => cache.Get(P("rot.jpg"), 128, Mod(P("rot.jpg"))));
        Assert.Equal((85, 128), (img.Width, img.Height));
        Assert.Equal((200, 300), cache.Dimensions(P("rot.jpg")));
        using var bmp = SKBitmap.FromImage(img);
        var top = bmp.GetPixel(img.Width / 2, 10);
        var bottom = bmp.GetPixel(img.Width / 2, img.Height - 10);
        Assert.True(top.Red > 200 && top.Blue < 60, $"top {top}");          // the left (red) half is now on top
        Assert.True(bottom.Blue > 200 && bottom.Red < 60, $"bottom {bottom}");
    }

    [Fact]
    public void QueueServesTheMostRecentlyTouchedFirst()
    {
        var q = new ThumbnailQueue(staleMs: 2000, maxCount: 600);
        var t = DateTime.UtcNow;
        for (int i = 0; i < 200; i++) Assert.True(q.Touch("f" + i, 128, t, now: 1000));
        Assert.False(q.Touch("f5", 128, t, now: 1001));    // drawn again this frame
        Assert.Equal(200, q.Count);
        Assert.Equal("f5", q.TakeNewest(1002)!.Path);
        Assert.Equal("f199", q.TakeNewest(1002)!.Path);
        Assert.Equal("f198", q.TakeNewest(1002)!.Path);
        Assert.Equal(197, q.Count);
    }

    [Fact]
    public void QueueDropsStaleAndOverflowingRequests()
    {
        var t = DateTime.UtcNow;
        var q = new ThumbnailQueue(staleMs: 2000, maxCount: 600);
        for (int i = 0; i < 700; i++) q.Touch("f" + i, 64, t, now: 0);
        Assert.Equal(600, q.Count);                          // the 100 oldest went

        q.Touch("fresh", 64, t, now: 2500);
        var r = q.TakeNewest(3000);
        Assert.Equal("fresh", r!.Path);
        Assert.False(r.Cts.IsCancellationRequested);
        Assert.Null(q.TakeNewest(3000));                     // everything touched at 0 is stale by now
        Assert.Equal(0, q.Count);
    }

    [Fact]
    public void ATouchedLateRequestBeatsTheBacklog()
    {
        var bytes = Encode(1600, 1200, SKEncodedImageFormat.Png);
        var paths = Enumerable.Range(0, 200).Select(i => P($"p{i:000}.png")).ToArray();
        foreach (var p in paths) File.WriteAllBytes(p, bytes);
        using var cache = new ThumbnailCache(workers: 1);
        foreach (var p in paths) Assert.Null(cache.Get(p, 128, Mod(p)));

        var target = paths[10];   // early in the list: FIFO would serve it almost first, LIFO last, unless touched
        var img = WaitFor(() => cache.Get(target, 128, Mod(target)));
        int before = cache.CachedImages - 1;
        Assert.NotNull(img);
        Assert.True(before < 20, $"{before} others decoded before the touched one");
    }

    [Fact]
    public void ModifiedTimeChangeInvalidates()
    {
        var path = P("pic.png");
        File.WriteAllBytes(path, Encode(400, 200, SKEncodedImageFormat.Png));
        var t1 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        using var cache = new ThumbnailCache();
        var a = WaitFor(() => cache.Get(path, 128, t1));
        Assert.Equal((128, 64), (a.Width, a.Height));

        File.WriteAllBytes(path, Encode(100, 300, SKEncodedImageFormat.Png));
        var t2 = t1.AddMinutes(1);
        Assert.Null(cache.Get(path, 128, t2));
        var b = WaitFor(() => cache.Get(path, 128, t2));
        Assert.Equal((43, 128), (b.Width, b.Height));       // the new, portrait picture
        Assert.Equal((100, 300), cache.Dimensions(path));
    }

    [Fact]
    public void UnsupportedFileIsAskedOnceUntilModified()
    {
        var path = P("thing.xyz");
        File.WriteAllText(path, "not a picture");
        var fake = new FakeProvider();
        using var cache = new ThumbnailCache(new[] { fake });
        var t1 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        Assert.Null(cache.Get(path, 128, t1));
        WaitUntil(() => { cache.Get(path, 128, t1); return cache.IsNegative(path); });
        for (int i = 0; i < 300; i++) Assert.Null(cache.Get(path, 128, t1));
        Thread.Sleep(200);
        Assert.Equal(0, cache.Pending);
        Assert.Equal(1, fake.Loads);

        var t2 = t1.AddSeconds(5);
        Assert.Null(cache.Get(path, 128, t2));
        WaitUntil(() => { cache.Get(path, 128, t2); return fake.Loads == 2 && cache.Pending == 0; });
        Assert.Equal(2, fake.Loads);
    }

    [Fact]
    public void FallbackProviderImageIsFittedToTheBucket()
    {
        var path = P("doc.pdf");
        File.WriteAllText(path, "%PDF");
        var fake = new FakeProvider
        {
            Make = () =>
            {
                using var bmp = new SKBitmap(1000, 500);
                using (var c = new SKCanvas(bmp)) c.Clear(SKColors.Green);
                return SKImage.FromBitmap(bmp);
            },
        };
        using var cache = new ThumbnailCache(new[] { fake });
        var img = WaitFor(() => cache.Get(path, 200, Mod(path)));
        Assert.Equal((256, 128), (img.Width, img.Height));
        Assert.Null(cache.Dimensions(path));
    }

    [Fact]
    public void MemoryBudgetEvictsLeastRecentlyUsedWithoutBreakingDrawnImages()
    {
        var paths = Enumerable.Range(0, 3).Select(i => P($"m{i}.png")).ToArray();
        foreach (var p in paths) File.WriteAllBytes(p, Encode(300, 200, SKEncodedImageFormat.Png));
        // One 128x85 thumbnail is 43,520 bytes: the budget holds one.
        using var cache = new ThumbnailCache(workers: 1, memoryBudgetBytes: 60_000);
        var first = WaitFor(() => cache.Get(paths[0], 128, Mod(paths[0])));
        foreach (var p in paths.Skip(1)) WaitFor(() => cache.Get(p, 128, Mod(p)));

        Assert.Equal(1, cache.CachedImages);
        Assert.True(cache.CachedBytes <= 60_000, $"{cache.CachedBytes} bytes cached");
        // The evicted image is retired, not disposed at once: a frame still drawing it is safe.
        Assert.NotEqual(IntPtr.Zero, first.Handle);
        using (var surface = SKSurface.Create(new SKImageInfo(128, 128)))
            surface.Canvas.DrawImage(first, 0, 0);
        // And the evicted file is decoded again on demand.
        Assert.Null(cache.Get(paths[0], 128, Mod(paths[0])));
        WaitFor(() => cache.Get(paths[0], 128, Mod(paths[0])));
    }

    [Fact]
    public void DisposeStopsWorkers()
    {
        var bytes = Encode(800, 600, SKEncodedImageFormat.Png);
        var cache = new ThumbnailCache(workers: 2);
        for (int i = 0; i < 20; i++)
        {
            var p = P($"d{i}.png");
            File.WriteAllBytes(p, bytes);
            cache.Get(p, 256, Mod(p));
        }
        var sw = Stopwatch.StartNew();
        cache.Dispose();
        Assert.True(sw.ElapsedMilliseconds < 5000);
        Assert.Null(cache.Get(P("d0.png"), 256, Mod(P("d0.png"))));
        cache.Dispose();   // twice is fine
    }
}
