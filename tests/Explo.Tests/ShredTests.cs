// Explo, MIT License. See LICENSE.
// The delete animation (paper shredder): its maths, its drawing, and deleting real files on a headless Stage.
// Every file test writes only inside its own temporary folder. Set EXPLO_BUTTON_SHOTS to a folder to keep frames.
using System.Diagnostics;
using System.Numerics;
using Explo.Animation;
using Explo.FileSystem;
using Explo.Indexer;
using Explo.Platform.Windows;
using Explo.Rendering;
using Explo.Shell;
using Explo.UI;
using Explo.Workspaces;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace Explo.Tests;

public sealed class ShredMathTests
{
    [Fact]
    public void Feed_curve_is_the_originals_kt()
    {
        Assert.Equal(0, ShredPlan.Feed(-1));
        Assert.Equal(1, ShredPlan.Feed(2));
        Assert.Equal(MathF.Pow(0.5f, 1.12f), ShredPlan.Feed(0.5f), 5);
    }

    [Fact]
    public void Timings_of_the_reference_profile()
    {
        var o = ShredOptions.Original;
        var p = new ShredPlan(160, 100, o, seed: 1);
        Assert.Equal(16, p.Strips.Length);
        Assert.Equal(14, p.Scraps.Length);
        Assert.Equal(19, p.Sparks.Length);
        Assert.Equal(27, p.Strips[0].Y.Length);                 // 26 intervals
        Assert.Equal(4, p.Strips[0].SegRotX.Length);
        Assert.Equal(598, p.FeedMs, 3);                          // 1150 × 0.52
        Assert.Equal(50, p.SlotY);                               // round(h × 0.5)
        Assert.Equal(50 / 598f, p.FeedSpeed, 6);
        Assert.Equal(1350, o.LifeMs);
        Assert.Equal(10, p.StripW);
    }

    [Fact]
    public void A_strip_is_fed_through_the_slot_then_falls_away_and_fades()
    {
        var p = new ShredPlan(160, 100, seed: 7);
        foreach (var s in p.Strips)
        {
            Assert.Equal(0, s.Y[0]);
            Assert.Equal(p.SlotY, s.Clip[0]);                    // at first only what is below the slot shows
            Assert.Equal(1, s.Opacity[0]);
            Assert.Equal(0, s.Opacity[^1]);
            Assert.True(s.Y[^1] >= 100 + 200 - 1, $"ends below the item: {s.Y[^1]}");
            for (int e = 1; e < s.Y.Length; e++) Assert.True(s.Y[e] >= s.Y[e - 1], "never moves up");
            // While feeding, the visible part starts at the slot: clip + y = slot.
            for (int e = 0; e < s.Y.Length && e / 26f <= 0.52f; e++) Assert.Equal(p.SlotY, s.Clip[e] + s.Y[e], 3);
        }
    }

    /// <summary>
    /// Read off the original running in a browser (a 276 × 131 card, every animation paused at the same moment):
    /// the parts that don't depend on its random numbers must come out the same here.
    /// </summary>
    [Theory]
    [InlineData(0.0f, 0.0f, 66.0f, 0.0f, 0.0f)]
    [InlineData(0.1f, 10.45f, 55.564f, 1.0f, 1.0f)]
    [InlineData(0.25f, 29.09f, 36.925f, 1.0f, 1.0f)]
    [InlineData(0.5f, 63.16f, 2.84f, 1.0f, 1.0f)]
    [InlineData(0.75f, 66.0f, 0.0f, 1.0f, 1.0f)]
    [InlineData(0.9f, 66.0f, 0.0f, 0.375f, 0.455f)]
    [InlineData(1.0f, 66.0f, 0.0f, 0.0f, 0.0f)]
    public void Matches_the_original_measured_in_a_browser(float t, float topY, float clip, float blade, float shade)
    {
        var p = new ShredPlan(276, 131, seed: 5);
        Assert.Equal(66, p.SlotY);
        // The browser's figures are rounded to 2-3 decimals.
        Assert.Equal(topY, ShredPlan.Sample(p.TopY, t), 0.02);
        if (t <= 0.5f) foreach (var s in p.Strips) Assert.Equal(clip, ShredPlan.Sample(s.Clip, t), 0.02);
        Assert.Equal(blade, ShredPlan.Blade(t).Opacity, 0.002);
        Assert.Equal(shade, ShredPlan.Shade(t), 0.002);
    }

