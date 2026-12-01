// Explo, MIT License. See LICENSE.
// Derived from WarpTree (https://github.com/So2K/WarpTree), src/views.cpp (Treemap::Build, Lay, Leaf, AddRidge,
//   Hit, Find), src/model.cpp (Model::Dominant) and src/gfx.cpp (psRect: cushion lighting). Copyright (c) 2026 So2K, MIT License.
// Squarified layout (Bruls, Huizing, van Wijk) with cushion shading (van Wijk, van de Wetering), as WarpTree
// lays it out, over Explo's StorageIndex (logical sizes instead of allocated ones).

using Explo.StorageEngine;

namespace Explo.Visualization;

/// <summary>A laid-out node: its rectangle and, in <see cref="End"/>, where its descendants stop in the list.</summary>
public struct TmRect
{
    public float X0, Y0, X1, Y1;
    public uint Node;
    public int End, Depth;
}

/// <summary>A painted tile with its cushion coefficients in tile-local coordinates.</summary>
public struct TmTile
{
    public float X0, Y0, X1, Y1;
    public float S1x, S2x, S1y, S2y;
    /// <summary>The node the tile belongs to (a folder for its "everything else" tile).</summary>
    public uint Node;
    /// <summary>The node whose type colours the tile.</summary>
    public uint ColorNode;
    public int Depth;
}

/// <summary>WarpTree's classic treemap: every file a cushion, every folder a ridge, laid out once per root and size.</summary>
public sealed class CushionTreemap
{
    public readonly List<TmRect> Rects = new();
    public readonly List<TmTile> Tiles = new();
    public uint Root { get; private set; } = uint.MaxValue;
    public float X0, Y0, X1, Y1;
    public int BuiltVersion { get; private set; } = -1;
    public double BuildMs { get; private set; }

    readonly List<List<uint>> scratch = new();
    readonly Dictionary<uint, int> rectOf = new();
    StorageIndex? ix;
    int depth;

    public bool IsCurrent(StorageIndex index, uint root, float x0, float y0, float x1, float y1) =>
        ix == index && Root == root && BuiltVersion == index.Version && X0 == x0 && Y0 == y0 && X1 == x1 && Y1 == y1;

