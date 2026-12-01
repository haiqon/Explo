# Source audit: upstream projects

Date: 2026-12-01. The three upstream source trees sit next to `Explo/` in the
workspace and are treated as **read-only references**. Nothing in them is
modified, moved or deleted. None contain a `.git` directory: they are release
archives (GitHub tag zips), so local Git history is not available. Contributor
data below comes from LICENSE files, project metadata and the public GitHub
contributors API (queried 2026-12-01).

| Folder | Upstream | Version | Language / stack | License |
|---|---|---|---|---|
| `chop-0.5.8/` | https://github.com/whostea/chop | 0.5.8 | C# / .NET 10, Avalonia 11.3 + SkiaSharp | MIT, В© 2026 whostea |
| `WarpTree-0.3.0/` | https://github.com/So2K/WarpTree | 0.3.0 | C++20, Win32, Direct2D / Direct3D 11 / DirectWrite | MIT, В© 2026 So2K |
| `UltraExplorer-1.3.0/` | https://github.com/So2K/UltraExplorer | 1.3.0 (csproj says `1.3.0-beta.5`) | C# / .NET 10, WPF + Direct3D 11 via Vortice | MIT, В© 2026 UltraExplorer contributors |

## 1. Chop 0.5.8 (whostea)

An audio sandbox on an infinite canvas. 27 files, flat layout, one project
(`Chop.csproj`) plus a WinForms installer (`setup/ChopSetup.csproj`).

| File | Role | Explo relevance |
|---|---|---|
| `Anim.cs` | `Anim`, `Spring`: damped spring animation | **Reuse**: Explo.Animation |
| `Ui.cs` | `Th` (theme), `Ui` (glass widgets, sliders, dock) | **Reuse**: Explo.UI visual language |
| `Stage.cs`, `StageDraw.cs` | Infinite canvas: camera, pan/zoom with inertia, marquee, snapping, cards, nine-patch shadows, redraw-on-change | **Reuse the mechanics**: Explo.Rendering / Explo.UI canvas. The audio-node specifics are dropped |
| `StageProject.cs`, `ProjectFile.cs` | Autosave and JSON project format | Pattern for Explo.Workspaces persistence |
| `StageExport.cs` | Audio export zones | Not needed (audio) |
| `Program.cs` | Avalonia app, window, `Surface` control on a composition custom visual | Reference for the render-host pattern |
| `Model.cs` | Audio node model, BГ©zier helpers (`Bez`) | Only the BГ©zier helpers are reusable |
| `Media.cs` | Images (Skia) and looped video through an external `ffmpeg` process | Possible reference for preview; ffmpeg is an external tool |
| `Cfg.cs` | Settings and GitHub self-updater | Pattern only; the updater gets Explo's own endpoint |
| `Audio.cs`, `Engine.cs`, `Mixer.cs`, `Fft.cs`, `Probe.cs` | Audio cache, decoding, WASAPI/OpenAL output, mixer, FFT, header probing | **Excluded** (per directive 00.06) |
| `setup/` | Self-extracting WinForms installer | Pattern for Explo.Setup.exe |

NuGet dependencies (`Chop.csproj`): Avalonia, Avalonia.Desktop,
Avalonia.Themes.Fluent 11.3.23; NAudio.Core and NAudio.Wasapi 2.2.1; NVorbis
0.10.5; NLayer 1.16.0; SoundTouch.Net 2.3.2; Silk.NET.OpenAL 2.23.0;
Silk.NET.OpenAL.Soft.Native 1.23.1. **All except the three Avalonia packages
are audio-only and are not carried into Explo.** That also keeps the
LGPL-licensed audio pieces (SoundTouch, OpenAL Soft) out of Explo.

## 2. WarpTree 0.3.0 (So2K)

A disk space analyzer that reads the NTFS `$MFT` directly. 38 files, built by
`build.bat` with MSVC (`cl /std:c++20 /arch:AVX2`). It has **no third-party
code dependencies**, only Windows system libraries (d2d1, dwrite, d3d11, dxgi,
d3dcompiler, windowscodecs, winhttp, вЂ¦).

| File | Role | Explo relevance |
|---|---|---|
| `scan_mft.cpp` | Raw `$MFT` reader: 16 overlapped 4 MB reads, `$BITMAP` skipping, `$ATTRIBUTE_LIST`, PhysicalDrive fallback | **Core**: Explo.Indexer (native) |
| `scan_walk.cpp`, `scan.cpp` | Parallel directory-walk fallback when not elevated, scan dispatch | **Core**: Explo.Indexer |
| `model.cpp/.h`, `common.h` | Flat 52-byte node array, CSR children, bottom-up totals | **Core**: Explo.StorageEngine |
| `search.cpp` | 64-bit name-signature prefilter, incremental search | **Core**: Explo.Search (native backend) |
| `views.cpp/.h`, `slices.cpp` | Treemap, bubbles, sunburst, flame layouts | Explo.Visualization |
| `ltree.cpp/.h`, `city.cpp/.h` | L-tree and 3D city (compute-shader culling, `DrawInstancedIndirect`) | Explo.Visualization |
| `gfx.cpp/.h` | D2D/D3D11 rendering backend | Reference; Explo draws through its own renderer |
| `app.cpp` (171 KB) | Win32 window, UI, input, menus, localisation | Mostly replaced by Explo.UI |
| `bench.cpp`, `demo.cpp` | Benchmark CLI and synthetic demo drive | Explo/benchmarks, test fixtures |
| `updater.cpp`, `crash.cpp` | GitHub updater, crash dump | Replaced by Explo's own |
| `installer/warptree.iss` | Inno Setup script | Reference for Explo.Setup |

