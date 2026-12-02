// Explo, MIT License. See LICENSE.
// The delete animation: a deleted item goes through a paper shredder (Explo.Animation.ShredPlan, drawn by
// Explo.Rendering.ShredRenderer), or fades. Modelled on the macOSicons editor's shred effect; see
// docs/SHRED_EFFECT_INTEGRATION.md for how it fits the delete commands.
using Explo.Animation;
using Explo.FileSystem;
using Explo.Rendering;
using SkiaSharp;

namespace Explo.UI;

/// <summary>What deleting an item looks like (Settings → General).</summary>
public enum DeleteEffect { Shred = 0, Fade = 1, None = 2 }

public sealed partial class Stage
{
    /// <summary>One item on its way out: its picture, the effect, and whether the item itself is hidden.</summary>
    sealed class ShredJob
    {
        public required Pane Pane;
        public required string Path;
        public required uint Id;
        /// <summary>An item of a Files tab (by path; <see cref="Id"/> is 0).</summary>
        public bool Files;
        public DeleteEffect Effect;
        public FileOperation? Op;
        public ShredRenderer? Fx;
        /// <summary>The picture for the fade (the shredder owns its own).</summary>
        public SKImage? Image;
        /// <summary>Where the picture was taken from, in window coordinates (logical pixels).</summary>
        public SKRect Rect;
        public float Start, Created;
        /// <summary>The item is not drawn while it is still in the index (until the delete removes it or fails).</summary>
        public bool Hiding = true;
        public bool Captured;
    }

    /// <summary>A delete waiting for the next frame's pictures of its items; it runs as soon as they are taken.</summary>
    sealed class PendingDelete { public required List<ShredJob> Jobs; public required string[] Paths; public required Func<string[], FileOperation?> Run; public bool Preview; }

    readonly List<ShredJob> shreds = new();
    readonly List<PendingDelete> pendingDeletes = new();
    const int MaxShreds = 24;
    const float FadeMs = 160, FadeLifeMs = 170, FlipSeconds = 0.32f, HideTimeout = 15;

    /// <summary>Options of new shreds (the Animation Lab changes them for its own preview only).</summary>
    public ShredOptions ShredOptions { get; set; } = ShredOptions.Original;
    /// <summary>Shreds playing or waiting for their item to go (tests and diagnostics).</summary>
    public int ShredCount => shreds.Count;
    public int PendingDeleteCount => pendingDeletes.Count;
    /// <summary>The rest of the layout is moving into the gap a deleted item left (tests).</summary>
    public bool LayoutMoving => cur.flipFrom != null;
    /// <summary>The same in a Files tab (tests).</summary>
    public bool LayoutMovingFiles => cur.files?.FlipFrom != null;
    /// <summary>The effect a delete would use now: the setting, softened to a fade when the system asks for less motion.</summary>
    public DeleteEffect EffectiveDeleteEffect
    {
        get
        {
            var e = (DeleteEffect)Math.Clamp(State.DeleteAnimation, 0, 2);
            return e == DeleteEffect.Shred && ReducedMotion ? DeleteEffect.Fade : e;
        }
    }
    /// <summary>The system asks for less motion (Windows: "Animation effects" off). Tests can force it.</summary>
    public bool ReducedMotion { get => reducedMotionOverride ?? shell.PrefersReducedMotion; set => reducedMotionOverride = value; }
    bool? reducedMotionOverride;

    /// <summary>
    /// Deletes <paramref name="paths"/> with the delete animation. The pictures of the items are taken on the next
    /// frame (after the map is drawn, before panels and cards), then the delete is queued at once: the effect only
    /// shows it, it never decides or delays it by more than that frame.
    /// </summary>
    void DeleteWithEffect(string[] paths, Func<string[], FileOperation?> run, bool preview = false)
    {
        var effect = EffectiveDeleteEffect;
        if (cur.files is { } fl) { FilesDeleteWithEffect(fl, effect, paths, run, preview); return; }
        // Only where items are rectangles the view can leave out while they go: the map and the classic list. Bubbles,
        // sunburst, flame graph, tree and city draw other shapes (a rectangular picture of a circle is wrong), and the
        // tiles are one bitmap; there the item is simply deleted.
        if ((ViewMode)cur.view is not (ViewMode.Map or ViewMode.Classic)) effect = DeleteEffect.None;
        var jobs = new List<ShredJob>();
        if (effect != DeleteEffect.None && ix != null)
            foreach (var path in paths)
            {
                if (jobs.Count + shreds.Count >= MaxShreds) break;
                if (ix.Find(path) is not uint id || id == 0 || cur.shredHide.Contains(id)) continue;
                if (!cur.drawn.Any(d => d.id == id)) continue;   // not on screen: nothing to animate
                jobs.Add(new ShredJob { Pane = cur, Path = path, Id = id, Effect = effect, Created = time });
            }
        if (jobs.Count == 0) { run(paths); return; }
        pendingDeletes.Add(new PendingDelete { Jobs = jobs, Paths = paths, Run = run, Preview = preview });
        Anim.Busy = true;   // the pictures need a frame
    }

