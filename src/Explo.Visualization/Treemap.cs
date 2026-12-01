// Explo, MIT License. See LICENSE.
// Squarified treemap (Bruls, Huizing, van Wijk 2000), the layout WarpTree's classic view is based on
//   (https://github.com/So2K/WarpTree, src/views.cpp). Copyright (c) 2026 So2K, MIT License.

using Explo.StorageEngine;

namespace Explo.Visualization;

public readonly record struct Box(float X, float Y, float W, float H)
{
    public float Right => X + W;
    public float Bottom => Y + H;
    public Box Inset(float l, float t, float r, float b) => new(X + l, Y + t, Math.Max(0, W - l - r), Math.Max(0, H - t - b));
}

/// <summary>Lays out children of a folder in a box, areas proportional to size. Results are cached per (node, box).</summary>
public sealed class Treemap
{
    readonly StorageIndex ix;
    readonly Dictionary<uint, (Box box, (uint id, Box b)[] items)> cache = new();
    int version = -1;

    public Treemap(StorageIndex index) { ix = index; }

    public (uint id, Box b)[] Layout(uint folder, Box box, int maxItems = 400)
    {
        if (version != ix.Version) { cache.Clear(); version = ix.Version; }
        if (cache.TryGetValue(folder, out var hit) && hit.box == box) return hit.items;
        var kids = ix.ChildIds(folder).Where(c => ix.Size[(int)c] > 0).Take(maxItems).ToArray();
        var res = new List<(uint, Box)>(kids.Length);
        double total = 0;
        foreach (var k in kids) total += ix.Size[(int)k];
        if (total > 0 && box.W > 0 && box.H > 0) Squarify(kids, 0, total, box, res);
        var arr = res.ToArray();
        if (cache.Count > 20000) cache.Clear();
        cache[folder] = (box, arr);
        return arr;
    }

    void Squarify(uint[] kids, int start, double total, Box box, List<(uint, Box)> res)
    {
        while (start < kids.Length && box.W > 0 && box.H > 0)
        {
            double area = box.W * (double)box.H, scale = area / total;
            float side = Math.Min(box.W, box.H);
            int end = start; double rowSum = 0, best = double.MaxValue;
            while (end < kids.Length)
            {
                double s = ix.Size[(int)kids[end]] * scale, sum = rowSum + s;
                double minV = double.MaxValue, maxV = 0;
                for (int i = start; i <= end; i++) { double v = ix.Size[(int)kids[i]] * scale; minV = Math.Min(minV, v); maxV = Math.Max(maxV, v); }
                // Worst aspect ratio in the row if this item joins it.
                double worst = Math.Max(side * side * maxV / (sum * sum), sum * sum / (side * side * minV));
                if (worst > best) break;
                best = worst; rowSum = sum; end++;
            }
            float thick = (float)(rowSum / side);
            float pos = 0;
            bool horizontal = box.W >= box.H; // row runs along the short side
            for (int i = start; i < end; i++)
            {
                float len = (float)(ix.Size[(int)kids[i]] * scale / thick);
                var b = horizontal ? new Box(box.X, box.Y + pos, thick, len) : new Box(box.X + pos, box.Y, len, thick);
                res.Add((kids[i], b));
                pos += len;
            }
            box = horizontal ? new Box(box.X + thick, box.Y, box.W - thick, box.H) : new Box(box.X, box.Y + thick, box.W, box.H - thick);
            total -= rowSum / scale;
            start = end;
            if (total <= 0) break;
        }
    }
}
