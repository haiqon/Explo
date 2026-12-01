# Changelog

## [Unreleased] — 0.1.0-alpha

### Added
- Avalonia + SkiaSharp application shell drawn on one composition surface (Chop architecture).
- Zoomable nested-folder map: squarified treemap by size, spring-eased zoom, inertial pan, fly-to.
- Native storage engine `Explo.Native.dll` ported from WarpTree (MFT reader, parallel walk, CSR index,
  signature search) with a C ABI; managed cross-platform fallback scanner.
- Name and extension search with highlighted hits and a results list.
- Info panel: size, share of root, breakdown by file type, image and text preview, Open / Show in folder.
- Settings → General and Settings → About & Credits.
- Windows backend: Explorer selection, Recycle Bin, native scanner.
- Headless renderer (`Explo --shot`), xUnit tests, build script.
- Project skeleton, attribution files, upstream license texts, source audit, architecture document.
