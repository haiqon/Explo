// Explo, MIT License. See LICENSE.
// Drop rules (Shift moves, Ctrl copies, otherwise move within a volume and copy across volumes, asking each
//   source folder's volume once) follow UltraExplorer (https://github.com/So2K/UltraExplorer),
//   src/UltraExplorer/ViewModels/MainViewModel.cs, ShouldMove. Copyright (c) 2026 UltraExplorer contributors, MIT License.

using Explo.FileSystem;
using Explo.Rendering;
using SkiaSharp;

namespace Explo.UI;

/// <summary>Files dragged onto the map (from Explo itself or another app) drop into the folder under the pointer.</summary>
public sealed partial class Stage
{
    bool dragOver, dragCtrl, dragShift;
    string[] dragFiles = Array.Empty<string>();
    ref uint dropTarget => ref cur.dropTarget;

    /// <summary>The folder under the pointer during a drag. Written on the render thread, read by the window.</summary>
    public volatile string? DropTargetPath;

    /// <summary>What a drop would do: 0 nothing, 1 copy, 2 move. Safe to call from the window's thread.</summary>
    public int DropEffect(IReadOnlyList<string> files, bool ctrl, bool shift)
    {
        var target = DropTargetPath;
        if (target == null || files.Count == 0 || InArchive) return 0;
        foreach (var f in files)
        {
            // Never into itself or one of its own subfolders.
            if (NameRules.PathsEqual(f, target) || NameRules.IsInside(target, f)) return 0;
        }
        int effect = shift ? 2 : ctrl ? 1 : SameVolume(files, target) ? 2 : 1;
        // Moving items to the folder they are already in does nothing.
        if (effect == 2 && files.All(f => Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(f)) is { } p && NameRules.PathsEqual(p, target))) return 0;
        return effect;
    }

    /// <summary>Items of one folder share its volume, so each source folder is asked once.</summary>
    static bool SameVolume(IReadOnlyList<string> files, string target)
    {
        string asked = "";
        foreach (var f in files)
        {
            var folder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(f)) ?? f;
            if (asked.Length > 0 && NameRules.PathsEqual(folder, asked)) continue;
            if (!NameRules.SameVolume(f, target)) return false;
            asked = folder;
        }
        return true;
    }

    void OnDragOver(In e)
    {
        dragOver = true;
        dragCtrl = e.Ctrl; dragShift = e.Shift;
        if (e.Files != null) dragFiles = e.Files;
    }

    void OnDrop(In e)
    {
        dragOver = false;
        var files = e.Files ?? dragFiles;
        int effect = DropEffect(files, e.Ctrl, e.Shift);
        var target = DropTargetPath;
        dropTarget = NoId; DropTargetPath = null; dragFiles = Array.Empty<string>();
        if (effect == 0 || target == null) { DiagLog.Write("drop", $"refused: {DiagLog.Paths(files)}, target {(target == null ? "none" : '"' + target + '"')}"); return; }
        var op = EnqueueOp(effect == 2 ? OpKind.Move : OpKind.Copy, files, target);
        DiagLog.Write("drop", $"task {op.Id}: {(effect == 2 ? "move" : "copy")} {DiagLog.Paths(files)} to \"{target}\"");
    }

    void DrawDragFeedback()
    {
        if (!dragOver || ix == null && cur.files == null) return;
        int effect = DropEffect(dragFiles, dragCtrl, dragShift);
        var target = DropTargetPath;
        string name = target == null ? "" : Path.GetFileName(Path.TrimEndingDirectorySeparator(target)) is { Length: > 0 } n ? n : target;
        string what = dragFiles.Length == 1 ? Path.GetFileName(Path.TrimEndingDirectorySeparator(dragFiles[0])) : Items(dragFiles.Length);
        string label = effect switch
        {
            1 => L.F("Copy {0} to {1}", what, name),
            2 => L.F("Move {0} to {1}", what, name),
            _ => target == null ? L.T("Drop onto a folder") : L.F("Can't drop {0} here", what),
        };
        label = P.Fit(label, 380, 12);
        float tw = P.Measure(label, 12) + 28;
        float x = Math.Min(mx + 18, W - tw - 8), y = Math.Min(my + 22, H - 40);
        var r = new SKRect(x, y, x + tw, y + 30);
        P.Glass(r, 15, 1, effect == 0 ? Theme.Warn.A(0.6f) : Theme.Ok.A(0.6f));
        P.Text(label, r.Left + 14, r.MidY, 12, effect == 0 ? Theme.Warn : Theme.Text);
    }
}
