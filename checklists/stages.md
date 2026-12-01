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

## Next

- [ ] Quick Look backends (PDF, media, archives)
- [ ] Release pipeline (installer, license bundle check, CI version stamping)
- [ ] Linux backend (shell, clipboard, scanner)
