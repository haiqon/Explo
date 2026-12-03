// Explo, MIT License. See LICENSE.
using SkiaSharp;

namespace Explo.Preview;

/// <summary>
/// Thumbnails for a folder view, decoded on background threads, the items the UI drew most recently first.
/// <para>
/// Usage from the render thread: call <see cref="Get"/> for every visible item every frame and draw what it
/// returns (or a placeholder for null); subscribe <see cref="Ready"/> to request another frame. <see cref="Get"/>
/// never blocks on decoding: a miss queues a request and returns null, or a smaller cached size meanwhile.
/// </para>
/// <para>
/// Sizes are bucketed to 64/128/256/512 (the next bucket at or above the request; above 512 gives 512). A cached
/// larger bucket answers a smaller request, so the caller should draw the image scaled into its cell.
/// </para>
/// <para>
/// Priority: each <see cref="Get"/> stamps its request with a monotonically increasing counter and workers always
/// take the newest stamp (LIFO), so the items drawn this frame win. Requests not touched for
/// <see cref="StaleMs"/> or older than the newest <see cref="MaxQueued"/> are dropped and their tokens cancelled,
/// so scrolling past a folder does not keep decoding what is offscreen.
/// </para>
/// <para>
/// Image lifetime: returned images belong to the cache. Draw them in the frame they were returned in and do not
/// keep them. An image evicted (memory budget) or replaced (file modified) is not disposed at once: it goes on a
/// list that <see cref="Get"/> drains, disposing only images that left the cache more than
/// <see cref="DisposeDelayMs"/> ago, so a frame that is still drawing one is safe. <see cref="Dispose"/> disposes
/// every image at once; call it only when the view no longer draws.
/// </para>
/// <para>
/// Formats: .jpg .jpeg .png .webp .gif (first frame) .bmp are decoded here with SKCodec, scaled during decode
/// where the codec can (JPEG 1/8 steps, WebP), turned upright by the EXIF orientation, then downscaled with high
/// quality filtering. Anything else (and any of those Skia fails on) goes to the fallback providers in order. A
/// file nobody can thumbnail is remembered as such until its modified time changes.
/// </para>
/// </summary>
public sealed class ThumbnailCache : IDisposable
{
    public const int StaleMs = 2000;
    public const int MaxQueued = 600;
    public const int DisposeDelayMs = 2000;
    internal static readonly int[] Buckets = { 64, 128, 256, 512 };
    /// <summary>Pictures larger than this (in pixels, before any scaled decode) are not decoded at full size.</summary>
    const long MaxFullDecodePixels = 120_000_000;
    const long NegativeBytes = 128;
    const int MaxDimensions = 50_000;

    static readonly HashSet<string> SkiaExts = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp" };

    readonly object gate = new();
    readonly IPreviewProvider[] fallback;
    readonly long budget;
    readonly ThumbnailQueue queue = new(StaleMs, MaxQueued);
    readonly Dictionary<(string Path, int Bucket), ThumbnailQueue.Request> inflight = new();
    readonly Dictionary<(string Path, int Bucket), Entry> entries = new();
    readonly LinkedList<(string Path, int Bucket)> lru = new();   // most recently used first
    readonly Dictionary<string, (int Width, int Height)> dims = new(StringComparer.OrdinalIgnoreCase);
    readonly Queue<(SKImage Image, long At)> retired = new();
    readonly Thread[] threads;
    readonly CancellationTokenSource stop = new();
    long bytes;
    bool disposed;

    sealed class Entry
    {
        public SKImage? Image;       // null: nothing could thumbnail this file
        public DateTime Modified;
        public long Bytes;
        public LinkedListNode<(string, int)> Node = null!;
    }

    /// <summary>A new thumbnail landed. Raised on a worker thread; the UI should request a frame.</summary>
    public event Action? Ready;

