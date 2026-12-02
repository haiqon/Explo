# Development stages

Each stage is done when it builds with no warnings, its tests pass, the UI was checked with
`Explo --shot`, and `PROJECT_STATUS.md`, `CHANGELOG.md`, `docs/ARCHITECTURE.md` and `CREDITS.md` say
what changed. Destructive tests run only in temporary folders.

## 01 First running application: done

- [x] Avalonia + Skia surface, Stage frame loop, headless `--shot`
- [x] Native engine (WarpTree) behind the C ABI; managed walk fallback; parity test
- [x] Map, search, info panel, previews, Settings → General / About & Credits

## 02 File operations + Shell: done

- [x] Copy, cut, paste, move, rename, duplicate, new folder, new text file
- [x] Recycle Bin (Windows, with restore) and freedesktop trash; permanent delete behind a confirmation
- [x] Open, Open with, Windows Properties, in-app Properties
- [x] Native Shell context menu ("More options (Windows)…"), delete and rename verbs run by Explo
- [x] Drag and drop in, out and within the map
- [x] Multiple selection: Ctrl, Shift, box, Ctrl+A
- [x] Clipboard compatible with Explorer (CF_HDROP + Preferred DropEffect)
- [x] Background queue, progress panel, cancel, conflict and error dialogs, Skip all
- [x] Undo of reversible steps (never destroys: undoing a copy trashes it)
- [x] Index updated in place after each operation; ids, selection and camera kept
- [x] Tests in temporary folders (16), screenshots of menu and dialogs
- [ ] Manual QA on the real window: `manual-qa.md`

## 03 Live change watching: done

- [x] `IChangeWatcher` / `IChangeWatcherFactory` in shared code; file system events everywhere
- [x] USN journal on NTFS without elevation (folder handle + unprivileged read), measured and tested
- [x] Batching (150 ms quiet / 500 ms longest wait), overflow → one rescan
- [x] Renames and moves keep node ids (journal file ids; delete+create folding for file system events)
- [x] Changes during a scan are kept and applied when the index lands
- [x] Folder re-reads spread over frames (4 ms budget), camera and selection preserved
- [x] Settings switch and status in the header pill
- [x] End-to-end test: external rename, move, folder rename, create, delete behind a running Stage

## 04 WarpTree visualization modes: done

