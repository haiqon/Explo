// Explo, MIT License. See LICENSE.
// Quick Look: the preview providers on real files, and the overlay on a headless Stage. Every test writes only
// inside its own temporary folder.
using System.IO.Compression;
using Explo.FileSystem;
using Explo.Indexer;
using Explo.Platform.Windows;
using Explo.Preview;
using Explo.Shell;
using Explo.UI;
using Explo.Workspaces;
using SkiaSharp;
using Xunit;

namespace Explo.Tests;

public sealed class QuickLookTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "explo-ql-" + Guid.NewGuid().ToString("N")[..8]);
    string P(string n) => Path.Combine(dir, n);

    public QuickLookTests()
    {
        Directory.CreateDirectory(dir);
        using (var bmp = new SKBitmap(300, 200))
        {
            using (var c = new SKCanvas(bmp)) c.Clear(SKColors.OrangeRed);
            using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(P("pic.png"), data.ToArray());
        }
        File.WriteAllText(P("code.cs"), string.Join("\n", Enumerable.Range(1, 120).Select(i => $"// line {i}")));
        File.WriteAllText(P("big.log"), new string('x', 100) + "\n" + string.Concat(Enumerable.Repeat(new string('y', 99) + "\n", 25_000)));
        using (var z = ZipFile.Open(P("pack.zip"), ZipArchiveMode.Create))
        {
            foreach (var n in new[] { "a.txt", "docs/b.md", "docs/deep/c.json" })
                using (var w = new StreamWriter(z.CreateEntry(n).Open())) w.Write(new string('z', 5000));
        }
        File.WriteAllBytes(P("doc.bin"), "%PDF-1.7\n%binary"u8.ToArray().Concat(new byte[2000]).ToArray());
        File.WriteAllBytes(P("fake.txt"), new byte[] { 0x41, 0x00, 0x42, 0x00 });
    }

    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    [Fact]
    public void Each_kind_of_file_gets_the_right_preview()
    {
        var s = new PreviewService(Array.Empty<IPreviewProvider>());
        using (var img = s.Load(P("pic.png"), 2048, full: true)!)
        {
            Assert.Equal("image", img.Kind);
            Assert.Equal(300, img.Image!.Width);
            Assert.Contains(img.Details, d => d.Key == "Dimensions" && d.Value == "300 × 200");
        }
        var code = s.Load(P("code.cs"), full: true)!;
        Assert.Equal("text", code.Kind);
        Assert.False(code.Truncated);
        Assert.Contains(code.Details, d => d.Key == "Lines" && d.Value == "120");

        var log = s.Load(P("big.log"), full: true)!;
        Assert.True(log.Truncated);                       // 2.5 MB: Quick Look reads the first megabyte
        Assert.InRange(log.Text!.Length, 1 << 19, 1 << 20);
        Assert.True(s.Load(P("big.log"))!.Text!.Length <= 8192);   // the info panel reads a glance

        var zip = s.Load(P("pack.zip"), full: true)!;
        Assert.Equal("archive", zip.Kind);
        Assert.Equal(new[] { "a.txt", "docs/b.md", "docs/deep/c.json" }, zip.Entries!.Select(e => e.Name));
        Assert.All(zip.Entries!, e => Assert.Equal(5000, e.Size));

        var bin = s.Load(P("doc.bin"), full: true)!;
        Assert.Equal("hex", bin.Kind);
        Assert.Contains(bin.Details, d => d.Key == "Signature" && d.Value == "PDF document");

        // A ".txt" that holds binary data is shown as bytes, not as garbled text.
        Assert.Equal("hex", s.Load(P("fake.txt"), full: true)!.Kind);
    }

    [Fact]
    public void Windows_thumbnail_handlers_give_a_picture()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var shell = new ShellThumbnailPreview();
        using var r = shell.Load(P("pic.png"), 512, true, default);
        Assert.NotNull(r);
        Assert.Equal("image", r!.Kind);
        Assert.True(r.Image!.Width > 0 && r.Image.Height > 0);
    }

    [Fact]
    public void Space_opens_quick_look_arrows_walk_the_folder_and_escape_closes()
    {
        var stage = new Stage(new IndexService(), new DefaultShellService(), new WorkspaceState(), new InProcessClipboard(), null, new DefaultChangeWatcherFactory()) { FixedDt = 1 / 60f };
        using var surface = SKSurface.Create(new SKImageInfo(1400, 900));
        void Frames(int n) { for (int i = 0; i < n; i++) { stage.Frame(surface.Canvas, 1400, 900, surface); Thread.Sleep(3); } }
        void Key(Keys k) { stage.Push(new In { Kind = InKind.Key, Key = k }); Frames(2); }
        void Pump(Func<bool> until, string what) { for (int i = 0; i < 1500 && !until(); i++) Frames(1); Assert.True(until(), what); }
        try
        {
            stage.Scan(dir);
            Pump(() => stage.Ready, "scan");
            stage.SelectByName("code.cs");
            Frames(3);
            Key(Keys.Space);
            Assert.Equal(P("code.cs"), stage.QuickLookPath);
            Pump(() => !stage.QuickLookBusy, "preview loaded");
            Assert.Equal("text", stage.QuickLookKind);

            // Siblings in the order they are drawn: largest first.
            var order = new DirectoryInfo(dir).GetFiles().OrderByDescending(f => f.Length).Select(f => f.FullName).ToList();
            int at = order.IndexOf(P("code.cs"));
            Key(Keys.Right);
            Assert.Equal(order[at + 1], stage.QuickLookPath);
            Assert.Equal(order[at + 1], stage.SelectedPath);   // the selection walks along
            Key(Keys.Left); Key(Keys.Left);
            Assert.Equal(order[at - 1], stage.QuickLookPath);

            Key(Keys.Escape);
            Assert.Null(stage.QuickLookPath);
            Frames(60);
            // Closed for good: Space on the root shows the folder summary.
            stage.SelectByName(Path.GetFileName(dir));
            Key(Keys.Home);
            Key(Keys.Space);
            Assert.Equal("folder", stage.QuickLookKind);
        }
        finally { stage.Dispose(); }
    }
}
