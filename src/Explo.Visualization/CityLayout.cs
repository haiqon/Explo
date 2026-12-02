// Explo, MIT License. See LICENSE.
// Derived from WarpTree (https://github.com/So2K/WarpTree), src/city.cpp and src/city.h (City: Build, ResetCamera,
//   BoxOf, ExactBox, FlyTo, Frame camera, Animate camera part, Ray, HitPoint, SetPivot, Pick, PickRay, Project,
//   PanPx, ZoomAt, Orbit). Copyright (c) 2026 So2K, MIT License.
// WarpTree draws the boxes as GPU instances; Explo projects them on the CPU and paints them back to front.
// WarpTree's bombs and debris are not part of Explo.

using Explo.StorageEngine;

namespace Explo.Visualization;

/// <summary>A box in world units. Flags: 64 = folder terrace.</summary>
public struct CityBox
{
    public float X0, Y0, Z0, X1, Y1, Z1;
    public uint Color;
    public int Flags;
    public uint Node;
}

/// <summary>
/// 3D city: the squarified treemap laid out once in world units, every folder a terrace and every file a building
/// standing on its folder; an orbit camera around a target point.
/// </summary>
public sealed class CityLayout
{
    public const double H = 7.0, World = 4096.0;
    public readonly List<CityBox> Boxes = new();
    public uint Root { get; private set; } = uint.MaxValue;
    public int BuiltVersion { get; private set; } = -1;
    public double BuildMs { get; private set; }
    StorageIndex? builtFor;
    readonly Dictionary<uint, int> nodeIndex = new();

    // Orbit camera: current and goal.
    public double Yaw = -0.78, Pitch = 0.72, Dist = 6500, Tx = 2048, Ty = 2048, Tz;
    public double GYaw = -0.78, GPitch = 0.72, GDist = 6500, GTx = 2048, GTy = 2048, GTz;
    public double VelYaw, VelPitch;
    public bool Dragging;
    long lastOrbitMs;

    // Camera basis for the current frame.
    double ex, ey, ez, fx, fy, fz, rx, ry, rz, ux, uy, uz, tanH, aspect;
    float vl, vt, vw, vh;
    public const double Fov = Math.PI / 4;
    public double Near => Math.Max(0.5, Dist * 0.004);

    public bool IsCurrent(StorageIndex index, uint root) => builtFor == index && Root == root && BuiltVersion == index.Version;

