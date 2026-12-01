# QA report: file operations, Shell, live watching (2026-12-01)

Machine: Windows 11 Pro build 26300 (Insider), system drive C: NTFS with BitLocker, one volume.
Explo ran **not elevated** for everything except the MFT check, which ran elevated in the native
smoke test and in read-only probe scripts, never in the app. Every test that changes files works in
its own folder under `%TEMP%`.

How things were checked:

- **Test:** an automated test in `tests/Explo.Tests`, which runs on every build.
- **Shot:** the real UI rendered headless with `Explo --shot` and looked at.
- **Live:** the real `Explo.exe` window, driven from outside (files changed by another process,
  window closed through its system message).
- **Not tested:** this environment has no way to move the real mouse or press keys in the window.
  Those items are listed as such and are not claimed as passed.

## Results

| Area | How | Result |
|---|---|---|
| Drag and drop within Explo, below the OS drag loop | Test `Dropping_files_on_a_folder_card_moves_them_there` | Pass. The drag-over target, the effect rules (Shift moves, Ctrl copies, same volume moves, not into itself, not where it already is), the drop moving the file, and the dropped file being selected all work. |
| Drag and drop, the OS drag loop (from or to Explorer, mouse drag inside Explo) | — | **Not tested.** It needs a real mouse drag. The code path is `Surface.StartDrag` (Avalonia `DoDragDrop`) and `OnDragOver` / `OnDrop`. |
| Native context menu | Test `Explorer_menu_for_a_file_has_the_usual_verbs` | Pass. The Shell builds the menu for a file with open, cut, copy, delete, rename and properties. Showing the popup and clicking in it is **not tested**. |
| Clipboard, Explorer → Explo | Test `Explorer_copy_and_cut_are_read_by_Explo` (Explorer's own handler, run by command id as a click does) | Pass, **after a fix** (see below). |
| Clipboard, Explo → Explorer | Test `Explorer_pastes_what_Explo_copied_and_cut` (Explorer's own paste handler) | Pass. A copy leaves the source; a cut moves it. |
| Copy, move, rename, duplicate, Recycle Bin, delete | 18 file operation tests, including a real Recycle Bin round trip | Pass |
| Cancellation, conflicts, errors | Tests: cancel during a 400 MB copy, Replace / Skip / Keep both, "for all", locked file with Skip and Skip all | Pass |
| External changes, live index | Tests on the USN journal and on file system events; a Stage following an external rename, move, folder rename, create and delete | Pass |
| Selection preservation | Same Stage test | Pass. The selection keeps its id through rename, move and folder rename, and falls back to the folder on delete. |
| Camera preservation | Test `Camera_stays_on_the_viewed_folder_when_another_folder_changes` | Pass. The viewed folder keeps its screen position and width. If the treemap re-lays out, its height follows its new shape. |
| Responsiveness, 4,000 external creates | Test (headless frame times) | p50 19 ms, p95 29 ms, worst 45 ms |
| Responsiveness, 300 MB copy | Test (headless frame times) | **Fixed:** worst frame was 506 ms; now 23 ms (p95 21 ms) |
| Glass and springs | Shots at 100 %, 150 % and 200 %; spring unit test | Pass, **after two fixes** (see below). How the motion looks on a live display was not watched. |
| High-DPI | Shots with `--scale 1.5` and `--scale 2` | Text, cards and glass are sharp, and the blur lines up with what is behind it |
| Memory, large index | `--shot` on `C:\Program Files` (1,042,300 items) | Peak working set 440 MB; native memory is freed after conversion |
| Memory and handles, live app | `Explo.exe` sampled while another process created and deleted 3 × 1,000 files | Working set 117 to 126 MB, no growth; handles 1,329 to 1,339; threads stable |
| Resource cleanup | Test: 15 Stage create/scan/dispose cycles | Handles 1,059 → 1,057, threads 52 → 52 |
| Clean exit | Live: the window was closed through its system message | Exit code 0 within 8 s |
| NTFS MFT scan, elevated | Read-only probes, then `native_smoke C:\ mft` elevated | Fails on the current build of the app (it walks instead, 288 s). **Fixed** in the native engine: 25 s, 3,939,897 nodes, consistency check clean (see below). |

## Issues found and fixed

1. **Explorer's Copy and Cut in the native menu could do nothing.** The Shell's copy goes through
   `OleSetClipboard`, which fails silently on a thread where OLE isn't initialised. COM alone is
   not enough. Found when the test's copy left the clipboard sequence unchanged; it passed once OLE
   was initialised. Avalonia initialises OLE for drag and drop, but `WindowsShellService` no longer
   relies on that: it calls `OleInitialize` on its thread before building a menu.
2. **Frames stalled for up to half a second during large copies.** Re-reading changed folders ran
   on the render thread. The listing also asked each entry for `LinkTarget`, which opens the file,
   and a file being written blocked that open. Listings now run on a background thread, only the
   index update runs on the render thread, and links are recognised by their attribute. Operation
   results are selected once their folder has been read.
3. **At 200 %, a small rounded glass panel showed a square blurred box around it.** `ClipCard` used
   a rectangular clip for anything under 48 px. It now clips round whenever the corners are
   visibly round.
4. **The switch in its off state was invisible on glass panels.** The track had no contrast and the
   knob floated. The off track is now lighter and has a hairline edge.
5. **The MFT scan could not run on this machine.** The OS refuses raw reads of the system volume
   (`ERROR_NOT_SUPPORTED`). Upstream's fallback, the physical disk, holds BitLocker ciphertext.
   Measured alternatives:
   - `FSCTL_GET_NTFS_FILE_RECORD` returns decrypted records: about 24 µs each on one thread, about
     1.5 µs with 8 threads.
   - `FSCTL_ENUM_USN_DATA` took 40 s and has no sizes.

   The reader now has a *record mode*: workers fetch records through the file system and feed
   WarpTree's unchanged parser. Result on C:: 25 s, against 288 s for the walk. Allocated bytes
   match the volume's used space to within 0.1 %. Total size is 1.5 % above the walk, because hard
   links show their size, as in WarpTree.

## Not tested here, and why

- The operating system's drag loop, both between Explo and Explorer and inside Explo, because it
  needs a real mouse drag. Everything after the drop event is tested.
- Clicking in the native popup menu. Building the menu and running its handlers by command id are
  tested.
- The Open with and Windows Properties dialogs appearing, because they are system dialogs that need
  a person to look at them.
- Typing in the real window: the keyboard mapping from Avalonia keys. Stage-level key handling runs
  in the headless shots.
- Smoothness of the spring animations on a live display. Frame times are measured headless.

`checklists/manual-qa.md` lists these for a person to run.

# Release QA, stages 3 complete (2026-12-02)

Same machine and rules as above. Release candidate: commit after "Stage 17: performance".

## Results

| Area | How | Result |
|---|---|---|
| Whole test suite | 113 tests, Debug three times in a row, Release once | Pass, after a fix to test isolation (below) |
| Build | `scripts/build.ps1` (Debug) and Release | 0 warnings, 0 errors |
| Linux build | `dotnet publish -r linux-x64` | Builds; ELF launcher and Linux natives present, Windows DLL absent. **Not run on Linux** (no Linux machine, VM, WSL or Docker) |
| Real window, start and close | Live: `Explo.exe <folder>` with a scratch state folder | Window after 2.4 s (Debug), responding, automation lock taken; closed through its system message: exit code 0, workspace saved with the folder, lock released |
| Every view, every card | Shots of map, classic, tiles, bubbles, sunburst, flame, tree, city; duplicates, cleanup, timeline, spaces, repositories, palette, automation, settings and About | Rendered as intended |
| Small window (1024×680) | Shots: automation, repositories, About | Fit; one line in the automation editor could reach the edge on narrower windows: now truncated (fix below) |
| High DPI (2×) | Shot: palette over the map | Sharp, laid out as at 1× |
| Visual regressions from the performance work | Pixel comparison of six views against the previous build | Map identical; others within rounding (docs/PERFORMANCE.md) |
| Performance | `Explo --bench` on 1.04 M items | See docs/PERFORMANCE.md; collections during the bench 1,196 → 58 |
| Destructive features | Tests only, in temp folders: automation runs and Undo, trash rules with confirmation, duplicates, cleanup, file operations | Pass. Nothing outside temp folders was changed; demo folders were only viewed |
| Unfinished code | Search for TODO, FIXME, NotImplementedException, stub buttons | None found |
| Attribution | Every file that names an upstream origin checked against CREDITS.md | Six UI files and the native header were missing from the mapping: added |
| Licenses of shipped libraries | Publish output against package licenses | Texts were missing (a known gap): added under `licenses/third-party/runtime/` and listed in THIRD-PARTY-NOTICES.md |

## Issues found and fixed

1. **Rules ran in every Stage of a process** (found as a flaky automation test): every Stage loaded
   the shared rules and watched their folders, so a second window, or parallel tests, ran the same
   automatic rule twice. Now one process owns automatic rules through an exclusive lock file.
2. **An unreadable rules.json was replaced silently** (found while making a screenshot): it is now kept
   as `rules.json.unreadable` and the card says so.
3. **Linux moves across mounts** would have failed (every path's root is "/"): the mount table decides.
4. **Per-frame garbage** in five views (2.6–6.4 MB a frame, 17 gen-2 collections in the bench).
5. **Test isolation:** the handle/thread leak test and the frame-time test measured the whole process
   while other test classes ran beside them and failed now and then. Alone they never failed (four
   runs: +3 handles, no thread growth), so it was noise, not a leak; they now run in a collection
   with parallelism disabled.
6. **Automation editor:** the "by itself" line is truncated to the card's width.
7. **Missing CREDITS rows and third-party license texts** (above).

## Not tested here, and why

Everything in the earlier "Not tested" list still applies (OS drag loop, clicks in native menus and
system dialogs, typing in the real window, animation smoothness on a live display): this session has
no tool that moves the real mouse or presses keys in a native window. In addition:

- Linux at runtime (see docs/LINUX.md).
- Terminal, VS Code and file manager windows opened from Explo's menus: the process start is checked
  by reading the code; nothing here can see the windows they open.
- Editing an automation rule through the dialogs and the folder picker with a real mouse and keyboard.
- GPU frame times in the window (the bench uses the CPU rasteriser).

`checklists/manual-qa.md` lists these for a person to run.
