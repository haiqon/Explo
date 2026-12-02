# Explo

Пространственный проводник нового поколения и платформа анализа дискового пространства.

Explo показывает папку или диск как один масштабируемый холст. Каждая папка — карточка, внутри которой
лежит её содержимое, а размер карточки зависит от того, сколько места оно занимает. Можно «влетать» в
папки, мгновенно искать по именам и видеть, что заполняет диск, — всё в плавном стеклянном интерфейсе
с пружинной анимацией.

![Карта Explo](screenshots/readme-map.png)

> **Статус: альфа (0.2.0-alpha).** На Windows работают восемь видов одного живого индекса, операции с
> файлами с отменой, вкладки и разделённый экран, быстрый просмотр, архивы, поиск, дубликаты, очистка,
> история размеров, рабочие пространства, статус git, палитра команд, правила автоматизации и анимация
> удаления «шредер». Интерфейс переведён на 22 языка. Есть сборки для macOS (Apple Silicon и Intel): они
> собираются и проходят все тесты на Mac в GitHub Actions, но окно на настоящем Mac ещё не проверялось.
> Сборка для Linux есть, но на Linux ещё не запускалась.
> Подробнее: [PROJECT_STATUS.md](PROJECT_STATUS.md).

## Скриншоты

| | |
|---|---|
| ![Поиск](screenshots/readme-search.png) | ![Палитра команд](screenshots/readme-palette.png) |
| Поиск с фильтром `size:>100mb` | Палитра команд |
| ![Плитки](screenshots/readme-tiles.png) | ![Классический вид](screenshots/readme-classic.png) |
| Плитки | Классический вид: список и карта |
| ![Солнце](screenshots/readme-sunburst.png) | ![Пузыри](screenshots/readme-bubbles.png) |
| Солнечные лучи (sunburst) | Пузыри: круги — папки, точки — файлы |
| ![Город](screenshots/readme-city.png) | ![Шредер](screenshots/23-shred.png) |
| 3D-город с подписанными районами | Анимация удаления «шредер» |
| ![Дерево](screenshots/readme-ltree.png) | |
| Дерево: граф связей — папки и крупные файлы как узлы, узлы можно таскать | |

Снимки сделаны `Explo --shot` на демонстрационной папке (22 ГБ разреженных файлов).

## Установка

Готовые сборки — на странице [Releases](https://github.com/haiqon/Explo/releases).

Windows: запустите `Explo-<версия>-win-x64-setup.exe` (ставится для текущего пользователя) или распакуйте
portable-архив в любую папку. При запуске Explo просит права администратора, чтобы быстрый движок NTFS читал
диски целиком; это выключается в Settings → General → Run as administrator. macOS: распакуйте
`Explo-<версия>-macos-arm64.zip` (Apple Silicon) или `-macos-x64.zip` (Intel) и перенесите Explo.app в
«Программы»; первый запуск — docs/MACOS.md. Linux: распакуйте tar.gz и запустите `./Explo`. Пакеты содержат собственную среду .NET, больше ничего устанавливать не нужно.
Собрать пакеты: `powershell -File scripts\package.ps1`, подробнее в docs/INSTALL.md.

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

Отрисовка без окна для документации и тестов:
`Explo --shot out.png --root <папка> [--size 1600x1000] [--about] [--search текст] [--select имя]`.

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
