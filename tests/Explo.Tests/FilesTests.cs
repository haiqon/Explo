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
        public Rig(string trash, WorkspaceState? state = null, (FileOperationQueue, PromptRouter)? shared = null)
        {
            State = state ?? new WorkspaceState();
            Stage = new Stage(new IndexService(), new DefaultShellService(), State, shared == null ? new InProcessClipboard() : SharedClip, new FreedesktopTrash(trash), sharedOps: shared) { FixedDt = 1 / 60f };
        }
        /// <summary>Windows of one Explo share the system clipboard; the test's windows share this one.</summary>
        static readonly InProcessClipboard SharedClip = new();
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
        rig.Pump(() => rig.Stage.DialogCount == 1, "the conflict asks");
        rig.Key(Keys.Enter);   // the conflict dialog: keep both
        rig.Pump(() => Directory.GetFiles(made).Length == 2, "kept both");
        // The paste selects what it made once it is listed; only then is the next selection this test's own.
        string second = Directory.GetFiles(made).Single(f => Path.GetFileName(f) != "b-report.txt");
        rig.Pump(() => rig.Stage.Ops.Operations.All(o => o.Finished) && !rig.Stage.FilesBusy && rig.Stage.FilesSelection.SequenceEqual(new[] { second }), "the copy is listed and selected");

        // Delete goes to the trash (a temporary one here); the listing follows.
        rig.Stage.FilesSelectForShot("b-report.txt"); rig.Frames(3);
        rig.Key(Keys.Delete);
        rig.Pump(() => !File.Exists(Path.Combine(made, "b-report.txt")) && !rig.Stage.FilesNames.Contains("b-report.txt"), "deleted to trash");
        Assert.True(Directory.EnumerateFiles(trashDir, "*", SearchOption.AllDirectories).Any(), "the file is in the trash");
    }

    [Fact]
    public void Two_panes_F6_and_copy_to_the_other_pane_while_navigating_on()
    {
        var dst = Path.Combine(root, "Empty");
        using var rig = new Rig(trashDir);
        rig.Open(root);
        rig.Stage.FilesToggleDualForTest();
        rig.Pump(() => rig.Stage.FilesDual && rig.Stage.FilesOtherLocation == root && !rig.Stage.FilesBusy, "second pane open on the same folder");
        Assert.Equal(1, rig.Stage.FilesSide);   // the new pane is the active one
        // The right pane goes to the destination; F6 back to the left one, which keeps its own folder and view.
        rig.Stage.FilesNavigate(dst);
        rig.Pump(() => rig.Stage.FilesLocation == dst && !rig.Stage.FilesBusy, "right pane on the destination");
        rig.Key(Keys.F6);
        Assert.Equal(0, rig.Stage.FilesSide);
        Assert.Equal(root, rig.Stage.FilesLocation);
        Assert.Equal(dst, rig.Stage.FilesOtherLocation);

        // Several files to the other pane; the left pane goes elsewhere at once, the task keeps its paths.
        rig.Key(Keys.A, ctrl: true);
        rig.Stage.FilesSelectForShot("b-report.txt"); rig.Frames(3);
        rig.Key(Keys.Down, shift: true);   // b-report.txt and c-notes.md
        Assert.Equal(2, rig.Stage.FilesSelection.Count);
        rig.Stage.FilesToOtherForTest(move: false);
        rig.Frames(2);
        rig.Stage.FilesNavigate(Path.Combine(root, "Docs"));
        rig.Pump(() => File.Exists(Path.Combine(dst, "b-report.txt")) && File.Exists(Path.Combine(dst, "c-notes.md")), "copied to the other pane's folder");
        rig.Pump(() => rig.Stage.FilesOtherNames.Contains("b-report.txt") && rig.Stage.FilesOtherNames.Contains("c-notes.md"), "the other pane shows them");
        Assert.True(File.Exists(Path.Combine(root, "b-report.txt")), "a copy");
        Assert.Equal(Path.Combine(root, "Docs"), rig.Stage.FilesLocation);

        // Moving a folder into itself is refused; so is a move between panes showing the same folder.
        rig.Stage.FilesNavigate(root);
        rig.Pump(() => rig.Stage.FilesLocation == root && !rig.Stage.FilesBusy, "back to root");
        rig.Key(Keys.F6);
        rig.Stage.FilesNavigate(Path.Combine(root, "Docs", "Deep"));
        rig.Pump(() => rig.Stage.FilesLocation == Path.Combine(root, "Docs", "Deep") && !rig.Stage.FilesBusy, "right pane inside Docs");
        rig.Key(Keys.F6);
        rig.Stage.FilesSelectForShot("Docs"); rig.Frames(3);
        int ops = rig.Stage.Ops.Operations.Count;
        rig.Stage.FilesToOtherForTest(move: true);
        rig.Frames(3);
        Assert.Equal(ops, rig.Stage.Ops.Operations.Count);
        Assert.True(Directory.Exists(Path.Combine(root, "Docs", "Deep")));
        rig.Key(Keys.F6);
        rig.Stage.FilesNavigate(root);
        rig.Pump(() => rig.Stage.FilesLocation == root && !rig.Stage.FilesBusy, "both panes on root");
        rig.Key(Keys.F6);
        rig.Stage.FilesSelectForShot("a-big.bin"); rig.Frames(3);
        rig.Stage.FilesToOtherForTest(move: true);
        rig.Frames(3);
        Assert.Equal(ops, rig.Stage.Ops.Operations.Count);

        // Closing the second pane keeps the active folder on screen.
        rig.Key(Keys.F6);
        rig.Stage.FilesNavigate(dst);
        rig.Pump(() => rig.Stage.FilesLocation == dst && !rig.Stage.FilesBusy, "right pane on the destination again");
        rig.Stage.FilesToggleDualForTest();
        rig.Frames(3);
        Assert.False(rig.Stage.FilesDual);
        Assert.Equal(dst, rig.Stage.FilesLocation);
    }

    [Fact]
    public void Two_pane_tabs_are_saved_and_restored()
    {
        var state = new WorkspaceState();
        using (var rig = new Rig(trashDir, state))
        {
            rig.Open(root);
            rig.Stage.FilesToggleDualForTest();
            rig.Pump(() => rig.Stage.FilesDual && !rig.Stage.FilesBusy, "two panes");
            rig.Stage.FilesNavigate(Path.Combine(root, "Docs"));
            rig.Pump(() => rig.Stage.FilesLocation == Path.Combine(root, "Docs") && !rig.Stage.FilesBusy, "right pane in Docs");
            rig.Frames(3);
        }
        var t = Assert.Single(state.Tabs);
        Assert.Equal(root, t.Root);
        Assert.Equal(Path.Combine(root, "Docs"), t.Second);
        Assert.Equal(1, t.Side);
        using (var rig = new Rig(trashDir, state))
        {
            rig.Stage.Start(root, restoreTabs: true);
            rig.Pump(() => rig.Stage.FilesDual && rig.Stage.FilesLocation == Path.Combine(root, "Docs") && rig.Stage.FilesOtherLocation == root, "restored with two panes");
        }
    }

    [Fact]
    public void Windows_share_one_queue_and_each_task_asks_its_own_window()
    {
        var router = new PromptRouter();
        var queue = new FileOperationQueue(new FreedesktopTrash(trashDir), router);
        var dst = Path.Combine(root, "Empty");
        File.WriteAllText(Path.Combine(dst, "b-report.txt"), "already here");
        using var a = new Rig(trashDir, null, (queue, router));
        using var b = new Rig(trashDir, null, (queue, router));
        a.Open(root);
        b.Open(dst);
        a.Stage.FilesSelectForShot("b-report.txt"); a.Frames(3);
        a.Key(Keys.C, ctrl: true);
        a.Stage.FilesNavigate(dst);
        a.Pump(() => a.Stage.FilesLocation == dst && !a.Stage.FilesBusy, "a in the destination");
        a.Key(Keys.V, ctrl: true);
        // The conflict is asked in window A, which started the task; window B shows the same task.
        for (int i = 0; i < 400 && !a.Stage.DialogOpen; i++) { a.Frame(); b.Frame(); Thread.Sleep(5); }
        Assert.True(a.Stage.DialogOpen, "A asks");
        b.Frames(5);
        Assert.False(b.Stage.DialogOpen, "B does not");
        Assert.Contains(b.Stage.Ops.Operations, o => o.Kind == OpKind.Copy && o.AwaitingAnswer);
        a.Key(Keys.Enter);   // keep both
        a.Pump(() => Directory.GetFiles(dst).Length == 2, "kept both");
        // B's list follows what the task did.
        b.Pump(() => b.Stage.FilesNames.Count == 2, "B's list shows the new file");
        queue.Dispose();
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
        var frames = new List<double>();
        for (int i = 0; i < 30; i++)
        {
            rig.Stage.Push(new In { Kind = InKind.Key, Key = Keys.PageDown });
            sw.Restart();
            rig.Frame();
            frames.Add(sw.Elapsed.TotalMilliseconds);
        }
        // The median: one frame of a run takes 150-200 ms (a known hitch, bounded below), which made the average swing.
        double per = frames.OrderBy(x => x).ElementAt(frames.Count / 2), worst = frames.Max();
        // Against the same view of a small folder (the glass panels cost the same in both on a CPU surface).
        Assert.True(per - small < (Environment.GetEnvironmentVariable("CI") != null ? 30 : 8), $"{per:0.0} ms a frame (median), {worst:0.0} ms at worst; slow: {rig.Stage.SlowFrame}; small folder {small:0.0} ms");
        Assert.True(worst < (Environment.GetEnvironmentVariable("CI") != null ? 1500 : 500), $"one frame took {worst:0} ms");
    }
}
