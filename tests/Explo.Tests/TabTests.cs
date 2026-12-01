// Explo, MIT License. See LICENSE.
// Tabs and split view on a headless Stage. Every test writes only inside its own temporary folders.
using Explo.FileSystem;
using Explo.Indexer;
using Explo.Platform.Windows;
using Explo.Shell;
using Explo.UI;
using Explo.Workspaces;
using SkiaSharp;
using Xunit;

namespace Explo.Tests;

public sealed class TabTests : IDisposable
{
    readonly string a = Path.Combine(Path.GetTempPath(), "explo-tab-a-" + Guid.NewGuid().ToString("N")[..8]);
    readonly string b = Path.Combine(Path.GetTempPath(), "explo-tab-b-" + Guid.NewGuid().ToString("N")[..8]);
    const int W = 1400, H = 900;

    public TabTests()
    {
        foreach (var d in new[] { a, b })
        {
            Directory.CreateDirectory(Path.Combine(d, "inner"));
            File.WriteAllBytes(Path.Combine(d, "inner", "one.bin"), new byte[50_000]);
            File.WriteAllBytes(Path.Combine(d, "two.bin"), new byte[80_000]);
        }
    }

    public void Dispose()
    {
        foreach (var d in new[] { a, b }) try { Directory.Delete(d, true); } catch (IOException) { }
    }

    static IChangeWatcherFactory Watchers() => OperatingSystem.IsWindows() ? new WindowsChangeWatcherFactory() : new DefaultChangeWatcherFactory();

    sealed class Rig : IDisposable
    {
        public readonly Stage Stage;
        public readonly WorkspaceState State;
        readonly SKSurface surface = SKSurface.Create(new SKImageInfo(W, H));
        public Rig(WorkspaceState? state = null)
        {
            State = state ?? new WorkspaceState();
            Stage = new Stage(new IndexService(), new DefaultShellService(), State, new InProcessClipboard(), null, Watchers()) { FixedDt = 1 / 60f };
        }
        public void Frame() => Stage.Frame(surface.Canvas, W, H, surface);
        public void Frames(int n) { for (int i = 0; i < n; i++) { Frame(); Thread.Sleep(2); } }
        public void Pump(Func<bool> until, string what, int maxFrames = 1500)
        {
            for (int i = 0; i < maxFrames && !until(); i++) { Frame(); Thread.Sleep(4); }
            Assert.True(until(), what);
        }
        public void Key(Keys k, bool ctrl = false, bool shift = false) { Stage.Push(new In { Kind = InKind.Key, Key = k, Ctrl = ctrl, Shift = shift }); Frames(2); }
        public void Click(float x, float y)
        {
            Stage.Push(new In { Kind = InKind.Move, X = x, Y = y }); Frames(2);
            Stage.Push(new In { Kind = InKind.Down, X = x, Y = y, Button = 0, Clicks = 1 });
            Stage.Push(new In { Kind = InKind.Up, X = x, Y = y, Button = 0 });
            Frames(3);
        }
        public void Dispose() { Stage.Dispose(); surface.Dispose(); }
    }

    [Fact]
    public void Tabs_keep_their_own_root_selection_and_view()
    {
        using var rig = new Rig();
        rig.Stage.Scan(a);
        rig.Pump(() => rig.Stage.Ready, "scan a");
        rig.Stage.SelectByName("two.bin");
        rig.Frames(3);
        rig.Stage.SetView(ViewMode.Tiles);

        rig.Stage.OpenTab(b);
        rig.Pump(() => rig.Stage.Ready && rig.Stage.Index!.RootPath == b, "second tab indexed");
        Assert.Equal(2, rig.Stage.TabCount);
        Assert.Equal(1, rig.Stage.ActiveTabIndex);
        Assert.Equal(ViewMode.Tiles, rig.Stage.View);        // a new tab starts in the view of the one it came from
        rig.Stage.SetView(ViewMode.Bubbles);
        rig.Stage.SelectByName("inner");
        rig.Frames(3);

        rig.Key(Keys.Tab, ctrl: true);                        // back to the first tab
        Assert.Equal(0, rig.Stage.ActiveTabIndex);
        Assert.Equal(a, rig.Stage.Index!.RootPath);
        Assert.Equal(Path.Combine(a, "two.bin"), rig.Stage.SelectedPath);
        Assert.Equal(ViewMode.Tiles, rig.Stage.View);

        rig.Key(Keys.Tab, ctrl: true, shift: true);
        Assert.Equal(Path.Combine(b, "inner"), rig.Stage.SelectedPath);
        Assert.Equal(ViewMode.Bubbles, rig.Stage.View);

        rig.Key(Keys.W, ctrl: true);                          // close the second tab
        Assert.Equal(1, rig.Stage.TabCount);
        Assert.Equal(a, rig.Stage.Index!.RootPath);
        rig.Key(Keys.W, ctrl: true);                          // the last tab stays
        Assert.Equal(1, rig.Stage.TabCount);
    }

    [Fact]
    public void Ctrl_T_duplicates_the_tab_and_keeps_the_selection()
    {
        using var rig = new Rig();
        rig.Stage.Scan(a);
        rig.Pump(() => rig.Stage.Ready, "scan");
        rig.Stage.SelectByName("one.bin");
        rig.Frames(3);
        rig.Key(Keys.T, ctrl: true);
        rig.Pump(() => rig.Stage.TabCount == 2 && rig.Stage.Ready, "duplicate indexed");
        Assert.Equal(1, rig.Stage.ActiveTabIndex);
        rig.Pump(() => rig.Stage.SelectedPath == Path.Combine(a, "inner", "one.bin"), "selection carried over");
    }

