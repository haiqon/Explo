// Explo, MIT License. See LICENSE.
// Open With, Properties and the context-menu flow follow UltraExplorer (https://github.com/So2K/UltraExplorer),
//   src/UltraExplorer/Services/NativeShellService.cs and MainWindow.ShellMenus.cs.
//   Copyright (c) 2026 UltraExplorer contributors, MIT License.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Explo.Shell;

namespace Explo.Platform.Windows;

/// <summary>Windows shell backend: Explorer, Open With, the Properties sheet and Explorer's own context menu.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsShellService : IShellService
{
    const uint SPI_GETCLIENTAREAANIMATION = 0x1042;
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SystemParametersInfo(uint action, uint param, out int value, uint winIni);

    /// <summary>Settings → Accessibility → Visual effects → "Animation effects" off.</summary>
    public bool PrefersReducedMotion => SystemParametersInfo(SPI_GETCLIENTAREAANIMATION, 0, out int on, 0) && on == 0;

    public bool IsElevated => Elevation.IsElevated;

    public void Open(string path)
    {
        // With administrator rights, files open through Explorer, which starts them with the user's normal rights:
        // a document or program opened from Explo does not run as administrator too.
        if (Elevation.IsElevated)
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = false, ArgumentList = { path } }); return; }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { }
        }
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { }
    }

    public void Reveal(string path)
    {
        try
        {
            var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            if (Directory.Exists(path)) psi.ArgumentList.Add(path);
            else { psi.ArgumentList.Add("/select,"); psi.ArgumentList.Add(path); }
            Process.Start(psi);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    public bool CanOpenWith => true;

    public void OpenWith(string path, IntPtr owner) => DialogThread.Run(() =>
    {
        var info = new OpenAsInfo { cszFile = path, cszClass = null, oaifInFlags = OaifAllowRegistration | OaifExec };
        SHOpenWithDialog(owner, ref info);
    });

    public bool CanShowProperties => true;

    // The Properties sheet and Open With run on a thread of their own: the property sheet's handlers (any installed
    // program's) call back into the thread that asked, and on the window's UI thread that froze Explo (found in QA).
    public void ShowProperties(string path, IntPtr owner) => DialogThread.Run(() => SHObjectProperties(owner, ShopFilePath, path, null));

    public bool CanShowContextMenu => true;

    /// <summary>Must be called on the owner window's thread (STA, with a message loop).</summary>
    public ShellMenuResult ShowContextMenu(IReadOnlyList<string> paths, bool background, IntPtr owner, int screenX, int screenY, bool extended)
    {
        if (paths.Count == 0) return default;
        EnsureOle();
        var menu = background
            ? ShellContextMenu.ForFolderBackground(paths[0], owner, extended)
            : ShellContextMenu.ForItems(paths, owner, extended, offerNew: true);
        if (menu == null) return default;
        using (menu)
        {
            var choice = menu.Show(owner, screenX, screenY);
            if (choice.Pick != ShellMenuPick.Shell) return new ShellMenuResult(true, null);
            // Explo runs these itself: deleting goes through its queue (undo), renaming through its own field.
            if (!choice.IsNew && choice.Verb is "delete" or "rename") return new ShellMenuResult(true, choice.Verb);
            menu.Invoke(choice, screenX, screenY);
            return new ShellMenuResult(true, null);
        }
    }

    [ThreadStatic] static bool oleReady;

    /// <summary>
    /// The Shell's Copy and Cut go through OleSetClipboard, which fails silently on a thread where OLE is not
    /// initialised (found in QA: COM alone is not enough). Avalonia initialises OLE for drag and drop, but the
    /// menu must not depend on that.
    /// </summary>
    static void EnsureOle()
    {
        if (oleReady) return;
        int hr = OleInitialize(IntPtr.Zero);
        oleReady = hr >= 0;   // S_OK or S_FALSE (already initialised); held for the thread's life
    }

    [DllImport("ole32.dll")] static extern int OleInitialize(IntPtr reserved);

    const int ShopFilePath = 2;
    const int OaifAllowRegistration = 0x1, OaifExec = 0x4;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct OpenAsInfo
    {
        public string cszFile;
        public string? cszClass;
        public int oaifInFlags;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHOpenWithDialog(IntPtr hwnd, ref OpenAsInfo info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SHObjectProperties(IntPtr hwnd, int type, string obj, string? page);
}

/// <summary>
/// One STA thread with a message loop for the shell's dialogs (Properties, Open With). It lives as long as Explo, so
/// a modeless sheet created on it keeps working after the call returns, and the window's own thread never waits on it.
/// </summary>
[SupportedOSPlatform("windows")]
static class DialogThread
{
    static readonly object Gate = new();
    static readonly Queue<Action> Work = new();
    static readonly AutoResetEvent Wake = new(false);
    static Thread? thread;

    public static void Run(Action a)
    {
        lock (Gate)
        {
            Work.Enqueue(a);
            if (thread == null)
            {
                thread = new Thread(Loop) { IsBackground = true, Name = "Explo shell dialogs" };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
            }
        }
        Wake.Set();
    }

    static void Loop()
    {
        var handles = new[] { Wake.SafeWaitHandle.DangerousGetHandle() };
        while (true)
        {
            MsgWaitForMultipleObjectsEx(1, handles, 0xFFFFFFFF, 0x04FF /* QS_ALLINPUT */, 0x4 /* MWMO_INPUTAVAILABLE */);
            while (true)
            {
                Action? next;
                lock (Gate) next = Work.Count > 0 ? Work.Dequeue() : null;
                if (next == null) break;
                try { next(); } catch (Exception ex) when (ex is COMException or ArgumentException or InvalidOperationException) { }
            }
            while (PeekMessageW(out var msg, IntPtr.Zero, 0, 0, 1 /* PM_REMOVE */))
            {
                if (IsDialogMessageAny(ref msg)) continue;
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }
    }

    /// <summary>Tab, Enter and Escape in the property sheet (a modeless dialog needs IsDialogMessage).</summary>
    static bool IsDialogMessageAny(ref Msg msg)
    {
        var root = GetAncestor(msg.hwnd, 2 /* GA_ROOT */);
        return root != IntPtr.Zero && PropSheet_GetCurrentPageHwnd(root) != IntPtr.Zero && IsDialogMessageW(root, ref msg);
    }

    static IntPtr PropSheet_GetCurrentPageHwnd(IntPtr sheet) => SendMessageW(sheet, 0x0476 /* PSM_GETCURRENTPAGEHWND */, IntPtr.Zero, IntPtr.Zero);

    [StructLayout(LayoutKind.Sequential)]
    struct Msg { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
    [DllImport("user32.dll")] static extern uint MsgWaitForMultipleObjectsEx(uint count, IntPtr[] handles, uint ms, uint wake, uint flags);
    [DllImport("user32.dll")] static extern bool PeekMessageW(out Msg msg, IntPtr hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref Msg msg);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(ref Msg msg);
    [DllImport("user32.dll")] static extern bool IsDialogMessageW(IntPtr dlg, ref Msg msg);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] static extern IntPtr SendMessageW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
}
