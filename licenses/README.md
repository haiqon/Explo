# licenses/

- `upstream/`: тексты лицензий проектов, на коде которых основан Explo
  (Chop, WarpTree, UltraExplorer), скопированные без изменений, а также исходное
  уведомление UltraExplorer о сторонних компонентах.
- `third-party/runtime/`: тексты лицензий и уведомления о сторонних компонентах для библиотек, которые
  поставляются с каждой сборкой Explo (Avalonia, ANGLE, SkiaSharp, HarfBuzzSharp, MicroCom, Tmds.DBus, а в
  самодостаточных пакетах — среда выполнения .NET и, в установщике, Windows Desktop runtime); см. THIRD-PARTY-NOTICES.md.
- `third-party/preview/`: тексты лицензий компонентов предпросмотра (AvalonEdit,
  Magick.NET/ImageMagick, PDFium и его зависимости), скопированные без изменений из
  `docs/preview-licenses/` UltraExplorer.

Не редактируйте эти файлы. При добавлении новой зависимости добавьте сюда её
лицензию и укажите её в `../THIRD-PARTY-NOTICES.md`.
