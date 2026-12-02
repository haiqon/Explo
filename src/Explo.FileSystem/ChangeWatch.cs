// Explo, MIT License. See LICENSE.
// The batching policy (due at the earlier of a quiet spell after the last change and a longest wait after the
//   first: 150 / 500 ms for a local volume) and "an overflow means re-read, never guess" follow UltraExplorer
//   (https://github.com/So2K/UltraExplorer), src/UltraExplorer/Services/Watch/ChangeHub.cs.
//   Copyright (c) 2026 UltraExplorer contributors, MIT License.
using Explo.Core;

namespace Explo.FileSystem;

public enum ChangeKind
{
    Created,
    Deleted,
    /// <summary>Content or size changed.</summary>
    Changed,
    /// <summary>Renamed or moved: <see cref="FsChange.OldPath"/> is where it was.</summary>
    Renamed,
    /// <summary>The watcher lost track (buffer overflow, journal reset): everything under the path must be re-read.</summary>
    Rescan,
}

/// <summary>
/// One change on disk, with full paths. A rename whose old name is unknown (the USN journal read without
/// administrator rights gives ids, not names) has no <see cref="OldPath"/>, only the folder it left: <see cref="OldFolder"/>.
/// </summary>
public readonly record struct FsChange(ChangeKind Kind, string Path, string? OldPath = null, bool? IsDirectory = null, string? OldFolder = null);

/// <summary>
/// Watches a folder tree and reports changes in batches (a burst of changes arrives as one batch, a little after it
/// ends). Events are raised on a background thread.
/// </summary>
public interface IChangeWatcher : IDisposable
{
    string Root { get; }
    /// <summary>Short name of how changes are found, for the status line ("USN journal", "file system events").</summary>
    string Method { get; }
    event Action<IReadOnlyList<FsChange>>? Changes;
}

/// <summary>Creates the best watcher the platform has for a folder.</summary>
public interface IChangeWatcherFactory
{
    IChangeWatcher Create(string root);
}

/// <summary>The cross-platform choice: file system events (ReadDirectoryChangesW on Windows, inotify on Linux).</summary>
public sealed class DefaultChangeWatcherFactory : IChangeWatcherFactory
{
    public IChangeWatcher Create(string root) => new FileSystemChangeWatcher(root);
}

/// <summary>
/// Collects changes and hands them on as one batch once nothing new arrived for <see cref="Quiet"/> (or once
/// <see cref="MaxDelay"/> passed since the first one, so a long burst still shows progress). Duplicates are folded,
/// and a delete followed by a create of the same name in another folder becomes a move, so the item keeps its identity.
/// </summary>
public sealed class ChangeBatcher : IDisposable
{
    public TimeSpan Quiet = TimeSpan.FromMilliseconds(150);
    public TimeSpan MaxDelay = TimeSpan.FromMilliseconds(500);
    /// <summary>Above this many changes in one batch, a single rescan of the root is cheaper than applying each.</summary>
    public int MaxBatch = 20000;

    readonly string root;
    readonly Action<IReadOnlyList<FsChange>> flush;
    readonly List<FsChange> pending = new();
    readonly Timer timer;
    DateTime first;
    bool overflow, disposed;

    public ChangeBatcher(string root, Action<IReadOnlyList<FsChange>> flush)
    {
        this.root = root; this.flush = flush;
        timer = new Timer(_ => Flush(force: false));
    }