    public void Build(StorageIndex index, uint root, float x0, float y0, float x1, float y1)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        ix = index; Root = root; X0 = x0; Y0 = y0; X1 = x1; Y1 = y1; BuiltVersion = index.Version;
        Rects.Clear(); Tiles.Clear(); rectOf.Clear();
        if (!index.IsAlive(root) || x1 - x0 < 2 || y1 - y0 < 2) return;
        depth = 0;
        Lay(root, x0, y0, x1, y1, stackalloc double[4] { 0, 0, 0, 0 }, 0.5);
        for (int i = 0; i < Rects.Count; i++) rectOf.TryAdd(Rects[i].Node, i);
        BuildMs = sw.Elapsed.TotalMilliseconds;
    }

    // One more parabolic bump over a tile: every file gets its own cushion with dark edges, whatever its depth.
    static void AddRidge(Span<double> s, double x0, double y0, double x1, double y1, double h)
    {
        double w = x1 - x0, hh = y1 - y0;
        if (w > 0) { s[0] += 4 * h * (x1 + x0) / w; s[1] -= 4 * h / w; }
        if (hh > 0) { s[2] += 4 * h * (y1 + y0) / hh; s[3] -= 4 * h / hh; }
    }

    void Leaf(uint node, uint colorNode, double x0, double y0, double x1, double y1, ReadOnlySpan<double> s)
    {
        // Global cushion to tile-local coordinates: d/du of s2(x0+u)^2 + s1(x0+u).
        Tiles.Add(new TmTile
        {
            X0 = (float)x0, Y0 = (float)y0, X1 = (float)x1, Y1 = (float)y1,
            S1x = (float)(s[0] + 2 * s[1] * x0), S2x = (float)s[1],
            S1y = (float)(s[2] + 2 * s[3] * y0), S2y = (float)s[3],
            Node = node, ColorNode = colorNode, Depth = depth,
        });
    }

    List<uint> Scratch(int d)
    {
        while (scratch.Count <= d) scratch.Add(new List<uint>());
        return scratch[d];
    }

    void Lay(uint i, double x0, double y0, double x1, double y1, ReadOnlySpan<double> sIn, double h)
    {
        var ix = this.ix!;
        int idx = Rects.Count;
        Rects.Add(new TmRect { X0 = (float)x0, Y0 = (float)y0, X1 = (float)x1, Y1 = (float)y1, Node = i, Depth = depth });
        double w = x1 - x0, hh = y1 - y0;
        Span<double> s = stackalloc double[4] { sIn[0], sIn[1], sIn[2], sIn[3] };
        Span<double> sl = stackalloc double[4];
        if (w > 0) { s[0] += 4 * h * (x1 + x0) / w; s[1] -= 4 * h / w; }
        if (hh > 0) { s[2] += 4 * h * (y1 + y0) / hh; s[3] -= 4 * h / hh; }
        bool leaf = !ix.IsDir(i) || w < 2.5 || hh < 2.5 || ix.Size[i] == 0 || depth > 200;
        if (!leaf)
        {
            var kids = Scratch(depth);
            kids.Clear();
            double total = 0;
            foreach (var ch in ix.ChildIds(i))
                if (ix.Size[ch] > 0) { kids.Add(ch); total += ix.Size[ch]; }
            if (kids.Count == 0 || total == 0) leaf = true;
            else
            {
                depth++;
                double rx0 = x0, ry0 = y0, rx1 = x1, ry1 = y1;
                double remaining = total;
                int a = 0, cnt = kids.Count;
                while (a < cnt)
                {
                    double rw = rx1 - rx0, rh = ry1 - ry0;
                    if (rw <= 0.01 || rh <= 0.01) break;
                    double scale = rw * rh / remaining;
                    double na = ix.Size[kids[a]];
                    if (na * scale < 0.75)
                    {
                        // Everything left is sub-pixel: one tile for the rest.
                        s.CopyTo(sl);
                        AddRidge(sl, rx0, ry0, rx1, ry1, 0.2);
                        Leaf(i, kids[a], rx0, ry0, rx1, ry1, sl);
                        break;
                    }
                    bool vertical = rw >= rh;   // lay a column on the left
                    double side = vertical ? rh : rw, side2 = side * side;
                    double rmax = na * scale;
                    int b = a; double sum = 0, worst = double.MaxValue, sumBytes = 0;
                    while (b < cnt)
                    {
                        double ar = ix.Size[kids[b]] * scale;
                        double ns = sum + ar;
                        double wst = Math.Max(side2 * rmax / (ns * ns), ns * ns / (side2 * ar));
                        if (b > a && wst > worst) break;
                        worst = wst; sum = ns; sumBytes += ix.Size[kids[b]]; b++;
                    }
                    if (b == cnt) sum = rw * rh;   // last row fills the rest exactly
                    double thick = sum / side;
                    double pos = vertical ? ry0 : rx0, endPos = vertical ? ry1 : rx1;
                    for (int q = a; q < b; q++)
                    {
                        double ar = q + 1 == b ? 0 : ix.Size[kids[q]] * scale;
                        double len = q + 1 == b ? endPos - pos : ar / thick;
                        if (vertical) Lay(kids[q], rx0, pos, Math.Min(rx1, rx0 + thick), pos + len, s, h * 0.75);
                        else Lay(kids[q], pos, ry0, pos + len, Math.Min(ry1, ry0 + thick), s, h * 0.75);
                        pos += len;
                    }
                    if (vertical) rx0 += thick; else ry0 += thick;
                    remaining -= sumBytes;
                    if (remaining <= 0) break;
                    a = b;
                }
                depth--;
            }
        }
        if (leaf)
        {
            s.CopyTo(sl);
            AddRidge(sl, x0, y0, x1, y1, 0.34);
            Leaf(i, i, x0, y0, x1, y1, sl);
        }
        var r = Rects[idx]; r.End = Rects.Count; Rects[idx] = r;
    }

    /// <summary>The deepest laid-out rectangle under a point, or -1.</summary>
    public int Hit(float x, float y)
    {
        if (Rects.Count == 0) return -1;
        bool In(in TmRect r) => x >= r.X0 && x < r.X1 && y >= r.Y0 && y < r.Y1;
        if (!In(Rects[0])) return -1;
        int best = 0, i = 1, end = Rects[0].End;
        while (i < end)
        {
            if (In(Rects[i])) { best = i; end = Rects[i].End; i++; }
            else i = Rects[i].End;
        }
        return best;
    }

    /// <summary>The rectangle of a node, or of its nearest laid-out ancestor; -1 when outside the root.</summary>
    public int Find(uint node)
    {
        if (ix == null) return -1;
        for (uint cur = node; cur != StorageIndex.NoParent; cur = ix.Parent[cur])
        {
            if (rectOf.TryGetValue(cur, out var i)) return i;
            if (cur == Root || cur == 0) break;
        }
        return -1;
    }

    /// <summary>
    /// The largest file under a node (following the largest child down), which colours a folder too small to
    /// open; WarpTree's Model::Dominant.
    /// </summary>
    public static uint Dominant(StorageIndex ix, uint node)
    {
        uint cur = node;
        for (int guard = 0; guard < 4096 && ix.IsDir(cur); guard++)
        {
            var k = ix.ChildIds(cur);
            if (k.Count == 0) break;
            cur = k[0];
        }
        return cur;
    }

    /// <summary>
    /// Paints the cushions into a premultiplied BGRA pixel buffer (WarpTree's psRect lighting). <paramref name="scale"/>
    /// is device pixels per layout unit; <paramref name="dim"/> says which tiles are dimmed (search filters, cut items).
    /// </summary>
    public void Render(uint[] pixels, int width, int height, float scale, Func<TmTile, uint> color, Func<TmTile, bool>? dim = null)
    {
        Array.Clear(pixels, 0, Math.Min(pixels.Length, width * height));
        const double Lx = -0.09759, Ly = -0.19518, Lz = 0.9759;
        double ln = Math.Sqrt(Lx * Lx + Ly * Ly + Lz * Lz);
        double lx = Lx / ln, ly = Ly / ln, lz = Lz / ln;
        foreach (var t in Tiles)
        {
            int px0 = Math.Max(0, (int)Math.Ceiling((t.X0 - X0) * scale - 0.5)), px1 = Math.Min(width, (int)Math.Ceiling((t.X1 - X0) * scale - 0.5));
            int py0 = Math.Max(0, (int)Math.Ceiling((t.Y0 - Y0) * scale - 0.5)), py1 = Math.Min(height, (int)Math.Ceiling((t.Y1 - Y0) * scale - 0.5));
            if (px1 <= px0 || py1 <= py0) continue;
            uint c = color(t);
            double cr = (c >> 16) & 255, cg = (c >> 8) & 255, cb = c & 255;
            bool dimmed = dim?.Invoke(t) == true;
            for (int py = py0; py < py1; py++)
            {
                double ly0 = (py + 0.5) / scale + Y0 - t.Y0;
                double ny = -(2 * t.S2y * ly0 + t.S1y);
                int row = py * width;
                for (int px = px0; px < px1; px++)
                {
                    double lx0 = (px + 0.5) / scale + X0 - t.X0;
                    double nx = -(2 * t.S2x * lx0 + t.S1x);
                    double cosv = (nx * lx + ny * ly + lz) / Math.Sqrt(nx * nx + ny * ny + 1);
                    double I = 0.12 + 0.95 * Math.Max(0, cosv);
                    double r = cr * I, g = cg * I, b = cb * I;
                    if (dimmed) { double lum = (r * 0.3 + g * 0.5 + b * 0.2) * 0.25; r = g = b = lum; }
                    pixels[row + px] = 0xFF000000u | ((uint)Math.Min(255, r) << 16) | ((uint)Math.Min(255, g) << 8) | (uint)Math.Min(255, b);
                }
            }
        }
    }
}