    [Fact]
    public void Strip_positions_fall_in_the_originals_range()
    {
        // The original at 0.75 / 0.9 / 1: strip y between 134-168, 229-319, 315-464 px (measured, random per strip).
        for (int seed = 0; seed < 20; seed++)
        {
            var p = new ShredPlan(276, 131, seed: seed);
            foreach (var s in p.Strips)
            {
                Assert.InRange(ShredPlan.Sample(s.Y, 0.75f), 120, 185);
                Assert.InRange(ShredPlan.Sample(s.Y, 0.9f), 215, 335);
                Assert.InRange(ShredPlan.Sample(s.Y, 1f), 331 - 0.01f, 451 + 0.01f);   // a + 200 + [0, 120]
            }
        }
    }

    [Fact]
    public void Same_seed_same_shred()
    {
        var a = new ShredPlan(120, 80, seed: 42);
        var b = new ShredPlan(120, 80, seed: 42);
        var c = new ShredPlan(120, 80, seed: 43);
        Assert.Equal(a.Strips[3].X, b.Strips[3].X);
        Assert.Equal(a.Scraps, b.Scraps);
        Assert.NotEqual(a.Strips[3].X, c.Strips[3].X);
    }

    [Fact]
    public void Keyframes_interpolate_linearly()
    {
        var track = new[] { 0f, 10f, 30f };
        Assert.Equal(0, ShredPlan.Sample(track, -1));
        Assert.Equal(5, ShredPlan.Sample(track, 0.25f), 4);
        Assert.Equal(20, ShredPlan.Sample(track, 0.75f), 4);
        Assert.Equal(30, ShredPlan.Sample(track, 2));
    }

    [Fact]
    public void Bezier_easing_matches_css()
    {
        Assert.Equal(0, CubicBezier.Ease.Eval(0));
        Assert.Equal(1, CubicBezier.Ease.Eval(1));
        Assert.Equal(0.5f, CubicBezier.Linear.Eval(0.5f), 4);
        Assert.Equal(0.8024f, CubicBezier.Ease.Eval(0.5f), 2);   // CSS "ease" at 50 % (browser value 0.8024)
        float last = 0;
        for (int i = 1; i <= 100; i++) { float v = CubicBezier.CardMove.Eval(i / 100f); Assert.True(v >= last - 1e-4f); last = v; }
    }

    [Fact]
    public void Flat_transforms_keep_the_strip_where_it_was()
    {
        // No rotation, no z: a segment and a strip map points onto themselves.
        var p = new Vector2(3, 7);
        Assert.Equal(p, ShredPlan.Segment(p, 10, 0, 0, 600));
        Assert.Equal(p + new Vector2(2, 5), ShredPlan.Outer(p, 10, 100, 2, 5, 0, 0, 750));
        // rotateX by 90°: the segment is seen edge-on, its points collapse onto its top edge.
        Assert.Equal(0, ShredPlan.Segment(new Vector2(5, 20), 10, MathF.PI / 2, 0, 600).Y, 3);
        // Towards the viewer (positive z) a strip looks larger: perspective 750 at z = 75 scales by 750 / 675.
        var q = ShredPlan.Outer(new Vector2(10, 50), 10, 100, 0, 0, 75, 0, 750);
        Assert.Equal(5 + 5 * 750f / 675, q.X, 3);
    }

    [Fact]
    public void Mesh_at_the_start_covers_the_item_without_gaps_and_maps_its_texture()
    {
        var plan = new ShredPlan(160, 100, seed: 3);
        int n = plan.PointsPerStrip;
        var pts = new Vector2[n]; var tex = new Vector2[n]; var clip = new Vector2[4];
        for (int k = 0; k < plan.Strips.Length; k++)
        {
            plan.StripMesh(k, 0, pts, tex, clip, out float alpha);
            Assert.Equal(1, alpha);
            Assert.Equal(k * 10, pts[0].X, 2);                    // top left of the strip
            Assert.Equal(0, pts[0].Y, 2);
            Assert.Equal(pts[0], tex[0]);                         // texture = where the pixel was
            // The last row of a segment meets the first row of the next one (the original's 0.5 px overlap).
            int perSeg = (plan.O.RowsPerSegment + 1) * 2;
            for (int g = 1; g < plan.O.SegmentsPerStrip; g++)
                Assert.True(pts[g * perSeg].Y <= pts[g * perSeg - 2].Y + 0.01f, "segments overlap, no gap");
            Assert.Equal(100, pts[n - 1].Y, 1);
            Assert.Equal(plan.SlotY, clip[0].Y, 2);              // clipped to below the slot
        }
    }

