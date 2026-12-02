// Explo, MIT License. See LICENSE.
// Draws a ShredPlan (Explo.Animation/Shred.cs) with Skia: the item's picture fed through a slot, cut into strips
// that curl and fall as textured meshes, with paper scraps and sparks. Layer order and the look of the blade
// follow the macOSicons editor's shred effect (see docs/SHRED_EFFECT_ANALYSIS.md); the drawing is Explo's own.
using System.Numerics;
using Explo.Animation;
using SkiaSharp;

namespace Explo.Rendering;

public sealed class ShredRenderer : IDisposable
{
    public readonly ShredPlan Plan;
    /// <summary>The item's picture; texture pixels per logical pixel = <see cref="Scale"/>.</summary>
    public readonly SKImage Image;
    public readonly float Scale;

    readonly SKShader texture;
    readonly SKPaint stripPaint, imagePaint, fill = new() { IsAntialias = true }, shadowPaint, meshPaint;
    readonly SKColorFilter[] brightness;
    readonly SKShader shadeShader, bladeShader;
    readonly Vector2[] pts, tex;
    readonly Vector2[] clip = new Vector2[4];
    readonly SKPoint[][] stripPts, stripTex;
    readonly ushort[] indices;
    readonly SKPath clipPath = new();
    bool disposed;

    static readonly SKColor[] SparkColors =
    {
        new(255, 255, 255, 242), new(255, 240, 200, 242), new(205, 228, 255, 242),
    };
    static readonly SKShader[] SparkGlow = SparkColors.Select(c =>
        SKShader.CreateRadialGradient(new SKPoint(0, 0), 0.5f, new[] { c, c.WithAlpha(0) }, new[] { 0f, 0.7f }, SKShaderTileMode.Clamp)).ToArray();
    static readonly SKPath Star = MakeStar();

    static SKPath MakeStar()
    {
        // polygon(50% 0%, 62% 38%, 100% 50%, 62% 62%, 50% 100%, 38% 62%, 0% 50%, 38% 38%) on a unit square at 0,0.
        var p = new SKPath();
        float[] xy = { .5f, 0, .62f, .38f, 1, .5f, .62f, .62f, .5f, 1, .38f, .62f, 0, .5f, .38f, .38f };
        p.MoveTo(xy[0] - .5f, xy[1] - .5f);
        for (int i = 2; i < xy.Length; i += 2) p.LineTo(xy[i] - .5f, xy[i + 1] - .5f);
        p.Close();
        return p;
    }

