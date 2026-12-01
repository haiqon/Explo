// Explo, MIT License. See LICENSE.
// Advanced search: the query language, the index and on-disk filters, ranking, and the results panel's keys.
// Every test works inside its own temporary folder.
using Explo.FileSystem;
using Explo.Indexer;
using Explo.Search;
using Explo.Shell;
using Explo.StorageEngine;
using Explo.UI;
using Explo.Workspaces;
using SkiaSharp;
using Xunit;

namespace Explo.Tests;

public sealed class SearchTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "explo-search-" + Guid.NewGuid().ToString("N")[..8]);
    readonly StorageIndex ix;
    readonly NameSearch s;

    public SearchTests()
    {
        void F(string rel, int bytes, string? text = null)
        {
            var p = Path.Combine(root, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            if (text != null) File.WriteAllText(p, text); else File.WriteAllBytes(p, new byte[bytes]);
        }
        F("report.txt", 0, "quarterly numbers\nTODO: check totals");
        F("Report 2026.docx", 40_000);
        F("old/report-2019.txt", 0, "nothing to see");
        F("photos/IMG_0001.jpg", 300_000);
        F("photos/IMG_0002.jpg", 2_500_000);
        F("photos/holiday.png", 20_000);
        F("photos/raw/IMG_0003.dng", 5_000_000);
        F("node_modules/report/index.js", 0, "module.exports = 1 // TODO later");
        F("src/MyReportView.cs", 0, "class MyReportView {}");
        F("empty.log", 0, "");
        Directory.CreateDirectory(Path.Combine(root, "reports"));
        File.SetLastWriteTime(Path.Combine(root, "old", "report-2019.txt"), new DateTime(2019, 6, 1, 12, 0, 0));
        ix = new ManagedWalkScanner().Scan(root, null, default);
        s = new NameSearch(ix);
    }

    public void Dispose() { try { Directory.Delete(root, true); } catch (IOException) { } }

    string[] Names(string query, uint here = 0) => s.Search(SearchQuery.Parse(query), here).Hits.Select(i => ix.Name[i]).ToArray();
    static string[] Sorted(IEnumerable<string> x) => x.OrderBy(n => n, StringComparer.Ordinal).ToArray();

    [Fact]
    public void Words_phrases_wildcards_or_and_not()
    {
        Assert.Equal(Sorted(new[] { "report.txt", "Report 2026.docx", "report-2019.txt", "report", "MyReportView.cs", "reports" }), Sorted(Names("report")));
        Assert.Equal(new[] { "Report 2026.docx" }, Names("\"report 2026\""));
        Assert.Equal(new[] { "Report 2026.docx" }, Names("report 2026"));
        Assert.Equal(Sorted(new[] { "IMG_0001.jpg", "IMG_0002.jpg" }), Sorted(Names("*.jpg")));
        Assert.Equal(Sorted(new[] { "IMG_0001.jpg", "IMG_0002.jpg", "IMG_0003.dng" }), Sorted(Names("IMG_????.*")));
        Assert.Equal(Sorted(new[] { "holiday.png", "IMG_0003.dng" }), Sorted(Names("holiday | *.dng")));
        Assert.DoesNotContain("report-2019.txt", Names("report !2019"));
        Assert.Contains("report.txt", Names("report !2019"));
    }

    [Fact]
    public void Functions_answered_by_the_index()
    {
        Assert.Equal(Sorted(new[] { "report.txt", "report-2019.txt" }), Sorted(Names("ext:txt")));
        Assert.Equal(Sorted(new[] { "report.txt", "report-2019.txt", "empty.log" }), Sorted(Names("ext:txt;log")));
        Assert.Equal(Sorted(new[] { "report", "reports" }), Sorted(Names("folder:report")));
        Assert.DoesNotContain("reports", Names("file:report"));
        Assert.Equal(new[] { "IMG_0003.dng" }, Names("path:photos\\raw\\"));
        Assert.Equal(new[] { "IMG_0003.dng" }, Names("photos/raw/img"));
        Assert.Equal(new[] { "report.txt" }, Names("wfn:REPORT.TXT"));
        Assert.Equal(Sorted(new[] { "IMG_0002.jpg", "IMG_0003.dng" }), Sorted(Names("size:>1mb file:")));
        Assert.Equal(new[] { "IMG_0001.jpg" }, Names("size:100kb..1mb"));
        Assert.Equal(Sorted(new[] { "IMG_0002.jpg", "IMG_0003.dng" }), Sorted(Names("size:large file:")));
        Assert.Contains("empty.log", Names("size:empty file:"));
        Assert.Equal(Sorted(new[] { "IMG_0001.jpg", "IMG_0002.jpg", "holiday.png" }), Sorted(Names("type:image")));
        Assert.Equal(Sorted(new[] { "report.txt", "Report 2026.docx", "reports", "empty.log" }), Sorted(Names("depth:1 !photos !src !old !node_modules")));
        Assert.Equal(Sorted(new[] { "IMG_0001.jpg", "IMG_0002.jpg", "IMG_0003.dng" }), Sorted(Names(@"regex:^img_\d{4}\.")));
    }

    [Fact]
    public void Bad_values_are_reported_and_match_nothing()
    {
        var q = SearchQuery.Parse("size:>lots regex:[ dm:someday type:sofa");
        Assert.Equal(4, q.Errors.Count);
        var r = s.Search(q, 0);
        Assert.Empty(r.Hits);
        Assert.StartsWith("Not understood", r.Note);
        // A colon that is not a function is searched as text.
        Assert.Empty(SearchQuery.Parse("12:30").Errors);
    }

    [Fact]
    public void Size_and_date_values()
    {
        Assert.Equal((1024UL * 1024 * 10 + 1, ulong.MaxValue), SearchQuery.SizeRange(">10mb"));
        Assert.Equal((0UL, 1023UL), SearchQuery.SizeRange("<1k"));
        Assert.Equal((1536UL, 1536UL), SearchQuery.SizeRange("1.5kb"));
        Assert.Null(SearchQuery.SizeRange("5..2"));
        var now = new DateTime(2026, 12, 2, 15, 0, 0);   // a Wednesday
        Assert.Equal((new DateTime(2026, 12, 2), new DateTime(2026, 12, 3)), SearchQuery.DateRange("today", now));
        Assert.Equal((new DateTime(2026, 11, 30), new DateTime(2026, 12, 7)), SearchQuery.DateRange("thisweek", now));
        Assert.Equal((now.AddDays(-7), DateTime.MaxValue), SearchQuery.DateRange("last7days", now));
        Assert.Equal((new DateTime(2026, 3, 1), new DateTime(2026, 4, 1)), SearchQuery.DateRange("2026-03", now));
        Assert.Equal((new DateTime(2025, 1, 2), DateTime.MaxValue), SearchQuery.DateRange(">2025-01-01", now));
        Assert.Equal((new DateTime(2024, 1, 1), new DateTime(2025, 1, 1)), SearchQuery.DateRange("2024", now));
        Assert.Null(SearchQuery.DateRange("someday", now));
    }

    [Fact]
    public void Dates_and_contents_are_checked_on_disk()
    {
        Assert.Equal(new[] { "report-2019.txt" }, Names("report dm:2019"));
        Assert.DoesNotContain("report-2019.txt", Names("report dm:last30days"));
        Assert.Contains("report.txt", Names("report dm:today"));
        var r = s.Search(SearchQuery.Parse("content:todo"), 0);
        Assert.Equal(Sorted(new[] { "report.txt", "index.js" }), Sorted(r.Hits.Select(i => ix.Name[i])));
        Assert.True(r.CheckedOnDisk > 0);
        // Binary files are skipped and counted.
        var bin = s.Search(SearchQuery.Parse("content:x ext:jpg"), 0);
        Assert.Empty(bin.Hits);
        Assert.Equal(2, bin.SkippedFiles);
        Assert.Equal(new[] { "report.txt" }, Names("content:\"check totals\" !content:nothing"));
    }

    [Fact]
    public void Content_search_finds_text_across_read_blocks_and_in_utf16()
    {
        var p = Path.Combine(root, "long.txt");
        File.WriteAllText(p, new string('a', (1 << 16) - 3) + "needle" + new string('b', 100));
        Assert.True(ContentSearch.Contains(p, "NEEDLE", new DiskFacts(), default));
        var u = Path.Combine(root, "wide.txt");
        File.WriteAllText(u, "héllo wörld", System.Text.Encoding.Unicode);
        Assert.True(ContentSearch.Contains(u, "wörld", new DiskFacts(), default));
        Assert.False(ContentSearch.Contains(u, "absent", new DiskFacts(), default));
    }

    [Fact]
    public void Ranking_puts_here_first_noisy_places_last_and_exact_names_before_partial()
    {
        // From the root: the exact name in the root, then the folders, then the rest; node_modules last.
        var names = Names("report");
        Assert.Equal("report", names[^1]);   // the folder inside node_modules
        Assert.True(Array.IndexOf(names, "report.txt") < Array.IndexOf(names, "MyReportView.cs"));
        Assert.True(Array.IndexOf(names, "reports") < Array.IndexOf(names, "MyReportView.cs"));
        // From "old": what is in it comes first.
        var old = ix.Find(Path.Combine(root, "old"))!.Value;
        Assert.Equal("report-2019.txt", Names("report", old)[0]);
        var q = SearchQuery.Parse("report");
        Assert.Equal(0, q.Quality("report.txt"));
        Assert.Equal(1, q.Quality("reports"));
        Assert.Equal(2, q.Quality("MyReportView.cs"));
        Assert.Equal(new[] { (2, 6) }, q.Highlights("MyReportView.cs"));
        Assert.Equal(new[] { "IMG_0003.dng", "IMG_0002.jpg", "IMG_0001.jpg" }, Names("img sort:size"));
        Assert.Equal(new[] { "IMG_0001.jpg", "IMG_0002.jpg", "IMG_0003.dng" }, Names("img sort:name"));
    }

    [Fact]
    public void Results_panel_keys_move_and_reveal()
    {
        using var surface = SKSurface.Create(new SKImageInfo(1400, 900));
        var state = new WorkspaceState();
        using var stage = new Stage(new IndexService(), new DefaultShellService(), state, new InProcessClipboard()) { FixedDt = 1 / 60f };
        void Frames(int n) { for (int i = 0; i < n; i++) { stage.Frame(surface.Canvas, 1400, 900, surface); Thread.Sleep(2); } }
        stage.Scan(root);
        for (int i = 0; i < 1500 && !stage.Ready; i++) Frames(1);
        Assert.True(stage.Ready);
        stage.TypeForShot("img sort:name");
        for (int i = 0; i < 500 && stage.SearchResultCount < 3; i++) Frames(1);
        Assert.Equal(3, stage.SearchResultCount);
        stage.Push(new In { Kind = InKind.Key, Key = Keys.Down });
        stage.Push(new In { Kind = InKind.Key, Key = Keys.Enter });
        Frames(6);
        Assert.Equal(Path.Combine(root, "photos", "IMG_0002.jpg"), stage.SelectedPath);
        Assert.Equal("img sort:name", state.RecentSearches[0]);
    }
}
