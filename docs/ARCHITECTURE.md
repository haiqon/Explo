# Architecture

Decided 2026-12-01: **Avalonia 11 + SkiaSharp + .NET 10**, following Chop's custom rendering
architecture. Windows 11 is the first target; Linux builds (see LINUX.md) but is not yet tested on Linux. WPF is not used anywhere.

## Principles

1. **One custom-drawn surface.** As in Chop, the window holds a single Avalonia control whose
   composition visual hands a Skia canvas to `Explo.UI.Stage` on the render thread. Everything
   (map, panels, widgets, settings) is drawn with Skia. Input is queued and consumed once per frame.
2. **Shared code is cross-platform.** UI, animation, rendering, search, analytics, visualization,
   preview contracts and core logic target plain `net10.0` and reference neither Avalonia nor
   Windows APIs. `Explo.UI` does not reference Avalonia either: the window maps its keys onto
   `Explo.UI.Keys`, so the whole UI can be rendered headless (`Explo --shot`) and tested.
3. **Platform code lives in backends.** Shared code depends on interfaces (`IShellService`,
   `IScanBackend`, `IPreviewProvider`, `IFileClipboard`, `ITrash`, `IChangeWatcherFactory`). `Explo.Platform.Windows` implements them with plain Win32
   and P/Invoke, marked `[SupportedOSPlatform("windows")]`, and is touched only behind
   `OperatingSystem.IsWindows()`. `Explo.Platform.Linux` registers the same way behind `OperatingSystem.IsLinux()`.
4. **WarpTree's engine stays native.** `native/Explo.Native` is the C++20 MFT scanner, flat index and
   search, behind a flat C ABI. On other platforms, or without the DLL, the managed walk is used.

## Projects

```
Explo.sln
src/
  Explo.App              Avalonia host (Explo.exe): window, composition surface, input, --shot
  Explo.Core             AppInfo, paths, PlatformServices registry, credits data
  Explo.Animation        Anim, Spring (from Chop); ShredPlan, ShredOptions, CubicBezier (delete animation maths)
  Explo.Rendering        Theme, Painter: fills, nine-patch glows, text fitting, glass (from Chop);
                         ShredRenderer (docs/SHRED_EFFECT_ARCHITECTURE.md)
  Explo.UI               Stage: map, panels, search, info, selection, menu, dialogs, operations panel,
                         drag and drop, live updates, Settings; immediate-mode widgets
  Explo.FileSystem       Directory listing; FileOperationQueue (copy/move/rename/trash/delete, undo);
                         NameRules; ITrash + freedesktop trash; IChangeWatcher, ChangeBatcher,
                         FileSystemChangeWatcher
  Explo.StorageEngine    StorageIndex (mutable, stable ids, RW lock), IScanBackend, managed parallel walk
  Explo.Indexer          IndexService: platform backends first, managed walk last; IndexSync
                         (apply a move, reconcile a folder, find a vanished item)
  Explo.Search           NameSearch with WarpTree's 64-bit signature prefilter
  Explo.Analytics        Size by extension and category
  Explo.Visualization    Squarified treemap layout
  Explo.Preview          IPreviewProvider; images (Skia) and text
  Explo.Shell            IShellService (open, reveal, Open With, Properties, context menu), IFileClipboard,
                         cross-platform defaults
  Explo.Workspaces       Persisted workspace state and preferences
  Explo.Plugins          Plugin contract (draft, nothing loads plugins yet)
  Explo.Platform.Windows WindowsShellService, ShellContextMenu, WindowsTrash (Recycle Bin with restore),
                         WindowsClipboard (CF_HDROP), UsnChangeWatcher + WindowsChangeWatcherFactory,
                         NativeScanBackend (P/Invoke), Installation (per-user install and uninstall)
  Explo.Platform.Linux   LinuxShellService (xdg-open, FileManager1 over D-Bus), LinuxClipboard (wl-clipboard
                         or xclip processes), file URI and clipboard format helpers
installer/
  Explo.Setup            Windows setup (WinForms, not in Explo.sln): embeds the published folder as a zip,
                         built by scripts/package.ps1; links Installation.cs, references only Explo.Core
native/
  Explo.Native           C++20 DLL from WarpTree: MFT reader, walk, model, search (C ABI v1.1)
tests/
  Explo.Tests            xUnit: scanners, parity, search, stats, treemap, springs, file operations,
                         watchers, the stage following external changes
```

Dependency direction: App → UI → (Rendering, Animation, Visualization, Preview, Workspaces, Search,
Analytics, Indexer, Shell, Plugins) → (StorageEngine, FileSystem) → Core. Only App references
Platform.Windows and Platform.Linux.