    /// <summary>Takes ownership of <paramref name="image"/>.</summary>
    public ShredRenderer(ShredPlan plan, SKImage image, float scale)
    {
        Plan = plan; Image = image; Scale = scale;
        texture = image.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp);
        stripPaint = new SKPaint { Shader = texture, FilterQuality = SKFilterQuality.Low, IsAntialias = true };
        imagePaint = new SKPaint { FilterQuality = SKFilterQuality.Low, IsAntialias = true };
        shadowPaint = new SKPaint { IsAntialias = true, Color = new SKColor(0, 0, 0, 89), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 4) };
        meshPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 0.6f, Color = new SKColor(80, 220, 255, 200) };

        brightness = new SKColorFilter[plan.Strips.Length];
        for (int i = 0; i < brightness.Length; i++)
        {
            float b = plan.Strips[i].Brightness;
            brightness[i] = SKColorFilter.CreateColorMatrix(new[] { b, 0, 0, 0, 0, 0, b, 0, 0, 0, 0, 0, b, 0, 0, 0, 0, 0, 1, 0 });
        }
        float s = plan.SlotY;
        shadeShader = SKShader.CreateLinearGradient(new SKPoint(0, s + 4), new SKPoint(0, s + 22),
            new[] { new SKColor(0, 0, 0, 71), new SKColor(0, 0, 0, 0) }, SKShaderTileMode.Clamp);
        bladeShader = SKShader.CreateLinearGradient(new SKPoint(0, s - 5), new SKPoint(0, s + 5),
            new[] { new SKColor(0x4a, 0x4f, 0x57), new SKColor(0x23, 0x26, 0x2b), new SKColor(0x10, 0x12, 0x16), new SKColor(0x2c, 0x30, 0x37) },
            new[] { 0f, 0.38f, 0.52f, 1f }, SKShaderTileMode.Clamp);

        int n = plan.PointsPerStrip;
        pts = new Vector2[n]; tex = new Vector2[n];
        stripPts = new SKPoint[plan.Strips.Length][];
        stripTex = new SKPoint[plan.Strips.Length][];
        for (int i = 0; i < plan.Strips.Length; i++) { stripPts[i] = new SKPoint[n]; stripTex[i] = new SKPoint[n]; }
        int segs = plan.O.SegmentsPerStrip, rows = Math.Max(1, plan.O.RowsPerSegment);
        var idx = new List<ushort>();
        for (int g = 0; g < segs; g++)
            for (int r = 0; r < rows; r++)
            {
                int a = (g * (rows + 1) + r) * 2;
                idx.AddRange(new[] { (ushort)a, (ushort)(a + 1), (ushort)(a + 2), (ushort)(a + 1), (ushort)(a + 3), (ushort)(a + 2) });
            }
        indices = idx.ToArray();
    }

    /// <summary>Segments drawn per frame (diagnostics).</summary>
    public int Segments => Plan.Strips.Length * Plan.O.SegmentsPerStrip;

    /// <summary>
    /// Draws the effect at <paramref name="ms"/> since it started, with the item's top left at
    /// <paramref name="origin"/> (logical pixels). False once there is nothing more to draw.
    /// </summary>
    public bool Draw(SKCanvas c, SKPoint origin, float ms, bool showMesh = false)
    {
        if (disposed) return false;
        var plan = Plan; var o = plan.O;
        float r = o.DurationMs, t = Math.Clamp(ms / r, 0, 1), W = plan.W, H = plan.H, s = plan.SlotY, k = Scale;
        c.Save();
        c.Translate(origin.X, origin.Y);

        // 1. The part not fed yet, clipped above the slot (the original's container d with overflow: hidden).
        if (t < o.FeedFraction)
        {
            float ty = ShredPlan.Sample(plan.TopY, t), tx = ShredPlan.Sample(plan.TopX, t);
            c.Save();
            c.ClipRect(new SKRect(0, 0, W, s));
            c.DrawImage(Image, new SKRect(tx, ty, tx + W, ty + H), imagePaint);
            c.Restore();
        }

        // 2. Strips: textured meshes, each clipped by its own transformed box (clip-path: inset(...)).
        for (int i = 0; i < plan.Strips.Length; i++)
        {
            plan.StripMesh(i, t, pts, tex, clip, out float alpha);
            if (alpha <= 0.002f) continue;
            var sp = stripPts[i]; var st = stripTex[i];
            for (int j = 0; j < pts.Length; j++) { sp[j] = new SKPoint(pts[j].X, pts[j].Y); st[j] = new SKPoint(tex[j].X * k, tex[j].Y * k); }
            clipPath.Rewind();
            clipPath.MoveTo(clip[0].X, clip[0].Y);
            for (int j = 1; j < 4; j++) clipPath.LineTo(clip[j].X, clip[j].Y);
            clipPath.Close();
            c.Save();
            c.ClipPath(clipPath, SKClipOperation.Intersect, true);
            stripPaint.Color = SKColors.White.WithAlpha((byte)(alpha * 255));
            stripPaint.ColorFilter = brightness[i];
            c.DrawVertices(SKVertexMode.Triangles, sp, st, null, SKBlendMode.Modulate, indices, stripPaint);
            c.Restore();
            if (showMesh)
                for (int j = 0; j < indices.Length; j += 3)
                {
                    var a = sp[indices[j]]; var b = sp[indices[j + 1]]; var d = sp[indices[j + 2]];
                    c.DrawLine(a, b, meshPaint); c.DrawLine(b, d, meshPaint); c.DrawLine(d, a, meshPaint);
                }
        }

        // 3. Paper scraps: small pieces of the item's own picture.
        foreach (ref readonly var p in plan.Scraps.AsSpan())
        {
            if (ShredPlan.ScrapAt(p, ms) is not { } q) continue;
            c.Save();
            c.Translate(p.X + p.W / 2 + q.X, s + 2 + p.H / 2 + q.Y);
            c.RotateDegrees(q.Rot);
            var dst = new SKRect(-p.W / 2, -p.H / 2, p.W / 2, p.H / 2);
            using (var rr = new SKRoundRect(dst, 1)) c.ClipRoundRect(rr, SKClipOperation.Intersect, true);
            imagePaint.Color = SKColors.White.WithAlpha((byte)(q.Opacity * 255));
            c.DrawImage(Image, new SKRect(p.X * k, p.TexY * k, (p.X + p.W) * k, (p.TexY + p.H) * k), dst, imagePaint);
            imagePaint.Color = SKColors.White;
            c.Restore();
        }

        // 4. The shadow just below the slot.
        float shade = ShredPlan.Shade(t);
        if (shade > 0)
        {
            fill.Shader = shadeShader; fill.Color = SKColors.White.WithAlpha((byte)(shade * 255));
            c.DrawRect(new SKRect(0, s + 4, W, s + 22), fill);
            fill.Shader = null; fill.Color = SKColors.White;
        }

        // 5. The blade: a dark pill across the item with a black slot.
        var (bo, bs) = ShredPlan.Blade(t);
        if (o.EnableBlade && bo > 0)
        {
            c.Save();
            c.Translate(0, s); c.Scale(1, bs); c.Translate(0, -s);
            var bar = new SKRect(-6, s - o.BladeHeight / 2, W + 6, s + o.BladeHeight / 2);
            float br = o.BladeHeight / 2;
            shadowPaint.Color = new SKColor(0, 0, 0, (byte)(89 * bo));
            c.DrawRoundRect(new SKRect(bar.Left, bar.Top + 3, bar.Right, bar.Bottom + 3), br, br, shadowPaint);
            fill.Shader = bladeShader; fill.Color = SKColors.White.WithAlpha((byte)(bo * 255));
            c.DrawRoundRect(bar, br, br, fill);
            fill.Shader = null;
            c.Save();
            using (var rr = new SKRoundRect(bar, br)) c.ClipRoundRect(rr, SKClipOperation.Intersect, true);
            fill.Color = new SKColor(255, 255, 255, (byte)(71 * bo)); c.DrawRect(new SKRect(bar.Left, bar.Top, bar.Right, bar.Top + 1), fill);
            fill.Color = new SKColor(255, 255, 255, (byte)(15 * bo)); c.DrawRect(new SKRect(bar.Left, bar.Bottom - 1, bar.Right, bar.Bottom), fill);
            c.Restore();
            float sh = o.SlotHeight;
            var slot = new SKRect(bar.Left + 6, s - sh / 2, bar.Right - 6, s + sh / 2);
            fill.Color = new SKColor(255, 255, 255, (byte)(20 * bo)); c.DrawRoundRect(new SKRect(slot.Left, slot.Top + 1, slot.Right, slot.Bottom + 1), 2, 2, fill);
            fill.Color = SKColors.Black.WithAlpha((byte)(255 * bo)); c.DrawRoundRect(slot, 2, 2, fill);
            fill.Color = SKColors.White;
            c.Restore();
        }

        // 6. Sparks at the slot: four-point stars and soft dots.
        foreach (ref readonly var p in plan.Sparks.AsSpan())
        {
            if (SparkAt(p, ms) is not { } q) continue;
            c.Save();
            c.Translate(p.X + p.Size / 2 + q.X, p.Y + p.Size / 2 + q.Y);
            c.RotateDegrees(q.Rot);
            c.Scale(p.Size * q.Scale);
            if (p.Star) { fill.Color = SparkColors[p.Color].WithAlpha((byte)(242 * q.Opacity)); c.DrawPath(Star, fill); }
            else { fill.Shader = SparkGlow[p.Color]; fill.Color = SKColors.White.WithAlpha((byte)(255 * q.Opacity)); c.DrawRect(new SKRect(-0.5f, -0.5f, 0.5f, 0.5f), fill); fill.Shader = null; }
            fill.Color = SKColors.White;
            c.Restore();
        }
        c.Restore();
        return ms < o.LifeMs;
    }

    static (float X, float Y, float Scale, float Rot, float Opacity)? SparkAt(in ShredPlan.Spark p, float ms) => ShredPlan.SparkAt(p, ms);

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        stripPaint.Dispose(); imagePaint.Dispose(); fill.Dispose(); shadowPaint.Dispose(); meshPaint.Dispose();
        foreach (var b in brightness) b.Dispose();
        shadeShader.Dispose(); bladeShader.Dispose(); texture.Dispose(); clipPath.Dispose();
        Image.Dispose();
    }
}
