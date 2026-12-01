// Explo, MIT License. See LICENSE.
// The duplicate finder and its card. Every test works inside its own temporary folder (and trash folder).
using System.Runtime.InteropServices;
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

public sealed class DuplicateTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "explo-dupes-" + Guid.NewGuid().ToString("N")[..8]);

    public DuplicateTests() { Directory.CreateDirectory(root); }
    public void Dispose() { try { Directory.Delete(root, true); } catch (IOException) { } }

    string F(string rel, byte[] data)
    {
        var p = Path.Combine(root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, data);
        return p;
    }

    static byte[] Bytes(int n, int seed) { var b = new byte[n]; new Random(seed).NextBytes(b); return b; }

    /// <summary>a.bin = b/a-copy.bin = c/deep/a.bin (100 KB); same size but other contents: other.bin;
    /// big1/big2 equal 200 KB; big3 differs from them only in the middle (edges equal); small text pair.</summary>
    void Fixture()
    {
        var a = Bytes(100_000, 1);
        F("a.bin", a); F("b/a-copy.bin", a); F("c/deep/a.bin", a);
        F("other.bin", Bytes(100_000, 2));
        var big = Bytes(200_000, 3);
        F("big1.dat", big); F("big2.dat", big);
        var mid = (byte[])big.Clone(); mid[100_000] ^= 0xFF;
        F("big3.dat", mid);
        F("notes.txt", "same words"u8.ToArray()); F("b/notes.txt", "same words"u8.ToArray());
        F("empty1", Array.Empty<byte>()); F("empty2", Array.Empty<byte>());
    }

    static IEnumerable<DuplicateCandidate> Candidates(StorageIndex ix)
    {
        for (uint i = 1; i < ix.Count; i++)
            if (ix.IsAlive(i) && !ix.IsDir(i)) yield return new DuplicateCandidate(i, ix.PathOf(i), (long)ix.Size[i]);
    }

    [Fact]
    public void Finds_identical_contents_only()
    {
        Fixture();
        var ix = new ManagedWalkScanner().Scan(root, null, default);
        var phases = new List<string>();
        var r = DuplicateFinder.Find(Candidates(ix), 1, null, new Progress(p => { lock (phases) phases.Add(p.Phase); }), default);
        var groups = r.Groups.Select(g => g.Files.Select(f => Path.GetRelativePath(root, f.Path)).OrderBy(x => x).ToArray()).ToList();
        Assert.Equal(3, r.Groups.Count);
        Assert.Contains(groups, g => g.SequenceEqual(new[] { "a.bin", Path.Combine("b", "a-copy.bin"), Path.Combine("c", "deep", "a.bin") }));
        Assert.Contains(groups, g => g.SequenceEqual(new[] { "big1.dat", "big2.dat" }));          // big3 differs in the middle
        Assert.Contains(groups, g => g.SequenceEqual(new[] { Path.Combine("b", "notes.txt"), "notes.txt" }));
        Assert.Equal(200_000, r.Groups[0].Reclaimable);          // largest waste first: 2 × 100 KB
        Assert.Equal(200_000 + 200_000 + 10, r.Reclaimable);
        Assert.Contains("Comparing whole files", phases);
        // Empty files are never "duplicates".
        Assert.DoesNotContain(r.Groups, g => g.Size == 0);
        // A minimum size leaves the small ones out.
        Assert.Equal(2, DuplicateFinder.Find(Candidates(ix), 1024, null, null, default).Groups.Count);
    }

    sealed class Progress(Action<DuplicateProgress> a) : IProgress<DuplicateProgress> { public void Report(DuplicateProgress v) => a(v); }

    [Fact]
    public void Hard_links_to_one_file_are_not_copies()
    {
        if (!OperatingSystem.IsWindows()) return;
        var a = F("a.bin", Bytes(50_000, 7));
        var link = Path.Combine(root, "link.bin");
        Assert.True(CreateHardLinkW(link, a, IntPtr.Zero), "creating a hard link in the temp folder");
        F("copy.bin", File.ReadAllBytes(a));
        var ix = new ManagedWalkScanner().Scan(root, null, default);
        var r = DuplicateFinder.Find(Candidates(ix), 1, new WindowsFileIdentity(), null, default);
        Assert.Single(r.Groups);
        Assert.Equal(2, r.Groups[0].Files.Count);                 // one of the two names, and the real copy
        Assert.Equal(1, r.HardLinks);
        // Without identities the link looks like a third copy.
        Assert.Equal(3, DuplicateFinder.Find(Candidates(ix), 1, null, null, default).Groups[0].Files.Count);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLinkW(string newName, string existing, IntPtr security);

    [Fact]
    public void Cancelling_stops_the_search()
    {
        Fixture();
        var ix = new ManagedWalkScanner().Scan(root, null, default);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => DuplicateFinder.Find(Candidates(ix), 1, null, null, cts.Token));
    }

    sealed class Rig : IDisposable
    {
        public readonly Stage Stage;
        readonly SKSurface surface = SKSurface.Create(new SKImageInfo(1400, 900));
        public Rig(ITrash trash)
        {
            Stage = new Stage(new IndexService(), new DefaultShellService(), new WorkspaceState(), new InProcessClipboard(), trash) { FixedDt = 1 / 60f };
        }
        public void Frames(int n) { for (int i = 0; i < n; i++) { Stage.Frame(surface.Canvas, 1400, 900, surface); Thread.Sleep(2); } }
        public void Pump(Func<bool> until, string what) { for (int i = 0; i < 3000 && !until(); i++) Frames(1); Assert.True(until(), what); }
        public void Dispose() { Stage.Dispose(); surface.Dispose(); }
    }

    [Fact]
    public void The_card_trashes_marked_copies_keeps_one_and_skips_changed_files()
    {
        Fixture();
        var work = Path.Combine(root, "work");
        // Only the work folder is scanned, so the trash folder (beside it) is never listed.
        foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(work, Path.GetRelativePath(root, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Move(f, to);
        }
        var trash = new FreedesktopTrash(Path.Combine(root, ".trash"));
        using var rig = new Rig(trash);
        rig.Stage.Scan(work);
        rig.Pump(() => rig.Stage.Ready, "scan");
        rig.Stage.FindDuplicatesForShot();
        rig.Pump(() => !rig.Stage.DuplicatesBusy && rig.Stage.DuplicateGroupCount >= 0, "duplicates found");
        Assert.Equal(2, rig.Stage.DuplicateGroupCount);   // the 10-byte pair is under the default 1 KB minimum

        // Marking every copy is refused: nothing moves.
        rig.Stage.MarkAllDuplicatesForTest();
        rig.Stage.TrashMarkedDuplicatesForTest();
        rig.Frames(5);
        Assert.Empty(rig.Stage.Ops.Operations);

        // Keep the shortest path in each group; one marked copy changes before the trash.
        rig.Stage.MarkDuplicatesKeepingShortestForTest();
        rig.Frames(3);
        File.SetLastWriteTimeUtc(Path.Combine(work, "c", "deep", "a.bin"), DateTime.UtcNow.AddMinutes(-5));
        rig.Stage.TrashMarkedDuplicatesForTest();
        rig.Frames(3);
        var op = rig.Stage.Ops.Operations.Single();
        for (int i = 0; i < 500 && !op.Finished; i++) { rig.Frames(1); }
        Assert.Equal(OpState.Done, op.State);
        Assert.True(File.Exists(Path.Combine(work, "a.bin")));
        Assert.False(File.Exists(Path.Combine(work, "b", "a-copy.bin")));
        Assert.True(File.Exists(Path.Combine(work, "c", "deep", "a.bin")));   // changed since compared: left alone
        Assert.True(File.Exists(Path.Combine(work, "big1.dat")));
        Assert.False(File.Exists(Path.Combine(work, "big2.dat")));
        Assert.Equal(1, rig.Stage.DuplicateGroupCount);   // a.bin and the copy left alone are still listed
        // The Recycle Bin step can be undone.
        var undo = rig.Stage.Ops.UndoLast()!;
        for (int i = 0; i < 500 && !undo.Finished; i++) rig.Frames(1);
        Assert.Equal(OpState.Done, undo.State);
        Assert.True(File.Exists(Path.Combine(work, "big2.dat")));
    }
}