    [Fact]
    public void Split_view_shows_two_tabs_and_input_goes_to_the_side_pressed()
    {
        using var rig = new Rig();
        rig.Stage.Scan(a);
        rig.Pump(() => rig.Stage.Ready, "scan");
        rig.Stage.OpenTab(b);
        rig.Stage.ShowTabAt(0);
        rig.Key(Keys.Backslash, ctrl: true);
        Assert.True(rig.Stage.SplitOn);
        rig.Pump(() => rig.Stage.AllReady, "both sides indexed");
        rig.Frames(20);
        Assert.Equal(0, rig.Stage.ActiveTabIndex);

        // Each side draws its own root's items, within its own half.
        var left = rig.Stage.DrawnRect(Path.Combine(a, "two.bin"));
        Assert.NotNull(left);
        Assert.True(left.Value.MidX < W / 2f);
        rig.Key(Keys.Tab, ctrl: true);                        // the right side gets the input
        Assert.Equal(1, rig.Stage.ActiveTabIndex);
        var right = rig.Stage.DrawnRect(Path.Combine(b, "two.bin"));
        Assert.NotNull(right);
        Assert.True(right.Value.MidX > W / 2f);

        // A click on the left side's item selects it there and makes the left side active.
        rig.Click(left.Value.MidX, left.Value.MidY);
        Assert.Equal(0, rig.Stage.ActiveTabIndex);
        Assert.Equal(Path.Combine(a, "two.bin"), rig.Stage.SelectedPath);

        // Live changes reach the side that isn't active.
        File.WriteAllBytes(Path.Combine(b, "three.bin"), new byte[300_000]);
        rig.Pump(() => { rig.Stage.ShowTabAt(1); rig.Frame(); var found = rig.Stage.Index!.Find(Path.Combine(b, "three.bin")) != null; rig.Stage.ShowTabAt(0); rig.Frame(); return found; }, "right side updated");

        rig.Key(Keys.Backslash, ctrl: true);
        Assert.False(rig.Stage.SplitOn);
    }

    [Fact]
    public void Dragging_a_tab_reorders_and_a_click_shows_it()
    {
        using var rig = new Rig();
        rig.Stage.Scan(a);
        rig.Pump(() => rig.Stage.Ready, "scan");
        rig.Stage.OpenTab(b);
        rig.Frames(30);
        Assert.Equal(new[] { a, b }, new[] { rig.Stage.TabRoot(0), rig.Stage.TabRoot(1) });
        // Drag the first tab (in the strip under the header) past the second.
        float y = 83;
        rig.Stage.Push(new In { Kind = InKind.Move, X = 40, Y = y }); rig.Frames(2);
        rig.Stage.Push(new In { Kind = InKind.Down, X = 40, Y = y, Button = 0, Clicks = 1 }); rig.Frames(2);
        for (float x = 40; x <= 420; x += 20) { rig.Stage.Push(new In { Kind = InKind.Move, X = x, Y = y }); rig.Frames(1); }
        rig.Stage.Push(new In { Kind = InKind.Up, X = 420, Y = y, Button = 0 }); rig.Frames(30);
        Assert.Equal(new[] { b, a }, new[] { rig.Stage.TabRoot(0), rig.Stage.TabRoot(1) });
        Assert.Equal(0, rig.Stage.ActiveTabIndex);          // dragging doesn't switch: b is still active, now first
        Assert.Equal(b, rig.Stage.Index!.RootPath);

        // A click (no drag) on the other tab shows it.
        rig.Click(300, y);                                    // the middle of the second tab, clear of its close button
        Assert.Equal(a, rig.Stage.Index!.RootPath);
        Assert.Equal(2, rig.Stage.TabCount);
    }

    [Fact]
    public void Open_tabs_and_the_split_are_saved_and_restored()
    {
        var state = new WorkspaceState();
        using (var rig = new Rig(state))
        {
            rig.Stage.Scan(a);
            rig.Pump(() => rig.Stage.Ready, "scan");
            rig.Stage.SelectByName("two.bin");
            rig.Frames(2);
            rig.Stage.OpenTab(b);
            rig.Pump(() => rig.Stage.Ready && rig.Stage.Index!.RootPath == b, "b indexed");
            rig.Stage.SetView(ViewMode.Sunburst);
            rig.Stage.ToggleSplitView();
            rig.Frames(3);
        }
        Assert.Equal(new[] { a, b }, state.Tabs.Select(t => t.Root));
        Assert.Equal(1, state.ActiveTab);
        Assert.Equal(0, state.SplitTab);
        Assert.Equal(Path.Combine(a, "two.bin"), state.Tabs[0].Selected);
        Assert.Equal((int)ViewMode.Sunburst, state.Tabs[1].View);

        using var again = new Rig(state);
        again.Stage.Start(a, restoreTabs: true);
        again.Pump(() => again.Stage.AllReady, "restored panes indexed");
        Assert.Equal(2, again.Stage.TabCount);
        Assert.True(again.Stage.SplitOn);
        Assert.Equal(1, again.Stage.ActiveTabIndex);
        Assert.Equal(ViewMode.Sunburst, again.Stage.View);
        again.Stage.ShowTabAt(0);
        again.Frames(2);
        again.Pump(() => again.Stage.SelectedPath == Path.Combine(a, "two.bin"), "selection restored");
    }
}