    public ThumbnailCache(IEnumerable<IPreviewProvider>? fallback = null, int workers = 3, long memoryBudgetBytes = 256L << 20)
    {
        this.fallback = fallback?.ToArray() ?? Array.Empty<IPreviewProvider>();
        budget = Math.Max(0, memoryBudgetBytes);
        threads = new Thread[Math.Max(1, workers)];
        for (int i = 0; i < threads.Length; i++)
        {
            threads[i] = new Thread(Work) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Explo thumbnails " + (i + 1) };
            threads[i].Start();
        }
    }

    internal static int BucketFor(int size)
    {
        foreach (var b in Buckets) if (size <= b) return b;
        return Buckets[^1];
    }

    /// <summary>
    /// The cached thumbnail for <paramref name="path"/> at <paramref name="size"/> (or larger), or null after
    /// queueing it. May return a smaller cached size while the asked one is decoded. Never blocks on decoding.
    /// </summary>
    public SKImage? Get(string path, int size, DateTime modifiedUtc)
    {
        int bucket = BucketFor(size);
        long now = Environment.TickCount64;
        lock (gate)
        {
            if (disposed) return null;
            DrainRetired(now);
            CancelStaleInflight(now);

            SKImage? smaller = null;
            foreach (var b in Buckets)
            {
                if (!entries.TryGetValue((path, b), out var e)) continue;
                if (e.Modified != modifiedUtc) { Remove((path, b), e); continue; }
                Touch(e);
                if (b >= bucket) return e.Image;
                smaller = e.Image;
            }

            // Nothing could thumbnail this version of the file: don't ask again every frame.
            if (entries.TryGetValue((path, 0), out var neg))
            {
                if (neg.Modified == modifiedUtc) { Touch(neg); return smaller; }
                Remove((path, 0), neg);
            }

            if (inflight.TryGetValue((path, bucket), out var running) && running.Modified == modifiedUtc)
                running.LastTouch = now;
            else if (queue.Touch(path, bucket, modifiedUtc, now))
                Monitor.Pulse(gate);
            return smaller;
        }
    }

    /// <summary>Nothing could thumbnail this version of the file (an unknown format, a damaged picture).</summary>
    public bool Failed(string path, DateTime modifiedUtc)
    {
        lock (gate) return entries.TryGetValue((path, 0), out var neg) && neg.Modified == modifiedUtc;
    }

    /// <summary>Original pixel size (upright) of a picture this cache has decoded, for "4000 × 3000" labels.
    /// Null until the file was decoded here; not filled for thumbnails that came from fallback providers.</summary>
    public (int Width, int Height)? Dimensions(string path)
    {
        lock (gate) return dims.TryGetValue(path, out var d) ? d : null;
    }

    // ---- for tests ----
    internal long CachedBytes { get { lock (gate) return bytes; } }
    internal int CachedImages { get { lock (gate) return entries.Values.Count(e => e.Image != null); } }
    internal int Pending { get { lock (gate) return queue.Count + inflight.Count; } }
    internal bool IsNegative(string path) { lock (gate) return entries.ContainsKey((path, 0)); }

    void Touch(Entry e)
    {
        if (e.Node.List != null && lru.First != e.Node) { lru.Remove(e.Node); lru.AddFirst(e.Node); }
    }

    void Remove((string, int) key, Entry e)
    {
        entries.Remove(key);
        if (e.Node.List != null) lru.Remove(e.Node);
        bytes -= e.Bytes;
        if (e.Image != null) retired.Enqueue((e.Image, Environment.TickCount64));
    }

    void DrainRetired(long now)
    {
        while (retired.Count > 0 && now - retired.Peek().At >= DisposeDelayMs) retired.Dequeue().Image.Dispose();
    }

    void CancelStaleInflight(long now)
    {
        foreach (var r in inflight.Values)
            if (now - r.LastTouch > StaleMs && !r.Cts.IsCancellationRequested) r.Cts.Cancel();
    }

