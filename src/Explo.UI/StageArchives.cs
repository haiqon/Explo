// Explo, MIT License. See LICENSE.
// Archives open as folders (in a tab of their own), are read-only there, and are extracted, packed and tested
// through the file-operation queue, as UltraExplorer's archive browsing does
//   (https://github.com/So2K/UltraExplorer, src/UltraExplorer/Services/Archives/ArchiveService.cs).
//   Copyright (c) 2026 UltraExplorer contributors, MIT License.

using Explo.FileSystem;

namespace Explo.UI;

public sealed partial class Stage
{
    /// <summary>The current tab shows an archive's contents (read-only).</summary>
    bool InArchive => cur.isArchive;

    /// <summary>Refuses a change inside an archive tab, saying why. True when refused.</summary>
    bool ReadOnlyHere()
    {
        if (!InArchive) return false;
        Toast("Archives open read-only: extract the items first (right-click › Extract to…).");
        return true;
    }

    /// <summary>The archive file this tab shows, for a path inside it.</summary>
    string ArchiveRoot => cur.scanRoot!;

    static bool IsBrowsableFile(string path) => ArchiveFormats.IsBrowsable(path) && (File.Exists(path) || ArchiveCache.IsInside(path));

    /// <summary>Opens a file: an archive as a tab of its own, an entry inside an archive through a temporary copy.</summary>
    void OpenFile(string path, bool archiveAsTab = true)
    {
        bool inside = ArchiveCache.IsInside(path);
        if (archiveAsTab && ArchiveFormats.IsBrowsable(path) && Archives.ReaderFor(path) != null && (inside || File.Exists(path)))
        {
            if (!inside) { NewTab(path); return; }
            WithLocal(path, "Opening", local => NewTab(local));
            return;
        }
        if (!inside) { shell.Open(path); return; }
        WithLocal(path, "Opening", local => shell.Open(local));
    }

    /// <summary>Takes an entry out of its archive off the render thread, then continues with its real path.</summary>
    void WithLocal(string path, string verb, Action<string> then)
    {
        var name = Path.GetFileName(path);
        Toast($"{verb} \"{name}\" from the archive…");
        Task.Run(() =>
        {
            try
            {
                var local = ArchiveCache.Local(path) ?? throw new IOException("the entry could not be read");
                Later(() => then(local));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Later(() => Toast($"Could not take \"{name}\" out of the archive: {ex.Message}"));
            }
        });
    }

    /// <summary>Copy inside an archive tab: the items are extracted to temporary copies, which go on the clipboard.</summary>
    void CopyFromArchive(string[] paths)
    {
        Toast($"Extracting {Items(paths.Length)} for the clipboard…");
        Task.Run(() =>
        {
            try
            {
                var locals = paths.Select(p => ArchiveCache.Local(p) ?? throw new IOException("an entry could not be read")).ToArray();
                Later(() =>
                {
                    if (!clipboard.SetFiles(locals, false)) { Toast("The clipboard is busy; try again."); return; }
                    Toast($"Copied {Items(locals.Length)} from the archive");
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Later(() => Toast("Copy failed: " + ex.Message));
            }
        });
    }

    /// <summary>Entry paths ('/'-separated) inside the archive for the selected items; empty for the archive itself.</summary>
    string[] SelectedEntries()
    {
        if (!InArchive || ix == null) return Array.Empty<string>();
        return SelectedItems().Select(i => Archives.Inner(ArchiveRoot, ix.PathOf(i))).Where(e => e.Length > 0).ToArray();
    }

    /// <summary>Extract from this archive tab: the selection (or everything) into a folder the user picks.</summary>
    void ExtractTo(bool all)
    {
        var archive = ArchiveRoot;
        var entries = all ? null : SelectedEntries();
        if (entries is { Length: 0 }) entries = null;
        Host?.PickFolder(dest => Later(() => Ops.Enqueue(OpKind.Extract, new[] { archive }, dest, entries: entries)));
    }

    /// <summary>Extract an archive on disk: beside it, or into a new folder named after it.</summary>
    void ExtractBeside(string archive, bool ownFolder)
    {
        var parent = Path.GetDirectoryName(archive)!;
        Ops.Enqueue(OpKind.Extract, new[] { archive }, parent, ownFolder ? ArchiveFormats.StemOf(archive) : null);
    }

    void TestArchive(string archive) => Ops.Enqueue(OpKind.TestArchive, new[] { archive });

    void AskCompress()
    {
        if (ReadOnlyHere()) return;
        var paths = SelectedPaths();
        if (paths.Length == 0 || ix == null) return;
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(paths[0]))!;
        string stem = paths.Length == 1
            ? (Directory.Exists(paths[0]) ? Path.GetFileName(Path.TrimEndingDirectorySeparator(paths[0])) : Path.GetFileNameWithoutExtension(paths[0]))
            : Path.GetFileName(Path.TrimEndingDirectorySeparator(parent)) is { Length: > 0 } n ? n : "Archive";
        Input("Compress to zip", $"{Items(paths.Length)} into a new zip in {P.Fit(parent, 300, 12)}", stem + ".zip", selectStem: true,
              NameRules.Validate,
              name => Ops.Enqueue(OpKind.Compress, paths, parent, name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? name : name + ".zip"));
    }

    /// <summary>Menu entries for archives: on an archive file, or anywhere inside an archive tab.</summary>
    void AddArchiveItems(Action<string, string, Action, bool> add, uint[] items, bool background)
    {
        if (InArchive)
        {
            var archive = ArchiveRoot;
            if (background)
            {
                add("Extract all to…", "", () => ExtractTo(all: true), true);
                add($"Extract to \"{ArchiveFormats.StemOf(archive)}\"", "", () => ExtractBeside(archive, ownFolder: true), File.Exists(archive));
                add("Test archive", "", () => TestArchive(archive), true);
            }
            else add(items.Length == 1 ? "Extract to…" : $"Extract {items.Length} items to…", "", () => ExtractTo(all: false), items.Length > 0);
            return;
        }
        if (items.Length == 1 && !ix!.IsDir(items[0]) && ix.PathOf(items[0]) is var path && ArchiveFormats.IsBrowsable(path))
        {
            bool readable = Archives.ReaderFor(path) != null;
            add("Open archive", "", () => NewTab(path), readable);
            add("Extract here", "", () => ExtractBeside(path, ownFolder: false), readable);
            add($"Extract to \"{P.Fit(ArchiveFormats.StemOf(path), 130, 12.5f)}\"", "", () => ExtractBeside(path, ownFolder: true), readable);
            add("Test archive", "", () => TestArchive(path), readable);
        }
        if (items.Length > 0) add("Compress to zip…", "", AskCompress, true);
    }

    // ---------- headless helpers (tests) ----------

    public bool CurrentIsArchive { get { lock (Sync) return active.isArchive; } }
}
