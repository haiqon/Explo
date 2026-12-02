# Explo

Пространственный проводник нового поколения и платформа анализа дискового пространства.

Explo показывает папку или диск как один масштабируемый холст. Каждая папка — карточка, внутри которой
лежит её содержимое, а размер карточки зависит от того, сколько места оно занимает. Можно «влетать» в
папки, мгновенно искать по именам и видеть, что заполняет диск, — всё в плавном стеклянном интерфейсе
с пружинной анимацией.

![Карта Explo](screenshots/readme-map.png)

> **Статус: альфа (0.2.2-alpha).** На Windows работают восемь видов одного живого индекса, операции с
> файлами с отменой, вкладки и разделённый экран, быстрый просмотр, архивы, поиск, дубликаты, очистка,
> история размеров, рабочие пространства, статус git, палитра команд, правила автоматизации и анимация
> удаления «шредер». Интерфейс переведён на 22 языка. С версии 0.2.2 Explo на Windows обновляется сам.
> Есть сборки для macOS (Apple Silicon и Intel): они собираются и проходят все тесты на Mac в GitHub
> Actions, но окно на настоящем Mac ещё не проверялось. Сборка для Linux есть, но на Linux ещё не
> запускалась.
> Подробнее: [PROJECT_STATUS.md](PROJECT_STATUS.md).

## Файлы

Вкладка «Файлы» — замена Проводника Windows: панель навигации, вкладки и окна, адресная строка, виды
«Подробности», «Список» и «Миниатюры», предпросмотр, Корзина, быстрый просмотр фото, поиск по
подпапкам, буфер обмена и перетаскивание вместе с Проводником, системные меню. Кнопка «Карта диска»
открывает карту той же папки, а на карте «Показать в Файлах» возвращает к элементу.

| | |
|---|---|
| ![Подробности](screenshots/readme-files-details.png) | ![Миниатюры](screenshots/readme-files-thumbnails.png) |
| «Подробности» с предпросмотром | «Миниатюры» с предпросмотром |
| ![Быстрый просмотр](screenshots/readme-files-quicklook.png) | ![Поиск](screenshots/readme-files-search.png) |
| Быстрый просмотр (Space, ← →) | Поиск в папке и подпапках |

Клавиши как в Проводнике: Alt+← / → / ↑, Backspace, Ctrl+L (адрес), Ctrl+E или Ctrl+F (поиск), F2, F5,
Delete / Shift+Delete, Ctrl+C / X / V / A, Ctrl+Shift+N (новая папка), Ctrl+T / W (вкладки), Ctrl+N (окно),
Alt+Enter (свойства), Alt+P (предпросмотр), Space (быстрый просмотр), набор букв — переход к имени.

Перетаскивание из Проводника в Explo работает, когда Explo запущен без прав администратора (Settings →
General → Run as administrator): Windows не пускает перетаскивание в окно с повышенными правами.

## Скриншоты

| | |
|---|---|
| ![Поиск](screenshots/readme-search.png) | ![Палитра команд](screenshots/readme-palette.png) |
| Поиск с фильтром `size:>100mb` | Палитра команд |
| ![Плитки](screenshots/readme-tiles.png) | ![Классический вид](screenshots/readme-classic.png) |
| Плитки | Классический вид: список и карта |
| ![Солнце](screenshots/readme-sunburst.png) | ![Пузыри](screenshots/readme-bubbles.png) |
| Солнечные лучи (sunburst) | Пузыри: круги — папки, точки — файлы |
| ![Город](screenshots/readme-city.png) | ![Шредер](screenshots/readme-shred.png) |
| 3D-город с подписанными районами | Анимация удаления «шредер» |
| ![Дерево](screenshots/readme-ltree.png) | ![О программе](screenshots/readme-about.png) |
| Дерево: граф связей — папки и крупные файлы как узлы, узлы можно таскать | «О программе»: версия, проверка обновлений, авторы исходных проектов |

