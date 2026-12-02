// Explo, MIT License. See LICENSE.
// The paper-shredder delete effect. A native re-implementation, written for Explo, of the behaviour of the
// "shred" effect in the macOSicons web editor (https://macosicons.com/editor/docs, module _nuxt/B_0v_eez.js,
// functions shred/jt). No code of that site is included; its timings, formulas and random ranges were read
// from the public page and rebuilt here (docs/SHRED_EFFECT_ANALYSIS.md lists each one and where it went).
// This file is the plan and the maths only (no drawing): Explo.Rendering.ShredRenderer draws it.
using System.Numerics;

namespace Explo.Animation;

public enum ShredQuality { Low, Original, High, Ultra }

/// <summary>How a shred looks and lasts. <see cref="Original"/> is the reference profile, matching the original.</summary>
public sealed record ShredOptions
{
    /// <summary>Total length of the animation (the original's Q.duration).</summary>
    public float DurationMs { get; init; } = 1150;
    /// <summary>Time after the animation before the effect is removed (the original waits duration + 200 ms).</summary>
    public float CleanupMs { get; init; } = 200;
    public int Strips { get; init; } = 16;
    public int SegmentsPerStrip { get; init; } = 4;
    /// <summary>Keyframe intervals per strip (the original's Tt = 26, so 27 keyframes).</summary>
    public int KeyframeIntervals { get; init; } = 26;
    /// <summary>Part of the duration spent feeding the top half into the slot (the original's $ = 0.52).</summary>
    public float FeedFraction { get; init; } = 0.52f;
    /// <summary>Exponent of the feed curve: kt(x) = clamp(x, 0, 1)^1.12.</summary>
    public float FeedExponent { get; init; } = 1.12f;
    /// <summary>Where the blade sits, as a fraction of the item's height.</summary>
    public float BladePosition { get; init; } = 0.5f;
    public float BladeHeight { get; init; } = 10;
    public float SlotHeight { get; init; } = 3;
    public float StripPerspective { get; init; } = 750;
    public float SegmentPerspective { get; init; } = 600;
    /// <summary>Curl already present while feeding (the original's Et = 0.18); it grows to 1 as a strip falls.</summary>
    public float FeedCurl { get; init; } = 0.18f;
    /// <summary>Paper scraps; null: the original's count, clamp(round(strips × 0.9), 10, 18) (14 for 16 strips).</summary>
    public int? Debris { get; init; }
    /// <summary>Sparks at the slot; null: the original's count, clamp(round(strips × 1.2), 14, 24) (19 for 16 strips).</summary>
    public int? Sparks { get; init; }
    public float MaxSnapshotScale { get; init; } = 2;
    public bool EnableDebris { get; init; } = true;
    public bool EnableSparks { get; init; } = true;
    public bool EnableBlade { get; init; } = true;
    /// <summary>Perspective and the curl of the segments; off: the strips stay flat (they still sway and fall).</summary>
    public bool EnablePerspective { get; init; } = true;
    /// <summary>Rows each segment is split into, so perspective is interpolated without a visible fold.</summary>
    public int RowsPerSegment { get; init; } = 2;
    /// <summary>Null: a new random seed for every shred, as in the original.</summary>
    public int? Seed { get; init; }
    public ShredQuality Quality { get; init; } = ShredQuality.Original;

    public int DebrisCount => !EnableDebris ? 0 : Debris ?? Math.Clamp((int)MathF.Round(Strips * 0.9f), 10, 18);
    public int SparkCount => !EnableSparks ? 0 : Sparks ?? Math.Clamp((int)MathF.Round(Strips * 1.2f), 14, 24);
    public float LifeMs => DurationMs + CleanupMs;

    public static ShredOptions Original { get; } = new();

    /// <summary>The reference profile, or one of Explo's own variations of it (not part of the original).</summary>
    public static ShredOptions For(ShredQuality q) => q switch
    {
        ShredQuality.Low => new ShredOptions { Quality = q, Strips = 8, SegmentsPerStrip = 2, Debris = 6, Sparks = 8, RowsPerSegment = 1 },
        ShredQuality.High => new ShredOptions { Quality = q, Strips = 24, SegmentsPerStrip = 6, RowsPerSegment = 2 },
        ShredQuality.Ultra => new ShredOptions { Quality = q, Strips = 32, SegmentsPerStrip = 8, RowsPerSegment = 3 },
        _ => Original,
    };
}

