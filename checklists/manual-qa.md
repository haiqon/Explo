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
