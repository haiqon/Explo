# Explo.Native

`Explo.Native.dll` is Explo's native storage engine: a fast disk scanner, a flat node model, and
a name search. It is exposed through a flat C ABI (`Explo.Native/include/explo_native.h`) that the
managed side calls through P/Invoke. Target: x64, MSVC, C++20.

The engine is ported from **WarpTree 0.3.0** (https://github.com/So2K/WarpTree), copyright (c) 2026
So2K, MIT License. Every ported file carries an origin header. The upstream license text is at the
end of this file.

## Layout

```
native/
  Explo.Native/include/explo_native.h   public C API (version 1.1)
  Explo.Native/src/common.h             Node (52 bytes), VolScan, ParallelFor, ScanProgress
  Explo.Native/src/model.h / model.cpp  Model, BuildModel (CSR children, subtree totals, size sort, extensions)
  Explo.Native/src/scan.cpp             ScanTarget: picks MFT or walk
  Explo.Native/src/scan_mft.cpp         raw NTFS $MFT reader (read-only, needs elevation)
  Explo.Native/src/scan_walk.cpp        parallel FileFullDirectoryInfo walker
  Explo.Native/src/search.cpp           name signature prefilter + parallel substring search
  Explo.Native/src/engine.h             internal declarations (upstream kept them in app.cpp)
  Explo.Native/src/explo_api.cpp        C ABI, BFS renumbering, search tables
  tests/native_smoke.cpp                console smoke test
  build.ps1                             builds everything into native/build/
```

## Provenance

| Explo file | Upstream (WarpTree 0.3.0) | Changes |
|---|---|---|
| `src/common.h` | `src/common.h` | `namespace explo`; `WT_VERSION*` replaced by `EXPLO_ENGINE_UPSTREAM_VERSION`; new `ScanProgress` (counter, throttled callback, cancel flag) replaces the bare `std::atomic<uint64_t>*` progress; new `UnixToFileTime`. |
| `src/model.h`, `src/model.cpp` | same | `namespace explo`; `g_pcName` fixed to `"This PC"` (was set by the UI language in `app.cpp`). Algorithms unchanged. |
| `src/scan.cpp` | `src/scan.cpp` | Takes `ScanProgress*`; does not fall back to a walk when the MFT pass was cancelled. |
| `src/scan_walk.cpp` | `src/scan_walk.cpp` | Takes `ScanProgress*`; after cancellation, queued directories are drained without being enumerated. |
| `src/scan_mft.cpp` | `src/scan_mft.cpp` (incl. `IsElevated`) | Takes `ScanProgress*`; stops between chunks on cancel; env var `WT_MFT_THREADS` renamed to `EXPLO_MFT_THREADS` (read with `getenv_s`). |
| `src/search.cpp` | `src/search.cpp` | `SearchQuery` moved to `engine.h`. Algorithms unchanged. |
| `src/engine.h` | declarations at the top of `src/app.cpp` | Internal header. |
| `src/explo_api.cpp` | `SortedFiles()` from `src/app.cpp` | Otherwise new code. `SortedFiles` orders by logical size, then allocated size, because the API promises size order. Upstream ordered by allocated size first. |

**Not ported:** `app.cpp` (UI, settings, localisation, deletion UI), `gfx.*`, `views.*`, `slices.cpp`,
`city.*`, `ltree.*`, `demo.cpp`, `bench.cpp`, `crash.cpp`, `updater.cpp`, `res/`, `installer/`,
`release.ps1`. Still compiled but unused by the C API: `Model::Remove/Reposition/Dominant/VolumeOf/Path`,
`ExtractScan`, `ExtColor` (used by `BuildModel`), `FormatSize/FormatCount`, `QueryRefines`.

## How the API maps to the engine

- `explo_scan` normalises the path (`GetFullPathNameW`; `"X:"` means the drive root), checks that it
  exists and is a directory, and then runs `ScanTarget` with `forceWalk = (flags == EXPLO_SCAN_WALK_ONLY)`.
  AUTO uses the MFT reader only when the target is an NTFS drive root and the process is elevated.
  Otherwise, or when the MFT pass fails, it uses the walk. The result goes through `BuildModel`.
- `BuildModel` adds a virtual "This PC" node at index 0 and links children through `Model::kids`.
  `explo_api.cpp` re-lays the single volume out in BFS order. The scanned root becomes node 0, and
  each node's children become the contiguous ids `[first_child, first_child + child_count)`. The
  children keep WarpTree's sort order (allocated size descending, then logical size).
- Directory `size`/`allocated` are WarpTree's subtree totals. `mtime` is the upstream unix-seconds
  value converted back to FILETIME ticks, so it has one-second precision. For directories, `mtime`
  is the newest mtime in the subtree, as in WarpTree.
- `flags` exposes only `EXPLO_NODE_DIR`. The engine also tracks hidden, system, read-only,
  compressed, sparse and reparse flags (`NF_*` in `common.h`), which a future API version could expose.
- `explo_name`: the root's name is the full root path (for example `C:\Data` or `C:\`).
  `explo_path` joins the names from the root with `\`.
- `explo_search` matches files only (not folders), as in WarpTree's file list. On first use it
  builds the size-sorted file list and the 64-bit name signatures, then reuses them. It is
  thread-safe. The query syntax is the same as upstream: space-separated terms, all of which must
  occur, case-insensitive (Latin, Latin-1, Cyrillic and Greek folding). `*.ext` filters by extension.
  An empty query matches every file.
- Errors: `0` means success, a positive value is a Win32 error (for example 3 for path not found,
  267 for not a directory, 1223 for cancelled through the progress callback, 87 for invalid
  arguments, 8 for out of memory), and a negative value is an engine error (-1 the scan failed,
  -2 no root, -3 internal exception). For a bad id, `explo_name` and `explo_path` return 0 and write
  an empty string.
- API 1.1 adds `EXPLO_SCAN_MFT_ONLY` (fails instead of falling back to the walk, so a test can tell
  whether the MFT reader itself worked), `explo_note(ix, buf, cap)` (why a scan used the method it
  did, for example "not a drive root: walking") and `explo_last_note(buf, cap)` (the same for a scan
  that failed, per thread).
- The progress callback runs on scanner worker threads. It is throttled to about 20 calls per
  second, and two calls never overlap. Returning a non-zero value cancels the scan.

## Build

```powershell
powershell -ExecutionPolicy Bypass -File native\build.ps1          # Release
powershell -ExecutionPolicy Bypass -File native\build.ps1 -Debug   # Debug
```

The script finds `vcvars64.bat` (VS 18 Community path first, then `vswhere`) and imports its
environment. It then builds `native/build/Explo.Native.dll`, `.lib` and `.pdb`, and
`native/build/native_smoke.exe`. The flags are the ones in WarpTree's `build.bat`
(`/O2 /Oi /GL /Gy /W3 /EHsc /std:c++20 /utf-8 /MT /Zi`, LTCG), without `/arch:AVX2`, so the DLL
runs on any x64 CPU. The static CRT means the DLL depends only on KERNEL32 and ADVAPI32.

## Smoke test

```
native\build\native_smoke.exe <folder> [walk|auto|cancel] [query]
```

It prints the method, the node count, the root totals and the five largest children of the root,
then runs a search (default `*.cpp`). It also checks the CSR structure: every child points back to
its parent, and every directory's totals equal the sum of its children. `cancel` checks that a
progress callback returning non-zero gives error 1223.

## Known limitations

- Record mode (Explo): when the volume refuses raw reads and the physical disk cannot stand in, records
  come from `FSCTL_GET_NTFS_FILE_RECORD` on per-thread handles. Verified elevated on C: (BitLocker,
  Windows 11 26300): 25 s, 3,939,897 nodes, consistency check clean. The note reads
  "raw reads refused: MFT records through the file system".
- Before record mode, the MFT path was unchanged from upstream. It was run elevated, in the smoke test only (not the
  app), on this machine's C: and failed with "cannot read $MFT record: read=0 err=50": the volume is
  BitLocker-protected, which blocks raw reads, so AUTO fell back to the walk (3,935,466 nodes in
  288 s, totals within 0.4 % of the volume's used space). It has not yet been seen to succeed on an
  unencrypted NTFS volume. A possible path for encrypted volumes is `FSCTL_ENUM_USN_DATA`.
- Walk node ids use a 27-bit per-thread local index, as in upstream. One worker thread can hold
  about 134 M entries.
- Names longer than 65535 characters are truncated (`uint16_t nameLen`), as in upstream.

## WarpTree license

```
MIT License

Copyright (c) 2026 So2K

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```
