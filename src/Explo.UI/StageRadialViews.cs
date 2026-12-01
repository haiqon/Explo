// Explo, MIT License. See LICENSE.
// Bubbles, Sunburst and Flame graph follow WarpTree (https://github.com/So2K/WarpTree): src/views.cpp (Bubbles:
//   FitAll, FlyTo, ZoomAt, Animate, Frame, Walk, HitDrawn), src/slices.cpp (SliceView::Frame, Walk, Hit) and the
//   circle and arc shaders in src/gfx.cpp. Copyright (c) 2026 So2K, MIT License.

using Explo.Animation;
using Explo.Rendering;
using Explo.StorageEngine;
using Explo.Visualization;
using SkiaSharp;

namespace Explo.UI;

public sealed partial class Stage
{
    // ---------- bubbles ----------

    BubblePack bubbles => cur.bubbles;
    ref double bCamX => ref cur.bCamX;
    ref double bCamY => ref cur.bCamY;
    ref double bCamS => ref cur.bCamS;
    ref double bTX => ref cur.bTX;
    ref double bTY => ref cur.bTY;
    ref double bTS => ref cur.bTS;
    int bBudget;
    bool bNeedMore;
    readonly List<(uint id, float x, float y, float r)> bDrawn = new();
    readonly List<(uint id, float x, float y, float r, bool dir)> bLabels = new();

    void BubblesFit(bool instant)
    {
        var v = ViewArea;
        bTX = 0; bTY = 0; bTS = Math.Max(1.0, 0.47 * Math.Min(v.Width, v.Height));
        if (instant || bCamS <= 0) { bCamX = bTX; bCamY = bTY; bCamS = bTS; }
    }

    void BubblesFly(uint id, bool animate)
    {
        if (ix == null) return;
        if (bCamS <= 0) BubblesFit(true);
        if (!bubbles.WorldOf(ix, 0, id, out var x, out var y, out var r)) { BubblesFit(!animate); return; }
        var v = ViewArea;
        bTX = x; bTY = y; bTS = 0.47 * Math.Min(v.Width, v.Height) / r;
        if (!animate) { bCamX = bTX; bCamY = bTY; bCamS = bTS; }
    }

    void BubblesZoomAt(double f, float px, float py)
    {
        var v = ViewArea;
        double cx = v.MidX, cy = v.MidY;
        // Relative to the target camera, so repeated wheel ticks add up.
        double wx = (px - cx) / bTS + bTX, wy = (py - cy) / bTS + bTY;
        double ns = Math.Clamp(bTS * f, 20.0, 1e13);
        bTX = wx - (px - cx) / ns; bTY = wy - (py - cy) / ns; bTS = ns;
    }

    void BubblesPan(float dx, float dy) { bCamX -= dx / bCamS; bCamY -= dy / bCamS; bTX = bCamX; bTY = bCamY; }

    bool BubblesAnimate()
    {
        if (bCamS <= 0) return false;
        double k = 1 - Math.Exp(-dt * 11.0);
        double ls = Math.Log(bCamS), lt = Math.Log(bTS);
        bCamS = Math.Exp(ls + (lt - ls) * k);
        bCamX += (bTX - bCamX) * k; bCamY += (bTY - bCamY) * k;
        bool moving = Math.Abs(lt - Math.Log(bCamS)) > 1e-3 || Math.Abs(bTX - bCamX) * bCamS > 0.3 || Math.Abs(bTY - bCamY) * bCamS > 0.3;
        if (!moving) { bCamS = bTS; bCamX = bTX; bCamY = bTY; }
        return moving;
    }