## Threading

- The Avalonia UI thread only queues input (`Stage.Push`) and asks for frames.
- The render thread runs `Stage.Frame`: drains the `Later` queue, consumes input, animates, draws.
- Scans, searches, type statistics and previews run on the thread pool and hand results back with
  `Stage.Later`, so all stage state is touched from one thread.

## Tabs, split view and view modes

- Each tab is a `Pane` (`src/Explo.UI/Pane.cs`): root, index, watcher, selection, search, camera, the
  view mode and every view's layout state. The Stage's per-pane members forward to the current pane
  (`cur`), so map and view code is written once and runs for whichever pane is current.
- The Stage makes a pane current to draw it, to tick its watcher (every tab, shown or not) and to run a
  background result for it: `Later(pane, …)` captures the pane that started the work, and drops the
  result if that tab was closed. Plain `Later(…)` runs in the active pane.
- Split view draws two panes, each clipped to its half; input goes to the active pane, which changes
  on a press, wheel or drop on the other side.
- View modes (`ViewMode`) share one focus folder per pane. Layout algorithms live in
  `Explo.Visualization` (plain `net10.0`, no Skia); drawing is in `Explo.UI` (Skia, CPU).

## File operations

`FileOperationQueue` runs one operation at a time on a worker. Each operation records `UndoStep`s
(created → trash it, moved → move back, trashed → restore), so Undo never destroys data: what an
undo removes goes to the trash. Questions (conflict, error) go through `IOperationPrompts`, which the
Stage implements with its own dialogs: the worker awaits a `TaskCompletionSource` that the render
thread completes, and cancelling the operation answers an open question with Cancel. After an
operation, `IndexSync` updates the index in place: known moves relocate the node (same id), touched
folders are reconciled, and new folders are scanned in the background and merged with `FillFolder`.

## Live change watching

`IChangeWatcherFactory` gives a watcher per shown root. On Windows it is `UsnChangeWatcher`: the
NTFS change journal, opened through a handle to the volume's root folder and read with
`FSCTL_READ_UNPRIVILEGED_USN_JOURNAL`, so no elevation is needed (a volume handle is refused without
it; measured). That read leaves out names, so paths come from the file id (`OpenFileById` +
`GetFinalPathNameByHandle`), from paths seen before, or, for a rename of an item never seen, from the
one item of the old folder that vanished and matches (otherwise both folders are re-read). Records
outside the root are dropped before any lookup. Without a journal (FAT, network, other OS) it is
`FileSystemChangeWatcher`. Both feed a `ChangeBatcher` (UltraExplorer's timing: 150 ms quiet,
500 ms longest wait; too many changes become one rescan). The Stage starts watching when a scan
starts and keeps changes that arrive mid-scan for when the index lands. Renames apply at once; other
changes mark folders dirty, re-read a few per frame (4 ms budget) inside `PreserveView`, so the camera
and selection stay where they were.

## Archives

`Explo.FileSystem/Archives.cs` holds the format rules and the readers: `ManagedArchiveReader` (zip, tar,
gzip through .NET) and `SevenZipTool` (an installed 7-Zip run as a process, `7z l -slt` / `x` / `t`).
An archive tab is a pane whose root is an archive file: `Explo.Indexer/ArchiveIndex` turns the listing into
a `StorageIndex` (`ScanMethod.Archive`), so every view works unchanged; the pane is read-only and has no
watcher. Virtual paths (`a.zip\docs\b.md`) become real files through `ArchiveCache.Local`, which extracts
an entry once into `%TEMP%\Explo\Archives\<archive version>`. Extract, Compress and TestArchive are
`FileOperationQueue` kinds: extraction stages into a hidden folder on the destination volume and then
moves items into place with the usual conflict questions and Undo. `IOriginMark` (Windows:
`ZoneOriginMark`) carries a download's Zone.Identifier onto extracted files.

## Still to come from UltraExplorer

Reused as **behaviour and algorithms**, re-implemented on the Skia surface (its WPF/XAML code is not
carried over): Quick Look for PDF,
media and 3D, tags, favorites, split view, the shelf. The Windows-only parts (Shell menus,
dialog integration, PDFium, mpv, 7-Zip) go into `Explo.Platform.Windows` as backends.

## Licensing consequences

- All reused upstream code is MIT, so Explo is MIT.
- Chop's audio stack is not carried over (no NAudio, SoundTouch.Net, OpenAL Soft).
- mpv (GPL-2.0+), when added, stays a separate optional executable. 7-Zip (LGPL-2.1+) is used only as an
  installed, separate executable that Explo runs; nothing of it is shipped or loaded in process.
