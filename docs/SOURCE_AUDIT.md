# Аудит исходников: upstream-проекты

Дата: 2026-12-01. Три дерева исходников upstream-проектов лежат в рабочей
папке рядом с `Explo/` и используются **только для чтения, как образец**. В них
ничего не изменяется, не перемещается и не удаляется. Ни в одном нет папки
`.git`: это релизные архивы (zip-архивы тегов GitHub), поэтому локальной истории
Git нет. Сведения об участниках ниже взяты из файлов LICENSE, метаданных
проектов и публичного API участников GitHub (запрос от 2026-12-01).

| Папка | Upstream | Версия | Язык / стек | Лицензия |
|---|---|---|---|---|
| `chop-0.5.8/` | https://github.com/whostea/chop | 0.5.8 | C# / .NET 10, Avalonia 11.3 + SkiaSharp | MIT, © 2026 whostea |
| `WarpTree-0.3.0/` | https://github.com/So2K/WarpTree | 0.3.0 | C++20, Win32, Direct2D / Direct3D 11 / DirectWrite | MIT, © 2026 So2K |
| `UltraExplorer-1.3.0/` | https://github.com/So2K/UltraExplorer | 1.3.0 (в csproj указано `1.3.0-beta.5`) | C# / .NET 10, WPF + Direct3D 11 через Vortice | MIT, © 2026 UltraExplorer contributors |

## 1. Chop 0.5.8 (whostea)

Звуковая песочница на бесконечном холсте. 27 файлов в одной папке, один проект
(`Chop.csproj`) и установщик на WinForms (`setup/ChopSetup.csproj`).

| Файл | Назначение | Значение для Explo |
|---|---|---|
| `Anim.cs` | `Anim`, `Spring`: анимация на затухающих пружинах | **Повторное использование**: Explo.Animation |
| `Ui.cs` | `Th` (тема), `Ui` (стеклянные виджеты, ползунки, док) | **Повторное использование**: визуальный язык Explo.UI |
| `Stage.cs`, `StageDraw.cs` | Бесконечный холст: камера, панорамирование и масштаб с инерцией, рамка выделения, привязка, карточки, тени nine-patch, перерисовка только при изменениях | **Повторно используется механика**: холст Explo.Rendering / Explo.UI. Специфика звуковых узлов отбрасывается |
| `StageProject.cs`, `ProjectFile.cs` | Автосохранение и формат проекта в JSON | Образец для сохранения состояния в Explo.Workspaces |
| `StageExport.cs` | Зоны экспорта звука | Не нужно (звук) |
| `Program.cs` | Приложение Avalonia, окно, элемент `Surface` на пользовательском composition visual | Образец для схемы размещения рендера |
| `Model.cs` | Модель звуковых узлов, помощники для кривых Безье (`Bez`) | Пригодны только помощники для кривых Безье |
| `Media.cs` | Изображения (Skia) и зацикленное видео через внешний процесс `ffmpeg` | Возможный образец для предпросмотра; ffmpeg — внешний инструмент |
| `Cfg.cs` | Настройки и самообновление с GitHub | Только как образец; у обновления будет собственный адрес Explo |
| `Audio.cs`, `Engine.cs`, `Mixer.cs`, `Fft.cs`, `Probe.cs` | Кэш звука, декодирование, вывод через WASAPI/OpenAL, микшер, БПФ, разбор заголовков | **Исключено** (согласно директиве 00.06) |
| `setup/` | Самораспаковывающийся установщик на WinForms | Образец для Explo.Setup.exe |

Зависимости NuGet (`Chop.csproj`): Avalonia, Avalonia.Desktop,
Avalonia.Themes.Fluent 11.3.23; NAudio.Core и NAudio.Wasapi 2.2.1; NVorbis
0.10.5; NLayer 1.16.0; SoundTouch.Net 2.3.2; Silk.NET.OpenAL 2.23.0;
Silk.NET.OpenAL.Soft.Native 1.23.1. **Все они, кроме трёх пакетов Avalonia,
нужны только для звука и в Explo не переносятся.** Благодаря этому в Explo не
попадают и звуковые компоненты под LGPL (SoundTouch, OpenAL Soft).

## 2. WarpTree 0.3.0 (So2K)

Анализатор занятого места на диске, который читает NTFS `$MFT` напрямую. 38
файлов, сборка через `build.bat` компилятором MSVC (`cl /std:c++20 /arch:AVX2`).
**Сторонних зависимостей в коде нет**, только системные библиотеки Windows
(d2d1, dwrite, d3d11, dxgi, d3dcompiler, windowscodecs, winhttp, …).

| Файл | Назначение | Значение для Explo |
|---|---|---|
| `scan_mft.cpp` | Чтение сырого `$MFT`: 16 перекрывающихся чтений по 4 МБ, пропуск по `$BITMAP`, `$ATTRIBUTE_LIST`, запасной путь через PhysicalDrive | **Ядро**: Explo.Indexer (нативный) |
| `scan_walk.cpp`, `scan.cpp` | Запасной параллельный обход каталогов без прав администратора, выбор способа сканирования | **Ядро**: Explo.Indexer |
| `model.cpp/.h`, `common.h` | Плоский массив узлов по 52 байта, дочерние элементы в формате CSR, подсчёт итогов снизу вверх | **Ядро**: Explo.StorageEngine |
| `search.cpp` | 64-битный предфильтр по сигнатуре имени, инкрементальный поиск | **Ядро**: Explo.Search (нативная часть) |
| `views.cpp/.h`, `slices.cpp` | Раскладки treemap, пузырьков, sunburst, flame | Explo.Visualization |
| `ltree.cpp/.h`, `city.cpp/.h` | L-дерево и 3D-город (отсечение в compute-шейдере, `DrawInstancedIndirect`) | Explo.Visualization |
| `gfx.cpp/.h` | Отрисовка через D2D/D3D11 | Образец; Explo рисует собственным рендерером |
| `app.cpp` (171 KB) | Окно Win32, интерфейс, ввод, меню, локализация | В основном заменяется Explo.UI |
| `bench.cpp`, `demo.cpp` | Консольный бенчмарк и синтетический демо-диск | Explo/benchmarks, тестовые данные |
| `updater.cpp`, `crash.cpp` | Обновление с GitHub, дамп при сбое | Заменяются собственными в Explo |
| `installer/warptree.iss` | Скрипт Inno Setup | Образец для Explo.Setup |

