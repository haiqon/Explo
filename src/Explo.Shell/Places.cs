// Explo, MIT License. See LICENSE.
namespace Explo.Shell;

// Contracts for the Explorer-style file view (Files mode). The shared code depends only on these; the Windows
// implementations live in Explo.Platform.Windows and are registered in Explo.App Bootstrap. Each has a plain
// fallback so the view works (with less) on macOS and Linux.

/// <summary>What a navigation-pane entry is.</summary>
public enum PlaceKind { KnownFolder, OneDrive, Drive, NetworkDrive, NetworkLocation, RecycleBin }

/// <summary>
/// One entry of the navigation pane. <paramref name="Path"/> is a file-system path ("C:\", "\\server\share",
/// "C:\Users\me\Downloads"), or <see cref="Places.RecycleBin"/> for the Recycle Bin. Sizes are null when
/// unknown (a drive that is not ready, a network location).
/// </summary>
public sealed record NavPlace(string Name, string Path, PlaceKind Kind, long? TotalBytes = null, long? FreeBytes = null, bool Ready = true);

/// <summary>Where the navigation pane's entries come from.</summary>
public interface IShellPlaces
{
    /// <summary>Desktop, Downloads, Documents, Pictures, Music, Videos (those that exist), then OneDrive when configured.</summary>
    IReadOnlyList<NavPlace> KnownFolders();

    /// <summary>"This PC": local, removable and optical drives and mapped network drives, with labels and space.</summary>
    IReadOnlyList<NavPlace> Drives();

    /// <summary>Network locations the user added (Network Shortcuts) and recently used UNC shares; may be empty.</summary>
    IReadOnlyList<NavPlace> NetworkLocations();

    /// <summary>The shared folders of a server ("\\server"), for navigating to a bare server name. Empty when unreachable.</summary>
    IReadOnlyList<string> SharesOf(string server, CancellationToken ct);
}

public static class Places
{
    /// <summary>The pseudo-path the Recycle Bin is navigated to (shown as the bin's display name).</summary>
    public const string RecycleBin = "shell:RecycleBinFolder";
}

/// <summary>A small picture in BGRA8888 premultiplied pixels (no imaging library in the shared contracts).</summary>
public sealed record IconImage(int Width, int Height, byte[] Bgra);

/// <summary>The system's file icons and type names.</summary>
public interface IFileIcons
{
    /// <summary>
    /// The icon Windows shows for this item at about <paramref name="size"/> pixels (16, 32, 48 or 256), or null.
    /// Items of a plain type share one icon; .exe, .lnk and .ico have their own. Safe to call from any thread.
    /// </summary>
    IconImage? Icon(string path, bool isDirectory, int size);

    /// <summary>The type column text Explorer shows: "Text Document", "File folder", "JPG File".</summary>
    string TypeName(string path, bool isDirectory);
}

/// <summary>Shortcut (.lnk) resolution.</summary>
public interface ILinkResolver
{
    /// <summary>The path a .lnk points to, or null when it is broken or not a file-system target.</summary>
    string? Target(string lnkPath);
}

/// <summary>An item in the Recycle Bin.</summary>
public sealed record BinItem(string Name, string OriginalPath, DateTime DeletedUtc, long Size, bool IsDirectory, string DataPath);

/// <summary>Browsing and restoring the whole Recycle Bin (not only what Explo itself deleted).</summary>
public interface IRecycleBin
{
    /// <summary>Everything in the bins of all drives this user can read, newest first.</summary>
    IReadOnlyList<BinItem> List();

    /// <summary>
    /// Puts an item back at its original path (creating missing parent folders). When that path is taken, restores
    /// beside it as "name (2).ext". Returns the path it was restored to; throws IOException when it can't.
    /// </summary>
    string Restore(BinItem item);

    /// <summary>Deletes an item from the bin for good.</summary>
    void Delete(BinItem item);
}
