# Installing Explo

Packages come from `powershell -File scripts\package.ps1` and land in `dist\`:

| File | What it is |
|---|---|
| `Explo-<version>-win-x64-setup.exe` | Per-user installer. No administrator rights. |
| `Explo-<version>-win-x64-portable.zip` | Unzip anywhere and run `Explo.exe`. Settings stay beside it. |
| `Explo-<version>-linux-x64.tar.gz` | Unpack and run `./Explo` (see `docs/LINUX.md`). |

All three are **self-contained**: they carry the .NET 10 runtime (10.0.12), and the setup program also
carries the Windows Desktop runtime it is written with, so nothing has to be installed first. They are
not trimmed (Avalonia, COM interop and the shortcut code use reflection); the single files are
not compressed inside (a compressed bundle is unpacked into memory at every start: 70 MB more); the zip
and the setup compress them. Explo is ReadyToRun (compiled ahead of time). Sizes: setup 101 MB, portable
zip 53 MB, Linux tar.gz 52 MB.

`scripts\package.ps1 -FrameworkDependent` makes the earlier, smaller variant instead (setup 10 MB, zip
10 MB, tar.gz 8 MB), which needs the .NET 10 Runtime installed (and the .NET 10 Desktop Runtime for the
setup program; Windows offers to download a missing runtime). The first self-contained build downloads
.NET's runtime packs from NuGet.

The .NET runtime is MIT licensed; its license and third-party notices ship in
`licenses\third-party\runtime\dotnet-*`.

Explo itself is one executable. These files sit beside it:
- the native libraries: Skia, HarfBuzz, ANGLE on Windows, and Explo's storage engine on Windows;
- `LICENSE.txt`, `THIRD-PARTY-NOTICES.md` and `licenses\`.

The icon artwork is in `icons/` (`icon_16x16.png` to `icon_512x512@2x.png`). `assets\explo.ico` is built
from it with `Explo --icon assets\explo.ico icons`:
- sizes the folder has are used as they are; 20, 24, 40 and 48 px are resampled from the next larger image;
- 256 px is stored as PNG, the smaller sizes as 32-bit bitmaps, because GDI+ and some older Windows code
  read a PNG entry below 256 px as noise.

The exe, the window, the setup and its shortcuts use that `.ico`. The logo inside Explo (header, About)
is drawn from `icon_512x512.png`.

## Windows setup

`Explo-<version>-win-x64-setup.exe` installs into `%LOCALAPPDATA%\Programs\Explo`. It offers:
- a Start menu shortcut,
- a Desktop shortcut,
- running Explo when done.

It registers Explo under "Installed apps" (HKCU, current user only).

Running it again over an existing install replaces it:
- Files the new version no longer ships are removed.
- A file that is in use, such as a running Explo.exe, is renamed to `*.old`. The next install or uninstall deletes it.

Silent install for scripts:

```
Explo-<version>-win-x64-setup.exe /S [/D=folder] [/noshortcuts] [/noreg] [/norun]
```

Exit code 0 means installed.

### Uninstalling

Uninstall from Settings → Apps, which runs `Explo.exe --uninstall`.

It removes:
- exactly the files the installer recorded in `Explo.installed`;
- the folders those files leave empty;
- the Start menu and Desktop shortcuts, if they point into the install folder;
- the uninstall entry, if it names this folder.

It never removes:
- files you put into the install folder yourself;
- your settings in `%LOCALAPPDATA%\Explo`, which are kept for a later install.

`Explo.exe` cannot delete itself while it runs. A short script deletes the remaining files a few seconds after the process exits.

Close other Explo windows first: files they hold stay behind as `*.old`.

A folder without `Explo.installed` (a portable or development copy) is left alone.

## Portable

The zip holds the same files plus `Explo.portable`. While that file sits next to `Explo.exe`, settings, workspaces, rules and timeline snapshots go into a `Data` folder beside it. Nothing is written to `%LOCALAPPDATA%` or the registry.

Delete `Explo.portable` to switch that copy to the per-user folder.

The `EXPLO_STATE_DIR` environment variable still overrides both.

The Linux tarball has no marker, so state goes to `~/.local/share/Explo`. Create an empty `Explo.portable` beside `Explo` to make that copy portable.

## What was tested (2026-12-02)

Every step below ran inside a temporary folder, with the scratch `EXPLO_STATE_DIR` where it applied:

- **`/shot` render of the dialog.** See `screenshots/22-setup.png`.
- **Silent install (framework-dependent build).** `/S /D=<temp> /noshortcuts /noreg /norun` wrote 42 files and the manifest, and no uninstall entry.
- **Reinstall over a running installed Explo.exe.** The exe was renamed to `.old` and the new one written. Exit code 0.
- **`--uninstall` run from the installed Explo.exe.** It removed every recorded file, including its own exe through the scheduled script. A file the user added stayed. The `.old` files of a second Explo process that was still running stayed until that process ended, as described above.
- **Portable zip.** The real window started, titled "Explo", and closed cleanly. `Data\workspace.json` and `Data\timeline` were created beside the exe.
- **`InstallTests` (4 tests).** Cover:
  - state folder resolution;
  - install, upgrade and uninstall bookkeeping;
  - ignoring an uninstall in a folder the installer didn't create;
  - a zip entry that tries to escape the install folder.
- **Self-contained (same date).** With `DOTNET_ROOT` pointed at an empty folder and `dotnet` taken off
  `PATH`: silent setup (45 files), the dialog render, the installed Explo's real window (opened, titled
  "Explo", closed cleanly, state saved), a headless `--shot` from the portable zip, and uninstall all
  worked. Neither the setup nor Explo loaded a single module from the installed .NET. Not yet run on a
  machine that never had .NET installed (manual-qa.md).
- **Linux tarball.** Read back with Python's `tarfile`: valid, `Explo` mode 755, the libraries 644.

Not tested, to avoid writing to this machine's real Start menu, Desktop and registry:
- installing with shortcuts and the uninstall entry;
- uninstalling through Settings → Apps.

The code paths for those are Chop's, unchanged apart from the folder checks. They are listed in `checklists/manual-qa.md`.

The tarball has not been unpacked on Linux.
