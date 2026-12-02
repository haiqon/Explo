// Explo, MIT License. See LICENSE.
// Derived from Chop (https://github.com/whostea/chop), Ui.cs (drawing part of class Ui) and
//   StageDraw.cs (Stage.Glass)
//   Copyright (c) 2026 whostea, MIT License.

using System.Collections.Concurrent;
using SkiaSharp;

namespace Explo.Rendering;

/// <summary>
/// Skia drawing primitives shared by every Explo view: rounded fills, nine-patch glows, cached text
/// fitting and frosted glass panels. One instance per render thread; set <see cref="C"/> (and
/// <see cref="Surface"/> for glass backdrops) at the start of each frame.
/// </summary>
public sealed class Painter
{
    public SKCanvas C = null!;
    /// <summary>The surface being drawn, used for glass backdrop blur. May be null (then glass is a translucent fill).</summary>
    public SKSurface? Surface;

    readonly SKPaint p = new() { IsAntialias = true };
    readonly SKPaint tp = new() { IsAntialias = true, SubpixelText = true };
    static readonly SKTypeface Regular = Face(SKFontStyleWeight.Normal), Bold = Face(SKFontStyleWeight.SemiBold);

    static SKTypeface Face(SKFontStyleWeight w)
    {
        foreach (string f in new[] { "Inter", "Segoe UI Variable Text", "Segoe UI", "SF Pro Text", "Helvetica Neue", "Noto Sans", "DejaVu Sans" })
        {
            var t = SKTypeface.FromFamilyName(f, w, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
            if (t != null && t.FamilyName.Equals(f, StringComparison.OrdinalIgnoreCase)) return t;
        }
        return SKTypeface.FromFamilyName(null, w, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright) ?? SKTypeface.Default;
    }

    /// <summary>
    /// A card zoomed far in can be millions of pixels wide; Skia still walks (and, for blurs and anti-aliased
    /// clips, rasterizes) the whole shape. Cut it to what is visible plus a margin wide enough that its rounded
    /// corners and shadow never show the cut.
    /// </summary>
    public SKRect Visible(SKRect r, float margin)
    {
        var b = C.LocalClipBounds;
        if (b.IsEmpty) return r;
        float l = b.Left - margin, t = b.Top - margin, rt = b.Right + margin, bt = b.Bottom + margin;
        if (r.Left >= l && r.Top >= t && r.Right <= rt && r.Bottom <= bt) return r;
        return new SKRect(Math.Max(r.Left, l), Math.Max(r.Top, t), Math.Min(r.Right, rt), Math.Min(r.Bottom, bt));
    }

    /// <summary>
    /// Clip to a rounded card; a plain rectangle only when the corners are too small to see. (QA: a pill-shaped
    /// toast, small but fully round, showed its blurred glass as a square box at 200 % scale.)
    /// </summary>
    public void ClipCard(SKRect r, float rad)
    {
        r = Visible(r, rad + 4);
        if (rad >= 2) { using var rr = new SKRoundRect(r, rad); C.ClipRoundRect(rr, SKClipOperation.Intersect, true); }
        else C.ClipRect(r);
    }

    public void Fill(SKRect r, float rad, SKColor c)
    {
        r = Visible(r, rad + 4);
        p.Style = SKPaintStyle.Fill; p.Color = c; p.Shader = null; p.MaskFilter = null;
        if (rad <= 0) C.DrawRect(r, p); else C.DrawRoundRect(r, rad, rad, p);
    }

    /// <summary>A rounded rect filled with a two-stop gradient, top to bottom or left to right.</summary>
    public void FillGradient(SKRect r, float rad, SKColor a, SKColor b, bool horizontal = false)
    {
        if (a == b) { Fill(r, rad, a); return; }
        var end = horizontal ? new SKPoint(r.Right, r.Top) : new SKPoint(r.Left, r.Bottom);
        using var sh = SKShader.CreateLinearGradient(new SKPoint(r.Left, r.Top), end, new[] { a, b }, SKShaderTileMode.Clamp);
        p.Style = SKPaintStyle.Fill; p.Color = SKColors.White; p.Shader = sh; p.MaskFilter = null;
        C.DrawRoundRect(r, rad, rad, p);
        p.Shader = null;
    }

    /// <summary>
    /// The glass edge of a control, matching <see cref="Glass"/>: light catching the top half and a hairline
    /// rim that is bright along the top and fades towards the bottom. <paramref name="strength"/> 1 is the
    /// resting look of a button; hover and accent raise it.
    /// </summary>
    public void Bevel(SKRect r, float rad, float strength)
    {
        if (strength <= 0.01f || r.Height < 4) return;
        byte A(float a) => (byte)Math.Clamp(a * strength, 0, 255);
        using (var sh = SKShader.CreateLinearGradient(new SKPoint(0, r.Top), new SKPoint(0, r.MidY),
                   new[] { new SKColor(255, 255, 255, A(26)), SKColors.Transparent }, SKShaderTileMode.Clamp))
        {
            p.Style = SKPaintStyle.Fill; p.Color = SKColors.White; p.Shader = sh; p.MaskFilter = null;
            C.DrawRoundRect(r, rad, rad, p);
        }
        var rim = r; rim.Inflate(-0.5f, -0.5f);
        using (var sh = SKShader.CreateLinearGradient(new SKPoint(0, rim.Top), new SKPoint(0, rim.Bottom),
                   new[] { new SKColor(255, 255, 255, A(70)), new SKColor(255, 255, 255, A(14)) }, SKShaderTileMode.Clamp))
        {
            p.Style = SKPaintStyle.Stroke; p.StrokeWidth = 1; p.Shader = sh;
            C.DrawRoundRect(rim, Math.Max(0, rad - 0.5f), Math.Max(0, rad - 0.5f), p);
        }
        p.Shader = null; p.Style = SKPaintStyle.Fill;
    }

    /// <summary>
    /// A highlighted row (menu item under the pointer, picked result, selected list entry): a wash of the accent
    /// gradient that fades towards the right, with a lit rim. <paramref name="t"/> 0..1 fades it in;
    /// <paramref name="danger"/> uses red for destructive items.
    /// </summary>
    public void Highlight(SKRect r, float rad, float t, bool danger = false)
    {
        if (t <= 0.01f) return;
        var a = danger ? Theme.Danger : Theme.Accent;
        var b = danger ? Theme.DangerTo : Theme.AccentTo;
        FillGradient(r, rad, a.A(0.30f * t), b.A(0.13f * t), horizontal: true);
        using (var sh = SKShader.CreateLinearGradient(new SKPoint(r.Left, 0), new SKPoint(r.Right, 0),
                   new[] { a.A(0.55f * t), b.A(0.18f * t) }, SKShaderTileMode.Clamp))
        {
            var rim = r; rim.Inflate(-0.5f, -0.5f);
            p.Style = SKPaintStyle.Stroke; p.StrokeWidth = 1; p.Color = SKColors.White; p.Shader = sh; p.MaskFilter = null;
            C.DrawRoundRect(rim, Math.Max(0, rad - 0.5f), Math.Max(0, rad - 0.5f), p);
            p.Shader = null; p.Style = SKPaintStyle.Fill;
        }
        Bevel(r, rad, 0.45f * t);
    }

    /// <summary>
    /// A text field: a well sunk into the glass (dark at the top, a faint rim lit along the bottom edge).
    /// <paramref name="hot"/> brightens the rim; <paramref name="focus"/> 0..1 adds a ring in the accent gradient
    /// and a soft glow.
    /// </summary>
    public void Well(SKRect r, float rad, float hot, float focus)
    {
        if (focus > 0.01f) Glow(r, rad, 14, 0, Theme.Mix(Theme.Accent, Theme.AccentTo, 0.5f).A(0.30f * focus));
        FillGradient(r, rad, Theme.Mix(new SKColor(13, 14, 19), new SKColor(18, 20, 26), focus),
                     Theme.Mix(new SKColor(24, 27, 34), new SKColor(28, 31, 40), Math.Max(hot, focus)));
        var rim = r; rim.Inflate(-0.5f, -0.5f);
        float rr = Math.Max(0, rad - 0.5f);
        // Inner shadow along the top, light along the bottom: the reverse of a raised button.
        using (var sh = SKShader.CreateLinearGradient(new SKPoint(0, rim.Top), new SKPoint(0, rim.Bottom),
                   new[] { new SKColor(0, 0, 0, 120), new SKColor(255, 255, 255, (byte)(16 + 22 * hot)) }, SKShaderTileMode.Clamp))
        {
            p.Style = SKPaintStyle.Stroke; p.StrokeWidth = 1; p.Color = SKColors.White; p.Shader = sh; p.MaskFilter = null;
            C.DrawRoundRect(rim, rr, rr, p);
        }
        if (focus > 0.01f)
            using (var sh = SKShader.CreateLinearGradient(new SKPoint(r.Left, 0), new SKPoint(r.Right, 0),
                       new[] { Theme.Accent.A(0.9f * focus), Theme.AccentTo.A(0.9f * focus) }, SKShaderTileMode.Clamp))
            {
                p.StrokeWidth = 1.4f; p.Shader = sh;
                C.DrawRoundRect(rim, rr, rr, p);
            }
        p.Shader = null; p.Style = SKPaintStyle.Fill;
    }

    /// <summary>A shortcut key drawn as a small raised keycap, right-aligned at <paramref name="right"/>. Returns its width.</summary>
    public float KeyCap(string key, float right, float cy, float size = 11, float alpha = 1)
    {
        float w = Measure(key, size) + 14;
        var r = new SKRect(right - w, cy - 10, right, cy + 10);
        FillGradient(r, 6, new SKColor(52, 57, 70).A(alpha), new SKColor(36, 40, 50).A(alpha));
        // The key's front edge: a darker lip along the bottom.
        Fill(new SKRect(r.Left + 1, r.Bottom - 2.5f, r.Right - 1, r.Bottom), 3, new SKColor(0, 0, 0, (byte)(90 * alpha)));
        Bevel(r, 6, 0.9f * alpha);
        Text(key, r.MidX, r.MidY - 0.5f, size, Theme.Text.A(0.85f * alpha), false, 0);
        return w;
    }

    SKImage? dotTile; int dotTileSize; float dotTileRadius; SKColor dotTileColor;

    /// <summary>
    /// A grid of dots <paramref name="spacing"/> px apart, one of them at (<paramref name="originX"/>, <paramref name="originY"/>),
    /// over <paramref name="area"/>: one tile with a dot, repeated by a shader. Drawing every dot as its own circle
    /// cost up to 8,000 draw calls a frame.
    /// </summary>
    public void DotGrid(SKRect area, float spacing, float originX, float originY, float radius, SKColor color)
    {
        if (spacing < 2) return;
        int t = (int)MathF.Ceiling(spacing);
        var solid = color.WithAlpha(255);
        if (dotTile == null || dotTileSize != t || dotTileRadius != radius || dotTileColor != solid)
        {
            dotTile?.Dispose();
            using var tile = SKSurface.Create(new SKImageInfo(t, t, SKColorType.Rgba8888, SKAlphaType.Premul));
            tile.Canvas.Clear(SKColors.Transparent);
            using (var dot = new SKPaint { IsAntialias = true, Color = solid })
                tile.Canvas.DrawCircle(t / 2f, t / 2f, radius * t / spacing, dot);
            dotTile = tile.Snapshot();
            dotTileSize = t; dotTileRadius = radius; dotTileColor = solid;
        }
        // The tile is a whole number of pixels; the matrix stretches it to the exact spacing and puts a dot on the origin.
        float k = spacing / t;
        var m = SKMatrix.CreateScale(k, k).PostConcat(SKMatrix.CreateTranslation(originX - spacing / 2, originY - spacing / 2));
        using var sh = dotTile.ToShader(SKShaderTileMode.Repeat, SKShaderTileMode.Repeat, m);
        p.Style = SKPaintStyle.Fill; p.Color = SKColors.White.WithAlpha(color.Alpha); p.Shader = sh; p.MaskFilter = null;
        C.DrawRect(area, p);
        p.Shader = null;
    }

    public void Stroke(SKRect r, float rad, SKColor c, float w = 1)
    {
        r = Visible(r, rad + w + 4);
        p.Style = SKPaintStyle.Stroke; p.StrokeWidth = w; p.Color = c; p.Shader = null; p.MaskFilter = null;
        C.DrawRoundRect(r, rad, rad, p);
        p.Style = SKPaintStyle.Fill;
    }

    public void Line(float x0, float y0, float x1, float y1, SKColor c, float w = 1)
    {
        p.Style = SKPaintStyle.Stroke; p.StrokeWidth = w; p.Color = c; p.Shader = null; p.MaskFilter = null;
        C.DrawLine(x0, y0, x1, y1, p);
        p.Style = SKPaintStyle.Fill;
    }

    /// <summary>Explo's mark: a rounded square in the accent gradient with a window and a pane inside.</summary>
    public void Logo(float cx, float cy, float size, bool glow = true)
    {
        var r = new SKRect(cx - size / 2, cy - size / 2, cx + size / 2, cy + size / 2);
        float rad = size * 0.26f;
        if (glow) Halo(cx, cy, size * 0.95f, Theme.Mix(Theme.Accent, Theme.AccentTo, 0.45f), 0.38f);
        if (LogoImage is { } art)
        {
            // The artwork's rounded square fills most of the image (the rest is margin and its shadow), so the
            // image is drawn a little larger to give the mark the size asked for.
            float s = size / LogoFill;
            using var paint = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.High };
            C.DrawImage(art, new SKRect(cx - s / 2, cy - s / 2, cx + s / 2, cy + s / 2), paint);
            return;
        }
        DrawnLogo(r, size, rad);
    }

