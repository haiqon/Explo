// Explo, MIT License. See LICENSE.
// Derived from WarpTree (https://github.com/So2K/WarpTree), src/ltree.cpp and src/ltree.h (LTree: FitAll, ZoomAt,
//   Animate, FlyTo, Frame, Grow, Fork, Hit). Copyright (c) 2026 So2K, MIT License.

using Explo.StorageEngine;

namespace Explo.Visualization;

/// <summary>A tapered bough in screen pixels. Flags: 16 selected, 32 hovered.</summary>
public struct LSeg { public float X0, Y0, X1, Y1, R0, R1; public uint Color; public int Flags; public uint Node; }
/// <summary>A file hanging as a fruit, in screen pixels.</summary>
public struct LFruit { public float X, Y, R; public uint Node; public int Flags; }

/// <summary>
/// The folder tree grown as a fractal plant: trunk = root, boughs = folders (cross-section area kept at every fork),
/// fruit = files. Laid out each frame from the root, deterministic per node, and only where it is visible.
/// </summary>
public sealed class LTreeLayout
{
    public uint Root = uint.MaxValue, Focus = uint.MaxValue;
    public double CamX, CamY = -2.0, CamS = 200, TX, TY = -2.0, TS = 200;
    public bool Fitted;
    public readonly List<LSeg> Segs = new();
    public readonly List<LFruit> Fruits = new();
    public readonly struct HitItem
    {
        public readonly uint Node; public readonly float X0, Y0, X1, Y1, R; public readonly bool Fruit;
        public HitItem(uint node, float x0, float y0, float x1, float y1, float r, bool fruit) { Node = node; X0 = x0; Y0 = y0; X1 = x1; Y1 = y1; R = r; Fruit = fruit; }
    }
    public readonly List<HitItem> Hits = new();
    public readonly record struct Label(uint Node, float X, float Y, float Size, bool Fruit);
    public readonly List<Label> Labels = new();
    /// <summary>Where the trunk stands (screen pixels) and its half width; the crown's bounds. Valid after Frame.</summary>
    public float BaseX, BaseY, BaseR;
    public float CrownL, CrownT, CrownR, CrownB;
    readonly Dictionary<uint, (double x, double y, double len)> placed = new();

    float S = 1;
    double cx, cy, vl, vt, vr, vb;
    StorageIndex ix = null!;
    uint hover, sel;
    const int Budget = 300_000;

    public void Reset(uint root) { Root = Focus = root; Fitted = false; }

    public void FitAll(float w, float h, bool instant)
    {
        TS = Math.Min(h / 5.7, w / 6.6);
        TX = 0; TY = -2.6;
        if (instant) { CamX = TX; CamY = TY; CamS = TS; }
        Fitted = true;
        Focus = Root;
    }

    /// <summary>Zoom about a point in view coordinates (relative to the view's top-left).</summary>
    public void ZoomAt(double f, float px, float py, float w, float h)
    {
        double ccx = w / 2.0, ccy = h / 2.0;
        double wx = (px - ccx) / TS + TX, wy = (py - ccy) / TS + TY;
        double ns = Math.Clamp(TS * f, 5.0, 1e12);
        TX = wx - (px - ccx) / ns; TY = wy - (py - ccy) / ns; TS = ns;
    }

    public void Pan(float dx, float dy) { CamX -= dx / CamS; CamY -= dy / CamS; TX = CamX; TY = CamY; }

    public bool Animate(double dt)
    {
        double k = 1 - Math.Exp(-dt * 10.0);
        CamS = Math.Exp(Math.Log(CamS) + (Math.Log(TS) - Math.Log(CamS)) * k);
        CamX += (TX - CamX) * k; CamY += (TY - CamY) * k;
        bool moving = Math.Abs(Math.Log(TS / CamS)) > 1e-3 || Math.Abs(TX - CamX) * CamS > 0.3 || Math.Abs(TY - CamY) * CamS > 0.3;
        if (!moving) { CamS = TS; CamX = TX; CamY = TY; }
        return moving;
    }

    /// <summary>Flies to a node that was placed in the last frame.</summary>
    public bool FlyTo(uint node, float h)
    {
        if (!placed.TryGetValue(node, out var p)) return false;
        TX = p.x; TY = p.y - p.len * 0.6;
        TS = Math.Clamp(h / (p.len * 4.5 + 1e-9), 5.0, 1e12);
        Focus = node;
        return true;
    }

