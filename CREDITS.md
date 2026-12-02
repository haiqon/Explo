# Благодарности: откуда взяты компоненты Explo

Explo — это одно приложение, а не оболочка над другими программами. Часть его кода получена из трёх
upstream-проектов под лицензией MIT. Взятый из них код сохраняет исходное уведомление об авторских правах,
а в каждом производном файле происхождение указано в комментарии-заголовке. Ниже указаны авторы
оригиналов. Они не участвуют в разработке Explo и не одобряли его.

Статус: **перенесено** — код уже в Explo; **запланировано** — соответствие намечено, но код ещё не перенесён.

## Собственные изображения Explo

| Файл | Использование |
|---|---|
| `icons/icon_*.png` | значок приложения (`assets/explo.ico`) и логотип, который рисуется в заголовке и в окне About |

## Визуальный образец: эффект shred из редактора macOSicons

Анимация удаления в Explo (`src/Explo.Animation/Shred.cs`, `src/Explo.Rendering/ShredRenderer.cs`,
`src/Explo.UI/StageShred.cs`) сделана по образцу эффекта «shred» веб-редактора macOSicons
(https://macosicons.com/editor/docs). Тайминги, формулы и внешний вид были прочитаны из публичного
JavaScript сайта и воссозданы на C#; кода сайта в Explo нет (лицензии у него нет). Авторы сайта
не участвуют в Explo и не одобряли его. Подробности: `docs/SHRED_EFFECT_ANALYSIS.md`.

## Из Chop (whostea), https://github.com/whostea/chop

| Upstream | Файл Explo | Статус |
|---|---|---|
| `Anim.cs` (Anim, Spring) | `src/Explo.Animation/Spring.cs` | перенесено |
| `Ui.cs` (Th) | `src/Explo.Rendering/Theme.cs` | перенесено, палитра расширена |
| `Ui.cs` (отрисовка), `StageDraw.cs` (Glass) | `src/Explo.Rendering/Painter.cs` | перенесено |
| `Ui.cs` (виджеты) | `src/Explo.UI/Ui.cs` | перенесено; Slider пока нет, добавлен Link |
| `Stage.cs` (IHost, In, цикл кадров, очередь ввода) | `src/Explo.UI/Input.cs`, `Stage.cs` | адаптировано |
| `Stage.cs` (UpdateCamera, Zoom, инерция панорамирования) | `src/Explo.UI/StageCanvas.cs` | адаптировано под карту |
| `Program.cs` (App, MainWindow, Surface, VisualHandler) | `src/Explo.App/Program.cs`, `MainWindow.cs` | адаптировано |
| `setup/Setup.cs` (установщик для текущего пользователя, тихий режим, `/shot`) | `installer/Explo.Setup/Setup.cs` | адаптировано (устанавливает папку, цвета Explo, ошибки показываются в диалоге) |
| `setup/Setup.cs` (`Install`, `Shortcut`), `Cfg.cs` (`Updater.Uninstall`) | `src/Explo.Platform.Windows/Installation.cs` | адаптировано (манифест установки; удаление затрагивает только записанные файлы) |
| `build.ps1` (publish, затем установщик, в который он встраивается) | `scripts/package.ps1` | подход адаптирован |
| `StageDraw.cs` (Glass), `Ui.cs` (Button, Switch): стеклянные карточки и их пружины | `src/Explo.UI/StageDialogs.cs`, `StageMenu.cs`, `StagePanels.cs`, `StageTabs.cs` | стиль адаптирован (диалоги, меню, док и панели, полоса вкладок) |
| `ProjectFile.cs`, автосохранение | Explo.Workspaces | запланировано |
| `setup/` | Explo.Setup | запланировано |

Не используются: звуковой движок (`Audio.cs`, `Engine.cs`, `Mixer.cs`, `Fft.cs`, `Probe.cs`,
`StageExport.cs`) и его пакеты.

## Из WarpTree (So2K), https://github.com/So2K/WarpTree

| Upstream | Файл Explo | Статус |
|---|---|---|
| `src/common.h`, `model.h`, `model.cpp` | `native/Explo.Native/src/` (те же имена) | перенесено |
| `src/scan.cpp`, `scan_mft.cpp`, `scan_walk.cpp` | `native/Explo.Native/src/` (те же имена) | перенесено |
| `src/search.cpp` | `native/Explo.Native/src/search.cpp` | перенесено |
| `src/app.cpp` (`SortedFiles`, предварительные объявления) | `native/Explo.Native/src/explo_api.cpp`, `engine.h` | перенесено |
| точки входа движка (сканирование, модель, поиск) | `native/Explo.Native/include/explo_native.h` | новый плоский C ABI поверх перенесённого движка |
| Плоская раскладка индекса CSR | `src/Explo.StorageEngine/StorageIndex.cs` | адаптировано |
| Предфильтр по сигнатуре имени | `src/Explo.Search/NameSearch.cs` | заново реализовано на C# |
| Классический вид treemap | `src/Explo.Visualization/Treemap.cs` | заново реализовано (squarified) |
| `views.cpp` (`Treemap::Build`, `Lay`, `Leaf`, `AddRidge`, `Hit`, `Find`), `gfx.cpp` (освещение «подушек» `psRect`), `model.cpp` (`Dominant`) | `src/Explo.Visualization/CushionTreemap.cs` | перенесено |
| `views.cpp` (`Place`, `Intersects`, `PackSiblings`, `Enclose`, `Bubbles::Pack`, `WorldOf`) | `src/Explo.Visualization/BubblePack.cs` | перенесено |
| `slices.cpp` (`SliceView::Slice`, `ZoomTo`, `ZoomAt`, `PanPx`, `Animate`, `HslColor`), `views.cpp` (`DepthColor`) | `src/Explo.Visualization/SliceGeometry.cs` | перенесено |
| `ltree.cpp`, `ltree.h` (`LTree`) | (был `src/Explo.Visualization/LTreeLayout.cs`) | использовался до 2026-12-02; вид «Дерево» заменён собственным графом связей Explo (`GraphLayout.cs`), перенесённый код удалён |
| `city.cpp`, `city.h` (`City`: построение, орбитальная камера, выбор объектов; бомбы и обломки не перенесены) | `src/Explo.Visualization/CityLayout.cs` | перенесено (проекция на CPU вместо DirectXMath) |
| `views.cpp` (камера `Bubbles` и `Walk`), `slices.cpp` (`Frame`, `Walk`, `Hit`) | `src/Explo.UI/StageRadialViews.cs` | перенесено, отрисовка через Skia |
| `app.cpp` (виды 0 и 2), `views.cpp` (treemap) | `src/Explo.UI/StageTreemapViews.cs` | адаптировано |
| данные отрисовки `city.cpp`; затенение блоков из `gfx.cpp` | `src/Explo.UI/StageSpatialViews.cs` | адаптировано (треугольники от дальних к ближним) |
| `app.cpp` (`App::ViewIcon`, кнопки видов на панели инструментов) | `src/Explo.UI/StageViews.cs` | перенесено |
| `bench.cpp`, `demo.cpp` | benchmarks/, тесты | запланировано |

Подробности по каждому файлу: [native/README.md](native/README.md).

## Из UltraExplorer (So2K и участники), https://github.com/So2K/UltraExplorer

UltraExplorer написан на WPF, Explo — на Avalonia + Skia. Его поведение и алгоритмы используются повторно,
а код XAML/WPF не переносится.

| Upstream | Explo | Статус |
|---|---|---|
| `Services/Archives/ArchiveService.cs` (архивы открываются как папки, только для чтения, извлечение/упаковка/проверка) | `src/Explo.UI/StageArchives.cs` | поведение адаптировано |
| `Services/Search/SearchQuery.cs` (`Highlights`), `SearchRanking.cs` | `src/Explo.UI/StageSearch.cs` (панель результатов) | ранжирование и подсветка адаптированы |
| Вложенные папки на одной масштабируемой карте (`Controls/NestedCanvas*`) | `src/Explo.UI/StageCanvas.cs` | концепция адаптирована |
| `Services/Watch/ChangeHub.cs` (тайминг «период тишины / максимальное ожидание», переполнение означает перечитывание) | `src/Explo.FileSystem/ChangeWatch.cs` (`ChangeBatcher`) | политика адаптирована; сам хаб (4 400 строк, привязанных к его видам) не перенесён |
| `Services/ShellContextMenu.cs` | `src/Explo.Platform.Windows/ShellContextMenu.cs` | перенесено, WPF убран (сабклассинг через comctl32) |
| `Services/NativeShellService.cs` (правила имён, повторяющиеся имена, пакетные проверки, данные буфера обмена) | `src/Explo.FileSystem/NameRules.cs`, `FileOperations.cs`, `src/Explo.Platform.Windows/WindowsClipboard.cs` | перенесено / адаптировано |
| `Services/NativeShellService.cs`, `MainWindow.ShellMenus.cs` (Open With, Properties, порядок работы меню) | `src/Explo.Platform.Windows/WindowsShellService.cs` | адаптировано |
| `ViewModels/MainViewModel.cs` (правило перетаскивания `ShouldMove`) | `src/Explo.UI/StageDrag.cs` | перенесено |
| `Services/Search/SearchQuery.cs` (токены, кавычки, вертикальные черты OR, `!`, подстановочные знаки, `ext:` `file:` `folder:` `path:` `wfn:`, `Quality`, `Highlights`) | `src/Explo.Search/SearchQuery.cs` | перенесено, расширено (размер, тип, глубина, regex, даты, содержимое, сортировка) |
| `Services/Search/SearchRanking.cs` (здесь / ниже / в другом месте, «шумные» места, качество, близость, сначала папки, глубина) | `src/Explo.Search/NameSearch.cs` (`Rank`) | адаптировано (по id в индексе вместо строк путей) |
| `Services/Search/EverythingClient.cs`, `FolderWalk.cs` | — | не перенесено: Explo ищет по собственному индексу открытого корня |
| `Services/Explorer*` (замена Проводника, интеграция с диалогами) | Explo.Platform.Windows | запланировано |
| `QuickPreviewWindow.cs` (последовательность файлов, предыдущий / следующий, масштаб изображения вокруг указателя, open / open with), `Controls/HoverPreviewCard.cs` (Space для Quick Look) | `src/Explo.UI/StageQuickLook.cs` | адаптировано (стеклянное наложение внутри окна вместо окна WPF) |
| `Services/UniversalThumbnail.cs` (каким форматам нужен предпросмотр содержимого, запасной вариант по настоящему заголовку) | `src/Explo.Preview/PreviewService.cs` | адаптировано |
| `Services/FileThumbnailService.cs` (`ExtractShellThumbnail`, STA-поток, только суррогатные обработчики, без гидратации плейсхолдеров) | `src/Explo.Platform.Windows/ShellThumbnailPreview.cs` | перенесено |
| `Services/PdfPreviewService.cs` (PDFium), предпросмотр медиа и 3D (mpv, F3D) | — | не перенесено: для них нужны новые сторонние бинарные файлы |
| `Services/Archives/ArchiveFormats.cs` (`IsBrowsable`, правила для многотомных RAR и `.001`, `ExtensionsOf`), `ArchiveService.cs` (`StemOf`, `EnsureSafeOutput`) | `src/Explo.FileSystem/Archives.cs` | перенесено / адаптировано |
| `Services/Archives/ArchiveZoneHelper.cs` (захват и применение Zone.Identifier, проверка именованного потока, сохраняется более строгая метка) | `src/Explo.Platform.Windows/ZoneOriginMark.cs` | перенесено |
| `Services/Archives/ArchiveIndex.cs` (список читается один раз, подразумеваемые папки показываются как папки на диске) | `src/Explo.Indexer/ArchiveIndex.cs` | адаптировано (строит `StorageIndex`) |
| `Services/Archives/SevenZipInterop.cs` (7z.dll внутри процесса) | `SevenZipTool` в `src/Explo.FileSystem/Archives.cs` | не перенесено: вместо этого Explo запускает установленный 7-Zip отдельным процессом (LGPL остаётся отдельно) |
| `Services/FolderMarkService.cs` (`FolderMark`: акцентный цвет и заметка по пути) | `src/Explo.Workspaces/Spaces.cs` (`ItemMark`), `src/Explo.UI/StageSpaces.cs` | адаптировано (пять цветов, рисуются на карточках карты) |
| `Services/ShelfStore.cs`, `Controls/ShelfBoard.cs` (полка) | — | пока не перенесено |
