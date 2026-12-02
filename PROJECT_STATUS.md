# Project status

Updated: 2026-12-02. Version 0.1.0-alpha. Phase: **20, Delete animation** (19 installer and portable builds done).

## Decisions

- UI host: **Avalonia 11 + SkiaSharp + .NET 10**, Chop's custom rendering architecture. No WPF.
  See `docs/ARCHITECTURE.md`.
- Windows-specific code only in `Explo.Platform.Windows`; WarpTree's engine stays native C++.

## Working now (verified)

- `Explo.sln`: 16 .NET projects plus tests; builds with 0 warnings and 0 errors.
- `native/Explo.Native.dll`: WarpTree's scanner, model and search behind a C ABI. Walk results match
  PowerShell file counts and byte totals exactly.
- `Explo.exe`: opens a folder, indexes it (native engine on Windows, managed walk elsewhere) and shows
  it as a zoomable nested treemap.
  - Spring-eased zoom at the cursor, pan with inertia, fly-to on double-click.
  - Glass header, dock and info panel.
  - Breakdown by file type, image and text preview, name and `*.ext` search with highlighted hits.
  - Settings → General (preferences) and Settings → About (version, build, commit, upstream project
    cards, contributors, libraries, licenses, copyright notices).
  - Workspace saved on exit.
- `Explo --shot`: renders the real UI headless; the screenshots in `screenshots/` come from it.
- File operations (stage 02): copy, cut, paste, move, rename, duplicate, new folder / text file,
  Recycle Bin and permanent delete (confirmed), Open / Open with / Properties (in-app and Windows),
  Explorer-compatible clipboard, drag and drop, multiple selection, background queue with progress,
  cancel, conflict and error dialogs, Undo. Tested in temporary folders, including a real Recycle Bin
  round trip; menu, dialogs and the result of a duplicate checked by headless screenshots.
- Live change watching (stage 03): USN journal without elevation (verified non-elevated), file system
  events as the fallback; renames and moves keep ids, the selection follows or falls back to its
  folder, the camera stays. Verified end to end by a test that changes files behind a running Stage.
- Visualization modes (stage 04): Map plus WarpTree's Classic, Tiles, Bubbles, Sunburst, Flame graph,
  Tree and City, switched from the header or with keys 1 to 8. One index, one selection, one search
  filter and one focus folder for all of them; each follows live changes. Algorithms are ports of
  WarpTree's (squarified cushion treemap, front-chain circle packing, slices, L-tree, city camera and
  picking); drawing is Skia on the CPU (the city as back-to-front triangles, up to 30,000 boxes).
- Tabs and split view (stage 05): every tab its own root, index, watcher, selection, search, camera
  and view; split view with a divider; tabs saved and restored. Hidden tabs stay live.
- Quick Look (stage 06): Space previews images, text and code, zip-family archives, raw bytes, folders,
  and (Windows) anything with a thumbnail handler; ← → walk the folder.
- Archive manager (stage 07): archives open as read-only tabs in every view; extract (here, to a named
  folder, picked entries to a chosen folder), compress to zip and test on the operation queue, with
  Undo; zip/tar/gz by .NET, other formats through an installed 7-Zip process; zip-slip and link
  protection; Zone.Identifier carried onto extracted files on Windows.
- Advanced search (stage 08): query language with index filters (name, path, size, type, depth, regex)
  and on-disk filters (dates, contents), ranking, results panel with keyboard, recent searches.
- Duplicate finder (stage 09): size → edge hash → full SHA-256; hard links and cloud placeholders
  handled; marked copies go to the Recycle Bin with Undo; at least one copy always kept.
- Smart cleanup (stage 10): rule-based categories (safe / rebuildable / review) from the index plus
  dates for the few that need them; Recycle Bin with Undo; confirmation for rebuildable items.
- Disk timeline (stage 11): size snapshots per root (hourly after scans, or by hand), chart, and a
  folder-by-folder comparison of any earlier moment with now.
- Spaces (stage 12): named workspaces of tabs with cameras and split, places with cameras, marks
  (colour + note by path) on the map and in the info panel.
- Developer workspace (stage 13): git status of every repository under the root through an installed
  git process; dots and rings on the map, branch and ahead/behind in the info panel, refreshed after
  changes on disk; Repositories card with project kinds, terminal and VS Code.
- Command palette (stage 14): Ctrl+K / Ctrl+Shift+P, all commands plus tabs, workspaces, places,
  repositories, recent searches and paths; fuzzy ranking with recent commands first.
- Automation (stage 15): rules (folder + search-language condition + move/copy/rename/recycle with
  tokens), previewed, run through the queue with Undo, or by themselves when files arrive.
- Linux (stage 16): `Explo.Platform.Linux` (xdg-open, FileManager1 reveal, wl-clipboard/xclip file
  clipboard), pseudo filesystems skipped, mount-aware moves; `dotnet publish -r linux-x64` succeeds.
- Performance (stage 17): `--bench`; per-item Skia objects, enumerator boxing and extension substrings
  removed from drawing; collections during the bench 1,196 to 58; see docs/PERFORMANCE.md.
- Release QA (stage 18): docs/QA_REPORT.md second part; licenses of shipped libraries in
  `licenses/third-party/runtime/`.
- Installer and portable builds (stage 19): `scripts/package.ps1` → per-user setup, portable zip,
  Linux tar.gz; install, upgrade over a running copy, uninstall and portable mode checked in temporary
  folders (docs/INSTALL.md).