/// <summary>CSS-style cubic Bézier timing function: x(t) is solved for the input, y(t) is the output.</summary>
public readonly struct CubicBezier
{
    readonly float x1, y1, x2, y2;
    public CubicBezier(float x1, float y1, float x2, float y2) { this.x1 = x1; this.y1 = y1; this.x2 = x2; this.y2 = y2; }

    public static readonly CubicBezier Linear = new(0, 0, 1, 1);
    public static readonly CubicBezier Ease = new(0.25f, 0.1f, 0.25f, 1);
    public static readonly CubicBezier EaseIn = new(0.42f, 0, 1, 1);
    public static readonly CubicBezier EaseOut = new(0, 0, 0.58f, 1);
    public static readonly CubicBezier EaseInOut = new(0.42f, 0, 0.58f, 1);
    /// <summary>The original's paper scraps.</summary>
    public static readonly CubicBezier Scraps = new(0.4f, 0.1f, 0.7f, 0.8f);
    /// <summary>The original's card moves (.ws-card-move: transform .32s cubic-bezier(.22, 1, .36, 1)).</summary>
    public static readonly CubicBezier CardMove = new(0.22f, 1, 0.36f, 1);

    static float B(float a, float b, float t) { float u = 1 - t; return 3 * u * u * t * a + 3 * u * t * t * b + t * t * t; }
    static float dB(float a, float b, float t) { float u = 1 - t; return 3 * u * u * a + 6 * u * t * (b - a) + 3 * t * t * (1 - b); }

    public float Eval(float x)
    {
        if (x <= 0) return 0;
        if (x >= 1) return 1;
        float t = x;
        for (int i = 0; i < 8; i++)
        {
            float err = B(x1, x2, t) - x, d = dB(x1, x2, t);
            if (MathF.Abs(err) < 1e-5f) return B(y1, y2, t);
            if (MathF.Abs(d) < 1e-6f) break;
            t = Math.Clamp(t - err / d, 0, 1);
        }
        float lo = 0, hi = 1; t = x;   // bisection when Newton stalls
        for (int i = 0; i < 30; i++)
        {
            float v = B(x1, x2, t);
            if (MathF.Abs(v - x) < 1e-6f) break;
            if (v < x) lo = t; else hi = t;
            t = (lo + hi) / 2;
        }
        return B(y1, y2, t);
    }
}

/// <summary>Everything random about one shred, drawn once when it starts, and the keyframes of every strip.</summary>
public sealed class ShredPlan
{
    public readonly ShredOptions O;
    /// <summary>The item's size in logical pixels.</summary>
    public readonly float W, H;
    /// <summary>Strip width, the blade's y (the original's s), feed time and feed speed (px per ms).</summary>
    public readonly float StripW, SlotY, FeedMs, FeedSpeed;
    public readonly int Seed;

    public const int TopKeyframes = 18;   // the original's 19 keyframes (0..18) for the part not yet fed
    /// <summary>Not yet fed part: x jitter and y per keyframe.</summary>
    public readonly float[] TopX = new float[TopKeyframes + 1], TopY = new float[TopKeyframes + 1];
    public readonly Strip[] Strips;
    public readonly Scrap[] Scraps;
    public readonly Spark[] Sparks;

    public sealed class Strip
    {
        public float Brightness;
        // Per keyframe: x, y, z offsets, rotation (degrees), clip from the top, opacity.
        public float[] X = null!, Y = null!, Z = null!, Rot = null!, Clip = null!, Opacity = null!;
        // Per segment, per keyframe: rotateX and rotateZ (degrees).
        public float[][] SegRotX = null!, SegRotZ = null!;
    }

    public readonly record struct Scrap(float X, float W, float H, float TexY, float Delay, float Dur, float Dx, float Dy, float Rot);
    public readonly record struct Spark(float X, float Y, float Size, int Color, bool Star, float Delay, float Dur, float Dx, float Dy, float Rot);

    /// <summary>The original's kt: clamp(x, 0, 1)^1.12.</summary>
    public static float Feed(float x, float exponent = 1.12f) => MathF.Pow(Math.Clamp(x, 0, 1), exponent);

