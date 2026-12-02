# Уведомления о сторонних компонентах

Explo распространяется под лицензией MIT (см. [LICENSE](LICENSE)). Он включает или распространяет
перечисленные ниже компоненты, которые остаются под собственными лицензиями. Полные тексты лежат в [licenses/](licenses/).

## Upstream-проекты (исходный код, на основе которого сделан Explo)

| Проект | Лицензия | Авторские права | Текст |
|---|---|---|---|
| Chop 0.5.8 | MIT | Copyright (c) 2026 whostea | `licenses/upstream/Chop-LICENSE.txt` |
| WarpTree 0.3.0 | MIT | Copyright (c) 2026 So2K | `licenses/upstream/WarpTree-LICENSE.txt` |
| UltraExplorer 1.3.0 | MIT | Copyright (c) 2026 UltraExplorer contributors | `licenses/upstream/UltraExplorer-LICENSE.txt` |

Собственное уведомление UltraExplorer о сторонних компонентах сохранено без изменений в
`licenses/upstream/UltraExplorer-THIRD-PARTY-NOTICES.md`.

## Библиотеки, которые сейчас поставляются с Explo

Список составлен по результату publish (Windows x64 и Linux x64) и по заявленной лицензии каждого пакета;
тексты лежат в `licenses/third-party/runtime/`. Файлы, которые поставляются в пакетах (SkiaSharp,
HarfBuzzSharp, ANGLE), скопированы без изменений; для пакетов, где «MIT» указана только выражением лицензии,
приведён стандартный текст MIT со строкой об авторских правах, которую заявляет пакет.

| Компонент | Версия | Лицензия | Текст |
|---|---|---|---|
| Avalonia (Avalonia, .Base, .Controls, .Desktop, .Skia, .Win32, .X11, .FreeDesktop, .Native, .Themes.Fluent, …) | 11.3.23 | MIT, © The AvaloniaUI Project | `Avalonia-LICENSE.txt` |
| ANGLE (Avalonia.Angle.Windows.Natives, `av_libglesv2.dll`, Windows) | 2.1.25547 | BSD-3-Clause, © The ANGLE Project Authors | `ANGLE-LICENSE.txt` |
| SkiaSharp и его нативная библиотека Skia | 2.88.9 | MIT, © Microsoft; Skia и входящие в неё библиотеки — под собственными лицензиями | `SkiaSharp-LICENSE.txt`, `SkiaSharp-THIRD-PARTY-NOTICES.txt` |
| HarfBuzzSharp и его нативная библиотека HarfBuzz | 8.3.1.1 | MIT, © Microsoft; HarfBuzz («Old MIT») и другие | `HarfBuzzSharp-LICENSE.txt`, `HarfBuzzSharp-THIRD-PARTY-NOTICES.txt` |
| MicroCom.Runtime | 0.11.0 | MIT, © Nikita Tsukanov | `MicroCom.Runtime-LICENSE.txt` |
| Tmds.DBus.Protocol (Linux) | 0.21.3 | MIT, © Tom Deseyn | `Tmds.DBus.Protocol-LICENSE.txt` |
| Среда выполнения .NET (самодостаточные пакеты: внутри Explo.exe / Explo и установщика) | 10.0.12 | MIT, © .NET Foundation and Contributors; входящие в неё компоненты — под собственными лицензиями | `dotnet-runtime-LICENSE.txt`, `dotnet-runtime-THIRD-PARTY-NOTICES.txt` |
| Windows Desktop runtime, WinForms (только внутри программы установки для Windows) | 10.0.12 | MIT, © .NET Foundation and Contributors | `dotnet-windowsdesktop-LICENSE.txt` |

Нативный движок (`Explo.Native.dll`) использует только системные библиотеки Windows и статическую
среду выполнения MSVC. Пакеты, нужные только для тестов (xUnit, Microsoft.NET.Test.Sdk), не поставляются.

## Запланировано (перейдёт из UltraExplorer, когда появятся соответствующие функции)

| Компонент | Версия | Лицензия | Статус |
|---|---|---|---|
| AvalonEdit | 6.3.1.120 | MIT | уведомление upstream |
| Magick.NET-Q8-x64 / ImageMagick | 14.17.2 | Apache-2.0 / ImageMagick license; см. `licenses/third-party/preview/magick-net/Notice.txt` | уведомление upstream |
| PDFium (bblanchon.PDFium.Win32) | 157.0.8086 | BSD-style + уведомления в `licenses/third-party/preview/pdfium/` | уведомление upstream |
| F3D (внешний инструмент) | 3.5.0 | BSD-3-Clause | уведомление upstream |
| mpv (внешний инструмент) | 20261006 | GPL-2.0-or-later; должен оставаться отдельным необязательным исполняемым файлом | уведомление upstream |
| 7-Zip (внешние DLL/EXE) | 26.04 | LGPL-2.1-or-later, уведомления BSD, ограничение unRAR | уведомление upstream |

Сам Explo не поставляет ни кода, ни бинарных файлов 7-Zip. Если установлен исполняемый файл 7-Zip (`7z.exe`,
а на других системах `7zz` / `7z` / `7za`), Explo запускает его отдельным процессом, чтобы просматривать,
извлекать и проверять архивы тех форматов, которые .NET не читает (7z, rar, iso, cab…). Zip, tar и gzip
читает сам .NET.

Git (GPL-2.0) точно так же не поставляется и не компонуется: если найден установленный `git`, Explo запускает
его отдельным процессом (`git status`), чтобы показать состояние репозиториев. VS Code и терминалы
запускаются так же и только если они установлены.

Пакеты UltraExplorer, нужные только для WPF (Nodify, FlaUI, Vortice D3D interop), в Explo не используются.

## Не включено

Звуковой стек Chop: NAudio, NVorbis, NLayer, SoundTouch.Net, Silk.NET.OpenAL, OpenAL Soft.
