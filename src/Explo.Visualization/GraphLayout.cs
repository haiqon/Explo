// Explo, MIT License. See LICENSE.
// The Tree view as a graph of links, in the manner of a note graph: every folder and the biggest files are nodes,
// each joined to its parent, and a force simulation (springs along the links, charge between all nodes by a
// Barnes-Hut quadtree, a pull to the centre) lets the tree find its own shape. The forces follow the usual
// velocity-Verlet scheme of force-directed layouts (a cooling "alpha", velocity decay); written for Explo.

using Explo.StorageEngine;

namespace Explo.Visualization;

public sealed class GraphLayout
{
    /// <summary>One node. Parent is an index into <see cref="Nodes"/> (-1 for the root). X, Y in world units.</summary>
    public struct GNode
    {
        public uint Id; public int Parent; public int Branch; public int Depth; public int Kids;
        public float X, Y, VX, VY, R; public bool Dir, Pinned;
    }

    public readonly List<GNode> Nodes = new();
    readonly Dictionary<uint, int> indexOf = new();
    public uint Root { get; private set; } = uint.MaxValue;
    StorageIndex? built;
    int builtVersion = -1;

    /// <summary>Heat of the simulation: 1 after a build, cools towards <see cref="AlphaTarget"/>; below 0.004 it rests.</summary>
    public float Alpha;
    public float AlphaTarget;
    public bool Resting => Alpha < 0.004f && AlphaTarget == 0;

    public double CamX, CamY, CamS = 1, TX, TY, TS = 1;
    public bool Fitted;

    public const int DefaultLimit = 1800;

    public int IndexOf(uint id) => indexOf.TryGetValue(id, out var i) ? i : -1;

    public void Reset() { Root = uint.MaxValue; built = null; builtVersion = -1; Nodes.Clear(); indexOf.Clear(); Fitted = false; }

    /// <summary>
    /// The graph for a folder: the root, then the biggest items in order of size (a folder before anything in it),
    /// up to <paramref name="limit"/> nodes. Nodes that were there before keep their place and speed, so a rescan or
    /// a change on disk makes the graph move, not jump. True when it was (re)built.
    /// </summary>
    public bool Ensure(StorageIndex ix, uint root, int limit = DefaultLimit)
    {
        if (ReferenceEquals(ix, built) && ix.Version == builtVersion && root == Root) return false;
        var old = new Dictionary<uint, GNode>();
        if (ReferenceEquals(ix, built) && root == Root) foreach (var n in Nodes) old[n.Id] = n;
        bool fresh = old.Count == 0;
        built = ix; builtVersion = ix.Version; Root = root;
        Nodes.Clear(); indexOf.Clear();
        if (!ix.IsAlive(root)) return true;

        double total = Math.Max(1.0, ix.Size[root]);
        var queue = new PriorityQueue<(uint id, int parent), long>();
        queue.Enqueue((root, -1), 0);
        while (queue.Count > 0 && Nodes.Count < limit)
        {
            var (id, parent) = queue.Dequeue();
            if (!ix.IsAlive(id)) continue;
            bool dir = ix.IsDir(id);
            var p = parent >= 0 ? Nodes[parent] : default;
            var n = new GNode
            {
                Id = id, Parent = parent, Dir = dir,
                Depth = parent < 0 ? 0 : p.Depth + 1,
                Branch = parent < 0 ? -1 : p.Depth == 0 ? Nodes.Count : p.Branch,
                // Area follows size, with a floor so small folders stay visible as hubs.
                R = (float)(parent < 0 ? 22 : (dir ? 5 : 2.4) + 48 * Math.Sqrt(ix.Size[id] / total)),
            };
            int me = Nodes.Count;
            Nodes.Add(n);
            indexOf[id] = me;
            if (parent >= 0) { var pp = Nodes[parent]; pp.Kids++; Nodes[parent] = pp; }
            if (!dir) continue;
            int taken = 0;
            foreach (var c in ix.ChildIds(id))
            {
                if (!ix.IsAlive(c) || ix.Size[c] == 0 && !ix.IsDir(c)) continue;
                queue.Enqueue((c, me), -(long)ix.Size[c]);
                if (++taken >= 400) break;   // children come largest first; a folder of 100,000 files offers its biggest
            }
        }
        // Branch numbers: the rank of the top-level folder (0 = biggest).
        var rank = new Dictionary<int, int>();
        for (int i = 0; i < Nodes.Count; i++) if (Nodes[i].Depth == 1) rank[i] = rank.Count;
        for (int i = 0; i < Nodes.Count; i++)
        {
            var n = Nodes[i];
            n.Branch = n.Branch >= 0 && rank.TryGetValue(n.Branch, out var r) ? r : -1;
            Nodes[i] = n;
        }
        Seed(old);
        Alpha = fresh ? 1 : Math.Max(Alpha, 0.3f);
        if (fresh)
        {
            // Most of the settling happens before the first frame; the last of it plays as motion.
            for (int t = 0; t < 140; t++) Tick();
            Fitted = false;
        }
        return true;
    }