    public ShredPlan(float w, float h, ShredOptions? options = null, int? seed = null)
    {
        O = options ?? ShredOptions.Original;
        W = Math.Max(1, w); H = Math.Max(1, h);
        Seed = seed ?? O.Seed ?? Random.Shared.Next();
        var rnd = new Random(Seed);
        float R() => (float)rnd.NextDouble();
        int n = Math.Max(1, O.Strips), segs = Math.Max(1, O.SegmentsPerStrip), K = Math.Max(1, O.KeyframeIntervals);
        float r = O.DurationMs, f = O.FeedFraction, a = H, s = MathF.Round(H * O.BladePosition);
        StripW = W / n; SlotY = s; FeedMs = r * f; FeedSpeed = s / FeedMs;
        float l = FeedSpeed;

        // The part not fed yet slides down by kt(t / feed) × s, shaking ±0.7 px.
        for (int e = 0; e <= TopKeyframes; e++)
        {
            float t = e / (float)TopKeyframes, p = Math.Min(t / f, 1);
            TopY[e] = Feed(p, O.FeedExponent) * s;
            TopX[e] = p > 0 && p < 1 ? (R() - 0.5f) * 1.4f : 0;
        }

        Strips = new Strip[n];
        for (int k = 0; k < n; k++)
        {
            var st = Strips[k] = new Strip { Brightness = 0.96f + R() * 0.08f };
            float sway = 6 + R() * 8, freq = 1.5f + R() * 0.9f, phase = R() * MathF.PI * 2, drift = (R() - 0.5f) * 60;
            float rotAmp = 4 + R() * 5, rotDrift = (R() - 0.5f) * 22, zAmp = 30 + R() * 40, zFreq = freq * 0.85f, zPhase = R() * MathF.PI * 2;
            float segAmp = 6 + R() * 6, segFreq = 2.2f + R() * 1.6f, segPhase = R() * MathF.PI * 2, segStep = 0.8f + R() * 0.6f;
            float dir = R() < 0.5f ? -1 : 1, curl = 8 + R() * 18, segRot = 2.5f + R() * 5, fadeFrom = 0.66f + R() * 0.12f;
            float endY = a + 200 + R() * 120, fallAt = f + R() * 0.05f;
            float fallMs = (1 - fallAt) * r, yAtFall = s + l * (fallAt - f) * r;
            float accel = Math.Max(0, 2 * (endY - yAtFall - l * fallMs) / (fallMs * fallMs));
            st.X = new float[K + 1]; st.Y = new float[K + 1]; st.Z = new float[K + 1]; st.Rot = new float[K + 1];
            st.Clip = new float[K + 1]; st.Opacity = new float[K + 1];
            st.SegRotX = new float[segs][]; st.SegRotZ = new float[segs][];
            for (int g = 0; g < segs; g++) { st.SegRotX[g] = new float[K + 1]; st.SegRotZ[g] = new float[K + 1]; }
            for (int e = 0; e <= K; e++)
            {
                float t = e / (float)K, x = 0, y, clip, j = 0;
                if (t <= f) { y = Feed(t / f, O.FeedExponent) * s; clip = Math.Max(0, s - y); x = e > 0 && t < f ? (R() - 0.5f) * 1.2f : 0; }
                else if (t <= fallAt) { y = s + l * (t - f) * r; clip = 0; }
                else { float ms = (t - fallAt) * r; j = (t - fallAt) / (1 - fallAt); y = yAtFall + l * ms + 0.5f * accel * ms * ms; clip = 0; }
                float m = Math.Min(1, y / s);
                float N = t <= fallAt ? O.FeedCurl * m : O.FeedCurl + (1 - O.FeedCurl) * MathF.Pow(j, 1.4f);
                float P = N * (0.35f + 0.65f * j);
                x += MathF.Sin(t * freq * MathF.PI * 2 + phase) * sway * P + drift * j * j;
                st.X[e] = x; st.Y[e] = y; st.Clip[e] = clip;
                st.Z[e] = MathF.Sin(t * zFreq * MathF.PI * 2 + zPhase) * zAmp * N;
                st.Rot[e] = MathF.Sin(t * freq * MathF.PI * 2 + phase + 0.9f) * rotAmp * N + rotDrift * j;
                st.Opacity[e] = t <= fadeFrom ? 1 : Math.Max(0, 1 - (t - fadeFrom) / (1 - fadeFrom));
                for (int g = 0; g < segs; g++)
                {
                    st.SegRotX[g][e] = (dir * curl * (0.5f + 0.5f * (g / (float)Math.Max(1, segs - 1))) + MathF.Sin(t * segFreq * MathF.PI * 2 + segPhase - g * segStep) * segAmp) * N;
                    st.SegRotZ[g][e] = MathF.Sin(t * freq * MathF.PI * 2 + phase - (g + 1) * segStep) * segRot * N;
                }
            }
        }

        Scraps = new Scrap[O.DebrisCount];
        float time = r / 1150f;
        for (int i = 0; i < Scraps.Length; i++)
        {
            float sw = 2 + R() * 3, sh = 3 + R() * 5, x = R() * W;
            Scraps[i] = new Scrap(x, sw, sh, R() * H, FeedMs * (0.1f + R() * 0.8f), (480 + R() * 320) * time, (R() - 0.5f) * 70, 50 + R() * 110, (R() - 0.5f) * 320);
        }
        Sparks = new Spark[O.SparkCount];
        for (int i = 0; i < Sparks.Length; i++)
        {
            float size = 3 + R() * 4; int col = (int)(R() * 3) % 3; bool star = R() < 0.5f;
            Sparks[i] = new Spark(R() * W, s - 4 + R() * 8, size, col, star, r * (0.06f + R() * 0.6f), (240 + R() * 280) * time, (R() - 0.5f) * 36, -8 + R() * 22, (R() - 0.5f) * 180);
        }
    }

