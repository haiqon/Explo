# Explo на macOS

## Скачать и запустить

1. На странице [Releases](https://github.com/haiqon/Explo/releases) скачайте:
   - `Explo-<версия>-macos-arm64.zip` для Mac с Apple Silicon (M1–M4);
   - `Explo-<версия>-macos-x64.zip` для Mac на Intel.

   Сборку с последнего коммита можно взять в GitHub Actions: workflow **macOS**, раздел Artifacts.
2. Распакуйте архив и перетащите `Explo.app` в «Программы».
3. Первый запуск. Приложение подписано без сертификата Apple (ad hoc) и не нотаризовано, поэтому macOS его
   остановит. Откройте Системные настройки → Конфиденциальность и безопасность и нажмите «Всё равно открыть»
   рядом с сообщением про Explo. Либо выполните в Терминале:
   ```
   xattr -dr com.apple.quarantine /Applications/Explo.app
   ```
4. При первом удалении в Корзину macOS спросит, можно ли Explo управлять Finder. Explo удаляет через Finder,
   чтобы в Корзине работало «Вернуть».

Требуется macOS 13 Ventura или новее. Среда .NET встроена в приложение.

## Как устроено

- `src/Explo.Platform.Mac`:
  - открытие файлов через `open`;
  - показ в Finder через `open -R`;
  - окно «Свойства» через Finder (`osascript`);
  - Корзина через Finder, с возможностью «Вернуть» и отменой в Explo;
  - настройка «Уменьшить движение» через `defaults`.
- Cmd работает там же, где Ctrl в Windows: Cmd+C, Cmd+K, Cmd+щелчок и так далее.
- Сканирование идёт управляемым обходом. Быстрый движок NTFS есть только в Windows.
- Системного буфера обмена для файлов пока нет: копирование и вставка работают внутри Explo. Контекстного меню
  Finder тоже нет.

## Сборка

Собирать нужно на Mac: `iconutil`, `codesign` и `ditto` есть только в macOS.

```
bash scripts/make-macos-app.sh osx-arm64          # или osx-x64
bash scripts/make-macos-app.sh osx-arm64 "Developer ID Application: …"   # своим сертификатом
```

Результат — `dist/Explo-<версия>-macos-<arch>.zip` с `Explo.app` внутри. GitHub Actions
(`.github/workflows/macos.yml`) при каждом пуше в `main` делает три вещи на настоящих Mac (Apple Silicon и Intel):
- собирает решение и прогоняет тесты;
- собирает и подписывает `.app`;
- запускает его без окна (`--shot`) на самом репозитории и сохраняет снимки.

При публикации релиза архивы прикладываются к нему.

## Что проверено

- Сборка `.app`, подпись и запуск без окна на раннерах GitHub macOS: результат в workflow macOS.
- Окно Explo на Mac мышью и клавиатурой никто не проверял: в этой сессии Mac не было.
