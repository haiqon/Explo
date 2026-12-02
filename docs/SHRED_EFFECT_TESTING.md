# Shred effect: testing

`tests/Explo.Tests/ShredTests.cs`, 30 tests, all passing on 2026-12-02. Every file test works in its own
temporary folder: it writes `note.txt` (a text file), `second.txt` and four other files, then deletes the text
files through the real commands (Shift+Delete, Enter) on a headless Stage.

## Maths (ShredMathTests)

Feed curve; the reference profile's numbers (16 strips, 4 segments, 27 keyframes, 14 scraps, 19 sparks, 598 ms
feed, blade at half height, 1350 ms life); strips fed through the slot, falling below the item and fading;
same seed → same shred; linear keyframes; CSS Bézier values and monotonic curves; flat transforms are identity,
rotateX 90° collapses a segment, perspective scale at z = 75; the mesh at t = 0 covers the item without gaps and
maps its texture 1:1; the quality profiles; the same moment drawn after 30 fps and 144 fps steps gives identical
pixels; **values measured from the original in a browser at 0, 10, 25, 50, 75, 90, 100 %** (SHRED_EFFECT_ANALYSIS.md).

## Deleting files (ShredStageTests)

| Test | Checks |
|---|---|
| Deleting_a_text_file_shreds_it_and_the_file_is_gone | the shred starts; pixels below the item change at 0.66 s (strips falling: 31,055 px); the file is gone from disk and the map; the rest of the layout moved (FLIP); no frames after |
| Pressing_delete_again_while_it_plays_does_not_delete_twice | no second operation, no second confirmation |
| Two_items_shred_at_once | two effects, both files deleted |
| A_delete_that_fails_brings_the_item_back | the file open with no sharing: the delete fails or is cancelled, the file stays, the item is drawn again, no effect left |
| Fade_and_no_animation_still_delete | both settings delete; "None" starts no effect |
| Reduced_motion_turns_the_shredder_into_a_fade | |
| Without_a_surface_to_copy_from_the_delete_still_happens | no picture → delete without effect |
| Classic_view_shreds_a_row | |
| Views_with_round_or_3D_items_delete_without_the_animation | bubbles view |

## Load (ShredLoadTests)

1,000 shreds in a row with stable managed memory and handles; ten at once under 16 ms a frame on the CPU
(SHRED_EFFECT_PERFORMANCE.md). `IdleTests` checks the Animation Lab settles to no frames when paused.

## Pictures

- screenshots/23-shred.png: 0, 10, 25, 50, 65, 80, 90 % (`--shot … --select report.txt --shred-at t`).
- screenshots/24-animation-lab.png: the Lab at 700 ms.
- Checked by eye: 100 %, 125 %, 150 % and 200 % scale (`--scale`): the effect sits on the item and the text in
  the strips is sharp at 200 % (texture at 2×); the classic list; the fade; the mesh view.

## Not tested

- By hand in the real window (mouse and keyboard on a running Explo): not done in this session; the tests drive
  the same Stage code headless.
- GPU drawing (the tests draw on CPU surfaces), the light theme (Explo has none), Linux and macOS, window resize
  or scrolling during an effect (the effect stays where the item was, as the original's fixed overlay does).
- Closing the window during an effect: covered by code (`Stage.Dispose` → `DisposeShreds`), not by a test.
