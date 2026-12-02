# Shred effect: performance and memory

Measured 2026-12-02, Debug build of the tests, CPU raster surfaces (`SKSurface.Create`, no GPU), 12-core
Windows 11 machine. In the window Skia draws on the GPU; these are upper bounds for the drawing itself.

| Case | Result |
|---|---|
| One shred, one frame (160 × 100 item, all layers) | 1.16 ms on average over 10,000 frames |
| Ten shreds at once, 60 fps for 1.35 s | 13.5 ms a frame |
| 1,000 shreds in a row (created, 10 frames each, disposed) | managed memory 1,827 → 1,828 KB, process handles 364 → 366 |
| Animation Lab, a 300 px sample, Original profile | 2.5–3.7 ms a frame for the effect (shown in the Lab) |
| A settled screen after a shred | no frames: the Stage stops asking once the effect has ended (`ShredStageTests`, `IdleTests` "animation lab") |

What keeps it cheap:

- The picture is taken once, at most 2 × the item's size and 8 million pixels; one texture for every strip,
  segment and scrap (`SKImage.ToShader` + texture coordinates; no copies per strip).
- Per renderer, made once: vertex and texture-coordinate arrays per strip, the index list, 16 colour filters
  (the strips' brightness), the shadow and blade gradients, paints, the clip path (rewound, not reallocated).
  Spark shaders and the star path are shared by all renderers.
- A frame allocates only small `SKRoundRect`s for the scraps' clips.
- Frames are asked for only while an effect plays (`Anim.Busy`); waiting for a slow delete to finish wakes the
  window four times a second at most (`WakeIn(0.25)`), not every frame.
- No timers, threads or `Task.Delay`: time is the Stage's clock.

Not measured: GPU time in the window, and machines other than this one.
