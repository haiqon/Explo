// Explo, MIT License. See LICENSE.
// The Files tab (Explorer-style view) on a headless Stage: navigation, keyboard, commands, search, live refresh,
// saved tabs and the way to the map and back. Every test works only inside its own temporary folders.
using Explo.FileSystem;
using Explo.Indexer;
using Explo.Shell;
using Explo.UI;
using Explo.Workspaces;
using SkiaSharp;
using Xunit;

namespace Explo.Tests;

public sealed class FilesTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "explo-files-" + Guid.NewGuid().ToString("N")[..8]);
    readonly string trashDir;
    const int W = 1500, H = 950;

    public FilesTests()
    {
        trashDir = root + "-trash";
        Directory.CreateDirectory(Path.Combine(root, "Docs", "Deep"));
        Directory.CreateDirectory(Path.Combine(root, "Empty"));
        File.WriteAllText(Path.Combine(root, "b-report.txt"), "report");
        File.WriteAllBytes(Path.Combine(root, "a-big.bin"), new byte[300_000]);
        File.WriteAllText(Path.Combine(root, "c-notes.md"), "# notes");
        File.WriteAllText(Path.Combine(root, "Docs", "Deep", "old report.txt"), "deep");
        var hidden = Path.Combine(root, "secret.txt");
        File.WriteAllText(hidden, "hidden");
        if (OperatingSystem.IsWindows()) File.SetAttributes(hidden, FileAttributes.Hidden);
        else File.Move(hidden, Path.Combine(root, ".secret.txt"));
    }

    public void Dispose()
    {
        foreach (var d in new[] { root, trashDir }) try { Directory.Delete(d, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    sealed class Rig : IDisposable
    {
        public readonly Stage Stage;
        public readonly WorkspaceState State;
        readonly SKSurface surface = SKSurface.Create(new SKImageInfo(W, H));
        public Rig(string trash, WorkspaceState? state = null)
        {
            State = state ?? new WorkspaceState();
            Stage = new Stage(new IndexService(), new DefaultShellService(), State, new InProcessClipboard(), new FreedesktopTrash(trash)) { FixedDt = 1 / 60f };
        }
        public void Frame() => Stage.Frame(surface.Canvas, W, H, surface);
        public void Frames(int n) { for (int i = 0; i < n; i++) { Frame(); Thread.Sleep(2); } }
        public void Pump(Func<bool> until, string what, int maxFrames = 2000)
        {
            for (int i = 0; i < maxFrames && !until(); i++) { Frame(); Thread.Sleep(4); }
            Assert.True(until(), what);
        }
        public void Key(Keys k, bool ctrl = false, bool shift = false, bool alt = false) { Stage.Push(new In { Kind = InKind.Key, Key = k, Ctrl = ctrl, Shift = shift, Alt = alt }); Frames(3); }
        public void Type(string s) { Stage.Push(new In { Kind = InKind.Text, Text = s }); Frames(2); }
        public void Open(string dir)
        {
            Stage.StartFiles(dir);
            Pump(() => Stage.FilesLocation == dir && !Stage.FilesBusy && Stage.FilesNames.Count > 0, "listed " + dir);
            Frames(3);
        }
        public void Dispose() { Stage.Dispose(); surface.Dispose(); }
    }

    [Fact]
    public void Lists_folders_first_hides_hidden_items_and_shows_them_on_request()
    {
        using var rig = new Rig(trashDir);
        rig.Open(root);
        Assert.Equal(new[] { "Docs", "Empty", "a-big.bin", "b-report.txt", "c-notes.md" }, rig.Stage.FilesNames);
        rig.State.ShowHidden = true;
        rig.Key(Keys.F5);
        rig.Pump(() => rig.Stage.FilesNames.Count == 6, "hidden item shown");
    }

    [Fact]
    public void Address_bar_back_forward_and_up()
    {
        using var rig = new Rig(trashDir);
        rig.Open(root);
        rig.Key(Keys.L, ctrl: true);
        rig.Type(Path.Combine(root, "Docs"));
        rig.Key(Keys.Enter);
        rig.Pump(() => rig.Stage.FilesLocation == Path.Combine(root, "Docs") && !rig.Stage.FilesBusy, "typed address");
        Assert.Equal(new[] { "Deep" }, rig.Stage.FilesNames);

        rig.Key(Keys.Left, alt: true);
        rig.Pump(() => rig.Stage.FilesLocation == root, "back");
        rig.Key(Keys.Right, alt: true);
        rig.Pump(() => rig.Stage.FilesLocation == Path.Combine(root, "Docs"), "forward");
        rig.Key(Keys.Up, alt: true);
        rig.Pump(() => rig.Stage.FilesLocation == root, "up");
        // Up selects the folder we came from.
        rig.Pump(() => rig.Stage.FilesSelection.SequenceEqual(new[] { Path.Combine(root, "Docs") }), "came-from folder selected");

        // A path that does not exist shows an error and keeps the tab usable.
        rig.Key(Keys.L, ctrl: true);
        rig.Type(Path.Combine(root, "nope"));
        rig.Key(Keys.Enter);
        rig.Pump(() => rig.Stage.FilesLocation == Path.Combine(root, "nope") && !rig.Stage.FilesBusy, "missing folder");
        Assert.Empty(rig.Stage.FilesNames);
        rig.Key(Keys.Back);
        rig.Pump(() => rig.Stage.FilesLocation == root, "back from the error");
    }

    [Fact]
    public void Keyboard_selection_and_open_folder_with_enter()
    {
        using var rig = new Rig(trashDir);
        rig.Open(root);
        rig.Key(Keys.Down);
        Assert.Equal(new[] { Path.Combine(root, "Docs") }, rig.Stage.FilesSelection);
        rig.Key(Keys.Down, shift: true);
        rig.Key(Keys.Down, shift: true);
        Assert.Equal(3, rig.Stage.FilesSelection.Count);
        rig.Key(Keys.A, ctrl: true);
        Assert.Equal(5, rig.Stage.FilesSelection.Count);
        // Type-ahead (the window sends the key, without Ctrl, before its text).
        rig.Key(Keys.C);
        rig.Type("c");
        Assert.Equal(new[] { Path.Combine(root, "c-notes.md") }, rig.Stage.FilesSelection);
        rig.Key(Keys.Home);
        rig.Key(Keys.Enter);
        rig.Pump(() => rig.Stage.FilesLocation == Path.Combine(root, "Docs") && !rig.Stage.FilesBusy, "enter opens the folder");
    }

    [Fact]
    public void New_folder_copy_paste_conflict_keep_both_and_delete_to_trash()
    {
        using var rig = new Rig(trashDir);
        rig.Open(root);
        // New folder: the dialog's default name, created and selected.
        rig.Key(Keys.N, ctrl: true, shift: true);
        rig.Key(Keys.Enter);
        string made = Path.Combine(root, "New folder");
        rig.Pump(() => Directory.Exists(made) && rig.Stage.FilesSelection.Contains(made), "new folder made and selected");

        // Copy a file, paste it into the new folder, then paste again: a conflict, Enter keeps both.
        rig.Stage.FilesSelectForShot("b-report.txt"); rig.Frames(3);
        rig.Key(Keys.C, ctrl: true);
        rig.Stage.FilesNavigate(made);
        rig.Pump(() => rig.Stage.FilesLocation == made && !rig.Stage.FilesBusy, "in new folder");
        rig.Key(Keys.V, ctrl: true);
        rig.Pump(() => File.Exists(Path.Combine(made, "b-report.txt")) && rig.Stage.FilesNames.Contains("b-report.txt"), "pasted and listed");
        rig.Key(Keys.V, ctrl: true);
        rig.Frames(20);
        rig.Key(Keys.Enter);   // the conflict dialog: keep both
        rig.Pump(() => Directory.GetFiles(made).Length == 2, "kept both");

        // Delete goes to the trash (a temporary one here); the listing follows.
        rig.Stage.FilesSelectForShot("b-report.txt"); rig.Frames(3);
        rig.Key(Keys.Delete);
        rig.Pump(() => !File.Exists(Path.Combine(made, "b-report.txt")) && !rig.Stage.FilesNames.Contains("b-report.txt"), "deleted to trash");
        Assert.True(Directory.EnumerateFiles(trashDir, "*", SearchOption.AllDirectories).Any(), "the file is in the trash");
    }

    [Theory]
    [InlineData(0, 0)]   // shredder, details
    [InlineData(1, 0)]   // fade, details
    [InlineData(0, 2)]   // shredder, thumbnails
    [InlineData(2, 0)]   // none
    public void Delete_plays_the_delete_animation_then_the_rest_move_up(int effect, int mode)
    {
        using var rig = new Rig(trashDir);
        rig.State.DeleteAnimation = effect;
        rig.Stage.ReducedMotion = false;
        rig.Open(root);
        if (mode != 0) { rig.Stage.FilesViewForShot(mode, 128); rig.Frames(5); }
        rig.Stage.FilesSelectForShot("b-report.txt"); rig.Frames(3);
        rig.Key(Keys.Delete);
        if (effect == 2) Assert.Equal(0, rig.Stage.ShredCount + rig.Stage.PendingDeleteCount);
        else
        {
            Assert.Equal(1, rig.Stage.ShredCount);
            // The row is left out while the animation plays in its place; it can't be selected again.
            Assert.Empty(rig.Stage.FilesSelection);
        }
        bool moved = false;
        rig.Pump(() => { moved |= rig.Stage.LayoutMovingFiles; return rig.Stage.ShredCount == 0 && !rig.Stage.FilesNames.Contains("b-report.txt"); }, "animation done and the file gone", 3000);
        Assert.False(File.Exists(Path.Combine(root, "b-report.txt")));
        if (effect != 2) Assert.True(moved, "the items after it slid up into the gap");
        Assert.Contains("c-notes.md", rig.Stage.FilesNames);
    }

    [Fact]
    public void A_delete_that_fails_brings_the_row_back()
    {
        if (!OperatingSystem.IsWindows()) return;   // an open file can't be deleted only on Windows
        using var rig = new Rig(trashDir);
        rig.State.DeleteAnimation = 1;
        rig.Stage.ReducedMotion = false;
        rig.Open(root);
        var path = Path.Combine(root, "b-report.txt");
        rig.Stage.FilesSelectForShot("b-report.txt"); rig.Frames(3);
        // The file is held open without sharing, so the delete fails.
        using (var hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            rig.Key(Keys.Delete, shift: true);   // permanently: a confirmation first
            rig.Frames(15);
            rig.Key(Keys.Enter);
            Assert.Equal(1, rig.Stage.ShredCount);
            // The operation asks what to do about the locked file, or fails: either way, cancel it.
            for (int i = 0; i < 2000 && rig.Stage.Ops.Operations.Any(o => !o.Finished); i++)
            {
                if (rig.Stage.DialogOpen) rig.Key(Keys.Escape);
                rig.Frame(); Thread.Sleep(5);
            }
        }
        rig.Pump(() => rig.Stage.ShredCount == 0, "the row came back", 3000);
        Assert.True(File.Exists(path));
        rig.Stage.FilesSelectForShot("b-report.txt"); rig.Frames(3);
        Assert.Single(rig.Stage.FilesSelection);   // shown and selectable again
    }

    [Fact]
    public void Changes_made_by_other_programs_show_up()
    {
        using var rig = new Rig(trashDir);
        rig.Open(root);
        File.WriteAllText(Path.Combine(root, "from-outside.txt"), "x");
        rig.Pump(() => rig.Stage.FilesNames.Contains("from-outside.txt"), "external create appears");
        File.Delete(Path.Combine(root, "c-notes.md"));
        rig.Pump(() => !rig.Stage.FilesNames.Contains("c-notes.md"), "external delete disappears");
    }

    [Fact]
    public void Search_streams_results_from_subfolders_and_escape_returns()
    {
        using var rig = new Rig(trashDir);
        rig.Open(root);
        rig.Stage.FilesSearchForShot("report");
        rig.Pump(() => rig.Stage.FilesIsSearch && !rig.Stage.FilesBusy && rig.Stage.FilesNames.Count == 2, "two results");
        Assert.Contains("old report.txt", rig.Stage.FilesNames);
        rig.Key(Keys.Escape);
        rig.Pump(() => !rig.Stage.FilesIsSearch && rig.Stage.FilesNames.Count == 5, "back to the folder");
    }

    [Fact]
    public void Files_tabs_are_saved_and_restored()
    {
        var state = new WorkspaceState();
        using (var rig = new Rig(trashDir, state))
        {
            rig.Open(root);
            rig.Stage.FilesSelectForShot("c-notes.md"); rig.Frames(3);
        }
        Assert.Contains(state.Tabs, t => t.Files && t.Root == root && t.Selected == Path.Combine(root, "c-notes.md"));
        using var again = new Rig(trashDir, state);
        again.Stage.Start(Path.GetTempPath(), restoreTabs: true);
        again.Pump(() => again.Stage.FilesLocation == root && !again.Stage.FilesBusy && again.Stage.FilesSelection.Count == 1, "restored with selection");
        Assert.Equal(Path.Combine(root, "c-notes.md"), again.Stage.FilesSelection[0]);
    }

    [Fact]
    public void Map_and_files_lead_to_the_same_item()
    {
        using var rig = new Rig(trashDir);
        rig.Open(root);
        rig.Stage.FilesSelectForShot("a-big.bin"); rig.Frames(3);
        // Files → map: a map tab of the folder with the item selected.
        rig.Stage.OpenDiskMap();
        rig.Pump(() => !rig.Stage.IsFilesTab && rig.Stage.Ready, "map indexed");
        rig.Pump(() => rig.Stage.SelectedPath == Path.Combine(root, "a-big.bin"), "same item selected on the map");
        // Map → files: the folder opens (the existing Files tab) with the item selected.
        rig.Stage.RevealInFiles(Path.Combine(root, "Docs", "Deep", "old report.txt"));
        rig.Pump(() => rig.Stage.IsFilesTab && rig.Stage.FilesLocation == Path.Combine(root, "Docs", "Deep") && rig.Stage.FilesSelection.Count == 1, "shown in files");
        Assert.Equal(Path.Combine(root, "Docs", "Deep", "old report.txt"), rig.Stage.FilesSelection[0]);
    }

    [Fact]
    public void A_folder_of_twenty_thousand_files_lists_fast_and_stays_responsive()
    {
        var big = Path.Combine(root, "Big");
        Directory.CreateDirectory(big);
        for (int i = 0; i < 20_000; i++) File.WriteAllBytes(Path.Combine(big, $"file {i}.dat"), Array.Empty<byte>());
        using var rig = new Rig(trashDir);
        rig.Open(root);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 20; i++) rig.Frame();
        double small = sw.Elapsed.TotalMilliseconds / 20;
        sw.Restart();
        rig.Stage.FilesNavigate(big);
        rig.Pump(() => rig.Stage.FilesLocation == big && !rig.Stage.FilesBusy && rig.Stage.FilesNames.Count == 20_000, "listed", 5000);
        double list = sw.Elapsed.TotalMilliseconds;
        Assert.True(list < (Environment.GetEnvironmentVariable("CI") != null ? 15000 : 6000), $"listing took {list:0} ms");
        Assert.Equal("file 0.dat", rig.Stage.FilesNames[0]);
        Assert.Equal("file 2.dat", rig.Stage.FilesNames[2]);
        Assert.Equal("file 10.dat", rig.Stage.FilesNames[10]);
        // Frames while scrolling stay quick (only the visible rows are drawn).
        rig.Frames(5);
        double worst = 0, total = 0;
        for (int i = 0; i < 30; i++)
        {
            rig.Stage.Push(new In { Kind = InKind.Key, Key = Keys.PageDown });
            sw.Restart();
            rig.Frame();
            double ms = sw.Elapsed.TotalMilliseconds;
            total += ms; worst = Math.Max(worst, ms);
        }
        double per = total / 30;
        // Against the same view of a small folder (the glass panels cost the same in both on a CPU surface).
        Assert.True(per - small < (Environment.GetEnvironmentVariable("CI") != null ? 30 : 8), $"{per:0.0} ms a frame on average, {worst:0.0} ms at worst; slow: {rig.Stage.SlowFrame}; small folder {small:0.0} ms");
    }
}