    /// <summary>
    /// A round, centred glow that fades smoothly to nothing at <paramref name="radius"/>: for marks that are not
    /// rectangles (the logo), where the rectangular <see cref="Glow"/> showed as a square haze.
    /// </summary>
    public void Halo(float cx, float cy, float radius, SKColor c, float alpha)
    {
        using var sh = SKShader.CreateRadialGradient(new SKPoint(cx, cy), radius,
            new[] { c.A(alpha), c.A(alpha * 0.45f), c.A(0) }, new[] { 0.35f, 0.62f, 1f }, SKShaderTileMode.Clamp);
        p.Style = SKPaintStyle.Fill; p.Color = SKColors.White; p.Shader = sh; p.MaskFilter = null;
        C.DrawCircle(cx, cy, radius, p);
        p.Shader = null;
    }

    /// <summary>The share of the icon image taken by the rounded square (measured on icons/icon_512x512.png).</summary>
    public const float LogoFill = 0.94f;

    /// <summary>The app icon artwork, decoded once; null if the resource is missing (the logo is then drawn).</summary>
    public static SKImage? LogoImage => logoImage.Value;
    static readonly Lazy<SKImage?> logoImage = new(() =>
    {
        using var s = typeof(Painter).Assembly.GetManifestResourceStream("explo-logo.png");
        if (s == null) return null;
        using var data = SKData.Create(s);
        return SKImage.FromEncodedData(data)?.ToRasterImage(true);
    });