    public bool WasPlaced(uint node) => placed.ContainsKey(node);

    /// <summary>Lays out the visible part of the tree for a view rectangle (screen pixels).</summary>
    public void Frame(StorageIndex index, float left, float top, float right, float bottom, uint hover, uint sel, float scale)
    {
        S = scale; ix = index; this.hover = hover; this.sel = sel;
        Segs.Clear(); Fruits.Clear(); Hits.Clear(); Labels.Clear(); placed.Clear();
        if (Root == uint.MaxValue || !index.IsAlive(Root) || index.Size[Root] == 0) return;
        vl = left; vt = top; vr = right; vb = bottom;
        cx = (left + right) / 2; cy = (top + bottom) / 2;
        Grow(Root, 0, 0, 0, 1.35, 0.16, 0, index.Size[Root], 1e9, -1.95, 1.95);
        BaseX = (float)((0 - CamX) * CamS + cx); BaseY = (float)((0 - CamY) * CamS + cy); BaseR = (float)(0.08 * CamS);
        CrownL = CrownT = float.MaxValue; CrownR = CrownB = float.MinValue;
        foreach (var s in Segs)
        {
            CrownL = Math.Min(CrownL, Math.Min(s.X0, s.X1)); CrownR = Math.Max(CrownR, Math.Max(s.X0, s.X1));
            CrownT = Math.Min(CrownT, Math.Min(s.Y0, s.Y1)); CrownB = Math.Max(CrownB, Math.Max(s.Y0, s.Y1));
        }
        // Parents last: a thicker bough's round end covers its children's bases, so forks read as one knot.
        Segs.Reverse();
        Labels.Sort((a, b) => b.Size.CompareTo(a.Size));
        if (Labels.Count > 300) Labels.RemoveRange(300, Labels.Count - 300);
    }

    /// <summary>Wood: a warm walnut trunk that turns to sage-green twigs (dark enough that fine twigs stay calm).</summary>
    public static uint Bark(int depth)
    {
        double t = Math.Min(1.0, depth / 9.0);
        return Colors.Hsl(0.075 + 0.17 * t, 0.26 - 0.04 * t, 0.47 + 0.06 * t);
    }

    bool Off(double sx, double sy, double reach) => sx + reach < vl || sx - reach > vr || sy + reach < vt || sy - reach > vb;

    readonly record struct Kid(uint Node, double W);

