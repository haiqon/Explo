// Explo, MIT License. See LICENSE.
using Explo.Core;
using System.Globalization;

namespace Explo.FileSystem;

/// <summary>Where a trashed item went, so it can be put back.</summary>
public sealed record TrashToken(string OriginalPath, string StoredPath, string? InfoPath, DateTime DeletedUtc, bool IsDirectory);

/// <summary>The platform's recycle bin / trash. Implemented by platform backends.</summary>
public interface ITrash
{
    string DisplayName { get; }
    bool CanTrash(string path);
    /// <summary>Moves the item to the trash. Returns how to restore it, or throws an IOException.</summary>
    TrashToken MoveToTrash(string path);
    /// <summary>Puts a trashed item back where it was. False when it is gone from the trash or its place is taken.</summary>
    bool Restore(TrashToken token);
}

/// <summary>
/// The freedesktop.org trash (Linux desktops): files/ and info/*.trashinfo under $XDG_DATA_HOME/Trash.
/// Only the home trash is used; items on another device are refused (moving them would copy the data).
/// The trash folder can be given explicitly, which tests use.
/// </summary>
public sealed class FreedesktopTrash : ITrash
{
    readonly string root;
    public string DisplayName => L.T("Trash");

    public FreedesktopTrash(string? trashDir = null)
    {
        root = trashDir ?? Path.Combine(
            Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } x ? x
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share"), "Trash");
    }

    string FilesDir => Path.Combine(root, "files");
    string InfoDir => Path.Combine(root, "info");

    public bool CanTrash(string path) => NameRules.Exists(path) && NameRules.SameVolume(path, root);

    public TrashToken MoveToTrash(string path)
    {
        if (!CanTrash(path)) throw new IOException(L.T("This item cannot be moved to the trash."));
        Directory.CreateDirectory(FilesDir); Directory.CreateDirectory(InfoDir);
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        // Reserve a unique name by creating its .trashinfo first (CreateNew), as the spec asks.
        string stored = name, info;
        for (int i = 2; ; i++)
        {
            info = Path.Combine(InfoDir, stored + ".trashinfo");
            if (!NameRules.Exists(Path.Combine(FilesDir, stored)))
            {
                try
                {
                    using var fs = new FileStream(info, FileMode.CreateNew, FileAccess.Write);
                    using var w = new StreamWriter(fs);
                    w.Write($"[Trash Info]\nPath={Uri.EscapeDataString(Path.GetFullPath(path)).Replace("%2F", "/")}\nDeletionDate={DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)}\n");
                    break;
                }
                catch (IOException) when (File.Exists(info)) { }
            }
            stored = $"{Path.GetFileNameWithoutExtension(name)}.{i}{Path.GetExtension(name)}";
        }
        var target = Path.Combine(FilesDir, stored);
        bool dir = Directory.Exists(path);
        try
        {
            if (dir) Directory.Move(path, target); else File.Move(path, target);
        }
        catch
        {
            File.Delete(info);
            throw;
        }
        return new TrashToken(Path.GetFullPath(path), target, info, DateTime.UtcNow, dir);
    }

    public bool Restore(TrashToken t)
    {
        if (!NameRules.Exists(t.StoredPath) || NameRules.Exists(t.OriginalPath)) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(t.OriginalPath)!);
        if (t.IsDirectory) Directory.Move(t.StoredPath, t.OriginalPath); else File.Move(t.StoredPath, t.OriginalPath);
        if (t.InfoPath != null) File.Delete(t.InfoPath);
        return true;
    }
}
