# CLAUDE.md: working on Explo

## Ground rules

- The product name is **Explo** everywhere: assemblies, namespaces, window
  titles, installer, registry keys, state folders. Do not reintroduce any
  earlier working name of the project.
- Do not name Explo modules after the upstream apps (Chop, WarpTree,
  UltraExplorer). Those names appear only in attribution docs and in origin
  header comments.
- The upstream trees `../chop-0.5.8/`, `../WarpTree-0.3.0/` and
  `../UltraExplorer-1.3.0/` are **read-only references**. Never edit, move or
  delete them. Copy code into `Explo/` and adapt it there.

## Architecture rules

- Stack: Avalonia 11 + SkiaSharp + .NET 10, one custom-drawn surface (Chop's model). **No WPF**,
  and no WinForms in shared code.
- Shared projects target plain `net10.0` and must not call Windows APIs. Windows code goes in
  `Explo.Platform.Windows` behind an interface (`IShellService`, `IScanBackend`, `IPreviewProvider`)
  and is registered in `Explo.App/Program.cs` (`Bootstrap`).
- `Explo.UI` does not reference Avalonia; the window maps its input onto `Explo.UI.In` / `Keys`.
- Stage state is touched only on the render thread; background work hands results back with
  `Stage.Later`.
- Build and test: `powershell -File scripts\build.ps1`. Check UI changes with
  `Explo --shot out.png --root <folder> [--about] [--search q]` and look at the image.

## Attribution when porting code

Every file derived from upstream code starts with a header like:

```
// Explo, MIT License. See LICENSE.
// Derived from UltraExplorer (https://github.com/So2K/UltraExplorer),
//   src/UltraExplorer/Controls/NestedCanvas.Camera.cs
//   Copyright (c) 2026 UltraExplorer contributors, MIT License.
```

Keep any existing copyright notice in the ported code. When a file is ported,
update the mapping in `CREDITS.md`. When a dependency is added, add its license
text to `licenses/` and list it in `THIRD-PARTY-NOTICES.md`.

## Licensing constraints

- Explo is MIT. Add only MIT, BSD, Apache-2.0 or similarly permissive code
  to Explo's own binaries.
- GPL or LGPL tools (mpv, 7-Zip) stay separate, optional processes or DLLs.
- Chop's audio engine and its packages are out of scope.

## Key docs

- `docs/SOURCE_AUDIT.md`: what each upstream file does and where it goes.
- `docs/ARCHITECTURE.md`: projects, dependency direction, threading.
- `native/README.md`: what was ported from WarpTree and the C API.
- `PROJECT_STATUS.md`: current state and next steps.

## Do not

- Run upstream installers, updaters or registration scripts (Explorer and
  dialog replacement, COM registration) on the dev machine without an explicit
  request.
- Claim that upstream authors endorse or work on Explo.