    void Grow(uint node, double px, double py, double ang, double len, double width, int depth, double rootAlloc, double s0, double a0, double a1)
    {
        if (Segs.Count + Fruits.Count > Budget || depth > 60) return;
        double ex = px + Math.Sin(ang) * len, ey = py - Math.Cos(ang) * len;
        double sx = (ex - CamX) * CamS + cx, sy = (ey - CamY) * CamS + cy, reach = len * 4.6 * CamS + 8;
        if (Off(sx, sy, reach)) return;
        double spx = (px - CamX) * CamS + cx, spy = (py - CamY) * CamS + cy;
        double sw = width * CamS;
        if (len * CamS < 1.2 && depth > 0) return;
        var sg = new LSeg
        {
            X0 = (float)spx, Y0 = (float)spy, X1 = (float)sx, Y1 = (float)sy,
            Color = Bark(depth), Node = node,
            Flags = (node == sel && depth > 0 ? 16 : 0) | (node == hover && depth > 0 ? 32 : 0),
        };
        sg.R0 = (float)Math.Min(Math.Max(0.45, sw * 0.5), s0); sg.R1 = (float)Math.Max(0.40, sg.R0 * 0.86);
        Segs.Add(sg);
        Hits.Add(new HitItem(node, sg.X0, sg.Y0, sg.X1, sg.Y1, Math.Max(sg.R0, 3f), false));
        placed[node] = (ex, ey, len);
        if (len * CamS > 70 * S && sw > 2.5 * S) Labels.Add(new Label(node, (float)((spx + sx) / 2), (float)((spy + sy) / 2), (float)(len * CamS), false));
        if (!ix.IsDir(node)) return;
        var k = ix.ChildIds(node);
        if (k.Count == 0) return;

        // Sub-folders hang off a binary fork tree: the group splits into two halves of about equal size, each
        // leaning off the parent; repeated forks turn the tips into the dome of a fractal tree.
        const int MaxB = 32;
        var kids = Rent();
        foreach (var c in k)
        {
            if (kids.Count >= MaxB) break;
            if (!ix.IsAlive(c) || ix.Size[c] == 0 || !ix.IsDir(c)) continue;
            kids.Add(new Kid(c, ix.Size[c]));
        }
        if (kids.Count > 0) Fork(node, kids, ex, ey, ang, len * 0.78, width, depth, rootAlloc, sg.R1, a0, a1);
        Return(kids);

        // Fruit: the biggest files hang in a bunch under the tip, each on its own stalk, placed along a spiral at
        // the first spot where it touches none of its neighbours.
        Span<(double x, double y, double r)> bunch = stackalloc (double, double, double)[40];
        int nb = 0;
        double tipR = width * 0.5;
        foreach (var c in k)
        {
            if (nb >= 40) break;
            if (!ix.IsAlive(c) || ix.Size[c] == 0 || ix.IsDir(c)) continue;
            double r = 0.55 * Math.Sqrt(ix.Size[c] / rootAlloc);
            double rs = r * CamS;
            if (rs < 0.5) break;   // sorted by size: the rest are smaller still
            double fx = ex, fy = ey + tipR + r * 1.6;
            for (int step = 0; step < 400; step++)
            {
                double a = 1.5708 + ((step & 1) != 0 ? 1 : -1) * (step / 2) * 0.33;
                double d = tipR + r * 1.6 + (step / 12) * r * 1.4;
                double tx = ex + Math.Cos(a) * d, ty = ey + Math.Sin(a) * d;
                bool clash = false;
                for (int q = 0; q < nb && !clash; q++) { double dx = tx - bunch[q].x, dy = ty - bunch[q].y, rr = r + bunch[q].r; clash = dx * dx + dy * dy < rr * rr * 1.04; }
                if (!clash) { fx = tx; fy = ty; break; }
            }
            bunch[nb++] = (fx, fy, r);
            double cxs = (fx - CamX) * CamS + cx, cys = (fy - CamY) * CamS + cy;
            double vx = fx - ex, vy = fy - ey, vlen = Math.Sqrt(vx * vx + vy * vy);
            if (vlen > r * 1.05 && rs > 1.5)
            {
                float sr = (float)Math.Clamp(rs * 0.07, 0.35, 2.5);
                Segs.Add(new LSeg
                {
                    X0 = (float)sx, Y0 = (float)sy,
                    X1 = (float)(cxs - vx / vlen * rs * 0.9), Y1 = (float)(cys - vy / vlen * rs * 0.9),
                    R0 = sr, R1 = sr, Color = 0x8A9A6A, Node = uint.MaxValue,
                });
            }
            Fruits.Add(new LFruit { X = (float)cxs, Y = (float)cys, R = (float)rs, Node = c, Flags = (c == sel ? 16 : 0) | (c == hover ? 32 : 0) });
            Hits.Add(new HitItem(c, (float)cxs, (float)cys, (float)cxs, (float)cys, (float)rs, true));
            placed[c] = (fx, fy, r * 3);
            if (rs > 22 * S) Labels.Add(new Label(c, (float)cxs, (float)cys, (float)rs, true));
        }
    }

    void Fork(uint owner, List<Kid> kids, double px, double py, double ang, double len, double width, int depth, double rootAlloc, double parentR, double a0, double a1)
    {
        double ownerAlloc = Math.Max(1.0, ix.Size[owner]);
        if (kids.Count == 1) { Grow(kids[0].Node, px, py, ang, len, width * Math.Sqrt(kids[0].W / ownerAlloc), depth + 1, rootAlloc, parentR, a0, a1); return; }
        if (Segs.Count + Fruits.Count > Budget || depth > 90) return;
        if (len * CamS < 1.2) return;
        double sx = (px - CamX) * CamS + cx, sy = (py - CamY) * CamS + cy, reach = len * 4.6 * CamS + 8;
        if (Off(sx, sy, reach)) return;
        // Children arrive largest first; deal each to the lighter side.
        var L = Rent(); var R = Rent(); double wl = 0, wr = 0;
        foreach (var kd in kids) { if (wl <= wr) { L.Add(kd); wl += kd.W; } else { R.Add(kd); wr += kd.W; } }
        double tot = wl + wr;
        uint col = Bark(depth);
        double mid = a0 + (a1 - a0) * (Math.Sqrt(wl) / (Math.Sqrt(wl) + Math.Sqrt(wr)));
        Side(owner, L, wl, -1, tot, ownerAlloc, col, mid, sx, sy, px, py, ang, len, width, depth, rootAlloc, parentR, a0, a1);
        Side(owner, R, wr, +1, tot, ownerAlloc, col, mid, sx, sy, px, py, ang, len, width, depth, rootAlloc, parentR, a0, a1);
        Return(L); Return(R);
    }

