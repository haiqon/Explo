// Explo, MIT License. See LICENSE.
// QA measurements on a headless Stage: camera preservation, frame times under load, resource cleanup.
// Every test writes only inside its own temporary folder.
using System.Diagnostics;
using Explo.FileSystem;
using Explo.Indexer;
using Explo.Platform.Windows;
using Explo.Shell;
using Explo.UI;
using Explo.Workspaces;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace Explo.Tests;

[Collection("measurements")]   // frame times and process-wide handle/thread counts: run alone
public sealed class StageQaTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "explo-qa-" + Guid.NewGuid().ToString("N")[..8]);
    readonly ITestOutputHelper log;
    const int W = 1200, H = 800;

    public StageQaTests(ITestOutputHelper log) { this.log = log; Directory.CreateDirectory(dir); }
    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    // Paths in the tests are written Windows-style (a\\b); on macOS and Linux the separator is '/'.
    string P(string rel) => Path.Combine(dir, rel.Replace('\\', Path.DirectorySeparatorChar));

    static IChangeWatcherFactory Watchers() => OperatingSystem.IsWindows() ? new WindowsChangeWatcherFactory() : new DefaultChangeWatcherFactory();

    sealed class Rig : IDisposable
    {
        public readonly Stage Stage;
        readonly SKSurface surface = SKSurface.Create(new SKImageInfo(W, H));
        public readonly List<double> FrameMs = new();

        public Rig(string root)
        {
            Stage = new Stage(new IndexService(), new DefaultShellService(), new WorkspaceState(), new InProcessClipboard(), null, Watchers()) { FixedDt = 1 / 60f };
            Stage.Scan(root);
            Pump(() => Stage.Ready, "scan");
        }

        public void Frame()
        {
            var sw = Stopwatch.StartNew();
            Stage.Frame(surface.Canvas, W, H, surface);
            FrameMs.Add(sw.Elapsed.TotalMilliseconds);
        }

        public void Pump(Func<bool> until, string what, int maxFrames = 1500)
        {
            for (int i = 0; i < maxFrames && !until(); i++) { Frame(); Thread.Sleep(4); }
            Assert.True(until(), what);
        }

        public void Frames(int n) { for (int i = 0; i < n; i++) { Frame(); Thread.Sleep(4); } }

        public void Dispose() { Stage.Dispose(); surface.Dispose(); }
    }

    // Frame budget: 50 ms on a desk machine. Shared CI runners (GitHub's macOS VMs especially) are several times slower
    // and noisier, so there the budget is wider; the test still catches a frame that blocks on the copy or the watcher.
    static readonly double FrameBudgetMs = Environment.GetEnvironmentVariable("CI") is "true" or "1" ? 150 : 50;

    static (double p50, double p95, double max) Stats(List<double> l)
    {
        var s = l.OrderBy(x => x).ToArray();
        return (s[s.Length / 2], s[(int)(s.Length * 0.95)], s[^1]);
    }

    [Fact]
    public void Camera_stays_on_the_viewed_folder_when_another_folder_changes()
    {
        Directory.CreateDirectory(P("A")); Directory.CreateDirectory(P("B"));
        for (int i = 0; i < 6; i++) File.WriteAllBytes(P($@"A\a{i}.bin"), new byte[20_000 + i * 5_000]);
        File.WriteAllBytes(P(@"B\b.bin"), new byte[50_000]);
        using var rig = new Rig(dir);
        rig.Stage.SelectByName("A");
        // Let the fly-in settle.
        var last = rig.Stage.Camera;
        rig.Pump(() => { rig.Frame(); var c = rig.Stage.Camera; bool still = Math.Abs(c.X - last.X) < 1e-6 && Math.Abs(c.Zoom - last.Zoom) < 1e-9; last = c; return still && rig.Stage.DrawnRect(P("A")) != null; }, "camera settles");
        var before = rig.Stage.DrawnRect(P("A"))!.Value;

        // Another program makes B much bigger: the layout of the root changes, A's place in the world moves.
        File.WriteAllBytes(P(@"B\huge.bin"), new byte[600_000]);
        rig.Pump(() => rig.Stage.Index!.Find(P(@"B\huge.bin")) != null, "change applied");
        rig.Frames(10);
        var after = rig.Stage.DrawnRect(P("A"))!.Value;
        log.WriteLine($"A before {before}, after {after}");
        Assert.InRange(Math.Abs(after.Left - before.Left), 0, 1.5);
        Assert.InRange(Math.Abs(after.Top - before.Top), 0, 1.5);
        Assert.InRange(Math.Abs(after.Width - before.Width), 0, 1.5);
    }

    [Fact]
    public void Frames_stay_fast_while_thousands_of_files_appear()
    {
        Directory.CreateDirectory(P("burst"));
        using var rig = new Rig(dir);
        rig.FrameMs.Clear();
        rig.Frames(30);
        var idle = Stats(rig.FrameMs);
        rig.FrameMs.Clear();

        const int N = 4000;
        var writer = Task.Run(() =>
        {
            for (int i = 0; i < N; i++)
            {
                var sub = P($@"burst\d{i % 40}");
                Directory.CreateDirectory(sub);
                File.WriteAllBytes(Path.Combine(sub, $"f{i}.dat"), new byte[100]);
            }
        });
        rig.Pump(() => writer.IsCompleted && rig.Stage.Index!.Size[0] == N * 100UL, "all files indexed", maxFrames: 6000);
        var busy = Stats(rig.FrameMs);
        log.WriteLine($"idle frame ms p50 {idle.p50:0.0} p95 {idle.p95:0.0} max {idle.max:0.0}");
        log.WriteLine($"during {N} external creates: {rig.FrameMs.Count} frames, p50 {busy.p50:0.0} p95 {busy.p95:0.0} max {busy.max:0.0}, via {rig.Stage.WatchMethod}");
        Assert.True(busy.p95 < FrameBudgetMs, $"p95 frame {busy.p95:0.0} ms");
        Assert.True(busy.max < 400, $"worst frame {busy.max:0.0} ms");
    }

    [Fact]
    public void Frames_stay_fast_during_a_large_copy()
    {
        var big = P("big.bin");
        using (var f = new FileStream(big, FileMode.Create)) f.SetLength(300L * 1024 * 1024);
        Directory.CreateDirectory(P("dst"));
        using var rig = new Rig(dir);
        rig.FrameMs.Clear();
        var op = rig.Stage.Ops.Enqueue(OpKind.Copy, new[] { big }, P("dst"));
        rig.Pump(() => op.Finished, "copy finished", maxFrames: 20000);
        Assert.Equal(OpState.Done, op.State);
        var s = Stats(rig.FrameMs);
        log.WriteLine("slowest part: " + rig.Stage.SlowFrame);
        log.WriteLine($"300 MB copy in {op.Clock.Elapsed.TotalSeconds:0.00} s; {rig.FrameMs.Count} frames, p50 {s.p50:0.0} p95 {s.p95:0.0} max {s.max:0.0} ms");
        Assert.True(s.p95 < FrameBudgetMs, $"p95 frame {s.p95:0.0} ms");
    }

    [Fact]
    public void Stages_release_watchers_threads_and_handles()
    {
        var roots = Enumerable.Range(0, 2).Select(i => Directory.CreateDirectory(P("r" + i)).FullName).ToArray();
        foreach (var r in roots) File.WriteAllText(Path.Combine(r, "x.txt"), "x");
        void Cycle()
        {
            using var rig = new Rig(roots[0]);
            rig.Stage.Scan(roots[1]);                 // a new root: the old watcher must go
            rig.Pump(() => rig.Stage.Ready, "rescan");
            rig.Frames(5);
        }
        Cycle();                                      // warm-up (thread pool, JIT)
        GC.Collect(); GC.WaitForPendingFinalizers(); Thread.Sleep(500);
        var p = Process.GetCurrentProcess(); p.Refresh();
        int h0 = p.HandleCount, t0 = p.Threads.Count;
        for (int i = 0; i < 15; i++) Cycle();
        GC.Collect(); GC.WaitForPendingFinalizers(); Thread.Sleep(1500);
        p.Refresh();
        int h1 = p.HandleCount, t1 = p.Threads.Count;
        log.WriteLine($"after 15 stage cycles: handles {h0} -> {h1}, threads {t0} -> {t1}");
        Assert.True(h1 - h0 < 40, $"handles grew {h0} -> {h1}");
        Assert.True(t1 - t0 < 6, $"threads grew {t0} -> {t1}");
    }

    /// <summary>
    /// Drag and drop below the operating system's drag loop: files dragged over a folder card get Explorer's
    /// effect, a folder can't go into itself, and the drop moves the file and selects it.
    /// </summary>
    [Fact]
    public void Dropping_files_on_a_folder_card_moves_them_there()
    {
        Directory.CreateDirectory(P("Target"));
        File.WriteAllBytes(Path.Combine(P("Target"), "big.bin"), new byte[400_000]);
        File.WriteAllBytes(P("dragme.txt"), new byte[1_000]);
        using var rig = new Rig(dir);
        rig.Frames(5);
        var card = rig.Stage.DrawnRect(P("Target"))!.Value;
        var files = new[] { P("dragme.txt") };
        void Over(bool ctrl = false, bool shift = false, string[]? f = null) { rig.Stage.Push(new In { Kind = InKind.DragOver, X = card.MidX, Y = card.MidY, Files = f ?? files, Ctrl = ctrl, Shift = shift }); rig.Frames(2); }

        Over();
        Assert.Equal(P("Target"), rig.Stage.DropTargetPath);
        Assert.Equal(2, rig.Stage.DropEffect(files, false, false));        // same volume: move
        Assert.Equal(1, rig.Stage.DropEffect(files, true, false));         // Ctrl: copy
        Assert.Equal(2, rig.Stage.DropEffect(files, true, true));          // Shift wins: move
        Assert.Equal(0, rig.Stage.DropEffect(new[] { P("Target") }, false, false));   // into itself
        Assert.Equal(0, rig.Stage.DropEffect(new[] { Path.Combine(P("Target"), "big.bin") }, false, false)); // already there

        rig.Stage.Push(new In { Kind = InKind.Drop, X = card.MidX, Y = card.MidY, Files = files });
        rig.Pump(() => File.Exists(P(@"Target\dragme.txt")) && !File.Exists(P("dragme.txt")), "drop moved the file");
        rig.Pump(() => rig.Stage.SelectedPath == P(@"Target\dragme.txt"), "dropped file selected");
        Assert.Null(rig.Stage.DropTargetPath);
    }
}

/// <summary>Tests that measure the whole process (handle and thread counts, frame times) run with nothing else
/// beside them; other test classes running in parallel would move those numbers.</summary>
[CollectionDefinition("measurements", DisableParallelization = true)]
public sealed class MeasurementsCollection { }
