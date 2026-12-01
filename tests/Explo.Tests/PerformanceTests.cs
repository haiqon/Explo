// Explo, MIT License. See LICENSE.
// Guards against the per-frame garbage that made the radial, tree and city views collect constantly:
// every view, settled, must allocate little per frame. Thresholds are generous (the measured values are
// in docs/PERFORMANCE.md); a view creating Skia objects per item again would exceed them many times.
using Explo.Indexer;
using Explo.Shell;
using Explo.UI;
using Explo.Workspaces;
using SkiaSharp;
using Xunit;

namespace Explo.Tests;

public sealed class PerformanceTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "explo-perf-" + Guid.NewGuid().ToString("N")[..8]);

    public PerformanceTests()
    {
        var exts = new[] { ".png", ".mp4", ".cs", ".pdf", ".zip", ".dll", ".txt", ".mp3" };
        int n = 0;
        for (int a = 0; a < 12; a++)
            for (int b = 0; b < 10; b++)
            {
                var d = Path.Combine(root, $"dir{a}", $"sub{b}");
                Directory.CreateDirectory(d);
                for (int f = 0; f < 15; f++, n++)
                    File.WriteAllBytes(Path.Combine(d, $"file{f}{exts[n % exts.Length]}"), new byte[200 + (n * 7919) % 30_000]);
            }
    }

    public void Dispose() { try { Directory.Delete(root, true); } catch (IOException) { } }

    [Fact]
    public void Views_allocate_little_per_frame()
    {
        var stage = new Stage(new IndexService(), new DefaultShellService(), new WorkspaceState(), new InProcessClipboard()) { FixedDt = 1 / 60f };
        using var surface = SKSurface.Create(new SKImageInfo(1200, 800));
        try
        {
            stage.Scan(root);
            for (int i = 0; i < 2000 && !stage.Ready; i++) { stage.Frame(surface.Canvas, 1200, 800, surface); Thread.Sleep(2); }
            Assert.True(stage.Ready);
            var report = new List<string>();
            foreach (var v in Enum.GetValues<ViewMode>())
            {
                stage.SetViewForShot(v);
                for (int i = 0; i < 60; i++) stage.Frame(surface.Canvas, 1200, 800, surface);   // settle, warm caches
                long a = GC.GetAllocatedBytesForCurrentThread();
                const int N = 30;
                for (int i = 0; i < N; i++) stage.Frame(surface.Canvas, 1200, 800, surface);
                long perFrame = (GC.GetAllocatedBytesForCurrentThread() - a) / N;
                report.Add($"{v}: {perFrame / 1024} KB");
                Assert.True(perFrame < 400 * 1024, $"{v} allocates {perFrame / 1024} KB per frame ({string.Join(", ", report)})");
            }
        }
        finally { stage.Dispose(); }
    }
}