    /// <summary>A Files tab: its rows and thumbnails on screen go the same way as the map's items.</summary>
    void FilesDeleteWithEffect(FilesView f, DeleteEffect effect, string[] paths, Func<string[], FileOperation?> run, bool preview)
    {
        var jobs = new List<ShredJob>();
        if (effect != DeleteEffect.None && !f.IsBin)
            foreach (var path in paths)
            {
                if (jobs.Count + shreds.Count >= MaxShreds) break;
                if (f.Hide.Contains(path) || !f.Drawn.ContainsKey(path)) continue;   // not on screen: nothing to animate
                jobs.Add(new ShredJob { Pane = cur, Path = path, Id = 0, Files = true, Effect = effect, Created = time });
            }
        if (jobs.Count == 0) { run(paths); return; }
        pendingDeletes.Add(new PendingDelete { Jobs = jobs, Paths = paths, Run = run, Preview = preview });
        Anim.Busy = true;   // the pictures need a frame
    }

    static void HideItem(ShredJob j, bool hide)
    {
        if (j.Files) { if (j.Pane.files is { } f) { if (hide) f.Hide.Add(j.Path); else f.Hide.Remove(j.Path); } }
        else if (hide) j.Pane.shredHide.Add(j.Id);
        else j.Pane.shredHide.Remove(j.Id);
    }

    /// <summary>Before the panes are drawn: ends the hiding of items that are gone (and starts the move of the rest).</summary>
    void ShredTick()
    {
        foreach (var j in shreds)
        {
            if (!j.Hiding) continue;
            if (j.Files) { FilesShredTick(j); continue; }
            var p = j.Pane;
            bool gone = p.ix == null || !p.ix.IsAlive(j.Id) || p.ix.Find(j.Path) != j.Id;
            bool failed = j.Op is { Finished: true, State: OpState.Failed or OpState.Cancelled };
            if (gone)
            {
                j.Hiding = false;
                p.shredHide.Remove(j.Id);
                // FLIP: the rest of the layout moves from where it was drawn last frame to its new place.
                if (!ReducedMotion && p.drawn.Count > 0)
                {
                    var from = new Dictionary<uint, SKRect>(p.drawn.Count);
                    foreach (var (d, r) in p.drawn) from[d] = r;
                    p.flipFrom = from; p.flipStart = time;
                }
            }
            else if (failed || time - j.Created > HideTimeout)
            {
                // The delete failed or was cancelled: the item comes back (the operation shows why).
                j.Hiding = false;
                p.shredHide.Remove(j.Id);
            }
        }
    }

    void FilesShredTick(ShredJob j)
    {
        var f = j.Pane.files;
        // Gone once the listing no longer has it (a reload still in progress may not list it yet either).
        bool gone = f == null || (!f.Loading && f.IndexOf(j.Path) < 0);
        bool failed = j.Op is { Finished: true, State: OpState.Failed or OpState.Cancelled };
        if (gone)
        {
            j.Hiding = false;
            if (f == null) return;
            f.Hide.Remove(j.Path);
            if (!ReducedMotion && f.Drawn.Count > 0) { f.FlipFrom = new Dictionary<string, SKRect>(f.Drawn, NameRules.PathComparer); f.FlipStart = time; }
        }
        else if (failed || time - j.Created > HideTimeout) { j.Hiding = false; f!.Hide.Remove(j.Path); }
    }

    /// <summary>A Files item's place on screen, moved part of the way from where it was drawn before the last delete.</summary>
    SKRect FilesFlip(FilesView f, string path, SKRect s)
    {
        var from = f.FlipFrom;
        if (from == null) return s;
        float u = (time - f.FlipStart) / FlipSeconds;
        if (u >= 1 || u < 0) { f.FlipFrom = null; return s; }
        Anim.Busy = true;
        if (!from.TryGetValue(path, out var a)) return s;
        float e = CubicBezier.CardMove.Eval(u);
        return new SKRect(a.Left + (s.Left - a.Left) * e, a.Top + (s.Top - a.Top) * e, a.Right + (s.Right - a.Right) * e, a.Bottom + (s.Bottom - a.Bottom) * e);
    }

