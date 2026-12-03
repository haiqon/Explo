// Explo, MIT License. See LICENSE.
// Interoperability with Explorer, through Explorer's own Shell handlers (the code behind its context menu),
// on files in a temporary folder. Windows only.
using System.Runtime.InteropServices;
using Explo.Platform.Windows;
using Xunit;
using Xunit.Abstractions;

namespace Explo.Tests;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
[Collection("system clipboard")]   // one clipboard for the whole session: not at the same time
public sealed class ShellInteropTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "explo-shell-" + Guid.NewGuid().ToString("N")[..8]);
    readonly ITestOutputHelper log;

    public ShellInteropTests(ITestOutputHelper log) { this.log = log; Directory.CreateDirectory(dir); }
    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    /// <summary>Shell handlers want an STA thread that pumps messages.</summary>
    static void OnSta(Action a)
    {
        Exception? err = null;
        // As on Avalonia's UI thread, OLE is initialised (the Shell's copy goes through OleSetClipboard).
        var t = new Thread(() => { try { OleInitialize(IntPtr.Zero); a(); OleFlushClipboard(); } catch (Exception ex) { err = ex; } finally { OleUninitialize(); } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(60)), "STA work timed out");
        if (err != null) throw new Xunit.Sdk.XunitException(err.ToString());
    }

    [DllImport("ole32.dll")] static extern int OleInitialize(IntPtr reserved);
    [DllImport("ole32.dll")] static extern void OleUninitialize();
    [DllImport("ole32.dll")] static extern int OleFlushClipboard();

    [StructLayout(LayoutKind.Sequential)]
    struct Msg { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr CreateWindowExW(int ex, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr p);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
    /// <summary>A hidden top-level window, as Explo's own window is the owner in the app.</summary>
    static IntPtr Owner() => CreateWindowExW(0, "STATIC", "Explo test owner", 0, 0, 0, 10, 10, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
    [DllImport("user32.dll")] static extern bool PeekMessageW(out Msg m, IntPtr h, uint a, uint b, uint remove);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref Msg m);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(ref Msg m);

    static bool PumpUntil(Func<bool> ok, int ms)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < end)
        {
            while (PeekMessageW(out var m, IntPtr.Zero, 0, 0, 1)) { TranslateMessage(ref m); DispatchMessageW(ref m); }
            if (ok()) return true;
            Thread.Sleep(20);
        }
        return ok();
    }

    /// <summary>Runs a menu item as a click on it does in the app: by its command id, not by verb name.</summary>
    static void Click(ShellContextMenu menu, string verb)
    {
        var item = menu.ReadItems(menu.Handle).First(i => !i.IsSeparator && string.Equals(menu.VerbOf(i.Id), verb, StringComparison.OrdinalIgnoreCase));
        menu.Invoke(menu.Resolve(item.Id), 0, 0);
    }

    string[] Verbs(ShellContextMenu menu) =>
        menu.ReadItems(menu.Handle).Where(i => !i.IsSeparator).Select(i => menu.VerbOf(i.Id)).Where(v => v.Length > 0).ToArray();

    [Fact]
    public void Explorer_menu_for_a_file_has_the_usual_verbs()
    {
        if (!OperatingSystem.IsWindows()) return;
        var f = Path.Combine(dir, "doc.txt"); File.WriteAllText(f, "x");
        OnSta(() =>
        {
            using var menu = ShellContextMenu.ForItems(new[] { f }, IntPtr.Zero, extended: false, offerNew: false);
            Assert.NotNull(menu);
            var verbs = Verbs(menu!);
            log.WriteLine("verbs: " + string.Join(", ", verbs));
            foreach (var v in new[] { "open", "cut", "copy", "delete", "rename", "properties" })
                Assert.Contains(v, verbs, StringComparer.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void Explorer_copy_and_cut_are_read_by_Explo()
    {
        if (!OperatingSystem.IsWindows()) return;
        var a = Path.Combine(dir, "a.txt"); File.WriteAllText(a, "a");
        var clip = new WindowsClipboard();
        OnSta(() =>
        {
            var owner = Owner();
            uint before = clip.Sequence;
            using (var menu = ShellContextMenu.ForItems(new[] { a }, owner, false, false)!) Click(menu, "copy");
            bool ok = PumpUntil(() => clip.Sequence != before && clip.GetFiles() is { } g && g.Paths.Contains(a), 5000);
            Assert.True(ok, $"Explorer's copy not seen: seq {before}->{clip.Sequence}, files {string.Join("|", clip.GetFiles()?.Paths ?? Array.Empty<string>())}");
            Assert.False(clip.GetFiles()!.Value.Cut);

            before = clip.Sequence;
            using (var menu = ShellContextMenu.ForItems(new[] { a }, owner, false, false)!) Click(menu, "cut");
            Assert.True(PumpUntil(() => clip.Sequence != before && clip.GetFiles() is { Cut: true }, 5000), "Explorer's cut not seen as cut");
            DestroyWindow(owner);
        });
    }

    [Fact]
    public void Explorer_pastes_what_Explo_copied_and_cut()
    {
        if (!OperatingSystem.IsWindows()) return;
        var src = Directory.CreateDirectory(Path.Combine(dir, "src")).FullName;
        var dst = Directory.CreateDirectory(Path.Combine(dir, "dst")).FullName;
        var one = Path.Combine(src, "one.txt"); File.WriteAllText(one, "1");
        var two = Path.Combine(src, "two.txt"); File.WriteAllText(two, "2");
        var clip = new WindowsClipboard();
        OnSta(() =>
        {
            Assert.True(clip.SetFiles(new[] { one }, cut: false));
            using (var bg = ShellContextMenu.ForFolderBackground(dst, IntPtr.Zero, false)!) bg.InvokeVerb("paste");
            Assert.True(PumpUntil(() => File.Exists(Path.Combine(dst, "one.txt")), 15000), "Explorer did not paste Explo's copy");
            Assert.True(File.Exists(one), "a copy must leave the source");

            Assert.True(clip.SetFiles(new[] { two }, cut: true));
            using (var bg = ShellContextMenu.ForFolderBackground(dst, IntPtr.Zero, false)!) bg.InvokeVerb("paste");
            Assert.True(PumpUntil(() => File.Exists(Path.Combine(dst, "two.txt")) && !File.Exists(two), 15000), "Explorer did not move Explo's cut");
        });
    }
}
