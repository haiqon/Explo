# Third-party notices

Explo is licensed under MIT (see [LICENSE](LICENSE)). It includes or redistributes the components
below, which stay under their own licenses. Full texts are in [licenses/](licenses/).

## Upstream projects (source code derived into Explo)

| Project | License | Copyright | Text |
|---|---|---|---|
| Chop 0.5.8 | MIT | Copyright (c) 2026 whostea | `licenses/upstream/Chop-LICENSE.txt` |
| WarpTree 0.3.0 | MIT | Copyright (c) 2026 So2K | `licenses/upstream/WarpTree-LICENSE.txt` |
| UltraExplorer 1.3.0 | MIT | Copyright (c) 2026 UltraExplorer contributors | `licenses/upstream/UltraExplorer-LICENSE.txt` |

UltraExplorer's own third-party notice is kept unchanged in
`licenses/upstream/UltraExplorer-THIRD-PARTY-NOTICES.md`.

## Libraries Explo ships with now

Listed from the publish output (Windows x64 and Linux x64) and each package's declared license; texts in
`licenses/third-party/runtime/`. Files the packages ship (SkiaSharp, HarfBuzzSharp, ANGLE) are copied
unchanged; for packages that declare "MIT" by expression only, the standard MIT text is given with the
copyright line the package declares.

| Component | Version | License | Text |
|---|---|---|---|
| Avalonia (Avalonia, .Base, .Controls, .Desktop, .Skia, .Win32, .X11, .FreeDesktop, .Native, .Themes.Fluent, …) | 11.3.23 | MIT, © The AvaloniaUI Project | `Avalonia-LICENSE.txt` |
| ANGLE (Avalonia.Angle.Windows.Natives, `av_libglesv2.dll`, Windows) | 2.1.25547 | BSD-3-Clause, © The ANGLE Project Authors | `ANGLE-LICENSE.txt` |
| SkiaSharp and its native Skia library | 2.88.9 | MIT, © Microsoft; Skia and its bundled libraries under their own licenses | `SkiaSharp-LICENSE.txt`, `SkiaSharp-THIRD-PARTY-NOTICES.txt` |
| HarfBuzzSharp and its native HarfBuzz library | 8.3.1.1 | MIT, © Microsoft; HarfBuzz ("Old MIT") and others | `HarfBuzzSharp-LICENSE.txt`, `HarfBuzzSharp-THIRD-PARTY-NOTICES.txt` |
| MicroCom.Runtime | 0.11.0 | MIT, © Nikita Tsukanov | `MicroCom.Runtime-LICENSE.txt` |
| Tmds.DBus.Protocol (Linux) | 0.21.3 | MIT, © Tom Deseyn | `Tmds.DBus.Protocol-LICENSE.txt` |
| .NET runtime (self-contained packages: inside Explo.exe / Explo and the setup) | 10.0.12 | MIT, © .NET Foundation and Contributors; bundled components under their own licenses | `dotnet-runtime-LICENSE.txt`, `dotnet-runtime-THIRD-PARTY-NOTICES.txt` |
| Windows Desktop runtime, WinForms (inside the Windows setup program only) | 10.0.12 | MIT, © .NET Foundation and Contributors | `dotnet-windowsdesktop-LICENSE.txt` |

The native engine (`Explo.Native.dll`) uses only Windows system libraries and the MSVC static
runtime. Test-only packages (xUnit, Microsoft.NET.Test.Sdk) are not shipped.

## Planned (carried over from UltraExplorer when those features land)

| Component | Version | License | Status |
|---|---|---|---|
| AvalonEdit | 6.3.1.120 | MIT | upstream notice |
| Magick.NET-Q8-x64 / ImageMagick | 14.17.2 | Apache-2.0 / ImageMagick license; see `licenses/third-party/preview/magick-net/Notice.txt` | upstream notice |
| PDFium (bblanchon.PDFium.Win32) | 157.0.8086 | BSD-style + notices in `licenses/third-party/preview/pdfium/` | upstream notice |
| F3D (external tool) | 3.5.0 | BSD-3-Clause | upstream notice |
| mpv (external tool) | 20261006 | GPL-2.0-or-later; must stay a separate optional executable | upstream notice |
| 7-Zip (external DLL/EXE) | 26.04 | LGPL-2.1-or-later, BSD notices, unRAR restriction | upstream notice |

Explo itself ships no 7-Zip code or binary. When a 7-Zip executable (`7z.exe`, or `7zz` / `7z` / `7za`
elsewhere) is installed, Explo runs it as a separate process to list, extract and test the archive formats
that .NET does not read (7z, rar, iso, cab…). Zip, tar and gzip are read by .NET itself.

Git (GPL-2.0) is likewise neither shipped nor linked: when an installed `git` is found, Explo runs it as a
separate process (`git status`) to show the state of repositories. VS Code and terminals are started the
same way, only when installed.

UltraExplorer's WPF-only packages (Nodify, FlaUI, Vortice D3D interop) are not used by Explo.

## Not included

Chop's audio stack: NAudio, NVorbis, NLayer, SoundTouch.Net, Silk.NET.OpenAL, OpenAL Soft.
