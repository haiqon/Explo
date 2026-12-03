// Explo, MIT License. See LICENSE.
// Start-up and the Win32 composition options follow Chop (https://github.com/whostea/chop), Program.cs.
//   Copyright (c) 2026 whostea, MIT License.

using Avalonia;
using Explo.Core;
using Explo.FileSystem;
using Explo.Indexer;
using Explo.Shell;
using Explo.StorageEngine;
using Explo.UI;
using Explo.Workspaces;
using SkiaSharp;

namespace Explo.App;

static class Program
{
    public static string? StartRoot;

    [STAThread]
    static int Main(string[] args)
    {
        System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency;
        Bootstrap.RegisterPlatform();

        // Headless: renders the real UI into a PNG without a window.
        //   Explo --shot out.png --root <folder> [--size 1600x1000] [--about] [--scroll px] [--select name] [--search text]
        //         [--also name,name] [--menu x,y] [--dialog rename|delete|properties|conflict|duplicate] [--scale 2]
        //         [--view map|classic|tiles|bubbles|sunburst|flame|ltree|city] [--move]
        //         [--tabs path;path] [--split] [--quicklook] [--dupes [--mark]] [--cleanup] [--timeline] [--spaces] [--git] [--repos] [--palette query] [--automation]
        // Removes an installed copy (the uninstall entry in Windows' app list runs this). A portable or
        // development copy has no install manifest and is left alone.
        if (args.Length == 1 && args[0] == "--uninstall")
        {
            if (OperatingSystem.IsWindows()) Explo.Platform.Windows.Installation.Uninstall(AppContext.BaseDirectory);
            return 0;
        }
        // The Windows icon from the artwork in icons/: Explo --icon assets\explo.ico icons
        if (args.Length >= 3 && args[0] == "--icon")
            return IconWriter.Write(args[1], args[2]);
        if (args.Length >= 2 && args[0] == "--shot")
            return Shot.Run(args);
        // Updates without the window: Explo --update [--check] [--no-start]. Prints what it finds, then (unless
        // --check) downloads, verifies and installs this copy's file of the newer release.
        if (args.Length >= 1 && args[0] == "--update")
            return UpdateCli(args.Contains("--check"), !args.Contains("--no-start"));
        // Measurements (docs/PERFORMANCE.md): Explo --bench report.txt --root <folder> [--frames 120] [--nodraw]
        if (args.Length >= 2 && args[0] == "--bench")
            return Bench.Run(args);

        // The administrator helper: started by a running Explo for one drive scan or one file task (AdminHelper.cs).
        if (args.Length >= 1 && args[0] == "--admin-helper")
            return OperatingSystem.IsWindows() ? Explo.Platform.Windows.AdminHelper.Main(args) : 2;

        // Administrator rights at every start (Settings → General, off by default): the elevated copy takes over and this one ends. Declined:
        // Explo starts with normal rights. --no-elevate skips it once.
        if (OperatingSystem.IsWindows() && !args.Contains("--elevated") && !args.Contains("--no-elevate")
            && WorkspaceState.Load().AlwaysAdmin && !Explo.Platform.Windows.Elevation.IsElevated
            && Explo.Platform.Windows.Elevation.Relaunch(args)) return 0;

        if (OperatingSystem.IsWindows()) DiagLog.Rights = Explo.Platform.Windows.Elevation.IsElevated ? "elevated" : "normal";
        DiagLog.Write("start", $"Explo {AppInfo.Version}, {Environment.OSVersion.VersionString}");

        // Files an update had to rename aside because they were in use.
        if (OperatingSystem.IsWindows()) Explo.Platform.Windows.WindowsUpdater.CleanUp();

        StartRoot = args.FirstOrDefault(a => !a.StartsWith("--") && (Directory.Exists(a) || File.Exists(a) && ArchiveFormats.IsBrowsable(a)));
        AppBuilder.Configure<ExploApp>()
            .UsePlatformDetect()
            .With(new Win32PlatformOptions
            {
                // No LowLatencyDxgiSwapChain: with it, a window of Explo's own process opening over Explo (the
                // Properties sheet, Alt+Enter) deadlocked the app. WM_PAINT waits for the render thread, whose
                // IDXGISwapChain.Present waits for the window's thread (seen in a dump of the frozen process).
                CompositionMode = new[]
                {
                    Win32CompositionMode.WinUIComposition,
                    Win32CompositionMode.DirectComposition,
                    Win32CompositionMode.RedirectionSurface,
                },
            })
            .StartWithClassicDesktopLifetime(args);
        return 0;
    }

