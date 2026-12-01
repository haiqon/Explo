# Project status

Updated: 2026-12-01. Version 0.1.0-alpha. Phase: **01, First running application.**

## Decisions

- UI host: **Avalonia 11 + SkiaSharp + .NET 10**, Chop's custom rendering architecture. No WPF.
  See `docs/ARCHITECTURE.md`.
- Windows-specific code only in `Explo.Platform.Windows`; WarpTree's engine stays native C++.

## Working now (verified)

- `Explo.sln`: 16 .NET projects plus tests; builds with 0 warnings and 0 errors.
- `native/Explo.Native.dll`: WarpTree's scanner, model and search behind a C ABI. Walk results match
  PowerShell file counts and byte totals exactly.
- `Explo.exe`: opens a folder, indexes it (native engine on Windows, managed walk elsewhere) and shows
  it as a zoomable nested treemap.
  - Spring-eased zoom at the cursor, pan with inertia, fly-to on double-click.
  - Glass header, dock and info panel.
  - Breakdown by file type, image and text preview, name and `*.ext` search with highlighted hits.
  - Settings → General (preferences) and Settings → About (version, build, commit, upstream project
    cards, contributors, libraries, licenses, copyright notices).
  - Workspace saved on exit.
- `Explo --shot`: renders the real UI headless; the screenshots in `screenshots/` come from it.
- `tests/Explo.Tests`: 7 tests pass, including native/managed parity on a fixture tree.

## Not verified

- MFT scanning (needs an elevated process; only the native walk was exercised).
- Linux: nothing runs there yet beyond what plain `net10.0` code implies.
- Interactive behaviour was checked only by headless rendering and one launch/close of the window.

## Known gaps

- Camera position is not restored on the next start (the root is).
- Folders with more than 400 children show the 400 largest; the rest are only in search.
- Third-party license texts for Avalonia and SkiaSharp are not yet in `licenses/`.
- No installer, no updater, no file operations beyond Open / Show in folder.

## Next steps

1. File operations through `IShellService` (Recycle Bin, rename, new folder) plus the Windows Shell
   context menu backend.
2. Live change watching (UltraExplorer `Services/Watch/`) so the map updates without rescans.
3. WarpTree's other views (sunburst, flame, bubbles) in Explo.Visualization.
4. Quick Look backends: PDF (PDFium), media, archives, as Windows backends.
5. Release pipeline: Explo.Setup.exe, license bundle check, CI build number and commit.
6. Linux backend: shell service and a native or managed scanner.
