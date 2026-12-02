# Changelog

## [Unreleased] — 0.1.0-alpha

### Added
- Delete animation: a deleted item goes through a paper shredder. Its picture feeds down through a slot, is
  cut into 16 strips of 4 linked segments that curl in perspective and fall away, with paper scraps of the item
  and sparks at the blade; the rest of the map or list slides into the gap. Modelled on the macOSicons editor's
  shred effect (docs/SHRED_EFFECT_ANALYSIS.md), with its timings and formulas, drawn natively with Skia. For
  the Recycle Bin and permanent delete, in the map and the classic list. Settings → General → Delete
  animation: Shredder / Fade / None; the system's "less motion" turns it into a fade. The delete itself is
  queued at once, as before; a failed delete brings the item back.
- Animation Lab (command palette, Developer): the delete animation on a sample item, playing, paused or
  scrubbed keyframe by keyframe, with quality profiles, every layer switchable, a mesh view and timings.
- `Explo --shot … --select name --shred-at 0.5` and `--lab 700 [--mesh]` for pictures of both.
- Explo draws only while something moves (docs/PERFORMANCE.md, "Idle and system load"): an open card,
  menu, dialog, notice or focused field no longer redraws the window 60+ times a second (it cost most of
  a CPU core). Timed things wake the window once, when they come due; background work shows progress ten
  times a second. A frame costs 2.5 ms instead of 9.3 (one blurred backdrop per layer of glass instead of
  one per panel; the dot grid is one draw call). No dynamic PGO, ReadyToRun packages and an uncompressed
  bundle: no background recompiling after start, 142 MB private memory instead of 213.
- Fix: git status refresh after changes on disk and rules that run by themselves no longer wait for the
  next mouse move when the window is idle (the clock advanced only while frames were drawn).
- Typing animation in every text field (search, command palette, rename and the other dialog fields):
  typed characters rise and fade in, the caret glides to its new place, stays solid while typing and
  blinks softly at rest. A field that opens shows its text at once; only typing animates.
- Search box in the glass style: a well sunk into the dock, a ring in the accent gradient and a glow
  while typing, a magnifier that lights up, a "/" keycap hint, the hit count as a badge, and a clear (×)
  button. The same look for the command palette's input and the dialog fields; the automation card's
  value lines are wells too.
- One highlight for everything picked or under the pointer (menu items, palette and search results, the
  classic list, automation rules, cleanup categories, the settings tab, the active tab): a wash of the
  accent gradient with a lit rim, red for destructive menu items. Shortcuts in the palette are keycaps;
  filter chips and checkboxes use the gradient; the split view's active-side line fades at its ends.
- Fix: notices ("11 items in 0.01 s") no longer cover the buttons along the bottom of the Duplicates and
  Automation cards: they sit under cards and dialogs.
- The app icon from `icons/` everywhere: the executable, the window, the setup and its shortcuts, and
  the logo in the header and in About (it replaces the logo drawn with shapes). The logo's glow is round
  and soft and no longer cut off in About; the view switcher's active pill matches the buttons.
- Buttons in the glass style of the panels: raised with a lit top rim, a hairline edge and a soft
  shadow; hover lifts them and gives them an accent edge, press sinks and darkens them. Primary buttons
  and active toggles use the logo's pink-to-violet gradient with a glow, destructive ones the same in
  red (dialogs now draw them through the same widget). The segmented control and the switch match.
- Self-contained packages: the setup, the portable zip and the Linux tar.gz carry the .NET 10 runtime,
  so nothing needs to be installed first (`scripts/package.ps1 -FrameworkDependent` makes the smaller
  packages that need it). The .NET runtime's license and third-party notices ship in `licenses/`.
- Installer and portable builds (docs/INSTALL.md): `scripts/package.ps1` makes a per-user Windows
  setup (`installer/Explo.Setup`, from Chop's: no administrator rights, Start menu and Desktop
  shortcuts, an "Installed apps" entry, silent mode `/S /D= /noshortcuts /noreg /norun`), a portable
  zip and a Linux tar.gz with the executable bit set. Upgrades replace an earlier install (files in use
  are renamed aside); `Explo --uninstall` removes only the files the installer recorded, the shortcuts
  that point into the folder and its own uninstall entry, and keeps the user's settings. A portable
  copy (an `Explo.portable` file beside the executable) keeps its state in a `Data` folder beside it.
  Explo has an icon (drawn from its logo by `Explo --icon`) on the executable, the window and the setup.
