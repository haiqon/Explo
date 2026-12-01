// Explo, MIT License. See LICENSE.
using Explo.Analytics;
using Explo.Animation;
using Explo.Indexer;
using Explo.Platform.Windows;
using Explo.Search;
using Explo.StorageEngine;
using Explo.Visualization;
using Xunit;

namespace Explo.Tests;

/// <summary>A small fixture tree in a temp folder: known sizes, nesting and names.</summary>
public sealed class Fixture : IDisposable
{
    public readonly string Root = Path.Combine(Path.GetTempPath(), "explo-tests-" + Guid.NewGuid().ToString("N"));
    public const long Total = 1000 + 2500 + 300 + 4096 + 10;

    public Fixture()
    {
        void F(string rel, int size) { var p = Path.Combine(Root, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllBytes(p, new byte[size]); }
        F("a.txt", 1000);
        F("docs/report.pdf", 2500);
        F("docs/notes.md", 300);
        F("src/deep/inner/Canvas.cs", 4096);
        F("src/readme.txt", 10);
        Directory.CreateDirectory(Path.Combine(Root, "empty"));
    }

    public void Dispose() { try { Directory.Delete(Root, true); } catch (IOException) { } }
}

public class StorageTests : IClassFixture<Fixture>
{
    readonly Fixture fx;
    public StorageTests(Fixture fx) { this.fx = fx; }

    static void AssertConsistent(StorageIndex ix)
    {
        Assert.Equal(StorageIndex.NoParent, ix.Parent[0]);
        for (uint i = 0; i < ix.Count; i++)
        {
            if (!ix.IsDir(i)) continue;
            ulong sum = 0;
            foreach (var c in ix.ChildIds(i)) { Assert.Equal(i, ix.Parent[c]); sum += ix.Size[c]; }
            Assert.Equal(ix.Size[i], sum);
        }
    }

    [Fact]
    public void ManagedWalk_counts_sizes_and_structure()
    {
        var ix = new ManagedWalkScanner().Scan(fx.Root, null, default);
        Assert.Equal((ulong)Fixture.Total, ix.Size[0]);
        Assert.Equal(5, ix.FileCount);
        AssertConsistent(ix);
        // Children are sorted by size, largest first.
        var kids = ix.ChildIds(0).Select(c => ix.Size[c]).ToArray();
        Assert.Equal(kids.OrderByDescending(s => s), kids);
    }

    [Fact]
    public void Native_engine_matches_managed_walk()
    {
        if (!OperatingSystem.IsWindows() || !NativeScanBackend.Available) return; // native engine is optional
        var native = new NativeScanBackend().Scan(fx.Root, null, default);
        var managed = new ManagedWalkScanner().Scan(fx.Root, null, default);
        Assert.Equal(managed.Size[0], native.Size[0]);
        Assert.Equal(managed.FileCount, native.FileCount);
        Assert.Equal(managed.Count, native.Count);
        AssertConsistent(native);
        Assert.Contains("Canvas.cs", native.PathOf(native.Find(Path.Combine(fx.Root, "src", "deep", "inner", "Canvas.cs"))!.Value));
    }

    [Fact]
    public async Task IndexService_falls_back_to_managed_walk()
    {
        var ix = await new IndexService().ScanAsync(fx.Root);
        Assert.Equal(ScanMethod.ManagedWalk, ix.Method);
    }

    [Fact]
    public void Search_finds_words_and_extensions()
    {
        var ix = new ManagedWalkScanner().Scan(fx.Root, null, default);
        var s = new NameSearch(ix);
        Assert.Equal(new[] { "Canvas.cs" }, s.Find("canv").Select(i => ix.Name[i]));
        Assert.Equal(new[] { "a.txt", "readme.txt" }, s.Find("*.txt").Select(i => ix.Name[i]));
        Assert.Empty(s.Find("zzz"));
    }

    [Fact]
    public void Type_stats_add_up()
    {
        var ix = new ManagedWalkScanner().Scan(fx.Root, null, default);
        var cats = TypeStats.ByCategory(ix);
        Assert.Equal((ulong)Fixture.Total, cats.Aggregate(0UL, (a, c) => a + c.Bytes));
        Assert.Equal(5, cats.Sum(c => c.Files));
    }

    [Fact]
    public void Treemap_fills_the_box_without_overlap()
    {
        var ix = new ManagedWalkScanner().Scan(fx.Root, null, default);
        var box = new Box(0, 0, 400, 300);
        var items = new Treemap(ix).Layout(0, box);
        double area = items.Sum(i => (double)i.b.W * i.b.H);
        Assert.InRange(area, 400 * 300 * 0.999, 400 * 300 * 1.001);
        foreach (var (id, b) in items)
        {
            Assert.InRange(b.X, -0.01, 400.01); Assert.InRange(b.Right, -0.01, 400.01);
            Assert.InRange(b.Y, -0.01, 300.01); Assert.InRange(b.Bottom, -0.01, 300.01);
            double share = (double)b.W * b.H / (400 * 300), expect = (double)ix.Size[id] / ix.Size[0];
            Assert.InRange(share, expect - 0.001, expect + 0.001);
        }
    }
}

public class AnimationTests
{
    [Fact]
    public void Critically_damped_spring_settles_without_overshoot()
    {
        var s = new Spring(0, 300, 1) { T = 1 };
        float max = 0;
        for (int i = 0; i < 240; i++) max = Math.Max(max, s.Step(1 / 60f));
        Assert.Equal(1f, s.X);
        Assert.True(max <= 1.0001f);
    }
}
