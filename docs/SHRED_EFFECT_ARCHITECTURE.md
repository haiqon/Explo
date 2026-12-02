# Shred effect: architecture

Three pieces, one per layer of Explo, and no second render loop: the effect is a phase of `Stage.Frame`.

| Piece | Project | What it does |
|---|---|---|
| `ShredOptions`, `ShredPlan`, `CubicBezier` (src/Explo.Animation/Shred.cs) | Explo.Animation (no Skia) | Profiles, every random number of one shred, its keyframes, the geometry of each strip's mesh, the particle curves. Pure maths, unit tested. |
| `ShredRenderer` (src/Explo.Rendering/ShredRenderer.cs) | Explo.Rendering (Skia) | Draws a plan from one texture: the unfed part, 16 textured meshes, scraps, shadow, blade, sparks. Owns and frees its Skia objects. |
| `StageShred.cs`, `StageAnimationLab.cs` (src/Explo.UI) | Explo.UI | Starts it on delete, takes the picture, hides the item, plays it over the map, moves the rest of the layout, cleans up; the developer card. |

Explo already had what the proposed `Animations/Core` classes would hold (a frame clock, `Anim.Busy`, timed wakes,
springs), so none of that was duplicated. No new dependency.

## Frame order

```
Stage.Frame
  RunLater, input                    a Delete key or the dialog's button → DeleteWithEffect: jobs wait for the frame
  ShredTick                          item gone from the index → stop hiding it, start the FLIP move of the rest
  DrawPane (each visible pane)       DrawNode skips hidden items; Flip() moves the others
  DrawShreds                         pictures for waiting jobs → the delete is queued → effects drawn
  panels, notices, cards, menus, dialogs   (above the effect)
```

The effect draws in window coordinates (logical pixels), unclipped, so pieces fall past the item's card and the
pane; panels and cards stay on top. It takes no input.

## Lifetime of one delete

1. `TrashSelection` / `AskDeletePermanently` (after its confirmation) call `DeleteWithEffect(paths, run)`.
   The setting (Settings → General → Delete animation) and the system's reduced-motion choose shredder, fade or
   none. Only items drawn in the map or the classic list get an effect (other views: see INTEGRATION).
2. On the same frame, after the map is drawn: the picture of each item (`Capture`), then `run(paths)` queues
   the existing delete operation (`FileOperationQueue`). The effect never deletes anything itself and adds at
   most that one frame to the delete.
3. While the item is still in the index it is not drawn (`Pane.shredHide`), and it is no longer part of the
   selection, so a second Delete can't queue it twice.
4. The delete finishes, the folder is re-read, the item leaves the index: hiding stops and the rest of the
   layout moves into the gap (`Pane.flipFrom`, 0.32 s).
5. The delete fails or is cancelled: hiding stops and the item is drawn again; the operation's notice says why.
   (15 s at most either way.)
6. At 1350 ms the renderer is disposed (texture, shaders, colour filters, paints, path).

`Stage.Dispose` (window closing) frees every effect and drops deletes still waiting for their picture (nothing
was deleted yet); deletes already queued are handled by the operation queue as before.

## Taking the picture

- Map: `RenderNode` draws the item again (`DrawNode` with its children) into its own raster surface at
  `min(screen scale, 2)` (the original's pixel ratio cap), translated to the item's rect, with `snapshotting` set:
  hover, selection, search-hit and drop highlights are left out (the original's `data-shred-ignore`).
- Classic list: the row's pixels as drawn this frame, copied from the window surface at screen resolution and
  made a raster image (a GPU snapshot would follow the surface).
- At most 8 million texture pixels (a folder card filling a 4K screen is scaled down); only the part of the item
  inside the pane is taken.
- No picture (no surface to copy from, allocation failed): the item is deleted without an effect.

## Extending it

- Another rectangular item: put its picture and rect into a `ShredJob` (or call `new ShredRenderer(new
  ShredPlan(w, h, options), image, scale)` and `Draw(canvas, origin, ms)` each frame while it returns true).
- Another profile: `ShredOptions.For(ShredQuality)` or `ShredOptions.Original with { … }`.
- See SHRED_EFFECT_INTEGRATION.md for the views and commands it is attached to and why.
