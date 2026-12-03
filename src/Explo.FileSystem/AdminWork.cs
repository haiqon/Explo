// Explo, MIT License. See LICENSE.
using Explo.Core;

namespace Explo.FileSystem;

/// <summary>The only things a task can have done with administrator rights.</summary>
public enum AdminVerb
{
    CreateFolder, CreateFile,
    /// <summary>Copies one file to a new path; never overwrites.</summary>
    CopyFile,
    /// <summary>Renames or moves on one volume; never overwrites.</summary>
    Move,
    /// <summary>Gives a folder the modified time of another.</summary>
    StampFolder,
    /// <summary>Removes one file, or a folder with everything in it (links inside are removed, not followed).</summary>
    Delete,
    /// <summary>Removes a folder only when it is empty: what is left of a moved folder.</summary>
    DeleteEmptyFolder,
    Trash, Restore,
}

/// <summary>One step of a file operation that was refused to the user's normal rights.</summary>
public sealed record AdminStep(AdminVerb Verb, string Path, string? Target = null, TrashToken? Token = null);

/// <summary>Starts the process that does refused steps with administrator rights. Only where the platform has one.</summary>
public interface IAdminHelper
{
    /// <summary>Asks for permission and starts a helper for one task. Null when the user said no.</summary>
    IAdminSession? Start(CancellationToken ct);
}

/// <summary>A running helper. It ends when this is disposed (the task is over).</summary>
public interface IAdminSession : IDisposable
{
    /// <summary>Does one step. Throws IOException or UnauthorizedAccessException as the same step here would.</summary>
    TrashToken? Run(AdminStep step, Action<long>? bytes, CancellationToken ct);
}

/// <summary>What the helper process does for each step.</summary>
public static class AdminWork
{
    /// <param name="bytes">Told about progress; may throw to stop (the asking side went away).</param>
    public static TrashToken? Run(AdminStep s, ITrash? trash, Action<long>? bytes, CancellationToken ct)
    {
        if (!System.IO.Path.IsPathFullyQualified(s.Path) || s.Target != null && !System.IO.Path.IsPathFullyQualified(s.Target))
            throw new IOException(L.T("No destination folder."));
        if (NameRules.IsRoot(s.Path) && s.Verb is not (AdminVerb.CreateFolder or AdminVerb.CreateFile))
            throw new IOException(L.T("A drive root cannot be moved, renamed or deleted."));
        switch (s.Verb)
        {
            case AdminVerb.CreateFolder: Directory.CreateDirectory(s.Path); break;
            case AdminVerb.CreateFile: using (new FileStream(s.Path, FileMode.CreateNew, FileAccess.Write)) { } break;
            case AdminVerb.CopyFile: FileWork.CopyFile(s.Path, s.Target!, bytes, ct); break;
            case AdminVerb.Move:
                if (Directory.Exists(s.Path)) Directory.Move(s.Path, s.Target!); else File.Move(s.Path, s.Target!);
                break;
            case AdminVerb.StampFolder: Directory.SetLastWriteTimeUtc(s.Path, Directory.GetLastWriteTimeUtc(s.Target!)); break;
            case AdminVerb.Delete: FileWork.DeleteTree(s.Path, ct, (n, _) => bytes?.Invoke(n)); break;
            case AdminVerb.DeleteEmptyFolder:
                new DirectoryInfo(s.Path).Attributes = FileAttributes.Directory;
                Directory.Delete(s.Path);
                break;
            case AdminVerb.Trash: return (trash ?? throw new IOException(L.T("There is no Recycle Bin on this system."))).MoveToTrash(s.Path);
            case AdminVerb.Restore:
                if (trash == null || s.Token == null || !trash.Restore(s.Token)) throw new IOException(L.T("The item is no longer there."));
                return s.Token;
        }
        return null;
    }
}

/// <summary>Copying a file and deleting a tree: shared by the operation queue and the administrator helper.</summary>
static class FileWork
{
    const int Buffer = 1 << 20;

    /// <summary>Copies a file to a new path with its times and attributes. A half-written copy is removed again.</summary>
    public static void CopyFile(string src, string dst, Action<long>? bytes, CancellationToken ct)
    {
        long written = 0;
        bool made = false;
        try
        {
            using (var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, Buffer, FileOptions.SequentialScan))
            using (var output = new FileStream(dst, FileMode.CreateNew, FileAccess.Write, FileShare.None, Buffer, FileOptions.SequentialScan))
            {
                made = true;
                output.SetLength(input.Length);
                var buf = new byte[Buffer];
                int n;
                while ((n = input.Read(buf, 0, buf.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    output.Write(buf, 0, n);
                    written += n; bytes?.Invoke(n);
                }
                output.SetLength(written);
            }
            File.SetAttributes(dst, File.GetAttributes(src) & ~FileAttributes.ReadOnly);
            File.SetLastWriteTimeUtc(dst, File.GetLastWriteTimeUtc(src));
            if (File.GetAttributes(src).HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(dst, File.GetAttributes(dst) | FileAttributes.ReadOnly);
        }
        catch
        {
            // A half-written file is never left behind (cancel or failure); a file that was already there is not touched.
            if (made)
            {
                try { if (File.Exists(dst)) File.Delete(dst); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                try { bytes?.Invoke(-written); } catch (IOException) { }
            }
            throw;
        }
    }

    /// <summary>Deletes a file or folder tree. Links inside are removed, never followed. Each item removed is reported with its size.</summary>
    public static void DeleteTree(string path, CancellationToken ct, Action<long, int>? removed = null)
    {
        if (File.Exists(path))
        {
            long len = 0;
            try { len = new FileInfo(path).Length; } catch (IOException) { }
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
            removed?.Invoke(len, 1);
            return;
        }
        if (!Directory.Exists(path)) return;
        var info = new DirectoryInfo(path);
        if (info.LinkTarget != null || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) { Directory.Delete(path); return; }
        foreach (var e in FsReader.List(path))
        {
            ct.ThrowIfCancellationRequested();
            DeleteTree(Path.Combine(path, e.Name), ct, removed);
        }
        info.Attributes = FileAttributes.Directory;
        Directory.Delete(path);
        removed?.Invoke(0, 1);
    }
}
