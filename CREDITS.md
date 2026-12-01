# Credits: where Explo's components come from

Explo is one application, not a wrapper around other programs. Parts of it are derived from three
MIT-licensed upstream projects. Code taken from them keeps its original copyright notice, and every
derived file names its origin in a header comment. The original authors are credited below. They
are not part of Explo's development and have not endorsed it.

Status: **ported** = code is in Explo now; **planned** = mapped, not yet moved.

## From Chop (whostea), https://github.com/whostea/chop

| Upstream | Explo file | Status |
|---|---|---|
| `Anim.cs` (Anim, Spring) | `src/Explo.Animation/Spring.cs` | ported |
| `Ui.cs` (Th) | `src/Explo.Rendering/Theme.cs` | ported, palette extended |
| `Ui.cs` (drawing), `StageDraw.cs` (Glass) | `src/Explo.Rendering/Painter.cs` | ported |
| `Ui.cs` (widgets) | `src/Explo.UI/Ui.cs` | ported; Slider not yet, Link added |
| `Stage.cs` (IHost, In, frame loop, input queue) | `src/Explo.UI/Input.cs`, `Stage.cs` | adapted |
| `Stage.cs` (UpdateCamera, Zoom, pan inertia) | `src/Explo.UI/StageCanvas.cs` | adapted to the map |
| `Program.cs` (App, MainWindow, Surface, VisualHandler) | `src/Explo.App/Program.cs`, `MainWindow.cs` | adapted |
| `ProjectFile.cs`, autosave | Explo.Workspaces | planned |
| `setup/` | Explo.Setup | planned |

Not used: the audio engine (`Audio.cs`, `Engine.cs`, `Mixer.cs`, `Fft.cs`, `Probe.cs`,
`StageExport.cs`) and its packages.

## From WarpTree (So2K), https://github.com/So2K/WarpTree

| Upstream | Explo file | Status |
|---|---|---|
| `src/common.h`, `model.h`, `model.cpp` | `native/Explo.Native/src/` (same names) | ported |
| `src/scan.cpp`, `scan_mft.cpp`, `scan_walk.cpp` | `native/Explo.Native/src/` (same names) | ported |
| `src/search.cpp` | `native/Explo.Native/src/search.cpp` | ported |
| `src/app.cpp` (`SortedFiles`, forward declarations) | `native/Explo.Native/src/explo_api.cpp`, `engine.h` | ported |
| Flat CSR index layout | `src/Explo.StorageEngine/StorageIndex.cs` | adapted |
| Name signature prefilter | `src/Explo.Search/NameSearch.cs` | re-implemented in C# |
| Classic treemap view | `src/Explo.Visualization/Treemap.cs` | re-implemented (squarified) |
| `views.cpp`, `slices.cpp`, `ltree.cpp`, `city.cpp` | Explo.Visualization | planned |
| `bench.cpp`, `demo.cpp` | benchmarks/, tests | planned |

Details per file: [native/README.md](native/README.md).

## From UltraExplorer (So2K and contributors), https://github.com/So2K/UltraExplorer

UltraExplorer is WPF; Explo is Avalonia + Skia. Its behaviour and algorithms are reused, and its
XAML/WPF code is not carried over.

| Upstream | Explo | Status |
|---|---|---|
| Nested folders on one zoomable map (`Controls/NestedCanvas*`) | `src/Explo.UI/StageCanvas.cs` | concept adapted |
| `Services/Watch/` live change watching | Explo.FileSystem | planned |
| `Services/Search/` ranking, Everything client | Explo.Search, Explo.Platform.Windows | planned |
| `Services/Shell*`, `Services/Explorer*` | Explo.Shell, Explo.Platform.Windows | planned |
| Preview services, Quick Look, `Services/Archives/` | Explo.Preview, Explo.Platform.Windows | planned |
| Workspace, favorites, tags, split view, shelf | Explo.Workspaces, Explo.UI | planned |
