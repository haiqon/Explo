# Explo on Linux

Status: **builds for linux-x64; it has not been run on Linux yet.** No Linux machine, VM or WSL was
available while this was written, so everything below that needs a running Linux desktop is untested.

## What is there

| Part | Linux implementation | Verified |
|---|---|---|
| Window, input, drawing | Avalonia (X11, or XWayland on Wayland) + SkiaSharp; `libSkiaSharp.so` and `libHarfBuzzSharp.so` ship in the publish output | publish only |
| Scanning | Managed parallel walk; symlinks are listed, not followed; `/proc`, `/sys`, `/dev` and other pseudo filesystems (from `/proc/self/mountinfo`) are listed but not walked | parser tested on Windows |
| Moves | "Same volume" comes from the mount table (every Linux path has the root `/`), so a move to another mount copies and then deletes instead of failing with a cross-device error | lookup tested on Windows |
| Trash | freedesktop.org Trash in `$XDG_DATA_HOME/Trash` (`~/.local/share/Trash`), with restore for Undo; items on other mounts can't be trashed (delete permanently instead) | tests run on Windows against a temp trash folder |
| Watching | .NET `FileSystemWatcher` (inotify) | not on Linux |
| Open | `xdg-open` | not on Linux |
| Show in folder | `dbus-send` to `org.freedesktop.FileManager1.ShowItems` (Nautilus, Dolphin, Nemo, Caja, Thunar), else `xdg-open` on the folder | not on Linux |
| File clipboard | `wl-copy`/`wl-paste` on Wayland, `xclip` on X11; `x-special/gnome-copied-files` (GNOME, Cinnamon, MATE, Xfce) or `text/uri-list` on KDE. Without either tool, Explo keeps its own clipboard | format code tested on Windows |
| Terminal | `$TERMINAL`, else `x-terminal-emulator`, gnome-terminal, konsole, xfce4-terminal, kitty, alacritty, xterm | not on Linux |
| git, 7-Zip, VS Code | found on `PATH` (`git`, `7zz`/`7z`/`7za`, `code`) and run as processes | not on Linux |
| Automation lock | `FileShare.None` on `automation.lock` (an advisory lock between .NET processes on Unix) | not on Linux |

Not available on Linux: the native MFT engine (NTFS only), the Windows Shell menu ("More options"),
Open with…, the system Properties dialog, Shell thumbnails in Quick Look, Zone.Identifier marks.

## Building and running

```
dotnet publish src/Explo.App/Explo.App.csproj -c Release -r linux-x64 --self-contained false -o out/linux-x64
out/linux-x64/Explo
```

Needs the .NET 10 runtime (the tar.gz from `scripts/package.ps1` is self-contained and carries it), and for Avalonia on X11 the usual libraries
(libX11, libICE, libSM, fontconfig). Optional: `xclip` or `wl-clipboard`, `dbus-send`, `xdg-open`,
`git`, `7zz`.

`scripts/package.ps1` also writes `dist/Explo-<version>-linux-x64.tar.gz` (the same publish, with the
executable bit set on `Explo`). State goes to `~/.local/share/Explo`, or beside the executable when an
`Explo.portable` file is there.

## To check on a real machine

See "Linux" in `checklists/manual-qa.md`.
