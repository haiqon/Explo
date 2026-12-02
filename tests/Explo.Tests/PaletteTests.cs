// Explo, MIT License. See LICENSE.
// Command palette: fuzzy matching, and the palette on a Stage driven by keys and typed text.
using Explo.Indexer;
using Explo.Shell;
using Explo.UI;
using Explo.Workspaces;
using SkiaSharp;
using Xunit;

namespace Explo.Tests;

public sealed class PaletteTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "explo-palette-" + Guid.NewGuid().ToString("N")[..8]);

    public PaletteTests()
    {
        Directory.CreateDirectory(Path.Combine(root, "inner"));
        File.WriteAllBytes(Path.Combine(root, "inner", "one.bin"), new byte[40_000]);
        File.WriteAllBytes(Path.Combine(root, "two.bin"), new byte[20_000]);
    }

    public void Dispose() { try { Directory.Delete(root, true); } catch (IOException) { } }

    [Fact]
    public void Fuzzy_prefers_word_starts_and_runs()
    {
        var hits = new List<int>();
        Assert.NotNull(Fuzzy.Score("fd", "Find duplicates…", hits));
        Assert.Equal(new[] { 0, 5 }, hits);                         // F of Find, d of duplicates
        Assert.Null(Fuzzy.Score("xyz", "Find duplicates…"));
        Assert.Null(Fuzzy.Score("dfi", "Find duplicates…"));           // order matters
        Assert.True(Fuzzy.Score("dup", "Duplicate") > Fuzzy.Score("dup", "Find duplicates…"));
        Assert.True(Fuzzy.Score("sv", "Split view") > Fuzzy.Score("sv", "Show in folder via"));
        Assert.True(Fuzzy.Score("ren", "Rename") > Fuzzy.Score("ren", "Open current folder"));
        // Words match on their own, in any order.
        Assert.NotNull(Fuzzy.Score("view city", "City view"));
        Assert.Null(Fuzzy.Score("view zebra", "City view"));
        // A later start that fits is found when the first does not.
        Assert.NotNull(Fuzzy.Score("ab", "a_x_ab"));
        Assert.Equal(0, Fuzzy.Score("", "anything"));
    }

    sealed class Rig : IDisposable
    {
        public readonly WorkspaceState State = new();
        public readonly Stage Stage;
        readonly SKSurface surface = SKSurface.Create(new SKImageInfo(1400, 900));
        public Rig() { Stage = new Stage(new IndexService(), new DefaultShellService(), State, new InProcessClipboard()) { FixedDt = 1 / 60f }; }
        public void Frames(int n) { for (int i = 0; i < n; i++) { Stage.Frame(surface.Canvas, 1400, 900, surface); Thread.Sleep(1); } }
        public void Pump(Func<bool> until, string what) { for (int i = 0; i < 2000 && !until(); i++) Frames(1); Assert.True(until(), what); }
        public void Key(Keys k, bool ctrl = false, bool shift = false) { Stage.Push(new In { Kind = InKind.Key, Key = k, Ctrl = ctrl, Shift = shift }); Frames(2); }
        public void Type(string s) { Stage.Push(new In { Kind = InKind.Text, Text = s }); Frames(2); }
        public void Dispose() { Stage.Dispose(); surface.Dispose(); }
    }

    [Fact]
    public void Keys_open_filter_and_run_a_command()
    {
        using var rig = new Rig();
        rig.Stage.Scan(root);
        rig.Pump(() => rig.Stage.Ready, "scan");

        rig.Key(Keys.K, ctrl: true);
        Assert.True(rig.Stage.PaletteOpen);
        Assert.Contains("Split view", rig.Stage.PaletteTitles);
        rig.Type("spl");
        Assert.Equal("Split view", rig.Stage.PaletteTitles[0]);
        rig.Key(Keys.Enter);
        rig.Pump(() => !rig.Stage.PaletteOpen, "palette closed");
        Assert.True(rig.Stage.SplitOn);
        Assert.Equal("tab.split", rig.State.RecentCommands[0]);

        // Ctrl+Shift+P opens it too; the command just used comes first (its title now says what it will do).
        rig.Key(Keys.P, ctrl: true, shift: true);
        Assert.Equal("Close split view", rig.Stage.PaletteTitles[0]);
        // Backspace edits, Escape closes without running anything.
        rig.Type("cliq");
        Assert.Empty(rig.Stage.PaletteTitles);
        rig.Key(Keys.Back);
        Assert.Contains("Close split view", rig.Stage.PaletteTitles);
        rig.Key(Keys.Escape);
        rig.Pump(() => !rig.Stage.PaletteOpen, "escape");
        Assert.True(rig.Stage.SplitOn);
    }

    [Fact]
    public void Keywords_views_and_paths()
    {
        using var rig = new Rig();
        rig.Stage.Scan(root);
        rig.Pump(() => rig.Stage.Ready, "scan");
        rig.Key(Keys.K, ctrl: true);
        rig.Type("trash");
        // The bin's own name: Recycle Bin on Windows, Trash elsewhere.
        Assert.Contains(rig.Stage.PaletteTitles, t => t is "Move to Recycle Bin" or "Move to Trash");
        rig.Key(Keys.Back, ctrl: true);   // clears
        rig.Type("city");
        Assert.Equal("City view", rig.Stage.PaletteTitles[0]);
        rig.Key(Keys.Enter);
        rig.Frames(10);
        Assert.Equal(ViewMode.City, rig.Stage.View);

        // A path that exists: go to it (here, a folder inside the shown root: it gets selected).
        var inner = Path.Combine(root, "inner");
        rig.Key(Keys.K, ctrl: true);
        rig.Type(inner);
        Assert.Equal("Go to " + inner, rig.Stage.PaletteTitles[0]);
        rig.Key(Keys.Enter);
        rig.Frames(20);
        Assert.Equal(inner, rig.Stage.SelectedPath);
        Assert.DoesNotContain("go.path", rig.State.RecentCommands);
    }
}