    /// <summary>Explo --update: the window's update steps, reported on the console. 0 done or nothing newer, 3 can't install here, 1 failed.</summary>
    static int UpdateCli(bool checkOnly, bool start)
    {
        var installer = PlatformServices.Get<IUpdateInstaller>();
        try
        {
            var r = Updates.CheckAsync(installer).GetAwaiter().GetResult();
            if (r == null) { Console.WriteLine($"Explo {AppInfo.Version} is the latest version."); return 0; }
            Console.WriteLine($"Explo {r.Version} is available (this is {AppInfo.Version}): {r.PageUrl}");
            if (checkOnly) return 0;
            if (!r.CanInstall || installer == null) { Console.WriteLine("This copy can't update itself; download the new version from that page."); return 3; }
            string file = Updates.DownloadAsync(r, Path.Combine(Path.GetTempPath(), "Explo-update")).GetAwaiter().GetResult();
            Console.WriteLine($"Downloaded {r.AssetName}; its SHA-256 matches SHA256SUMS.txt.");
            if (!installer.Apply(file, r.Version, start)) { Console.WriteLine("Not installed."); return 3; }
            Console.WriteLine($"Installing Explo {r.Version}.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Update failed: " + ex.Message);
            return 1;
        }
    }
}

/// <summary>Wires platform backends into the shared code. Windows-specific types are only touched on Windows.</summary>
static class Bootstrap
{
    public static void RegisterPlatform()
    {
        if (OperatingSystem.IsWindows())
        {
            PlatformServices.Register<IShellService>(new Explo.Platform.Windows.WindowsShellService());
            PlatformServices.Register<IFileClipboard>(new Explo.Platform.Windows.WindowsClipboard());
            PlatformServices.Register<ITrash>(new Explo.Platform.Windows.WindowsTrash());
            Archives.OriginMark = new Explo.Platform.Windows.ZoneOriginMark();
            PlatformServices.Register<IFileIdentity>(new Explo.Platform.Windows.WindowsFileIdentity());
            PlatformServices.Register<Explo.Indexer.IPrivateFile>(new Explo.Platform.Windows.AdminOnlyFile());
            PlatformServices.Register<IChangeWatcherFactory>(new Explo.Platform.Windows.WindowsChangeWatcherFactory());
            PlatformServices.Register<IUpdateInstaller>(new Explo.Platform.Windows.WindowsUpdater());
            PlatformServices.Register<Explo.Preview.IPreviewProvider[]>(new Explo.Preview.IPreviewProvider[] { new Explo.Platform.Windows.ShellThumbnailPreview() });
            // Files (the Explorer-style view): navigation places, system icons and type names, shortcuts, the Recycle Bin.
            PlatformServices.Register<Explo.Shell.IShellPlaces>(new Explo.Platform.Windows.WindowsPlaces());
            PlatformServices.Register<Explo.Shell.IFileIcons>(new Explo.Platform.Windows.WindowsFileIcons());
            PlatformServices.Register<Explo.Shell.ILinkResolver>(new Explo.Platform.Windows.WindowsLinkResolver());
            PlatformServices.Register<Explo.Shell.IFolderAccess>(new Explo.Platform.Windows.WindowsFolderAccess());
            if (!Explo.Platform.Windows.Elevation.IsElevated)
            {
                var admin = new Explo.Platform.Windows.AdminHelper();
                PlatformServices.Register<IAdminHelper>(admin);
                PlatformServices.Register<IAdminScan>(admin);
            }
            PlatformServices.Register<Explo.Shell.IRecycleBin>(new Explo.Platform.Windows.WindowsRecycleBin());
            if (Explo.Platform.Windows.NativeScanBackend.Available)
                PlatformServices.Register<IScanBackend[]>(new IScanBackend[] { new Explo.Platform.Windows.NativeScanBackend() });
        }
        else if (OperatingSystem.IsLinux())
        {
            PlatformServices.Register<ITrash>(new FreedesktopTrash(null));
            PlatformServices.Register<IShellService>(new Explo.Platform.Linux.LinuxShellService());
            if (Explo.Platform.Linux.LinuxClipboard.TryCreate() is { } clip) PlatformServices.Register<IFileClipboard>(clip);
        }
        else if (OperatingSystem.IsMacOS())
        {
            PlatformServices.Register<ITrash>(new Explo.Platform.Mac.MacTrash());
            PlatformServices.Register<IShellService>(new Explo.Platform.Mac.MacShellService());
        }
        // The shared defaults cover the rest (in-process clipboard, FileSystemWatcher, managed walk).
    }