- [x] Algorithms ported into Explo.Visualization: cushion treemap, circle packing, slices, L-tree, city
- [x] Classic, Tiles, Bubbles, Sunburst, Flame graph, Tree, City drawn with Skia in Explo's palette
- [x] Shared index, selection, hover, search filter, cut marks, drop target, focus folder, live updates
- [x] Glass view switcher (WarpTree's icons), keys 1 to 8, mode saved in the workspace
- [x] Layout invariant tests per algorithm; click, double-click and live-update tests on a Stage
- [x] Screenshots of every view at 100 % and 150 %
- [ ] Hand check of orbit/pan feel in the city and the zoom transitions on a live display

## 05 Tabs and Split View: done

- [x] Per-tab state (`Pane`): root, index, watcher, selection, search, camera, view
- [x] Background results go to the tab that started them; closed tabs drop theirs
- [x] Tab strip: new, duplicate, close, cycle, drag to reorder, scanning indicator, view icon per tab
- [x] Split view with a draggable divider; input to the side last used; open a folder on the other side
- [x] File operations update every tab whose root they touch; hidden tabs stay live
- [x] Saved and restored with the workspace
- [x] Tests: per-tab state, duplicate, split input and live updates, reorder, save/restore
- [ ] Hand check of dragging files between the two sides with the real mouse

## 06 Universal Quick Look: done

- [x] Providers: image, text/code, zip-family archives, hex with signature, Windows thumbnail handlers
- [x] Overlay: spring from the item, zoom/pan, scrolling, previous/next with the selection following
- [x] Folder summary; actions Open / Open with / Show in folder / Go there; menu item and Space
- [x] Tests: each provider on real files, Windows thumbnail of a PNG, keyboard on a Stage
- [x] Checked by hand on this machine: a video frame comes from the Windows handler; PDF has no
      thumbnail handler installed here, so it falls back to bytes + "PDF document"
- [ ] PDF pages and media playback without a Windows handler (needs PDFium / mpv as separate components)

## 07 Archive Manager: done

- [x] Formats: zip / tar / tar.gz / gz by .NET; 7z, rar, iso, cab… through an installed 7-Zip process
- [x] Archive tab: listing as an index (implied folders, sizes), every view, read-only with messages
- [x] Open / Open with / Quick Look / Copy from inside an archive through a temporary cache; nested archives
- [x] Extract here, Extract to "name", Extract to… (selection or all), Compress to zip, Test archive
- [x] Queue: progress, cancel, conflicts, Undo; staging folder; zip-slip and link refusal
- [x] Zone.Identifier copied onto extracted files (Windows)
- [x] Tests: formats, unsafe names, index, extract (conflict, picked entries, named folder), zip slip,
      compress round trip, test good/damaged, tar.gz, cache and nested archives, 7-Zip backend with
      a password-protected archive, zone mark, read-only tab
- [ ] Password prompt; writing into archives; drag out of an archive tab
- [ ] Hand check with the real mouse: double-click an archive, extract by menu, Open with from inside

## 08 Advanced Search: done

- [x] Query language ported from UltraExplorer (phrases, patterns, OR, NOT, ext/file/folder/path/wfn)
- [x] Index filters: size (comparisons, ranges, names), type, depth, regex; values that don't parse are shown
- [x] On-disk filters for the remaining candidates: dm:/dc: (named spans, last N units, dates, ranges), content:
- [x] Ranking ported from UltraExplorer's SearchRanking; sort:size|name|date
- [x] Results panel: chips, highlights, folder, size, keyboard, wheel, progress; recent searches; syntax help
- [x] "Search in this folder"
- [x] Tests: language, index filters, bad values, size/date parsing, dates and contents on disk (block
      boundary, UTF-16, binary skip), ranking and highlights, panel keys on a Stage
- [ ] Machine-wide search (an index of every drive, or Everything as an optional backend)

## 09 Duplicate Finder: done

- [x] Engine: size groups from the index, SHA-256 of head + tail, SHA-256 of the whole file; progress, cancel
- [x] Never downloads online-only cloud files; hard links counted once (Windows file IDs)
- [x] Card: groups by wasted space, marks, keep oldest / newest / shortest path, min size, reveal on the map
- [x] Recycle Bin through the queue with Undo; never every copy of a group; changed files left alone
- [x] Tests: identical vs equal-edges-different-middle, empty files, min size, hard links, cancel, the
      card's trash flow on a Stage (refusal, keep-one, changed file, Undo)
- [ ] Hash cache between runs; replace copies with hard links

## 10 Smart Cleanup: done

- [x] Rules: project-aware build output (node_modules, bin/obj, target, Gradle, web caches, .vs), Python
      caches, OS junk, Office locks, old temp files and dumps, old logs, old installers in Downloads,
      large files untouched for a year, empty folders; .git and system folders never offered
- [x] Card: categories with safety tags and sizes, the picked category's items (reveal on click)
- [x] Recycle Bin through the queue with Undo; confirmation for rebuildable and review categories
- [x] Tests: every rule on a temp tree (including what must not match), the card's trash and Undo,
      the confirmation for node_modules
- [ ] Browser and app caches outside the open folder (per-app locations)

## 11 Disk Timeline: done

- [x] Snapshots after scans (hourly limit), by hand, retention (first kept), per-root store
- [x] Diff naming the folder that changed, not every ancestor; no false "gone" for folders under the threshold
- [x] Card: chart, compared span, change list with bars, reveal on click; setting to turn it off
- [x] Tests: hourly limit, manual snapshots, diff, retention, scan → snapshot → card on a Stage
- [x] The test run uses its own state folder (module initializer)

## 12 Spatial Workspaces: done

- [x] Named workspaces: tabs (root, view, selection, camera), split; automatic workspace before switching
- [x] Places with camera: fly back in the tab that has the root, or open one
- [x] Marks: colour and note by path, on map cards and in the info panel, following Explo's renames/moves and Undo
- [x] Spaces card (Ctrl+B) with the three lists; "Mark…" and "Pin to places" in the menu
- [x] Restored tabs keep their camera (was a known gap)
- [x] Tests: store round trip and mark moves, workspace reopen with split and camera, places in and across
      tabs, marks through rename and Undo, camera across a restart
- [ ] Marks in the other views; the shelf

## 13 Developer Workspace: done

- [x] git found on PATH or in Program Files, run as a process with optional locks off; porcelain v2 parser
      (ordinary, renamed, unmerged, untracked; branch, upstream, ahead/behind; non-ASCII paths)
- [x] Repositories found from the index (.git folders and files) and the folder around the root, max 50
- [x] Map dots for changed items, folder rings rolled up to the repository; deleted files on their folder
- [x] Info panel: branch, ahead/behind or "no upstream", the item's change or "changes inside (n)"
- [x] Refresh after watcher changes (debounced), on the card's Refresh and F5; new .git starts a search
- [x] Repositories card: branch, change summary, project kinds; Go, Terminal, VS Code
- [x] "Open terminal here" and "Open in VS Code" (only when installed) in the menus
- [x] Tests: parser, a real repository (modified, deleted, untracked non-ASCII, not-a-repo), map badges
      following an edit and a commit on a Stage
- [ ] Not tested by hand: the terminal and VS Code actually opening from a click (process start only
      checked by reading the code; no automated check launches them)

## 14 Command Palette: done

- [x] Ctrl+K and Ctrl+Shift+P open it over the map; typed text goes to it, not to the search box
- [x] Every menu and keyboard command, with shortcut and a greyed state when it does not apply
- [x] Go-to entries: other tabs, workspaces, places, repositories, recent searches, an existing path
- [x] Fuzzy matching with word-start and run bonuses, multi-word, keywords, highlighted letters
- [x] Recent commands first (kept in the workspace state), ranked higher while typing
- [x] Keys (↑ ↓ PgUp PgDn Enter Esc Backspace Ctrl+Backspace), hover, click, click outside closes
- [x] Tests: matcher ranking, open/filter/run by keys, recent order, Escape, keywords, views, paths
- [ ] Not tested by hand: the palette with a real keyboard and mouse in the window

## 15 Automation System: done

- [x] Rule model and store (rules.json; unreadable file kept aside, never overwritten)
- [x] Planner: search-language conditions (index terms and on-disk dates/contents), subfolders, skips
      .git/system folders and reparse points, never re-reads its own destination, at most 20,000 files
- [x] Destination tokens ({type} {ext} {yyyy} {MM} {dd} {date:…} {parent}) and rename tokens ({name}
      {ext} {n} {n:000} {date:…} {parent} {type}); checks with readable messages
- [x] Nothing overwritten: taken destinations and shared names are left alone and listed as such
- [x] Card: rule list, editor (input dialogs, folder picker, this tab's folder), live preview, Run now,
      Duplicate, Delete (confirmed); trash runs confirmed
- [x] Runs through the operation queue (one op per destination folder or rename): progress and Undo
- [x] Rules that run by themselves: watcher per folder, debounce, files must be settled and unlocked;
      one process only (exclusive automation.lock);
      never for trash rules
- [x] Palette: "Automation…" and "Run rule: …"; menus: "Automation…", "New rule for this folder…"
- [x] Tests: planning by type/date with skips, own destination excluded, rename counters and clashes,
      checks, store round trip and unreadable file, run + Undo + confirmed trash on a Stage, a rule
      running by itself and stopping when switched off
- [ ] Not tested by hand: editing a rule through the dialogs and the folder picker in the window

## 16 Linux compatibility: done as far as this machine allows

- [x] `Explo.Platform.Linux`: shell (xdg-open, FileManager1.ShowItems over dbus-send, fallback), file
      clipboard (wl-clipboard / xclip; gnome-copied-files or uri-list), registered behind IsLinux()
- [x] Walk skips pseudo filesystems from /proc/self/mountinfo (octal escapes handled)
- [x] SameVolume from the mount table on Linux (moves across mounts copy then delete; trash refuses them)
- [x] Path comparisons in new code follow the platform (case-sensitive on Linux)
- [x] Trash named by platform in every message and command
- [x] `dotnet publish -r linux-x64` builds; the Windows native DLL is left out of it
- [x] Tests (on Windows): mountinfo parsing, mount lookup, file URIs, clipboard formats
- [ ] Run on Linux: not possible here (no Linux machine, VM, WSL or Docker); see manual-qa.md "Linux"

## 17 Performance optimization: done

- [x] `Explo --bench` (Release): scan, every view settled and flying, `--nodraw` for Explo's own work,
      KB per frame, collections, search latency, memory
- [x] Baseline on 1.04 M items; hot spots: per-item SKPaint/SKShader/SKPath, boxed child enumerators,
      extension substrings, tree layout lists and closures, City buffer copies and box-comparing sort
- [x] Fixed each; results in docs/PERFORMANCE.md (before/after tables)
- [x] Pixel comparison with the previous build (map identical; other views within rounding, see doc)
- [x] PerformanceTests: every view under 400 KB per settled frame (fails on the previous build)
- [ ] City spatial grid, cached tree layout: measured, not done (docs/PERFORMANCE.md "Not done")

## 18 Release QA: done

- [x] Suite stable in Debug and Release; measurement tests run alone (`[Collection("measurements")]`)
- [x] Real window start and close with a scratch state folder; shots at small size and 2x
- [x] Attribution audit (CREDITS rows for every file naming an upstream origin)
- [x] License texts of every shipped library in `licenses/third-party/runtime/`, THIRD-PARTY-NOTICES
- [x] docs/QA_REPORT.md second part: results, fixes, what could not be tested here

## 19 Installer and portable builds: done

- [x] App icon from `icons/` (`Explo --icon assets\explo.ico icons`), on the exe, the window, the setup,
      the header and About
- [x] `scripts/package.ps1`: single-file publish, setup, portable zip, Linux tar.gz
- [x] Setup ported from Chop (`installer/Explo.Setup`): per-user, shortcuts, uninstall entry, silent mode
- [x] Install manifest; upgrade removes dropped files and renames files in use; zip-slip refused
- [x] `Explo --uninstall`: only recorded files, own shortcuts and own entry; user files and settings stay
- [x] Portable mode (`Explo.portable` → `Data` beside the exe)
- [x] Checked in temporary folders: silent install, reinstall over a running copy, uninstall, portable start
- [x] Self-contained by default (`-FrameworkDependent` for the small variant); .NET runtime license and
      notices shipped; checked with every .NET lookup pointed at an empty folder (no installed .NET loaded)
- [ ] Smaller setup (trimming; the setup reusing Explo's runtime)
- [ ] Code signing; automatic updates
- [ ] Install with shortcuts/registry and uninstall from Settings → Apps by hand (manual-qa.md)

## 20 Delete animation (shredder): done

- [x] See `checklists/SHRED_EFFECT_CHECKLIST.md` (27 tasks) and `docs/SHRED_EFFECT_*.md`
- [ ] Hands-on check in the real window

## Next



- [ ] Quick Look backends (PDF, media)
- [ ] Release pipeline (CI version stamping, signing, license bundle check)
- [ ] Linux backend (shell, clipboard, scanner)