    /// <summary>The mark drawn with shapes, used when the artwork is not available.</summary>
    void DrawnLogo(SKRect r, float size, float rad)
    {
        using (var sh = SKShader.CreateLinearGradient(new SKPoint(r.Left, r.Top), new SKPoint(r.Right, r.Bottom),
                   new[] { new SKColor(255, 110, 160), new SKColor(150, 90, 255) }, SKShaderTileMode.Clamp))
        using (var paint = new SKPaint { IsAntialias = true, Shader = sh })
            C.DrawRoundRect(r, rad, rad, paint);
        var a = r; a.Inflate(-size * 0.2f, -size * 0.2f);
        Stroke(a, size * 0.1f, SKColors.White.A(0.95f), Math.Max(1.2f, size * 0.06f));
        var b = new SKRect(a.Left + a.Width * 0.38f, a.Top + a.Height * 0.38f, a.Right - a.Width * 0.12f, a.Bottom - a.Height * 0.12f);
        Fill(b, size * 0.05f, SKColors.White.A(0.95f));
    }

    // ---------- per-item drawing without per-item Skia objects ----------
    // A view draws up to tens of thousands of balls, slices and bars a frame. Creating an SKPaint, SKShader or
    // SKPath for each costs a native object, a finalizer and an entry in SkiaSharp's handle table: megabytes a
    // frame and frequent collections. These reuse one paint and one path, and cache gradients drawn in unit
    // space (the canvas is scaled onto each item), keyed by colour.