    public static Stage CreateStage(WorkspaceState state) =>
        new(IndexService.FromPlatform(), PlatformServices.Get<IShellService>() ?? new DefaultShellService(), state,
            PlatformServices.Get<IFileClipboard>(), PlatformServices.Get<ITrash>(), PlatformServices.Get<IChangeWatcherFactory>());

    static (FileOperationQueue, PromptRouter)? sharedOps;

    /// <summary>A window's Stage: every window of this Explo shares one operation queue.</summary>
    public static Stage CreateWindowStage(WorkspaceState state)
    {
        if (sharedOps == null)
        {
            var router = new PromptRouter();
            sharedOps = (new FileOperationQueue(PlatformServices.Get<ITrash>(), router), router);
        }
        return new(IndexService.FromPlatform(), PlatformServices.Get<IShellService>() ?? new DefaultShellService(), state,
                   PlatformServices.Get<IFileClipboard>(), PlatformServices.Get<ITrash>(), PlatformServices.Get<IChangeWatcherFactory>(), sharedOps);
    }
}

static class Shot
{
    public static int Run(string[] args)
    {
        string Arg(string name, string def) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : def; }
        string outPath = args[1];
        string root = Arg("--root", ExploPaths.DefaultRoot);
        var size = Arg("--size", "1600x1000").Split('x').Select(int.Parse).ToArray();
        int w = size[0], h = size[1];
        // --scale 1.5 / 2: renders as a high-DPI screen does (device pixels = size × scale, drawing in DIPs).
        float scale = float.Parse(Arg("--scale", "1"), System.Globalization.CultureInfo.InvariantCulture);

        var stage = Bootstrap.CreateStage(new WorkspaceState()) ;
        stage.FixedDt = 1 / 60f;
        // The language first, so the scan's own notice is in it too.
        if (Arg("--lang", "") is { Length: > 0 } lang) { stage.State.Language = lang; Explo.Core.L.Use(lang); }
        using var surface = SKSurface.Create(new SKImageInfo((int)(w * scale), (int)(h * scale), SKColorType.Bgra8888, SKAlphaType.Premul));
        void Draw() { surface.Canvas.ResetMatrix(); surface.Canvas.Scale(scale); stage.Frame(surface.Canvas, w, h, surface); }
        // --files: a Files tab (the Explorer-style view) instead of the map. --fmode 0|1|2 details/list/thumbnails,
        // --fsize px, --fselect name, --fsearch text, --fpreview on|off, --quicklook.
        if (args.Contains("--files")) return FilesShot(stage, args, Arg, root, outPath, surface, Draw);
        stage.Scan(root);
        var deadline = DateTime.UtcNow.AddMinutes(2);
        // --scanning ms: the map while the scan runs (a part of it, or the kept scan of the state folder).
        if (int.TryParse(Arg("--scanning", ""), out int scanMs))
        {
            var until = DateTime.UtcNow.AddMilliseconds(scanMs);
            while (DateTime.UtcNow < until) { Draw(); Thread.Sleep(10); }
            if (args.Contains("--heaviest")) { stage.OpenHeaviestForTest(); for (int i = 0; i < 40; i++) { Draw(); Thread.Sleep(20); } }
            using var shot = surface.Snapshot();
            using var png = shot.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(outPath, png.ToArray());
            File.WriteAllText(outPath + ".txt", $"items {stage.Index?.LiveCount}\npartial {stage.Index?.Partial}\nkept scan of {stage.SnapshotAt}\nready {stage.Ready}\n");
            stage.Dispose();
            return 0;
        }
        while (!stage.Ready && DateTime.UtcNow < deadline) { Draw(); Thread.Sleep(10); }
        if (!stage.Ready) { File.WriteAllText(outPath + ".txt", "scan did not finish"); return 1; }