Integration path: build the scanner, model and search as a native DLL
(`Explo/native/`) with a flat C ABI, called from .NET through P/Invoke. Raw
MFT reads need administrator rights; the walk fallback must stay.

## 3. UltraExplorer 1.3.0 (So2K and contributors)

A native Windows file manager with a zoomable nested-folder canvas. 580 files;
the solution `UltraExplorer.sln` contains the app, 10 smoke-test projects
(`tests/`) and 2 demo recorders (`tools/`). The main project is about 4.4 MB of
C# and XAML.

| Area | Folder | Explo module |
|---|---|---|
| Nested canvas (camera, input, labels, selection, overlays, transitions) | `Controls/NestedCanvas.*.cs`, `NestedPane.cs` | Explo.UI / Explo.Rendering |
| GPU renderer: D3D11 into a D3D9Ex shared surface shown via WPF `D3DImage`; glyph and icon atlases, SDF, HLSL shaders | `Rendering/Gpu/` | Explo.Rendering |
| File system, nested tree reading/layout, live change watching (USN/ReadDirectoryChanges) | `Services/FileSystemService.cs`, `Services/NestedTree*.cs`, `Services/Watch/` | Explo.FileSystem |
| Search (own engine and an optional Everything client) | `Services/Search/` | Explo.Search |
| Shell integration: context menus, file operations, icons, thumbnails, Explorer replacement, dialog replacement | `Services/Shell*.cs`, `Services/Explorer*.cs`, `Picker/` | Explo.Shell |
| Previews: PDF, images, text/code editor, 3D (F3D), media (mpv), archives (7-Zip) | `Services/*Preview*.cs`, `QuickPreviewWindow.cs`, `Controls/NativePreviewHost.cs`, `Services/Archives/` | Explo.Preview |
| Workspaces, favorites, tags, split view, shelf | `Models/WorkspaceState.cs`, `Services/WorkspaceStore.cs`, `MainWindow.Split.cs`, `Controls/ShelfBoard.cs` | Explo.Workspaces |
| View All graph (Nodify) | `ViewModels/ViewAllViewModel.cs`, `Services/ViewAll*.cs` | Explo.Visualization |
| Updater | `Services/Updates/`, `scripts/ApplyDownloadedUpdate.ps1` | Replaced by Explo's own |
| Installer | `installer/UltraExplorer.iss`, `scripts/install.ps1` | Reference for Explo.Setup |

NuGet dependencies: FlaUI.UIA3 5.0.0, Nodify 7.3.0, bblanchon.PDFium.Win32
157.0.8086, AvalonEdit 6.3.1.120, Magick.NET-Q8-x64 14.17.2, Vortice.Direct3D11 /
Direct3D9 / D3DCompiler / Direct2D1 3.8.3. External tools downloaded by
`scripts/setup-preview-tools.ps1` and `setup-archive-tools.ps1`: F3D 3.5.0, mpv
(GPL-2.0-or-later), 7-Zip 26.04 (LGPL-2.1+ with unRAR restriction). License
texts for these are in `docs/preview-licenses/` (copied to
`Explo/licenses/third-party/preview/`).

**Security-sensitive areas** that need a separate review before reuse: the
COM server that replaces Windows file dialogs (`Picker/Com/`), UI Automation
of other processes' dialogs (`Picker/Integration/`, FlaUI), Explorer
replacement registration, and the PowerShell self-update scripts.

## 4. Cross-project conflict: the UI stack

| | Chop | UltraExplorer | WarpTree |
|---|---|---|---|
| UI framework | Avalonia (cross-platform) | WPF (Windows only) | raw Win32 |
| Drawing | SkiaSharp on a composition custom visual | Direct3D 11 в†’ D3DImage | Direct2D / D3D11 |

Chop's visual language (springs, glass dock, cards, canvas feel) and
UltraExplorer's functionality are on **different UI frameworks**. One must be
chosen as Explo's host. See `ARCHITECTURE.md`.

## 5. Contributors found

See `../CONTRIBUTORS.md`. Summary of the GitHub contributors API:

- whostea/chop: `whostea` (16 commits).
- So2K/WarpTree: `So2K` (10 commits).
- So2K/UltraExplorer: `So2K` (248), `claude` (15), `whostea` (8), `codex` (6),
  plus 10 commits from authors with no linked GitHub account (not named here).
