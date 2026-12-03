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
[Collection("system clipboard")]   // one clipboard for the whole session: not at the same time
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

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr CreateWindowExW(int ex, string cls, string title, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int GetMessageW(out WinMsg msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref WinMsg msg);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(ref WinMsg msg);
    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeoutW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr result);
    [DllImport("user32.dll")] static extern bool PostThreadMessageW(uint thread, uint msg, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr hwnd);
    [StructLayout(LayoutKind.Sequential)] struct WinMsg { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

    /// <summary>
    /// The real call passes Explo's window as the owner; that window lives on another thread (Avalonia's), which keeps
    /// pumping its own messages. While the sheet is up and after it closes, the owner must answer at once and stay
    /// enabled: a frozen owner is what the user saw after Alt+Enter.
    /// </summary>
    [Fact]
    public void Properties_keep_the_owner_window_responsive()
    {
        if (!OperatingSystem.IsWindows()) return;
        var file = Path.Combine(Src, "owner-" + Guid.NewGuid().ToString("N")[..6] + ".txt");
        File.WriteAllText(file, "p");
        IntPtr owner = IntPtr.Zero; uint ownerThread = 0;
        var ready = new ManualResetEventSlim();
        var ui = new Thread(() =>
        {
            owner = CreateWindowExW(0, "STATIC", "explo owner test", 0x10CF0000 /* WS_OVERLAPPEDWINDOW|WS_VISIBLE */, 0, 0, 300, 200, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            ownerThread = GetCurrentThreadId();
            ready.Set();
            while (GetMessageW(out var m, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref m); DispatchMessageW(ref m); }
            DestroyWindow(owner);
        }) { IsBackground = true };
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();
        ready.Wait();
        try
        {
            new WindowsShellService().ShowProperties(file, owner);
            var title = Path.GetFileName(file) + " Properties";
            IntPtr sheet = IntPtr.Zero;
            long worst = 0;
            for (int i = 0; i < 80; i++)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var ok = SendMessageTimeoutW(owner, 0 /* WM_NULL */, IntPtr.Zero, IntPtr.Zero, 0x2 /* SMTO_ABORTIFHUNG */, 2000, out _);
                worst = Math.Max(worst, sw.ElapsedMilliseconds);
                Assert.True(ok != IntPtr.Zero, $"the owner stopped answering after {i * 50} ms");
                if (sheet == IntPtr.Zero) sheet = FindWindowW(null, title);
                Thread.Sleep(50);
            }
            Assert.True(worst < 500, $"the owner took {worst} ms to answer");
            if (sheet == IntPtr.Zero && System.Globalization.CultureInfo.InstalledUICulture.TwoLetterISOLanguageName != "en") return;
            Assert.NotEqual(IntPtr.Zero, sheet);
            Assert.True(IsWindowEnabled(owner), "the sheet disabled the owner window");
            PostMessageW(sheet, 0x0010, IntPtr.Zero, IntPtr.Zero);
            for (int i = 0; i < 60 && FindWindowW(null, title) != IntPtr.Zero; i++) Thread.Sleep(50);
            Assert.Equal(IntPtr.Zero, FindWindowW(null, title));
            Assert.True(SendMessageTimeoutW(owner, 0, IntPtr.Zero, IntPtr.Zero, 0x2, 2000, out _) != IntPtr.Zero, "the owner is frozen after the sheet closed");
            Assert.True(IsWindowEnabled(owner), "the owner stayed disabled after the sheet closed");
        }
        finally { PostThreadMessageW(ownerThread, 0x0012 /* WM_QUIT */, IntPtr.Zero, IntPtr.Zero); }
    }
}
