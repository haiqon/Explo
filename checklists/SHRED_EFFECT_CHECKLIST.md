# Shred effect checklist

Done = implemented, built, and checked as stated. See docs/SHRED_EFFECT_*.md.

- [x] SHRED-001 Audit of Explo: Stage frame phases, delete commands, operation queue, map and classic drawing,
      DPI (canvas matrix), Skia resource lifetimes
- [x] SHRED-002 Original sources read (B_0v_eez.js, Bn6BVIDQ.js, both CSS files; same as the supplied JSON);
      the original run in a browser and measured
- [x] SHRED-003 Formulas and timings documented (SHRED_EFFECT_ANALYSIS.md, SHRED_EFFECT_MATHEMATICS.md)
- [x] SHRED-004 Architecture: plan (Explo.Animation), renderer (Explo.Rendering), Stage integration (Explo.UI)
- [x] SHRED-005 Picture of the item: the map draws it again without screen-only marks; classic copies the row
- [x] SHRED-006 Overlay as a Stage phase over the map, under panels, cards and dialogs; no input
- [x] SHRED-007 Timeline: time-based, 27 keyframes per strip, linear sampling, CSS cubic Béziers
- [x] SHRED-008 Strips as textured meshes from one texture
- [x] SHRED-009 Four linked segments per strip, rows per segment, flattened like CSS
- [x] SHRED-010 Perspective 750 (strip) and 600 (segment)
- [x] SHRED-011 Blade: gradient pill, shadow, highlights, black slot, appear/disappear keyframes
- [x] SHRED-012 Feed through the slot (clip above, per-strip inset clip below)
- [x] SHRED-013 Strip motion: sway, drift, depth, rotation, curl, accelerated fall, fade
- [x] SHRED-014 Paper scraps (14) textured from the item
- [x] SHRED-015 Sparks (19): stars and soft dots, three colours
- [x] SHRED-016 Quality profiles: Original (default), Low, High, Ultra
- [x] SHRED-017 Reduced motion (Windows, GNOME) → fade 160 ms; setting Shredder / Fade / None
- [x] SHRED-018 Delete integration: Recycle Bin and permanent delete; failure brings the item back; no double delete
- [x] SHRED-019 Layout move into the gap (FLIP, 0.32 s, the original's curve) in the map and the classic list
- [x] SHRED-020 Animation Lab (command palette → Developer)
- [x] SHRED-021 Maths tests, including values measured from the original
- [x] SHRED-022 Functional tests deleting real text files in temporary folders
- [x] SHRED-023 Pictures: phases, Lab, mesh, 100/125/150/200 % scale, classic, fade
- [x] SHRED-024 Profiling (CPU raster): 1.16 ms a shred frame, 10 at once 13.5 ms
- [x] SHRED-025 Memory: 1,000 shreds, managed memory and handles stable
- [x] SHRED-026 Build: 0 warnings, 0 errors; suite run
- [x] SHRED-027 Documentation
- [ ] Hands-on check in the real window (mouse and keyboard on a running Explo)
- [ ] GPU drawing time in the window; Linux and macOS
