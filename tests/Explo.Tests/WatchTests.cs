// Explo, MIT License. See LICENSE.
// Every test changes files only inside its own temporary folder.
using System.Collections.Concurrent;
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

[Collection("measurements")]   // waits a few seconds for system events: not while other tests take every core
public sealed class WatchTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "explo-watch-" + Guid.NewGuid().ToString("N")[..8]);
    readonly ITestOutputHelper log;

    public WatchTests(ITestOutputHelper log) { this.log = log; Directory.CreateDirectory(dir); }
    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    // Paths in the tests are written Windows-style (a\\b); on macOS and Linux the separator is '/'.
    string P(string rel) => Path.Combine(dir, rel.Replace('\\', Path.DirectorySeparatorChar));

    [Fact]
    public void Fold_drops_duplicates_and_pairs_delete_with_create_as_a_move()
    {
        string T(string rel) => Path.Combine(Path.GetTempPath(), "t", rel.Replace('\\', Path.DirectorySeparatorChar));
        var raw = new[]
        {
            new FsChange(ChangeKind.Changed, T("a.txt")),
            new FsChange(ChangeKind.Changed, T("A.TXT")),
            new FsChange(ChangeKind.Deleted, T(@"x\photo.jpg")),
            new FsChange(ChangeKind.Created, T(@"y\photo.jpg")),
            new FsChange(ChangeKind.Created, T(@"y\new.txt")),
        };
        var f = ChangeBatcher.Fold(raw);
        // The two spellings are one file where names ignore case (Windows, macOS), two on Linux.
        Assert.Equal(NameRules.CaseInsensitive ? 1 : 2, f.Count(c => c.Kind == ChangeKind.Changed));
        var move = Assert.Single(f, c => c.Kind == ChangeKind.Renamed);
        Assert.Equal(T(@"x\photo.jpg"), move.OldPath);
        Assert.Equal(T(@"y\photo.jpg"), move.Path);
        Assert.Single(f, c => c.Kind == ChangeKind.Created);
        Assert.DoesNotContain(f, c => c.Kind == ChangeKind.Deleted);
    }

    [Fact]
    public void Batcher_turns_too_many_changes_into_one_rescan()
    {
        var got = new List<IReadOnlyList<FsChange>>();
        string t = Path.Combine(Path.GetTempPath(), "t");
        using var b = new ChangeBatcher(t, got.Add) { MaxBatch = 10, Quiet = TimeSpan.FromHours(1), MaxDelay = TimeSpan.FromHours(1) };
        for (int i = 0; i < 25; i++) b.Add(new FsChange(ChangeKind.Created, Path.Combine(t, $"f{i}")));
        b.Flush();
        var batch = Assert.Single(got);
        var only = Assert.Single(batch);
        Assert.Equal(ChangeKind.Rescan, only.Kind);
    }

    /// <summary>Collects every change a watcher reports; waits until a condition holds.</summary>
    sealed class Collector
    {
        readonly ConcurrentQueue<FsChange> all = new();
        public void Add(IReadOnlyList<FsChange> b) { foreach (var c in b) all.Enqueue(c); }
        public FsChange[] Items => all.ToArray();
        public bool WaitFor(Func<FsChange[], bool> ok, int ms = 5000)
        {
            for (int i = 0; i < ms / 25; i++) { if (ok(Items)) return true; Thread.Sleep(25); }
            return ok(Items);
        }
    }

    void Exercise(IChangeWatcher w)
    {
        var c = new Collector();
        w.Changes += c.Add;
        Directory.CreateDirectory(P("a")); Directory.CreateDirectory(P("b"));
        Assert.True(c.WaitFor(x => x.Any(e => e.Kind == ChangeKind.Created && e.Path == P("b"))), "folder create: " + Dump(c));

        File.WriteAllText(P(@"a\one.txt"), "1");
        Assert.True(c.WaitFor(x => x.Any(e => e.Path == P(@"a\one.txt"))), "file create: " + Dump(c));

        File.Move(P(@"a\one.txt"), P(@"a\two.txt"));
        Assert.True(c.WaitFor(x => x.Any(e => e.Kind == ChangeKind.Renamed && e.Path == P(@"a\two.txt") && e.OldPath == P(@"a\one.txt"))), "rename: " + Dump(c));

        File.Move(P(@"a\two.txt"), P(@"b\two.txt"));
        Assert.True(c.WaitFor(x => x.Any(e => e.Kind == ChangeKind.Renamed && e.Path == P(@"b\two.txt") && e.OldPath == P(@"a\two.txt"))), "move: " + Dump(c));

        File.Delete(P(@"b\two.txt"));
        Assert.True(c.WaitFor(x => x.Any(e => e.Kind == ChangeKind.Deleted && e.Path == P(@"b\two.txt"))), "delete: " + Dump(c));
    }

    static string Dump(Collector c) => string.Join("; ", c.Items.Select(e => $"{e.Kind} {e.OldPath}→{e.Path}"));

    [Fact]
    public void File_system_events_report_create_rename_move_delete()
    {
        using var w = new FileSystemChangeWatcher(dir);
        Exercise(w);
    }

    [Fact]
    public void Usn_journal_reports_create_rename_move_delete_without_elevation()
    {
        if (!OperatingSystem.IsWindows()) return;
        // The temp folder is on an NTFS system drive, which always has a change journal: this must not fall back.
        using var w = new UsnChangeWatcher(dir);
        Exercise(w);
    }

    /// <summary>
    /// The whole path: a scanned Stage, files changed behind its back by "another program", and the map following
    /// with the selected item keeping its id through an external rename, and falling back to its folder when deleted.
    /// </summary>
    [Fact]
    public void Stage_follows_external_changes_and_keeps_the_selection()
    {
        Directory.CreateDirectory(P("docs"));
        File.WriteAllText(P(@"docs\report.txt"), new string('r', 3000));
        File.WriteAllText(P("other.bin"), new string('o', 1000));

        var state = new WorkspaceState { WatchChanges = true };
        IChangeWatcherFactory factory = OperatingSystem.IsWindows() ? new WindowsChangeWatcherFactory() : new DefaultChangeWatcherFactory();
        var stage = new Stage(new IndexService(), new DefaultShellService(), state, new InProcessClipboard(), null, factory) { FixedDt = 1 / 60f };
        using var surface = SKSurface.Create(new SKImageInfo(800, 600));
        void Pump(Func<bool> until, string what)
        {
            for (int i = 0; i < 600 && !until(); i++) { stage.Frame(surface.Canvas, 800, 600, surface); Thread.Sleep(10); }
            Assert.True(until(), what + " | selected " + stage.SelectedPath + " | live changes " + stage.LiveChanges);
        }

        stage.Scan(dir);
        Pump(() => stage.Ready, "scan");
        if (OperatingSystem.IsWindows()) Assert.Equal("USN journal", stage.WatchMethod);
        log.WriteLine("watching with " + stage.WatchMethod + (OperatingSystem.IsWindows() && factory is WindowsChangeWatcherFactory wf && wf.LastFallbackReason != null ? " (journal: " + wf.LastFallbackReason + ")" : ""));
        Assert.NotNull(stage.WatchMethod);

        stage.SelectByName("report.txt");
        Pump(() => stage.SelectedPath == P(@"docs\report.txt"), "select");
        uint id = stage.SelectedId;

        // Renamed by another program: same id, new name, still selected.
        File.Move(P(@"docs\report.txt"), P(@"docs\final.txt"));
        Pump(() => stage.SelectedPath == P(@"docs\final.txt"), "external rename followed");
        Assert.Equal(id, stage.SelectedId);

        // Moved to another folder: still the same item.
        Directory.CreateDirectory(P("archive"));
        File.Move(P(@"docs\final.txt"), P(@"archive\final.txt"));
        Pump(() => stage.SelectedPath == P(@"archive\final.txt"), "external move followed");
        Assert.Equal(id, stage.SelectedId);

        // Its folder is renamed: the item inside keeps its id, at its new path.
        uint folderId = stage.Index!.Find(P("archive"))!.Value;
        Directory.Move(P("archive"), P("vault"));
        Pump(() => stage.SelectedPath == P(@"vault\final.txt"), "folder rename followed");
        Assert.Equal(id, stage.SelectedId);
        Assert.Equal(folderId, stage.Index!.Find(P("vault")));

        // A new file appears and sizes add up.
        File.WriteAllText(P(@"vault\added.txt"), new string('a', 500));
        Pump(() => stage.Index!.Find(P(@"vault\added.txt")) != null, "external create");
        Pump(() => stage.Index!.Size[0] == 3000 + 1000 + 500, "sizes updated");

        // Deleted: the selection falls back to its folder.
        File.Delete(P(@"vault\final.txt"));
        Pump(() => stage.SelectedPath == P("vault"), "selection falls back to the folder");
        Assert.Equal(1000UL + 500UL, stage.Index!.Size[0]);
        Assert.True(stage.LiveChanges > 0);
    }
}