    [Fact]
    public void Quality_profiles()
    {
        Assert.Equal((8, 2), (ShredOptions.For(ShredQuality.Low).Strips, ShredOptions.For(ShredQuality.Low).SegmentsPerStrip));
        Assert.Equal((16, 4), (ShredOptions.For(ShredQuality.Original).Strips, ShredOptions.For(ShredQuality.Original).SegmentsPerStrip));
        Assert.Equal((24, 6), (ShredOptions.For(ShredQuality.High).Strips, ShredOptions.For(ShredQuality.High).SegmentsPerStrip));
        Assert.Equal((32, 8), (ShredOptions.For(ShredQuality.Ultra).Strips, ShredOptions.For(ShredQuality.Ultra).SegmentsPerStrip));
        Assert.Equal(0, (ShredOptions.Original with { EnableSparks = false }).SparkCount);
    }

    [Fact]
    public void Same_progress_draws_the_same_at_any_frame_rate()
    {
        // The state is a function of time only: a shred stepped at 30 fps and at 144 fps looks the same at 0.6 s.
        // The renderer owns its picture (SKImage.Subset of the whole image is the same object), so each gets its own.
        using var a = new ShredRenderer(new ShredPlan(120, 80, seed: 9), Card(120, 80), 1);
        using var b = new ShredRenderer(new ShredPlan(120, 80, seed: 9), Card(120, 80), 1);
        using var sa = SKSurface.Create(new SKImageInfo(300, 500)); using var sb = SKSurface.Create(new SKImageInfo(300, 500));
        for (float t = 0; t < 600; t += 1000 / 30f) { sa.Canvas.Clear(); a.Draw(sa.Canvas, new SKPoint(90, 40), t); }
        for (float t = 0; t < 600; t += 1000 / 144f) { sb.Canvas.Clear(); b.Draw(sb.Canvas, new SKPoint(90, 40), t); }
        sa.Canvas.Clear(); a.Draw(sa.Canvas, new SKPoint(90, 40), 600);
        sb.Canvas.Clear(); b.Draw(sb.Canvas, new SKPoint(90, 40), 600);
        using var ia = sa.Snapshot(); using var ib = sb.Snapshot();
        using var pa = ia.PeekPixels(); using var pb = ib.PeekPixels();
        Assert.True(pa.GetPixelSpan().SequenceEqual(pb.GetPixelSpan()));
    }

    internal static SKImage Card(int w, int h, bool transparent = false)
    {
        using var s = SKSurface.Create(new SKImageInfo(w, h));
        s.Canvas.Clear(SKColors.Transparent);
        using var p = new SKPaint { IsAntialias = true, Color = transparent ? new SKColor(120, 200, 255, 140) : new SKColor(70, 120, 200) };
        s.Canvas.DrawRoundRect(new SKRect(0, 0, w, h), 10, 10, p);
        p.Color = SKColors.White;
        s.Canvas.DrawRect(new SKRect(10, 10, w - 10, 22), p);
        return s.Snapshot();
    }
}