        // --tabs a;b opens more tabs after the first (which stays active); --split shows the first two side by side.
        if (Arg("--tabs", "") is { Length: > 0 } tabList)
        {
            foreach (var t in tabList.Split(';', StringSplitOptions.RemoveEmptyEntries)) stage.OpenTab(t);
            stage.ShowTabAt(0);
        }
        if (args.Contains("--split")) stage.ToggleSplitView();
        Draw();
        while (!stage.AllReady && DateTime.UtcNow < deadline) { Draw(); Thread.Sleep(10); }
        if (Arg("--select", "") is { Length: > 0 } sel) stage.SelectByName(sel);
        if (Arg("--view", "") is { Length: > 0 } vw)
        {
            if (!Enum.TryParse<ViewMode>(vw, true, out var vm)) { Console.Error.WriteLine("unknown view: " + vw); return 2; }
            stage.SetViewForShot(vm);
        }
        if (Arg("--search", "") is { Length: > 0 } q) stage.TypeForShot(q);
        if (args.Contains("--about")) stage.OpenSettings(1);
        if (args.Contains("--general")) stage.OpenSettings(0);
        if (args.Contains("--move")) stage.Push(new In { Kind = InKind.Move, X = w * 0.42f, Y = h * 0.45f });
        if (Arg("--also", "") is { Length: > 0 } also) foreach (var n in also.Split(',')) stage.SelectAlsoForShot(n);
        if (Arg("--menu", "") is { Length: > 0 } menuAt)
        {
            var xy = menuAt.Split(',').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            stage.Push(new In { Kind = InKind.Move, X = xy[0], Y = xy[1] });
            stage.MenuForShot(xy[0], xy[1]);
        }
        if (Arg("--dialog", "") is { Length: > 0 } dlg) stage.DialogForShot(dlg);
        if (args.Contains("--quicklook")) stage.QuickLookForShot();
        // --lab 400 [--mesh]: the Animation Lab stopped at that many milliseconds.
        if (Arg("--lab", "") is { Length: > 0 } labAt) stage.LabForShot(float.Parse(labAt, System.Globalization.CultureInfo.InvariantCulture), args.Contains("--mesh"));
        if (args.Contains("--spaces")) stage.SpacesForShot();
        if (args.Contains("--automation"))
        {
            stage.AutomationForShot();
            var until = DateTime.UtcNow.AddSeconds(30);
            do { Draw(); Thread.Sleep(20); } while (stage.PlannedRunnable < 0 && DateTime.UtcNow < until);
        }
        if (args.Contains("--palette")) { var pq = Arg("--palette", ""); stage.PaletteForShot(pq.StartsWith("--") ? "" : pq); }
        if (args.Contains("--repos"))
        {
            var until = DateTime.UtcNow.AddSeconds(30);
            do { Draw(); Thread.Sleep(20); } while ((stage.GitBusy || stage.RepoCount == 0) && DateTime.UtcNow < until);
            stage.ReposForShot();
        }
        if (args.Contains("--git"))
        {
            var until = DateTime.UtcNow.AddSeconds(30);
            do { Draw(); Thread.Sleep(20); } while ((stage.GitBusy || stage.RepoCount == 0) && DateTime.UtcNow < until);
        }
        if (args.Contains("--timeline"))
        {
            stage.TimelineForShot();
            var until = DateTime.UtcNow.AddSeconds(30);
            do { Draw(); Thread.Sleep(20); } while ((stage.TimelineBusy || stage.TimelinePoints < 0) && DateTime.UtcNow < until);
        }
        if (args.Contains("--cleanup"))
        {
            stage.CleanupForShot();
            var until = DateTime.UtcNow.AddSeconds(30);
            do { Draw(); Thread.Sleep(20); } while ((stage.CleanupBusy || stage.CleanupCategories.Count == 0) && DateTime.UtcNow < until);
        }
        if (args.Contains("--dupes"))
        {
            stage.FindDuplicatesForShot();
            var until = DateTime.UtcNow.AddSeconds(60);
            do { Draw(); Thread.Sleep(20); } while ((stage.DuplicatesBusy || stage.DuplicateGroupCount < 0) && DateTime.UtcNow < until);
            if (args.Contains("--mark")) stage.MarkDuplicatesKeepingShortestForTest();
        }
        // --heaviest: the largest files of the root. --hdst folder: a two-pane Files tab with that folder in its other
        // pane. --hsel "a;b": select those by file name.
        if (args.Contains("--heaviest"))
        {
            var until = DateTime.UtcNow.AddSeconds(60);
            if (Arg("--hdst", "") is { Length: > 0 } hdst)
            {
                stage.OpenFilesTab(root);
                do { Draw(); Thread.Sleep(10); } while ((stage.FilesLocation == null || stage.FilesBusy) && DateTime.UtcNow < until);
                stage.FilesToggleDualForTest(); Draw();
                stage.FilesNavigate(hdst);
                do { Draw(); Thread.Sleep(10); } while ((stage.FilesLocation != hdst || stage.FilesBusy) && DateTime.UtcNow < until);
                stage.Push(new In { Kind = InKind.Key, Key = Keys.F6 }); Draw();
                stage.ShowTabAt(0); Draw();
            }
            stage.OpenHeaviestForTest();
            do { Draw(); Thread.Sleep(10); } while ((stage.HeaviestBusy || stage.HeaviestPaths.Count == 0) && DateTime.UtcNow < until);
            var names = Arg("--hsel", "").Split(';');
            stage.HeaviestSelectForTest(stage.HeaviestPaths.Where(x => names.Contains(Path.GetFileName(x))).ToArray());
            if (args.Contains("--quicklook")) { Draw(); stage.Push(new In { Kind = InKind.Key, Key = Keys.Space }); }
            for (int i = 0; i < 60; i++) { Draw(); Thread.Sleep(25); }
        }
        float scroll = float.Parse(Arg("--scroll", "0"), System.Globalization.CultureInfo.InvariantCulture);