    /// <summary>Starting places: kept for nodes seen before; new ones fan out from their parent, away from its parent.</summary>
    void Seed(Dictionary<uint, GNode> old)
    {
        var fan = new int[Nodes.Count];
        for (int i = 0; i < Nodes.Count; i++)
        {
            var n = Nodes[i];
            if (old.TryGetValue(n.Id, out var o)) { n.X = o.X; n.Y = o.Y; n.VX = o.VX; n.VY = o.VY; Nodes[i] = n; continue; }
            if (n.Parent < 0) { n.X = 0; n.Y = 0; Nodes[i] = n; continue; }
            var p = Nodes[n.Parent];
            double away = p.Parent < 0 ? 0 : Math.Atan2(p.Y - Nodes[p.Parent].Y, p.X - Nodes[p.Parent].X);
            int k = fan[n.Parent]++, count = Math.Max(1, p.Kids);
            double spread = p.Parent < 0 ? Math.PI * 2 : Math.PI * 0.9;
            double a = p.Parent < 0 ? k * spread / count : away + (k + 0.5 - count / 2.0) * spread / count;
            // A little deterministic jitter keeps nodes from sitting exactly on a line.
            a += ((n.Id * 2654435761u) >> 24) / 255.0 * 0.12 - 0.06;
            double d = p.R + n.R + 20 + 2 * Math.Sqrt(count);
            n.X = (float)(p.X + Math.Cos(a) * d); n.Y = (float)(p.Y + Math.Sin(a) * d);
            Nodes[i] = n;
        }
    }

    // ---------- simulation ----------

    // Quadtree over the nodes, rebuilt every tick: cells hold their total charge and its centre.
    struct Cell { public float X0, Y0, Size, Cx, Cy, Q; public int Child, Node, Count; }
    readonly List<Cell> cells = new();

    static float Charge(in GNode n) => n.Dir ? -(60f + n.R * n.R * 1.1f) : -(5f + n.R * n.R * 0.5f);

