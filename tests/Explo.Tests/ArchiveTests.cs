// Explo, MIT License. See LICENSE.
// Archive browsing, extraction, packing and testing. Every test works inside its own temporary folder.
using System.Formats.Tar;
using System.IO.Compression;
using Explo.FileSystem;
using Explo.Indexer;
using Explo.Platform.Windows;
using Explo.Shell;
using Explo.UI;
using Explo.Workspaces;
using SkiaSharp;
using Xunit;

namespace Explo.Tests;

public sealed class ArchiveTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "explo-arch-" + Guid.NewGuid().ToString("N")[..8]);
    readonly FreedesktopTrash trash;

    public ArchiveTests()
    {
        Directory.CreateDirectory(dir);
        trash = new FreedesktopTrash(Path.Combine(dir, ".trash"));
        cacheBefore = Directory.Exists(ArchiveCache.Root) ? Directory.GetDirectories(ArchiveCache.Root).ToHashSet() : new HashSet<string>();
    }

    readonly HashSet<string> cacheBefore;

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch (IOException) { }
        // Copies a test took out of its archives (previews, opening) go too; nothing else in the cache.
        if (Directory.Exists(ArchiveCache.Root))
            foreach (var d in Directory.GetDirectories(ArchiveCache.Root).Where(d => !cacheBefore.Contains(d) && Directory.GetCreationTimeUtc(d) > DateTime.UtcNow.AddMinutes(-10)))
                try { Directory.Delete(d, true); } catch (IOException) { }
    }

    // Paths in the tests are written Windows-style (a\\b); on macOS and Linux the separator is '/'.
    string P(string rel) => Path.Combine(dir, rel.Replace('\\', Path.DirectorySeparatorChar));

    /// <summary>docs/readme.md (implied folder, no folder entry), docs/deep/notes.txt, big.bin, empty/ (folder entry).</summary>
    string MakeZip(string name = "sample.zip")
    {
        var path = P(name);
        using var z = ZipFile.Open(path, ZipArchiveMode.Create);
        void Add(string entry, string text) { using var w = new StreamWriter(z.CreateEntry(entry).Open()); w.Write(text); }
        Add("docs/readme.md", "# hello");
        Add("docs/deep/notes.txt", "notes");
        Add("big.bin", new string('b', 10_000));
        z.CreateEntry("empty/");
        return path;
    }

    static async Task<FileOperation> Done(FileOperation op)
    {
        for (int i = 0; i < 1500 && !op.Finished; i++) await Task.Delay(10);
        Assert.True(op.Finished, "operation did not finish");
        return op;
    }

    FileOperationQueue Queue(ScriptedPrompts? p = null) => new(trash, p ?? new ScriptedPrompts());

    [Fact]
    public void Formats_open_first_volumes_only_and_names_lose_archive_extensions()
    {
        Assert.True(ArchiveFormats.IsBrowsable("a.zip"));
        Assert.True(ArchiveFormats.IsBrowsable("a.TAR.GZ"));
        Assert.True(ArchiveFormats.IsBrowsable("set.part1.rar"));
        Assert.False(ArchiveFormats.IsBrowsable("set.part2.rar"));
        Assert.True(ArchiveFormats.IsBrowsable("x.7z.001"));
        Assert.False(ArchiveFormats.IsBrowsable("x.mp3.001"));
        Assert.False(ArchiveFormats.IsBrowsable("setup.exe"));
        Assert.False(ArchiveFormats.IsBrowsable("report.docx"));
        Assert.Equal("photos", ArchiveFormats.StemOf(Path.Combine(Path.GetTempPath(), "x", "photos.tar.gz")));
        Assert.Equal("data", ArchiveFormats.StemOf("data.7z.001"));
        Assert.Equal("v1.2", ArchiveFormats.StemOf("v1.2.zip"));
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("a/../../evil.txt")]
    [InlineData("C:evil.txt")]
    [InlineData("..")]
    public void Unsafe_entry_names_are_refused(string entry)
    {
        Assert.Throws<InvalidDataException>(() => Archives.SafeOutput(P("out"), entry));
    }

    [Fact]
    public void Leading_slashes_stay_inside_the_destination()
    {
        var o = Archives.SafeOutput(P("out"), "/etc/passwd");
        Assert.StartsWith(P("out") + Path.DirectorySeparatorChar, o);
    }

    [Fact]
    public void Zip_lists_into_an_index_with_implied_folders_and_summed_sizes()
    {
        var zip = MakeZip();
        var ix = ArchiveIndex.Build(zip);
        Assert.Equal(Explo.StorageEngine.ScanMethod.Archive, ix.Method);
        var docs = ix.Find(Path.Combine(zip, "docs"));
        Assert.NotNull(docs);
        Assert.True(ix.IsDir(docs!.Value));
        Assert.Equal(7ul + 5ul, ix.Size[docs.Value]);
        Assert.NotNull(ix.Find(Path.Combine(zip, "docs", "deep", "notes.txt")));
        var empty = ix.Find(Path.Combine(zip, "empty"));
        Assert.True(empty != null && ix.IsDir(empty.Value));
        Assert.Equal(10_012ul, ix.Size[0]);
        // Largest first, as everywhere else.
        Assert.Equal("big.bin", ix.Name[ix.ChildIds(0)[0]]);
    }

    [Fact]
    public async Task Extract_into_a_folder_named_after_the_archive_then_undo()
    {
        var zip = MakeZip();
        using var q = Queue();
        var op = await Done(q.Enqueue(OpKind.Extract, new[] { zip }, dir, "sample"));
        Assert.Equal(OpState.Done, op.State);
        Assert.Equal("# hello", File.ReadAllText(P("sample/docs/readme.md")));
        Assert.Equal(10_000, new FileInfo(P("sample/big.bin")).Length);
        Assert.True(Directory.Exists(P("sample/empty")));
        Assert.Equal(op.TotalBytes, op.DoneBytes);
        // No staging folder is left behind.
        Assert.DoesNotContain(Directory.GetDirectories(dir), d => Path.GetFileName(d).StartsWith(".explo-extract-"));

        // A second extraction to the same name gets its own folder.
        var again = await Done(q.Enqueue(OpKind.Extract, new[] { zip }, dir, "sample"));
        Assert.Equal(OpState.Done, again.State);
        Assert.True(File.Exists(P("sample (2)/big.bin")));

        var undo = await Done(q.UndoLast()!);
        Assert.Equal(OpState.Done, undo.State);
        Assert.False(Directory.Exists(P("sample (2)")));
        Assert.True(Directory.Exists(P("sample")));
        Assert.True(File.Exists(zip));
    }

    [Fact]
    public async Task Extract_here_asks_about_clashes_and_picked_entries_come_out_at_the_top()
    {
        var zip = MakeZip();
        var dest = P("dest");
        Directory.CreateDirectory(dest);
        File.WriteAllText(Path.Combine(dest, "big.bin"), "mine");
        var prompts = new ScriptedPrompts { Conflict = ConflictChoice.Skip };
        using var q = Queue(prompts);
        var op = await Done(q.Enqueue(OpKind.Extract, new[] { zip }, dest));
        Assert.Equal(OpState.Done, op.State);
        Assert.Equal(1, prompts.Conflicts);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(dest, "big.bin")));   // skipped, untouched
        Assert.True(File.Exists(Path.Combine(dest, "docs", "deep", "notes.txt")));

        var picked = P("picked");
        var one = await Done(q.Enqueue(OpKind.Extract, new[] { zip }, picked, entries: new[] { "docs/deep" }));
        Assert.Equal(OpState.Done, one.State);
        Assert.Equal("notes", File.ReadAllText(Path.Combine(picked, "deep", "notes.txt")));
        Assert.False(Directory.Exists(Path.Combine(picked, "docs")));
        Assert.Equal(5, one.TotalBytes);
    }

    [Fact]
    public async Task A_zip_slip_archive_fails_and_writes_nothing_outside()
    {
        var evil = P("evil.zip");
        using (var z = ZipFile.Open(evil, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(z.CreateEntry("ok.txt").Open())) w.Write("ok");
            using (var w = new StreamWriter(z.CreateEntry("../escaped.txt").Open())) w.Write("bad");
        }
        var dest = P("slip/dest");
        using var q = Queue();
        var op = await Done(q.Enqueue(OpKind.Extract, new[] { evil }, dest));
        Assert.Equal(OpState.Failed, op.State);
        Assert.Contains("unsafe", op.Error, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(P("slip/escaped.txt")));
        Assert.False(File.Exists(Path.Combine(dest, "ok.txt")));       // staged only, never placed
        Assert.Empty(Directory.GetFileSystemEntries(dest));
    }

    [Fact]
    public async Task Compress_round_trips_and_undo_trashes_the_zip()
    {
        Directory.CreateDirectory(P("pack/sub"));
        File.WriteAllText(P("pack/a.txt"), "aaa");
        File.WriteAllText(P("pack/sub/b.txt"), "bb");
        Directory.CreateDirectory(P("pack/hollow"));
        using var q = Queue();
        var op = await Done(q.Enqueue(OpKind.Compress, new[] { P("pack") }, dir, "pack.zip"));
        Assert.Equal(OpState.Done, op.State);
        var zip = P("pack.zip");
        Assert.Equal(zip, op.Results.Single());
        var names = new ManagedArchiveReader().List(zip, default).Select(i => i.Path).ToHashSet();
        Assert.Contains("pack/a.txt", names);
        Assert.Contains("pack/sub/b.txt", names);
        Assert.Contains("pack/hollow", names);
        Assert.Equal(5, op.DoneBytes);
        Assert.Empty(Directory.GetFiles(dir, "*.partial"));

        var undo = await Done(q.UndoLast()!);
        Assert.Equal(OpState.Done, undo.State);
        Assert.False(File.Exists(zip));
        Assert.True(File.Exists(P("pack/a.txt")));
    }

    [Fact]
    public async Task Test_passes_a_good_zip_and_fails_a_damaged_one()
    {
        var zip = MakeZip();
        using var q = Queue();
        Assert.Equal(OpState.Done, (await Done(q.Enqueue(OpKind.TestArchive, new[] { zip }))).State);

        // Flip bytes inside big.bin's compressed data: its CRC no longer matches.
        var bad = P("bad.zip");
        File.Copy(zip, bad);
        var bytes = File.ReadAllBytes(bad);
        int at = FindLocalHeader(bytes, "big.bin");
        for (int i = 0; i < 8; i++) bytes[at + i] ^= 0x5A;
        File.WriteAllBytes(bad, bytes);
        var op = await Done(q.Enqueue(OpKind.TestArchive, new[] { bad }));
        Assert.Equal(OpState.Failed, op.State);
    }

    static int FindLocalHeader(byte[] b, string name)
    {
        var n = System.Text.Encoding.ASCII.GetBytes(name);
        for (int i = 0; i + 30 + n.Length < b.Length; i++)
            if (b[i] == 0x50 && b[i + 1] == 0x4B && b[i + 2] == 3 && b[i + 3] == 4)
            {
                int len = b[i + 26] | b[i + 27] << 8, extra = b[i + 28] | b[i + 29] << 8;
                if (len == n.Length && b.AsSpan(i + 30, len).SequenceEqual(n)) return i + 30 + len + extra + 4;
            }
        throw new InvalidOperationException("entry not found");
    }

    [Fact]
    public async Task Tar_gz_lists_and_extracts()
    {
        Directory.CreateDirectory(P("t/src/inner"));
        File.WriteAllText(P("t/src/inner/c.txt"), "ccc");
        File.WriteAllText(P("t/src/d.txt"), "dd");
        var tgz = P("t/pack.tar.gz");
        using (var f = File.Create(tgz))
        using (var g = new GZipStream(f, CompressionLevel.Fastest))
            TarFile.CreateFromDirectory(P("t/src"), g, includeBaseDirectory: false);
        var ix = ArchiveIndex.Build(tgz);
        Assert.Equal(5ul, ix.Size[0]);
        Assert.NotNull(ix.Find(Path.Combine(tgz, "inner", "c.txt")));
        using var q = Queue();
        var op = await Done(q.Enqueue(OpKind.Extract, new[] { tgz }, P("t"), "pack"));
        Assert.Equal(OpState.Done, op.State);
        Assert.Equal("ccc", File.ReadAllText(P("t/pack/inner/c.txt")));
    }

    [Fact]
    public void Cache_extracts_an_entry_once_and_reads_archives_inside_archives()
    {
        var inner = MakeZip("inner.zip");
        var outer = P("outer.zip");
        using (var z = ZipFile.Open(outer, ZipArchiveMode.Create)) z.CreateEntryFromFile(inner, "nested/inner.zip");
        var path = Path.Combine(outer, "nested", "inner.zip", "docs", "readme.md");
        Assert.True(ArchiveCache.IsInside(path));
        Assert.False(ArchiveCache.IsInside(inner));
        var existing = Directory.Exists(ArchiveCache.Root) ? Directory.GetDirectories(ArchiveCache.Root).ToHashSet() : new HashSet<string>();
        var local = ArchiveCache.Local(path);
        Assert.NotNull(local);
        try
        {
            Assert.StartsWith(ArchiveCache.Root, local);
            Assert.Equal("# hello", File.ReadAllText(local!));
            Assert.Equal(local, ArchiveCache.Local(path));
            // Larger than allowed: not extracted for a preview.
            Assert.Null(ArchiveCache.Local(Path.Combine(outer, "nested", "inner.zip", "big.bin"), default, 100));
        }
        finally
        {
            // Only the cache folders this test made.
            foreach (var d in Directory.GetDirectories(ArchiveCache.Root).Where(d => !existing.Contains(d)))
                try { Directory.Delete(d, true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task Seven_zip_backend_lists_extracts_and_refuses_passwords()
    {
        var exe = SevenZipTool.Find();
        if (exe == null) return;   // 7-Zip is optional; without it this backend is not available to test
        var tool = new SevenZipTool(exe);
        Directory.CreateDirectory(P("s/src/sub"));
        File.WriteAllText(P("s/src/sub/x.txt"), "xyz");
        File.WriteAllText(P("s/src/ünï.txt"), "u");
        var sz = P("s/pack.7z");
        Run7z(exe, "a", sz, P("s/src") + Path.DirectorySeparatorChar + "*");
        var items = tool.List(sz, default);
        Assert.Contains(items, i => i.Path == "sub/x.txt" && i.Size == 3);
        Assert.Contains(items, i => i.Path == "sub" && i.IsFolder);
        Assert.Contains(items, i => i.Path == "ünï.txt");

        Archives.UseReaders(new IArchiveReader[] { new ManagedArchiveReader(), tool });
        using var q = Queue();
        var op = await Done(q.Enqueue(OpKind.Extract, new[] { sz }, P("s"), "out"));
        Assert.Equal(OpState.Done, op.State);
        Assert.Equal("xyz", File.ReadAllText(P("s/out/sub/x.txt")));
        Assert.Equal("u", File.ReadAllText(P("s/out/ünï.txt")));

        var locked = P("s/locked.7z");
        Run7z(exe, "a", "-pSecret", locked, P("s/src") + Path.DirectorySeparatorChar + "*");
        var failed = await Done(q.Enqueue(OpKind.Extract, new[] { locked }, P("s"), "locked"));
        Assert.Equal(OpState.Failed, failed.State);
        Assert.Contains("password", failed.Error, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(P("s/locked/sub/x.txt")));
    }

    static void Run7z(string exe, params string[] args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    [Fact]
    public async Task A_downloaded_archives_zone_mark_goes_onto_what_is_extracted()
    {
        if (!OperatingSystem.IsWindows()) return;
        var zip = MakeZip("download.zip");
        var mark = "[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=https://example.invalid/download.zip\r\n";
        try { File.WriteAllText(zip + ":Zone.Identifier", mark); }
        catch (IOException) { return; }   // a volume without named streams cannot carry the mark at all
        var before = Archives.OriginMark;
        Archives.OriginMark = new ZoneOriginMark();
        try
        {
            using var q = Queue();
            var op = await Done(q.Enqueue(OpKind.Extract, new[] { zip }, dir, "download"));
            Assert.Equal(OpState.Done, op.State);
            Assert.Equal(mark, File.ReadAllText(P("download/docs/readme.md") + ":Zone.Identifier"));
            Assert.Equal(mark, File.ReadAllText(P("download/big.bin") + ":Zone.Identifier"));
            // An unmarked archive marks nothing.
            var plain = MakeZip("plain.zip");
            await Done(q.Enqueue(OpKind.Extract, new[] { plain }, dir, "plain"));
            Assert.False(File.Exists(P("plain/big.bin") + ":Zone.Identifier"));
        }
        finally { Archives.OriginMark = before; }
    }

    [Fact]
    public void An_archive_tab_is_read_only()
    {
        var zip = MakeZip();
        long before = new FileInfo(zip).Length;
        using var surface = SKSurface.Create(new SKImageInfo(1400, 900));
        using var stage = new Stage(new IndexService(), new DefaultShellService(), new WorkspaceState(), new InProcessClipboard(), trash) { FixedDt = 1 / 60f };
        stage.Scan(zip);
        for (int i = 0; i < 1500 && !stage.Ready; i++) { stage.Frame(surface.Canvas, 1400, 900, surface); Thread.Sleep(4); }
        Assert.True(stage.Ready);
        Assert.True(stage.CurrentIsArchive);
        Assert.NotNull(stage.Index!.Find(Path.Combine(zip, "docs", "readme.md")));
        stage.SelectByName("big.bin");
        foreach (var k in new[] { Keys.Delete, Keys.F2 })
        {
            stage.Push(new In { Kind = InKind.Key, Key = k });
            for (int i = 0; i < 5; i++) stage.Frame(surface.Canvas, 1400, 900, surface);
        }
        stage.Push(new In { Kind = InKind.Key, Key = Keys.Delete, Shift = true });
        for (int i = 0; i < 5; i++) stage.Frame(surface.Canvas, 1400, 900, surface);
        Assert.Empty(stage.Ops.Operations);
        Assert.Equal(before, new FileInfo(zip).Length);
    }
}