[Collection("measurements")]
public sealed class ShredStageTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "explo-shred-" + Guid.NewGuid().ToString("N")[..8]);
    readonly ITestOutputHelper log;
    const int W = 900, H = 600;
    readonly SKSurface surface = SKSurface.Create(new SKImageInfo(W, H));
    int saved;

    public ShredStageTests(ITestOutputHelper log)
    {
        this.log = log;
        Directory.CreateDirectory(dir);
        // The text file the test deletes, and neighbours so the layout has something to close the gap with.
        File.WriteAllText(Path.Combine(dir, "note.txt"), string.Concat(Enumerable.Repeat("Explo shred test. ", 2000)));
        File.WriteAllText(Path.Combine(dir, "second.txt"), string.Concat(Enumerable.Repeat("Second file. ", 1500)));
        for (int i = 0; i < 4; i++) File.WriteAllBytes(Path.Combine(dir, $"keep{i}.bin"), new byte[20_000 * (i + 1)]);
    }

    public void Dispose() { surface.Dispose(); try { Directory.Delete(dir, true); } catch (IOException) { } }

    Stage NewStage(int view = 0)
    {
        var s = new Stage(new IndexService(), new DefaultShellService(), new WorkspaceState { DeleteAnimation = 0 }, new InProcessClipboard(), null,
            OperatingSystem.IsWindows() ? new WindowsChangeWatcherFactory() : new DefaultChangeWatcherFactory()) { FixedDt = 1 / 60f };
        s.ReducedMotion = false;
        s.Scan(dir);
        for (int i = 0; i < 2000 && !s.Ready; i++) { Frame(s); Thread.Sleep(2); }
        Assert.True(s.Ready, "scan");
        if (view != 0) s.SetViewForShot((ViewMode)view);
        for (int i = 0; i < 400 && Frame(s); i++) Thread.Sleep(1);
        return s;
    }

    bool Frame(Stage s, string? save = null)
    {
        bool more = s.Frame(surface.Canvas, W, H, surface);
        var dirOut = Environment.GetEnvironmentVariable("EXPLO_BUTTON_SHOTS");
        if (save != null && !string.IsNullOrEmpty(dirOut))
        {
            using var img = surface.Snapshot();
            using var png = img.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(Path.Combine(dirOut, $"{save}-{saved++:000}.png"), png.ToArray());
        }
        return more;
    }

    void Key(Stage s, Keys k, bool shift = false) { s.Push(new In { Kind = InKind.Key, Key = k, Shift = shift }); Frame(s); }

    void DeletePermanently(Stage s, string name)
    {
        s.SelectByName(name);
        Frame(s); Frame(s);
        Key(s, Keys.Delete, shift: true);     // "Delete permanently?" (tests have no Recycle Bin)
        for (int i = 0; i < 30; i++) Frame(s);
        Key(s, Keys.Enter);
    }

    static SKBitmap Grab(SKSurface surface)
    {
        var bmp = new SKBitmap(W, H);
        surface.ReadPixels(bmp.Info, bmp.GetPixels(), bmp.RowBytes, 0, 0);
        return bmp;
    }

    static int Changed(SKBitmap a, SKBitmap b, SKRectI r)
    {
        int n = 0;
        for (int y = Math.Max(0, r.Top); y < Math.Min(H, r.Bottom); y++)
            for (int x = Math.Max(0, r.Left); x < Math.Min(W, r.Right); x++)
            {
                SKColor p = a.GetPixel(x, y), q = b.GetPixel(x, y);
                if (Math.Abs(p.Red - q.Red) + Math.Abs(p.Green - q.Green) + Math.Abs(p.Blue - q.Blue) > 30) n++;
            }
        return n;
    }

    [Fact]
    public void Deleting_a_text_file_shreds_it_and_the_file_is_gone()
    {
        using var s = NewStage();
        string path = Path.Combine(dir, "note.txt");
        var rect = s.DrawnRect(path) ?? throw new Xunit.Sdk.XunitException("note.txt is not on screen");
        using var before = Grab(surface);
        DeletePermanently(s, "note.txt");
        Assert.True(s.ShredCount == 1 || s.PendingDeleteCount == 1, "the shred started");
        var sw = Stopwatch.StartNew();
        SKBitmap? mid = null;
        int frames = 0;
        bool moved = false;
        while (sw.Elapsed.TotalSeconds < 10)
        {
            bool more = Frame(s, frames % 4 == 0 ? "shred" : null);
            frames++;
            moved |= s.LayoutMoving;
            if (frames == 40) mid = Grab(surface);   // 0.66 s in: strips falling below the item
            if (!more && s.ShredCount == 0) break;
            Thread.Sleep(4);
        }
        log.WriteLine($"{frames} frames, rect {rect}");
        Assert.False(File.Exists(path), "the file was deleted");
        Assert.Equal(0, s.ShredCount);
        Assert.Null(s.DrawnRect(path));
        Assert.NotNull(mid);
        // Below the item (where the strips fall), the picture changed while the effect played.
        var below = SKRectI.Round(new SKRect(rect.Left - 20, rect.Bottom, rect.Right + 20, rect.Bottom + 200));
        int changed = Changed(before, mid!, below);
        log.WriteLine($"changed below the item at 0.66 s: {changed} px");
        Assert.True(changed > 200, $"strips fall below the item ({changed} px changed)");
        Assert.True(moved, "the other items moved into the gap (FLIP)");
        Assert.False(Frame(s), "nothing keeps drawing after the effect");
        mid!.Dispose();
    }

    [Fact]
    public void Pressing_delete_again_while_it_plays_does_not_delete_twice()
    {
        using var s = NewStage();
        DeletePermanently(s, "note.txt");
        Frame(s);
        int ops = s.Ops.Operations.Count;
        Key(s, Keys.Delete, shift: true);          // the shredded item is no longer part of the selection
        for (int i = 0; i < 10; i++) Frame(s);
        Assert.Equal(ops, s.Ops.Operations.Count);
        Assert.False(s.DialogOpen, "no second confirmation");
    }

    [Fact]
    public void Two_items_shred_at_once()
    {
        using var s = NewStage();
        s.SelectByName("note.txt"); s.SelectAlsoForShot("second.txt");
        Frame(s); Frame(s);
        Key(s, Keys.Delete, shift: true);
        for (int i = 0; i < 30; i++) Frame(s);
        Key(s, Keys.Enter);
        Frame(s);
        Assert.Equal(2, s.ShredCount);
        Settle(s);
        Assert.False(File.Exists(Path.Combine(dir, "note.txt")));
        Assert.False(File.Exists(Path.Combine(dir, "second.txt")));
        Assert.Equal(0, s.ShredCount);
    }

    [Fact]
    public void A_delete_that_fails_brings_the_item_back()
    {
        if (!OperatingSystem.IsWindows()) return;   // an open file can't be deleted only on Windows
        using var s = NewStage();
        string path = Path.Combine(dir, "note.txt");
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            DeletePermanently(s, "note.txt");
            Frame(s);
            Assert.Equal(1, s.ShredCount);
            // The operation asks what to do about the locked file, or fails: either way, cancel it.
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < 10 && s.Ops.Operations.Any(o => !o.Finished))
            {
                if (s.DialogOpen) Key(s, Keys.Escape);
                Frame(s); Thread.Sleep(5);
            }
        }
        Settle(s);
        Assert.True(File.Exists(path));
        Assert.Equal(0, s.ShredCount);
        Assert.NotNull(s.DrawnRect(path));          // drawn again
    }

    [Theory]
    [InlineData(1)]   // fade
    [InlineData(2)]   // none
    public void Fade_and_no_animation_still_delete(int setting)
    {
        using var s = NewStage();
        s.State.DeleteAnimation = setting;
        DeletePermanently(s, "note.txt");
        if (setting == 2) Assert.Equal(0, s.ShredCount + s.PendingDeleteCount);
        Settle(s);
        Assert.False(File.Exists(Path.Combine(dir, "note.txt")));
        Assert.Equal(0, s.ShredCount);
    }

    [Fact]
    public void Reduced_motion_turns_the_shredder_into_a_fade()
    {
        using var s = NewStage();
        s.ReducedMotion = true;
        Assert.Equal(DeleteEffect.Fade, s.EffectiveDeleteEffect);
        s.ReducedMotion = false;
        Assert.Equal(DeleteEffect.Shred, s.EffectiveDeleteEffect);
    }

    [Fact]
    public void Without_a_surface_to_copy_from_the_delete_still_happens()
    {
        // The classic view copies the item's pixels from the window's surface; with none, there is no picture.
        using var s = NewStage(view: 1);
        s.SelectByName("note.txt");
        for (int i = 0; i < 3; i++) s.Frame(surface.Canvas, W, H, null);
        s.Push(new In { Kind = InKind.Key, Key = Keys.Delete, Shift = true });
        for (int i = 0; i < 30; i++) s.Frame(surface.Canvas, W, H, null);
        s.Push(new In { Kind = InKind.Key, Key = Keys.Enter });
        s.Frame(surface.Canvas, W, H, null);
        Assert.Equal(0, s.ShredCount);
        Settle(s);
        Assert.False(File.Exists(Path.Combine(dir, "note.txt")));
    }

    [Fact]
    public void Views_with_round_or_3D_items_delete_without_the_animation()
    {
        using var s = NewStage(view: 3);   // bubbles
        DeletePermanently(s, "note.txt");
        Assert.Equal(0, s.ShredCount + s.PendingDeleteCount);
        Settle(s);
        Assert.False(File.Exists(Path.Combine(dir, "note.txt")));
    }

    [Fact]
    public void Classic_view_shreds_a_row()
    {
        using var s = NewStage(view: 1);
        DeletePermanently(s, "note.txt");
        Frame(s);
        Assert.Equal(1, s.ShredCount);
        for (int i = 0; i < 90; i++) Frame(s, i % 6 == 0 ? "classic" : null);
        Settle(s);
        Assert.False(File.Exists(Path.Combine(dir, "note.txt")));
    }

    void Settle(Stage s)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < 10)
        {
            bool more = Frame(s);
            if (!more && s.ShredCount == 0 && !s.Ops.Operations.Any(o => !o.Finished)) break;
            Thread.Sleep(more ? 4 : 30);
        }
    }
}

