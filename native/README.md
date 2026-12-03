# Explo.Native

`Explo.Native.dll` — нативный движок хранилища Explo: быстрый сканер диска, плоская модель узлов и
поиск по именам. Он доступен через плоский C ABI (`Explo.Native/include/explo_native.h`), который
управляемая часть вызывает через P/Invoke. Платформа: x64, MSVC, C++20.

Движок перенесён из **WarpTree 0.3.0** (https://github.com/So2K/WarpTree), copyright (c) 2026
So2K, лицензия MIT. В каждом перенесённом файле есть заголовок с указанием происхождения. Текст
лицензии исходного проекта приведён в конце этого файла.

## Структура

```
native/
  Explo.Native/include/explo_native.h   публичный C API (версия 1.2)
  Explo.Native/src/common.h             Node (52 байта), VolScan, ParallelFor, ScanProgress
  Explo.Native/src/model.h / model.cpp  Model, BuildModel (дочерние узлы в CSR, итоги поддеревьев, сортировка по размеру, расширения)
  Explo.Native/src/scan.cpp             ScanTarget: выбирает MFT или обход
  Explo.Native/src/scan_mft.cpp         чтение сырой $MFT NTFS (только чтение, нужны права администратора)
  Explo.Native/src/scan_walk.cpp        параллельный обход через FileFullDirectoryInfo
  Explo.Native/src/live.h               что уже найдено при обходе: текущие итоги папок и самые большие файлы (новый код)
  Explo.Native/src/search.cpp           предфильтр по сигнатурам имён + параллельный поиск подстроки
  Explo.Native/src/engine.h             внутренние объявления (в исходном проекте они были в app.cpp)
  Explo.Native/src/explo_api.cpp        C ABI, перенумерация в порядке BFS, таблицы поиска
  tests/native_smoke.cpp                консольный smoke-тест
  tests/walk_bench.cpp                  замеры способов обхода (консольная программа, в Explo не входит)
  build.ps1                             собирает всё в native/build/
```

## Происхождение

| Файл Explo | Исходный файл (WarpTree 0.3.0) | Изменения |
|---|---|---|
| `src/common.h` | `src/common.h` | `namespace explo`; `WT_VERSION*` заменены на `EXPLO_ENGINE_UPSTREAM_VERSION`; новый `ScanProgress` (счётчик, callback с ограничением частоты, флаг отмены) заменяет голый `std::atomic<uint64_t>*` для прогресса; новая `UnixToFileTime`. |
| `src/model.h`, `src/model.cpp` | те же | `namespace explo`; `g_pcName` зафиксирован как `"This PC"` (раньше задавался языком интерфейса в `app.cpp`). Алгоритмы не изменены. |
| `src/scan.cpp` | `src/scan.cpp` | Принимает `ScanProgress*`; не переходит на обход, если проход по MFT был отменён. |
| `src/scan_walk.cpp` | `src/scan_walk.cpp` | Принимает `ScanProgress*`; после отмены очередь очищается; частичные результаты через `LiveTree`; счётчик недоступных папок; пропавшее устройство завершает обход ошибкой; замер фаз; не заходит в точки повторного анализа, которые стоят вместо другого места (`IsReparseTagNameSurrogate`), и в папки-заглушки слоёв контейнеров Windows. |
| `src/scan_mft.cpp` | `src/scan_mft.cpp` (вкл. `IsElevated`) | Принимает `ScanProgress*`; при отмене останавливается между блоками; переменная окружения `WT_MFT_THREADS` переименована в `EXPLO_MFT_THREADS` (читается через `getenv_s`). |
| `src/search.cpp` | `src/search.cpp` | `SearchQuery` перенесён в `engine.h`. Алгоритмы не изменены. |
| `src/engine.h` | объявления в начале `src/app.cpp` | Внутренний заголовок. |
| `src/explo_api.cpp` | `SortedFiles()` из `src/app.cpp` | В остальном новый код. `SortedFiles` сортирует по логическому размеру, затем по занятому месту, потому что API обещает порядок по размеру. В исходном проекте сортировка шла сначала по занятому месту. |

**Не перенесено:** `app.cpp` (интерфейс, настройки, локализация, интерфейс удаления), `gfx.*`, `views.*`, `slices.cpp`,
`city.*`, `ltree.*`, `demo.cpp`, `bench.cpp`, `crash.cpp`, `updater.cpp`, `res/`, `installer/`,
`release.ps1`. Компилируется, но не используется C API: `Model::Remove/Reposition/Dominant/VolumeOf/Path`,
`ExtractScan`, `ExtColor` (используется в `BuildModel`), `FormatSize/FormatCount`, `QueryRefines`.

## Как API отображается на движок

- `explo_scan` нормализует путь (`GetFullPathNameW`; `"X:"` означает корень диска), проверяет, что
  он существует и является папкой, а затем запускает `ScanTarget` с `forceWalk = (flags == EXPLO_SCAN_WALK_ONLY)`.
  AUTO использует чтение MFT, только если цель — корень NTFS-диска и процесс запущен с правами администратора.
  В остальных случаях, а также если проход по MFT не удался, используется обход. Результат проходит через `BuildModel`.
- `BuildModel` добавляет виртуальный узел "This PC" с индексом 0 и связывает дочерние узлы через `Model::kids`.
  `explo_api.cpp` заново раскладывает единственный том в порядке BFS. Просканированный корень становится узлом 0,
  а дочерние узлы каждого узла получают идущие подряд id `[first_child, first_child + child_count)`.
  Дочерние узлы сохраняют порядок сортировки WarpTree (по убыванию занятого места, затем по логическому размеру).
- `size`/`allocated` у папок — итоги по поддереву из WarpTree. `mtime` — значение исходного проекта в
  секундах unix, переведённое обратно в тики FILETIME, поэтому точность — одна секунда. Для папок `mtime` —
  самое позднее mtime в поддереве, как в WarpTree.
- `flags` отдаёт только `EXPLO_NODE_DIR`. Движок также отслеживает флаги «скрытый», «системный», «только чтение»,
  «сжатый», «разреженный» и «точка повторного анализа» (`NF_*` в `common.h`), которые может открыть будущая версия API.
- `explo_name`: имя корня — полный путь к корню (например, `C:\Data` или `C:\`).
  `explo_path` соединяет имена от корня через `\`.
- `explo_search` находит только файлы (не папки), как список файлов в WarpTree. При первом вызове он
  строит отсортированный по размеру список файлов и 64-битные сигнатуры имён, а затем использует их повторно.
  Функция потокобезопасна. Синтаксис запроса тот же, что в исходном проекте: термы через пробел, все должны
  встречаться, без учёта регистра (свёртка для латиницы, Latin-1, кириллицы и греческого). `*.ext` фильтрует
  по расширению. Пустой запрос находит все файлы.
- Ошибки: `0` — успех, положительное значение — ошибка Win32 (например, 3 — путь не найден,
  267 — не папка, 1223 — отменено через callback прогресса, 87 — недопустимые аргументы,
  8 — нехватка памяти), отрицательное — ошибка движка (-1 сканирование не удалось, -2 нет корня,
  -3 внутреннее исключение). Для неверного id `explo_name` и `explo_path` возвращают 0 и записывают
  пустую строку.
- API 1.1 добавляет `EXPLO_SCAN_MFT_ONLY` (завершается ошибкой вместо перехода на обход, чтобы тест мог
  понять, сработало ли само чтение MFT), `explo_note(ix, buf, cap)` (почему сканирование выбрало свой метод,
  например "not a drive root: walking") и `explo_last_note(buf, cap)` (то же для неудавшегося
  сканирования, отдельно для каждого потока).
- API 1.2 (`explo_api_version` возвращает 2): `explo_scan2` (число потоков, 0 — по числу потоков процессора, и callback
  частичных результатов: папки от 1/3000 найденного и до 1000 самых больших файлов на поток, впервые через 0,5 с, затем
  примерно раз в 1,5 с; после возврата из `explo_scan2` он не вызывается), `explo_denied` (сколько папок не удалось
  прочитать), `explo_timings` (куда ушло время), `explo_export` (все узлы одним вызовом вместо вызова на узел).
- Callback прогресса вызывается в рабочих потоках сканера. Частота вызовов ограничена примерно 20 в секунду,
  и два вызова никогда не пересекаются. Ненулевое возвращаемое значение отменяет сканирование.

## Сборка

```powershell
powershell -ExecutionPolicy Bypass -File native\build.ps1          # Release
powershell -ExecutionPolicy Bypass -File native\build.ps1 -Debug   # Debug
```

Скрипт находит `vcvars64.bat` (сначала по пути VS 18 Community, затем через `vswhere`) и импортирует его
окружение. Затем он собирает `native/build/Explo.Native.dll`, `.lib` и `.pdb`, а также
`native/build/native_smoke.exe`. Флаги взяты из `build.bat` WarpTree
(`/O2 /Oi /GL /Gy /W3 /EHsc /std:c++20 /utf-8 /MT /Zi`, LTCG), но без `/arch:AVX2`, поэтому DLL
работает на любом x64-процессоре. Благодаря статической CRT DLL зависит только от KERNEL32 и ADVAPI32.

## Smoke-тест

```
native\build\native_smoke.exe <folder> [walk|auto|cancel] [query]
```

Он выводит метод, число узлов, итоги по корню и пять самых больших дочерних узлов корня, а затем
выполняет поиск (по умолчанию `*.cpp`). Он также проверяет структуру CSR: каждый дочерний узел ссылается
на своего родителя, а итоги каждой папки равны сумме итогов её дочерних узлов. `cancel` проверяет, что
callback прогресса, вернувший ненулевое значение, приводит к ошибке 1223.

## Замеры обхода

```
native\build\walk_bench.exe <folder> <handle|find|rel|id|sweep|psweep> [потоки] [буфер, KB]
```

`handle` — способ движка (`FileFullDirectoryInfo`), `find` — `FindFirstFileExW` (`FindExInfoBasic`,
`FIND_FIRST_EX_LARGE_FETCH`), `rel` — открытие относительно папки-родителя, `id`, `sweep` и `psweep` — по номеру записи MFT.
Режимы `id` и `sweep` на `C:\Users` теряли папки (причина не найдена), поэтому их числам верить нельзя. Выводы — в
`PROJECT_STATUS.md`, этап 26.

## Известные ограничения

- Режим записей (Explo): когда том отказывает в сырых чтениях, а физический диск не может их заменить,
  записи берутся через `FSCTL_GET_NTFS_FILE_RECORD` на отдельных для каждого потока дескрипторах. Проверено
  с правами администратора на C: (BitLocker, Windows 11 26300): 25 s, 3,939,897 узлов, проверка
  согласованности без ошибок. Пояснение гласит "raw reads refused: MFT records through the file system".
- До режима записей путь через MFT не отличался от исходного проекта. Его запускали с правами администратора,
  только в smoke-тесте (не в приложении), на диске C: этой машины, и он завершился ошибкой
  "cannot read $MFT record: read=0 err=50": том защищён BitLocker, который блокирует сырые чтения, поэтому
  AUTO перешёл на обход (3,935,466 узлов за 288 s, итоги в пределах 0.4 % от занятого места тома). Успешной
  работы на незашифрованном томе NTFS пока не наблюдалось. Возможный путь для зашифрованных томов —
  `FSCTL_ENUM_USN_DATA`.
- Обход не заходит в папки с меткой `IO_REPARSE_TAG_WCI` и `WCI_1` (слои Windows Sandbox и контейнеров в
  `C:\ProgramData\Microsoft\Windows\Containers\Layers`), чтение MFT их считает. Это файлы самой Windows ещё раз, а ядро
  Windows 11 26300 держит после листинга каждой такой папки открытый дескриптор до перезагрузки.
- id узлов при обходе используют 27-битный локальный индекс для каждого потока, как в исходном проекте.
  Один рабочий поток может хранить около 134 M записей.
- Имена длиннее 65535 символов обрезаются (`uint16_t nameLen`), как в исходном проекте.

## Лицензия WarpTree

```
MIT License

Copyright (c) 2026 So2K

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```