    void Store(ThumbnailQueue.Request r, SKImage? image, (int, int)? size)
    {
        var key = (r.Path, image == null ? 0 : r.Bucket);
        if (entries.TryGetValue(key, out var old)) Remove(key, old);
        var e = new Entry { Image = image, Modified = r.Modified, Bytes = image == null ? NegativeBytes : (long)image.Width * image.Height * 4 };
        e.Node = lru.AddFirst(key);
        entries[key] = e;
        bytes += e.Bytes;
        if (size is { } d)
        {
            if (dims.Count >= MaxDimensions) dims.Clear();
            dims[r.Path] = d;
        }
        // Least recently used out, never the one that just landed.
        while (bytes > budget && lru.Last != null && lru.Last != e.Node)
        {
            var k = lru.Last.Value;
            Remove(k, entries[k]);
        }
    }

    void Work()
    {
        while (true)
        {
            ThumbnailQueue.Request? r;
            lock (gate)
            {
                while (true)
                {
                    if (disposed) return;
                    r = queue.TakeNewest(Environment.TickCount64);
                    if (r != null) break;
                    Monitor.Wait(gate, 500);
                }
                inflight[(r.Path, r.Bucket)] = r;
            }

            SKImage? image = null;
            (int, int)? size = null;
            bool done = false;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(r.Cts.Token, stop.Token);
            try
            {
                image = Produce(r.Path, r.Bucket, linked.Token, out size);
                done = true;
            }
            catch (OperationCanceledException) { }
            catch (Exception) { done = true; }   // a broken file: remembered as "no thumbnail"

            bool landed = false;
            lock (gate)
            {
                if (inflight.TryGetValue((r.Path, r.Bucket), out var cur) && cur == r) inflight.Remove((r.Path, r.Bucket));
                if (disposed || !done || r.Cts.IsCancellationRequested) image?.Dispose();
                else { Store(r, image, size); landed = image != null; }
            }
            r.Cts.Dispose();
            if (landed)
            {
                try { Ready?.Invoke(); } catch (Exception) { }
            }
        }
    }

