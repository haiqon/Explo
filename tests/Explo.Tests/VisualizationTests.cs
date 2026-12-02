// Explo, MIT License. See LICENSE.
// The visualization modes: layout invariants of the ported WarpTree algorithms, and every view on a live Stage
// sharing selection, focus and live updates. Every test writes only inside its own temporary folder.
using Explo.FileSystem;
using Explo.Indexer;
using Explo.Platform.Windows;
using Explo.Shell;
using Explo.StorageEngine;
using Explo.UI;
using Explo.Visualization;
using Explo.Workspaces;
using SkiaSharp;
using Xunit;

namespace Explo.Tests;

public sealed class VisualizationTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "explo-vis-" + Guid.NewGuid().ToString("N")[..8]);
    const int W = 1200, H = 800;

    public VisualizationTests()
    {
        Directory.CreateDirectory(dir);
        var rnd = new Random(7);
        foreach (var top in new[] { "alpha", "beta", "gamma" })
        {
            for (int s = 0; s < 4; s++)
            {
                var sub = Path.Combine(dir, top, "sub" + s);
                Directory.CreateDirectory(sub);
                for (int f = 0; f < 6; f++) File.WriteAllBytes(Path.Combine(sub, $"f{f}.{(f % 2 == 0 ? "png" : "txt")}"), new byte[rnd.Next(2_000, 90_000)]);
            }
        }
        File.WriteAllBytes(Path.Combine(dir, "big.bin"), new byte[400_000]);
    }

    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    StorageIndex Index() => new IndexService().ScanAsync(dir, null, default, platformBackends: false).GetAwaiter().GetResult();

    [Fact]
    public void Cushion_treemap_tiles_cover_the_area_without_overlap()
    {
        var ix = Index();
        var tm = new CushionTreemap();
        tm.Build(ix, 0, 0, 0, 800, 500);
        double area = tm.Tiles.Sum(t => (double)(t.X1 - t.X0) * (t.Y1 - t.Y0));
        Assert.InRange(area, 800 * 500 * 0.995, 800 * 500 * 1.005);
        // Every laid-out child lies inside its parent's rectangle.
        for (int i = 0; i < tm.Rects.Count; i++)
            for (int j = i + 1; j < tm.Rects[i].End; j++)
            {
                var p = tm.Rects[i]; var c = tm.Rects[j];
                Assert.True(c.X0 >= p.X0 - 0.01 && c.X1 <= p.X1 + 0.01 && c.Y0 >= p.Y0 - 0.01 && c.Y1 <= p.Y1 + 0.01);
            }
        var big = ix.Find(Path.Combine(dir, "big.bin"))!.Value;
        var r = tm.Rects[tm.Find(big)];
        Assert.Equal(big, tm.Rects[tm.Hit((r.X0 + r.X1) / 2, (r.Y0 + r.Y1) / 2)].Node);
        var px = new uint[800 * 500];
        tm.Render(px, 800, 500, 1, _ => 0x40A0E0);
        Assert.True(px.Count(p => p != 0) > 800 * 500 * 0.99);
    }

    [Fact]
    public void Bubbles_sit_inside_their_parent_and_do_not_overlap()
    {
        var ix = Index();
        var pack = new BubblePack();
        foreach (var node in new uint[] { 0, ix.Find(Path.Combine(dir, "alpha"))!.Value })
        {
            var items = pack.Pack(ix, node);
            Assert.NotEmpty(items);
            foreach (var a in items) Assert.True(Math.Sqrt(a.X * a.X + a.Y * a.Y) + a.R <= 1.0001);
            for (int i = 0; i < items.Length; i++)
                for (int j = i + 1; j < items.Length; j++)
                {
                    double d = Math.Sqrt(Math.Pow(items[i].X - items[j].X, 2) + Math.Pow(items[i].Y - items[j].Y, 2));
                    Assert.True(d >= items[i].R + items[j].R - 1e-4, $"{i} and {j} overlap");
                }
        }
        var f = ix.Find(Path.Combine(dir, "alpha", "sub1", "f3.txt"))!.Value;
        Assert.True(pack.WorldOf(ix, 0, f, out _, out _, out var rr) && rr < 0.2);
    }

    [Fact]
    public void Slices_split_each_folder_by_size_and_zoom_smoothly()
    {
        var ix = Index();
        var g = new SliceGeometry();
        g.Reset(0);
        var alpha = ix.Find(Path.Combine(dir, "alpha"))!.Value;
        Assert.True(g.Slice(ix, alpha, out var f0, out var f1, out var d));
        Assert.Equal(1, d);
        Assert.Equal((double)ix.Size[alpha] / ix.Size[0], f1 - f0, 9);
        double sum = 0;
        foreach (var c in ix.ChildIds(alpha))
        {
            Assert.True(g.Slice(ix, c, out var c0, out var c1, out _));
            Assert.InRange(c0, f0 - 1e-12, f1);
            sum += c1 - c0;
        }
        Assert.Equal(f1 - f0, sum, 9);
        g.ZoomTo(ix, alpha);
        int frames = 0;
        while (g.Animate(1 / 60.0) && frames < 600) frames++;
        Assert.InRange(frames, 5, 599);
        Assert.Equal(f0, g.V0, 9); Assert.Equal(f1, g.V1, 9); Assert.Equal(1, g.Vd, 9);
    }

    [Fact]
    public void Tree_graph_links_every_folder_settles_and_hits_its_nodes()
    {
        var ix = Index();
        var g = new GraphLayout();
        Assert.True(g.Ensure(ix, 0));
        Assert.False(g.Ensure(ix, 0));   // nothing changed: no rebuild
        foreach (var top in new[] { "alpha", "beta", "gamma" })
        {
            int i = g.IndexOf(ix.Find(Path.Combine(dir, top))!.Value);
            Assert.True(i > 0, top);
            Assert.Equal(0, g.Nodes[i].Parent);   // linked to the root
        }
        Assert.All(g.Nodes.Skip(1), n => Assert.InRange(n.Parent, 0, g.Nodes.Count - 1));
        int ticks = 0;
        while (g.Tick() && ticks < 3000) ticks++;
        Assert.True(g.Resting, $"still moving after {ticks} ticks");
        // No two nodes overlap once it rests.
        for (int a = 0; a < g.Nodes.Count; a++)
            for (int b = a + 1; b < g.Nodes.Count; b++)
            {
                var p = g.Nodes[a]; var q = g.Nodes[b];
                float d = MathF.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Y - q.Y) * (p.Y - q.Y));
                Assert.True(d > (p.R + q.R) * 0.8f, $"{ix.Name[p.Id]} and {ix.Name[q.Id]} overlap");
            }
        g.FitAll(1000, 700, true);
        var big = g.Nodes.Skip(1).OrderByDescending(n => n.R).First();
        var (sx, sy) = g.ToScreen(big.X, big.Y, 500, 350);
        Assert.Equal(big.Id, g.Nodes[g.Hit(sx, sy, 500, 350)].Id);
        Assert.True(g.FlyTo(ix, big.Id, 1000, 700));
        // Dragging pins the node where the pointer is and warms the graph up again.
        int bi = g.IndexOf(big.Id);
        g.Drag(bi, 1234, -567);
        g.Tick();
        Assert.Equal(1234, g.Nodes[bi].X, 3); Assert.Equal(-567, g.Nodes[bi].Y, 3);
        g.Release(bi);
        Assert.False(g.Resting);
    }

    [Fact]
    public void City_picks_the_building_under_its_projected_roof()
    {
        var ix = Index();
        var c = new CityLayout();
        c.Build(ix, 0, _ => 0x808080);
        Assert.Contains(c.Boxes, b => (b.Flags & 64) != 0);
        var big = ix.Find(Path.Combine(dir, "big.bin"))!.Value;
        int bi = c.ExactBox(big);
        Assert.True(bi >= 0);
        c.FlyTo(ix, big);
        while (c.Animate(1 / 60.0)) { }
        c.Frame(0, 0, 1000, 700);
        var b = c.Boxes[bi];
        Assert.True(c.Project((b.X0 + b.X1) / 2.0, (b.Y0 + b.Y1) / 2.0, b.Z1, out var sx, out var sy));
        Assert.Equal(bi, c.Pick(sx, sy));
        // Orbiting about a picked pivot keeps that point under the cursor.
        c.SetPivot(sx, sy);
        c.Frame(0, 0, 1000, 700);
        Assert.True(c.Project(c.Tx, c.Ty, c.Tz, out var px, out var py));
        Assert.InRange(px, sx - 1, sx + 1); Assert.InRange(py, sy - 1, sy + 1);
    }

    [Fact]
    public void City_fits_whole_and_stops_when_let_go_at_rest()
    {
        var ix = Index();
        var c = new CityLayout();
        c.Build(ix, 0, _ => 0x808080);
        foreach (var (w, h) in new[] { (1000f, 700f), (500f, 900f) })
        {
            c.Frame(0, 0, w, h);
            c.ResetCamera();
            c.Yaw = c.GYaw; c.Pitch = c.GPitch; c.Dist = c.GDist; c.Tx = c.GTx; c.Ty = c.GTy; c.Tz = c.GTz;
            c.Frame(0, 0, w, h);
            // Every corner of the ground is on screen.
            foreach (var (x, y) in new[] { (0.0, 0.0), (CityLayout.World, 0.0), (0.0, CityLayout.World), (CityLayout.World, CityLayout.World) })
            {
                Assert.True(c.Project(x, y, 0, out var sx, out var sy));
                Assert.InRange(sx, 0, w); Assert.InRange(sy, 0, h);
            }
        }
        // A fling keeps turning; a drag that came to rest before release does not.
        c.Dragging = true;
        c.Orbit(40, 0);
        c.Release();
        Assert.NotEqual(0, c.VelYaw);
        c.Dragging = true;
        c.Orbit(40, 0);
        Thread.Sleep(120);
        c.Release();
        Assert.Equal(0, c.VelYaw);
        Assert.Equal(0, c.VelPitch);
    }

    // ---------- every view on a live Stage ----------

    static IChangeWatcherFactory Watchers() => OperatingSystem.IsWindows() ? new WindowsChangeWatcherFactory() : new DefaultChangeWatcherFactory();

    sealed class Rig : IDisposable
    {
        public readonly Stage Stage;
        readonly SKSurface surface = SKSurface.Create(new SKImageInfo(W, H));
        public Rig(string root)
        {
            Stage = new Stage(new IndexService(), new DefaultShellService(), new WorkspaceState(), new InProcessClipboard(), null, Watchers()) { FixedDt = 1 / 60f };
            Stage.Scan(root);
            Pump(() => Stage.Ready, "scan");
        }
        public void Frame() => Stage.Frame(surface.Canvas, W, H, surface);
        public void Frames(int n) { for (int i = 0; i < n; i++) { Frame(); Thread.Sleep(2); } }
        public void Pump(Func<bool> until, string what, int maxFrames = 1500)
        {
            for (int i = 0; i < maxFrames && !until(); i++) { Frame(); Thread.Sleep(4); }
            Assert.True(until(), what);
        }
        public void Click(float x, float y, int clicks = 1)
        {
            Stage.Push(new In { Kind = InKind.Move, X = x, Y = y }); Frames(2);
            Stage.Push(new In { Kind = InKind.Down, X = x, Y = y, Button = 0, Clicks = clicks });
            Stage.Push(new In { Kind = InKind.Up, X = x, Y = y, Button = 0 });
            Frames(3);
        }
        public void Dispose() { Stage.Dispose(); surface.Dispose(); }
    }

    [Theory]
    [InlineData(ViewMode.Classic)]
    [InlineData(ViewMode.Tiles)]
    [InlineData(ViewMode.Bubbles)]
    [InlineData(ViewMode.Flame)]
    public void Clicking_an_item_selects_it_and_double_clicking_a_folder_focuses_it(ViewMode mode)
    {
        using var rig = new Rig(dir);
        rig.Stage.SetView(mode);
        rig.Frames(60);
        var gamma = Path.Combine(dir, "gamma");
        var r = rig.Stage.DrawnRect(gamma);
        Assert.NotNull(r);
        // Where the folder itself is under the pointer: a bubble's rim, the folder's name on its tiles, a row's start.
        var (x, y) = mode == ViewMode.Bubbles ? (r.Value.MidX, r.Value.Top + r.Value.Height * 0.01f) : mode == ViewMode.Tiles ? (r.Value.Left + 10, r.Value.Top + 11) : (r.Value.Left + 3, r.Value.Top + 3);
        rig.Click(x, y);
        Assert.Equal(gamma, rig.Stage.SelectedPath);
        rig.Click(x, y, clicks: 2);
        rig.Frames(60);
        Assert.Equal(gamma, rig.Stage.FocusPath);
    }

    [Fact]
    public void Every_view_draws_keeps_the_selection_and_follows_live_changes()
    {
        using var rig = new Rig(dir);
        rig.Stage.SelectByName("sub2");
        rig.Frames(3);
        var sel = rig.Stage.SelectedPath;
        Assert.NotNull(sel);
        foreach (var mode in Enum.GetValues<ViewMode>())
        {
            rig.Stage.SetView(mode);
            rig.Frames(30);
            Assert.Equal(mode, rig.Stage.View);
            Assert.Equal(sel, rig.Stage.SelectedPath);
            if (mode is not (ViewMode.Map or ViewMode.City or ViewMode.LTree)) Assert.NotNull(rig.Stage.DrawnRect(sel!));
        }
        // A file made by another program shows up in the tiles.
        rig.Stage.SetView(ViewMode.Tiles);
        rig.Frames(5);
        Assert.Equal(sel, rig.Stage.FocusPath);                 // the tiles open on the selected folder
        rig.Stage.Push(new In { Kind = InKind.Key, Key = Keys.Home });
        rig.Frames(40);
        Assert.Equal(dir, rig.Stage.FocusPath);
        var fresh = Path.Combine(dir, "fresh.bin");
        File.WriteAllBytes(fresh, new byte[2_000_000]);
        rig.Pump(() => rig.Stage.DrawnRect(fresh) != null, "new file drawn in the tiles");
    }
}
