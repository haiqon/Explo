// Explo, MIT License. See LICENSE.
// Smart cleanup rules and the cleanup card. Every test works inside its own temporary folder (and trash).
using Explo.Analytics;
using Explo.FileSystem;
using Explo.Indexer;
using Explo.Shell;
using Explo.StorageEngine;
using Explo.UI;
using Explo.Workspaces;
using SkiaSharp;
using Xunit;

namespace Explo.Tests;

public sealed class CleanupTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "explo-clean-" + Guid.NewGuid().ToString("N")[..8]);
    string Work => Path.Combine(root, "work");

    public CleanupTests()
    {
        void F(string rel, int bytes = 100, int daysOld = 0)
        {
            var p = Path.Combine(Work, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, new byte[bytes]);
            if (daysOld > 0) File.SetLastWriteTime(p, DateTime.Now.AddDays(-daysOld));
        }
        F("web/package.json"); F("web/node_modules/left-pad/index.js", 5000); F("web/node_modules/left-pad/package.json");
        F("lonely/node_modules/x.js");                       // no package.json beside it: not offered
        F("app/App.csproj"); F("app/bin/Debug/App.dll", 8000); F("app/obj/project.assets.json", 3000);
        F("photos/bin/keep.jpg", 900);                        // a "bin" folder that is not build output
        F("py/__pycache__/m.cpython-312.pyc", 700);
        F("pics/Thumbs.db", 400); F("mac/.DS_Store", 60);
        F("t/old.tmp", 300, daysOld: 10); F("t/new.tmp", 300);
        F("crash/app.dmp", 2000, daysOld: 30);
        F("logs/old.log", 500, daysOld: 40); F("logs/today.log", 500);
        F("Downloads/setup.msi", 1500, daysOld: 60); F("Downloads/fresh.exe", 1500);
        F("repo/.git/objects/ab/cdef", 1000); F("repo/.git/index.tmp", 10, daysOld: 20);
        F("docs/~$report.docx", 162);
        Directory.CreateDirectory(Path.Combine(Work, "empty", "inner"));
    }

    public void Dispose() { try { Directory.Delete(root, true); } catch (IOException) { } }

    [Fact]
    public void Rules_find_what_can_go_and_leave_the_rest()
    {
        var ix = new ManagedWalkScanner().Scan(Work, null, default);
        var cats = CleanupScanner.Scan(ix, 0, DateTime.Now, default).ToDictionary(c => c.Id);
        string[] Rel(string id) => cats[id].Items.Select(i => Path.GetRelativePath(Work, ix.PathOf(i)).Replace('\\', '/')).OrderBy(x => x, StringComparer.Ordinal).ToArray();

        Assert.Equal(new[] { "web/node_modules" }, Rel("node_modules"));
        Assert.Equal(5100ul, cats["node_modules"].Bytes);
        Assert.Equal(new[] { "app/bin", "app/obj" }, Rel("dotnet-build"));
        Assert.Equal(new[] { "py/__pycache__" }, Rel("python-cache"));
        Assert.Equal(new[] { "mac/.DS_Store", "pics/Thumbs.db" }, Rel("os-junk"));
        Assert.Equal(new[] { "t/old.tmp" }, Rel("temp"));
        Assert.Equal(new[] { "crash/app.dmp" }, Rel("dumps"));
        Assert.Equal(new[] { "logs/old.log" }, Rel("logs"));
        Assert.Equal(new[] { "Downloads/setup.msi" }, Rel("installers"));
        Assert.Equal(new[] { "docs/~$report.docx" }, Rel("office-locks"));
        Assert.Equal(new[] { "empty/inner" }, Rel("empty"));
        // Never offered: a bin that is not build output, node_modules without a package.json, anything in .git.
        var all = cats.Values.SelectMany(c => c.Items).Select(i => ix.PathOf(i)).ToArray();
        Assert.DoesNotContain(all, p => p.Contains("photos") || p.Contains("lonely") || p.Contains(".git"));
        // Only junk and caches start checked.
        Assert.True(cats["os-junk"].DefaultOn && cats["temp"].DefaultOn && cats["python-cache"].DefaultOn);
        Assert.False(cats["node_modules"].DefaultOn || cats["logs"].DefaultOn || cats["installers"].DefaultOn || cats["empty"].DefaultOn);
    }

    sealed class Rig : IDisposable
    {
        public readonly Stage Stage;
        readonly SKSurface surface = SKSurface.Create(new SKImageInfo(1400, 900));
        public Rig(ITrash trash) { Stage = new Stage(new IndexService(), new DefaultShellService(), new WorkspaceState(), new InProcessClipboard(), trash) { FixedDt = 1 / 60f }; }
        public void Frames(int n) { for (int i = 0; i < n; i++) { Stage.Frame(surface.Canvas, 1400, 900, surface); Thread.Sleep(2); } }
        public void Open(string work)
        {
            Stage.Scan(work);
            for (int i = 0; i < 1500 && !Stage.Ready; i++) Frames(1);
            Stage.CleanupForShot();
            for (int i = 0; i < 1500 && (Stage.CleanupBusy || Stage.CleanupCategories.Count == 0); i++) Frames(1);
        }
        public void Dispose() { Stage.Dispose(); surface.Dispose(); }
    }

    [Fact]
    public void The_card_moves_checked_categories_to_the_trash_and_undo_restores_them()
    {
        using var rig = new Rig(new FreedesktopTrash(Path.Combine(root, ".trash")));
        rig.Open(Work);
        var on = rig.Stage.CleanupCategories.Where(c => c.On).Select(c => c.Id).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "dumps", "office-locks", "os-junk", "python-cache", "temp" }, on);

        // Safe categories only: no question asked.
        rig.Stage.CleanupRemoveForTest();
        rig.Frames(3);
        var op = rig.Stage.Ops.Operations.Single();
        for (int i = 0; i < 500 && !op.Finished; i++) rig.Frames(1);
        Assert.Equal(OpState.Done, op.State);
        Assert.False(File.Exists(Path.Combine(Work, "pics", "Thumbs.db")));
        Assert.False(Directory.Exists(Path.Combine(Work, "py", "__pycache__")));
        Assert.False(File.Exists(Path.Combine(Work, "t", "old.tmp")));
        Assert.True(File.Exists(Path.Combine(Work, "t", "new.tmp")));
        Assert.True(Directory.Exists(Path.Combine(Work, "web", "node_modules")));   // not checked
        Assert.All(rig.Stage.CleanupCategories.Where(c => on.Contains(c.Id)), c => Assert.Equal(0, c.Items));

        var undo = rig.Stage.Ops.UndoLast()!;
        for (int i = 0; i < 500 && !undo.Finished; i++) rig.Frames(1);
        Assert.Equal(OpState.Done, undo.State);
        Assert.True(File.Exists(Path.Combine(Work, "pics", "Thumbs.db")));
        Assert.True(File.Exists(Path.Combine(Work, "py", "__pycache__", "m.cpython-312.pyc")));
    }

    [Fact]
    public void Rebuildable_categories_ask_first()
    {
        using var rig = new Rig(new FreedesktopTrash(Path.Combine(root, ".trash")));
        rig.Open(Work);
        foreach (var c in rig.Stage.CleanupCategories.Where(c => c.On)) rig.Stage.CleanupToggleForTest(c.Id);
        rig.Stage.CleanupToggleForTest("node_modules");
        rig.Stage.CleanupRemoveForTest();
        rig.Frames(5);
        // A confirmation is open; nothing was queued yet. Escape answers no.
        Assert.Empty(rig.Stage.Ops.Operations);
        Assert.True(rig.Stage.DialogOpen);
        rig.Stage.Push(new In { Kind = InKind.Key, Key = Keys.Escape });
        rig.Frames(5);
        Assert.False(rig.Stage.DialogOpen);
        Assert.Empty(rig.Stage.Ops.Operations);
        Assert.True(Directory.Exists(Path.Combine(Work, "web", "node_modules")));
    }
}
