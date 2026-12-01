// Explo, MIT License. See LICENSE.
// Spatial workspaces: marks, places, named workspaces and the saved camera. Every test works inside its own
// temporary folders; the state folder is the test run's own (TestState).
using Explo.FileSystem;
using Explo.Indexer;
using Explo.Platform.Windows;
using Explo.Shell;
using Explo.UI;
using Explo.Workspaces;
using SkiaSharp;
using Xunit;

namespace Explo.Tests;

[Collection("spaces")]   // these tests share the run's spaces.json
public sealed class SpacesTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "explo-spaces-" + Guid.NewGuid().ToString("N")[..8]);
    string A => Path.Combine(root, "a");
    string B => Path.Combine(root, "b");

    public SpacesTests()
    {
        foreach (var d in new[] { A, B })
        {
            Directory.CreateDirectory(Path.Combine(d, "inner", "deep"));
            File.WriteAllBytes(Path.Combine(d, "inner", "deep", "one.bin"), new byte[60_000]);
            File.WriteAllBytes(Path.Combine(d, "inner", "two.bin"), new byte[30_000]);
            File.WriteAllBytes(Path.Combine(d, "three.bin"), new byte[90_000]);
        }
    }

    public void Dispose() { try { Directory.Delete(root, true); } catch (IOException) { } }

    [Fact]
    public void Store_keeps_marks_by_path_and_moves_them_with_their_items()
    {
        var file = Path.Combine(root, "spaces.json");
        var s = SpacesStore.Load(file);
        var inner = Path.Combine(A, "inner");
        s.SetMark(inner, new ItemMark(2, " look here "));
        s.SetMark(Path.Combine(inner, "deep", "one.bin"), new ItemMark(4, ""));
        s.SetMark(Path.Combine(A, "three.bin"), new ItemMark(0, ""));      // empty: not kept
        Assert.Equal(2, s.Marks.Count);
        Assert.Equal("look here", s.MarkOf(inner + Path.DirectorySeparatorChar)!.Note);

        s.MoveMarks(inner, Path.Combine(A, "renamed"));
        Assert.Null(s.MarkOf(inner));
        Assert.Equal(2, s.MarkOf(Path.Combine(A, "renamed"))!.Color);
        Assert.Equal(4, s.MarkOf(Path.Combine(A, "renamed", "deep", "one.bin"))!.Color);

        s.AddPlace(new Place { Label = "deep", Root = A, Path = Path.Combine(A, "renamed", "deep"), CamX = 1, CamY = 2, Zoom = 3 });
        s.SaveWorkspace(new NamedWorkspace { Name = "Work", Tabs = { new TabState { Root = A } } });
        s.SaveWorkspace(new NamedWorkspace { Name = "work", Tabs = { new TabState { Root = B } } });   // same name: replaced

        var again = SpacesStore.Load(file);
        Assert.Equal(2, again.Marks.Count);
        Assert.Single(again.Places);
        Assert.Equal(3, again.Places[0].Zoom);
        Assert.Single(again.Workspaces);
        Assert.Equal(B, again.Workspaces[0].Tabs[0].Root);
    }

    sealed class Rig : IDisposable
    {
        public readonly Stage Stage;
        public readonly WorkspaceState State;
        readonly SKSurface surface = SKSurface.Create(new SKImageInfo(1400, 900));
        public Rig(WorkspaceState? state = null, ITrash? trash = null)
        {
            State = state ?? new WorkspaceState();
            Stage = new Stage(new IndexService(), new DefaultShellService(), State, new InProcessClipboard(), trash) { FixedDt = 1 / 60f };
        }
        public void Frames(int n) { for (int i = 0; i < n; i++) { Stage.Frame(surface.Canvas, 1400, 900, surface); Thread.Sleep(2); } }
        public void Pump(Func<bool> until, string what) { for (int i = 0; i < 2000 && !until(); i++) Frames(1); Assert.True(until(), what); }
        public void Dispose() { Stage.Dispose(); surface.Dispose(); }
    }

    [Fact]
    public void A_workspace_reopens_its_tabs_split_and_camera()
    {
        using var rig = new Rig();
        rig.Stage.Scan(A);
        rig.Pump(() => rig.Stage.AllReady, "scan a");
        rig.Stage.OpenTab(B);
        rig.Frames(3);
        rig.Stage.ToggleSplitView();
        rig.Pump(() => rig.Stage.AllReady && rig.Stage.TabCount == 2, "two tabs");
        rig.Stage.SelectByName("two.bin");
        rig.Frames(60);
        var cam = rig.Stage.CameraForTest;
        rig.Stage.SaveWorkspaceForTest("Pair " + root);
        rig.Frames(2);

        // Something else, then back.
        rig.Stage.CloseTabAt(1);
        rig.Frames(3);
        Assert.Equal(1, rig.Stage.TabCount);
        rig.Stage.OpenWorkspaceForTest("Pair " + root);
        rig.Pump(() => rig.Stage.TabCount == 2 && rig.Stage.AllReady, "workspace reopened");
        rig.Frames(5);
        Assert.True(rig.Stage.SplitOn);
        Assert.Equal(B, rig.Stage.TabRoot(rig.Stage.ActiveTabIndex));
        Assert.EndsWith("two.bin", rig.Stage.SelectedPath);
        var back = rig.Stage.CameraForTest;
        Assert.Equal(cam.z, back.z, 6);
        Assert.Equal(cam.x, back.x, 3);
        // The tabs it replaced were kept as the automatic workspace.
        Assert.Contains(rig.Stage.SpacesForTest.Workspaces, w => w.Name.StartsWith("Before switching"));
        rig.Stage.SpacesForTest.DeleteWorkspace("Pair " + root);
    }

    [Fact]
    public void Places_fly_back_and_open_a_tab_when_needed()
    {
        using var rig = new Rig();
        rig.Stage.Scan(A);
        rig.Pump(() => rig.Stage.Ready, "scan a");
        rig.Stage.SelectByName("deep");
        rig.Frames(60);
        var cam = rig.Stage.CameraForTest;
        int before = rig.Stage.SpacesForTest.Places.Count;
        rig.Stage.PinSelectedForTest();
        rig.Frames(2);
        int at = rig.Stage.SpacesForTest.Places.FindIndex(p => p.Path == Path.Combine(A, "inner", "deep"));
        Assert.True(at >= 0);

        rig.Stage.SelectByName("three.bin");
        rig.Frames(60);
        rig.Stage.GoToPlaceForTest(at);
        rig.Frames(90);
        Assert.Equal(Path.Combine(A, "inner", "deep"), rig.Stage.SelectedPath);
        Assert.Equal(cam.z, rig.Stage.CameraForTest.z, 3);

        // A place under a root no tab shows opens a tab there.
        rig.Stage.SpacesForTest.AddPlace(new Place { Label = "b inner", Root = B, Path = Path.Combine(B, "inner") });
        int bi = rig.Stage.SpacesForTest.Places.FindIndex(p => p.Root == B);
        rig.Stage.GoToPlaceForTest(bi);
        rig.Pump(() => rig.Stage.TabCount == 2 && rig.Stage.AllReady, "tab for b");
        rig.Frames(5);
        Assert.Equal(Path.Combine(B, "inner"), rig.Stage.SelectedPath);
        foreach (var p in rig.Stage.SpacesForTest.Places.Where(p => p.Root.StartsWith(root)).ToList()) rig.Stage.SpacesForTest.RemovePlace(p);
        Assert.Equal(before, rig.Stage.SpacesForTest.Places.Count);
    }

    [Fact]
    public void Marks_follow_a_rename_made_in_explo_and_go_back_on_undo()
    {
        using var rig = new Rig(trash: new FreedesktopTrash(Path.Combine(root, ".trash")));
        rig.Stage.Scan(A);
        rig.Pump(() => rig.Stage.Ready, "scan a");
        var inner = Path.Combine(A, "inner");
        rig.Stage.MarkForTest(inner, 3, "keep");
        rig.Frames(2);
        var op = rig.Stage.Ops.Enqueue(OpKind.Rename, new[] { inner }, newName: "kept");
        rig.Pump(() => op.Finished, "rename");
        rig.Frames(5);
        var spaces = rig.Stage.SpacesForTest;
        Assert.Null(spaces.MarkOf(inner));
        Assert.Equal("keep", spaces.MarkOf(Path.Combine(A, "kept"))!.Note);
        var undo = rig.Stage.Ops.UndoLast()!;
        rig.Pump(() => undo.Finished, "undo");
        rig.Frames(5);
        Assert.Equal(3, spaces.MarkOf(inner)!.Color);
        spaces.SetMark(inner, null);
    }

    [Fact]
    public void Tabs_saved_on_exit_keep_their_camera()
    {
        var state = new WorkspaceState();
        (double x, double y, double z) cam;
        using (var rig = new Rig(state))
        {
            rig.Stage.Scan(A);
            rig.Pump(() => rig.Stage.Ready, "scan a");
            rig.Stage.SelectByName("deep");
            rig.Frames(80);
            cam = rig.Stage.CameraForTest;
        }   // Dispose saves the tabs into the state
        Assert.Equal(cam.z, state.Tabs[0].Zoom!.Value, 6);
        using var again = new Rig(state);
        again.Stage.Start(A, restoreTabs: true);
        again.Pump(() => again.Stage.AllReady, "restored");
        again.Frames(5);
        Assert.Equal(cam.z, again.Stage.CameraForTest.z, 6);
        Assert.Equal(cam.x, again.Stage.CameraForTest.x, 3);
    }
}