Снимки версии 0.2.2 сделаны `Explo --shot` на демонстрационной папке (22 ГБ разреженных файлов).

## Установка

Последняя версия — [0.2.2-alpha](https://github.com/haiqon/Explo/releases/tag/v0.2.2-alpha), все версии — на
странице [Releases](https://github.com/haiqon/Explo/releases).

| Система | Файл | Как установить |
|---|---|---|
| Windows 10/11 x64 | [`Explo-0.2.2-alpha-win-x64-setup.exe`](https://github.com/haiqon/Explo/releases/download/v0.2.2-alpha/Explo-0.2.2-alpha-win-x64-setup.exe) | Запустите; ставится для текущего пользователя, удаляется через «Параметры → Приложения» |
| Windows без установки | [`Explo-0.2.2-alpha-win-x64-portable.zip`](https://github.com/haiqon/Explo/releases/download/v0.2.2-alpha/Explo-0.2.2-alpha-win-x64-portable.zip) | Распакуйте в любую папку и запустите `Explo.exe`; настройки хранятся в папке `Data` рядом |
| macOS, Apple Silicon (M1–M4) | [`Explo-0.2.2-alpha-macos-arm64.zip`](https://github.com/haiqon/Explo/releases/download/v0.2.2-alpha/Explo-0.2.2-alpha-macos-arm64.zip) | Распакуйте и перенесите `Explo.app` в «Программы»; первый запуск — [docs/MACOS.md](docs/MACOS.md) |
| macOS, Intel | [`Explo-0.2.2-alpha-macos-x64.zip`](https://github.com/haiqon/Explo/releases/download/v0.2.2-alpha/Explo-0.2.2-alpha-macos-x64.zip) | Так же |
| Linux x64 | [`Explo-0.2.2-alpha-linux-x64.tar.gz`](https://github.com/haiqon/Explo/releases/download/v0.2.2-alpha/Explo-0.2.2-alpha-linux-x64.tar.gz) | Распакуйте и запустите `./Explo` |

Контрольные суммы всех файлов — в [`SHA256SUMS.txt`](https://github.com/haiqon/Explo/releases/download/v0.2.2-alpha/SHA256SUMS.txt). Пакеты содержат собственную
среду .NET, больше ничего устанавливать не нужно. Файлы не подписаны сертификатом разработчика: Windows
SmartScreen может предупредить при первом запуске («Подробнее» → «Выполнить в любом случае»).

На Windows при запуске Explo просит права администратора, чтобы быстрый движок NTFS читал диски целиком; это
выключается в Settings → General → Run as administrator.

Собрать пакеты самому: `powershell -File scripts\package.ps1`, подробнее в [docs/INSTALL.md](docs/INSTALL.md).

### Обновления

С версии 0.2.2 Explo на Windows обновляется сам, скачивать новые файлы вручную больше не нужно:

- раз в день Explo проверяет, нет ли на GitHub новой версии, и показывает уведомление с кнопкой **Update**;
- по кнопке скачивает файл для своей копии, сверяет его SHA-256 с `SHA256SUMS.txt` релиза и ставит:
  установленная копия — тихим запуском нового установщика, портативная — распаковкой поверх себя (папка
  `Data` сохраняется);
- Explo закрывается и сразу открывается новая версия.

Проверить вручную: Settings → About → «Check for updates» или палитра команд (`Ctrl+K`). Выключить
автоматическую проверку: Settings → General → Check for updates. О вас ничего не отправляется. На macOS и в
Linux Explo пока только сообщает о новой версии и открывает её страницу. Подробнее — docs/INSTALL.md,
раздел «Обновления».

Версии до 0.2.2 обновляться не умеют: их нужно один раз заменить на 0.2.2 вручную.

## Языки

Интерфейс переведён на 22 языка: English, русский, українська, беларуская, қазақ тілі, Deutsch, français,
español, português (Brasil), italiano, Nederlands, polski, čeština, svenska, suomi, Türkçe, 日本語, 简体中文,
繁體中文, 한국어, Tiếng Việt, Bahasa Indonesia. Язык меняется в Settings → General → Language («Системный»
берёт язык системы), сразу и без перезапуска. Переводы сделаны машинно, исправления приветствуются.
Подробнее: [docs/LOCALIZATION.md](docs/LOCALIZATION.md).

| | |
|---|---|
| ![Настройки на русском](screenshots/readme-lang-ru.png) | ![Классический вид на японском](screenshots/readme-lang-ja.png) |

## Платформы

В первую очередь Windows 11 x64. Интерфейс, отрисовка, поиск и аналитика кроссплатформенные
(Avalonia + SkiaSharp + .NET 10). Сборка для macOS (Apple Silicon и Intel) собирается и проверяется на Mac в
GitHub Actions (docs/MACOS.md). Сборка для Linux есть, но на Linux ещё не запускалась (docs/LINUX.md).
Самообновление пока работает только на Windows.
Функции, специфичные для Windows, находятся в `Explo.Platform.Windows`.

## Сборка и запуск

Нужно: .NET 10 SDK. Для нативного движка хранилища — Visual Studio с инструментами C++ (необязательно:
без него Explo использует свой управляемый сканер).

```powershell
powershell -File scripts\build.ps1
dotnet run --project src\Explo.App -- C:\path\to\folder
```

| Действие | Как |
|---|---|
| Масштаб / перемещение | колесо мыши у курсора / перетаскивание (левой, правой или средней кнопкой) |
| Выбрать / влететь или открыть | щелчок / двойной щелчок |
| Показать выбранное, показать всё, на уровень вверх | `F`, `Home`, `Backspace` |
| Поиск | `/` или `Ctrl+F`, затем ввод (`*.ext` — фильтр по расширению) |
| Открыть папку, пересканировать | `Ctrl+O`, `F5` |
| Удалить в Корзину / удалить навсегда | `Delete` / `Shift+Delete` |
| Палитра команд | `Ctrl+K` |
| Настройки, «О программе» | `Ctrl+,`, `F1` |
| Виды: карта, классический, плитки, пузыри, солнце, flame, дерево, город | `1` … `8` |
| Быстрый просмотр | пробел |

Отрисовка без окна для документации и тестов:
`Explo --shot out.png --root <папка> [--size 1600x1000] [--view bubbles|city|…] [--lang ru] [--about] [--search текст] [--select имя]`.

Обновление из консоли: `Explo --update` (найти, скачать, проверить и установить), `--check` (только
проверить), `--no-start` (не запускать новую версию после установки).

## Происхождение

Explo использует код трёх проектов под лицензией MIT: Chop (whostea), WarpTree (So2K) и
UltraExplorer (So2K и участники). Explo — независимый проект, их авторы его не одобряли.
См. [CREDITS.md](CREDITS.md), [AUTHORS.md](AUTHORS.md), [CONTRIBUTORS.md](CONTRIBUTORS.md)
и «Настройки → About» в программе.

## Структура репозитория

| Папка | Содержимое |
|---|---|
| `src/` | Проекты .NET (см. [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)) |
| `native/` | Движок хранилища на C++ (`Explo.Native.dll`) |
| `tests/` | Тесты xUnit |
| `docs/` | Архитектура, аудит исходников, установка, производительность, анимация удаления |
| `screenshots/` | Снимки, сделанные `Explo --shot` |
| `scripts/` | Скрипты сборки и упаковки |
| `installer/` | Установщик (Explo.Setup) |
| `assets/` | Иконка программы |
| `checklists/` | Этапы разработки и ручная проверка |
| `licenses/` | Тексты лицензий исходных проектов и сторонних библиотек |
| `prototypes/`, `benchmarks/` | Зарезервированы, пока пустые |

## Лицензия

MIT. См. [LICENSE](LICENSE) и [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
