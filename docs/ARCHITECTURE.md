# Architecture

Decided 2026-12-01: **Avalonia 11 + SkiaSharp + .NET 10**, following Chop's custom rendering
architecture. Windows 11 is the first target; Linux comes later. WPF is not used anywhere.

## Principles

1. **One custom-drawn surface.** As in Chop, the window holds a single Avalonia control whose
   composition visual hands a Skia canvas to `Explo.UI.Stage` on the render thread. Everything
   (map, panels, widgets, settings) is drawn with Skia. Input is queued and consumed once per frame.
2. **Shared code is cross-platform.** UI, animation, rendering, search, analytics, visualization,
   preview contracts and core logic target plain `net10.0` and reference neither Avalonia nor
   Windows APIs. `Explo.UI` does not reference Avalonia either: the window maps its keys onto
   `Explo.UI.Keys`, so the whole UI can be rendered headless (`Explo --shot`) and tested.
3. **Platform code lives in backends.** Shared code depends on interfaces (`IShellService`,
   `IScanBackend`, `IPreviewProvider`). `Explo.Platform.Windows` implements them with plain Win32
   and P/Invoke, marked `[SupportedOSPlatform("windows")]`, and is touched only behind
   `OperatingSystem.IsWindows()`. A future `Explo.Platform.Linux` registers the same way.
4. **WarpTree's engine stays native.** `native/Explo.Native` is the C++20 MFT scanner, flat index and
   search, behind a flat C ABI. On other platforms, or without the DLL, the managed walk is used.

## Projects

```
Explo.sln
src/
  Explo.App              Avalonia host (Explo.exe): window, composition surface, input, --shot
  Explo.Core             AppInfo, paths, PlatformServices registry, credits data
  Explo.Animation        Anim, Spring (from Chop)
  Explo.Rendering        Theme, Painter: fills, nine-patch glows, text fitting, glass (from Chop)
  Explo.UI               Stage: map, panels, search, info, Settings → About; immediate-mode widgets
  Explo.FileSystem       Cross-platform directory listing (never follows links)
  Explo.StorageEngine    StorageIndex (flat CSR), IScanBackend, managed parallel walk
  Explo.Indexer          IndexService: platform backends first, managed walk last
  Explo.Search           NameSearch with WarpTree's 64-bit signature prefilter
  Explo.Analytics        Size by extension and category
  Explo.Visualization    Squarified treemap layout
  Explo.Preview          IPreviewProvider; images (Skia) and text
  Explo.Shell            IShellService and cross-platform default
  Explo.Workspaces       Persisted workspace state and preferences
  Explo.Plugins          Plugin contract (draft, nothing loads plugins yet)
  Explo.Platform.Windows WindowsShellService (Explorer, Recycle Bin), NativeScanBackend (P/Invoke)
native/
  Explo.Native           C++20 DLL from WarpTree: MFT reader, walk, model, search (C ABI v1)
tests/
  Explo.Tests            xUnit: scanners, native/managed parity, search, stats, treemap, springs
```

Dependency direction: App → UI → (Rendering, Animation, Visualization, Preview, Workspaces, Search,
Analytics, Indexer, Shell, Plugins) → (StorageEngine, FileSystem) → Core. Only App references
Platform.Windows.

## Threading

- The Avalonia UI thread only queues input (`Stage.Push`) and asks for frames.
- The render thread runs `Stage.Frame`: drains the `Later` queue, consumes input, animates, draws.
- Scans, searches, type statistics and previews run on the thread pool and hand results back with
  `Stage.Later`, so all stage state is touched from one thread.

## Still to come from UltraExplorer

Reused as **behaviour and algorithms**, re-implemented on the Skia surface (its WPF/XAML code is not
carried over): live change watching, Shell context menus and file operations, Quick Look for PDF,
media, 3D and archives, tags, favorites, split view, the shelf. The Windows-only parts (Shell menus,
dialog integration, PDFium, mpv, 7-Zip) go into `Explo.Platform.Windows` as backends.

## Licensing consequences

- All reused upstream code is MIT, so Explo is MIT.
- Chop's audio stack is not carried over (no NAudio, SoundTouch.Net, OpenAL Soft).
- mpv (GPL-2.0+) and 7-Zip (LGPL-2.1+), when added, stay separate optional executables or DLLs.
