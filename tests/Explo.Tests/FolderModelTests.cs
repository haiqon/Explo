// Explo, MIT License. See LICENSE.
// The Files view's model: listing, history, address bar, sorting, grouping and search. Temporary folders only.
using Explo.FileSystem;
using Xunit;

namespace Explo.Tests;

public class FolderModelTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "explo-folders-" + Guid.NewGuid().ToString("N")[..8]);

    public FolderModelTests() { Directory.CreateDirectory(dir); }
    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    static FileItem F(string name, long size = 0, bool dir = false, DateTime? t = null) =>
        new(name, "/x/" + name, dir, size, t ?? new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), default, dir ? FileAttributes.Directory : FileAttributes.Normal);

    [Fact]
    public void Load_streams_items_in_batches()
    {
        for (int i = 0; i < 150; i++) File.WriteAllText(Path.Combine(dir, $"f{i}.txt"), "x");
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        var batches = new List<int>();
        var all = new List<FileItem>();
        var r = FolderLoader.Load(dir, b => { batches.Add(b.Count); all.AddRange(b); }, CancellationToken.None, firstBatch: 10, batchSize: 50);
        Assert.Equal(FolderError.None, r.Error);
        Assert.Equal(151, r.Count);
        Assert.Equal(151, all.Count);
        Assert.Equal(10, batches[0]);
        Assert.Contains(all, i => i.Name == "sub" && i.IsDirectory);
        Assert.Equal(1, all.First(i => i.Name == "f0.txt").Size);
    }

    [Fact]
    public void Load_reports_an_empty_folder_once_and_a_missing_one_as_not_found()
    {
        int calls = 0;
        var r = FolderLoader.Load(dir, b => { calls++; Assert.Empty(b); }, CancellationToken.None);
        Assert.Equal(1, calls);
        Assert.Equal(FolderError.None, r.Error);

        var missing = FolderLoader.Load(Path.Combine(dir, "nope"), _ => { }, CancellationToken.None);
        Assert.Equal(FolderError.NotFound, missing.Error);

        var file = Path.Combine(dir, "a.txt");
        File.WriteAllText(file, "");
        Assert.Equal(FolderError.NotAFolder, FolderLoader.Load(file, _ => { }, CancellationToken.None).Error);
    }

    [Fact]
    public void Load_can_be_cancelled()
    {
        for (int i = 0; i < 20; i++) File.WriteAllText(Path.Combine(dir, $"f{i}"), "");
        var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => FolderLoader.Load(dir, _ => { }, cts.Token));
    }

    [Fact]
    public void Errors_are_classified()
    {
        Assert.Equal(FolderError.AccessDenied, FolderLoader.Classify(dir, new UnauthorizedAccessException()));
        Assert.Equal(FolderError.NotReady, FolderLoader.Classify(dir, new IOException("not ready", unchecked((int)0x80070015))));
        Assert.Equal(FolderError.NetworkUnreachable, FolderLoader.Classify(dir, new IOException("bad net path", unchecked((int)0x80070035))));
        Assert.Equal(FolderError.NetworkUnreachable, FolderLoader.Classify(dir, new IOException("bad net name", unchecked((int)0x80070043))));
        Assert.Equal(FolderError.NotFound, FolderLoader.Classify(Path.Combine(dir, "gone"), new DirectoryNotFoundException()));
    }

    [Fact]
    public void History_goes_back_and_forward_and_drops_forward_on_a_new_visit()
    {
        var h = new NavHistory();
        h.Visit("a"); h.Visit("b"); h.Visit("c");
        Assert.Equal("b", h.Back());
        Assert.Equal("a", h.Back());
        Assert.Null(h.Back());
        Assert.Equal("b", h.Forward());
        h.Visit("d");
        Assert.False(h.CanForward);
        Assert.Equal(new[] { "a", "b" }, h.BackList);
        h.Visit("d");
        Assert.Equal(2, h.BackList.Count);
        Assert.Equal("a", h.Go(-2));
        Assert.Equal("d", h.Go(5));
    }

    [Fact]
    public void Address_bar_resolves_typed_text()
    {
        Assert.Equal(dir, AddressBar.Resolve($"  \"{dir}\"  ", null));
        Assert.Equal(Path.Combine(dir, "sub"), AddressBar.Resolve("sub", dir));
        Assert.Equal(dir, AddressBar.Resolve(Path.Combine(dir, "sub", ".."), null));
        Assert.Null(AddressBar.Resolve("   ", dir));
        Environment.SetEnvironmentVariable("EXPLO_TEST_DIR", dir);
        Assert.Equal(dir, AddressBar.Resolve("%EXPLO_TEST_DIR%", null));
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(@"C:\", AddressBar.Resolve("c:", null)?.ToUpperInvariant());
            Assert.Equal(@"\\server\share\folder", AddressBar.Resolve(@"\\server\share\folder\", null));
            Assert.Equal(@"\\server\share", AddressBar.Resolve("//server/share", null));
            Assert.Equal(@"\\server", AddressBar.Resolve(@"\\server", null));
            Assert.Null(AddressBar.Resolve(@"\\", null));
        }
    }

    [Fact]
    public void Breadcrumbs_and_parents()
    {
        if (OperatingSystem.IsWindows())
        {
            var c = AddressBar.Crumbs(@"C:\Users\me");
            Assert.Equal(new[] { @"C:\", "Users", "me" }, c.Select(x => x.Label));
            Assert.Equal(@"C:\Users", c[1].Path);
            var u = AddressBar.Crumbs(@"\\srv\share\a");
            Assert.Equal(new[] { @"\\srv", "share", "a" }, u.Select(x => x.Label));
            Assert.Equal(@"\\srv\share", u[1].Path);
            Assert.Equal(@"\\srv\share", AddressBar.Parent(@"\\srv\share\a"));
            Assert.Equal(@"\\srv", AddressBar.Parent(@"\\srv\share"));
            Assert.Null(AddressBar.Parent(@"\\srv"));
            Assert.Equal(@"C:\", AddressBar.Parent(@"C:\Users"));
            Assert.Null(AddressBar.Parent(@"C:\"));
            Assert.True(AddressBar.IsServer(@"\\srv"));
            Assert.False(AddressBar.IsServer(@"\\srv\share"));
        }
        else
        {
            var c = AddressBar.Crumbs("/home/me");
            Assert.Equal(new[] { "/", "home", "me" }, c.Select(x => x.Label));
            Assert.Equal("/home", AddressBar.Parent("/home/me"));
            Assert.Null(AddressBar.Parent("/"));
        }
    }

    [Fact]
    public void Names_sort_naturally_with_folders_first()
    {
        var items = new List<FileItem> { F("file10.txt"), F("file2.txt"), F("Zeta", dir: true), F("alpha", dir: true), F("File1.txt"), F("file02.txt") };
        FolderSort.Sort(items, SortKey.Name, descending: false);
        Assert.Equal(new[] { "alpha", "Zeta", "File1.txt", "file2.txt", "file02.txt", "file10.txt" }, items.Select(i => i.Name));
        FolderSort.Sort(items, SortKey.Name, descending: true);
        Assert.Equal(new[] { "Zeta", "alpha", "file10.txt", "file02.txt", "file2.txt", "File1.txt" }, items.Select(i => i.Name));
    }

    [Fact]
    public void Sort_by_size_date_and_type()
    {
        var t = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc);
        var items = new List<FileItem> { F("b.png", 30, t: t.AddDays(1)), F("a.txt", 10, t: t.AddDays(3)), F("c.jpg", 20, t: t), F("d", dir: true) };
        FolderSort.Sort(items, SortKey.Size, false);
        Assert.Equal(new[] { "d", "a.txt", "c.jpg", "b.png" }, items.Select(i => i.Name));
        FolderSort.Sort(items, SortKey.Modified, true);
        Assert.Equal(new[] { "d", "a.txt", "b.png", "c.jpg" }, items.Select(i => i.Name));
        FolderSort.Sort(items, SortKey.Type, false);
        Assert.Equal(new[] { "d", "c.jpg", "b.png", "a.txt" }, items.Select(i => i.Name));
    }

    [Fact]
    public void Dates_fall_into_explorer_buckets()
    {
        var now = new DateTime(2026, 12, 2, 15, 0, 0);   // a Wednesday
        Assert.Equal(FolderSort.DateBucket.Today, FolderSort.BucketOf(now.AddHours(-3), now));
        Assert.Equal(FolderSort.DateBucket.Yesterday, FolderSort.BucketOf(now.AddDays(-1), now));
        Assert.Equal(FolderSort.DateBucket.EarlierThisWeek, FolderSort.BucketOf(new DateTime(2026, 11, 30), now));
        Assert.Equal(FolderSort.DateBucket.LastWeek, FolderSort.BucketOf(new DateTime(2026, 11, 24), now));
        Assert.Equal(FolderSort.DateBucket.LastMonth, FolderSort.BucketOf(new DateTime(2026, 11, 5), now));
        Assert.Equal(FolderSort.DateBucket.EarlierThisYear, FolderSort.BucketOf(new DateTime(2026, 2, 5), now));
        Assert.Equal(FolderSort.DateBucket.LongAgo, FolderSort.BucketOf(new DateTime(2020, 2, 5), now));
    }

    [Fact]
    public void Grouping_keeps_sort_order_inside_groups()
    {
        var items = new List<FileItem> { F("b.txt", 5), F("a.png", 2_000_000), F("c.txt", 0), F("Dir", dir: true) };
        FolderSort.Sort(items, SortKey.Name, false);
        var byType = FolderSort.Group(items, GroupKey.Type, DateTime.Now);
        Assert.Equal(new[] { "\u0001folder", "png", "txt" }, byType.Select(g => g.Key));
        Assert.Equal(new[] { "b.txt", "c.txt" }, byType[2].Items.Select(i => i.Name));
        var bySize = FolderSort.Group(items, GroupKey.Size, DateTime.Now);
        Assert.Equal(new[] { "Folder", "Empty", "Tiny", "Medium" }, bySize.Select(g => g.Key));
        var byName = FolderSort.Group(items, GroupKey.Name, DateTime.Now);
        Assert.Equal(new[] { "A", "B", "C", "D" }, byName.Select(g => g.Key));
        Assert.Single(FolderSort.Group(items, GroupKey.None, DateTime.Now));
    }

    [Fact]
    public async Task Search_streams_matches_from_subfolders_and_cancels()
    {
        Directory.CreateDirectory(Path.Combine(dir, "a", "b"));
        File.WriteAllText(Path.Combine(dir, "report one.txt"), "");
        File.WriteAllText(Path.Combine(dir, "a", "b", "Report two.md"), "");
        File.WriteAllText(Path.Combine(dir, "a", "other.txt"), "");
        var found = new List<string>();
        await foreach (var i in FolderSearch.Find(dir, "report")) found.Add(i.Name);
        Assert.Equal(new[] { "report one.txt", "Report two.md" }, found.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));

        found.Clear();
        await foreach (var i in FolderSearch.Find(dir, "*.txt")) found.Add(i.Name);
        Assert.Equal(new[] { "other.txt", "report one.txt" }, found.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));

        var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => { await foreach (var _ in FolderSearch.Find(dir, "x", ct: cts.Token)) { } });
    }
}