    SKImage? Produce(string path, int bucket, CancellationToken ct, out (int, int)? size)
    {
        size = null;
        ct.ThrowIfCancellationRequested();
        if (SkiaExts.Contains(Path.GetExtension(path)))
        {
            var d = Decode(path, bucket, ct);
            if (d != null) { size = (d.Width, d.Height); return d.Image; }
        }
        foreach (var p in fallback)
        {
            ct.ThrowIfCancellationRequested();
            if (!p.CanPreview(path)) continue;
            PreviewResult? res;
            try { res = p.Load(path, bucket, false, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { continue; }
            if (res?.Image is not { } img) { res?.Dispose(); continue; }
            return Fit(img, bucket);   // the result's other parts hold nothing to free
        }
        return null;
    }

    /// <summary>A decoded thumbnail: the image, the picture's upright size and the size the codec decoded at.</summary>
    internal sealed record Decoded(SKImage Image, int Width, int Height, int DecodedWidth, int DecodedHeight);

    /// <summary>Decodes a picture with SKCodec close to <paramref name="bucket"/>, upright, fitted into it.</summary>
    internal static Decoded? Decode(string path, int bucket, CancellationToken ct)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var codec = SKCodec.Create(fs);
        if (codec == null) return null;
        var info = codec.Info;
        if (info.Width <= 0 || info.Height <= 0) return null;
        var origin = codec.EncodedOrigin;
        bool swap = SwapsSides(origin);

        float scale = Math.Min(1f, bucket / (float)Math.Max(info.Width, info.Height));
        var scaled = codec.GetScaledDimensions(scale);
        // JPEG picks a nearby n/8 step, which may fall below the bucket: step up until the decode covers it.
        int want = Math.Min(bucket, Math.Max(info.Width, info.Height));
        for (int i = 0; i < 32 && scale < 1f && Math.Max(scaled.Width, scaled.Height) < want; i++)
        {
            scale = Math.Min(1f, scale * 1.1f);
            scaled = codec.GetScaledDimensions(scale);
        }
        if (scaled.Width <= 0 || scaled.Height <= 0) scaled = new SKSizeI(info.Width, info.Height);
        ct.ThrowIfCancellationRequested();

        var bmp = DecodeAt(codec, scaled);
        if (bmp == null && (scaled.Width != info.Width || scaled.Height != info.Height))
        {
            if ((long)info.Width * info.Height > MaxFullDecodePixels) return null;
            bmp = DecodeAt(codec, new SKSizeI(info.Width, info.Height));
        }
        if (bmp == null) return null;
        ct.ThrowIfCancellationRequested();

        int dw = bmp.Width, dh = bmp.Height;
        var upright = Orient(bmp, origin);
        if (upright != bmp) bmp.Dispose();
        using (upright)
        {
            ct.ThrowIfCancellationRequested();
            var image = FitBitmap(upright, bucket);
            return new Decoded(image, swap ? info.Height : info.Width, swap ? info.Width : info.Height, dw, dh);
        }
    }

    static SKBitmap? DecodeAt(SKCodec codec, SKSizeI size)
    {
        var info = new SKImageInfo(size.Width, size.Height, SKImageInfo.PlatformColorType,
            codec.Info.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Premul);
        var bmp = new SKBitmap();
        if (!bmp.TryAllocPixels(info)) { bmp.Dispose(); return null; }
        var result = codec.GetPixels(info, bmp.GetPixels());
        if (result is SKCodecResult.Success or SKCodecResult.IncompleteInput) { bmp.NotifyPixelsChanged(); return bmp; }
        bmp.Dispose();
        return null;
    }

    internal static bool SwapsSides(SKEncodedOrigin o) =>
        o is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;

    /// <summary>
    /// Turns a bitmap stored with EXIF orientation <paramref name="origin"/> upright. Returns <paramref name="src"/>
    /// itself for TopLeft (and unknown values), otherwise a new bitmap the caller owns.
    /// </summary>
    internal static SKBitmap Orient(SKBitmap src, SKEncodedOrigin origin)
    {
        int w = src.Width, h = src.Height;
        SKMatrix m;
        switch (origin)
        {
            case SKEncodedOrigin.TopRight: m = new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1); break;       // mirror horizontally
            case SKEncodedOrigin.BottomRight: m = new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1); break;   // 180°
            case SKEncodedOrigin.BottomLeft: m = new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1); break;     // mirror vertically
            case SKEncodedOrigin.LeftTop: m = new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1); break;         // transpose
            case SKEncodedOrigin.RightTop: m = new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1); break;       // 90° clockwise
            case SKEncodedOrigin.RightBottom: m = new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1); break;   // transverse
            case SKEncodedOrigin.LeftBottom: m = new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1); break;     // 90° counter-clockwise
            default: return src;
        }
        bool swap = SwapsSides(origin);
        var dst = new SKBitmap(new SKImageInfo(swap ? h : w, swap ? w : h, src.ColorType, src.AlphaType));
        using var canvas = new SKCanvas(dst);
        canvas.Clear(SKColors.Transparent);
        canvas.SetMatrix(m);
        canvas.DrawBitmap(src, 0, 0);   // whole-pixel transforms: no filtering needed
        canvas.Flush();
        return dst;
    }

    static (int W, int H) FitSize(int w, int h, int bucket)
    {
        int max = Math.Max(w, h);
        if (max <= bucket) return (w, h);
        double s = bucket / (double)max;
        return (Math.Max(1, (int)Math.Round(w * s)), Math.Max(1, (int)Math.Round(h * s)));
    }

    static SKImage FitBitmap(SKBitmap bmp, int bucket)
    {
        var (tw, th) = FitSize(bmp.Width, bmp.Height, bucket);
        if (tw == bmp.Width && th == bmp.Height) return SKImage.FromBitmap(bmp);
        // Halve while far above the target (a big PNG is decoded at full size), then one high-quality step:
        // a single bicubic step from 20x the size would alias.
        var cur = bmp;
        try
        {
            while (cur.Width >= tw * 2 && cur.Height >= th * 2)
            {
                var half = cur.Resize(new SKImageInfo(Math.Max(tw, cur.Width / 2), Math.Max(th, cur.Height / 2), bmp.ColorType, bmp.AlphaType), SKFilterQuality.Medium)
                           ?? throw new InvalidDataException("Resize failed");
                if (cur != bmp) cur.Dispose();
                cur = half;
            }
            using var small = cur.Width == tw && cur.Height == th ? null
                : cur.Resize(new SKImageInfo(tw, th, bmp.ColorType, bmp.AlphaType), SKFilterQuality.High) ?? throw new InvalidDataException("Resize failed");
            return SKImage.FromBitmap(small ?? cur);
        }
        finally { if (cur != bmp) cur.Dispose(); }
    }

    /// <summary>An image from a provider, made raster and no larger than the bucket. Takes ownership of <paramref name="img"/>.</summary>
    static SKImage Fit(SKImage img, int bucket)
    {
        var (tw, th) = FitSize(img.Width, img.Height, bucket);
        if (tw == img.Width && th == img.Height) return img;
        using (img)
        {
            using var bmp = new SKBitmap(new SKImageInfo(tw, th, SKImageInfo.PlatformColorType, SKAlphaType.Premul));
            using (var pm = bmp.PeekPixels())
                if (!img.ScalePixels(pm, SKFilterQuality.High)) throw new InvalidDataException("Scale failed");
            return SKImage.FromBitmap(bmp);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            foreach (var r in inflight.Values) try { r.Cts.Cancel(); } catch (ObjectDisposedException) { }
            queue.Clear();
            Monitor.PulseAll(gate);
        }
        stop.Cancel();
        foreach (var t in threads) t.Join(5000);
        lock (gate)
        {
            foreach (var e in entries.Values) e.Image?.Dispose();
            entries.Clear();
            lru.Clear();
            bytes = 0;
            while (retired.Count > 0) retired.Dequeue().Image.Dispose();
        }
        stop.Dispose();
    }
}