    /// <summary>One step of the simulation. True while it is still moving.</summary>
    public bool Tick()
    {
        int count = Nodes.Count;
        if (count == 0) return false;
        Alpha += (AlphaTarget - Alpha) * 0.0228f;
        if (Resting) { Alpha = 0; return false; }
        var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(Nodes);

        // Links: springs from each node to its parent, rest length from both radii and the parent's crowd.
        for (int i = 0; i < count; i++)
        {
            ref var n = ref span[i];
            if (n.Parent < 0) continue;
            ref var p = ref span[n.Parent];
            float dx = n.X + n.VX - p.X - p.VX, dy = n.Y + n.VY - p.Y - p.VY;
            float l = MathF.Sqrt(dx * dx + dy * dy) + 1e-6f;
            // Files sit close round their folder; sub-folders reach further out.
            float rest = p.R + n.R + (n.Dir ? 26 : 5) + (n.Dir ? 2.4f : 1.1f) * MathF.Sqrt(p.Kids);
            float k = (l - rest) / l * Alpha * 0.55f;
            dx *= k; dy *= k;
            // The lighter end moves more (a hub with many links holds its place).
            float bias = (float)(p.Kids + 1) / (p.Kids + 2 + n.Kids);
            n.VX -= dx * bias; n.VY -= dy * bias;
            p.VX += dx * (1 - bias); p.VY += dy * (1 - bias);
        }

        // Charge: every node pushes every other away, far groups as one (Barnes-Hut, theta 0.9).
        BuildTree(span);
        for (int i = 0; i < count; i++)
        {
            ref var n = ref span[i];
            float fx = 0, fy = 0;
            Repel(0, n.X, n.Y, i, ref fx, ref fy, span);
            n.VX += fx * Alpha; n.VY += fy * Alpha;
            // Overlap: nodes closer than their radii also bump apart (strongly, so big folders never cover others).
        }
        Collide(span);

        // A gentle pull to the middle keeps separate branches from drifting off.
        for (int i = 0; i < count; i++)
        {
            ref var n = ref span[i];
            n.VX -= n.X * 0.012f * Alpha; n.VY -= n.Y * 0.012f * Alpha;
            if (n.Pinned) { n.VX = n.VY = 0; continue; }
            n.VX *= 0.58f; n.VY *= 0.58f;
            n.X += n.VX; n.Y += n.VY;
        }
        if (span.Length > 0 && !span[0].Pinned) { float ox = span[0].X, oy = span[0].Y; for (int i = 0; i < count; i++) if (!span[i].Pinned) { span[i].X -= ox; span[i].Y -= oy; } }
        return true;
    }

    void BuildTree(Span<GNode> span)
    {
        cells.Clear();
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        foreach (ref var n in span) { x0 = MathF.Min(x0, n.X); y0 = MathF.Min(y0, n.Y); x1 = MathF.Max(x1, n.X); y1 = MathF.Max(y1, n.Y); }
        float size = MathF.Max(x1 - x0, y1 - y0) + 1;
        cells.Add(new Cell { X0 = x0, Y0 = y0, Size = size, Child = -1, Node = -1 });
        for (int i = 0; i < span.Length; i++) Insert(0, i, span, 0);
        Sum(0, span);
    }

    void Insert(int c, int i, Span<GNode> span, int depth)
    {
        var cell = cells[c];
        if (cell.Child < 0 && cell.Node < 0 && cell.Count == 0) { cell.Node = i; cell.Count = 1; cells[c] = cell; return; }
        if (cell.Child < 0)
        {
            // A leaf with one node: split it, unless the nodes sit on the same spot (or the tree is too deep).
            if (depth > 24) { cell.Count++; cells[c] = cell; return; }
            int first = cells.Count;
            float h = cell.Size / 2;
            for (int q = 0; q < 4; q++)
                cells.Add(new Cell { X0 = cell.X0 + (q & 1) * h, Y0 = cell.Y0 + (q >> 1) * h, Size = h, Child = -1, Node = -1 });
            int old = cell.Node;
            cell.Child = first; cell.Node = -1; cell.Count = 0; cells[c] = cell;
            if (old >= 0) Insert(Quad(c, span[old]), old, span, depth + 1);
        }
        cell = cells[c];
        Insert(Quad(c, span[i]), i, span, depth + 1);
    }

    int Quad(int c, in GNode n)
    {
        var cell = cells[c];
        float h = cell.Size / 2;
        int q = (n.X >= cell.X0 + h ? 1 : 0) | (n.Y >= cell.Y0 + h ? 2 : 0);
        return cell.Child + q;
    }

