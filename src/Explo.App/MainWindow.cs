// Explo, MIT License. See LICENSE.
// The single custom-drawn surface on a composition visual follows Chop (https://github.com/whostea/chop),
//   Program.cs (App, MainWindow, Surface, VisualHandler). Copyright (c) 2026 whostea, MIT License.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Rendering.Composition;
using Avalonia.Skia;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Explo.Core;
using Explo.Shell;
using Explo.UI;
using Explo.Workspaces;
using Keys = Explo.UI.Keys;

namespace Explo.App;

sealed class ExploApp : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d) d.MainWindow = new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }
}

sealed class MainWindow : Window
{
    /// <summary>The first window restores the saved tabs; another one (Ctrl+N) opens Files on <paramref name="folder"/>.</summary>
    public MainWindow(string? folder = null)
    {
        Title = AppInfo.Name;
        using (var ico = typeof(MainWindow).Assembly.GetManifestResourceStream("explo.ico"))
            if (ico != null) Icon = new WindowIcon(ico);
        Width = 1440; Height = 900; MinWidth = 900; MinHeight = 600;
        Background = new SolidColorBrush(Color.FromRgb(11, 12, 15));
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        bool secondary = folder != null;
        if (secondary) WindowStartupLocation = WindowStartupLocation.Manual;
        var state = WorkspaceState.Load();
        var stage = Bootstrap.CreateWindowStage(state);
        stage.Secondary = secondary;
        if (!secondary) stage.RunRulesByThemselves();   // the first Explo window runs automatic rules; later ones don't
        var surface = new Surface(this, stage);
        Content = surface;
        Opened += (_, _) =>
        {
            if (secondary) { surface.StartFiles(folder!); return; }
            surface.Start(Program.StartRoot ?? state.Root ?? ExploPaths.DefaultRoot, restoreTabs: Program.StartRoot == null);
            surface.CheckForUpdates();
        };
        // Dispose first: it records the open tabs in the state that is then saved. A second window keeps its
        // view settings (sorting, columns) but not its tabs.
        Closed += (_, _) =>
        {
            stage.Dispose();
            if (!secondary) state.Save();
            else { var main = WorkspaceState.Load(); main.FolderViews = state.FolderViews; main.Favorites = state.Favorites; main.Save(); }
        };
    }
}

/// <summary>
/// The only control in the window: forwards input to the Stage and lets it paint with Skia on the render thread.
/// </summary>
sealed class Surface : Control, IHost
{
    readonly Stage stage;
    readonly Window window;
    static readonly IBrush BgBrush = new SolidColorBrush(Color.FromRgb(11, 12, 15));
    static readonly object Wake = new();
    CompositionCustomVisual? visual;
    int wakePending;

    public Surface(Window w, Stage s)
    {
        window = w; stage = s;
        stage.Host = this;
        Focusable = true; ClipToBounds = true;
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragEnterEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => stage.Push(new In { Kind = InKind.DragLeave }));
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    /// <summary>The daily update check, once the window is up (not in --shot or tests).</summary>
    public void CheckForUpdates() => stage.Later(() => stage.CheckForUpdates(false));

    public void StartFiles(string folder)
    {
        Focus();
        stage.Later(() => stage.StartFiles(folder));
        Frame();
    }

    public void NewWindow(string folder) => Ui(() =>
    {
        var w = new MainWindow(folder) { Position = window.Position + new PixelPoint(36, 36), Width = window.Width, Height = window.Height };
        w.Show();
    });

    public void Start(string root, bool restoreTabs)
    {
        Focus();
        if (Directory.Exists(root) || File.Exists(root) || restoreTabs) stage.Later(() => stage.Start(root, restoreTabs));
        Frame();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        var comp = ElementComposition.GetElementVisual(this)?.Compositor;
        if (comp == null || visual != null) return;
        visual = comp.CreateCustomVisual(new VisualHandler(this));
        visual.Size = new Vector(Bounds.Width, Bounds.Height);
        ElementComposition.SetElementChildVisual(this, visual);
        visual.SendHandlerMessage(Wake);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        visual?.SendHandlerMessage(false);
        base.OnDetachedFromVisualTree(e);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var s = base.ArrangeOverride(finalSize);
        if (visual != null) { visual.Size = new Vector(s.Width, s.Height); visual.SendHandlerMessage(Wake); }
        return s;
    }