    /// <summary>Value of a keyframe track at progress <paramref name="t"/> (0..1), linear between keyframes as in the original.</summary>
    public static float Sample(float[] track, float t)
    {
        int K = track.Length - 1;
        float x = Math.Clamp(t, 0, 1) * K;
        int i = Math.Min(K - 1, (int)x);
        if (K == 0) return track[0];
        return track[i] + (track[i + 1] - track[i]) * (x - i);
    }

    /// <summary>The bar's opacity and vertical scale (keyframes 0 → 0.6, 0.08 → 1, 0.8 → 1, 0.96 → 0).</summary>
    public static (float Opacity, float ScaleY) Blade(float t)
    {
        if (t <= 0.08f) { float u = Math.Max(0, t) / 0.08f; return (u, 0.6f + 0.4f * u); }
        if (t <= 0.8f) return (1, 1);
        if (t <= 0.96f) return (1 - (t - 0.8f) / 0.16f, 1);
        return (0, 1);
    }

    /// <summary>The shadow under the slot (keyframes 0 → 0, 0.1 → 1, 0.78 → 1, 1 → 0).</summary>
    public static float Shade(float t)
    {
        if (t <= 0.1f) return Math.Max(0, t) / 0.1f;
        if (t <= 0.78f) return 1;
        return Math.Max(0, 1 - (t - 0.78f) / 0.22f);
    }

    /// <summary>A scrap at <paramref name="ms"/>: offset, rotation, opacity; null before it starts or after it ends.</summary>
    public static (float X, float Y, float Rot, float Opacity)? ScrapAt(in Scrap c, float ms)
    {
        float u = (ms - c.Delay) / c.Dur;
        if (u < 0 || u > 1) return null;
        float e = CubicBezier.Scraps.Eval(u);
        if (e <= 0.5f) { float k = e / 0.5f; return (c.Dx * 0.6f * k, c.Dy * 0.45f * k, c.Rot * 0.5f * k, 0.9f - 0.1f * k); }
        float q = (e - 0.5f) / 0.5f;
        return (c.Dx * (0.6f + 0.4f * q), c.Dy * (0.45f + 0.55f * q), c.Rot * (0.5f + 0.5f * q), 0.8f * (1 - q));
    }

    /// <summary>A spark at <paramref name="ms"/>: offset, scale, rotation, opacity; null outside its life.</summary>
    public static (float X, float Y, float Scale, float Rot, float Opacity)? SparkAt(in Spark p, float ms)
    {
        float u = (ms - p.Delay) / p.Dur;
        if (u < 0 || u > 1) return null;
        float e = CubicBezier.EaseOut.Eval(u);
        if (e <= 0.35f) { float k = e / 0.35f; return (p.Dx * 0.4f * k, p.Dy * 0.4f * k, 0.15f + 0.85f * k, p.Rot * 0.5f * k, k); }
        float q = (e - 0.35f) / 0.65f;
        return (p.Dx * (0.4f + 0.6f * q), p.Dy * (0.4f + 0.6f * q), 1 - 0.8f * q, p.Rot * (0.5f + 0.5f * q), 1 - q);
    }

    // ---------- geometry ----------

    /// <summary>Points in one strip's mesh: per segment, (rows + 1) × 2.</summary>
    public int PointsPerStrip => O.SegmentsPerStrip * (O.RowsPerSegment + 1) * 2;