    readonly SKPaint stroker = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };
    readonly SKPaint shaded = new() { IsAntialias = true, Color = SKColors.Black };
    readonly SKPath scratch = new();
    readonly Dictionary<ulong, SKShader> gradients = new();

    /// <summary>The shared stroke paint, set up for one draw call (valid until the next call).</summary>
    public SKPaint Stroker(float width, SKColor c, SKStrokeCap cap = SKStrokeCap.Butt, bool antialias = true)
    {
        stroker.StrokeWidth = width; stroker.Color = c; stroker.StrokeCap = cap; stroker.IsAntialias = antialias;
        return stroker;
    }

    public void FillPath(SKPath path, SKColor c)
    {
        p.Style = SKPaintStyle.Fill; p.Color = c; p.Shader = null; p.MaskFilter = null;
        C.DrawPath(path, p);
    }

    /// <summary>An empty path to build one shape in (valid until the next call).</summary>
    public SKPath Scratch() { scratch.Reset(); return scratch; }

    SKShader Keep(ulong key, SKShader sh)
    {
        if (gradients.Count > 4096) { foreach (var g in gradients.Values) g.Dispose(); gradients.Clear(); }
        return gradients[key] = sh;
    }

    /// <summary>A lit sphere (light from the upper left): WarpTree's file shading, as Bubbles and Tree draw files.</summary>
    public void Ball(float x, float y, float r, SKColor col)
    {
        ulong key = 0x1_0000_0000UL | (uint)col;
        shaded.Shader = gradients.TryGetValue(key, out var sh) ? sh : Keep(key, SKShader.CreateRadialGradient(new SKPoint(-0.45f, -0.6f), 1.55f,
            new[] { Theme.Mix(col, SKColors.White, 0.45f), col, Theme.Mix(col, SKColors.Black, 0.55f) }, new[] { 0f, 0.45f, 1f }, SKShaderTileMode.Clamp));
        shaded.IsAntialias = true;
        C.Save(); C.Translate(x, y); C.Scale(r);
        C.DrawCircle(0, 0, 1, shaded);
        C.Restore();
        shaded.Shader = null;
    }

    readonly SKPaint glowPaint = new() { IsAntialias = true };

    /// <summary>A round glow fading from <paramref name="col"/> at the centre to nothing at radius r (cached per colour).</summary>
    public void GlowDot(float x, float y, float r, SKColor col, float alpha)
    {
        if (alpha <= 0.004f || r <= 0.5f) return;
        ulong key = 0x5_0000_0000UL | (uint)col.WithAlpha(255);
        glowPaint.Shader = gradients.TryGetValue(key, out var sh) ? sh : Keep(key, SKShader.CreateRadialGradient(new SKPoint(0, 0), 1,
            new[] { col.WithAlpha(255), col.WithAlpha(110), col.WithAlpha(28), col.WithAlpha(0) }, new[] { 0f, 0.22f, 0.55f, 1f }, SKShaderTileMode.Clamp));
        glowPaint.Color = SKColors.White.WithAlpha((byte)Math.Clamp(alpha * 255, 0, 255));
        C.Save(); C.Translate(x, y); C.Scale(r);
        C.DrawCircle(0, 0, 1, glowPaint);
        C.Restore();
        glowPaint.Shader = null;
    }

    /// <summary>
    /// A disc of the panels' frosted glass (see <see cref="Glass"/>): their dark tint with a sheen across the top.
    /// Nested discs deepen the tint, so depth reads without colour. Bubbles draws folders with it.
    /// </summary>
    public void GlassDisc(float x, float y, float r, float alpha = 1)
    {
        int q = (int)Math.Round(Math.Clamp(alpha, 0, 1) * 32);
        if (q == 0 || r <= 0.5f) return;
        ulong key = 0x6_0000_0000UL | (uint)q;
        float k = q / 32f;
        var tint = new SKColor(24, 26, 34);
        shaded.Shader = gradients.TryGetValue(key, out var sh) ? sh : Keep(key, SKShader.CreateLinearGradient(new SKPoint(0, -1), new SKPoint(0, 1),
            new[] { Theme.Mix(tint, SKColors.White, 0.10f).A(0.34f * k), tint.A(0.30f * k), tint.A(0.34f * k) }, new[] { 0f, 0.35f, 1f }, SKShaderTileMode.Clamp));
        shaded.IsAntialias = true;
        C.Save(); C.Translate(x, y); C.Scale(r);
        C.DrawCircle(0, 0, 1, shaded);
        C.Restore();
        shaded.Shader = null;
    }

    /// <summary>The selection ring: the accent gradient (pink to violet) round a circle.</summary>
    public void AccentRing(float x, float y, float r, float width)
    {
        if (r <= 0.5f) return;
        ulong key = 0x7_0000_0000UL;
        accentRing.Shader = gradients.TryGetValue(key, out var sh) ? sh : Keep(key, SKShader.CreateLinearGradient(new SKPoint(-1, -1), new SKPoint(1, 1),
            new[] { Theme.Accent, Theme.AccentTo }, null, SKShaderTileMode.Clamp));
        accentRing.StrokeWidth = width / r;
        C.Save(); C.Translate(x, y); C.Scale(r);
        C.DrawCircle(0, 0, 1, accentRing);
        C.Restore();
        accentRing.Shader = null;
    }

    readonly SKPaint accentRing = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };

    /// <summary>A bar rounded top to bottom (light above, shade below): the flame graph's cushion.</summary>
    public void Bar(SKRect r, SKColor col, bool antialias)
    {
        ulong key = 0x2_0000_0000UL | (uint)col;
        shaded.Shader = gradients.TryGetValue(key, out var sh) ? sh : Keep(key, SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, 1),
            new[] { Theme.Mix(col, SKColors.White, 0.22f), col, Theme.Mix(col, SKColors.Black, 0.30f) }, new[] { 0f, 0.4f, 1f }, SKShaderTileMode.Clamp));
        shaded.IsAntialias = antialias;
        C.Save(); C.Translate(r.Left, r.Top); C.Scale(r.Width, r.Height);
        C.DrawRect(0, 0, 1, 1, shaded);
        C.Restore();
        shaded.Shader = null;
    }

    /// <summary>
    /// Fills a path given in unit space around a centre (radius 1 = <paramref name="radius"/> pixels) with a radial
    /// cushion that is lightest at the centre and brightest at <paramref name="mid"/>; then, in the same space, an
    /// outline of <paramref name="hair"/> pixels and an optional second one.
    /// </summary>
    public void RadialCushion(SKPath unitPath, float cx, float cy, float radius, SKColor col, float mid, SKColor hairColor, float hair, SKColor? outline = null, float outlineWidth = 0)
    {
        int q = (int)Math.Round(Math.Clamp(mid, 0, 1) * 1024);
        ulong key = 0x3_0000_0000UL | ((ulong)q << 40) | (uint)col;
        shaded.Shader = gradients.TryGetValue(key, out var sh) ? sh : Keep(key, SKShader.CreateRadialGradient(new SKPoint(0, 0), 1,
            new[] { Theme.Mix(col, SKColors.White, 0.10f), col, Theme.Mix(col, SKColors.Black, 0.18f) }, new[] { 0f, q / 1024f, 1f }, SKShaderTileMode.Clamp));
        shaded.IsAntialias = true;
        C.Save(); C.Translate(cx, cy); C.Scale(radius);
        C.DrawPath(unitPath, shaded);
        if (hair > 0) C.DrawPath(unitPath, Stroker(hair / radius, hairColor));
        if (outline is { } oc) C.DrawPath(unitPath, Stroker(outlineWidth / radius, oc));
        C.Restore();
        shaded.Shader = null;
    }

    public void Ring(float x, float y, float r, SKColor c, float w = 1.5f)
    {
        p.Style = SKPaintStyle.Stroke; p.StrokeWidth = w; p.Color = c; p.Shader = null; p.MaskFilter = null;
        C.DrawCircle(x, y, r, p);
        p.Style = SKPaintStyle.Fill;
    }

    public void Circle(float x, float y, float r, SKColor c)
    {
        p.Style = SKPaintStyle.Fill; p.Color = c; p.Shader = null; p.MaskFilter = null;
        C.DrawCircle(x, y, r, p);
    }

    /// <summary>
    /// Soft drop shadow / glow behind a rounded rect. A real blur per call costs a blur of the whole area every frame,
    /// which hundreds of cards can't afford, so each (blur, radius) pair is blurred once into a small white nine-patch
    /// and stretched over the rect, tinted by the paint colour.
    /// </summary>
    public void Glow(SKRect r, float rad, float blur, float dy, SKColor c)
    {
        if (c.Alpha == 0 || r.Width <= 0 || r.Height <= 0) return;
        r = Visible(r, rad + blur * 2 + Math.Abs(dy) + 8);
        int b = Math.Max(1, (int)MathF.Round(blur));
        float rq = MathF.Round(Math.Max(0, rad) * 2) / 2;
        var (img, pad, corner) = GlowImage(b, rq);
        r.Offset(0, dy);
        var dst = new SKRect(r.Left - pad, r.Top - pad, r.Right + pad, r.Bottom + pad);
        p.Style = SKPaintStyle.Fill; p.Color = c; p.Shader = null; p.MaskFilter = null;
        // Only the ring: the middle of a glow sits under the card it belongs to.
        float k = pad + corner;
        float kx = Math.Min(k, dst.Width / 2), ky = Math.Min(k, dst.Height / 2);
        int sz = img.Width;
        float s0 = k;
        float x0 = dst.Left, x1 = dst.Left + kx, x2 = dst.Right - kx, x3 = dst.Right;
        float y0 = dst.Top, y1 = dst.Top + ky, y2 = dst.Bottom - ky, y3 = dst.Bottom;
        void Part(float sl, float st, float sr, float sb, float dl, float dt, float dr, float db)
        {
            if (dr - dl < 0.01f || db - dt < 0.01f) return;
            C.DrawImage(img, new SKRect(sl, st, sr, sb), new SKRect(dl, dt, dr, db), p);
        }
        Part(0, 0, kx, ky, x0, y0, x1, y1);
        Part(sz - kx, 0, sz, ky, x2, y0, x3, y1);
        Part(0, sz - ky, kx, sz, x0, y2, x1, y3);
        Part(sz - kx, sz - ky, sz, sz, x2, y2, x3, y3);
        Part(s0, 0, s0 + 1, ky, x1, y0, x2, y1);
        Part(s0, sz - ky, s0 + 1, sz, x1, y2, x2, y3);
        Part(0, s0, kx, s0 + 1, x0, y1, x1, y2);
        Part(sz - kx, s0, sz, s0 + 1, x2, y1, x3, y2);
        if (pad > Math.Min(r.Width, r.Height) / 2) Part(s0, s0, s0 + 1, s0 + 1, x1, y1, x2, y2);
    }

    static readonly Dictionary<(int, float), (SKImage, int, int)> glows = new();

    static (SKImage img, int pad, int corner) GlowImage(int blur, float rad)
    {
        lock (glows)
        {
            if (glows.TryGetValue((blur, rad), out var g)) return g;
            float sigma = blur * 0.5f;
            int pad = (int)MathF.Ceiling(sigma * 3) + 1, corner = (int)MathF.Ceiling(rad);
            int size = 2 * (pad + corner) + 1;
            using var surf = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Alpha8, SKAlphaType.Premul));
            surf.Canvas.Clear(SKColors.Transparent);
            using (var mf = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, sigma))
            using (var bp = new SKPaint { IsAntialias = true, Color = SKColors.White, MaskFilter = mf })
                surf.Canvas.DrawRoundRect(new SKRect(pad, pad, size - pad, size - pad), rad, rad, bp);
            g = (surf.Snapshot(), pad, corner);
            if (glows.Count > 512) glows.Clear();
            glows[(blur, rad)] = g;
            return g;
        }
    }

    // ---------- text ----------

    public float Measure(string s, float size, bool bold = false)
    {
        var face = bold ? Bold : Regular;
        tp.TextSize = size;
        if (!NeedsFallback(s, face)) { tp.Typeface = face; return tp.MeasureText(s); }
        float w = 0;
        foreach (var (start, len, f) in Runs(s, face, bold)) { tp.Typeface = f; w += tp.MeasureText(s.Substring(start, len)); }
        tp.Typeface = face;
        return w;
    }

    // ---------- font fallback ----------
    // The interface face (Inter, Segoe UI...) has no Chinese, Japanese or Korean glyphs, and file names can hold any
    // script. Text with characters the face lacks is drawn in runs, each in a system font that has them
    // (SKFontManager.MatchCharacter), on the main face's baseline.

    static readonly ConcurrentDictionary<(int, bool), SKTypeface?> fallbacks = new();
    static readonly ConcurrentDictionary<(SKTypeface, int), bool> has = new();

    /// <summary>Whether a character is drawn in <paramref name="face"/> itself.</summary>
    static bool Covers(SKTypeface face, int cp) => cp < 0x0250 || has.GetOrAdd((face, cp), k => k.Item1.ContainsGlyph(k.Item2));

    static int CodePoint(string s, int i, out int n)
    {
        if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { n = 2; return char.ConvertToUtf32(s[i], s[i + 1]); }
        n = 1; return s[i];
    }

    static bool NeedsFallback(string s, SKTypeface face)
    {
        foreach (char ch in s) if (ch >= 0x0250) return NeedsFallbackSlow(s, face);
        return false;
    }

    static bool NeedsFallbackSlow(string s, SKTypeface face)
    {
        for (int i = 0; i < s.Length;)
        {
            int cp = CodePoint(s, i, out int n);
            if (!Covers(face, cp) && FallbackFor(cp, false) != null) return true;
            i += n;
        }
        return false;
    }

    /// <summary>A system face with a glyph for <paramref name="cp"/>, or null (then the main face draws its box).</summary>
    static SKTypeface? FallbackFor(int cp, bool bold) => fallbacks.GetOrAdd((cp, bold), k =>
    {
        var style = new SKFontStyle(k.Item2 ? SKFontStyleWeight.SemiBold : SKFontStyleWeight.Normal, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
        var t = SKFontManager.Default.MatchCharacter(null, style, Explo.Core.L.Bcp47, k.Item1);
        return t != null && t.ContainsGlyph(k.Item1) ? t : null;
    });

    /// <summary>Splits text into runs that one face can draw. Spaces and ASCII punctuation stay in the run they are in.</summary>
    static List<(int Start, int Len, SKTypeface Face)> Runs(string s, SKTypeface face, bool bold)
    {
        var runs = new List<(int, int, SKTypeface)>();
        int start = 0; SKTypeface? cur = null;
        for (int i = 0; i < s.Length;)
        {
            int cp = CodePoint(s, i, out int n);
            SKTypeface f;
            if (!Covers(face, cp)) f = FallbackFor(cp, bold) ?? face;
            else if (cur != null && cp < 0x80 && !char.IsLetterOrDigit((char)cp)) f = cur;
            else f = face;
            if (cur != null && f != cur) { runs.Add((start, i - start, cur)); start = i; }
            cur = f;
            i += n;
        }
        if (cur != null) runs.Add((start, s.Length - start, cur));
        return runs;
    }

    /// <summary>Draws text vertically centred on cy. align: -1 left, 0 centre, 1 right. Returns the width.</summary>
    public float Text(string? s, float x, float cy, float size, SKColor c, bool bold = false, int align = -1)
    {
        if (string.IsNullOrEmpty(s)) return 0;
        var face = bold ? Bold : Regular;
        tp.Typeface = face; tp.TextSize = size; tp.Color = c;
        var m = tp.FontMetrics;
        float baseline = cy - (m.Ascent + m.Descent) / 2;
        if (!NeedsFallback(s, face))
        {
            float w = tp.MeasureText(s);
            C.DrawText(s, align < 0 ? x : align == 0 ? x - w / 2 : x - w, baseline, tp);
            return w;
        }
        var runs = Runs(s, face, bold);
        var parts = new string[runs.Count];
        float total = 0;
        for (int i = 0; i < runs.Count; i++) { parts[i] = s.Substring(runs[i].Start, runs[i].Len); tp.Typeface = runs[i].Face; total += tp.MeasureText(parts[i]); }
        float px = align < 0 ? x : align == 0 ? x - total / 2 : x - total;
        for (int i = 0; i < runs.Count; i++)
        {
            tp.Typeface = runs[i].Face;
            C.DrawText(parts[i], px, baseline, tp);
            px += tp.MeasureText(parts[i]);
        }
        tp.Typeface = face;
        return total;
    }

    static readonly SKTypeface MonoFace = MonoTypeface();

    static SKTypeface MonoTypeface()
    {
        foreach (string f in new[] { "Cascadia Mono", "Consolas", "JetBrains Mono", "SF Mono", "Menlo", "DejaVu Sans Mono", "Liberation Mono", "Noto Sans Mono" })
        {
            var t = SKTypeface.FromFamilyName(f);
            if (t != null && t.FamilyName.Equals(f, StringComparison.OrdinalIgnoreCase)) return t;
        }
        return SKTypeface.FromFamilyName("monospace") ?? SKTypeface.Default;
    }

    /// <summary>Monospaced text (code, hex), left-aligned and vertically centred on cy. Returns the width.</summary>
    public float Mono(string? s, float x, float cy, float size, SKColor c)
    {
        if (string.IsNullOrEmpty(s)) return 0;
        tp.Typeface = MonoFace; tp.TextSize = size; tp.Color = c;
        var m = tp.FontMetrics;
        C.DrawText(s, x, cy - (m.Ascent + m.Descent) / 2, tp);
        return tp.MeasureText(s);
    }

    /// <summary>The advance of one monospaced character.</summary>
    public float MonoWidth(float size) { tp.Typeface = MonoFace; tp.TextSize = size; return tp.MeasureText("0"); }

    readonly Dictionary<(string, int, float, bool), string> fits = new();

    /// <summary>Shortens text with an ellipsis so it fits maxW (cached per string and width).</summary>
    public string Fit(string s, float maxW, float size, bool bold = false)
    {
        if (string.IsNullOrEmpty(s) || maxW <= 0) return "";
        var key = (s, (int)maxW, size, bold);
        if (fits.TryGetValue(key, out var hit)) return hit;
        string res;
        if (Measure(s, size, bold) <= maxW) res = s;
        else
        {
            int lo = 0, hi = s.Length - 1;
            while (lo < hi) { int m = (lo + hi + 1) / 2; if (Measure(s[..m] + "…", size, bold) <= maxW) lo = m; else hi = m - 1; }
            res = lo <= 1 ? "" : s[..lo] + "…";
        }
        if (fits.Count > 8192) fits.Clear();
        fits[key] = res;
        return res;
    }

    /// <summary>Word-wraps text into lines no wider than maxW.</summary>
    public List<string> Wrap(string s, float maxW, float size, bool bold = false)
    {
        var lines = new List<string>();
        foreach (var para in s.Split('\n'))
        {
            var cur = "";
            foreach (var w0 in para.Split(' '))
            {
                var word = w0;
                // A word wider than the line (a long path) is broken by characters.
                while (Measure(word, size, bold) > maxW && word.Length > 1)
                {
                    if (cur.Length > 0) { lines.Add(cur); cur = ""; }
                    int n = word.Length - 1;
                    while (n > 1 && Measure(word[..n], size, bold) > maxW) n--;
                    lines.Add(word[..n]); word = word[n..];
                }
                var next = cur.Length == 0 ? word : cur + " " + word;
                if (Measure(next, size, bold) <= maxW || cur.Length == 0) cur = next;
                else { lines.Add(cur); cur = word; }
            }
            lines.Add(cur);
        }
        return lines;
    }

    // ---------- panels ----------

    /// <summary>Floating panel: shadow, translucent body, hairline highlight.</summary>
    public void Card(SKRect r, float rad, float alpha = 1)
    {
        Glow(r, rad, 34, 10, new SKColor(0, 0, 0, (byte)(130 * alpha)));
        Fill(r, rad, Theme.Panel.A(0.96f * alpha));
        Stroke(r, rad, new SKColor(255, 255, 255, (byte)(22 * alpha)));
    }

    readonly SKPaint glassPaint = new() { IsAntialias = true, FilterQuality = SKFilterQuality.Medium };
    SKImage? backdrop; float backdropSigma; bool backdropValid; int backdropW, backdropH;

    /// <summary>
    /// Starts a new layer of glass: the next <see cref="Glass"/> takes a fresh copy of what is drawn so far. Panels
    /// that sit side by side (header, dock, info panel) share one copy; a card, menu or dialog drawn over them
    /// starts a new layer so it frosts the panels too.
    /// </summary>
    public void NewLayer() => backdropValid = false;

    /// <summary>
    /// The frame so far, blurred once for the whole layer at half resolution (it is blurred anyway, and a quarter of
    /// the pixels blur four times faster). Each glass panel used to copy, flush and blur its own part: six panels,
    /// six round trips to the GPU per frame.
    /// </summary>
    SKImage? Backdrop(float sigma)
    {
        if (backdropValid && backdropSigma == sigma) return backdrop;
        backdrop?.Dispose(); backdrop = null;
        backdropValid = true; backdropSigma = sigma;
        C.Flush();
        using var snap = Surface!.Snapshot();
        if (snap == null) return null;
        backdropW = snap.Width; backdropH = snap.Height;
        var info = new SKImageInfo(Math.Max(1, snap.Width / 2), Math.Max(1, snap.Height / 2), SKColorType.Rgba8888, SKAlphaType.Premul);
        using var half = Surface.Context is GRRecordingContext gpu ? SKSurface.Create(gpu, false, info) : SKSurface.Create(info);
        if (half == null) return null;
        if (glassBlur == null || glassSigma != sigma / 2) { glassBlur?.Dispose(); glassBlur = SKImageFilter.CreateBlur(sigma / 2, sigma / 2, SKShaderTileMode.Clamp); glassSigma = sigma / 2; }
        using (var paint = new SKPaint { ImageFilter = glassBlur, FilterQuality = SKFilterQuality.Medium })
            half.Canvas.DrawImage(snap, new SKRect(0, 0, info.Width, info.Height), paint);
        backdrop = half.Snapshot();
        return backdrop;
    }

    SKImageFilter? glassBlur; float glassSigma;

    /// <summary>
    /// Frosted glass: the layer's blurred backdrop (see <see cref="Backdrop"/>) drawn clipped to the rounded rect,
    /// then tinted, given a top sheen and a hairline outline. Without a surface it falls back to a translucent fill.
    /// </summary>
    public void Glass(SKRect r, float rad, float alpha = 1, SKColor? outline = null)
    {
        if (alpha <= 0.01f || r.Width < 2 || r.Height < 2) return;
        var c = C;
        bool blurred = false;
        SKImage? img = null;
        if (Surface != null)
        {
            var m = c.TotalMatrix;
            float scale = MathF.Sqrt(Math.Abs(m.ScaleX * m.ScaleY - m.SkewX * m.SkewY));
            // Rounded so a card that scales in doesn't rebuild the layer for every new sigma.
            img = Backdrop(MathF.Round(18 * Math.Max(0.5f, scale)));
        }
        Glow(r, rad, 36, 12, new SKColor(0, 0, 0, (byte)(150 * alpha)));
        if (img != null)
        {
            c.Save();
            ClipCard(r, rad);
            c.ResetMatrix();
            glassPaint.Color = SKColors.White.WithAlpha((byte)(255 * alpha));
            c.DrawImage(img, new SKRect(0, 0, backdropW, backdropH), glassPaint);
            c.Restore();
            blurred = true;
        }
        Fill(r, rad, new SKColor(24, 26, 34, (byte)((blurred ? 120 : 235) * alpha)));
        using (var sh = SKShader.CreateLinearGradient(new SKPoint(0, r.Top), new SKPoint(0, r.Top + Math.Min(r.Height, 60)),
                   new[] { new SKColor(255, 255, 255, (byte)(22 * alpha)), SKColors.Transparent }, SKShaderTileMode.Clamp))
        {
            p.Shader = sh; p.Style = SKPaintStyle.Fill; p.MaskFilter = null; p.Color = SKColors.White;
            c.DrawRoundRect(r, rad, rad, p);
            p.Shader = null;
        }
        var o = outline ?? new SKColor(255, 255, 255, 46);
        Stroke(r, rad, o.A(alpha), 1.2f);
        var inner = r; inner.Inflate(-1.5f, -1.5f);
        Stroke(inner, Math.Max(0, rad - 1.5f), new SKColor(255, 255, 255, (byte)(10 * alpha)), 1);
    }
}