        for (int i = 0; i < 150; i++)
        {
            if (i == 60 && scroll != 0) stage.ScrollAboutForShot(scroll);
            Draw();
            Thread.Sleep(i < 40 ? 15 : 0); // lets background work (search, stats, preview) land
        }
        // --shred-at 0.5: the delete animation on the selection, stopped at that part of its 1.15 s (nothing is deleted).
        if (Arg("--shred-at", "") is { Length: > 0 } shredAt)
        {
            float at = float.Parse(shredAt, System.Globalization.CultureInfo.InvariantCulture);
            stage.ShredSelectionForShot(args.Contains("--fade") ? DeleteEffect.Fade : DeleteEffect.Shred);
            Draw();   // the picture is taken, the effect starts
            int frames = (int)MathF.Round(at * 1150 / (1000 / 60f));
            for (int i = 0; i < frames; i++) Draw();
        }
        using var img = surface.Snapshot();
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(outPath, data.ToArray());
        var ix = stage.Index!;
        File.WriteAllText(outPath + ".txt", $"root {ix.RootPath}\nmethod {ix.Method}\nitems {ix.Count}\nfiles {ix.FileCount}\nbytes {ix.Size[0]}\nscan {ix.Elapsed.TotalMilliseconds:0} ms\n");
        return 0;
    }

    static int FilesShot(Stage stage, string[] args, Func<string, string, string> Arg, string root, string outPath, SKSurface surface, Action Draw)
    {
        if (Arg("--fpreview", "") is { Length: > 0 } pv) stage.State.PreviewPane = pv != "off";
        stage.StartFiles(root);
        var deadline = DateTime.UtcNow.AddSeconds(60);
        do { Draw(); Thread.Sleep(10); } while ((stage.FilesLocation == null || stage.FilesBusy) && DateTime.UtcNow < deadline);
        if (int.TryParse(Arg("--fmode", ""), out var mode)) stage.FilesViewForShot(mode, int.TryParse(Arg("--fsize", ""), out var fs) ? fs : 0);
        if (Arg("--fsearch", "") is { Length: > 0 } q)
        {
            stage.FilesSearchForShot(q);
            Draw();
            do { Draw(); Thread.Sleep(10); } while (stage.FilesBusy && DateTime.UtcNow < deadline);
        }
        // --fdual folder: a second pane on that folder (the left one stays active). --fsel2 "a;b": select those
        // in the left pane, --fto copy|move: send them to the other pane through the task queue. --tasks: the task list.
        if (Arg("--fdual", "") is { Length: > 0 } second)
        {
            stage.FilesToggleDualForTest();
            Draw();
            stage.FilesNavigate(second);
            do { Draw(); Thread.Sleep(10); } while ((stage.FilesLocation != second || stage.FilesBusy) && DateTime.UtcNow < deadline);
            if (int.TryParse(Arg("--fmode2", ""), out var m2)) stage.FilesViewForShot(m2, int.TryParse(Arg("--fsize", ""), out var fs2) ? fs2 : 0);
            stage.Push(new In { Kind = InKind.Key, Key = Keys.F6 });
            Draw(); Draw();
        }
        if (Arg("--fsel2", "") is { Length: > 0 } many)
        {
            foreach (var (n, i) in many.Split(';').Select((n, i) => (n, i)))
            {
                if (i == 0) stage.FilesSelectForShot(n); else stage.FilesAddToSelectionForShot(n);
                Draw();
            }
        }
        if (Arg("--fto", "") is { Length: > 0 } to)
        {
            stage.FilesToOtherForTest(to == "move");
            var until = DateTime.UtcNow.AddSeconds(30);
            do { Draw(); Thread.Sleep(20); } while (stage.Ops.Operations.Any(o => !o.Finished) && DateTime.UtcNow < until);
        }
        if (args.Contains("--tasks")) stage.OpenTasksForShot();
        if (Arg("--fselect", "") is { Length: > 0 } sel) stage.FilesSelectForShot(sel);
        for (int i = 0; i < 40; i++) { Draw(); Thread.Sleep(25); }   // icons, thumbnails and the preview land
        if (args.Contains("--quicklook")) { stage.QuickLookForShot(); for (int i = 0; i < 40; i++) { Draw(); Thread.Sleep(25); } }
        for (int i = 0; i < 60; i++) Draw();
        // --shred-at 0.5: the delete animation on the selection, as for the map (nothing is deleted).
        if (Arg("--shred-at", "") is { Length: > 0 } shredAt)
        {
            float at = float.Parse(shredAt, System.Globalization.CultureInfo.InvariantCulture);
            stage.ShredSelectionForShot(args.Contains("--fade") ? DeleteEffect.Fade : DeleteEffect.Shred);
            Draw();
            int frames = (int)MathF.Round(at * 1150 / (1000 / 60f));
            for (int i = 0; i < frames; i++) Draw();
        }
        using var img = surface.Snapshot();
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(outPath, data.ToArray());
        File.WriteAllText(outPath + ".txt", $"files {stage.FilesLocation}\nitems {stage.FilesNames.Count}\nselected {string.Join("; ", stage.FilesSelection)}\n");
        return 0;
    }
}
