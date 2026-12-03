// Explo, MIT License. See LICENSE.
// Partial maps, kept scans and the native walk. Everything happens in a temporary folder of the test.
#pragma warning disable CA1416   // Windows-only tests return at once on other systems
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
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

public sealed class ScanTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "explo-scan-" + Guid.NewGuid().ToString("N")[..8]);
    readonly List<string> denied = new();
    string Root => Path.Combine(dir, "tree");
    string State => Path.Combine(dir, "state");

    public ScanTests() => Directory.CreateDirectory(Root);
    public void Dispose()
    {
        foreach (var d in denied) Deny(d, false);
        try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    string F(string rel, int size)
    {
        var p = Path.Combine(Root, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, new byte[size]);
        return p;
    }

    void Deny(string folder, bool on)
    {
        var info = new DirectoryInfo(folder);
        var acl = info.GetAccessControl();
        var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        if (on) { acl.AddAccessRule(rule); denied.Add(folder); } else acl.RemoveAccessRule(rule);
        info.SetAccessControl(acl);
    }

    static StorageIndex Index(string root, params (int Parent, string Name, bool Dir, ulong Size)[] nodes)
    {
        // Nodes are given breadth first, so children lie side by side.
        int n = nodes.Length + 1;
        var parent = new uint[n]; var first = new uint[n]; var kids = new uint[n]; var flags = new uint[n]; var size = new ulong[n]; var name = new string[n];
        parent[0] = StorageIndex.NoParent; flags[0] = StorageIndex.DirFlag; name[0] = root;
        for (int i = 1; i < n; i++)
        {
            var x = nodes[i - 1];
            parent[i] = (uint)x.Parent; name[i] = x.Name; size[i] = x.Size; flags[i] = x.Dir ? StorageIndex.DirFlag : 0;
            if (kids[x.Parent]++ == 0) first[x.Parent] = (uint)i;
        }
        size[0] = (ulong)nodes.Where(x => x.Parent == 0).Sum(x => (long)x.Size);
        return new StorageIndex(root, ScanMethod.Walk, parent, first, kids, flags, size, name);
    }

    // ---------- the index ----------

    [Fact]
    public void Views_of_a_running_scan_keep_ids_and_what_was_removed_stays_away()
    {
        var ix = StorageIndex.ForPartial("R", ScanMethod.Walk);
        ix.MergePartial(Index("R", (0, "a", true, 100), (0, "b.bin", false, 50), (1, "x.bin", false, 60)));
        uint a = ix.ChildByName(0, "a")!.Value, b = ix.ChildByName(0, "b.bin")!.Value;
        Assert.Equal(100ul, ix.Size[a]);                    // the folder's own total: more than what is listed
        ix.Remove(b);
        ix.MergePartial(Index("R", (0, "c", true, 900), (0, "a", true, 300), (0, "b.bin", false, 50), (1, "y.bin", false, 800), (2, "x.bin", false, 60)));
        Assert.Equal(a, ix.ChildByName(0, "a"));
        Assert.Equal(300ul, ix.Size[a]);
        Assert.Null(ix.ChildByName(0, "b.bin"));
        Assert.Equal(new[] { "c", "a" }, ix.ChildIds(0).Select(i => ix.Name[i]));
        Assert.Equal("y.bin", ix.Name[LargestFiles.Find(ix, 0, 1, out bool more)[0]]);
        Assert.True(more);
    }

    [Fact]
    public void A_kept_scan_comes_back_exactly()
    {
        F("a/one.bin", 10); F("a/b/two.bin", 2000); F("ж/日本.txt", 5); F("empty.txt", 0);
        var ix = new ManagedWalkScanner().Scan(Root, null, default);
        ix.Add(0, "bad\ud800name", false, 7);              // NTFS allows a lone surrogate
        ix.Remove(ix.Find(Path.Combine(Root, "a", "one.bin"))!.Value);
        var cache = new IndexCache(State, elevated: false);
        var at = new DateTime(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc);
        Assert.True(cache.Save(ix, at, adminRights: false));
        var back = cache.Load(Root)!;
        Assert.Equal(at, back.TakenUtc);
        Assert.Equal(ix.LiveCount, back.Index.Count);
        Assert.Equal(ix.Size[0], back.Index.Size[0]);
        string[] Paths(StorageIndex i) => Enumerable.Range(0, i.Count).Where(n => i.IsAlive((uint)n)).Select(n => i.PathOf((uint)n) + "|" + i.Size[n] + "|" + i.IsDir((uint)n)).OrderBy(s => s, StringComparer.Ordinal).ToArray();
        Assert.Equal(Paths(ix), Paths(back.Index));
    }

    [Fact]
    public void A_scan_with_administrator_rights_is_not_shown_to_a_program_without_them()
    {
        F("a.bin", 10);
        var ix = new ManagedWalkScanner().Scan(Root, null, default);
        var normal = new IndexCache(State, elevated: false, new Open());
        Assert.True(normal.Save(ix, DateTime.UtcNow, adminRights: true));
        Assert.Null(normal.Load(Root));
        Assert.NotNull(new IndexCache(State, elevated: true, new Open()).Load(Root));
        F("b.bin", 20);
        Assert.True(normal.Save(new ManagedWalkScanner().Scan(Root, null, default), DateTime.UtcNow, adminRights: false));
        Assert.Equal(30ul, normal.Load(Root)!.Index.Size[0]);
        Assert.Equal(10ul, new IndexCache(State, elevated: true, new Open()).Load(Root)!.Index.Size[0]);   // each its own
    }

    sealed class Open : IPrivateFile { public void AdministratorsOnly(string path) { } }

    [Fact]
    public void The_file_of_an_administrator_scan_cannot_be_opened_with_normal_rights()
    {
        if (!OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess) return;
        F("a.bin", 10);
        var cache = new IndexCache(State, elevated: false, new AdminOnlyFile());
        var ix = new ManagedWalkScanner().Scan(Root, null, default);
        Assert.True(cache.Save(ix, DateTime.UtcNow, adminRights: true));
        var file = Assert.Single(Directory.GetFiles(Path.Combine(State, "maps")));
        Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllBytes(file));
        Assert.True(cache.Save(ix, DateTime.UtcNow, adminRights: true));   // and is replaced by the next one
        cache.Clear();
        Assert.Empty(Directory.GetFiles(Path.Combine(State, "maps")));
    }

    [Fact]
    public void A_damaged_snapshot_is_not_used()
    {
        F("a/b.bin", 10); F("c.bin", 3);
        var cache = new IndexCache(State, elevated: false);
        cache.Save(new ManagedWalkScanner().Scan(Root, null, default), DateTime.UtcNow, false);
        var file = Assert.Single(Directory.GetFiles(Path.Combine(State, "maps")));
        var good = File.ReadAllBytes(file);
        File.WriteAllBytes(file, good[..(good.Length / 2)]);
        Assert.Null(cache.Load(Root));
        for (int i = 8; i < good.Length; i += 3)           // anything flipped: refused or read, never a crash
        {
            var bad = (byte[])good.Clone(); bad[i] ^= 0xff;
            File.WriteAllBytes(file, bad);
            cache.Load(Root);
        }
    }

    // ---------- the native walk ----------

    [Fact]
    public void The_native_walk_counts_like_the_managed_one_and_does_not_follow_junctions()
    {
        if (!OperatingSystem.IsWindows() || !NativeScanBackend.Available) return;
        for (int i = 0; i < 300; i++) F($"d{i % 17}/e{i % 5}/f{i}.bin", i * 7);
        using (var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Path.Combine(Root, "loop")}\" \"{Root}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!) p.WaitForExit();
        Assert.True(Directory.Exists(Path.Combine(Root, "loop")));
        var m = new ManagedWalkScanner().Scan(Root, null, default);
        foreach (int threads in new[] { 1, 2, 8 })
        {
            NativeScanBackend.Threads = threads;
            try
            {
                var n = new NativeScanBackend().Scan(Root, null, default);
                Assert.Equal(m.FileCount, n.FileCount);
                Assert.Equal(m.Count, n.Count);
                Assert.Equal(m.Size[0], n.Size[0]);
                Assert.Equal(LargestFiles.Find(m, 0, 50, out _).Select(i => m.PathOf(i)), LargestFiles.Find(n, 0, 50, out _).Select(i => n.PathOf(i)));
                Assert.Equal(0, n.Denied);
                Assert.Equal(0, n.ChildCount(n.Find(Path.Combine(Root, "loop"))!.Value));
            }
            finally { NativeScanBackend.Threads = 0; }
        }
        Directory.Delete(Path.Combine(Root, "loop"));      // the link, not what it points to
    }

    [Fact]
    public void Folders_without_access_are_counted_and_their_contents_are_not()
    {
        if (!OperatingSystem.IsWindows() || !NativeScanBackend.Available) return;
        F("open/a.bin", 10); F("shut/b.bin", 500);
        Deny(Path.Combine(Root, "shut"), true);
        var n = new NativeScanBackend().Scan(Root, null, default);
        Assert.Equal(1, n.Denied);
        Assert.Equal(10ul, n.Size[0]);
        Assert.Null(n.Find(Path.Combine(Root, "shut", "b.bin")));
    }

    [Fact]
    public async Task A_root_that_is_gone_is_an_error_and_not_an_empty_map()
    {
        var gone = Path.Combine(dir, "pulled");
        Directory.CreateDirectory(gone);
        var svc = new IndexService(new IScanBackend[] { new Fake { Work = (_, _, _) => { Directory.Delete(gone); throw new IOException("device gone"); } } });
        var ex = await Assert.ThrowsAsync<IOException>(() => svc.ScanAsync(gone));
        Assert.Equal("device gone", ex.Message);
    }

    // ---------- the map ----------

    /// <summary>A scanner the test leads: what it shows meanwhile and when it ends.</summary>
    sealed class Fake : IPartialScanBackend
    {
        public Func<string, Action<StorageIndex>?, CancellationToken, StorageIndex> Work = null!;
        public string Name => "test";
        public bool CanScan(string root) => true;
        public StorageIndex Scan(string root, IProgress<long>? progress, CancellationToken ct) => Scan(root, progress, null, ct);
        public StorageIndex Scan(string root, IProgress<long>? progress, Action<StorageIndex>? partial, CancellationToken ct) => Work(root, partial, ct);
    }

    (Stage Stage, Action<Func<bool>> Pump, SKSurface Surface) Open1(IScanBackend scan, IChangeWatcherFactory? watch = null)
    {
        var surface = SKSurface.Create(new SKImageInfo(1200, 800));
        var stage = new Stage(new IndexService(new[] { scan }), new DefaultShellService(), new WorkspaceState { WatchChanges = watch != null }, new InProcessClipboard(),
                              new FreedesktopTrash(Path.Combine(dir, "trash")), watch)
        { FixedDt = 1 / 60f, AdminScan = null, Maps = new IndexCache(State, elevated: false), SnapshotMinItems = 1 };
        void Pump(Func<bool> until) { for (int i = 0; i < 2500 && !until(); i++) { stage.Frame(surface.Canvas, 1200, 800, surface); Thread.Sleep(4); } Assert.True(until()); }
        return (stage, Pump, surface);
    }

    StorageIndex Walk() => new ManagedWalkScanner().Scan(Root, null, default);

    [Fact]
    public void The_map_and_the_largest_files_show_while_the_scan_runs_and_are_replaced_when_it_ends()
    {
        F("big/movie.bin", 5000); F("small/note.txt", 10);
        using var go = new ManualResetEventSlim();
        var fake = new Fake { Work = (root, partial, ct) => { partial!(Index(root, (0, "big", true, 5000), (1, "movie.bin", false, 5000))); go.Wait(ct); return Walk(); } };
        var (stage, pump, surface) = Open1(fake);
        using (surface) using (stage)
        {
            stage.Scan(Root);
            pump(() => stage.Index != null);
            Assert.False(stage.Ready);
            Assert.True(stage.Index!.Partial);
            Assert.Equal("movie.bin", stage.Index.Name[LargestFiles.Find(stage.Index, 0, 10, out _)[0]]);
            stage.SelectByName("movie.bin");
            pump(() => stage.SelectedPath == Path.Combine(Root, "big", "movie.bin"));
            go.Set();
            pump(() => stage.Ready);
            Assert.False(stage.Index!.Partial);
            Assert.Equal(5010ul, stage.Index.Size[0]);
            Assert.Equal(Path.Combine(Root, "big", "movie.bin"), stage.SelectedPath);
        }
    }

    [Fact]
    public void A_stopped_scan_leaves_the_partial_map_and_is_not_kept()
    {
        F("big/movie.bin", 5000);
        var fake = new Fake { Work = (root, partial, ct) => { partial!(Index(root, (0, "big", true, 5000))); ct.WaitHandle.WaitOne(); ct.ThrowIfCancellationRequested(); return Walk(); } };
        var (stage, pump, surface) = Open1(fake);
        using (surface) using (stage)
        {
            stage.Scan(Root);
            pump(() => stage.Index != null);
            stage.StopScanForTest();
            pump(() => stage.Ready);
            Assert.True(stage.Index!.Partial);
            Assert.Null(stage.Maps.Load(Root));
            fake.Work = (_, _, _) => Walk();
            stage.Scan(Root);                                // and can be scanned again
            pump(() => stage.Ready && !stage.Index!.Partial);
        }
    }

    [Fact]
    public void A_second_opening_shows_the_kept_scan_at_once_then_what_is_really_there()
    {
        F("big/movie.bin", 5000); F("shut/secret.bin", 700); var old = F("small/old.txt", 10);
        var (one, pump1, s1) = Open1(new Fake { Work = (_, _, _) => Walk() });
        using (s1) using (one)
        {
            one.Scan(Root);
            pump1(() => one.Ready);
            pump1(() => one.Maps.Load(Root) != null);
        }
        File.Delete(old);
        bool deny = OperatingSystem.IsWindows();
        if (deny) Deny(Path.Combine(Root, "shut"), true);
        File.Move(Path.Combine(Root, "big", "movie.bin"), Path.Combine(Root, "small", "movie.bin"));

        using var go = new ManualResetEventSlim();
        var (two, pump2, s2) = Open1(new Fake { Work = (_, partial, ct) => { Assert.Null(partial); go.Wait(ct); return Walk(); } });
        using (s2) using (two)
        {
            two.Scan(Root);
            pump2(() => two.Index != null);
            Assert.False(two.Ready);
            Assert.NotNull(two.SnapshotAt);
            Assert.NotNull(two.Index!.Find(old));            // as it was
            go.Set();
            pump2(() => two.Ready);
            Assert.Null(two.SnapshotAt);
            Assert.Null(two.Index!.Find(old));
            Assert.Null(two.Index.Find(Path.Combine(Root, "big", "movie.bin")));
            Assert.NotNull(two.Index.Find(Path.Combine(Root, "small", "movie.bin")));
            if (deny) Assert.Null(two.Index.Find(Path.Combine(Root, "shut", "secret.bin")));
        }
    }

    sealed class Watch : IChangeWatcherFactory, IChangeWatcher
    {
        public string Root { get; private set; } = "";
        public string Method => "test";
        public event Action<IReadOnlyList<FsChange>>? Changes;
        public IChangeWatcher Create(string root) { Root = root; return this; }
        public void Tell(params FsChange[] c) => Changes?.Invoke(c);
        public void Dispose() { }
    }

    [Fact]
    public void Changes_reach_the_kept_map_while_it_is_checked_and_folders_changed_later_are_read_first_next_time()
    {
        F("a/1.bin", 10); F("b/2.bin", 20);
        var watch = new Watch();
        var (one, pump1, s1) = Open1(new Fake { Work = (_, _, _) => Walk() }, watch);
        using (s1) using (one)
        {
            one.Scan(Root);
            pump1(() => one.Ready);
            pump1(() => one.Maps.Load(Root) != null);
            var made = F("a/3.bin", 30);
            watch.Tell(new FsChange(ChangeKind.Created, made));
            pump1(() => one.Index!.Find(made) != null);
        }
        // Closed: the folder is noted beside the snapshot.
        Assert.Contains(Path.Combine(Root, "a"), one.Maps.Load(Root)!.Changed);

        using var go = new ManualResetEventSlim();
        var (two, pump2, s2) = Open1(new Fake { Work = (_, _, ct) => { var early = Walk(); go.Wait(ct); return early; } }, watch);
        using (s2) using (two)
        {
            two.Scan(Root);
            pump2(() => two.Index?.Find(Path.Combine(Root, "a", "3.bin")) != null);   // before the scan ends
            Assert.False(two.Ready);
            string from = Path.Combine(Root, "b", "2.bin"), to = Path.Combine(Root, "a", "2.bin");
            Thread.Sleep(100);                              // the scan has passed these folders by now
            File.Move(from, to);
            watch.Tell(new FsChange(ChangeKind.Renamed, to, from, false));
            pump2(() => two.Index!.Find(to) != null && two.Index.Find(from) == null);
            Assert.False(two.Ready);
            go.Set();
            pump2(() => two.Ready && two.Index!.Find(to) != null && two.Index.Find(from) == null);   // and the scan's index gets it too
            Assert.Equal(60ul, two.Index!.Size[0]);
        }
    }
}
