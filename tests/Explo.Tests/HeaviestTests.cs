// Explo, MIT License. See LICENSE.
// "Heaviest files" of the map on a headless Stage: the order, files of the same name, preview states, the move to the
// other pane through the shared queue (conflict, partial failure and retry, a fixed destination), and the journal.
// Every test works inside its own temporary folder.
using Explo.Core;
using Explo.FileSystem;
using Explo.Indexer;
using Explo.Platform.Windows;
using Explo.Shell;
using Explo.StorageEngine;
using Explo.UI;
using Explo.Workspaces;
using SkiaSharp;
using Xunit;

namespace Explo.Tests;

[Collection("measurements")]   // draws a full card every frame in software: alone, so timing-sensitive tests are not starved
public sealed class HeaviestTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "explo-heavy-" + Guid.NewGuid().ToString("N")[..8]);
    readonly string map, dst, other;
    readonly Stage stage;
    readonly SKSurface surface = SKSurface.Create(new SKImageInfo(1500, 950));
    readonly InProcessClipboard clip = new();

    public HeaviestTests()
    {
        map = Path.Combine(dir, "map"); dst = Path.Combine(dir, "dst"); other = Path.Combine(dir, "other");
        Directory.CreateDirectory(dst); Directory.CreateDirectory(other);
        F("a/video.bin", 900_000); F("b/deep/video.bin", 700_000); F("b/photo.bin", 500_000); F("small.txt", 10); F("c/mid.bin", 300_000);
        stage = new Stage(new IndexService(), new DefaultShellService(), new WorkspaceState(), clip, new FreedesktopTrash(Path.Combine(dir, "trash"))) { FixedDt = 1 / 60f };
        stage.Scan(map);
        Pump(() => stage.Ready, "scanned");
    }

    string F(string rel, int size)
    {
        var p = Path.Combine(map, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, new byte[size]);
        return p;
    }

    string M(string rel) => Path.Combine(map, rel.Replace('/', Path.DirectorySeparatorChar));

    public void Dispose()
    {
        stage.Dispose(); surface.Dispose();
        try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    void Frames(int n) { for (int i = 0; i < n; i++) { stage.Frame(surface.Canvas, 1500, 950, surface); Thread.Sleep(2); } }
    void Pump(Func<bool> until, string what, int max = 2500)
    {
        for (int i = 0; i < max && !until(); i++) { stage.Frame(surface.Canvas, 1500, 950, surface); Thread.Sleep(4); }
        Assert.True(until(), what);
    }
    void Key(Keys k, bool ctrl = false, bool shift = false) { stage.Push(new In { Kind = InKind.Key, Key = k, Ctrl = ctrl, Shift = shift }); Frames(3); }

    /// <summary>A two-pane Files tab (left: other, active; right: dst), then back to the map and its list.</summary>
    void OpenWithDual()
    {
        stage.OpenFilesTab(other);
        Pump(() => stage.FilesLocation == other && !stage.FilesBusy, "files tab");
        stage.FilesToggleDualForTest();
        Pump(() => stage.FilesDual, "two panes");
        stage.FilesNavigate(dst);
        Pump(() => stage.FilesLocation == dst && !stage.FilesBusy, "right pane");
        Key(Keys.F6);
        Assert.Equal(other, stage.FilesLocation);
        stage.ShowTabAt(0);
        Frames(3);
        OpenList();
    }

    void OpenList()
    {
        stage.OpenHeaviestForTest();
        Pump(() => stage.HeaviestOpen && !stage.HeaviestBusy && stage.HeaviestPaths.Count > 0, "list");
        Frames(40);   // the card has opened
    }

    void Done() => Pump(() => stage.Ops.Operations.Count > 0 && stage.Ops.Operations.All(o => o.Finished), "operations finished");

    [Fact]
    public void The_largest_files_come_in_order_whatever_folder_they_are_in()
    {
        var index = stage.Index!;
        var found = LargestFiles.Find(index, 0, 3, out bool more);
        Assert.True(more);
        Assert.Equal(new[] { M("a/video.bin"), M("b/deep/video.bin"), M("b/photo.bin") }, found.Select(index.PathOf));
        // Against a plain sort, on a tree with many files, equal and zero sizes.
        var rnd = new Random(5);
        var big = Path.Combine(dir, "many");
        for (int i = 0; i < 300; i++)
        {
            var d = Path.Combine(big, (i % 7).ToString(), (i % 3).ToString());
            Directory.CreateDirectory(d);
            File.WriteAllBytes(Path.Combine(d, i + ".bin"), new byte[rnd.Next(0, 40)]);
        }
        var ix2 = new ManagedWalkScanner().Scan(big, null, default);
        var sizes = LargestFiles.Find(ix2, 0, 100, out _).Select(i => ix2.Size[i]).ToArray();
        var want = Enumerable.Range(0, ix2.Count).Where(i => !ix2.IsDir((uint)i)).Select(i => ix2.Size[i]).OrderByDescending(s => s).Take(100).ToArray();
        Assert.Equal(want, sizes);
        Assert.Equal(Enumerable.Range(0, ix2.Count).Count(i => !ix2.IsDir((uint)i) && ix2.Size[i] > 0), LargestFiles.Find(ix2, 0, 100_000, out more).Count);
        Assert.False(more);
    }

    [Fact]
    public void List_selects_opens_quick_look_and_shows_in_files()
    {
        OpenList();
        Assert.Equal(new[] { M("a/video.bin"), M("b/deep/video.bin"), M("b/photo.bin"), M("c/mid.bin"), M("small.txt") }, stage.HeaviestPaths);
        Key(Keys.Down); Key(Keys.Down); Key(Keys.Down, shift: true);
        Assert.Equal(new[] { M("b/deep/video.bin"), M("b/photo.bin") }, stage.HeaviestSelection.OrderByDescending(p => new FileInfo(p).Length));
        Key(Keys.Space);
        Assert.Equal(M("b/photo.bin"), stage.QuickLookPath);
        Key(Keys.Left);
        Assert.Equal(M("b/deep/video.bin"), stage.QuickLookPath);
        Assert.Equal(new[] { M("b/deep/video.bin") }, stage.HeaviestSelection);
        Key(Keys.Escape);
        Pump(() => stage.QuickLookPath == null, "quick look closed");
        Assert.True(stage.HeaviestOpen);
        // Closing keeps the list and its selection for the next time.
        Key(Keys.Escape);
        Assert.False(stage.HeaviestOpen);
        OpenList();
        Assert.Equal(new[] { M("b/deep/video.bin") }, stage.HeaviestSelection);
        // A file that went away is said to be gone.
        stage.HeaviestSelectForTest(M("c/mid.bin"));
        Frames(5);
        Assert.False(stage.HeaviestFocusGone);
        File.Delete(M("c/mid.bin"));
        Pump(() => stage.HeaviestFocusGone || !stage.HeaviestPaths.Contains(M("c/mid.bin")), "noticed");

        stage.RevealInFiles(M("b/deep/video.bin"));
        Pump(() => stage.FilesLocation == M("b/deep") && stage.FilesSelection.SequenceEqual(new[] { M("b/deep/video.bin") }), "shown in Files");
    }

    [Fact]
    public void Moves_to_the_other_pane_and_updates_the_list_the_pane_and_the_map()
    {
        OpenWithDual();
        Pump(() => stage.HeaviestDestinationForTest is { Problem: null }, "destination checked");
        Assert.Equal(dst, stage.HeaviestDestinationForTest.Path);
        ulong before = stage.Index!.Size[0];
        stage.HeaviestSelectForTest(M("a/video.bin"), M("b/photo.bin"));
        Frames(2);
        stage.HeaviestMoveForTest();
        Frames(2);
        // The destination was fixed: the pane going elsewhere changes nothing.
        stage.ShowTabAt(1); Frames(2); Key(Keys.F6);
        stage.FilesNavigate(dir);
        Done();
        Assert.True(File.Exists(Path.Combine(dst, "video.bin")) && File.Exists(Path.Combine(dst, "photo.bin")));
        Assert.False(File.Exists(M("a/video.bin")));
        Assert.Equal(dst, stage.Ops.Operations[^1].TargetDir);
        stage.FilesNavigate(dst);
        Pump(() => stage.FilesNames.Contains("video.bin") && stage.FilesNames.Contains("photo.bin"), "the pane shows them");

        stage.ShowTabAt(0); Frames(2);
        Pump(() => stage.Index!.Size[0] == before - 1_400_000, "the map's sizes follow");
        OpenList();
        Assert.Equal(new[] { M("b/deep/video.bin"), M("c/mid.bin"), M("small.txt") }, stage.HeaviestPaths);
    }

    [Fact]
    public void Two_files_of_one_name_ask_about_the_conflict_and_both_can_be_kept()
    {
        OpenWithDual();
        Pump(() => stage.HeaviestDestinationForTest is { Problem: null }, "destination checked");
        stage.HeaviestSelectForTest(M("a/video.bin"), M("b/deep/video.bin"));
        Frames(2);
        stage.HeaviestMoveForTest();
        Pump(() => stage.DialogCount > 0, "the second one asks");
        // Nothing is lost while it waits: one moved, the other still in its folder.
        Assert.Equal(1, new[] { M("a/video.bin"), M("b/deep/video.bin") }.Count(File.Exists));
        stage.AnswerDialogForTest(L.T("Keep both"));
        Done();
        Assert.Equal(new long[] { 700_000, 900_000 }, Directory.GetFiles(dst).Select(f => new FileInfo(f).Length).OrderBy(x => x));
        Pump(() => stage.HeaviestPaths.Count == 3, "both left the list");
    }

    [Fact]
    public void A_partial_failure_keeps_the_rest_listed_and_retry_moves_only_it()
    {
        if (!OperatingSystem.IsWindows()) return;
        OpenWithDual();
        Pump(() => stage.HeaviestDestinationForTest is { Problem: null }, "destination checked");
        stage.HeaviestSelectForTest(M("a/video.bin"), M("b/photo.bin"));
        Frames(2);
        FileOperation op;
        using (new FileStream(M("b/photo.bin"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            stage.HeaviestMoveForTest();
            Pump(() => stage.DialogCount > 0, "the locked file asks");
            stage.AnswerDialogForTest(L.T("Skip"));
            Done();
            op = stage.Ops.Operations[^1];
            Assert.True(op.HasFailures);
            Pump(() => !stage.HeaviestPaths.Contains(M("a/video.bin")), "the moved file left the list");
            Assert.Contains(M("b/photo.bin"), stage.HeaviestPaths);
        }
        var moved = File.GetLastWriteTimeUtc(Path.Combine(dst, "video.bin"));
        Assert.Equal(new[] { M("b/photo.bin") }, stage.RetryFailedForTest(op)!.Sources);
        Done();
        Pump(() => !stage.HeaviestPaths.Contains(M("b/photo.bin")), "and then the other");
        Assert.Equal(new[] { "photo.bin", "video.bin" }, Directory.GetFiles(dst).Select(Path.GetFileName).OrderBy(x => x));
        Assert.Equal(moved, File.GetLastWriteTimeUtc(Path.Combine(dst, "video.bin")));
    }

    [Fact]
    public void Without_a_second_pane_the_destination_is_picked_and_the_selection_waits()
    {
        OpenList();
        Assert.Null(stage.HeaviestDestinationForTest.Path);
        stage.HeaviestSelectForTest(M("b/photo.bin"), M("c/mid.bin"));
        Frames(2);
        stage.HeaviestPickForTest();
        Pump(() => stage.HeaviestPicking && stage.IsFilesTab && stage.FilesDual && !stage.FilesBusy, "a two-pane tab to pick in");
        stage.FilesNavigate(dst);
        Pump(() => stage.FilesLocation == dst && !stage.FilesBusy, "picked");
        stage.HeaviestPickedForTest(move: false);
        Pump(() => stage.HeaviestOpen && stage.HeaviestDestinationForTest is { Problem: null }, "back in the list");
        Assert.Equal(dst, stage.HeaviestDestinationForTest.Path);
        Assert.Equal(2, stage.HeaviestSelection.Count);
        stage.HeaviestMoveForTest();
        Done();
        Assert.Equal(new[] { "mid.bin", "photo.bin" }, Directory.GetFiles(dst).Select(Path.GetFileName).OrderBy(x => x));
    }

    [Fact]
    public void Folder_access_is_asked_without_writing()
    {
        if (!OperatingSystem.IsWindows()) return;
        var before = Directory.GetLastWriteTimeUtc(dst);
        var access = new WindowsFolderAccess();
        Assert.True(access.CanAddFiles(dst));
        Assert.Equal(before, Directory.GetLastWriteTimeUtc(dst));
        Assert.False(access.CanAddFiles(Path.Combine(dir, "nope")));
        if (!Elevation.IsElevated) Assert.False(access.CanAddFiles(Environment.GetFolderPath(Environment.SpecialFolder.Windows)));
    }

    [Fact]
    public void Pasted_cut_files_leave_the_clipboard_and_the_journal_tells_about_the_paste()
    {
        stage.OpenFilesTab(dst);
        Pump(() => stage.FilesLocation == dst && !stage.FilesBusy, "files tab");
        clip.SetFiles(new[] { M("small.txt") }, cut: true);
        Key(Keys.V, ctrl: true);
        Done();
        Assert.True(File.Exists(Path.Combine(dst, "small.txt")));
        Assert.Null(clip.GetFiles());
        // Something copied meanwhile is not thrown away.
        clip.SetFiles(new[] { M("c/mid.bin") }, cut: false);
        clip.Clear(clip.Sequence - 1);
        Assert.NotNull(clip.GetFiles());
        Frames(3);
        DiagLog.Flush();
        var log = File.ReadAllText(DiagLog.FilePath);
        Assert.Contains("[paste]", log);
        Assert.Contains(M("small.txt"), log);
        Assert.Contains("Move to \"" + dst + "\": Done, done 1", log);
    }
}
