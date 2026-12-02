# Shred effect: mathematics

All lengths are logical pixels (Avalonia DIPs, the original's CSS pixels). The texture is `scale` texture pixels
per logical pixel; only texture coordinates are multiplied by it, so DPI is applied once.

## Time

`t = ms / DurationMs` (0..1). Everything is a function of `t` (no state carried from frame to frame), so the
same moment looks the same at 30, 60 or 144 frames a second (`Same_progress_draws_the_same_at_any_frame_rate`).
Keyframe tracks are sampled linearly between their 27 points (`ShredPlan.Sample`), as Web Animations do with
`easing: linear`.

## Feed

`kt(x) = clamp(x, 0, 1)^1.12`; blade `s = round(H × 0.5)`; feed time `FeedMs = 0.52 × duration`;
feed speed `l = s / FeedMs`. The unfed part is drawn at `y = kt(t / 0.52) × s`, clipped to `y < s`.
A strip during the feed is at the same `y` with `clip = s - y` in its own coordinates, so what shows starts
exactly at the slot (`A_strip_is_fed_through_the_slot_then_falls_away_and_fades`).

## Fall

From its own start `w ∈ [0.52, 0.57]` a strip falls with constant acceleration
`D = max(0, 2 (C - E - l T) / T²)`, `T = (1 - w) × duration`, `E = s + l (w - 0.52) × duration`,
landing on `C = H + 200..320` at `t = 1`.

## Transforms (CSS semantics, per point)

Rotation about Z by θ: `x' = x cos θ - y sin θ`, `y' = x sin θ + y cos θ`. About X by φ: `y' = y cos φ`,
`z' = y sin φ`. Perspective d: `w = 1 - z / d`, point `= (x, y) / w`.

- Segment (origin top centre): rotate Z, rotate X, perspective 600, then flattened (z dropped), as CSS does
  for a child without `transform-style: preserve-3d` (`ShredPlan.Segment`).
- Strip (origin its centre): rotate Z, translate (x, y, z), perspective 750, flattened (`ShredPlan.Outer`).
- A corner of segment k: through segment k, + (0, H/K) into segment k-1, … through segment 0, then the strip,
  then + the strip's left edge. Each segment is split into `RowsPerSegment` rows of two triangles, so the
  projective bend is followed instead of interpolated affinely across one quad.
- Texture coordinates are the point's place in the item before any transform, so each segment shows its own
  part of the picture from the one shared texture.
- The strip's `inset(clip 0 0 0)` box goes through the strip transform only (it clips what the segments drew,
  in the strip's plane): four points, a convex quad, used as the canvas clip for that strip.

## Particles

Scrap at `u = (ms - delay) / dur`: `e = cubic-bezier(.4, .1, .7, .8)(u)`; first half to (0.6 dx, 0.45 dy, 0.5 rot),
opacity .9 → .8; second half to (dx, dy, rot), opacity → 0. Spark: `e = ease-out(u)`; to 35 %: scale .15 → 1,
opacity 0 → 1, (0.4 dx, 0.4 dy); then to (dx, dy), scale → .2, opacity → 0. The cubic Bézier is solved for x by
Newton's method with a bisection fallback (`CubicBezier.Eval`; CSS `ease` at 0.5 = 0.8024).

## Layout move (FLIP)

When the deleted item leaves the index, the rects drawn the frame before are kept (First); this frame lays out
again (Last); each item is drawn at `lerp(first, last, cubic-bezier(.22, 1, .36, 1)(age / 0.32 s))` (Invert and
Play in one step). Not with reduced motion (the original then animates opacity only).