Путь интеграции: собрать сканер, модель и поиск в нативную DLL
(`Explo/native/`) с плоским C ABI и вызывать её из .NET через P/Invoke. Для
чтения сырой MFT нужны права администратора, поэтому запасной обход должен
остаться.

## 3. UltraExplorer 1.3.0 (So2K и участники)

Нативный файловый менеджер для Windows с масштабируемым холстом вложенных папок.
580 файлов; решение `UltraExplorer.sln` содержит приложение, 10 проектов
дымовых тестов (`tests/`) и 2 программы записи демо (`tools/`). Основной проект
— около 4,4 МБ кода на C# и XAML.

| Область | Папка | Модуль Explo |
|---|---|---|
| Вложенный холст (камера, ввод, подписи, выделение, наложения, переходы) | `Controls/NestedCanvas.*.cs`, `NestedPane.cs` | Explo.UI / Explo.Rendering |
| GPU-рендерер: D3D11 в общую поверхность D3D9Ex, показанную через WPF `D3DImage`; атласы глифов и значков, SDF, шейдеры HLSL | `Rendering/Gpu/` | Explo.Rendering |
| Файловая система, чтение и раскладка вложенного дерева, отслеживание изменений на лету (USN/ReadDirectoryChanges) | `Services/FileSystemService.cs`, `Services/NestedTree*.cs`, `Services/Watch/` | Explo.FileSystem |
| Поиск (собственный движок и необязательный клиент Everything) | `Services/Search/` | Explo.Search |
| Интеграция с оболочкой: контекстные меню, файловые операции, значки, миниатюры, замена Проводника, замена диалогов | `Services/Shell*.cs`, `Services/Explorer*.cs`, `Picker/` | Explo.Shell |
| Предпросмотр: PDF, изображения, редактор текста и кода, 3D (F3D), медиа (mpv), архивы (7-Zip) | `Services/*Preview*.cs`, `QuickPreviewWindow.cs`, `Controls/NativePreviewHost.cs`, `Services/Archives/` | Explo.Preview |
| Рабочие пространства, избранное, теги, разделённый вид, полка | `Models/WorkspaceState.cs`, `Services/WorkspaceStore.cs`, `MainWindow.Split.cs`, `Controls/ShelfBoard.cs` | Explo.Workspaces |
| Граф View All (Nodify) | `ViewModels/ViewAllViewModel.cs`, `Services/ViewAll*.cs` | Explo.Visualization |
| Обновление | `Services/Updates/`, `scripts/ApplyDownloadedUpdate.ps1` | Заменяется собственным в Explo |
| Установщик | `installer/UltraExplorer.iss`, `scripts/install.ps1` | Образец для Explo.Setup |

Зависимости NuGet: FlaUI.UIA3 5.0.0, Nodify 7.3.0, bblanchon.PDFium.Win32
157.0.8086, AvalonEdit 6.3.1.120, Magick.NET-Q8-x64 14.17.2, Vortice.Direct3D11 /
Direct3D9 / D3DCompiler / Direct2D1 3.8.3. Внешние инструменты, которые скачивают
`scripts/setup-preview-tools.ps1` и `setup-archive-tools.ps1`: F3D 3.5.0, mpv
(GPL-2.0-or-later), 7-Zip 26.04 (LGPL-2.1+ с ограничением unRAR). Тексты
лицензий для них лежат в `docs/preview-licenses/` (скопированы в
`Explo/licenses/third-party/preview/`).

**Области, чувствительные к безопасности**, которые перед повторным
использованием требуют отдельной проверки: COM-сервер, заменяющий файловые
диалоги Windows (`Picker/Com/`), UI Automation диалогов других процессов
(`Picker/Integration/`, FlaUI), регистрация замены Проводника и скрипты
самообновления на PowerShell.

## 4. Конфликт между проектами: стек интерфейса

| | Chop | UltraExplorer | WarpTree |
|---|---|---|---|
| UI-фреймворк | Avalonia (кроссплатформенный) | WPF (только Windows) | чистый Win32 |
| Отрисовка | SkiaSharp на пользовательском composition visual | Direct3D 11 → D3DImage | Direct2D / D3D11 |

Визуальный язык Chop (пружины, стеклянный док, карточки, ощущение холста) и
функциональность UltraExplorer построены на **разных UI-фреймворках**. Один из
них нужно выбрать основой для Explo. См. `ARCHITECTURE.md`.

## 5. Найденные участники

См. `../CONTRIBUTORS.md`. Сводка по API участников GitHub:

- whostea/chop: `whostea` (16 коммитов).
- So2K/WarpTree: `So2K` (10 коммитов).
- So2K/UltraExplorer: `So2K` (248), `claude` (15), `whostea` (8), `codex` (6),
  а также 10 коммитов от авторов без привязанной учётной записи GitHub (здесь не
  названы).