    // Lists of children are reused: a frame forks thousands of times.
    readonly Stack<List<Kid>> kidLists = new();
    List<Kid> Rent() => kidLists.Count > 0 ? kidLists.Pop() : new List<Kid>(32);
    void Return(List<Kid> l) { l.Clear(); kidLists.Push(l); }

    /// <summary>One half of a fork (a method, not a local function: no closure per fork).</summary>
    void Side(uint owner, List<Kid> g, double gw, double sign, double tot, double ownerAlloc, uint col, double mid, double sx, double sy,
              double px, double py, double ang, double len, double width, int depth, double rootAlloc, double parentR, double a0, double a1)
    {
        {
            double frac = gw / tot;
            double theta = 0.42 * (1.15 - 0.6 * frac);   // the heavier half bends less
            double a2 = ang + sign * theta;
            double lo0 = sign < 0 ? a0 : mid, hi0 = sign < 0 ? mid : a1;
            double cmid = (lo0 + hi0) / 2, half = Math.Max((hi0 - lo0) * 0.5 * 1.45, 0.10);
            double lo = cmid - half, hi = cmid + half;
            double inside = Math.Clamp(a2, lo, hi);
            a2 += (inside - a2) * 0.55;
            double l2 = len * (0.86 + 0.14 * frac);
            double w2 = width * Math.Sqrt(gw / ownerAlloc);
            double ex = px + Math.Sin(a2) * l2, ey = py - Math.Cos(a2) * l2;
            if (g.Count == 1) { Grow(g[0].Node, px, py, a2, l2, w2, depth + 1, rootAlloc, parentR, lo, hi); return; }
            var sg = new LSeg
            {
                X0 = (float)sx, Y0 = (float)sy,
                X1 = (float)((ex - CamX) * CamS + cx), Y1 = (float)((ey - CamY) * CamS + cy),
                Color = col, Node = owner,
            };
            sg.R0 = (float)Math.Min(Math.Max(0.45, w2 * CamS * 0.5), parentR); sg.R1 = (float)Math.Max(0.40, sg.R0 * 0.88);
            Segs.Add(sg);
            Hits.Add(new HitItem(owner, sg.X0, sg.Y0, sg.X1, sg.Y1, Math.Max(sg.R0, 3f), false));
            Fork(owner, g, ex, ey, a2, l2 * 0.80, width, depth + 1, rootAlloc, sg.R1, lo, hi);
        }
    }

    /// <summary>Fruit first (drawn on top), then the nearest bough within 4 px. Returns the node or uint.MaxValue.</summary>
    public uint Hit(float x, float y)
    {
        for (int i = Hits.Count - 1; i >= 0; i--)
        {
            var h = Hits[i];
            if (!h.Fruit) continue;
            float dx = x - h.X0, dy = y - h.Y0;
            if (dx * dx + dy * dy <= h.R * h.R) return h.Node;
        }
        int best = -1; float bd = 1e9f;
        for (int i = 0; i < Hits.Count; i++)
        {
            var h = Hits[i];
            if (h.Fruit) continue;
            float vx = h.X1 - h.X0, vy = h.Y1 - h.Y0, l2 = vx * vx + vy * vy;
            float tt = l2 > 0 ? Math.Clamp(((x - h.X0) * vx + (y - h.Y0) * vy) / l2, 0f, 1f) : 0;
            float qx = h.X0 + vx * tt - x, qy = h.Y0 + vy * tt - y;
            float d = MathF.Sqrt(qx * qx + qy * qy) - h.R;
            if (d < bd) { bd = d; best = i; }
        }
        return bd <= 4 ? Hits[best].Node : uint.MaxValue;
    }
}
