# Shred effect: analysis of the original

Explo's delete animation is modelled on the "shred" effect of the macOSicons web editor
(https://macosicons.com/editor/docs). This page records what the original does, read from its public
JavaScript on 2026-12-02, and where each part went in Explo. No code of that site is in Explo: the site's
modules carry no licence, so they were used only as a reference for timings, formulas and looks. Explo's
implementation is its own C# (see SHRED_EFFECT_ARCHITECTURE.md).

## Sources read

| File | What it holds |
|---|---|
| `_nuxt/B_0v_eez.js` (41,370 bytes) | The effect: `At()` returns `{ shred }`, `jt()` builds and plays it, `Ot()` reduced motion, `kt()` feed curve, `Mt()` wait, `wt()` element → image |
| `_nuxt/Bn6BVIDQ.js` (50,589 bytes) | The documents page: what runs on delete, the card markup with `data-shred-ignore` |
| `_nuxt/workspaceTrash.-IyYCqPk.css` | Card enter/leave/move transitions |
| `_nuxt/docs.Dup9IZ0E.css` | Page styles; reduced-motion rules |

Same files as in `macosicons_animation_sources.json` (the copy the user supplied; byte-identical for
`B_0v_eez.js`). `Ck3FKozM.js` was not used.

The editor's project list needs an account, so no project could be created and deleted on the site itself.
Instead the module was loaded in a browser on that origin, `shred()` was run on a 276 × 131 test card, and
all 116 of its animations were paused at the same moments to read their values (table at the end).

## What runs on delete

- `st(id)` finds the card (`[data-card-id=…]`) and awaits `shred(card)`; then `trashDocument(id)` updates the
  store. Several at once: the selection is cleared, all cards shred in parallel (`Promise.all`), then each is
  trashed. So the original deletes **after** the animation (about 1.35 s later).
- `shred(el, {strips, duration})`:
  1. Nothing for an element under 1 × 1 px.
  2. `Ot()`: `prefers-reduced-motion: reduce` (or no Web Animations) → `opacity 160ms ease` to 0, wait 170 ms.
  3. `wt(el, {pixelRatio: min(2, devicePixelRatio), cacheBust, filter})`: the element as a PNG (the options
     are those of the html-to-image library: the DOM is cloned into an SVG `foreignObject`, drawn on a canvas).
     The filter drops nodes with `data-shred-ignore="true"`: the card's selection checkbox and its "…" menu.
  4. On failure: `opacity 200ms, transform 200ms` to `opacity 0; scale(0.9)`, wait 210 ms.
  5. Otherwise: `visibility: hidden` on the element, then `jt(rect, png, strips = 16, duration = 1150)`.

## jt(): the effect

Constants: `Q = {strips: 16, duration: 1150}`, `$ = 0.52` (feed fraction), `Tt = 26` (keyframe intervals),
`Et = 0.18` (curl while feeding), `Dt = 4` (segments per strip). `kt(x) = clamp(x, 0, 1) ** 1.12`.

Derived: `i, a` = width, height; `o = i / n` (strip width); `s = round(a × 0.5)` (blade y); `c = r × $`
(feed time, 598 ms); `l = s / c` (feed speed, px/ms).

Layers, in paint order (all inside one `position: fixed` overlay at the element's rect, `pointer-events: none`,
`overflow: visible`):

1. **Unfed part** `d` (height `s`, `overflow: hidden`) holding the full picture `f`. 19 keyframes (0..18):
   `translate3d(jitter, kt(min(t/$, 1)) × s, 0)`, jitter ±0.7 px while feeding, linear.
2. **16 strips**, each `o + 0.5` wide, `a` high, `clip-path: inset(s 0 0 0)`, `brightness(0.96..1.04)`.
   Each strip is a chain of 4 nested segments (`a/4 + 0.5` high, `transform-origin: 50% 0%`), each child
   placed at the bottom of its parent, each showing its part of the picture.
3. **Paper scraps**: `clamp(round(n × 0.9), 10, 18)` = 14 pieces, 2–5 × 3–8 px, radius 1, textured with a
   random part of the picture at their own x, starting at `s + 2`.
4. **Shadow** under the slot: 18 px, `rgba(0,0,0,.28)` → transparent.
5. **Blade**: `left -6`, `top s - 5`, `width i + 12`, `height 10`, fully round, gradient `#4a4f57 0%, #23262b 38%,
   #101216 52%, #2c3037 100%`, shadow `0 3px 8px rgba(0,0,0,.35)`, inset highlights `rgba(255,255,255,.28)` top
   and `.06` bottom; inside it the slot: 6 px in from each end, 3 px high, radius 2, black.
6. **Sparks**: `clamp(round(n × 1.2), 14, 24)` = 19, 3–7 px, half four-point stars
   (`polygon(50% 0, 62% 38%, 100% 50%, 62% 62%, 50% 100%, 38% 62%, 0 50%, 38% 38%)`), half radial dots; colours
   `rgba(255,255,255,.95)`, `rgba(255,240,200,.95)`, `rgba(205,228,255,.95)`; at `x ∈ [0, i]`, `y ∈ [s-4, s+4]`.

### Strip motion (27 keyframes, linear, duration r)

Per strip, random: sway `n = 6..14`, frequency `i = 1.5..2.4`, phase `o`, drift `c = ±30`, rotation `u = 4..9`,
rotation drift `d = ±11`, depth `f = 30..70`, depth frequency `p = 0.85 i`, phase `m`, segment wobble `h = 6..12`,
segment frequency `g = 2.2..3.8`, phase `_`, phase step `v = 0.8..1.4`, curl direction `y = ±1`, curl `b = 8..26`,
segment roll `x = 2.5..7.5`, fade start `S = 0.66..0.78`, end y `C = a + 200..320`, fall start `w = 0.52..0.57`.
Then `T = (1 - w) r`, `E = s + l (w - $) r`, `D = max(0, 2 (C - E - l T) / T²)` (constant acceleration that lands
on `C` exactly at the end).

At keyframe `t = e / 26`:
- `t ≤ $`: `y = kt(t/$) s`, clip `= s - y` (only what passed the slot shows), x jitter ±0.6 px.
- `$ < t ≤ w`: `y = s + l (t - $) r` (still at feed speed), clip 0.
- `t > w`: `y = E + l ms + ½ D ms²`, with `ms = (t - w) r`, `j = (t - w)/(1 - w)`.
- Curl amount `N = t ≤ w ? Et × min(1, y/s) : Et + 0.82 j^1.4`; sway factor `P = N (0.35 + 0.65 j)`.
- Strip: `perspective(750px) translate3d(sin(t i 2π + o) n P + c j², y, sin(t p 2π + m) f N)
  rotateZ(sin(t i 2π + o + 0.9) u N + d j)`, `clip-path: inset(clip 0 0 0)`, opacity 1 until `S`, then linear to 0.
- Segment k of K: `perspective(600px) rotateX((y b (0.5 + 0.5 k/(K-1)) + sin(t g 2π + _ - k v) h) N)
  rotateZ(sin(t i 2π + o - (k+1) v) x N)`.

### Particles and parts that only fade

- Scraps: delay `c × (0.1..0.9)`, duration `(480..800) × r/1150`, `dx ±35`, `dy 50..160`, `rot ±160°`; keyframes
  opacity .9 → (.6 dx, .45 dy, .5 rot, opacity .8 at 50 %) → (dx, dy, rot, 0); easing `cubic-bezier(.4,.1,.7,.8)`.
- Sparks: delay `r × (0.06..0.66)`, duration `(240..520) × r/1150`, `dx ±18`, `dy -8..14`, `rot ±90°`; keyframes
  scale .15 opacity 0 → (.4 dx/dy, scale 1, opacity 1, .5 rot at 35 %) → (dx, dy, scale .2, opacity 0); `ease-out`.
- Blade: opacity 0 / scaleY .6 → 1 / 1 at 8 % → 1 at 80 % → 0 at 96 %.
- Shadow: 0 → 1 at 10 % → 1 at 78 % → 0 at 100 %.
- Cleanup: `await Mt(r + 200)`, then the overlay is removed.

### Around the effect (CSS)

- `.ws-card-move { transition: transform .32s cubic-bezier(.22, 1, .36, 1) }`: the other cards slide into the gap.
- `.ws-card-leave-active { opacity .18s, transform .2s cubic-bezier(.4, 0, 1, 1) }` to `scale(.85)` (the card is
  already hidden by then).
- Reduced motion: all card transitions become opacity only.

## Where each part went in Explo

| Original | Explo |
|---|---|
| `shred()`, `At()` | `Stage.DeleteWithEffect` (src/Explo.UI/StageShred.cs) |
| `Ot()` reduced motion | `IShellService.PrefersReducedMotion` (Windows: "Animation effects"; GNOME: `enable-animations`), `Stage.EffectiveDeleteEffect` |
| `wt()` element → PNG, `data-shred-ignore` | `Stage.RenderNode`: the map draws the item again into its own surface without hover, selection, search and drop marks; the classic list copies the row's pixels |
| `kt()`, keyframes, random ranges | `ShredPlan` (src/Explo.Animation/Shred.cs), same formulas, 27 keyframes per strip, linear between them |
| nested CSS 3D transforms | `ShredPlan.StripMesh`: each corner goes up the segment chain, projected and flattened at every level as CSS does without `preserve-3d` |
| 64 `div`s with `background-position` | one texture, 16 meshes (`SKCanvas.DrawVertices`), each clipped by its own transformed `inset()` box |
| scraps, sparks, blade, shadow | `ShredRenderer` (src/Explo.Rendering/ShredRenderer.cs) |
| `.ws-card-move` | `Stage.Flip`: the map's cards and the classic rows move from their old place over 0.32 s, same curve |
| `Mt(r + 200)` | `ShredOptions.CleanupMs`; the Stage drops the effect at 1350 ms |

## Measured: the original against Explo

The original in a browser, card 276 × 131, all animations paused at each moment (values that don't depend on
its random numbers). Explo's figures come from `ShredPlan` with the same size; the test
`ShredMathTests.Matches_the_original_measured_in_a_browser` checks them.

| Progress | Unfed part y (px) | Strip clip (px) | Blade opacity | Shadow opacity | Strip y range (px) |
|---|---|---|---|---|---|
| 0 | 0 | 66 | 0 (scaleY .6) | 0 | 0 |
| 0.1 | 10.45 | 55.56 | 1 | 1 | 10.4–10.5 |
| 0.25 | 29.09 | 36.93 | 1 | 1 | 28.9–29.2 |
| 0.5 | 63.16 | 2.84 | 1 | 1 | 62.4–64.1 |
| 0.75 | 66 | 0 | 1 | 1 | 134–168 |
| 0.9 | 66 | 0 | 0.375 | 0.455 | 229–319 |
| 1 | 66 | 0 | 0 | 0 | 316–464 (opacity 0) |

Explo matches the first five columns to within 0.02 px (the browser rounds); its strip positions fall in the
same ranges for any seed (`Strip_positions_fall_in_the_originals_range`). The original made 116 animations
(1 + 16 + 64 + 14 + 19 + 2); Explo's plan has the same 16 strips, 64 segments, 14 scraps and 19 sparks.

Not compared: pixel by pixel. The browser pane's screenshots are scaled, and every run of the original draws
new random numbers, so frames can't match exactly; screenshots/23-shred.png shows Explo's phases.