/// <summary>
/// Thumbnail requests, newest touch first. Not thread-safe: <see cref="ThumbnailCache"/> uses it under its lock.
/// A request untouched for <c>staleMs</c>, or beyond the newest <c>maxCount</c>, is dropped and cancelled.
/// </summary>
internal sealed class ThumbnailQueue
{
    internal sealed class Request
    {
        public required string Path;
        public required int Bucket;
        public required DateTime Modified;
        public long Stamp;
        public long LastTouch;
        public readonly CancellationTokenSource Cts = new();
    }

    sealed class ByStamp : IComparer<Request>
    {
        public int Compare(Request? a, Request? b) => a!.Stamp.CompareTo(b!.Stamp);
    }

    readonly int staleMs, maxCount;
    readonly SortedSet<Request> order = new(new ByStamp());
    readonly Dictionary<(string, int), Request> byKey = new();
    long stamp;

    public ThumbnailQueue(int staleMs, int maxCount) { this.staleMs = staleMs; this.maxCount = maxCount; }

    public int Count => byKey.Count;

    /// <summary>Queues or re-stamps a request. True when it is new.</summary>
    public bool Touch(string path, int bucket, DateTime modified, long now)
    {
        bool added = false;
        if (byKey.TryGetValue((path, bucket), out var r))
        {
            order.Remove(r);
            r.Modified = modified;
        }
        else
        {
            r = new Request { Path = path, Bucket = bucket, Modified = modified };
            byKey[(path, bucket)] = r;
            added = true;
        }
        r.Stamp = ++stamp;
        r.LastTouch = now;
        order.Add(r);
        while (order.Count > maxCount) Drop(order.Min!);
        return added;
    }

    /// <summary>The most recently touched live request, removed from the queue; null when none.</summary>
    public Request? TakeNewest(long now)
    {
        // Stamps and touch times grow together, so the stale ones are at the low end.
        while (order.Count > 0 && now - order.Min!.LastTouch > staleMs) Drop(order.Min);
        if (order.Count == 0) return null;
        var r = order.Max!;
        order.Remove(r);
        byKey.Remove((r.Path, r.Bucket));
        return r;
    }

    public void Clear()
    {
        foreach (var r in byKey.Values) { r.Cts.Cancel(); r.Cts.Dispose(); }
        byKey.Clear();
        order.Clear();
    }

    void Drop(Request r)
    {
        order.Remove(r);
        byKey.Remove((r.Path, r.Bucket));
        r.Cts.Cancel();
        r.Cts.Dispose();
    }
}
