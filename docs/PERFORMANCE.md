# Performance

Measured with `Explo --bench report.txt --root <folder> [--frames N] [--nodraw]` (Release build), which
scans the folder, then renders every view headless: settled, and while the camera flies to deep items.
It reports frame times, memory allocated per frame, collections, search latency and process memory.
`--nodraw` renders onto a canvas that records nothing, so it shows Explo's own work without Skia's
rasterising. The bench uses Skia's CPU rasteriser; the window draws on the GPU, so the "with drawing"
times are upper bounds for the real app, not what a user sees.

Machine: 12 threads, Windows 11, .NET 10.0.12. Folder: `C:\Program Files`, 1,042,300 items, native walk
(not elevated, so no MFT). Window size 1600×1000.

## Explo's own work per frame (`--nodraw`), before → after

| View | ms (settled) | KB allocated per frame |
|---|---|---|
| Map | 5.15 → 5.39 | 155 → 70 |
| Classic | 2.23 → 2.23 | 61 → 61 |
| Tiles | 1.97 → 1.92 | 52 → 52 |
| Bubbles | 3.76 → 1.69 | 2,626 → 227 |
| Sunburst | 7.74 → 2.56 | 4,910 → 53 |
| Flame | 5.40 → 1.28 | 3,056 → 53 |
| Tree | 12.24 → 8.89 | 5,576 → 47 |
| City | 26.00 → 19.57 | 6,379 → 46 |

Collections during the whole frame run (8 views, settled and flying): gen0 1,196 → 58, gen1 23 → 8,
gen2 17 → 2. Gen-2 collections are the ones that pause the render thread noticeably.

## With drawing (CPU raster), before → after

| View | avg ms settled | p95 flying |
|---|---|---|
| Map | 40.1 → 39.9 | 46.7 → 49.8 |
| Bubbles | 20.3 → 17.5 | 37.1 → 28.8 |
| Sunburst | 31.7 → 26.7 | 35.5 → 33.8 |
| Flame | 14.2 → 10.3 | 14.3 → 10.3 |
| Tree | 43.2 → 40.4 | 84.4 → 75.3 |
| City | 93.9 → 90.9 | 137.1 → 136.4 |

Single runs; differences under about 2 ms are noise. Most of the remaining time with drawing is Skia's
CPU rasterising (compare the two tables), which the GPU does in the window.

## What changed

- **No Skia objects per item.** Bubbles, Sunburst, Flame and Tree created an `SKPaint`, `SKShader` and
  often an `SKPath` for every ball, slice or bar, every frame: a native object, a finalizer and a handle
  table entry each. The painter now has one reusable stroke paint, one scratch path, and gradients cached
  by colour in unit space; the canvas is scaled onto each item (`Painter.Ball`, `Bar`, `RadialCushion`).
  Pixel comparison against the previous build: Map identical; Bubbles ≤ 1/255 on 9 pixels; Sunburst ≤ 4/255
  (gradient precision); Flame, Tree and City differ only in the scan-time toast and, in City, a few
  pixels where two boxes at the same depth now overlap in the other order.
- **No enumerator boxing.** `StorageIndex.ChildIds` returns a struct list whose `foreach` allocates
  nothing (every view walks children of every visible folder each frame).
- **No extension strings.** `TypeStats.CategoryOf`, asked for every visible file, looks the extension up
  by span instead of cutting a substring.
- **Tree layout** reuses its child lists and no longer creates a closure per fork.
- **City** keeps its vertex buffer between frames (it was copied twice per frame), reads boxes by
  reference and sorts numeric keys instead of comparing boxes.
- `PerformanceTests` fails if any view allocates more than 400 KB per settled frame (the old build fails
  it with Bubbles at 707 KB on the test tree).

## Search and scanning

Search over 1.04 M names: 11 ms for a rare word, 130–190 ms for very common ones ("a": 724 k hits), 245 ms
for a regex. Search runs off the render thread, so it does not stall drawing. The scan took 37 s with a
cold file cache and 3.9 s with a warm one on the same folder; scan times are only comparable on the same
cache state. Memory after the run: 198 MB managed, about 500 MB working set for 1.04 M items.

## Idle and system load (2026-12-02)

Measured in the real window (Release, 12-core Windows 11 machine, a folder of 11 files) with a per-second
count of drawn frames and the process's CPU time. The temporary counters were removed afterwards;
`tests/Explo.Tests/IdleTests.cs` keeps the main result from coming back.

**Frames.** Explo drew every frame while anything was open or shown: a notice, a card, a menu, a
dialog, or a focused text field (for the caret blink). An unchanging screen cost 64-75 frames a second,
90-170 % of one core.
- The Stage now asks for frames only while something moves. Anything timed (a notice that starts to
  fade, the caret's blink, git refreshing 0.8 s after a change, a rule's settle time, progress text) asks
  for one frame at the right moment (`Stage.NextWake`), and the window sets a one-shot timer.
- Time is the real clock. It used to advance at most 0.05 s per drawn frame, so timed work (git refresh,
  rules that run by themselves) waited for the next mouse move when the window was idle.
- Background work (search, duplicates, cleanup, timeline, git, file operations, scanning) refreshes its
  progress 10 times a second instead of every frame. The caret blinks on and off (two frames a second)
  instead of fading continuously.

| A 4 s notice after a scan | Before | After |
|---|---|---|
| Frames drawn | about 280 | 19 |
| Frames while it just sits there | 64-75 a second | 0 |

Every card, menu and dialog now settles after its opening animation (21-34 frames) and then draws
nothing (IdleTests).

**Cost of a frame** (warm code, `Stage.Frame` only):

| | Before | After |
|---|---|---|
| Whole frame | 9.3 ms | 2.5 ms |
| Glass panels | 5.6 ms | 1.8 ms |
| Map canvas | 2.4 ms | 0.4 ms |

- Glass: every panel copied its backdrop off the surface, flushed the GPU and blurred it: six panels,
  six round trips a frame. Now one copy per layer, blurred once at half resolution, shared by the panels
  of that layer (`Painter.NewLayer`, `Backdrop`). A card, menu or dialog starts a new layer.
- The background dot grid was up to 8,000 separate circles a frame; it is one rectangle filled with a
  repeating one-dot tile (`Painter.DotGrid`).

**Start-up and memory.**
- `TieredPGO` is off. It instrumented code at start and recompiled it on background threads, which
  showed as 40-70 % of a core for seconds after every start with nothing moving.
- Release packages are ReadyToRun (compiled ahead of time) and no longer compress the single file: a
  compressed bundle is unpacked into memory at every start.

| Packaged Explo, window minimized | Compressed bundle | Not compressed (now) |
|---|---|---|
| Private memory at idle | 213 MB | 142 MB |
| Working set at idle | 196 MB | 137 MB |
| CPU at idle | 0.0-0.16 % of a core | 0.0-0.5 % of a core |

The USN watcher (polling the volume's journal every 250 ms) was measured on its own: about 0.6 % of a
core or less, the same at a 1 s poll, so it was left as it is.

Not measured: GPU time (only CPU time is visible from inside the process), and other machines.

## Not done

- City still tests every box against the view each frame (19.6 ms on this tree when the whole city is
  in view); a spatial grid would cut that when zoomed in.
- Tree lays out the visible plant every frame (8.9 ms here).
- No GPU-side measurements: the bench cannot open the window's swap chain headless.
