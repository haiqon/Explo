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
        Toast(L.T("Archives open read-only: extract the items first (right-click › Extract to…)."));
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
            WithLocal(path, OpeningVerb, local => NewTab(local));
            return;
        }
        if (!inside) { shell.Open(path); return; }
        WithLocal(path, OpeningVerb, local => shell.Open(local));
    }

    const string OpeningVerb = "Opening";

    /// <summary>Takes an entry out of its archive off the render thread, then continues with its real path.</summary>
    void WithLocal(string path, string verb, Action<string> then)
    {
        var name = Path.GetFileName(path);
        Toast(verb == OpeningVerb ? L.F("Opening \"{0}\" from the archive…", name) : L.F("{0} \"{1}\" from the archive…", verb, name));
        Task.Run(() =>
        {
            try
            {
                var local = ArchiveCache.Local(path) ?? throw new IOException("the entry could not be read");
                Later(() => then(local));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Later(() => Toast(L.F("Could not take \"{0}\" out of the archive: {1}", name, ex.Message)));
            }
        });
    }

    /// <summary>Copy inside an archive tab: the items are extracted to temporary copies, which go on the clipboard.</summary>
    void CopyFromArchive(string[] paths)
    {
        Toast(L.P(paths.Length, "Extracting {0:N0} item for the clipboard…|Extracting {0:N0} items for the clipboard…"));
        Task.Run(() =>
        {
            try
            {
                var locals = paths.Select(p => ArchiveCache.Local(p) ?? throw new IOException("an entry could not be read")).ToArray();
                Later(() =>
                {
                    if (!clipboard.SetFiles(locals, false)) { Toast(L.T("The clipboard is busy; try again.")); return; }
                    Toast(L.P(locals.Length, "Copied {0:N0} item from the archive|Copied {0:N0} items from the archive"));
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Later(() => Toast(L.F("Copy failed: {0}", ex.Message)));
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
        Input(L.T("Compress to zip"), L.P(paths.Length, "{0:N0} item into a new zip in {1}|{0:N0} items into a new zip in {1}", P.Fit(parent, 300, 12)), stem + ".zip", selectStem: true,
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
                add(L.T("Extract all to…"), "", () => ExtractTo(all: true), true);
                add(L.F("Extract to \"{0}\"", ArchiveFormats.StemOf(archive)), "", () => ExtractBeside(archive, ownFolder: true), File.Exists(archive));
                add(L.T("Test archive"), "", () => TestArchive(archive), true);
            }
            else add(items.Length == 1 ? L.T("Extract to…") : L.P(items.Length, "Extract {0} item to…|Extract {0} items to…"), "", () => ExtractTo(all: false), items.Length > 0);
            return;
        }
        if (items.Length == 1 && !ix!.IsDir(items[0]) && ix.PathOf(items[0]) is var path && ArchiveFormats.IsBrowsable(path))
        {
            bool readable = Archives.ReaderFor(path) != null;
            add(L.T("Open archive"), "", () => NewTab(path), readable);
            add(L.T("Extract here"), "", () => ExtractBeside(path, ownFolder: false), readable);
            add(L.F("Extract to \"{0}\"", P.Fit(ArchiveFormats.StemOf(path), 130, 12.5f)), "", () => ExtractBeside(path, ownFolder: true), readable);
            add(L.T("Test archive"), "", () => TestArchive(path), readable);
        }
        if (items.Length > 0) add(L.T("Compress to zip…"), "", AskCompress, true);
    }

    // ---------- headless helpers (tests) ----------

    public bool CurrentIsArchive { get { lock (Sync) return active.isArchive; } }
}
