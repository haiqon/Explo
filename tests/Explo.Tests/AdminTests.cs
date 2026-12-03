// Explo, MIT License. See LICENSE.
// Administrator rights for single tasks. The protocol, the steps and the queue run for real over a pipe inside this
// process; the UAC prompt itself needs a person. "Refused" folders are temporary folders whose permissions deny this
// user, and the test's helper lifts them while it works, as real administrator rights would get past them.
#pragma warning disable CA1416   // every test returns at once on other systems
using System.IO.Pipes;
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

public sealed class AdminTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "explo-admin-" + Guid.NewGuid().ToString("N")[..8]);
    readonly FreedesktopTrash trash;
    readonly List<string> denied = new();

    public AdminTests() { Directory.CreateDirectory(dir); trash = new(Path.Combine(dir, "trash")); }

    public void Dispose()
    {
        foreach (var d in denied) if (Directory.Exists(d)) Deny(d, false);
        try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    string D(string rel) { var p = Path.Combine(dir, rel); Directory.CreateDirectory(p); return p; }
    string F(string rel, string text) { var p = Path.Combine(dir, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); return p; }

    static void Deny(string folder, bool on)
    {
        var info = new DirectoryInfo(folder);
        var acl = info.GetAccessControl();
        var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!,
            FileSystemRights.CreateFiles | FileSystemRights.CreateDirectories | FileSystemRights.DeleteSubdirectoriesAndFiles, AccessControlType.Deny);
        if (on) acl.AddAccessRule(rule); else acl.RemoveAccessRule(rule);
        info.SetAccessControl(acl);
    }

    string Protected(string rel) { var p = D(rel); Deny(p, true); denied.Add(p); return p; }

    /// <summary>A helper on a thread behind a real pipe. It lifts the denials for each step.</summary>
    sealed class PipeHelper(AdminTests t, bool allow = true) : IAdminHelper
    {
        public int Starts, Steps, Disposed;
        public IAdminSession? Start(CancellationToken ct)
        {
            Starts++;
            return allow ? new Wrapped(this, Connect(t.trash, ct), t) : null;
        }

        public static AdminHelper.Session Connect(ITrash trash, CancellationToken ct, bool sameUser = true)
        {
            var name = "explo-admin-test-" + Guid.NewGuid().ToString("N");
            var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            var thread = new Thread(() =>
            {
                using var c = new NamedPipeClientStream(".", name, PipeDirection.InOut);
                c.Connect(5000);
                AdminHelper.Serve(c, trash, sameUser);
            }) { IsBackground = true };
            thread.Start();
            server.WaitForConnection();
            return new AdminHelper.Session(server, ct);
        }

        sealed class Wrapped(PipeHelper h, IAdminSession inner, AdminTests t) : IAdminSession
        {
            public TrashToken? Run(AdminStep step, Action<long>? bytes, CancellationToken ct)
            {
                h.Steps++;
                foreach (var d in t.denied) if (Directory.Exists(d)) Deny(d, false);
                try { return inner.Run(step, bytes, ct); }
                finally { foreach (var d in t.denied) if (Directory.Exists(d)) Deny(d, true); }
            }
            public void Dispose() { h.Disposed++; inner.Dispose(); }
        }
    }

    static async Task<FileOperation> Done(FileOperation op)
    {
        for (int i = 0; i < 1500 && !op.Finished; i++) await Task.Delay(10);
        Assert.True(op.Finished, "finished");
        return op;
    }

    [Fact]
    public async Task A_refused_copy_goes_on_with_one_permission_and_the_helper_ends_with_the_task()
    {
        if (!OperatingSystem.IsWindows()) return;
        var a = F("src/a.txt", "a"); var b = F("src/b.txt", "bb");
        var dst = Protected("dst");
        var offered = new List<bool>();
        var helper = new PipeHelper(this);
        using var q = new FileOperationQueue(trash, new HookPrompts { OnError = (op, _, _) => { offered.Add(op.CanUseAdmin); return Task.FromResult(ErrorChoice.Admin); } }) { AdminHelper = helper };
        var op = await Done(q.Enqueue(OpKind.Copy, new[] { a, b }, dst));
        Assert.Equal(OpState.Done, op.State);
        Assert.Equal(new[] { true }, offered);            // asked once, for the whole task
        Assert.Equal((1, 2, 1), (helper.Starts, helper.Steps, helper.Disposed));
        Assert.Equal("a", File.ReadAllText(Path.Combine(dst, "a.txt")));
        Assert.Equal("bb", File.ReadAllText(Path.Combine(dst, "b.txt")));
        Assert.Equal(3, op.DoneBytes);
        Assert.False(op.CanUseAdmin);
        // The next task has no rights left over: it asks again.
        var again = await Done(q.Enqueue(OpKind.NewFolder, Array.Empty<string>(), dst, "Made"));
        Assert.Equal(OpState.Done, again.State);
        Assert.Equal(2, helper.Starts);
        Assert.True(Directory.Exists(Path.Combine(dst, "Made")));
    }

    [Fact]
    public async Task Declining_the_permission_asks_again_and_skipping_changes_nothing()
    {
        if (!OperatingSystem.IsWindows()) return;
        var a = F("src/a.txt", "a");
        var dst = Protected("dst");
        var helper = new PipeHelper(this, allow: false);
        int asked = 0;
        using var q = new FileOperationQueue(trash, new HookPrompts { OnError = (_, _, _) => Task.FromResult(asked++ == 0 ? ErrorChoice.Admin : ErrorChoice.Skip) }) { AdminHelper = helper };
        var op = await Done(q.Enqueue(OpKind.Move, new[] { a }, dst));
        Assert.Equal(2, asked);
        Assert.Equal(a, Assert.Single(op.Failures).Source);
        Assert.True(File.Exists(a));
        Assert.Empty(Directory.GetFiles(dst));
    }

    [Fact]
    public async Task A_folder_moves_into_and_is_deleted_from_a_protected_folder()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = D("prot"); F("prot/Sub/x.txt", "x"); F("prot/old.txt", "o");
        Deny(folder, true); denied.Add(folder);
        var helper = new PipeHelper(this);
        using var q = new FileOperationQueue(trash, new HookPrompts { OnError = (_, _, _) => Task.FromResult(ErrorChoice.Admin) }) { AdminHelper = helper };
        // Move a folder in from outside: a folder move reports the refusal as an IOException.
        var outside = D("out/Album"); F("out/Album/1.txt", "1");
        var move = await Done(q.Enqueue(OpKind.Move, new[] { outside }, folder));
        Assert.Equal(OpState.Done, move.State);
        Assert.Empty(move.Failures);
        Assert.False(Directory.Exists(outside));
        Assert.Equal("1", File.ReadAllText(Path.Combine(folder, "Album", "1.txt")));
        Assert.True(helper.Starts >= 1);
        var del = await Done(q.Enqueue(OpKind.Delete, new[] { Path.Combine(folder, "Sub") }));
        Assert.Equal(OpState.Done, del.State);
        Assert.False(Directory.Exists(Path.Combine(folder, "Sub")));
    }

    [Fact]
    public async Task A_skipped_rename_records_nothing_to_undo()
    {
        var a = F("src/a.txt", "a");
        if (!OperatingSystem.IsWindows()) return;
        using var q = new FileOperationQueue(trash, new HookPrompts()) { AdminHelper = null };
        FileOperation op;
        using (new FileStream(a, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            op = await Done(q.Enqueue(OpKind.Rename, new[] { a }, newName: "b.txt"));
        Assert.False(op.CanUndo);
        Assert.Empty(op.Results);
        Assert.True(File.Exists(a));
    }

    [Fact]
    public void The_helper_reports_refusals_and_failures_apart_and_stays_usable()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dst = Protected("dst"); var a = F("src/a.txt", "a"); var there = F("src/b.txt", "keep");
        using var s = PipeHelper.Connect(trash, default);
        Assert.Throws<UnauthorizedAccessException>(() => s.Run(new(AdminVerb.CopyFile, a, Path.Combine(dst, "a.txt")), null, default));
        Assert.Throws<IOException>(() => s.Run(new(AdminVerb.CopyFile, a, there), null, default));   // never overwrites
        Assert.Equal("keep", File.ReadAllText(there));
        Assert.Throws<IOException>(() => s.Run(new(AdminVerb.Delete, Path.GetPathRoot(dir)!), null, default));
        Assert.Throws<IOException>(() => s.Run(new(AdminVerb.Delete, "relative"), null, default));
        F("full/x.txt", "x");
        Assert.Throws<IOException>(() => s.Run(new(AdminVerb.DeleteEmptyFolder, Path.Combine(dir, "full")), null, default));
        Assert.True(File.Exists(Path.Combine(dir, "full", "x.txt")));
        // Trash and back, with the token crossing the pipe both ways.
        var token = s.Run(new(AdminVerb.Trash, a), null, default);
        Assert.False(File.Exists(a));
        s.Run(new(AdminVerb.Restore, a, Token: token), null, default);
        Assert.True(File.Exists(a));
        // Another administrator's Recycle Bin is not the user's.
        using var other = PipeHelper.Connect(trash, default, sameUser: false);
        Assert.Throws<IOException>(() => other.Run(new(AdminVerb.Trash, a), null, default));
        Assert.True(File.Exists(a));
    }

    [Fact]
    public void Cancelling_stops_the_helper_and_leaves_no_half_copy()
    {
        if (!OperatingSystem.IsWindows()) return;
        var big = Path.Combine(dir, "big.bin");
        using (var f = File.Create(big)) f.SetLength(2_000_000_000);
        var copy = Path.Combine(dir, "copy.bin");
        using var cts = new CancellationTokenSource();
        using var s = PipeHelper.Connect(trash, default);
        Assert.ThrowsAny<OperationCanceledException>(() => s.Run(new(AdminVerb.CopyFile, big, copy), _ => cts.Cancel(), cts.Token));
        for (int i = 0; i < 1000 && File.Exists(copy); i++) Thread.Sleep(10);
        Assert.False(File.Exists(copy));
        Assert.True(File.Exists(big));
    }

    [Fact]
    public void A_scan_crosses_the_pipe_format_unchanged()
    {
        if (!OperatingSystem.IsWindows() || !NativeScanBackend.Available) return;
        F("tree/a/ж.txt", "12345"); F("tree/b.bin", "1");
        var odd = "bad\ud800name";   // NTFS allows a lone surrogate
        var root = Path.Combine(dir, "tree");
        var raw = NativeScanBackend.ScanRaw(root, 0, null, default);
        raw = raw with { Name = raw.Name.Select((n, i) => n == "b.bin" ? odd : n).ToArray() };
        var ms = new MemoryStream();
        raw.Write(new BinaryWriter(ms)); ms.Position = 0;
        var back = RawScan.Read(new BinaryReader(ms));
        Assert.Equal(raw.Name, back.Name); Assert.Equal(raw.Size, back.Size); Assert.Equal(raw.Parent, back.Parent);
        Assert.Equal(raw.First, back.First); Assert.Equal(raw.Kids, back.Kids); Assert.Equal(raw.Flags, back.Flags);
        var ix = back.ToIndex(root, TimeSpan.Zero);
        Assert.Equal(6ul, ix.Size[0]);
        Assert.NotNull(ix.Find(Path.Combine(root, "a", "ж.txt")));
    }

    sealed class FakeScan(bool allow) : IAdminScan
    {
        public int Calls;
        public bool CanScan(string root) => true;
        public StorageIndex? Scan(string root, IProgress<long>? progress, CancellationToken ct)
        {
            Calls++;
            if (!allow) return null;
            progress?.Report(1);
            var w = NativeScanBackend.ScanRaw(root, 0, null, ct);
            return (w with { Method = (int)ScanMethod.Mft }).ToIndex(root, TimeSpan.Zero);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_fast_scan_replaces_the_map_only_after_the_permission(bool allow)
    {
        if (!OperatingSystem.IsWindows() || !NativeScanBackend.Available) return;
        F("tree/a.txt", "12345");
        var fake = new FakeScan(allow);
        using var surface = SKSurface.Create(new SKImageInfo(1200, 800));
        using var stage = new Stage(new IndexService(), new DefaultShellService(), new WorkspaceState(), new InProcessClipboard(), trash) { FixedDt = 1 / 60f, AdminScan = fake };
        void Pump(Func<bool> until) { for (int i = 0; i < 1500 && !until(); i++) { stage.Frame(surface.Canvas, 1200, 800, surface); Thread.Sleep(4); } Assert.True(until()); }
        stage.Scan(Path.Combine(dir, "tree"));
        Pump(() => stage.Ready);
        var before = stage.Index;
        Assert.True(stage.CanFastScan);
        stage.FastScanForTest();
        if (allow)
        {
            Pump(() => stage.Ready && stage.Index != before);
            Assert.Equal(ScanMethod.Mft, stage.Index!.Method);
            Assert.False(stage.CanFastScan);       // it has been done
        }
        else
        {
            Pump(() => fake.Calls == 1 && stage.CanFastScan);
            Assert.Same(before, stage.Index);
            Assert.True(stage.Ready);
        }
    }

    [Fact]
    public void Explo_starts_with_normal_rights_also_after_a_version_that_saved_the_old_default()
    {
        Assert.False(new WorkspaceState().AlwaysAdmin);
        Assert.False(System.Text.Json.JsonSerializer.Deserialize<WorkspaceState>("{\"RunAsAdmin\":true}")!.AlwaysAdmin);
    }
}