    public override void Render(DrawingContext context) => context.FillRectangle(BgBrush, new Rect(Bounds.Size));

    sealed class VisualHandler(Surface s) : CompositionCustomVisualHandler
    {
        bool running = true, scheduled;

        public override void OnMessage(object message)
        {
            if (message is bool on) running = on;
            if (running) Invalidate();
        }

        public override void OnAnimationFrameUpdate()
        {
            scheduled = false;
            if (running) Invalidate();
        }

        public override void OnRender(ImmediateDrawingContext context)
        {
            if (!running) return;
            var feature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (feature == null) return;
            using var lease = feature.Lease();
            float w = (float)EffectiveSize.X, h = (float)EffectiveSize.Y;
            if (w <= 0 || h <= 0) return;
            bool more = s.stage.Frame(lease.SkCanvas, w, h, lease.SkSurface);
            if (more && !scheduled) { scheduled = true; RegisterForNextAnimationFrameUpdate(); }
            // Nothing moves: sleep, but come back for what the Stage has timed (a blink, a notice fading, a refresh).
            else if (!more && float.IsFinite(s.stage.NextWake)) s.WakeAfter(s.stage.NextWake);
        }
    }

    DispatcherTimer? wakeTimer;

    /// <summary>One frame after <paramref name="seconds"/> (a later request replaces an earlier one).</summary>
    void WakeAfter(float seconds) => Dispatcher.UIThread.Post(() =>
    {
        if (wakeTimer == null)
        {
            wakeTimer = new DispatcherTimer(DispatcherPriority.Render);
            wakeTimer.Tick += (_, _) => { wakeTimer!.Stop(); visual?.SendHandlerMessage(Wake); };
        }
        wakeTimer.Stop();
        wakeTimer.Interval = TimeSpan.FromSeconds(Math.Max(0.001, seconds));
        wakeTimer.Start();
    });

    // ---------- IHost ----------

    public void Frame()
    {
        if (visual == null) return;
        if (Dispatcher.UIThread.CheckAccess()) { visual.SendHandlerMessage(Wake); return; }
        if (Interlocked.Exchange(ref wakePending, 1) != 0) return;
        Dispatcher.UIThread.Post(() => { wakePending = 0; visual?.SendHandlerMessage(Wake); }, DispatcherPriority.Render);
    }

    static void Ui(Action a) => Dispatcher.UIThread.Post(a);

    static readonly Cursor[] Cursors = { new(StandardCursorType.Arrow), new(StandardCursorType.Hand), new(StandardCursorType.Ibeam), new(StandardCursorType.SizeAll), new(StandardCursorType.No) };
    int lastCursor = -1;
    public void SetCursor(int kind)
    {
        if (kind == lastCursor) return;
        lastCursor = kind;
        Ui(() => Cursor = Cursors[Math.Clamp(kind, 0, Cursors.Length - 1)]);
    }

    public void Title(string s) => Ui(() => window.Title = s);

    public void Quit() => Ui(() => window.Close());

    public void ToggleFullscreen() => Ui(() => window.WindowState = window.WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen);

    public void CopyText(string text) => Ui(async () => { if (window.Clipboard is { } cb) await cb.SetTextAsync(text); });

