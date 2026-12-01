// Explo, MIT License. See LICENSE.
namespace Explo.UI;

/// <summary>Per-frame upkeep of state that lives outside Explo: the clipboard, and (later) the file system.</summary>
public sealed partial class Stage
{
    uint seenClipboard;
    float nextClipboardCheck;

    void WatchTick()
    {
        // Cut items stay dimmed only while the clipboard still holds that cut (another copy anywhere ends it).
        if (cutIds.Count > 0 && time >= nextClipboardCheck)
        {
            nextClipboardCheck = time + 0.5f;
            uint s = clipboard.Sequence;
            if (s != seenClipboard) { seenClipboard = s; if (s != cutSequence) cutIds.Clear(); }
        }
    }

    /// <summary>A new index replaced the old one: ids of the old one mean nothing now.</summary>
    void OnIndexReplaced()
    {
        cutIds.Clear();
        menu = null;
        dropTarget = NoId; DropTargetPath = null;
    }
}
