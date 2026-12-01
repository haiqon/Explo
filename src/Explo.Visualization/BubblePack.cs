// Explo, MIT License. See LICENSE.
// Derived from WarpTree (https://github.com/So2K/WarpTree), src/views.cpp (front-chain circle packing:
//   Place, Intersects, PackSiblings, Enclose; Bubbles::Pack and WorldOf). Copyright (c) 2026 So2K, MIT License.

using Explo.StorageEngine;

namespace Explo.Visualization;

/// <summary>A child circle inside its parent's unit circle. Node is <see cref="BubblePack.Rest"/> for "the rest".</summary>
public readonly record struct PackItem(uint Node, float X, float Y, float R);

/// <summary>
/// Circle packing of a folder's children (area ∝ size), each folder packed once and cached: WarpTree's bubbles.
/// Positions are in the parent's unit circle, so any depth is reached by multiplying down from the root.
/// </summary>
public sealed class BubblePack
{
    public const uint Rest = uint.MaxValue;
    /// <summary>At most this many children get circles of their own; the rest share one.</summary>
    public const int Limit = 1200;

    readonly Dictionary<uint, PackItem[]> packs = new();
    StorageIndex? ix;
    int version = -1;

    public bool Has(uint node) => packs.ContainsKey(node);

    public void Clear() { packs.Clear(); ix = null; version = -1; }

    public PackItem[] Pack(StorageIndex index, uint node)
    {
        if (ix != index || version != index.Version) { packs.Clear(); ix = index; version = index.Version; }
        if (packs.TryGetValue(node, out var hit)) return hit;
        var ids = new List<uint>();
        double rest = 0, total = index.Size[node];
        foreach (var ch in index.ChildIds(node))
        {
            double s = index.Size[ch];
            if (s == 0) continue;
            if (ids.Count < Limit && (ids.Count == 0 || s * 4000.0 >= total)) ids.Add(ch);
            else rest += s;
        }
        var cs = new List<C>(ids.Count + 1);
        foreach (var id in ids) cs.Add(new C(0, 0, Math.Sqrt(index.Size[id])));
        if (rest > 0) cs.Add(new C(0, 0, Math.Sqrt(rest)));
        var items = Array.Empty<PackItem>();
        if (cs.Count > 0)
        {
            // The rest cluster goes in size order so the packing stays tight.
            var order = Enumerable.Range(0, cs.Count).OrderByDescending(q => cs[q].R).ToArray();
            var sorted = order.Select(q => cs[q]).ToArray();
            PackSiblings(sorted);
            Enclose(sorted, out double ex, out double ey, out double er);
            double sc = er > 0 ? 0.95 / er : 1;
            double gap = cs.Count > 1 ? 0.965 : 0.93;
            items = new PackItem[cs.Count];
            for (int q = 0; q < order.Length; q++)
            {
                int src = order[q];
                uint id = src < ids.Count ? ids[src] : Rest;
                items[q] = new PackItem(id, (float)((sorted[q].X - ex) * sc), (float)((sorted[q].Y - ey) * sc), (float)(sorted[q].R * sc * gap));
            }
        }
        packs[node] = items;
        return items;
    }

    /// <summary>A node's circle in root-unit coordinates; false when it is not under the root.</summary>
    public bool WorldOf(StorageIndex index, uint root, uint node, out double x, out double y, out double r)
    {
        x = 0; y = 0; r = 1;
        var chain = new List<uint>();
        for (uint c = node; c != StorageIndex.NoParent && c != root; c = index.Parent[c]) { chain.Add(c); if (c == 0) break; }
        if (node != root && (chain.Count == 0 || index.Parent[chain[^1]] != root)) return false;
        for (int q = chain.Count - 1; q >= 0; q--)
        {
            uint parent = index.Parent[chain[q]];
            bool found = false;
            foreach (var it in Pack(index, parent))
                if (it.Node == chain[q]) { x += it.X * r; y += it.Y * r; r *= it.R; found = true; break; }
            if (!found) return true;   // inside the rest cluster: stop at the parent
        }
        return true;
    }

    // ---------- packing ----------

    struct C { public double X, Y, R; public C(double x, double y, double r) { X = x; Y = y; R = r; } }