    public void PickFolder(Action<string> done) => Ui(async () =>
    {
        var res = await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Explo.Core.L.T("Open a folder or drive in Explo"), AllowMultiple = false });
        var path = res.FirstOrDefault()?.TryGetLocalPath();
        if (path != null) done(path);
    });

    IntPtr Hwnd => window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
    static IShellService Shell => PlatformServices.Get<IShellService>() ?? new DefaultShellService();

    public void OpenWith(string path) => Ui(() => { try { Shell.OpenWith(path, Hwnd); } catch (Exception ex) { stage.Later(() => stage.Toast(ex.Message)); } });

    public void SystemProperties(string path) => Ui(() => { try { Shell.ShowProperties(path, Hwnd); } catch (Exception ex) { stage.Later(() => stage.Toast(ex.Message)); } });

    public bool ShowSystemMenu(IReadOnlyList<string> paths, bool background, float x, float y, bool extended, Action<string> intercepted)
    {
        var shell = Shell;
        if (!shell.CanShowContextMenu) return false;
        Ui(() =>
        {
            var p = this.PointToScreen(new Point(x, y));
            try
            {
                var r = shell.ShowContextMenu(paths, background, Hwnd, p.X, p.Y, extended);
                if (r.InterceptedVerb != null) intercepted(r.InterceptedVerb);
            }
            catch (Exception ex) { stage.Later(() => stage.Toast(ex.Message)); }
        });
        return true;
    }

    // ---------- drag and drop ----------

    PointerPressedEventArgs? lastPress;

    public void StartDrag(IReadOnlyList<string> paths) => Ui(async () =>
    {
        var press = lastPress;
        if (press == null || paths.Count == 0) return;
        var items = new List<IStorageItem>();
        foreach (var path in paths)
        {
            IStorageItem? it = Directory.Exists(path) ? await window.StorageProvider.TryGetFolderFromPathAsync(path)
                                                      : await window.StorageProvider.TryGetFileFromPathAsync(path);
            if (it != null) items.Add(it);
        }
        if (items.Count == 0) return;
#pragma warning disable CS0618 // DataObject: the files format still goes through it in Avalonia 11
        var data = new DataObject();
        data.Set(DataFormats.Files, items);
        Explo.Core.DiagLog.Write("drag", "started: " + Explo.Core.DiagLog.Paths(paths));
        var result = await DragDrop.DoDragDrop(press, data, DragDropEffects.Copy | DragDropEffects.Move);
        Explo.Core.DiagLog.Write("drag", $"ended: the target reported {result}");
#pragma warning restore CS0618
        // The system's drag loop ate the button release.
        var pos = press.GetPosition(this);
        stage.Push(new In { Kind = InKind.Up, Button = 0, X = (float)pos.X, Y = (float)pos.Y });
        stage.Push(new In { Kind = InKind.DragLeave });
    });

#pragma warning disable CS0618
    static string[] Files(DragEventArgs e) =>
        e.Data.GetFiles()?.Select(f => f.TryGetLocalPath()).Where(p => p != null).Select(p => p!).ToArray() ?? Array.Empty<string>();