    void DrawBubbles()
    {
        var ix = this.ix!;
        if (bCamS <= 0) BubblesFit(true);
        bDrawn.Clear(); bLabels.Clear();
        bBudget = 400; bNeedMore = false;
        BubbleWalk(0, 0, 0, 1, 0);
        if (bNeedMore) Anim.Busy = true;   // more folders get packed next frame
        for (int i = bDrawn.Count - 1; i >= 0; i--)
        {
            var d = bDrawn[i];
            float dx = mx - d.x, dy = my - d.y;
            if (dx * dx + dy * dy <= d.r * d.r) { hoverDraw = d.id; break; }
        }
        if (hoverDraw != NoId) hoverDirDraw = ix.IsDir(hoverDraw) ? hoverDraw : ix.Parent[hoverDraw];
        bLabels.Sort((a, b) => b.r.CompareTo(a.r));
        int n = 0;
        foreach (var l in bLabels)
        {
            if (++n > 400) break;
            string name = l.id == 0 ? ix.RootPath : ix.Name[l.id];
            if (l.dir)
            {
                float fs = Math.Clamp(l.r * 0.09f, 10, 15);
                float y = l.y - l.r + fs * 1.6f;
                float w = (float)Math.Sqrt(Math.Max(0, l.r * l.r - (l.y - y) * (l.y - y))) * 1.7f;
                if (w < 40) continue;
                var t = P.Fit(name, w, fs, true);
                if (!LabelRoom(l.x, y, P.Measure(t, fs, true), fs, 0)) continue;
                P.Text(t, l.x, y, fs, Theme.Text.A(0.92f), true, 0);
            }
            else
            {
                float fs = Math.Clamp(l.r * 0.22f, 9, 14);
                if (l.r * 1.6f < 34) continue;
                if (!LabelRoom(l.x, l.y, P.Measure(P.Fit(name, l.r * 1.6f, fs), fs), fs, 0)) continue;
                P.Text(P.Fit(name, l.r * 1.6f, fs), l.x + 0.8f, l.y + 0.8f, fs, new SKColor(0, 0, 0, 150), false, 0);
                P.Text(P.Fit(name, l.r * 1.6f, fs), l.x, l.y, fs, SKColors.White.A(Dimmed(l.id) ? 0.4f : 0.95f), false, 0);
            }
        }
    }