    /// <summary>A rect of the current pane, moved part of the way from where it was before the last delete.</summary>
    SKRect Flip(uint id, SKRect s)
    {
        var from = cur.flipFrom;
        if (from == null) return s;
        float u = (time - cur.flipStart) / FlipSeconds;
        if (u >= 1 || u < 0) { cur.flipFrom = null; return s; }
        Anim.Busy = true;
        if (!from.TryGetValue(id, out var a)) return s;
        float e = CubicBezier.CardMove.Eval(u);
        return new SKRect(a.Left + (s.Left - a.Left) * e, a.Top + (s.Top - a.Top) * e, a.Right + (s.Right - a.Right) * e, a.Bottom + (s.Bottom - a.Bottom) * e);
    }

    /// <summary>After the panes are drawn: takes pending pictures, starts their deletes, draws the effects.</summary>
    void DrawShreds()
    {
        if (pendingDeletes.Count > 0)
        {
            var pend = pendingDeletes.ToArray();
            pendingDeletes.Clear();
            foreach (var pd in pend)
            {
                foreach (var j in pd.Jobs) On(j.Pane, () => Capture(j));
                var op = pd.Run(pd.Paths);
                foreach (var j in pd.Jobs)
                {
                    if (!j.Captured) continue;
                    if (op == null && !pd.Preview) { j.Fx?.Dispose(); j.Image?.Dispose(); continue; }   // the delete did not start
                    j.Op = op; j.Start = time;
                    HideItem(j, true);
                    shreds.Add(j);
                }
            }
        }
        if (shreds.Count == 0) return;

        for (int i = shreds.Count - 1; i >= 0; i--)
        {
            var j = shreds[i];
            float ms = (time - j.Start) * 1000;
            bool playing;
            if (j.Fx != null) playing = j.Fx.Draw(P.C, new SKPoint(j.Rect.Left, j.Rect.Top), ms);
            else if (j.Image != null)
            {
                // The original's reduced-motion fallback: opacity to 0 over 160 ms (ease), removed at 170 ms.
                float a = 1 - CubicBezier.Ease.Eval(Math.Clamp(ms / FadeMs, 0, 1));
                if (a > 0) using (var paint = new SKPaint { Color = SKColors.White.WithAlpha((byte)(a * 255)), FilterQuality = SKFilterQuality.Low })
                    P.C.DrawImage(j.Image, j.Rect, paint);
                playing = ms < FadeLifeMs;
            }
            else playing = false;
            if (!playing && j.Op == null && j.Hiding) { j.Hiding = false; HideItem(j, false); }   // a preview: nothing is deleted
            if (playing) Anim.Busy = true;
            else if (j.Fx != null || j.Image != null) { j.Fx?.Dispose(); j.Fx = null; j.Image?.Dispose(); j.Image = null; }
            if (!playing && !j.Hiding) shreds.RemoveAt(i);
            else if (!playing && j.Hiding) WakeIn(0.25f);   // waiting for the delete to finish: look again soon
        }
    }

    /// <summary>Takes the picture of a job's item (the current pane is the job's).</summary>
    void Capture(ShredJob j)
    {
        try
        {
            if (j.Files) { CaptureFiles(j); return; }
            SKRect? at = null;
            foreach (var (d, r) in cur.drawn) if (d == j.Id) { at = r; break; }
            if (at is not SKRect rect || ix == null || !ix.IsAlive(j.Id)) return;
            var clip = cur.Clip;
            rect = new SKRect(Math.Max(rect.Left, clip.Left), Math.Max(rect.Top, clip.Top), Math.Min(rect.Right, clip.Right), Math.Min(rect.Bottom, clip.Bottom));
            if (rect.Width < 4 || rect.Height < 4) return;
            float device = DeviceScale();
            float k = Math.Min(device, ShredOptions.MaxSnapshotScale);
            // Guard against a huge folder card: at most 8 million texture pixels.
            k = Math.Min(k, MathF.Sqrt(8_000_000f / (rect.Width * rect.Height)));
            SKImage? img = view == ViewMode.Map ? RenderNode(j.Id, rect, k) : CopySurface(rect, ref k);
            if (img == null) return;
            j.Rect = rect;
            if (j.Effect == DeleteEffect.Shred)
                j.Fx = new ShredRenderer(new ShredPlan(rect.Width, rect.Height, ShredOptions), img, k);
            else j.Image = img;
            j.Captured = true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // No picture (no surface, out of GPU memory...): the item is simply deleted, as without the effect.
            j.Captured = false;
        }
    }