#pragma warning restore CS0618

    In DragEv(InKind k, DragEventArgs e)
    {
        var p = e.GetPosition(this);
        var m = e.KeyModifiers;
        return new In { Kind = k, X = (float)p.X, Y = (float)p.Y, Files = Files(e), Ctrl = m.HasFlag(KeyModifiers.Control) || m.HasFlag(KeyModifiers.Meta), Shift = m.HasFlag(KeyModifiers.Shift), Alt = m.HasFlag(KeyModifiers.Alt) };
    }

    static DragDropEffects ToEffect(int e) => e == 1 ? DragDropEffects.Copy : e == 2 ? DragDropEffects.Move : DragDropEffects.None;

    void OnDragOver(object? sender, DragEventArgs e)
    {
        var ev = DragEv(InKind.DragOver, e);
        stage.Push(ev);
        // The folder under the pointer is found by the last frame; the effect follows Explorer's rules.
        e.DragEffects = ToEffect(stage.DropEffect(ev.Files!, ev.Ctrl, ev.Shift));
        e.Handled = true;
    }

    void OnDrop(object? sender, DragEventArgs e)
    {
        var ev = DragEv(InKind.Drop, e);
        e.DragEffects = ToEffect(stage.DropEffect(ev.Files!, ev.Ctrl, ev.Shift));
        stage.Push(ev);
        e.Handled = true;
    }

    // ---------- input ----------

    In Ev(InKind k, PointerEventArgs e)
    {
        var p = e.GetPosition(this);
        var m = e.KeyModifiers;
        return new In { Kind = k, X = (float)p.X, Y = (float)p.Y, Ctrl = m.HasFlag(KeyModifiers.Control) || m.HasFlag(KeyModifiers.Meta), Shift = m.HasFlag(KeyModifiers.Shift), Alt = m.HasFlag(KeyModifiers.Alt) };
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        Focus();
        var kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        int b = kind == PointerUpdateKind.LeftButtonPressed ? 0 : kind == PointerUpdateKind.RightButtonPressed ? 1 : kind == PointerUpdateKind.MiddleButtonPressed ? 2 : -1;
        if (b < 0) return;
        if (b == 0) lastPress = e;
        e.Pointer.Capture(this);
        var ev = Ev(InKind.Down, e); ev.Button = b; ev.Clicks = e.ClickCount;
        stage.Push(ev);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        int b = e.InitialPressMouseButton == MouseButton.Left ? 0 : e.InitialPressMouseButton == MouseButton.Right ? 1 : e.InitialPressMouseButton == MouseButton.Middle ? 2 : -1;
        if (b < 0) return;
        var ev = Ev(InKind.Up, e); ev.Button = b;
        stage.Push(ev);
    }

    protected override void OnPointerMoved(PointerEventArgs e) => stage.Push(Ev(InKind.Move, e));
    protected override void OnPointerExited(PointerEventArgs e) => stage.Push(new In { Kind = InKind.Leave });

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        var ev = Ev(InKind.Wheel, e); ev.DX = (float)e.Delta.X; ev.DY = (float)e.Delta.Y;
        stage.Push(ev);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var m = e.KeyModifiers;
        stage.Push(new In { Kind = InKind.Key, Key = Map(e.Key), Ctrl = m.HasFlag(KeyModifiers.Control) || m.HasFlag(KeyModifiers.Meta), Shift = m.HasFlag(KeyModifiers.Shift), Alt = m.HasFlag(KeyModifiers.Alt) });
        // Letters must still produce text input (type-to-search), so only non-text keys are marked handled.
        e.Handled = e.Key is Key.Tab or Key.Enter or Key.Escape or Key.Back or Key.Delete or Key.F1 or Key.F2 or Key.F5 or Key.F6 or Key.F10 or Key.F11
                    or Key.Home or Key.End or Key.Left or Key.Right or Key.Up or Key.Down or Key.Apps
                    || m.HasFlag(KeyModifiers.Control) || m.HasFlag(KeyModifiers.Alt);
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.Text)) stage.Push(new In { Kind = InKind.Text, Text = e.Text });
        e.Handled = true;
    }

    static Keys Map(Key k) => k switch
    {
        Key.Escape => Keys.Escape, Key.Enter => Keys.Enter, Key.Back => Keys.Back, Key.Delete => Keys.Delete,
        Key.Tab => Keys.Tab, Key.Space => Keys.Space, Key.Left => Keys.Left, Key.Right => Keys.Right,
        Key.Up => Keys.Up, Key.Down => Keys.Down, Key.Home => Keys.Home, Key.End => Keys.End,
        Key.PageUp => Keys.PageUp, Key.PageDown => Keys.PageDown, Key.F => Keys.F, Key.O => Keys.O, Key.R => Keys.R,
        Key.S => Keys.S, Key.A => Keys.A, Key.C => Keys.C, Key.D => Keys.D, Key.N => Keys.N, Key.V => Keys.V,
        Key.X => Keys.X, Key.T => Keys.T, Key.W => Keys.W, Key.B => Keys.B, Key.K => Keys.K, Key.P => Keys.P, Key.L => Keys.L, Key.E => Keys.E, Key.OemPipe or Key.OemBackslash => Keys.Backslash, Key.Y => Keys.Y, Key.Z => Keys.Z, Key.Apps => Keys.Apps, Key.F10 => Keys.F10, Key.OemComma => Keys.Comma, Key.OemQuestion => Keys.Slash, Key.Divide => Keys.Slash,
        Key.D1 or Key.NumPad1 => Keys.D1, Key.D2 or Key.NumPad2 => Keys.D2, Key.D3 or Key.NumPad3 => Keys.D3, Key.D4 or Key.NumPad4 => Keys.D4,
        Key.D5 or Key.NumPad5 => Keys.D5, Key.D6 or Key.NumPad6 => Keys.D6, Key.D7 or Key.NumPad7 => Keys.D7, Key.D8 or Key.NumPad8 => Keys.D8,
        Key.F1 => Keys.F1, Key.F2 => Keys.F2, Key.F5 => Keys.F5, Key.F6 => Keys.F6, Key.F11 => Keys.F11,
        _ => Keys.Other,
    };
}
