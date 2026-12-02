# Manual QA on the real window

What tests and headless screenshots cannot cover: other programs, system dialogs, real mouse and
keyboard. Run Explo **not** as administrator, on a scratch folder (never on real data):

```powershell
mkdir $env:TEMP\explo-qa; dotnet run --project src\Explo.App -- $env:TEMP\explo-qa
```

## Clipboard with Explorer

- [ ] Copy files in Explorer, Ctrl+V on a folder in Explo: copied there
- [ ] Cut in Explorer, paste in Explo: moved; Explorer no longer shows them
- [ ] Ctrl+C in Explo, paste in Explorer: copied; Ctrl+X in Explo, paste in Explorer: moved
- [ ] Cut items are dimmed in Explo until something else is copied anywhere

## Drag and drop

- [ ] Drag from Explorer onto a folder card: green outline, "Move/Copy … to …" label, drop works
- [ ] Shift / Ctrl while dragging change the label and the result
- [ ] Drag from Explo onto the desktop or an Explorer window
- [ ] Drag within Explo onto another folder; dropping onto itself or its own subfolder is refused

## Shell

- [ ] Right-click → More options (Windows)… shows the native menu; its Delete goes to Explo's
      Recycle Bin flow, its Rename opens Explo's rename dialog
- [ ] Open with… shows the system chooser; Properties → Windows properties… shows the system sheet
- [ ] Enter / double-click opens a file in its default app

## Operations

- [ ] Copy a large file (>1 GB) across folders: progress, speed and time left move; ✕ cancels and
      leaves no partial file; the toast offers "Undo part done"
- [ ] Paste onto a name that exists: conflict dialog; "Do this for the remaining conflicts" applies
- [ ] A file open in another program (e.g. a Word document) while moving: error dialog with Skip all
- [ ] Del → Recycle Bin, then the toast's Undo restores it; Shift+Del asks, and is not undoable

## Live changes

- [ ] Create, rename, delete files in Explorer: the map follows within about half a second
- [ ] Rename the selected file in Explorer: it stays selected under its new name
- [ ] Unzip a large archive into the shown folder: the map keeps drawing smoothly while it updates
- [ ] Header pill reads "live · USN journal" on NTFS; on a USB stick (FAT/exFAT) "file system events"

## Installer (not yet done: it writes to the machine's Start menu, Desktop and registry)

- [ ] Setup with both shortcuts: Start menu and Desktop entries start Explo with its icon
- [ ] "Explo" in Settings → Apps with version 0.1.0-alpha and a size; Uninstall removes the folder,
      both shortcuts and the entry; %LOCALAPPDATA%\Explo (settings) is still there
- [ ] Setup again while Explo is open: installs; the open Explo keeps working until it is closed
- [ ] SmartScreen on a downloaded (unsigned) setup: "More info → Run anyway" is needed
- [ ] On a Windows machine without any .NET installed: setup, Explo and the portable zip start

## Linux (not yet done: no Linux machine was available)

- [ ] Starts on GNOME (Wayland and X11) and KDE Plasma; text renders with a system font
- [ ] Scan of / finishes without descending into /proc, /sys, /dev; home folder scan matches `du`
- [ ] Watching: create, rename, delete in a terminal show on the map
- [ ] Trash: Del moves to ~/.local/share/Trash (visible in the file manager's Trash), Undo restores
- [ ] Move a folder to a USB stick or other mount: copied, then removed; Undo brings it back
- [ ] Copy in Explo, paste in Nautilus / Dolphin; copy there, paste in Explo; cut keeps its meaning
- [ ] Show in folder selects the item in Nautilus / Dolphin; Open uses the default application
- [ ] Open terminal here; git badges with the distribution's git; 7z archives with 7zz
- [ ] A second Explo window does not run automatic rules a second time