    /// <summary>
    /// The mesh of strip <paramref name="k"/> at progress <paramref name="t"/>, in the item's coordinates (logical
    /// pixels, 0,0 = the item's top left): for each segment, rows + 1 pairs of left/right points, with the texture
    /// coordinates (item pixels) that go with them, and the strip's clip quad. As in the original, every element
    /// flattens what its children drew (CSS transform-style: flat): a segment's 3D result is projected into its
    /// parent's plane before the parent's own transform.
    /// </summary>
    public void StripMesh(int k, float t, Span<Vector2> pts, Span<Vector2> tex, Span<Vector2> clip, out float opacity)
    {
        var st = Strips[k];
        int segs = O.SegmentsPerStrip, rows = Math.Max(1, O.RowsPerSegment);
        float sw = StripW + 0.5f, segH = H / segs, left = k * StripW;
        float x = Sample(st.X, t), y = Sample(st.Y, t), z = Sample(st.Z, t), rot = Sample(st.Rot, t), c = Sample(st.Clip, t);
        opacity = Sample(st.Opacity, t);
        bool persp = O.EnablePerspective;
        Span<float> rx = stackalloc float[segs], rz = stackalloc float[segs];
        for (int g = 0; g < segs; g++)
        {
            rx[g] = persp ? Sample(st.SegRotX[g], t) * MathF.PI / 180 : 0;
            rz[g] = Sample(st.SegRotZ[g], t) * MathF.PI / 180;
        }
        float orot = rot * MathF.PI / 180;
        int o = 0;
        for (int g = 0; g < segs; g++)
        {
            float h = Math.Min(segH + 0.5f, H - g * segH);
            for (int row = 0; row <= rows; row++)
            {
                float ly = h * row / rows;
                for (int side = 0; side < 2; side++)
                {
                    var p = new Vector2(side * sw, ly);
                    // Up the chain: this segment, then each parent segment (offset by segH inside it).
                    for (int q = g; q >= 0; q--)
                    {
                        p = Segment(p, sw, rx[q], rz[q], persp ? O.SegmentPerspective : 0);
                        if (q > 0) p.Y += segH;
                    }
                    pts[o] = Outer(p, sw, H, x, y, z, orot, persp ? O.StripPerspective : 0) + new Vector2(left, 0);
                    tex[o] = new Vector2(Math.Min(W, left + side * sw), Math.Min(H, g * segH + ly));
                    o++;
                }
            }
        }
        // inset(clip 0 0 0) of the strip's own box, carried by the strip's transform.
        clip[0] = Outer(new Vector2(0, c), sw, H, x, y, z, orot, persp ? O.StripPerspective : 0) + new Vector2(left, 0);
        clip[1] = Outer(new Vector2(sw, c), sw, H, x, y, z, orot, persp ? O.StripPerspective : 0) + new Vector2(left, 0);
        clip[2] = Outer(new Vector2(sw, H), sw, H, x, y, z, orot, persp ? O.StripPerspective : 0) + new Vector2(left, 0);
        clip[3] = Outer(new Vector2(0, H), sw, H, x, y, z, orot, persp ? O.StripPerspective : 0) + new Vector2(left, 0);
    }

    /// <summary>A segment's transform (origin 50% 0%): perspective(d) rotateX(rx) rotateZ(rz), then flattened.</summary>
    public static Vector2 Segment(Vector2 p, float width, float rx, float rz, float d)
    {
        float x = p.X - width / 2, y = p.Y;
        float c = MathF.Cos(rz), s = MathF.Sin(rz);
        float x1 = x * c - y * s, y1 = x * s + y * c;
        float y2 = y1 * MathF.Cos(rx), z2 = y1 * MathF.Sin(rx);
        float w = d > 0 ? 1 - z2 / d : 1;
        if (w < 0.05f) w = 0.05f;   // past the eye: CSS would not draw it; keep it finite
        return new Vector2(x1 / w + width / 2, y2 / w);
    }

    /// <summary>The strip's transform (origin 50% 50%): perspective(d) translate3d(x, y, z) rotateZ(rot), flattened.</summary>
    public static Vector2 Outer(Vector2 p, float width, float height, float tx, float ty, float tz, float rot, float d)
    {
        float ox = width / 2, oy = height / 2;
        float x = p.X - ox, y = p.Y - oy, c = MathF.Cos(rot), s = MathF.Sin(rot);
        float x1 = x * c - y * s + tx, y1 = x * s + y * c + ty;
        float w = d > 0 ? 1 - tz / d : 1;
        if (w < 0.05f) w = 0.05f;
        return new Vector2(x1 / w + ox, y1 / w + oy);
    }
}
