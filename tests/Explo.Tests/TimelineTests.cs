// Explo, MIT License. See LICENSE.
// Disk timeline: snapshots, the hourly limit, retention, comparisons, and the card on a Stage.
// Every test works inside its own temporary folders.
using Explo.Analytics;
using Explo.Core;
using Explo.FileSystem;
using Explo.Indexer;
using Explo.Shell;
using Explo.StorageEngine;
using Explo.UI;
using Explo.Workspaces;
using SkiaSharp;
using Xunit;

namespace Explo.Tests;

public sealed class TimelineTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "explo-tl-" + Guid.NewGuid().ToString("N")[..8]);
    string Tree => Path.Combine(root, "tree");
    string StateDir => Path.Combine(root, "state");

    public TimelineTests()
    {
        F("photos/a.jpg", 400_000); F("photos/b.jpg", 300_000);
        F("code/src/main.cs", 50_000); F("code/bin/app.dll", 200_000);
        F("music/song.mp3", 500_000);
    }

    void F(string rel, int bytes)
    {
        var p = Path.Combine(Tree, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, new byte[bytes]);
    }

    public void Dispose() { try { Directory.Delete(root, true); } catch (IOException) { } }

    StorageIndex Scan() => new ManagedWalkScanner().Scan(Tree, null, default);

    [Fact]
    public void Snapshots_are_kept_hourly_listed_and_compared()
    {
        var store = new TimelineStore(StateDir);
        var t0 = new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc);
        Assert.True(store.Save(TimelineStore.Capture(Scan(), t0)));
        // Within the hour: an automatic snapshot is skipped, a manual one is kept.
        Assert.False(store.Save(TimelineStore.Capture(Scan(), t0.AddMinutes(20))));
        Assert.True(store.Save(TimelineStore.Capture(Scan(), t0.AddMinutes(30), manual: true)));

        // The tree changes: photos grow, bin goes, a new folder appears.
        F("photos/c.jpg", 1_000_000);
        Directory.Delete(Path.Combine(Tree, "code", "bin"), true);
        F("video/clip.mp4", 2_000_000);
        Assert.True(store.Save(TimelineStore.Capture(Scan(), t0.AddHours(2))));

        var times = store.List(Tree);
        Assert.Equal(new[] { t0, t0.AddMinutes(30), t0.AddHours(2) }, times);
        var all = store.LoadAll(Tree);
        Assert.Equal(1_450_000ul, all[0].Total);
        Assert.Equal(4_250_000ul, all[2].Total);
        Assert.True(all[1].Manual);

        var diff = TimelineStore.Diff(all[0], all[2]);
        var byPath = diff.ToDictionary(c => c.Path);
        Assert.Equal(2_000_000, byPath["video"].Delta);
        Assert.True(byPath["video"].Appeared);
        Assert.Equal(1_000_000, byPath["photos"].Delta);
        Assert.Equal(-200_000, byPath["code/bin"].Delta);
        Assert.True(byPath["code/bin"].Vanished);
        // "code" changed only because of its bin: the child is named, not the parent too.
        Assert.False(byPath.ContainsKey("code"));
        Assert.Equal("video", diff[0].Path);   // largest change first
    }

    [Fact]
    public void Old_snapshots_go_but_the_first_stays()
    {
        var store = new TimelineStore(StateDir);
        var ix = Scan();
        var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < TimelineStore.Keep + 5; i++) store.Save(TimelineStore.Capture(ix, t0.AddHours(2 * i)));
        var times = store.List(Tree);
        Assert.Equal(TimelineStore.Keep, times.Count);
        Assert.Equal(t0, times[0]);
        Assert.Equal(t0.AddHours(2 * (TimelineStore.Keep + 4)), times[^1]);
    }

    [Fact]
    public void A_scan_keeps_a_snapshot_and_the_card_compares_it_with_now()
    {
        // The test run's own state folder (set by TestState), never the user's.
        Assert.StartsWith(Path.GetTempPath(), ExploPaths.State);
        using var surface = SKSurface.Create(new SKImageInfo(1400, 900));
        using var stage = new Stage(new IndexService(), new DefaultShellService(), new WorkspaceState(), new InProcessClipboard()) { FixedDt = 1 / 60f };
        void Frames(int n) { for (int i = 0; i < n; i++) { stage.Frame(surface.Canvas, 1400, 900, surface); Thread.Sleep(2); } }
        stage.Scan(Tree);
        for (int i = 0; i < 1500 && !stage.Ready; i++) Frames(1);
        var store = new TimelineStore(ExploPaths.State);
        for (int i = 0; i < 500 && store.List(Tree).Count == 0; i++) Frames(1);
        Assert.Single(store.List(Tree));

        // Grow the tree and rescan (the hourly limit keeps the second automatic snapshot out).
        F("photos/d.jpg", 3_000_000);
        stage.Scan(Tree);
        for (int i = 0; i < 1500 && !(stage.Ready && stage.Index!.Size[0] > 4_000_000); i++) Frames(1);
        Frames(20);
        Assert.Single(store.List(Tree));
        stage.TimelineForShot();
        for (int i = 0; i < 1500 && (stage.TimelineBusy || stage.TimelinePoints < 0); i++) Frames(1);
        Assert.Equal(2, stage.TimelinePoints);   // the snapshot and now
        Assert.Contains(stage.TimelineChanges, c => c.Path == "photos" && c.Delta == 3_000_000);

        stage.TimelineSnapshotForTest();
        for (int i = 0; i < 500 && store.List(Tree).Count < 2; i++) Frames(1);
        Assert.Equal(2, store.List(Tree).Count);
    }
}