    static void Place(in C b, in C a, ref C c)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, d2 = dx * dx + dy * dy;
        if (d2 > 0)
        {
            double a2 = a.R + c.R; a2 *= a2;
            double b2 = b.R + c.R; b2 *= b2;
            if (a2 > b2)
            {
                double x = (d2 + b2 - a2) / (2 * d2), y = Math.Sqrt(Math.Max(0, b2 / d2 - x * x));
                c.X = b.X - x * dx - y * dy; c.Y = b.Y - x * dy + y * dx;
            }
            else
            {
                double x = (d2 + a2 - b2) / (2 * d2), y = Math.Sqrt(Math.Max(0, a2 / d2 - x * x));
                c.X = a.X + x * dx - y * dy; c.Y = a.Y + x * dy + y * dx;
            }
        }
        else { c.X = a.X + c.R; c.Y = a.Y; }
    }

    static bool Intersects(in C a, in C b)
    {
        double dr = a.R + b.R - 1e-6, dx = b.X - a.X, dy = b.Y - a.Y;
        return dr > 0 && dr * dr > dx * dx + dy * dy;
    }

    static void PackSiblings(C[] c)
    {
        int n = c.Length;
        if (n == 0) return;
        c[0].X = 0; c[0].Y = 0;
        if (n == 1) return;
        c[0].X = -c[1].R; c[1].X = c[0].R; c[1].Y = 0;
        if (n == 2) return;
        Place(c[1], c[0], ref c[2]);
        var next = new int[n]; var prev = new int[n];
        int a = 0, b = 1, cc = 2;
        next[a] = b; prev[cc] = b; next[b] = cc; prev[a] = cc; next[cc] = a; prev[b] = a;
        double Score(int node)
        {
            ref C p = ref c[node]; ref C q = ref c[next[node]];
            double ab = p.R + q.R, dx = (p.X * q.R + q.X * p.R) / ab, dy = (p.Y * q.R + q.Y * p.R) / ab;
            return dx * dx + dy * dy;
        }
        long guard = 0;
        for (int i = 3; i < n; i++)
        {
            while (true)
            {
                Place(c[a], c[b], ref c[i]);
                int j = next[b], k = prev[a];
                double sj = c[b].R, sk = c[a].R;
                bool restart = false;
                do
                {
                    if (sj <= sk)
                    {
                        if (Intersects(c[j], c[i])) { b = j; next[a] = b; prev[b] = a; restart = true; break; }
                        sj += c[j].R; j = next[j];
                    }
                    else
                    {
                        if (Intersects(c[k], c[i])) { a = k; next[a] = b; prev[b] = a; restart = true; break; }
                        sk += c[k].R; k = prev[k];
                    }
                } while (j != next[k]);
                if (!restart) break;
                if (++guard > (long)n * 8)
                {
                    // Numeric trouble: park the circle outside.
                    double mx = 0; for (int q = 0; q < i; q++) mx = Math.Max(mx, Math.Sqrt(c[q].X * c[q].X + c[q].Y * c[q].Y) + c[q].R);
                    c[i].X = mx + c[i].R; c[i].Y = 0;
                    break;
                }
            }
            prev[i] = a; next[i] = b; next[a] = i; prev[b] = i; b = i;
            double aa = Score(a);
            int cur = i;
            while ((cur = next[cur]) != b) { double ca = Score(cur); if (ca < aa) { a = cur; aa = ca; } }
            b = next[a];
        }
    }

    static void Enclose(C[] c, out double ex, out double ey, out double er)
    {
        double minx = double.MaxValue, miny = double.MaxValue, maxx = double.MinValue, maxy = double.MinValue;
        foreach (var q in c) { minx = Math.Min(minx, q.X - q.R); maxx = Math.Max(maxx, q.X + q.R); miny = Math.Min(miny, q.Y - q.R); maxy = Math.Max(maxy, q.Y + q.R); }
        ex = (minx + maxx) / 2; ey = (miny + maxy) / 2;
        for (int it = 0; it < 80; it++)
        {
            // Badoiu-Clarkson towards the farthest extent.
            int far = 0; double fd = -1;
            for (int q = 0; q < c.Length; q++)
            {
                double d = Math.Sqrt((c[q].X - ex) * (c[q].X - ex) + (c[q].Y - ey) * (c[q].Y - ey)) + c[q].R;
                if (d > fd) { fd = d; far = q; }
            }
            double dx = c[far].X - ex, dy = c[far].Y - ey, l = Math.Sqrt(dx * dx + dy * dy);
            double px = l > 1e-12 ? c[far].X + dx / l * c[far].R : c[far].X + c[far].R, py = l > 1e-12 ? c[far].Y + dy / l * c[far].R : c[far].Y;
            double f = 1.0 / (it + 2);
            ex += (px - ex) * f * 0.5; ey += (py - ey) * f * 0.5;
        }
        er = 0;
        foreach (var q in c) er = Math.Max(er, Math.Sqrt((q.X - ex) * (q.X - ex) + (q.Y - ey) * (q.Y - ey)) + q.R);
    }
}
