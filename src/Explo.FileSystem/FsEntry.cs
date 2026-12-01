// Explo, MIT License. See LICENSE.
namespace Explo.FileSystem;

public readonly record struct FsEntry(string Name, bool IsDirectory, long Size, DateTime ModifiedUtc, bool IsLink);

/// <summary>Cross-platform directory listing. Never follows links or junctions; unreadable entries are skipped.</summary>
public static class FsReader
{
    static readonly EnumerationOptions Options = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
    };

    public static List<FsEntry> List(string dir)
    {
        var list = new List<FsEntry>();
        try
        {
            foreach (var info in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", Options))
            {
                try
                {
                    // The attribute marks links and junctions on every platform; asking for LinkTarget would open
                    // each entry (found in QA: half a second on a file another thread was writing).
                    bool link = info.Attributes.HasFlag(FileAttributes.ReparsePoint);
                    bool isDir = info.Attributes.HasFlag(FileAttributes.Directory);
                    long size = !isDir && info is FileInfo fi ? fi.Length : 0;
                    list.Add(new FsEntry(info.Name, isDir, size, info.LastWriteTimeUtc, link));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return list;
    }
}