    /// <summary>A Files row or thumbnail: its pixels as drawn this frame (like the classic list).</summary>
    void CaptureFiles(ShredJob j)
    {
        var f = cur.files;
        if (f == null || !f.Drawn.TryGetValue(j.Path, out var rect)) return;
        var clip = f.Body;
        rect = new SKRect(Math.Max(rect.Left, clip.Left), Math.Max(rect.Top, clip.Top), Math.Min(rect.Right, clip.Right), Math.Min(rect.Bottom, clip.Bottom));
        if (rect.Width < 4 || rect.Height < 4) return;
        float k = Math.Min(DeviceScale(), ShredOptions.MaxSnapshotScale);
        var img = CopySurface(rect, ref k);
        if (img == null) return;
        j.Rect = rect;
        if (j.Effect == DeleteEffect.Shred) j.Fx = new ShredRenderer(new ShredPlan(rect.Width, rect.Height, ShredOptions), img, k);
        else j.Image = img;
        j.Captured = true;
    }

    float DeviceScale()
    {
        var m = P.C.TotalMatrix;
        return Math.Max(0.25f, MathF.Sqrt(Math.Abs(m.ScaleX * m.ScaleY - m.SkewX * m.SkewY)));
    }

    bool snapshotting;

    /// <summary>
    /// The map draws the item again into its own surface, without what only marks it on screen (hover, selection,
    /// search and drop highlights: the original's data-shred-ignore), so the picture is the item itself.
    /// </summary>
    SKImage? RenderNode(uint id, SKRect rect, float k)
    {
        int pw = Math.Max(1, (int)MathF.Ceiling(rect.Width * k)), ph = Math.Max(1, (int)MathF.Ceiling(rect.Height * k));
        using var surf = SKSurface.Create(new SKImageInfo(pw, ph, SKColorType.Rgba8888, SKAlphaType.Premul));
        if (surf == null) return null;
        var c = surf.Canvas;
        c.Clear(SKColors.Transparent);
        c.Scale(k);
        c.Translate(-rect.Left, -rect.Top);
        var oldC = P.C; var oldS = P.Surface;
        int drawnBefore = drawn.Count; uint hd = hoverDraw, hdd = hoverDirDraw; int cards = cardsDrawn;
        var flip = cur.flipFrom;
        P.C = c; P.Surface = null; snapshotting = true; cur.flipFrom = null;
        try
        {
            int depth = 0;
            for (uint x = id; x != 0 && depth < 256; x = ix!.Parent[x]) depth++;
            DrawNode(id, BoxOf(id), depth);
        }
        finally
        {
            P.C = oldC; P.Surface = oldS; snapshotting = false; cur.flipFrom = flip;
            if (drawn.Count > drawnBefore) drawn.RemoveRange(drawnBefore, drawn.Count - drawnBefore);
            hoverDraw = hd; hoverDirDraw = hdd; cardsDrawn = cards;
        }
        return surf.Snapshot();
    }

    /// <summary>The classic list: the row's pixels as drawn this frame, at the screen's own resolution.</summary>
    SKImage? CopySurface(SKRect rect, ref float k)
    {
        if (P.Surface == null) return null;
        var dev = P.C.TotalMatrix.MapRect(rect);
        var bounds = SKRectI.Round(dev);
        var info = P.Surface.Canvas.DeviceClipBounds;
        bounds.Intersect(new SKRectI(0, 0, Math.Max(info.Right, 1), Math.Max(info.Bottom, 1)));
        if (bounds.Width < 2 || bounds.Height < 2) return null;
        var img = P.Surface.Snapshot(bounds);
        if (img == null) return null;
        k = bounds.Width / rect.Width;
        // A GPU snapshot points at the surface; the effect needs its own copy (the surface is redrawn next frame).
        var raster = img.ToRasterImage(true);
        if (!ReferenceEquals(raster, img)) img.Dispose();
        return raster;
    }

    /// <summary>Shots: plays the delete animation on the selection without deleting anything.</summary>
    public void ShredSelectionForShot(DeleteEffect effect = DeleteEffect.Shred) => Later(() =>
    {
        int old = State.DeleteAnimation; bool? rm = reducedMotionOverride;
        State.DeleteAnimation = (int)effect; reducedMotionOverride = false;
        DeleteWithEffect(cur.files != null ? FilesSelectedPaths() : SelectedPaths(), _ => null, preview: true);
        State.DeleteAnimation = old; reducedMotionOverride = rm;
    });

    void DisposeShreds()
    {
        foreach (var j in shreds) { j.Fx?.Dispose(); j.Image?.Dispose(); HideItem(j, false); }
        shreds.Clear();
        // Deletes still waiting for their pictures are dropped with the window: nothing was deleted yet.
        pendingDeletes.Clear();
        lab?.Fx?.Dispose(); lab = null;
    }
}
