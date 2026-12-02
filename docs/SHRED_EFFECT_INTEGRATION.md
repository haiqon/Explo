# Shred effect: integration

## Where it plays

| Command | Effect |
|---|---|
| Delete (Recycle Bin / Trash), from the key, the menu or the palette | yes |
| Shift+Delete, "Delete permanently…" (after the confirmation) | yes |
| Duplicates card, Cleanup card | no: bulk deletes of up to thousands of files, under a card that covers the map |
| Delete from another program (seen by the watcher) | no: Explo didn't delete it |
| Undo of a delete (restores the item) | no |

Views: the **map** and the **classic list**, whose items are rectangles the view can leave out while they go.
Bubbles, sunburst, flame graph, tree and city draw circles, arcs and 3D boxes (a rectangular picture of a circle
shreds its background too), and the tiles view is one bitmap the item can't be left out of: there the item is
deleted without an effect. At most 24 effects play at once; items off screen get none.

## Settings

Settings → General → **Delete animation**: Shredder (default) / Fade / None (`WorkspaceState.DeleteAnimation`).
When the system asks for less motion (Windows: Settings → Accessibility → Visual effects → Animation effects
off; GNOME: `org.gnome.desktop.interface enable-animations false`) the shredder becomes the fade, as in the
original, and the layout doesn't slide. The fade: opacity to 0 over 160 ms (`ease`), gone at 170 ms.

## Differences from the original

- The original deletes after the animation (1.35 s later). Explo queues the delete on the frame the picture is
  taken: the effect shows the delete, it doesn't postpone it (closing the window during the animation doesn't
  lose a delete the user confirmed; a failure shows while the pieces still fall, and the item comes back).
- The original's fallback when the picture fails is a fade with scale 0.9. Explo has nothing to fade then (its
  items are drawn, not elements), so the item is deleted without an effect.
- In the classic list the picture is the row as drawn, with its selection highlight (the list draws rows in one
  pass; leaving the highlight out would need a second drawing path for rows).
- Light theme: Explo has only its dark theme. The blade keeps the original's dark colours, which read on both;
  the Animation Lab has a light background to check it.

## Animation Lab

Command palette (Ctrl+K) → **Animation Lab** (group Developer). A card with a sample item (a file card drawn
the way the map draws one, or the Explo logo on transparency):

- Play / Pause (Space), Stop, back to the start (Home), ← / → keyframe by keyframe, drag the timeline to scrub; the timeline marks
  the 27 keyframes and the end of the feed.
- Quality (Low, Original, High, Ultra), duration (0.5×, 1×, 2×), playback speed (0.1× to 1×).
- Sparks, paper scraps, blade, perspective and curl, show the mesh (triangle wireframe), light background,
  transparent sample, fixed seed and New seed.
- Figures: time, keyframe, phase, strips × segments, scraps, sparks, the effect's own drawing time, frame rate,
  effects playing in the map.

Shots: `Explo --shot out.png --root <folder> --lab 700 [--mesh]`; the effect on the selection without deleting:
`Explo --shot out.png --root <folder> --select name --shred-at 0.5 [--fade]`.
