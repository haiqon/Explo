// Explo, MIT License. See LICENSE.
// Writes files the way Explorer does (CF_HDROP plus "Preferred DropEffect"), as UltraExplorer does
//   (https://github.com/So2K/UltraExplorer, src/UltraExplorer/Services/NativeShellService.cs,
//   CopyPathsToClipboard / GetClipboardPayload), here in plain Win32 instead of WPF's DataObject.
//   Copyright (c) 2026 UltraExplorer contributors, MIT License.

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Explo.Shell;

namespace Explo.Platform.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsClipboard : IFileClipboard
{
    const uint CfHdrop = 15;
    const uint GmemMoveable = 0x2;
    const int DropEffectCopy = 1, DropEffectMove = 2;
    static readonly uint PreferredDropEffect = RegisterClipboardFormatW("Preferred DropEffect");
    IntPtr owner;

    public uint Sequence => GetClipboardSequenceNumber();

    /// <summary>
    /// SetClipboardData needs an owner window, and Windows sends that window messages synchronously when another
    /// program takes the clipboard. It therefore lives on a thread of its own that pumps messages, so no other
    /// program ever waits on Explo's render thread.
    /// </summary>
    IntPtr Owner()
    {
        if (owner != IntPtr.Zero) return owner;
        using var ready = new ManualResetEventSlim();
        var t = new Thread(() =>
        {
            owner = CreateWindowExW(0, "STATIC", "Explo clipboard", 0, 0, 0, 0, 0, new IntPtr(-3), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            ready.Set();
            while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref msg); DispatchMessageW(ref msg); }
        }) { IsBackground = true, Name = "Explo clipboard owner" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        ready.Wait();
        return owner;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Msg { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
    [DllImport("user32.dll")] static extern int GetMessageW(out Msg msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref Msg msg);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(ref Msg msg);

    bool Open()
    {
        // The clipboard is shared: another program may hold it for a moment.
        for (int i = 0; i < 10; i++) { if (OpenClipboard(Owner())) return true; Thread.Sleep(20); }
        return false;
    }

    public bool SetFiles(IReadOnlyList<string> paths, bool cut)
    {
        if (paths.Count == 0 || !Open()) return false;
        try
        {
            EmptyClipboard();
            // DROPFILES header (20 bytes), then the paths as wide strings, double-NUL terminated.
            var list = string.Join("\0", paths) + "\0\0";
            int bytes = 20 + list.Length * 2;
            var h = GlobalAlloc(GmemMoveable, (UIntPtr)bytes);
            var p = GlobalLock(h);
            Marshal.WriteInt32(p, 0, 20);   // pFiles
            Marshal.WriteInt32(p, 4, 0); Marshal.WriteInt32(p, 8, 0); // pt
            Marshal.WriteInt32(p, 12, 0);   // fNC
            Marshal.WriteInt32(p, 16, 1);   // fWide
            Marshal.Copy(list.ToCharArray(), 0, p + 20, list.Length);
            GlobalUnlock(h);
            if (SetClipboardData(CfHdrop, h) == IntPtr.Zero) { GlobalFree(h); return false; }

            var e = GlobalAlloc(GmemMoveable, (UIntPtr)4);
            Marshal.WriteInt32(GlobalLock(e), cut ? DropEffectMove : DropEffectCopy);
            GlobalUnlock(e);
            if (SetClipboardData(PreferredDropEffect, e) == IntPtr.Zero) GlobalFree(e);
            return true;
        }
        finally { CloseClipboard(); }
    }

    public (IReadOnlyList<string> Paths, bool Cut)? GetFiles()
    {
        if (!IsClipboardFormatAvailable(CfHdrop) || !Open()) return null;
        try
        {
            var h = GetClipboardData(CfHdrop);
            if (h == IntPtr.Zero) return null;
            uint n = DragQueryFileW(h, 0xFFFFFFFF, null, 0);
            var paths = new List<string>((int)n);
            for (uint i = 0; i < n; i++)
            {
                uint len = DragQueryFileW(h, i, null, 0);
                var buf = new char[len + 1];
                DragQueryFileW(h, i, buf, len + 1);
                paths.Add(new string(buf, 0, (int)len));
            }
            bool cut = false;
            var e = GetClipboardData(PreferredDropEffect);
            if (e != IntPtr.Zero)
            {
                var p = GlobalLock(e);
                if (p != IntPtr.Zero) { cut = (Marshal.ReadInt32(p) & DropEffectMove) != 0; GlobalUnlock(e); }
            }
            return paths.Count == 0 ? null : (paths, cut);
        }
        finally { CloseClipboard(); }
    }

    [DllImport("user32.dll", SetLastError = true)] static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern bool EmptyClipboard();
    [DllImport("user32.dll")] static extern IntPtr SetClipboardData(uint format, IntPtr mem);
    [DllImport("user32.dll")] static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterClipboardFormatW(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr CreateWindowExW(int exStyle, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr mem);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr mem);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr mem);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern uint DragQueryFileW(IntPtr drop, uint index, char[]? file, uint size);
}