- Release QA (docs/QA_REPORT.md, second part): suite stable in Debug and Release, real window start and
  close, shots at small size and 2x, attribution and license audit. Added the license texts of every
  shipped library (Avalonia, ANGLE, SkiaSharp, HarfBuzzSharp, MicroCom, Tmds.DBus) and the missing
  CREDITS rows; measurement tests run without parallel neighbours; the automation editor truncates a
  long line on narrow windows.
- Performance (docs/PERFORMANCE.md): `Explo --bench` measures scan, frame times of every view (settled
  and flying, with and without rasterising), allocations, collections, search and memory. Bubbles,
  Sunburst, Flame, Tree and City no longer create Skia objects per item per frame (reused paints and
  path, gradients cached in unit space), child lists enumerate without allocating, file categories are
  looked up without cutting strings, the tree layout reuses its lists, City keeps its vertex buffer and
  sorts numeric keys. On 1.04 M items: allocations per frame from 2.6-6.4 MB to under 0.25 MB in those
  views, collections during the bench 1,196 to 58 (gen2 17 to 2), Sunburst 7.7 to 2.6 ms and Flame 5.4
  to 1.3 ms of Explo's own work per frame. A test keeps every view under 400 KB per frame.
- Fix (Linux): moving a folder to another mount no longer fails with a cross-device error (the mount
  table decides what a rename can do); the trash no longer accepts items from other mounts. The trash is
  called by its platform's name everywhere (Recycle Bin on Windows, Trash elsewhere).
- Linux (built for linux-x64, not yet run on Linux; see docs/LINUX.md): `Explo.Platform.Linux` with a
  shell service (xdg-open; "Show in folder" through the freedesktop FileManager1 D-Bus call) and the
  system file clipboard through wl-clipboard or xclip in the formats GNOME-family and KDE file managers
  use. The walk leaves out /proc, /sys, /dev and other pseudo filesystems. The Windows-only native DLL
  is no longer put into non-Windows publish output.
- Automation ("Automation…" on the background or in the palette, "New rule for this folder…" on
  folders): rules that move, copy, rename or recycle the files of a folder (optionally its subfolders)
  that match a condition written in the search language. Destinations take tokens ({type}, {ext},
  {yyyy}, {MM}, {dd}, {date:…}, {parent}), so one rule sorts a folder by type and year; rename patterns
  take {name}, {ext}, {n}/{n:000}, {date:…}, {parent}, {type}. The card previews every file and where it
  would go before anything runs; a file whose destination is taken (or that two files would share) is
  left alone, never overwritten; a destination inside the folder is never picked up again. "Run now"
  queues one operation per destination folder (or per renamed file), so progress shows and Undo works;
  recycling asks first. A rule can run by itself when files arrive in its folder while Explo is open
  (move, copy and rename only; files still being written wait; with several Explo windows open,
  only the first runs them). Enabled rules are in the palette as
  "Run rule: …". Rules are kept in rules.json in the state folder; one that can't be read is kept aside
  as rules.json.unreadable, never replaced silently.
- Search: `dm:older30days` (and minutes, hours, weeks, months, years) for "not changed since".
- Command palette (Ctrl+K or Ctrl+Shift+P): every command (files, edit, views, tabs, tools, developer,
  settings) with its shortcut, greyed out when it needs a selection or something to paste, plus the
  other tabs, saved workspaces, places, repositories and recent searches to go to. Fuzzy matching
  (letters in order; word starts and runs rank higher; several words match independently; other words
  such as "trash" or "delete" find "Move to Recycle Bin"), matched letters highlighted. Recently run
  commands come first, and rank higher when typing; a typed path that exists can be gone to. ↑ ↓,
  Page Up/Down, Enter, Escape, Ctrl+Backspace clears, mouse hover and click.
- Developer workspace: every git repository in the shown folder (and the one it lies in) is read with
  the installed git, run as its own process (`status --porcelain=v2`, no index lock taken). Changed
  files get a dot on the map (amber modified, green added or untracked, blue renamed, red deleted or
  conflicted), folders holding changes a ring in the colour of the most pressing one; the info panel
  shows the branch, ahead/behind its upstream, and the item's own state. The state is read again
  shortly after anything changes on disk (an edit, a commit, a checkout). "Repositories…" on the
  background lists them all with branch, changes and project kinds (from marker files: .NET, Node.js,
  Rust, Go, Python, Java, C/C++…), with Go, Terminal and VS Code. "Open terminal here" (Windows
  Terminal or PowerShell; $TERMINAL or a known terminal on Linux) on folders, files and the background;
  "Open in VS Code" only when VS Code is installed. Without git nothing is shown and the card says so.