    public void Build(StorageIndex index, uint root, Func<TmTile, uint> tileColor)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        builtFor = index; Root = root; BuiltVersion = index.Version;
        Boxes.Clear(); nodeIndex.Clear();
        var tm = new CushionTreemap();
        tm.Build(index, root, 0, 0, (float)World, (float)World);
        // Folders that were subdivided become terraces.
        for (int i = 0; i < tm.Rects.Count; i++)
        {
            var rc = tm.Rects[i];
            if (rc.End <= i + 1) continue;           // laid out as a leaf: the leaf pass draws it
            if (!index.IsDir(rc.Node)) continue;
            double w = rc.X1 - rc.X0, h = rc.Y1 - rc.Y0;
            double g = Math.Min(3.0, 0.012 * Math.Min(w, h));
            Boxes.Add(new CityBox
            {
                X0 = (float)(rc.X0 + g), Y0 = (float)(rc.Y0 + g), X1 = (float)(rc.X1 - g), Y1 = (float)(rc.Y1 - g),
                Z0 = (float)(rc.Depth * H), Z1 = (float)((rc.Depth + 1) * H),
                Color = Colors.Hsl(0.60, 0.16, Math.Min(0.42, 0.16 + 0.028 * rc.Depth)),
                Flags = 64, Node = rc.Node,
            });
        }
        // Files, and folders too small to open, become buildings on their terrace.
        foreach (var t in tm.Tiles)
        {
            double w = t.X1 - t.X0, h = t.Y1 - t.Y0;
            if (w <= 0.05 || h <= 0.05) continue;
            double g = Math.Min(1.0, 0.08 * Math.Min(w, h));
            double baseZ = t.Depth * H;
            bool dir = index.IsDir(t.Node);
            double hgt = dir ? H * 0.8 : H * 0.6 + 0.55 * Math.Sqrt(w * h);
            Boxes.Add(new CityBox
            {
                X0 = (float)(t.X0 + g), Y0 = (float)(t.Y0 + g), X1 = (float)(t.X1 - g), Y1 = (float)(t.Y1 - g),
                Z0 = (float)baseZ, Z1 = (float)(baseZ + Math.Min(hgt, 1400.0)),
                Color = tileColor(t), Flags = 0, Node = t.Node,
            });
        }
        for (int i = 0; i < Boxes.Count; i++) nodeIndex[Boxes[i].Node] = i;   // a building wins over its terrace
        BuildMs = sw.Elapsed.TotalMilliseconds;
    }

    /// <summary>
    /// The whole city in view: the camera far enough that the ground's bounding sphere (and the tallest towers) fits
    /// the narrower side of the view at the 45° field of view.
    /// </summary>
    public void ResetCamera()
    {
        GYaw = -0.78; GPitch = 0.72; GTx = World / 2; GTy = World / 2; GTz = 0;
        double r = World * 0.5 * Math.Sqrt(2) * 1.04;
        double half = Math.Tan(Fov / 2) * Math.Min(1.0, aspect > 0 ? aspect : 1.0);
        GDist = r / Math.Sin(Math.Atan(half));
        VelYaw = VelPitch = 0;
    }

    public int ExactBox(uint node) => nodeIndex.TryGetValue(node, out var i) ? i : -1;

    public int BoxOf(StorageIndex index, uint node)
    {
        for (uint c = node; c != StorageIndex.NoParent; c = index.Parent[c])
        {
            if (nodeIndex.TryGetValue(c, out var i)) return i;
            if (c == Root || c == 0) break;
        }
        return -1;
    }

    public void FlyTo(StorageIndex index, uint node)
    {
        int bi = BoxOf(index, node);
        if (bi < 0 || node == Root) { ResetCamera(); return; }
        var b = Boxes[bi];
        GTx = (b.X0 + b.X1) / 2.0; GTy = (b.Y0 + b.Y1) / 2.0; GTz = b.Z1;
        double size = Math.Max(Math.Max((double)b.X1 - b.X0, (double)b.Y1 - b.Y0), ((double)b.Z1 - b.Z0) * 0.8);
        GDist = Math.Clamp(size * 2.4 + 30, 25.0, 9000.0);
    }

    /// <summary>Sets the camera basis for a view rectangle. Left-handed look-at with +Z up, 45° vertical field of view.</summary>
    public void Frame(float left, float top, float width, float height)
    {
        vl = left; vt = top; vw = Math.Max(1, width); vh = Math.Max(1, height);
        double cp = Math.Cos(Pitch), sp = Math.Sin(Pitch);
        ex = Tx + Dist * cp * Math.Cos(Yaw); ey = Ty + Dist * cp * Math.Sin(Yaw); ez = Tz + Dist * sp;
        fx = Tx - ex; fy = Ty - ey; fz = Tz - ez;
        double l = Math.Sqrt(fx * fx + fy * fy + fz * fz); fx /= l; fy /= l; fz /= l;
        // right = up × forward (left-handed), up' = forward × right
        rx = -fy; ry = fx; rz = 0;
        l = Math.Sqrt(rx * rx + ry * ry + rz * rz); if (l < 1e-12) { rx = 1; ry = 0; rz = 0; l = 1; }
        rx /= l; ry /= l; rz /= l;
        ux = fy * rz - fz * ry; uy = fz * rx - fx * rz; uz = fx * ry - fy * rx;
        tanH = Math.Tan(Fov / 2); aspect = vw / vh;
    }

    public (double x, double y, double z) Eye => (ex, ey, ez);

    /// <summary>Camera-space depth of a world point (distance along the view direction).</summary>
    public double Depth(double x, double y, double z) => (x - ex) * fx + (y - ey) * fy + (z - ez) * fz;

    /// <summary>Projects a world point to the screen; false behind the near plane.</summary>
    public bool Project(double x, double y, double z, out float sx, out float sy)
    {
        double dx = x - ex, dy = y - ey, dz = z - ez;
        double cz = dx * fx + dy * fy + dz * fz;
        sx = sy = 0;
        if (cz <= Near) return false;
        double cx = dx * rx + dy * ry + dz * rz, cy = dx * ux + dy * uy + dz * uz;
        double nx = cx / (cz * tanH * aspect), ny = cy / (cz * tanH);
        sx = (float)(vl + (nx * 0.5 + 0.5) * vw);
        sy = (float)(vt + (0.5 - ny * 0.5) * vh);
        return true;
    }

    void Ray(float x, float y, out double ox, out double oy, out double oz, out double dx, out double dy, out double dz)
    {
        double nx = (x - vl) / vw * 2 - 1, ny = 1 - (y - vt) / vh * 2;
        dx = fx + rx * nx * tanH * aspect + ux * ny * tanH;
        dy = fy + ry * nx * tanH * aspect + uy * ny * tanH;
        dz = fz + rz * nx * tanH * aspect + uz * ny * tanH;
        double l = Math.Sqrt(dx * dx + dy * dy + dz * dz); dx /= l; dy /= l; dz /= l;
        ox = ex; oy = ey; oz = ez;
    }

    int PickRay(double ox, double oy, double oz, double dx, double dy, double dz, out double tOut)
    {
        double ix = 1 / (Math.Abs(dx) > 1e-12 ? dx : 1e-12), iy = 1 / (Math.Abs(dy) > 1e-12 ? dy : 1e-12), iz = 1 / (Math.Abs(dz) > 1e-12 ? dz : 1e-12);
        double best = 1e300; int bi = -1;
        for (int i = 0; i < Boxes.Count; i++)
        {
            var b = Boxes[i];
            double t1 = (b.X0 - ox) * ix, t2 = (b.X1 - ox) * ix;
            double tmin = Math.Min(t1, t2), tmax = Math.Max(t1, t2);
            t1 = (b.Y0 - oy) * iy; t2 = (b.Y1 - oy) * iy;
            tmin = Math.Max(tmin, Math.Min(t1, t2)); tmax = Math.Min(tmax, Math.Max(t1, t2));
            if (tmax < tmin) continue;
            t1 = (b.Z0 - oz) * iz; t2 = (b.Z1 - oz) * iz;
            tmin = Math.Max(tmin, Math.Min(t1, t2)); tmax = Math.Min(tmax, Math.Max(t1, t2));
            if (tmax < tmin || tmax < 0) continue;
            double t = Math.Max(0.0, tmin);
            // Terraces under a building lose ties to the building on top of them.
            if (t < best - 1e-6 || (Math.Abs(t - best) <= 1e-6 && (b.Flags & 64) == 0)) { best = t; bi = i; }
        }
        tOut = best;
        return bi;
    }

    bool InView(float x, float y) => x >= vl && x < vl + vw && y >= vt && y < vt + vh;

    /// <summary>The box under a screen point, or -1.</summary>
    public int Pick(float x, float y)
    {
        if (Boxes.Count == 0 || !InView(x, y)) return -1;
        Ray(x, y, out var ox, out var oy, out var oz, out var dx, out var dy, out var dz);
        return PickRay(ox, oy, oz, dx, dy, dz, out _);
    }

    public bool HitPoint(float x, float y, out double px, out double py, out double pz)
    {
        px = py = pz = 0;
        if (Boxes.Count == 0 || !InView(x, y)) return false;
        Ray(x, y, out var ox, out var oy, out var oz, out var dx, out var dy, out var dz);
        double t;
        if (PickRay(ox, oy, oz, dx, dy, dz, out t) < 0)
        {
            if (dz >= -1e-6) return false;
            t = -oz / dz;                                // the ground plane
        }
        px = ox + dx * t; py = oy + dy * t; pz = oz + dz * t;
        return true;
    }

    /// <summary>Orbits around the point under the cursor from now on, without a jump.</summary>
    public void SetPivot(float x, float y)
    {
        if (!HitPoint(x, y, out var px, out var py, out var pz)) return;
        double dx = ex - px, dy = ey - py, dz = ez - pz;
        double dd = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        if (dd < 1) return;
        double pt = Math.Asin(Math.Clamp(dz / dd, -1.0, 1.0));
        if (pt < 0.06 || pt > 1.53) return;
        Tx = GTx = px; Ty = GTy = py; Tz = GTz = pz;
        Dist = GDist = dd;
        Yaw = GYaw = Math.Atan2(dy, dx);
        Pitch = GPitch = pt;
    }

    public void Orbit(float dx, float dy, double dtEv = 1 / 60.0)
    {
        lastOrbitMs = Environment.TickCount64;
        double ky = -dx * 0.0055, kp = dy * 0.0045;
        GYaw += ky; GPitch = Math.Clamp(GPitch + kp, 0.06, 1.53);
        Yaw = GYaw; Pitch = GPitch;                     // direct while dragging: no lag under the hand
        double inv = 1.0 / Math.Clamp(dtEv, 1 / 500.0, 1 / 20.0);
        VelYaw = Math.Clamp(VelYaw * 0.6 + ky * inv * 0.4, -5, 5); VelPitch = Math.Clamp(VelPitch * 0.6 + kp * inv * 0.4, -3, 3);
    }

    /// <summary>
    /// The orbit drag ended. The city keeps turning only when it was flung: if the pointer had come to rest before
    /// the button went up, it stays where it was let go.
    /// </summary>
    public void Release()
    {
        Dragging = false;
        if (Environment.TickCount64 - lastOrbitMs > 60) VelYaw = VelPitch = 0;
    }

    public void PanPx(float dx, float dy)
    {
        double scale = 2 * Dist * Math.Tan(Fov / 2) / Math.Max(1.0, vh);
        double gx = -Math.Cos(GYaw), gy = -Math.Sin(GYaw);   // camera forward on the ground
        double qx = -gy, qy = gx;                              // right
        GTx -= (qx * dx - gx * dy) * scale; GTy -= (qy * dx - gy * dy) * scale;
        Tx = GTx; Ty = GTy;
    }

    public void ZoomAt(double factor, float x, float y)
    {
        double nd = Math.Clamp(GDist * factor, 6.0, 20000.0);
        double f = nd / GDist;
        if (HitPoint(x, y, out var px, out var py, out var pz))
        {
            // Scaling the whole camera about the hit point keeps that point under the cursor.
            GTx = px + (GTx - px) * f; GTy = py + (GTy - py) * f; GTz = pz + (GTz - pz) * f;
        }
        GDist = nd;
    }

    public bool Animate(double dt)
    {
        bool input = false;
        if (!Dragging && (Math.Abs(VelYaw) > 1e-4 || Math.Abs(VelPitch) > 1e-4))
        {
            GYaw += VelYaw * dt; GPitch = Math.Clamp(GPitch + VelPitch * dt, 0.06, 1.53);
            double damp = Math.Exp(-dt * 3.5);
            VelYaw *= damp; VelPitch *= damp;
            if (Math.Abs(VelYaw) < 0.002) VelYaw = 0;
            if (Math.Abs(VelPitch) < 0.002) VelPitch = 0;
            input = true;
        }
        double k = 1 - Math.Exp(-dt * 9.0);
        static double Ang(double a, double b) => Math.IEEERemainder(b - a, 2 * Math.PI);
        Yaw += Ang(Yaw, GYaw) * k; Pitch += (GPitch - Pitch) * k;
        Dist = Math.Exp(Math.Log(Dist) + (Math.Log(GDist) - Math.Log(Dist)) * k);
        Tx += (GTx - Tx) * k; Ty += (GTy - Ty) * k; Tz += (GTz - Tz) * k;
        bool moving = Math.Abs(Ang(Yaw, GYaw)) > 1e-4 || Math.Abs(GPitch - Pitch) > 1e-4 || Math.Abs(Math.Log(GDist / Dist)) > 1e-3 ||
                      Math.Abs(GTx - Tx) + Math.Abs(GTy - Ty) + Math.Abs(GTz - Tz) > Dist * 1e-4;
        if (!moving) { Yaw = GYaw; Pitch = GPitch; Dist = GDist; Tx = GTx; Ty = GTy; Tz = GTz; }
        return moving || input;
    }
}