    void Sum(int c, Span<GNode> span)
    {
        var cell = cells[c];
        if (cell.Child < 0)
        {
            if (cell.Node >= 0) { ref var n = ref span[cell.Node]; float q = Charge(n) * Math.Max(1, cell.Count); cell.Q = q; cell.Cx = n.X; cell.Cy = n.Y; }
            cells[c] = cell;
            return;
        }
        float tq = 0, sx = 0, sy = 0;
        for (int k = 0; k < 4; k++)
        {
            Sum(cell.Child + k, span);
            var ch = cells[cell.Child + k];
            if (ch.Q == 0) continue;
            tq += ch.Q; sx += ch.Cx * ch.Q; sy += ch.Cy * ch.Q;
        }
        cell.Q = tq;
        if (tq != 0) { cell.Cx = sx / tq; cell.Cy = sy / tq; }
        cells[c] = cell;
    }

    void Repel(int c, float x, float y, int self, ref float fx, ref float fy, Span<GNode> span)
    {
        var cell = cells[c];
        if (cell.Q == 0) return;
        float dx = cell.Cx - x, dy = cell.Cy - y, l2 = dx * dx + dy * dy;
        if (cell.Child >= 0 && cell.Size * cell.Size / 0.81f >= l2)
        {
            for (int k = 0; k < 4; k++) Repel(cell.Child + k, x, y, self, ref fx, ref fy, span);
            return;
        }
        if (cell.Child < 0 && cell.Node == self) return;
        if (l2 < 1) l2 = 1;
        // Beyond a distance charge fades: far clusters don't push the whole graph apart.
        if (l2 > 4.0e6f) return;
        fx += dx * cell.Q / l2; fy += dy * cell.Q / l2;
    }

    void Collide(Span<GNode> span)
    {
        // A coarse grid: only nodes in neighbouring cells can touch.
        float cellSize = 0;
        foreach (ref var n in span) cellSize = MathF.Max(cellSize, n.R);
        cellSize = cellSize * 2 + 8;
        var grid = new Dictionary<long, List<int>>();
        for (int i = 0; i < span.Length; i++)
        {
            long key = ((long)MathF.Floor(span[i].X / cellSize) << 32) ^ (uint)(int)MathF.Floor(span[i].Y / cellSize);
            if (!grid.TryGetValue(key, out var l)) grid[key] = l = new List<int>(4);
            l.Add(i);
        }
        for (int i = 0; i < span.Length; i++)
        {
            ref var a = ref span[i];
            int gx = (int)MathF.Floor(a.X / cellSize), gy = (int)MathF.Floor(a.Y / cellSize);
            for (int ox = -1; ox <= 1; ox++)
            for (int oy = -1; oy <= 1; oy++)
            {
                if (!grid.TryGetValue(((long)(gx + ox) << 32) ^ (uint)(gy + oy), out var l)) continue;
                foreach (int j in l)
                {
                    if (j <= i) continue;
                    ref var b = ref span[j];
                    float dx = b.X - a.X, dy = b.Y - a.Y, min = a.R + b.R + 3;
                    float d2 = dx * dx + dy * dy;
                    if (d2 >= min * min) continue;
                    float d = MathF.Sqrt(d2) + 1e-4f, push = (min - d) / d * 0.5f * 0.7f;
                    float wa = b.R * b.R / (a.R * a.R + b.R * b.R);
                    a.VX -= dx * push * wa; a.VY -= dy * push * wa;
                    b.VX += dx * push * (1 - wa); b.VY += dy * push * (1 - wa);
                }
            }
        }
    }

    // ---------- interaction ----------

    /// <summary>Holds a node at a world point (dragging); the graph stays warm around it.</summary>
    public void Drag(int i, double wx, double wy)
    {
        if (i < 0 || i >= Nodes.Count) return;
        var n = Nodes[i]; n.Pinned = true; n.X = (float)wx; n.Y = (float)wy; n.VX = n.VY = 0; Nodes[i] = n;
        AlphaTarget = 0.25f; if (Alpha < 0.25f) Alpha = 0.25f;
    }

    public void Release(int i)
    {
        if (i >= 0 && i < Nodes.Count) { var n = Nodes[i]; n.Pinned = false; Nodes[i] = n; }
        AlphaTarget = 0;
    }