- Spaces (Ctrl+B, or "Spaces…" on the background): named workspaces (every tab's root, view, selection
  and map camera, plus the split) saved and reopened, the tabs they replace kept as an automatic
  workspace; places (a folder pinned with its camera: "Pin to places" on folders) that fly back or open
  a tab; marks ("Mark…" on items): a colour (red, amber, green, blue, violet) and/or a note, kept by path,
  drawn on the map as a coloured edge and corner, shown in the info panel, and moved along when Explo
  renames or moves the item (and back on Undo).
- Tabs restored on start keep their map camera.
- Dialogs widen to fit their buttons.
- Disk timeline ("Disk timeline…" on the background): Explo keeps a small snapshot of folder sizes after
  each scan of a root (at most hourly; Settings → General → Keep a size history) or on request ("Take
  snapshot now"). The card charts the total over time; pick an earlier moment (click a point, or ← →) to
  list the folders that grew or shrank since, largest change first, naming the folder that changed
  rather than each of its parents; click one to go to it. Snapshots are compressed JSON in the state
  folder; 400 are kept per root, the first always.
- Tests run with their own temporary state folder, never the user's.
- Smart cleanup ("Clean up…" on the background, "Clean up this folder…" on folders): categories of what
  can go, each saying what it is and what removing it costs: caches and junk (Thumbs.db, .DS_Store,
  __pycache__, Office lock files, temp files and crash dumps older than a week) are checked; rebuildable
  build output (node_modules beside a package.json, bin/obj beside a project file, Rust target, Gradle
  build, web framework caches, .vs) and things to review (old logs, old installers in Downloads, large
  files untouched for a year, empty folders) are not. Nothing in .git or system folders is offered.
  Checked categories go to the Recycle Bin through the queue (Undo works), after a confirmation when
  something has to be rebuilt.
- Duplicate finder ("Find duplicates…" on the background, "Find duplicates in this folder" on folders):
  files with identical contents, found by size from the index, then a SHA-256 of their first and last
  16 KB, then a SHA-256 of the whole file; groups ordered by the space they waste. Online-only cloud files
  are never downloaded, hard links to one file are counted once (Windows), files that can't be read are
  counted. Mark copies one by one or "all but one" (keep oldest, newest, or shortest path), then move them
  to the Recycle Bin on the operation queue (Undo works). A group can never lose every copy, and a file
  that changed since it was compared is left alone. Minimum size 1 B to 10 MB; progress and cancel.
- Advanced search: words, "phrases", `*`/`?` patterns, `a|b`, `!not`, paths; `ext:`, `file:`, `folder:`,
  `path:`, `wfn:`; `size:` (comparisons, ranges, Everything's size names), `type:`, `depth:` and `regex:`
  answered from the index; `dm:` / `dc:` (today, last7days, 2026-03, ranges…) and `content:` checked on
  disk for what passes the rest, with progress and cancel; `sort:size|name|date`. Results are ranked
  (what is in the selected folder first, then below it; node_modules, .git, AppData and the like last;
  exact names before partial ones) in a larger panel: filters as chips, unreadable values flagged,
  highlighted names, folder and size, ↑ ↓ / Enter / Ctrl+Enter, wheel scrolling. With the box empty it
  shows recent searches and the syntax. "Search in this folder" on folders.
- Archives: zip, tar, tar.gz and gz are read by .NET itself; 7z, rar, iso, cab and the rest of 7-Zip's
  formats through an installed 7-Zip, run as a separate program. Double-click (or "Open archive") opens
  an archive in a tab of its own, shown in every view like a folder (read-only: changes are refused with
  a message). Inside it: Open, Open with and Quick Look work on a temporary copy taken out of the archive
  (archives inside archives too); Copy puts extracted copies on the clipboard; "Extract to…" for the
  selection, "Extract all to…". On an archive file: Extract here, Extract to "name", Test archive. On
  any selection: Compress to zip…. Extract, compress and test run on the operation queue with progress,
  cancel, conflict questions and Undo. Extraction goes through a hidden staging folder, refuses unsafe
  names ("..", absolute, drive names) and writing through links, and on Windows copies a downloaded
  archive's Zone.Identifier mark onto every extracted file. Password-protected archives are refused with
  a message (no password prompt yet). Quick Look lists every archive format Explo can read.
- Quick Look (Space, or "Quick Look" in the menu): the selected item large in a glass card that grows
  out of it. Images with zoom about the pointer, pan and actual-size; text and code (first megabyte,
  line numbers, monospace); zip-family archives as a listing (zip, jar, nupkg, Office, epub…); the raw
  bytes and a recognised signature for anything else; on Windows, the installed thumbnail handlers'
  picture for other formats (video frames, documents), run in Windows' surrogate process; folders as
  a summary with a breakdown by type and their largest items. ← → walk through the siblings (the
  selection follows), Enter opens, Esc / Space close, buttons for Open, Open with, Show in folder.
- Tabs: each tab has its own root, index, live watcher, selection, search, camera and view. New tab (+,
  picks a folder), duplicate (Ctrl+T), close (Ctrl+W, ×, middle-click), cycle (Ctrl+Tab), drag to
  reorder; "Open in new tab" on folders. Hidden tabs stay live; a tab indexes its root when first shown.
- Split view (Ctrl+\ or the strip's split button): two tabs side by side with a draggable divider;
  input goes to the side last pressed, scrolled or dropped on; "Open on the other side" for folders.
  Drag and drop and file operations between the sides use the same queue as everything else.
- Tabs, the split and its position are saved and restored on the next start (unless a folder is given
  on the command line). `Explo --shot --tabs a;b --split`.
- Seven more views beside the map, ported from WarpTree and drawn in Explo's style: Classic (folder
  list beside a cushion treemap), Tiles (cushion treemap with WarpTree's lighting, zoom transitions),
  Bubbles (circle packing), Sunburst, Flame graph, Tree (folders as a fractal plant, files as fruit) and
  City (3D: folders as terraces, files as buildings; orbit, pan, zoom, pivot under the cursor).
  All share the index, selection, hover, search dimming, cut marks, drop target, context menu, drag out,
  live updates and the folder in focus. Glass view switcher in the header; keys 1 to 8.
- `Explo --shot --view classic|tiles|bubbles|sunburst|flame|ltree|city`.
- File operations on a background queue: copy, move, rename, duplicate ("name - Copy"), new folder,
  new text file, Recycle Bin, permanent delete (confirmed). Progress panel with speed, time left and
  cancel; conflicts (Replace / Keep both / Skip, "for the rest"), errors (Try again / Skip / Skip all /
  Cancel); Undo for every reversible step (Ctrl+Z or the toast's Undo button).
- Multiple selection: Ctrl+click, Shift+click (range), box selection on empty space, Ctrl+A.
- Clipboard interoperable with Explorer (CF_HDROP + Preferred DropEffect); cut items drawn dimmed.
- Drag and drop: out of Explo to other apps, into Explo from other apps, and within the map
  (Shift moves, Ctrl copies, otherwise move within a volume and copy across volumes).
- Explo's own glass context menu, plus "More options (Windows)…" for the native Shell menu; Open with,
  Windows Properties, and an in-app Properties dialog.
- Live change watching: the map follows changes made by any program. NTFS USN journal (read without
  administrator rights through a folder handle), file system events elsewhere; renames and moves keep
  the item's identity, the selection and the camera stay put. Settings → General → Watch for changes.
- `Explo --shot` options: `--also`, `--menu x,y`, `--dialog rename|delete|properties|conflict|duplicate`.
- Native API 1.1: `EXPLO_SCAN_MFT_ONLY`, `explo_note`, `explo_last_note`.
- Avalonia + SkiaSharp application shell drawn on one composition surface (Chop architecture).
- Zoomable nested-folder map: squarified treemap by size, spring-eased zoom, inertial pan, fly-to.
- Native storage engine `Explo.Native.dll` ported from WarpTree (MFT reader, parallel walk, CSR index,
  signature search) with a C ABI; managed cross-platform fallback scanner.
- Name and extension search with highlighted hits and a results list.
- Info panel: size, share of root, breakdown by file type, image and text preview, Open / Show in folder.
- Settings → General and Settings → About & Credits.
- Windows backend: Explorer selection, Recycle Bin, native scanner.
- Headless renderer (`Explo --shot`), xUnit tests, build script.
- Project skeleton, attribution files, upstream license texts, source audit, architecture document.

### Fixed (QA, see docs/QA_REPORT.md)
- Native menu Copy/Cut: OLE is initialised before Shell menus are built (OleSetClipboard needs it).
- Frames no longer stall during large copies: folder listings run off the render thread, and links are
  recognised by attribute instead of opening every entry.
- Small rounded glass panels clip round at high DPI (no square blur box); off switches are visible on glass.
- MFT scanning works where the OS refuses raw volume reads (BitLocker system volume): records are read
  through the file system on several threads (C: 25 s instead of a 288 s walk).

### Changed
- `StorageIndex` is mutable with stable node ids and a reader/writer lock; `FillFolder` merges by name
  so items keep their ids when a folder is re-read.
- The status pill shows live items and the watch state instead of the scan time.
