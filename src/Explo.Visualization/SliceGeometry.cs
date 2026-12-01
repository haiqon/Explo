// Explo, MIT License. See LICENSE.
// Derived from WarpTree (https://github.com/So2K/WarpTree), src/slices.cpp (SliceView::Slice, ZoomTo, ZoomAt,
//   PanPx, Animate; HslColor) and src/views.cpp (DepthColor). Copyright (c) 2026 So2K, MIT License.

using Explo.StorageEngine;

namespace Explo.Visualization;

/// <summary>
/// The geometry the sunburst and the flame graph share: every node owns a fraction [f0, f1) of the root, and
/// children split their parent's fraction by size, largest first. Both views animate a window [v0, v1) into it.
/// </summary>
public sealed class SliceGeometry
{
    public uint Root = uint.MaxValue, Focus = uint.MaxValue;
    /// <summary>The visible fraction window and the depth offset, and where they are heading.</summary>
    public double V0, V1 = 1, Vd, T0, T1 = 1, Td;

    public void Reset(uint root) { Root = Focus = root; V0 = T0 = 0; V1 = T1 = 1; Vd = Td = 0; }

    /// <summary>A node's fraction of the root and its depth below it; false when it is not under the root.</summary>
    public bool Slice(StorageIndex ix, uint node, out double f0, out double f1, out int depth)
    {
        f0 = 0; f1 = 1; depth = 0;
        var chain = new List<uint>();
        for (uint c = node; c != StorageIndex.NoParent && c != Root; c = ix.Parent[c]) { chain.Add(c); if (c == 0) return false; }
        if (node != Root && (chain.Count == 0 || ix.Parent[chain[^1]] != Root)) return false;
        uint parent = Root;
        for (int q = chain.Count - 1; q >= 0; q--)
        {
            double total = ix.Size[parent];
            if (total == 0) return false;
            double span = f1 - f0, acc = f0;
            bool found = false;
            foreach (var ch in ix.ChildIds(parent))
            {
                if (ix.Size[ch] == 0) continue;
                double w = span * ix.Size[ch] / total;
                if (ch == chain[q]) { f0 = acc; f1 = acc + w; found = true; break; }
                acc += w;
            }
            if (!found) return false;
            parent = chain[q];
            depth++;
        }
        return true;
    }

    /// <summary>
    /// Zooms the window onto a node. Along one branch the move animates; a jump sideways to an unrelated folder
    /// happens at once, since sweeping across the whole wheel would flicker.
    /// </summary>
    public void ZoomTo(StorageIndex ix, uint node)
    {
        if (!Slice(ix, node, out double f0, out double f1, out int d) || f1 - f0 < 1e-15) return;
        bool IsAncestor(uint a, uint b) { for (uint c = b; c != StorageIndex.NoParent; c = ix.Parent[c]) { if (c == a) return true; if (c == Root) break; } return false; }
        bool related = Focus == uint.MaxValue || IsAncestor(Focus, node) || IsAncestor(node, Focus);
        T0 = f0; T1 = f1; Td = d; Focus = node;
        if (!related) { V0 = T0; V1 = T1; Vd = Td; }
    }

    /// <summary>Flame graph: horizontal zoom around a point (0..1 across the view).</summary>
    public void ZoomAt(double factor, double at01)
    {
        double at = T0 + at01 * (T1 - T0);
        double span = Math.Clamp((T1 - T0) / factor, 1e-14, 1.0);
        double n0 = at - (at - T0) / (T1 - T0) * span;
        n0 = Math.Clamp(n0, 0.0, 1.0 - span);
        T0 = n0; T1 = n0 + span;
    }

    /// <summary>Flame graph: drag sideways (dx as a fraction of the view width).</summary>
    public void Pan(double dx01)
    {
        double span = V1 - V0;
        double n0 = Math.Clamp(V0 - dx01 * span, 0.0, 1.0 - span);
        V0 = T0 = n0; V1 = T1 = n0 + span;
    }

    /// <summary>Glides in log-span space so deep zooms move smoothly. True while moving.</summary>
    public bool Animate(double dt)
    {
        double k = 1 - Math.Exp(-dt * 10.0);
        double s = V1 - V0, ts = T1 - T0;
        double c = (V0 + V1) / 2, tc = (T0 + T1) / 2;
        double ls = Math.Log(Math.Max(s, 1e-300)), lt = Math.Log(Math.Max(ts, 1e-300));
        double ns = Math.Exp(ls + (lt - ls) * k);
        double nc = c + (tc - c) * k;
        V0 = nc - ns / 2; V1 = nc + ns / 2;
        Vd += (Td - Vd) * k;
        bool moving = Math.Abs(lt - Math.Log(ns)) > 1e-3 || Math.Abs(nc - tc) > ts * 1e-3 || Math.Abs(Td - Vd) > 1e-3;
        if (!moving) { V0 = T0; V1 = T1; Vd = Td; }
        return moving;
    }
}

public static class Colors
{
    /// <summary>HSL (all 0..1, hue wrapping) to 0xRRGGBB; WarpTree's HslColor.</summary>
    public static uint Hsl(double h, double s, double l)
    {
        h -= Math.Floor(h);
        double F(double n)
        {
            double k = (n + h * 12) % 12.0;
            double a = s * Math.Min(l, 1 - l);
            return l - a * Math.Max(-1.0, Math.Min(Math.Min(k - 3, 9 - k), 1.0));
        }
        static uint C(double v) => (uint)Math.Clamp((int)Math.Round(v * 255), 0, 255);
        return (C(F(0)) << 16) | (C(F(8)) << 8) | C(F(4));
    }

    /// <summary>WarpTree's colour per folder depth (bubbles).</summary>
    public static uint Depth(int d)
    {
        uint[] pal = { 0x4A8FE0, 0x3FC1B0, 0x9B7BE8, 0xE0A048, 0x62C25A, 0xE0709A, 0x58B8E8, 0xC8C050 };
        return pal[d % pal.Length];
    }
}
