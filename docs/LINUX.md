# Explo в Linux

Статус: **собирается под linux-x64, но в Linux ещё не запускался.** Пока писался этот документ, не было
ни машины с Linux, ни VM, ни WSL, поэтому всё, что ниже требует работающего рабочего стола Linux, не проверено.

## Что есть

| Часть | Реализация в Linux | Проверено |
|---|---|---|
| Окно, ввод, отрисовка | Avalonia (X11 или XWayland под Wayland) + SkiaSharp; `libSkiaSharp.so` и `libHarfBuzzSharp.so` входят в результат publish | только publish |
| Сканирование | Управляемый параллельный обход; символические ссылки показываются, но по ним не переходят; `/proc`, `/sys`, `/dev` и другие псевдофайловые системы (из `/proc/self/mountinfo`) показываются, но не обходятся | парсер проверен в Windows |
| Перемещение | «Тот же том» определяется по таблице монтирования (у любого пути в Linux корень `/`), поэтому перемещение на другую точку монтирования выполняется копированием и удалением, а не завершается ошибкой cross-device | поиск проверен в Windows |
| Корзина | Корзина freedesktop.org в `$XDG_DATA_HOME/Trash` (`~/.local/share/Trash`) с восстановлением для Undo; элементы на других точках монтирования в корзину не перемещаются (вместо этого их можно удалить безвозвратно) | тесты запускались в Windows на временной папке корзины |
| Отслеживание изменений | .NET `FileSystemWatcher` (inotify) | не в Linux |
| Открытие | `xdg-open` | не в Linux |
| Показать в папке | `dbus-send` к `org.freedesktop.FileManager1.ShowItems` (Nautilus, Dolphin, Nemo, Caja, Thunar), иначе `xdg-open` для папки | не в Linux |
| Буфер обмена для файлов | `wl-copy`/`wl-paste` под Wayland, `xclip` под X11; `x-special/gnome-copied-files` (GNOME, Cinnamon, MATE, Xfce) или `text/uri-list` в KDE. Если нет ни одного из этих инструментов, Explo использует собственный буфер обмена | код форматов проверен в Windows |
| Терминал | `$TERMINAL`, иначе `x-terminal-emulator`, gnome-terminal, konsole, xfce4-terminal, kitty, alacritty, xterm | не в Linux |
| git, 7-Zip, VS Code | ищутся в `PATH` (`git`, `7zz`/`7z`/`7za`, `code`) и запускаются как процессы | не в Linux |
| Блокировка автоматизации | `FileShare.None` на `automation.lock` (рекомендательная блокировка между процессами .NET в Unix) | не в Linux |

В Linux недоступны: нативный движок MFT (только NTFS), меню оболочки Windows («More options»),
Open with…, системный диалог свойств, миниатюры оболочки в Quick Look, метки Zone.Identifier.

## Сборка и запуск

```
dotnet publish src/Explo.App/Explo.App.csproj -c Release -r linux-x64 --self-contained false -o out/linux-x64
out/linux-x64/Explo
```

Нужна среда выполнения .NET 10 (tar.gz из `scripts/package.ps1` самодостаточен и содержит её), а для Avalonia под X11 — обычные библиотеки
(libX11, libICE, libSM, fontconfig). Необязательно: `xclip` или `wl-clipboard`, `dbus-send`, `xdg-open`,
`git`, `7zz`.

`scripts/package.ps1` также создаёт `dist/Explo-<version>-linux-x64.tar.gz` (тот же результат publish с
установленным битом исполнения у `Explo`). Состояние хранится в `~/.local/share/Explo` или рядом с
исполняемым файлом, если там лежит файл `Explo.portable`.

## Что проверить на настоящей машине

См. раздел «Linux» в `checklists/manual-qa.md`.
