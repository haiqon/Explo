// Explo, MIT License. See LICENSE.
namespace Explo.UI;

/// <summary>Multiple selection: click, Ctrl+click (toggle), Shift+click (range among siblings), box, Ctrl+A.</summary>
public sealed partial class Stage
{
    HashSet<uint> sel => cur.sel;
    /// <summary>The focused item: what the info panel shows and keyboard commands start from.</summary>
    ref uint selected => ref cur.selected;
    /// <summary>Items on the clipboard as "cut", drawn dimmed until pasted or the clipboard changes.</summary>
    HashSet<uint> cutIds => cur.cutIds;
    ref uint cutSequence => ref cur.cutSequence;

    void Select(uint id)
    {
        sel.Clear(); sel.Add(id); selected = id; previewFor = NoId;
    }

    void Click(uint id)
    {
        if (ix == null) return;
        if (ctrl && id != 0)
        {
            if (!sel.Remove(id)) { sel.Remove(0); sel.Add(id); selected = id; }
            else if (sel.Count == 0) Select(0);
            else if (selected == id) selected = sel.First();
            previewFor = NoId;
        }
        else if (shift && id != 0 && selected != 0 && ix.Parent[id] == ix.Parent[selected])
        {
            // Range in the order the siblings are drawn (largest first).
            var sibs = ix.ChildIds(ix.Parent[id]);
            int a = IndexOf(sibs, selected), b = IndexOf(sibs, id);
            if (a < 0 || b < 0) { Select(id); return; }
            sel.Clear();
            for (int i = Math.Min(a, b); i <= Math.Max(a, b); i++) sel.Add(sibs[i]);
            selected = id; previewFor = NoId;
        }
        else Select(id);
    }

    static int IndexOf(IReadOnlyList<uint> l, uint v) { for (int i = 0; i < l.Count; i++) if (l[i] == v) return i; return -1; }

    /// <summary>Ctrl+A: everything in the folder the selection is in (or in the selected folder, when that is the root).</summary>
    void SelectAll()
    {
        if (ix == null) return;
        uint folder = selected == 0 ? 0 : ix.Parent[selected];
        var kids = ix.ChildIds(folder);
        if (kids.Count == 0) return;
        sel.Clear();
        foreach (var k in kids) sel.Add(k);
        if (!sel.Contains(selected)) selected = kids[0];
        previewFor = NoId;
    }

    /// <summary>Selected items without the root (operations never act on the scanned root itself).</summary>
    uint[] SelectedItems() => ix == null ? Array.Empty<uint>() : sel.Where(i => i != 0 && ix.IsAlive(i) && !cur.shredHide.Contains(i)).ToArray();

    string[] SelectedPaths() => SelectedItems().Select(i => ix!.PathOf(i)).ToArray();

    /// <summary>Drops ids that no longer exist; falls back to the nearest surviving ancestor.</summary>
    void PruneSelection(uint fallback)
    {
        if (ix == null) return;
        sel.RemoveWhere(i => !ix.IsAlive(i));
        cutIds.RemoveWhere(i => !ix.IsAlive(i));
        if (!ix.IsAlive(selected)) selected = sel.Count > 0 ? sel.First() : (ix.IsAlive(fallback) ? fallback : 0);
        if (sel.Count == 0) sel.Add(selected);
        if (!ix.IsAlive(hover)) hover = NoId;
    }

    /// <summary>The folder a paste or a new item goes into: the selected folder, else the selected item's folder.</summary>
    uint TargetFolder()
    {
        if (ix == null) return 0;
        if (sel.Count == 1 && ix.IsDir(selected)) return selected;
        return selected == 0 ? 0 : ix.Parent[selected];
    }
}