    void BubbleWalk(uint node, double wx, double wy, double wr, int depth)
    {
        var ix = this.ix!;
        var v = ViewArea;
        double cx = v.MidX, cy = v.MidY;
        double sx = (wx - bCamX) * bCamS + cx, sy = (wy - bCamY) * bCamS + cy, sr = wr * bCamS;
        if (sr < 0.55) return;
        if (sx + sr < v.Left || sx - sr > v.Right || sy + sr < v.Top || sy - sr > v.Bottom) return;
        if (bDrawn.Count > 120_000) return;
        bool dir = ix.IsDir(node);
        // A huge bubble whose edge doesn't cross the view isn't drawn (it would only tint everything).
        bool covers = sx - sr < v.Left && sx + sr > v.Right && sy - sr < v.Top && sy + sr > v.Bottom &&
                      Math.Sqrt(Math.Pow(Math.Max(Math.Abs(v.Left - sx), Math.Abs(v.Right - sx)), 2) + Math.Pow(Math.Max(Math.Abs(v.Top - sy), Math.Abs(v.Bottom - sy)), 2)) < sr;
        float fx = (float)sx, fy = (float)sy, fr = (float)Math.Min(sr, 1e7);
        if (!covers)
        {
            bool isSel = sel.Contains(node), isHover = node == hover, dim = Dimmed(node), isDrop = dragOver && node == dropTarget;
            if (dir)
            {
                var col = Rgb(Colors.Depth(depth));
                float fade = (float)Math.Min(1.0, depth * 0.12);
                P.Circle(fx, fy, fr, col.A(0.10f + 0.06f * (1 - fade) + (isHover ? 0.06f : 0)));
                using var rim = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = (float)Math.Clamp(sr / 120.0, 1.0, 3.0), Color = col.A(dim ? 0.25f : 0.75f) };
                P.C.DrawCircle(fx, fy, fr, rim);
                if (fr > 30)
                {
                    // Gloss along the top edge.
                    using var gl = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = rim.StrokeWidth * 1.6f, Color = SKColors.White.A(0.10f), StrokeCap = SKStrokeCap.Round };
                    P.C.DrawArc(new SKRect(fx - fr * 0.93f, fy - fr * 0.93f, fx + fr * 0.93f, fy + fr * 0.93f), 205, 50, false, gl);
                }
            }
            else
            {
                var col = TypeColor(node);
                if (dim) col = Theme.Mix(col, Theme.Bg, 0.7f);
                if (fr > 3)
                {
                    // A lit sphere: light from the upper left, WarpTree's file shader.
                    using var sh = SKShader.CreateRadialGradient(new SKPoint(fx - fr * 0.45f, fy - fr * 0.6f), fr * 1.55f,
                        new[] { Theme.Mix(col, SKColors.White, 0.45f), col, Theme.Mix(col, SKColors.Black, 0.55f) }, new[] { 0f, 0.45f, 1f }, SKShaderTileMode.Clamp);
                    using var p = new SKPaint { IsAntialias = true, Shader = sh };
                    P.C.DrawCircle(fx, fy, fr, p);
                }
                else P.Circle(fx, fy, fr, col);
            }
            if (isSel || isHover || isDrop)
            {
                using var o = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = isSel || isDrop ? 2.2f : 1.4f, Color = isDrop ? Theme.Ok : isSel ? Theme.Accent : SKColors.White.A(0.8f) };
                P.C.DrawCircle(fx, fy, fr + 1, o);
            }
            bDrawn.Add((node, fx, fy, fr));
            if (bDrawn.Count < 4000) drawn.Add((node, new SKRect(fx - fr, fy - fr, fx + fr, fy + fr)));
            if (sr >= 20) bLabels.Add((node, fx, fy, fr, dir));
        }
        if (!dir || sr < 5 || ix.ChildCount(node) == 0) return;
        if (!bubbles.Has(node)) { if (bBudget <= 0) { bNeedMore = true; return; } bBudget--; }
        foreach (var it in bubbles.Pack(ix, node))
        {
            double cwx = wx + it.X * wr, cwy = wy + it.Y * wr, cwr = it.R * wr;
            if (it.Node == BubblePack.Rest)
            {
                double ssx = (cwx - bCamX) * bCamS + cx, ssy = (cwy - bCamY) * bCamS + cy, ssr = cwr * bCamS;
                if (ssr < 0.55 || ssx + ssr < v.Left || ssx - ssr > v.Right || ssy + ssr < v.Top || ssy - ssr > v.Bottom) continue;
                // Everything too small for a bubble of its own, as one grey cluster.
                P.Circle((float)ssx, (float)ssy, (float)ssr, Rgb(0x707880, 0.35f));
                bDrawn.Add((node, (float)ssx, (float)ssy, (float)ssr));
                continue;
            }
            BubbleWalk(it.Node, cwx, cwy, cwr, depth + 1);
        }
    }

    // ---------- sunburst and flame graph ----------

    SliceGeometry slices => cur.slices;
    readonly List<(uint id, float a, float b, float c, float d)> sHits = new();
    float sCx, sCy, sR, sRc, sRingW, sRowH;
    int sCount;

    void DrawSunburst() => DrawSlices(flame: false);
    void DrawFlame() => DrawSlices(flame: true);

    void DrawSlices(bool flame)
    {
        var ix = this.ix!;
        if (slices.Root != 0) slices.Reset(0);
        var v = ViewArea;
        sHits.Clear(); sCount = 0;
        sCx = v.MidX; sCy = v.MidY + 8;
        sR = Math.Min(v.Width, v.Height) / 2 - 16;
        sRc = Math.Max(44f, sR * 0.17f);
        sRingW = Math.Max(14f, (sR - sRc) / 7f);
        sRowH = 24;
        if (sR < 20) return;
        if (flame)
        {
            P.C.Save();
            P.C.ClipRect(v);
        }
        SliceWalk(0, 0, 1, 0, 0, flame);
        if (flame) P.C.Restore();

        // Hit test, newest (deepest) first.
        float hx = mx, hy = my;
        float dx = hx - sCx, dy = hy - sCy, rr = MathF.Sqrt(dx * dx + dy * dy);
        float ang = MathF.Atan2(dx, -dy); if (ang < 0) ang += MathF.Tau;
        for (int i = sHits.Count - 1; i >= 0; i--)
        {
            var h = sHits[i];
            bool hit = flame ? hx >= h.a && hx < h.c && hy >= h.b && hy < h.d : rr >= h.a && rr < h.b && ang >= h.c && ang < h.d;
            if (hit) { hoverDraw = h.id; break; }
        }
        if (hoverDraw != NoId) hoverDirDraw = ix.IsDir(hoverDraw) ? hoverDraw : ix.Parent[hoverDraw];

        if (!flame)
        {
            // The centre names the folder in focus.
            uint f = slices.Focus == NoId || !ix.IsAlive(slices.Focus) ? 0 : slices.Focus;
            float w = sRc * 1.6f;
            P.Text(P.Fit(f == 0 ? ix.RootPath : ix.Name[f], w, 12.5f, true), sCx, sCy - 8, 12.5f, Theme.Text, true, 0);
            P.Text(Theme.Bytes(ix.Size[f]), sCx, sCy + 10, 11.5f, Theme.Dim, false, 0);
        }
        else
        {
            uint f = slices.Focus == NoId || !ix.IsAlive(slices.Focus) ? 0 : slices.Focus;
            P.Text(P.Fit(ix.PathOf(f), v.Width - 20, 12, true), v.Left + 6, v.Top + 14, 12, Theme.Dim, true);
        }
    }

    static uint FnvHash(string s) { uint h = 2166136261u; foreach (char ch in s) h = (h ^ ch) * 16777619u; return h; }

    void SliceWalk(uint node, double f0, double f1, int depth, double hue, bool flame)
    {
        var ix = this.ix!;
        if (sCount > 60_000) return;
        double span = slices.V1 - slices.V0;
        double s0 = (f0 - slices.V0) / span, s1 = (f1 - slices.V0) / span;
        if (s1 <= 0 || s0 >= 1) return;
        double pos = depth - slices.Vd;
        bool dir = ix.IsDir(node);
        if (depth == 1) hue = (f0 + f1) / 2;
        uint col;
        if (flame)
        {
            uint h = FnvHash(ix.Name[node]);
            double hh = ((h & 255) / 255.0) * 0.13;
            col = depth == 0 ? 0xC8925A : Colors.Hsl(hh, 0.80, dir ? 0.50 + ((h >> 8) & 31) / 380.0 : 0.38);
        }
        else col = depth == 0 ? 0x343C4A : Colors.Hsl(hue, dir ? 0.66 : 0.32, Math.Min(0.74, 0.40 + 0.045 * depth) - (dir ? 0 : 0.06));
        var c = Rgb(col);
        bool isSel = sel.Contains(node), isHover = node == hover, isDrop = dragOver && node == dropTarget;
        if (Dimmed(node)) c = Theme.Mix(c, Theme.Bg, 0.7f);
        if (isHover) c = Theme.Mix(c, SKColors.White, 0.18f);
        var v = ViewArea;

        if (!flame)
        {
            double Rad(double t) => t <= 1 ? sRc * t : sRc + (t - 1) * sRingW;
            double r0 = Rad(Math.Max(0.0, pos)), r1 = Rad(pos + 1);
            if (r0 > sR + 1) return;
            if (r1 > 0.5)
            {
                double a0 = Math.Max(0.0, s0) * Math.Tau, a1 = Math.Min(1.0, s1) * Math.Tau;
                if ((a1 - a0) * r1 < 0.6) return;
                float ro = (float)Math.Min(r1, sR + 1), ri = (float)r0;
                using var path = new SKPath();
                float start = (float)(a0 * 180 / Math.PI) - 90, sweep = (float)((a1 - a0) * 180 / Math.PI);
                var outer = new SKRect(sCx - ro, sCy - ro, sCx + ro, sCy + ro);
                if (sweep >= 359.99f)
                {
                    path.AddCircle(sCx, sCy, ro);
                    if (ri >= 1) path.AddCircle(sCx, sCy, ri, SKPathDirection.CounterClockwise);
                }
                else
                {
                    path.ArcTo(outer, start, sweep, true);
                    if (ri >= 1) path.ArcTo(new SKRect(sCx - ri, sCy - ri, sCx + ri, sCy + ri), start + sweep, -sweep, false);
                    else path.LineTo(sCx, sCy);
                    path.Close();
                }
                using (var sh = SKShader.CreateRadialGradient(new SKPoint(sCx, sCy), Math.Max(1, ro),
                           new[] { Theme.Mix(c, SKColors.White, 0.10f), c, Theme.Mix(c, SKColors.Black, 0.18f) },
                           new[] { 0f, Math.Clamp((ri + ro) / 2 / Math.Max(1, ro), 0, 1), 1f }, SKShaderTileMode.Clamp))
                using (var p = new SKPaint { IsAntialias = true, Shader = sh })
                    P.C.DrawPath(path, p);
                using (var hair = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1, Color = new SKColor(0, 0, 0, 90) })
                    P.C.DrawPath(path, hair);
                if (isSel || isDrop)
                    using (var o = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.2f, Color = isDrop ? Theme.Ok : Theme.Accent })
                        P.C.DrawPath(path, o);
                sCount++;
                sHits.Add((node, ri, ro, (float)a0, (float)a1));
                if (sCount < 4000)
                {
                    // Bounds of the sector: its four corners and the compass points it sweeps over.
                    float bx0 = float.MaxValue, by0 = float.MaxValue, bx1 = float.MinValue, by1 = float.MinValue;
                    void Add(double a, float rad) { float x = sCx + (float)Math.Sin(a) * rad, y = sCy - (float)Math.Cos(a) * rad; bx0 = Math.Min(bx0, x); bx1 = Math.Max(bx1, x); by0 = Math.Min(by0, y); by1 = Math.Max(by1, y); }
                    foreach (var rad in new[] { ri, ro }) { Add(a0, rad); Add(a1, rad); for (int q = 0; q < 4; q++) { double qa = q * Math.Tau / 4; if (qa > a0 && qa < a1) Add(qa, rad); } }
                    drawn.Add((node, new SKRect(bx0, by0, bx1, by1)));
                }
                double mid = (r0 + r1) / 2;
                if (r0 >= 1 && (a1 - a0) * mid > 40 && r1 - r0 > 12)
                {
                    double am = (a0 + a1) / 2;
                    float lx = sCx + (float)(Math.Sin(am) * mid), ly = sCy - (float)(Math.Cos(am) * mid);
                    float room = (float)Math.Min((a1 - a0) * mid * 0.8, 110);
                    var name = P.Fit(ix.Name[node], room, 10.5f);
                    if (name.Length > 1) P.Text(name, lx, ly, 10.5f, SKColors.White.A(0.9f), false, 0);
                }
            }
        }
        else
        {
            double y0 = v.Top + 34 + pos * sRowH, y1 = y0 + sRowH - 1;
            if (y0 > v.Bottom) return;
            double x0 = v.Left + Math.Max(0.0, s0) * v.Width, x1 = v.Left + Math.Min(1.0, s1) * v.Width;
            if (x1 - x0 < 0.6) return;
            if (y1 > v.Top + 30)
            {
                var r = new SKRect((float)x0, (float)y0, (float)Math.Max(x0 + 0.6, x1 - (x1 - x0 > 3 ? 1 : 0)), (float)y1);
                // Rounded vertically, almost flat across: the flame graph's cushion.
                using (var sh = SKShader.CreateLinearGradient(new SKPoint(0, r.Top), new SKPoint(0, r.Bottom),
                           new[] { Theme.Mix(c, SKColors.White, 0.22f), c, Theme.Mix(c, SKColors.Black, 0.30f) }, new[] { 0f, 0.4f, 1f }, SKShaderTileMode.Clamp))
                using (var p = new SKPaint { IsAntialias = r.Width > 3, Shader = sh })
                    P.C.DrawRect(r, p);
                if (isSel || isDrop) P.Stroke(new SKRect(r.Left + 1, r.Top + 1, r.Right - 1, r.Bottom - 1), 2, isDrop ? Theme.Ok : Theme.Accent, 2);
                sCount++;
                sHits.Add((node, r.Left, r.Top, r.Right, r.Bottom));
                if (sCount < 4000) drawn.Add((node, r));
                if (r.Width > 30)
                {
                    string name = node == 0 ? ix.RootPath : ix.Name[node];
                    P.Text(P.Fit(name, r.Width - 10, 11.5f), r.Left + 5, r.MidY, 11.5f, new SKColor(30, 16, 8, 230));
                }
            }
        }
        if (!dir || ix.Size[node] == 0) return;
        double sp = f1 - f0, acc = f0;
        double fullPx = flame ? v.Width : Math.Tau * sR;
        double total = ix.Size[node];
        foreach (var ch in ix.ChildIds(node))
        {
            if (ix.Size[ch] == 0) continue;
            double c0 = acc, c1 = acc + sp * ix.Size[ch] / total;
            acc = c1;
            if (c1 <= slices.V0) continue;
            if (c0 >= slices.V1) break;
            // Largest first: once one is thinner than a pixel, so are the rest.
            if ((c1 - c0) / span * fullPx < 0.6) break;
            SliceWalk(ch, c0, c1, depth + 1, hue, flame);
        }
    }
}
