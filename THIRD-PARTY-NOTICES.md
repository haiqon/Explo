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

| Component | Version | License | Status |
|---|---|---|---|
| Avalonia, Avalonia.Desktop, Avalonia.Themes.Fluent | 11.3.23 | MIT | to verify text before release |
| SkiaSharp (Skia) | 2.88.9 | MIT (Skia: BSD-3-Clause) | to verify text before release |
| HarfBuzzSharp, MicroCom and other Avalonia dependencies | per package | per package | to list from the publish output before release |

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