[Collection("measurements")]   // timings and process-wide memory and handle counts: not with other tests running
public sealed class ShredLoadTests
{
    readonly ITestOutputHelper log;
    public ShredLoadTests(ITestOutputHelper log) => this.log = log;

    [Fact]
    public void A_thousand_shreds_in_a_row_free_what_they_take()
    {
        using var surface = SKSurface.Create(new SKImageInfo(400, 500));
        void Run(int count)
        {
            for (int i = 0; i < count; i++)
            {
                using var fx = new ShredRenderer(new ShredPlan(160, 100, seed: i), ShredMathTests.Card(160, 100), 1);
                for (float t = 0; t <= 1350; t += 150) fx.Draw(surface.Canvas, new SKPoint(120, 40), t);
            }
        }
        Run(50);   // warm up
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        long before = GC.GetTotalMemory(true);
        int handles = Process.GetCurrentProcess().HandleCount;
        var sw = Stopwatch.StartNew();
        Run(1000);
        sw.Stop();
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        long after = GC.GetTotalMemory(true);
        int handlesAfter = Process.GetCurrentProcess().HandleCount;
        log.WriteLine($"1000 shreds × 10 frames: {sw.ElapsedMilliseconds} ms ({sw.Elapsed.TotalMilliseconds / 10000:0.000} ms a frame); managed {before / 1024} → {after / 1024} KB; handles {handles} → {handlesAfter}");
        Assert.True(after - before < 4 * 1024 * 1024, $"managed memory grew by {(after - before) / 1024} KB");
        Assert.True(handlesAfter - handles < 50, $"handles grew by {handlesAfter - handles}");
    }

    [Fact]
    public void Ten_at_once_cost_little_per_frame()
    {
        using var surface = SKSurface.Create(new SKImageInfo(1200, 800));
        var fx = Enumerable.Range(0, 10).Select(i => new ShredRenderer(new ShredPlan(160, 100, seed: i), ShredMathTests.Card(160, 100), 1)).ToArray();
        var sw = Stopwatch.StartNew(); int frames = 0;
        for (float t = 0; t <= 1350; t += 1000 / 60f, frames++)
        {
            surface.Canvas.Clear();
            for (int i = 0; i < fx.Length; i++) fx[i].Draw(surface.Canvas, new SKPoint(20 + i % 5 * 230, 40 + i / 5 * 350), t);
        }
        sw.Stop();
        foreach (var f in fx) f.Dispose();
        double ms = sw.Elapsed.TotalMilliseconds / frames;
        log.WriteLine($"10 shreds at once: {ms:0.00} ms a frame (CPU raster)");
        // One 60 Hz frame on a desk machine; shared CI runners (the Intel macOS VMs especially) get a wider budget.
        double budget = Environment.GetEnvironmentVariable("CI") is "true" or "1" ? 40 : 16;
        Assert.True(ms < budget, $"{ms:0.0} ms a frame");
    }
}
