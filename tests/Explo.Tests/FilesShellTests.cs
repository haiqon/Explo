// Explo, MIT License. See LICENSE.
// Files with the real Windows shell, without touching the mouse or keyboard of the desktop: the clipboard against
// Explorer's own Copy / Cut / Paste verbs, the real Recycle Bin (delete and restore one temporary file) and
// shortcuts to folders. Every file lives in a temporary folder.
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Explo.Core;
using Explo.FileSystem;
using Explo.Indexer;
using Explo.Platform.Windows;
using Explo.Shell;
using Explo.UI;
using Explo.Workspaces;
using SkiaSharp;
using Xunit;

namespace Explo.Tests;

[SupportedOSPlatform("windows")]
public sealed class FilesShellTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "explo-fshell-" + Guid.NewGuid().ToString("N")[..8]);
    string Src => Path.Combine(root, "src");
    string Dst => Path.Combine(root, "dst");

    public FilesShellTests()
    {
        Directory.CreateDirectory(Src);
        Directory.CreateDirectory(Dst);
        File.WriteAllText(Path.Combine(Src, "one.txt"), "one");
        File.WriteAllText(Path.Combine(Src, "two.txt"), "two");
    }

    public void Dispose() { try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    /// <summary>Shell COM wants a single-threaded apartment.</summary>
    static void Sta(Action a)
    {
        Exception? err = null;
        var t = new Thread(() => { try { a(); } catch (Exception ex) { err = ex; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (err != null) throw err;
    }

    static dynamic ShellApp() => Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;

    static void Wait(Func<bool> until, string what, int ms = 15000)
    {
        var end = Environment.TickCount64 + ms;
        while (!until() && Environment.TickCount64 < end) Thread.Sleep(50);
        Assert.True(until(), what);
    }

    [Fact]
    public void Files_copied_in_Explo_paste_in_Explorer()
    {
        if (!OperatingSystem.IsWindows()) return;
        var clip = new WindowsClipboard();
        Assert.True(clip.SetFiles(new[] { Path.Combine(Src, "one.txt"), Path.Combine(Src, "two.txt") }, cut: false));
        // Explorer's own Paste on the target folder reads what Explo put on the clipboard.
        Sta(() => ShellApp().NameSpace(Dst).Self.InvokeVerb("paste"));
        Wait(() => File.Exists(Path.Combine(Dst, "one.txt")) && File.Exists(Path.Combine(Dst, "two.txt")), "Explorer pasted both files");
        Assert.True(File.Exists(Path.Combine(Src, "one.txt")), "a copy, not a move");
    }

    [Fact]
    public void Files_cut_in_Explo_move_when_pasted_in_Explorer()
    {
        if (!OperatingSystem.IsWindows()) return;
        var clip = new WindowsClipboard();
        Assert.True(clip.SetFiles(new[] { Path.Combine(Src, "two.txt") }, cut: true));
        Sta(() => ShellApp().NameSpace(Dst).Self.InvokeVerb("paste"));
        Wait(() => File.Exists(Path.Combine(Dst, "two.txt")) && !File.Exists(Path.Combine(Src, "two.txt")), "Explorer moved the cut file");
    }

    /// <summary>
    /// Explorer's own Copy / Cut, read by Explo. The shell's verbs only work from an interactive process that keeps
    /// its thread alive, so the QA script runs the verb and then this test with EXPLO_EXPECT_CLIPBOARD set to the
    /// path (and EXPLO_EXPECT_CUT=1 for a cut); without it the test does nothing.
    /// </summary>
    [Fact]
    public void Reads_files_Explorer_put_on_the_clipboard()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("EXPLO_EXPECT_CLIPBOARD") is not { Length: > 0 } want) return;
        bool cutWanted = Environment.GetEnvironmentVariable("EXPLO_EXPECT_CUT") == "1";
        var got = new WindowsClipboard().GetFiles();
        Assert.True(got != null, "Explo found no files on the clipboard");
        Assert.Contains(want, got!.Value.Paths);
        Assert.Equal(cutWanted, got.Value.Cut);
    }

    sealed class Rig : IDisposable
    {
        public readonly Stage Stage;
        readonly SKSurface surface = SKSurface.Create(new SKImageInfo(1400, 900));
        public Rig()
        {
            // Files asks the platform services for the bin and shortcuts, as the app registers them.
            PlatformServices.Register<IRecycleBin>(new WindowsRecycleBin());
            PlatformServices.Register<ILinkResolver>(new WindowsLinkResolver());
            Stage = new Stage(new IndexService(), new DefaultShellService(), new WorkspaceState(), new WindowsClipboard(), new WindowsTrash()) { FixedDt = 1 / 60f };
        }
        public void Pump(Func<bool> until, string what, int maxFrames = 3000)
        {
            for (int i = 0; i < maxFrames && !until(); i++) { Stage.Frame(surface.Canvas, 1400, 900, surface); Thread.Sleep(4); }
            Assert.True(until(), what);
        }
        public void Key(Keys k, bool ctrl = false, bool shift = false) { Stage.Push(new In { Kind = InKind.Key, Key = k, Ctrl = ctrl, Shift = shift }); for (int i = 0; i < 3; i++) Stage.Frame(surface.Canvas, 1400, 900, surface); }
        public void Dispose() { Stage.Dispose(); surface.Dispose(); }
    }

    [Fact]
    public void Delete_goes_to_the_real_Recycle_Bin_and_restores_from_its_view()
    {
        if (!OperatingSystem.IsWindows()) return;
        var file = Path.Combine(Src, "bin-" + Guid.NewGuid().ToString("N")[..8] + ".txt");
        File.WriteAllText(file, "restore me");
        using var rig = new Rig();
        rig.Stage.StartFiles(Src);
        rig.Pump(() => rig.Stage.FilesNames.Contains(Path.GetFileName(file)) && !rig.Stage.FilesBusy, "listed");
        rig.Stage.FilesSelectForShot(Path.GetFileName(file));
        rig.Pump(() => rig.Stage.FilesSelection.Count == 1, "selected");
        rig.Key(Keys.Delete);
        rig.Pump(() => !File.Exists(file), "sent to the bin");
        Assert.Contains(new WindowsRecycleBin().List(), b => string.Equals(b.OriginalPath, file, StringComparison.OrdinalIgnoreCase));

        // The Recycle Bin view lists it; Enter restores it.
        rig.Stage.FilesNavigate(Places.RecycleBin);
        rig.Pump(() => rig.Stage.FilesLocation == Places.RecycleBin && !rig.Stage.FilesBusy && rig.Stage.FilesNames.Contains(Path.GetFileName(file)), "bin listed", 6000);
        rig.Stage.FilesSelectForShot(Path.GetFileName(file));
        rig.Pump(() => rig.Stage.FilesSelection.Count == 1, "selected in the bin");
        rig.Key(Keys.Enter);
        rig.Pump(() => File.Exists(file), "restored");
        Assert.Equal("restore me", File.ReadAllText(file));
    }

    [Fact]
    public void A_shortcut_to_a_folder_opens_the_folder()
    {
        if (!OperatingSystem.IsWindows()) return;
        var lnk = Path.Combine(Src, "To dst.lnk");
        WindowsLinkResolver.Create(lnk, Dst);
        using var rig = new Rig();
        rig.Stage.StartFiles(Src);
        rig.Pump(() => rig.Stage.FilesNames.Contains("To dst.lnk") && !rig.Stage.FilesBusy, "listed");
        rig.Stage.FilesSelectForShot("To dst.lnk");
        rig.Pump(() => rig.Stage.FilesSelection.Count == 1, "selected");
        rig.Key(Keys.Enter);
        rig.Pump(() => rig.Stage.FilesLocation == Dst, "followed the shortcut");
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string? cls, string title);
    [DllImport("user32.dll")] static extern IntPtr PostMessageW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);

    [Fact]
    public void Properties_open_without_blocking_the_caller_and_close()
    {
        if (!OperatingSystem.IsWindows()) return;
        var file = Path.Combine(Src, "props-" + Guid.NewGuid().ToString("N")[..6] + ".txt");
        File.WriteAllText(file, "p");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        new WindowsShellService().ShowProperties(file, IntPtr.Zero);
        Assert.True(sw.ElapsedMilliseconds < 500, $"the call took {sw.ElapsedMilliseconds} ms");
        // The sheet appears on Explo's dialog thread (its title is "<name> Properties" in English Windows).
        IntPtr sheet = IntPtr.Zero;
        for (int i = 0; i < 100 && sheet == IntPtr.Zero; i++) { Thread.Sleep(50); sheet = FindWindowW(null, Path.GetFileName(file) + " Properties"); }
        // In another display language the title differs; the call still returned at once.
        if (sheet == IntPtr.Zero && System.Globalization.CultureInfo.InstalledUICulture.TwoLetterISOLanguageName != "en") return;
        Assert.NotEqual(IntPtr.Zero, sheet);
        PostMessageW(sheet, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
        for (int i = 0; i < 60 && FindWindowW(null, Path.GetFileName(file) + " Properties") != IntPtr.Zero; i++) Thread.Sleep(50);
        Assert.Equal(IntPtr.Zero, FindWindowW(null, Path.GetFileName(file) + " Properties"));
    }
}