    // ---------- camera ----------

    public void FitAll(float w, float h, bool instant)
    {
        if (Nodes.Count == 0) { TX = TY = 0; TS = 1; }
        else
        {
            float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
            foreach (var n in Nodes) { x0 = MathF.Min(x0, n.X - n.R); y0 = MathF.Min(y0, n.Y - n.R); x1 = MathF.Max(x1, n.X + n.R); y1 = MathF.Max(y1, n.Y + n.R); }
            TX = (x0 + x1) / 2; TY = (y0 + y1) / 2;
            TS = Math.Clamp(Math.Min(w / Math.Max(1, x1 - x0), h / Math.Max(1, y1 - y0)) * 0.9, 0.02, 40);
        }
        if (instant) { CamX = TX; CamY = TY; CamS = TS; }
        Fitted = true;
    }

    /// <summary>Centres a node (or its nearest ancestor in the graph) with its neighbourhood in view.</summary>
    public bool FlyTo(StorageIndex ix, uint id, float w, float h)
    {
        int i = IndexOf(id);
        for (uint a = id; i < 0 && a != StorageIndex.NoParent && ix.IsAlive(a) && a != Root; ) { a = ix.Parent[a]; i = IndexOf(a); }
        if (i < 0) return false;
        var n = Nodes[i];
        float reach = n.R * 2 + 40;
        foreach (var m in Nodes) if (m.Parent == i) reach = MathF.Max(reach, MathF.Sqrt((m.X - n.X) * (m.X - n.X) + (m.Y - n.Y) * (m.Y - n.Y)) + m.R);
        TX = n.X; TY = n.Y;
        TS = Math.Clamp(Math.Min(w, h) * 0.42 / reach, 0.02, 40);
        return true;
    }

    public void ZoomAt(double f, float px, float py, float w, float h)
    {
        double ccx = w / 2.0, ccy = h / 2.0;
        double wx = (px - ccx) / TS + TX, wy = (py - ccy) / TS + TY;
        double ns = Math.Clamp(TS * f, 0.01, 60);
        TX = wx - (px - ccx) / ns; TY = wy - (py - ccy) / ns; TS = ns;
    }

    public void Pan(float dx, float dy) { CamX -= dx / CamS; CamY -= dy / CamS; TX = CamX; TY = CamY; }

    /// <summary>Eases the camera; true while it moves.</summary>
    public bool Animate(double dt)
    {
        double k = 1 - Math.Exp(-dt * 10.0);
        CamS = Math.Exp(Math.Log(CamS) + (Math.Log(TS) - Math.Log(CamS)) * k);
        CamX += (TX - CamX) * k; CamY += (TY - CamY) * k;
        bool moving = Math.Abs(Math.Log(TS / CamS)) > 1e-3 || Math.Abs(TX - CamX) * CamS > 0.3 || Math.Abs(TY - CamY) * CamS > 0.3;
        if (!moving) { CamS = TS; CamX = TX; CamY = TY; }
        return moving;
    }

    public (float X, float Y) ToScreen(float x, float y, float cx, float cy) => ((float)((x - CamX) * CamS + cx), (float)((y - CamY) * CamS + cy));
    public (double X, double Y) ToWorld(float sx, float sy, float cx, float cy) => ((sx - cx) / CamS + CamX, (sy - cy) / CamS + CamY);

    /// <summary>The node under a screen point (smallest first when they overlap), or -1.</summary>
    public int Hit(float sx, float sy, float cx, float cy)
    {
        var (wx, wy) = ToWorld(sx, sy, cx, cy);
        int best = -1; float br = float.MaxValue;
        float slack = (float)(4 / CamS);
        for (int i = 0; i < Nodes.Count; i++)
        {
            var n = Nodes[i];
            float dx = (float)(wx - n.X), dy = (float)(wy - n.Y), r = n.R + slack;
            if (dx * dx + dy * dy <= r * r && n.R < br) { best = i; br = n.R; }
        }
        return best;
    }
}
