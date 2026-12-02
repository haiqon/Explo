# licenses/

- `upstream/`: license texts of the projects Explo's code is derived from
  (Chop, WarpTree, UltraExplorer), copied unchanged, plus UltraExplorer's
  original third-party notice.
- `third-party/runtime/`: license texts and third-party notices of the libraries every Explo build
  ships (Avalonia, ANGLE, SkiaSharp, HarfBuzzSharp, MicroCom, Tmds.DBus, and in self-contained
  packages the .NET runtime and, in the setup, the Windows Desktop runtime); see THIRD-PARTY-NOTICES.md.
- `third-party/preview/`: license texts of the preview components (AvalonEdit,
  Magick.NET/ImageMagick, PDFium and its dependencies), copied unchanged from
  UltraExplorer's `docs/preview-licenses/`.

Do not edit these files. Add new ones when a new dependency is introduced and
list it in `../THIRD-PARTY-NOTICES.md`.
