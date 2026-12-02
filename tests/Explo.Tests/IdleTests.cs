// Explo, MIT License. See LICENSE.
// Explo draws only while something moves. A card, menu, dialog or notice that just sits there must not keep the
// window rendering (it did: 60+ frames a second, most of a CPU core, for an unchanging screen).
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

[Collection("measurements")]   // the notice test runs on the real clock
public sealed class IdleTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "explo-idle-" + Guid.NewGuid().ToString("N")[..8]);
    readonly ITestOutputHelper log;
    readonly SKSurface surface = SKSurface.Create(new SKImageInfo(640, 420));

    public IdleTests(ITestOutputHelper log)
    {
        this.log = log;
        Directory.CreateDirectory(dir);
        for (int i = 0; i < 6; i++) File.WriteAllBytes(Path.Combine(dir, $"f{i}.bin"), new byte[10_000 * (i + 1)]);
        File.WriteAllBytes(Path.Combine(dir, "copy.bin"), new byte[10_000]);   // a duplicate of f0.bin
    }

    public void Dispose() { surface.Dispose(); try { Directory.Delete(dir, true); } catch (IOException) { } }

    Stage NewStage(bool fixedClock)
    {
        var s = new Stage(new IndexService(), new DefaultShellService(), new WorkspaceState(), new InProcessClipboard(), null,
            OperatingSystem.IsWindows() ? new WindowsChangeWatcherFactory() : new DefaultChangeWatcherFactory());
        if (fixedClock) s.FixedDt = 1 / 60f;
        s.Scan(dir);
        for (int i = 0; i < 2000 && !s.Ready; i++) { s.Frame(surface.Canvas, 640, 420, surface); Thread.Sleep(2); }
        Assert.True(s.Ready, "scan");
        return s;
    }

    /// <summary>Frames until the Stage stops asking for the next one; fails if it never does.</summary>
    int Settle(Stage s, string what)
    {
        for (int i = 0; i < 1200; i++)
        {
            if (!s.Frame(surface.Canvas, 640, 420, surface)) return i;
            Thread.Sleep(1);
        }
        throw new Xunit.Sdk.XunitException($"{what}: still asking for frames after 1200 (20 s at 60 fps)");
    }

    [Fact]
    public void Open_cards_menus_and_dialogs_cost_no_frames_once_settled()
    {
        var states = new (string Name, Action<Stage> Open, bool Caret)[]
        {
            ("map", _ => { }, false),
            ("settings", st => st.OpenSettings(1), false),
            ("menu", st => st.MenuForShot(300, 200), false),
            ("rename dialog", st => { st.SelectByName("f1.bin"); st.DialogForShot("rename"); }, true),
            ("duplicates", st => st.FindDuplicatesForShot(), false),
            ("cleanup", st => st.CleanupForShot(), false),
            ("timeline", st => st.TimelineForShot(), false),
            ("spaces", st => st.SpacesForShot(), false),
            ("automation", st => st.AutomationForShot(), false),
            ("command palette", st => st.PaletteForShot(), true),
            ("search typed", st => st.TypeForShot("f1"), true),
            ("animation lab", st => st.LabForShot(), false),
        };
        foreach (var (name, open, caret) in states)
        {
            // Each on its own Stage: cards close each other.
            using var st = NewStage(fixedClock: true);
            Settle(st, "after the scan");
            open(st);
            int frames = Settle(st, name);
            Assert.False(st.Frame(surface.Canvas, 640, 420, surface), $"{name}: a settled screen asked for another frame");
            float wake = st.NextWake;
            log.WriteLine($"{name,-16} settled after {frames,4} frames; next timed frame in {(float.IsFinite(wake) ? $"{wake:0.00} s" : "never")}");
            if (caret) Assert.InRange(wake, 0.01f, 0.531f);   // only the caret's blink
            else Assert.True(wake > 0.5f, $"{name}: wakes again in {wake:0.00} s with nothing to do");
        }
    }

    [Fact]
    public void A_notice_draws_only_while_it_fades_and_goes_on_time()
    {
        using var s = NewStage(fixedClock: false);
        // Let the scan's own notice go, then post one and follow the window's loop: draw while asked, otherwise
        // sleep until the Stage's timed wake.
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < 6 && s.Frame(surface.Canvas, 640, 420, surface)) Thread.Sleep(16);
        Thread.Sleep((int)(Math.Min(5, float.IsFinite(s.NextWake) ? s.NextWake : 0) * 1000) + 100);
        while (s.Frame(surface.Canvas, 640, 420, surface)) Thread.Sleep(16);
        Assert.Equal(0, s.ToastCount);

        s.Toast("Moved 3 items");
        int frames = 0;
        sw.Restart();
        while (s.ToastCount > 0 && sw.Elapsed.TotalSeconds < 8)
        {
            frames++;
            if (s.Frame(surface.Canvas, 640, 420, surface)) { Thread.Sleep(16); continue; }
            if (s.ToastCount == 0) break;
            float wake = s.NextWake;
            Thread.Sleep((int)(Math.Clamp(float.IsFinite(wake) ? wake : 1, 0.001f, 1) * 1000));
        }
        log.WriteLine($"a 4 s notice: {frames} frames, gone after {sw.Elapsed.TotalSeconds:0.00} s");
        Assert.Equal(0, s.ToastCount);
        Assert.InRange(sw.Elapsed.TotalSeconds, 3.9, 4.4);
        Assert.True(frames < 90, $"{frames} frames for a notice that fades in 0.2 s and out in 0.5 s");   // was ~280
    }
}