- `tests/Explo.Tests`: 117 tests pass (4 for installing and portable mode, 1 allocation guard, 4 for Linux logic, 7 for automation, 3 for the palette, 3 for git, 5 for spaces, 3 for the timeline, 3 for cleanup, 4 for duplicates, 8 for search, 17 for archives, 10 for the views, 5 for tabs, 3 for Quick Look) (storage, parity, search, stats, treemap, springs, 16 file
  operation tests, 5 watcher tests). Every destructive test works in its own temporary folder.

- Delete animation (shredder), Settings → General → Delete animation, and the Animation Lab (palette →
  Developer). 30 tests delete real text files in temporary folders and compare the maths with values measured
  from the original effect (`docs/SHRED_EFFECT_TESTING.md`).

## QA

`docs/QA_REPORT.md` (2026-12-01): what was tested and how, the issues it found (all fixed), and what
could not be tested here (the OS drag loop, clicks in system menus and dialogs, live keyboard).

## Not verified

- MFT scanning in the app itself: the engine's record mode was verified elevated in the native smoke
  test (C: in 25 s, 3.94 M nodes). Explo is not run as administrator, so the app walks.
- Linux: built for linux-x64 and its logic unit-tested on Windows, but never run on Linux (no Linux
  machine, VM or WSL here); `docs/LINUX.md` lists what is untested.
- Interactive behaviour was checked by headless rendering, tests and launch/close of the window. Not
  yet exercised by hand: drag and drop with Explorer, the native Shell menu, Open with and Windows
  Properties dialogs, pasting Explorer's clipboard (see `checklists/manual-qa.md`).

## Known gaps

- Delete animation: not checked by hand in the real window yet; plays in the map and the classic list only
  (other views delete without it); the classic row's picture includes its selection highlight.

- Packages are self-contained, ReadyToRun and untrimmed: the setup is 101 MB (its own runtime with
  WinForms, plus Explo with its runtime), the portable zip 53 MB, the Linux tar.gz 52 MB. Not code-signed, so
  SmartScreen warns on first run. No automatic updates.
  Installing with shortcuts and the uninstall entry, and uninstalling from Settings → Apps, were not
  run on this machine (they write to its real Start menu, Desktop and registry): see manual-qa.md.

- Performance: City tests every box against the view each frame (about 20 ms of its own work with a
  million-item city in view), and Tree lays out the visible plant each frame (about 9 ms); frame times
  were measured with Skia's CPU rasteriser, not the window's GPU path.

- Automation: rules act on files, not folders; they run by themselves only while Explo is open (no
  background service, no schedule) and only on changes (files already there wait for "Run now");
  destination folders a run creates are not removed by Undo; no batch rename of a hand-picked
  selection yet (a rename rule with a condition does the same for a folder).

- Command palette: shortcuts are fixed (no rebinding); the palette lists commands, not files (file names
  are found with the search box).

- Git: status only (no staging, commit, diff, log or blame inside Explo); badges are on the map, not in
  the other views; a repository is read whole on every refresh (fine for typical repos, seconds for
  very large ones); at most 50 repositories per tab; submodules show as one changed entry.

- Marks are drawn on the map (and in the info panel), not yet in the other seven views; they follow
  renames and moves made in Explo, not those made by other programs. UltraExplorer's shelf (a board of
  dropped items) is not ported.

- Disk timeline: snapshots exist only for roots Explo has scanned, from when this version first ran; folders
  below 0.05 % of the total (deeper than two levels) are not recorded, so their changes show only once
  they are large. Comparing two past snapshots (not "now") is possible only by picking the earlier one.

- Duplicate finder: hashes are not cached between runs (a second run reads the files again); no
  replace-with-hard-link option; it searches one tab's root, not several folders at once.

- Search covers the open tab's root (its index), not the whole machine; dates and contents are read
  from disk at search time (no date column in the index yet), so `dm:` over hundreds of thousands of
  items takes seconds. Content search reads text files up to 64 MB (UTF-8, UTF-16 with a mark, or
  ASCII-compatible code pages); no Office/PDF text extraction.

- Archives: no password prompt (encrypted archives are refused with a message); no writing into an
  archive (add, delete, rename inside); items can't be dragged out of an archive tab (Extract to… or
  Copy instead); only zip is created. Formats other than zip/tar/gz need 7-Zip installed. 7z, rar and
  others list through 7-Zip each time a tab opens or is rescanned (no listing cache yet).

- Quick Look shows PDF pages only where a Windows PDF thumbnail handler is installed (none on the
  development machine), and plays no audio or video (it shows the handler's frame).

- Two tabs on the same root keep two indexes and two watchers (a duplicate tab rescans its root).

- City: drawn back to front without a depth buffer, so a near terrace wall can cover the foot of a
  building behind it; WarpTree's bombs are not ported.
- Tree: boughs are drawn as round-capped lines, not WarpTree's tapered segments.

- Folders with more than 400 children show the 400 largest; the rest are only in search.
- No installer, no updater.
- Copy/move use Explo's own engine, not the Shell's `IFileOperation`: no Shell copy hooks, and
  a copy keeps contents, attributes and the modified time, but not alternate data streams, ACLs or
  the creation time (a moved item within a volume keeps everything: it is a rename).
- Text fields have no clipboard paste yet (typing only).
- File system events (non-NTFS volumes) report a cross-folder move as delete + create; it is folded
  into a move only when one item of that name left and one arrived in the same burst.

## Next steps

1. Manual QA pass from `checklists/manual-qa.md` on the real window, including the views.
2. Archive Manager.
3. Quick Look backends: PDF (PDFium), media, archives, as Windows backends.
4. Release pipeline: Explo.Setup.exe, license bundle check, CI build number and commit.
5. Run Explo on a Linux desktop (GNOME and KDE, X11 and Wayland) and go through the Linux part of
   `checklists/manual-qa.md`.