    public void Add(FsChange c)
    {
        lock (pending)
        {
            if (disposed) return;
            if (pending.Count == 0 && !overflow) first = DateTime.UtcNow;
            if (c.Kind == ChangeKind.Rescan && NameRules.PathsEqual(c.Path, root)) { overflow = true; pending.Clear(); }
            else if (!overflow)
            {
                if (pending.Count >= MaxBatch) { overflow = true; pending.Clear(); }
                else pending.Add(c);
            }
            var wait = DateTime.UtcNow - first >= MaxDelay ? TimeSpan.Zero : Quiet;
            timer.Change(wait, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Hands on what is pending now (tests; the timer calls it otherwise).</summary>
    public void Flush(bool force = true)
    {
        List<FsChange> batch;
        lock (pending)
        {
            if (disposed) return;
            if (overflow) { batch = new() { new FsChange(ChangeKind.Rescan, root) }; overflow = false; pending.Clear(); }
            else { if (pending.Count == 0) return; batch = Fold(pending); pending.Clear(); }
        }
        flush(batch);
    }

    /// <summary>Folds a raw sequence of changes into the smallest list that has the same effect.</summary>
    public static List<FsChange> Fold(IReadOnlyList<FsChange> raw)
    {
        var outList = new List<FsChange>(raw.Count);
        var seen = new HashSet<(ChangeKind, string)>();
        foreach (var c in raw)
        {
            // Renames keep their order (a chain a→b→c must be applied in sequence); others only once each.
            if (c.Kind != ChangeKind.Renamed && !seen.Add((c.Kind, c.Path.ToUpperInvariant()))) continue;
            outList.Add(c);
        }

        // Delete + create of the same name (and nothing else of that name) = a move between folders.
        var deletes = outList.Where(c => c.Kind == ChangeKind.Deleted).GroupBy(c => Path.GetFileName(c.Path), NameRules.PathComparer)
                             .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First(), NameRules.PathComparer);
        var creates = outList.Where(c => c.Kind == ChangeKind.Created).GroupBy(c => Path.GetFileName(c.Path), NameRules.PathComparer)
                             .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First(), NameRules.PathComparer);
        foreach (var (name, del) in deletes)
        {
            if (!creates.TryGetValue(name, out var cre) || NameRules.PathsEqual(del.Path, cre.Path)) continue;
            if (del.IsDirectory != null && cre.IsDirectory != null && del.IsDirectory != cre.IsDirectory) continue;
            outList.Remove(del);
            outList[outList.IndexOf(cre)] = new FsChange(ChangeKind.Renamed, cre.Path, del.Path, cre.IsDirectory);
        }
        return outList;
    }

    public void Dispose()
    {
        lock (pending) { disposed = true; pending.Clear(); }
        timer.Dispose();
    }
}

/// <summary>
/// Change watching with <see cref="FileSystemWatcher"/>: works on every platform .NET supports. When its buffer
/// overflows it reports a rescan of the root instead of silently missing changes.
/// </summary>
public sealed class FileSystemChangeWatcher : IChangeWatcher
{
    readonly FileSystemWatcher fsw;
    readonly ChangeBatcher batcher;

    public string Root { get; }
    public string Method => L.T("file system events");
    public event Action<IReadOnlyList<FsChange>>? Changes;

    public FileSystemChangeWatcher(string root)
    {
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (Root.Length == 2 && Root[1] == ':') Root += Path.DirectorySeparatorChar;   // "C:" means the current dir on C
        batcher = new ChangeBatcher(Root, b => Changes?.Invoke(b));
        fsw = new FileSystemWatcher(Root)
        {
            IncludeSubdirectories = true,
            InternalBufferSize = 64 * 1024,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite,
        };
        fsw.Created += (_, e) => batcher.Add(new FsChange(ChangeKind.Created, e.FullPath));
        fsw.Deleted += (_, e) => batcher.Add(new FsChange(ChangeKind.Deleted, e.FullPath));
        fsw.Changed += (_, e) => batcher.Add(new FsChange(ChangeKind.Changed, e.FullPath));
        fsw.Renamed += (_, e) => batcher.Add(new FsChange(ChangeKind.Renamed, e.FullPath, e.OldFullPath));
        fsw.Error += (_, _) => batcher.Add(new FsChange(ChangeKind.Rescan, Root));
        fsw.EnableRaisingEvents = true;
    }

    public void Dispose()
    {
        fsw.EnableRaisingEvents = false;
        fsw.Dispose();
        batcher.Dispose();
    }
}
