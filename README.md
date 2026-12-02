# Explo

Next-generation spatial file explorer and storage intelligence platform.

Explo maps a folder or drive as one zoomable canvas. Every folder is a card holding its children,
sized by how much space they take. You fly into folders, search names instantly and see what fills
the disk, all in a fluid, spring-animated glass interface.

![Explo map](screenshots/01-map.png)

> **Status: alpha (0.1.0-alpha).** Eight views of one live index, file operations with Undo, tabs and
> split view, Quick Look, archives, search, duplicates, cleanup, timeline, spaces, git status, a command
> palette and automation rules work on Windows; a Linux build exists but has not been run on Linux.
> See [PROJECT_STATUS.md](PROJECT_STATUS.md).

## Install

Windows: run `Explo-<version>-win-x64-setup.exe` (per user, no administrator rights) or unzip the
portable zip anywhere. Linux: unpack the tar.gz and run `./Explo`. The packages carry their own .NET
runtime; nothing else needs to be installed.
Build the packages with `powershell -File scripts\package.ps1`; see docs/INSTALL.md.

## Platforms

Windows 11 x64 first. The UI, rendering, search and analytics are cross-platform (Avalonia +
SkiaSharp + .NET 10); a Linux build exists but has not been run on Linux yet (docs/LINUX.md). Windows-specific features live in
`Explo.Platform.Windows`.

## Build and run

Requirements: .NET 10 SDK. For the native storage engine: Visual Studio with C++ tools (optional:
without it Explo uses its managed scanner).

```powershell
powershell -File scripts\build.ps1
dotnet run --project src\Explo.App -- C:\path\to\folder
```

| Action | How |
|---|---|
| Zoom / pan | wheel at the cursor / drag (left, right or middle) |
| Select / fly in or open | click / double-click |
| Fit selection, fit all, go up | `F`, `Home`, `Backspace` |
| Search | `/` or `Ctrl+F`, then type (`*.ext` filters by extension) |
| Open folder, rescan | `Ctrl+O`, `F5` |
| Settings, About | `Ctrl+,`, `F1` |

Headless rendering for docs and tests:
`Explo --shot out.png --root <folder> [--size 1600x1000] [--about] [--search text] [--select name]`.

## Origins

Explo derives code from three MIT-licensed projects: Chop (whostea), WarpTree (So2K) and
UltraExplorer (So2K and contributors). It is an independent project and is not endorsed by their
authors. See [CREDITS.md](CREDITS.md), [AUTHORS.md](AUTHORS.md), [CONTRIBUTORS.md](CONTRIBUTORS.md)
and Settings → About in the app.

## Repository layout

| Folder | Contents |
|---|---|
| `src/` | .NET projects (see [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)) |
| `native/` | C++ storage engine (`Explo.Native.dll`) |
| `tests/` | xUnit tests |
| `docs/` | Architecture, source audit |
| `screenshots/` | Rendered with `Explo --shot` |
| `scripts/` | Build scripts |
| `licenses/` | Upstream and third-party license texts |
| `prototypes/`, `benchmarks/`, `assets/`, `checklists/`, `installer/` | Reserved, empty for now |

## License

MIT. See [LICENSE](LICENSE) and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
