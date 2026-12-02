# Credits: where Explo's components come from

Explo is one application, not a wrapper around other programs. Parts of it are derived from three
MIT-licensed upstream projects. Code taken from them keeps its original copyright notice, and every
derived file names its origin in a header comment. The original authors are credited below. They
are not part of Explo's development and have not endorsed it.

Status: **ported** = code is in Explo now; **planned** = mapped, not yet moved.

## Explo's own artwork

| File | Use |
|---|---|
| `icons/icon_*.png` | the app icon (`assets/explo.ico`) and the logo drawn in the header and About |

## Visual reference: the macOSicons editor's shred effect

Explo's delete animation (`src/Explo.Animation/Shred.cs`, `src/Explo.Rendering/ShredRenderer.cs`,
`src/Explo.UI/StageShred.cs`) is modelled on the "shred" effect of the macOSicons web editor
(https://macosicons.com/editor/docs). Its timings, formulas and looks were read from the site's public
JavaScript and rebuilt in C#; no code of the site is included (it carries no licence). The site's authors
are not involved in Explo and have not endorsed it. Details: `docs/SHRED_EFFECT_ANALYSIS.md`.

## From Chop (whostea), https://github.com/whostea/chop

| Upstream | Explo file | Status |
|---|---|---|
| `Anim.cs` (Anim, Spring) | `src/Explo.Animation/Spring.cs` | ported |
| `Ui.cs` (Th) | `src/Explo.Rendering/Theme.cs` | ported, palette extended |
| `Ui.cs` (drawing), `StageDraw.cs` (Glass) | `src/Explo.Rendering/Painter.cs` | ported |
| `Ui.cs` (widgets) | `src/Explo.UI/Ui.cs` | ported; Slider not yet, Link added |
| `Stage.cs` (IHost, In, frame loop, input queue) | `src/Explo.UI/Input.cs`, `Stage.cs` | adapted |
| `Stage.cs` (UpdateCamera, Zoom, pan inertia) | `src/Explo.UI/StageCanvas.cs` | adapted to the map |
| `Program.cs` (App, MainWindow, Surface, VisualHandler) | `src/Explo.App/Program.cs`, `MainWindow.cs` | adapted |
| `setup/Setup.cs` (per-user installer, silent mode, `/shot`) | `installer/Explo.Setup/Setup.cs` | adapted (installs a folder, Explo's colours, errors in the dialog) |
| `setup/Setup.cs` (`Install`, `Shortcut`), `Cfg.cs` (`Updater.Uninstall`) | `src/Explo.Platform.Windows/Installation.cs` | adapted (install manifest; uninstall removes only recorded files) |
| `build.ps1` (publish, then the setup that embeds it) | `scripts/package.ps1` | approach adapted |
| `StageDraw.cs` (Glass), `Ui.cs` (Button, Switch): glass cards and their springs | `src/Explo.UI/StageDialogs.cs`, `StageMenu.cs`, `StagePanels.cs`, `StageTabs.cs` | style adapted (dialogs, menus, dock and panels, tab strip) |
| `ProjectFile.cs`, autosave | Explo.Workspaces | planned |
| `setup/` | Explo.Setup | planned |

Not used: the audio engine (`Audio.cs`, `Engine.cs`, `Mixer.cs`, `Fft.cs`, `Probe.cs`,
`StageExport.cs`) and its packages.

## From WarpTree (So2K), https://github.com/So2K/WarpTree

| Upstream | Explo file | Status |
|---|---|---|
| `src/common.h`, `model.h`, `model.cpp` | `native/Explo.Native/src/` (same names) | ported |
| `src/scan.cpp`, `scan_mft.cpp`, `scan_walk.cpp` | `native/Explo.Native/src/` (same names) | ported |
| `src/search.cpp` | `native/Explo.Native/src/search.cpp` | ported |
| `src/app.cpp` (`SortedFiles`, forward declarations) | `native/Explo.Native/src/explo_api.cpp`, `engine.h` | ported |
| the engine's entry points (scan, model, search) | `native/Explo.Native/include/explo_native.h` | new flat C ABI over the ported engine |
| Flat CSR index layout | `src/Explo.StorageEngine/StorageIndex.cs` | adapted |
| Name signature prefilter | `src/Explo.Search/NameSearch.cs` | re-implemented in C# |
| Classic treemap view | `src/Explo.Visualization/Treemap.cs` | re-implemented (squarified) |
| `views.cpp` (`Treemap::Build`, `Lay`, `Leaf`, `AddRidge`, `Hit`, `Find`), `gfx.cpp` (`psRect` cushion lighting), `model.cpp` (`Dominant`) | `src/Explo.Visualization/CushionTreemap.cs` | ported |
| `views.cpp` (`Place`, `Intersects`, `PackSiblings`, `Enclose`, `Bubbles::Pack`, `WorldOf`) | `src/Explo.Visualization/BubblePack.cs` | ported |
| `slices.cpp` (`SliceView::Slice`, `ZoomTo`, `ZoomAt`, `PanPx`, `Animate`, `HslColor`), `views.cpp` (`DepthColor`) | `src/Explo.Visualization/SliceGeometry.cs` | ported |
| `ltree.cpp`, `ltree.h` (`LTree`) | `src/Explo.Visualization/LTreeLayout.cs` | ported |
| `city.cpp`, `city.h` (`City`: build, orbit camera, picking; bombs and debris left out) | `src/Explo.Visualization/CityLayout.cs` | ported (CPU projection instead of DirectXMath) |
| `views.cpp` (`Bubbles` camera and `Walk`), `slices.cpp` (`Frame`, `Walk`, `Hit`) | `src/Explo.UI/StageRadialViews.cs` | ported, drawn with Skia |
| `app.cpp` (views 0 and 2), `views.cpp` (treemap) | `src/Explo.UI/StageTreemapViews.cs` | adapted |
| `ltree.cpp`, `city.cpp` drawing data; `gfx.cpp` box and segment shading | `src/Explo.UI/StageSpatialViews.cs` | adapted (Skia lines, back-to-front triangles) |
| `app.cpp` (`App::ViewIcon`, toolbar view buttons) | `src/Explo.UI/StageViews.cs` | ported |
| `bench.cpp`, `demo.cpp` | benchmarks/, tests | planned |

Details per file: [native/README.md](native/README.md).

## From UltraExplorer (So2K and contributors), https://github.com/So2K/UltraExplorer

UltraExplorer is WPF; Explo is Avalonia + Skia. Its behaviour and algorithms are reused, and its
XAML/WPF code is not carried over.

| Upstream | Explo | Status |
|---|---|---|
| `Services/Archives/ArchiveService.cs` (archives browsed as folders, read-only, extract/pack/test) | `src/Explo.UI/StageArchives.cs` | behaviour adapted |
| `Services/Search/SearchQuery.cs` (`Highlights`), `SearchRanking.cs` | `src/Explo.UI/StageSearch.cs` (results panel) | ranking and highlighting adapted |
| Nested folders on one zoomable map (`Controls/NestedCanvas*`) | `src/Explo.UI/StageCanvas.cs` | concept adapted |
| `Services/Watch/ChangeHub.cs` (quiet-spell / longest-wait timing, overflow means re-read) | `src/Explo.FileSystem/ChangeWatch.cs` (`ChangeBatcher`) | policy adapted; the hub itself (4,400 lines tied to its views) is not ported |
| `Services/ShellContextMenu.cs` | `src/Explo.Platform.Windows/ShellContextMenu.cs` | ported, WPF removed (comctl32 subclassing) |
| `Services/NativeShellService.cs` (naming rules, duplicate names, batch checks, clipboard payload) | `src/Explo.FileSystem/NameRules.cs`, `FileOperations.cs`, `src/Explo.Platform.Windows/WindowsClipboard.cs` | ported / adapted |
| `Services/NativeShellService.cs`, `MainWindow.ShellMenus.cs` (Open With, Properties, menu flow) | `src/Explo.Platform.Windows/WindowsShellService.cs` | adapted |
| `ViewModels/MainViewModel.cs` (`ShouldMove` drop rule) | `src/Explo.UI/StageDrag.cs` | ported |
| `Services/Search/SearchQuery.cs` (tokens, quotes, OR bars, `!`, wildcards, `ext:` `file:` `folder:` `path:` `wfn:`, `Quality`, `Highlights`) | `src/Explo.Search/SearchQuery.cs` | ported, extended (size, type, depth, regex, dates, content, sort) |
| `Services/Search/SearchRanking.cs` (here / below / elsewhere, noisy places, quality, nearness, folders first, depth) | `src/Explo.Search/NameSearch.cs` (`Rank`) | adapted (on index ids instead of path strings) |
| `Services/Search/EverythingClient.cs`, `FolderWalk.cs` | — | not ported: Explo searches its own index of the open root |
| `Services/Explorer*` (Explorer replacement, dialog integration) | Explo.Platform.Windows | planned |
| `QuickPreviewWindow.cs` (file sequence, previous / next, image zoom about the pointer, open / open with), `Controls/HoverPreviewCard.cs` (Space for Quick Look) | `src/Explo.UI/StageQuickLook.cs` | adapted (in-window glass overlay instead of a WPF window) |
| `Services/UniversalThumbnail.cs` (which formats get content previews, real-header fallback) | `src/Explo.Preview/PreviewService.cs` | adapted |
| `Services/FileThumbnailService.cs` (`ExtractShellThumbnail`, STA worker, surrogate-only handlers, no placeholder hydration) | `src/Explo.Platform.Windows/ShellThumbnailPreview.cs` | ported |
| `Services/PdfPreviewService.cs` (PDFium), media and 3D previews (mpv, F3D) | — | not ported: they need new third-party binaries |
| `Services/Archives/ArchiveFormats.cs` (`IsBrowsable`, multi-part RAR and `.001` rules, `ExtensionsOf`), `ArchiveService.cs` (`StemOf`, `EnsureSafeOutput`) | `src/Explo.FileSystem/Archives.cs` | ported / adapted |
| `Services/Archives/ArchiveZoneHelper.cs` (Zone.Identifier capture, apply, named-stream check, stricter mark kept) | `src/Explo.Platform.Windows/ZoneOriginMark.cs` | ported |
| `Services/Archives/ArchiveIndex.cs` (list read once, implied folders listed like disk folders) | `src/Explo.Indexer/ArchiveIndex.cs` | adapted (builds a `StorageIndex`) |
| `Services/Archives/SevenZipInterop.cs` (7z.dll in process) | `SevenZipTool` in `src/Explo.FileSystem/Archives.cs` | not ported: Explo runs an installed 7-Zip as its own process instead (LGPL kept separate) |
| `Services/FolderMarkService.cs` (`FolderMark`: accent and note by path) | `src/Explo.Workspaces/Spaces.cs` (`ItemMark`), `src/Explo.UI/StageSpaces.cs` | adapted (five colours, drawn on map cards) |
| `Services/ShelfStore.cs`, `Controls/ShelfBoard.cs` (the shelf) | — | not ported yet |
