// Explo, MIT License. See LICENSE.
// Naming rules follow UltraExplorer (https://github.com/So2K/UltraExplorer),
//   src/UltraExplorer/Services/NativeShellService.cs (Rename, CreateFolder, CreateNoteFile, GetDuplicatePath,
//   WithoutNested, ThrowIfAnyRoot, ThrowIfAnyNameEndDropped). Copyright (c) 2026 UltraExplorer contributors, MIT License.

using Explo.Core;

namespace Explo.FileSystem;

/// <summary>Validation and naming shared by every file operation.</summary>
public static class NameRules
{
    // Windows and macOS (APFS and HFS+ as formatted by default) ignore case in names; Linux file systems do not.
    public static readonly bool CaseInsensitive = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();
    public static readonly StringComparison PathComparison = CaseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    public static readonly StringComparer PathComparer = CaseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>Null when the name is valid for a new item, else why not.</summary>
    public static string? Validate(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return L.T("The name is empty.");
        if (name is "." or "..") return L.T("That name is reserved.");
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return L.T("The name contains characters that are not allowed.");
        if (OperatingSystem.IsWindows())
        {
            if (name.EndsWith('.') || name.EndsWith(' ')) return L.T("Windows does not allow a name ending in a dot or a space.");
            if (Reserved.Contains(Path.GetFileNameWithoutExtension(name))) return L.T("That name is reserved by Windows.");
        }
        if (name.Length > 255) return L.T("The name is too long.");
        return null;
    }

    /// <summary>
    /// A name ending in a dot or a space: Win32 APIs silently drop them, so an operation would act on another
    /// item. Such items (made by WSL or git) are refused rather than mishandled.
    /// </summary>
    public static bool EndsInDotOrSpace(string path)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return name.Length > 0 && (name.EndsWith('.') || name.EndsWith(' ')) && name is not "." and not "..";
    }

    public static bool IsRoot(string path) =>
        Path.GetPathRoot(path) is { Length: > 0 } root && PathsEqual(Path.TrimEndingDirectorySeparator(path), Path.TrimEndingDirectorySeparator(root));

    public static bool PathsEqual(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), PathComparison);

    /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or inside it.</summary>
    public static bool IsInside(string path, string folder)
    {
        var p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var f = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return p.Equals(f, PathComparison) || p.StartsWith(f + Path.DirectorySeparatorChar, PathComparison);
    }

    /// <summary>Drops items inside another item of the list: moving or deleting the outer one takes them along.</summary>
    public static string[] WithoutNested(IEnumerable<string> paths)
    {
        var list = paths.Distinct(PathComparer).ToArray();
        return list.Where(p => !list.Any(o => !ReferenceEquals(o, p) && !PathsEqual(o, p) && IsInside(p, o))).ToArray();
    }

    public static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    /// <summary>"name (2).ext", "name (3).ext"... the first that does not exist.</summary>
    public static string Unique(string folder, string name)
    {
        var target = Path.Combine(folder, name);
        if (!Exists(target)) return target;
        bool dir = Directory.Exists(target);
        string stem = dir ? name : Path.GetFileNameWithoutExtension(name), ext = dir ? "" : Path.GetExtension(name);
        for (int i = 2; ; i++)
        {
            target = Path.Combine(folder, $"{stem} ({i}){ext}");
            if (!Exists(target)) return target;
        }
    }

    /// <summary>Explorer's naming for a copy beside the original: "report - Copy.docx", "report - Copy (2).docx".</summary>
    public static string DuplicatePath(string path)
    {
        var folder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) ?? throw new IOException(L.T("The parent folder is unavailable."));
        bool dir = Directory.Exists(path);
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        string stem = dir ? name : Path.GetFileNameWithoutExtension(name), ext = dir ? "" : Path.GetExtension(name);
        var target = Path.Combine(folder, $"{stem} - Copy{ext}");
        for (int i = 2; Exists(target); i++) target = Path.Combine(folder, $"{stem} - Copy ({i}){ext}");
        return target;
    }

    /// <summary>A file name the user typed, given ".txt" when what follows the last dot does not read as an extension.</summary>
    public static string NoteFileName(string typed)
    {
        var name = string.IsNullOrWhiteSpace(typed) ? "New text file.txt" : typed.Trim();
        var ext = Path.GetExtension(name);
        if (ext.Length < 2 || ext.Contains(' ') || !ext.Skip(1).Any(char.IsLetter)) name += ".txt";
        return name;
    }

    /// <summary>
    /// True when a rename can move one onto the other. Windows: the same drive or share. Linux: the same mount
    /// (every path has the root "/" there, so the mount table decides). Elsewhere: the same path root.
    /// </summary>
    public static bool SameVolume(string a, string b)
    {
        a = Path.GetFullPath(a); b = Path.GetFullPath(b);
        if (!OperatingSystem.IsWindows() && Mounts.MountPointOf(a) is { } ma && Mounts.MountPointOf(b) is { } mb) return ma == mb;
        return string.Equals(Path.GetPathRoot(a), Path.GetPathRoot(b), PathComparison);
    }
}
