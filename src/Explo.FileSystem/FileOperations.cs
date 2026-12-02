// Explo, MIT License. See LICENSE.
// Batch semantics (validate the whole batch first, skip items nested in others, copy beside itself as
// "name - Copy", never act on a drive root) follow UltraExplorer (https://github.com/So2K/UltraExplorer),
// src/UltraExplorer/Services/NativeShellService.cs. Copyright (c) 2026 UltraExplorer contributors, MIT License.

using System.Diagnostics;
using System.Threading.Channels;
using Explo.Core;

namespace Explo.FileSystem;

public enum OpKind { Copy, Move, Rename, Duplicate, NewFolder, NewFile, Trash, Delete, Undo, Extract, Compress, TestArchive }
public enum OpState { Queued, Running, Done, Failed, Cancelled }
public enum ConflictChoice { Replace, Skip, KeepBoth, Cancel }
/// <summary>What to do about an item that failed. SkipAll skips this and every later failure of the operation.</summary>
public enum ErrorChoice { Retry, Skip, Cancel, SkipAll }

/// <summary>An item already sits where another is going.</summary>
public sealed record Conflict(string Source, string Target, bool SourceIsDir, long SourceSize, DateTime SourceTime,
                              bool TargetIsDir, long TargetSize, DateTime TargetTime);

/// <summary>Questions an operation asks while it runs. The UI answers them; the operation waits.</summary>
public interface IOperationPrompts
{
    Task<(ConflictChoice Choice, bool ForAll)> ResolveConflict(FileOperation op, Conflict conflict);
    Task<ErrorChoice> ResolveError(FileOperation op, string path, Exception error);
}

/// <summary>One step that reverses part of a finished operation.</summary>
public abstract record UndoStep;
/// <summary>Something the operation created: undone by sending it to the trash (never destroyed outright).</summary>
public sealed record UndoCreated(string Path) : UndoStep;
/// <summary>Something the operation moved or renamed: undone by moving it back.</summary>
public sealed record UndoMoved(string From, string To) : UndoStep;
/// <summary>Something the operation sent to the trash: undone by restoring it.</summary>
public sealed record UndoTrashed(TrashToken Token) : UndoStep;

/// <summary>One queued or running file operation, observed by the UI.</summary>
public sealed class FileOperation
{
    static int nextId;
    public int Id { get; } = Interlocked.Increment(ref nextId);
    public OpKind Kind { get; init; }
    public IReadOnlyList<string> Sources { get; init; } = Array.Empty<string>();
    public string? TargetDir { get; init; }
    public string? NewName { get; init; }
    /// <summary>For Extract: the entries to take out of the archive (all when null), '/'-separated.</summary>
    public IReadOnlyList<string>? Entries { get; init; }
    /// <summary>For an Undo operation: the operation it reverses.</summary>
    public FileOperation? Reverses { get; init; }

    public OpState State { get; internal set; }
    /// <summary>What the operation does, in the interface language (made when read, so a language change shows).</summary>
    public string Title => TitleOf?.Invoke() ?? "";
    internal Func<string>? TitleOf { get; set; }
    public string? Current { get; internal set; }
    public string? Error { get; internal set; }
    long totalBytes, doneBytes;
    public long TotalBytes { get => Interlocked.Read(ref totalBytes); internal set => Interlocked.Exchange(ref totalBytes, value); }
    public long DoneBytes => Interlocked.Read(ref doneBytes);
    internal void AddBytes(long n) => Interlocked.Add(ref doneBytes, n);
    public int TotalItems { get; internal set; }
    public int DoneItems { get; internal set; }
    public int Skipped { get; internal set; }
    public readonly Stopwatch Clock = new();
    /// <summary>Paths the operation made (copies, new items), e.g. to select them.</summary>
    public List<string> Results { get; } = new();
    internal readonly List<UndoStep> UndoSteps = new();
    /// <summary>What undoing this operation would do (read-only).</summary>
    public IReadOnlyList<UndoStep> UndoStepsView => UndoSteps;
    internal readonly CancellationTokenSource Cts = new();
    public bool Undone { get; internal set; }
    /// <summary>Set when part of the operation cannot be undone (e.g. a replaced file with no trash).</summary>
    public bool Irreversible { get; internal set; }

    public bool Finished => State is OpState.Done or OpState.Failed or OpState.Cancelled;
    public bool CanUndo => Finished && Kind != OpKind.Undo && !Undone && UndoSteps.Count > 0;
    public double Fraction => TotalBytes > 0 ? Math.Clamp(DoneBytes / (double)TotalBytes, 0, 1) : TotalItems > 0 ? DoneItems / (double)TotalItems : 0;
    public void Cancel() { if (!Finished) Cts.Cancel(); }
    /// <summary>Signalled when the operation is cancelled (a waiting question then closes by itself).</summary>
    public CancellationToken Cancelled => Cts.Token;
}

/// <summary>
/// Runs file operations one at a time on a background thread. Copies stream with progress and can be
/// cancelled between and inside files; conflicts and errors are asked through <see cref="IOperationPrompts"/>;
/// every finished operation keeps the steps that undo it (a replaced or deleted item goes to the trash, so
/// undo never destroys data).
/// </summary>
public sealed class FileOperationQueue : IDisposable
{
    readonly ITrash? trash;
    readonly IOperationPrompts prompts;
    readonly Channel<FileOperation> channel = Channel.CreateUnbounded<FileOperation>();
    readonly List<FileOperation> all = new();
    readonly Task worker;
    const int Buffer = 1 << 20;

    /// <summary>Raised (on the worker thread) whenever an operation changes state or makes progress.</summary>
    public event Action<FileOperation>? Changed;

    public FileOperationQueue(ITrash? trash, IOperationPrompts prompts)
    {
        this.trash = trash; this.prompts = prompts;
        worker = Task.Run(Run);
    }

    public ITrash? Trash => trash;

    public IReadOnlyList<FileOperation> Operations { get { lock (all) return all.ToArray(); } }

    public FileOperation Enqueue(OpKind kind, IEnumerable<string> sources, string? targetDir = null, string? newName = null, IReadOnlyList<string>? entries = null)
    {
        var op = new FileOperation { Kind = kind, Sources = sources.ToArray(), TargetDir = targetDir, NewName = newName, Entries = entries };
        op.TitleOf = () => Describe(op);
        lock (all) { all.Add(op); if (all.Count > 200) all.RemoveAll(o => o.Finished && all.IndexOf(o) < all.Count - 100); }
        channel.Writer.TryWrite(op);
        Changed?.Invoke(op);
        return op;
    }

    /// <summary>Queues the reversal of the most recent operation that can be undone.</summary>
    public FileOperation? UndoLast()
    {
        FileOperation? last;
        lock (all) last = all.LastOrDefault(o => o.CanUndo);
        if (last == null) return null;
        var op = new FileOperation { Kind = OpKind.Undo, Reverses = last };
        op.TitleOf = () => L.F("Undo: {0}", last.Title);
        last.Undone = true;
        lock (all) all.Add(op);
        channel.Writer.TryWrite(op);
        Changed?.Invoke(op);
        return op;
    }

    public FileOperation? LastUndoable { get { lock (all) return all.LastOrDefault(o => o.CanUndo); } }

    string Describe(FileOperation op)
    {
        int n = op.Sources.Count;
        bool one = n == 1;
        string name = one ? Path.GetFileName(Path.TrimEndingDirectorySeparator(op.Sources[0])) : "";
        string? to = null;
        if (op.TargetDir != null)
        {
            var leaf = Path.GetFileName(Path.TrimEndingDirectorySeparator(op.TargetDir));
            to = leaf.Length > 0 ? leaf : op.TargetDir;
        }
        string bin = trash?.DisplayName ?? L.T("Recycle Bin");
        return op.Kind switch
        {
            OpKind.Copy => to == null
                ? one ? L.F("Copy \"{0}\"", name) : L.P(n, "Copy {0} item|Copy {0} items")
                : one ? L.F("Copy \"{0}\" to {1}", name, to) : L.P(n, "Copy {0} item to {1}|Copy {0} items to {1}", to),
            OpKind.Move => to == null
                ? one ? L.F("Move \"{0}\"", name) : L.P(n, "Move {0} item|Move {0} items")
                : one ? L.F("Move \"{0}\" to {1}", name, to) : L.P(n, "Move {0} item to {1}|Move {0} items to {1}", to),
            OpKind.Rename => one ? L.F("Rename \"{0}\" to \"{1}\"", name, op.NewName) : L.P(n, "Rename {0} item to \"{1}\"|Rename {0} items to \"{1}\"", op.NewName),
            OpKind.Duplicate => one ? L.F("Duplicate \"{0}\"", name) : L.P(n, "Duplicate {0} item|Duplicate {0} items"),
            OpKind.NewFolder => L.F("New folder \"{0}\"", op.NewName),
            OpKind.NewFile => L.F("New file \"{0}\"", op.NewName),
            OpKind.Trash => one ? L.F("Move \"{0}\" to the {1}", name, bin) : L.P(n, "Move {0} item to the {1}|Move {0} items to the {1}", bin),
            OpKind.Delete => one ? L.F("Delete \"{0}\" permanently", name) : L.P(n, "Delete {0} item permanently|Delete {0} items permanently"),
            OpKind.Extract => DescribeExtract(op, one, name, n, to),
            OpKind.Compress => one ? L.F("Compress \"{0}\" to \"{1}\"", name, op.NewName) : L.P(n, "Compress {0} item to \"{1}\"|Compress {0} items to \"{1}\"", op.NewName),
            OpKind.TestArchive => one ? L.F("Test \"{0}\"", name) : L.P(n, "Test {0} item|Test {0} items"),
            _ => op.Kind.ToString(),
        };
    }

    /// <summary>Title of an Extract: one archive (<paramref name="name"/>), all of it or some entries.</summary>
    static string DescribeExtract(FileOperation op, bool one, string name, int n, string? to)
    {
        if (op.Entries is { Count: > 0 } e)
        {
            int k = e.Count;
            string entry = e[0].Split('/')[^1];
            if (!one) return to == null
                ? k == 1 ? L.P(n, "Extract \"{1}\" from {0} item|Extract \"{1}\" from {0} items", entry) : L.P(n, "Extract {1} items from {0} item|Extract {1} items from {0} items", k)
                : k == 1 ? L.P(n, "Extract \"{1}\" from {0} item to {2}|Extract \"{1}\" from {0} items to {2}", entry, to) : L.P(n, "Extract {1} items from {0} item to {2}|Extract {1} items from {0} items to {2}", k, to);
            return to == null
                ? k == 1 ? L.F("Extract \"{0}\" from \"{1}\"", entry, name) : L.P(k, "Extract {0} item from \"{1}\"|Extract {0} items from \"{1}\"", name)
                : k == 1 ? L.F("Extract \"{0}\" from \"{1}\" to {2}", entry, name, to) : L.P(k, "Extract {0} item from \"{1}\" to {2}|Extract {0} items from \"{1}\" to {2}", name, to);
        }
        if (op.NewName != null)
            return one ? L.F("Extract \"{0}\" to \"{1}\"", name, op.NewName) : L.P(n, "Extract {0} item to \"{1}\"|Extract {0} items to \"{1}\"", op.NewName);
        return to == null
            ? one ? L.F("Extract \"{0}\"", name) : L.P(n, "Extract {0} item|Extract {0} items")
            : one ? L.F("Extract \"{0}\" to {1}", name, to) : L.P(n, "Extract {0} item to {1}|Extract {0} items to {1}", to);
    }

    async Task Run()
    {
        await foreach (var op in channel.Reader.ReadAllAsync())
        {
            if (op.Cts.IsCancellationRequested) { op.State = OpState.Cancelled; Changed?.Invoke(op); continue; }
            op.State = OpState.Running; op.Clock.Start();
            Changed?.Invoke(op);
            try
            {
                var ctx = new Ctx(this, op);
                await Execute(ctx);
                op.State = op.Cts.IsCancellationRequested ? OpState.Cancelled : OpState.Done;
            }
            catch (OperationCanceledException) { op.State = OpState.Cancelled; }
            catch (Exception ex) { op.State = OpState.Failed; op.Error = ex.Message; }
            op.Clock.Stop(); op.Current = null;
            Changed?.Invoke(op);
        }
    }

    /// <summary>Per-run state: "apply to all" answers.</summary>
    sealed class Ctx(FileOperationQueue q, FileOperation op)
    {
        public readonly FileOperationQueue Q = q;
        public readonly FileOperation Op = op;
        public ConflictChoice? AllConflicts;
        public bool SkipAllErrors;
        public CancellationToken Ct => Op.Cts.Token;
        long lastReport;
        public void Progress(bool force = false)
        {
            long now = Environment.TickCount64;
            if (!force && now - lastReport < 50) return;
            lastReport = now;
            Q.Changed?.Invoke(Op);
        }
    }

    async Task Execute(Ctx c)
    {
        var op = c.Op;
        foreach (var s in op.Sources)
        {
            if (NameRules.EndsInDotOrSpace(s)) throw new IOException(L.F("\"{0}\" ends in a dot or a space, which Windows tools mishandle; rename it first.", Path.GetFileName(s)));
            if (op.Kind is OpKind.Move or OpKind.Trash or OpKind.Delete or OpKind.Rename && NameRules.IsRoot(s)) throw new IOException(L.T("A drive root cannot be moved, renamed or deleted."));
        }
        switch (op.Kind)
        {
            case OpKind.Copy: await Transfer(c, move: false); break;
            case OpKind.Move: await Transfer(c, move: true); break;
            case OpKind.Duplicate: await Duplicate(c); break;
            case OpKind.Rename: await Rename(c); break;
            case OpKind.NewFolder: await Create(c, folder: true); break;
            case OpKind.NewFile: await Create(c, folder: false); break;
            case OpKind.Trash: await TrashItems(c); break;
            case OpKind.Delete: await DeleteItems(c); break;
            case OpKind.Undo: await UndoOp(c); break;
            case OpKind.Extract: await Extract(c); break;
            case OpKind.Compress: await Compress(c); break;
            case OpKind.TestArchive: TestArchive(c); break;
        }
    }

    // ---------- measuring ----------

    static (long bytes, int items) Measure(string path, CancellationToken ct)
    {
        if (File.Exists(path)) { try { return (new FileInfo(path).Length, 1); } catch (IOException) { return (0, 1); } }
        long b = 0; int n = 1;
        var stack = new Stack<string>(); stack.Push(path);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var d = stack.Pop();
            foreach (var e in FsReader.List(d))
            {
                n++;
                if (e.IsDirectory) { if (!e.IsLink) stack.Push(Path.Combine(d, e.Name)); }
                else b += e.Size;
            }
        }
        return (b, n);
    }

    void MeasureAll(Ctx c, IEnumerable<string> paths)
    {
        long b = 0; int n = 0;
        foreach (var p in paths) { var (pb, pn) = Measure(p, c.Ct); b += pb; n += pn; }
        c.Op.TotalBytes = b; c.Op.TotalItems = n;
        c.Progress(true);
    }

    // ---------- error handling ----------

    /// <summary>Runs an action, asking Retry / Skip / Cancel when it fails. Returns false when skipped.</summary>
    async Task<bool> Guard(Ctx c, string path, Action action)
    {
        while (true)
        {
            c.Ct.ThrowIfCancellationRequested();
            try { action(); return true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && ex is not OperationCanceledException)
            {
                if (c.SkipAllErrors) { c.Op.Skipped++; return false; }
                c.Op.Current = path;
                var choice = await prompts.ResolveError(c.Op, path, ex);
                if (choice == ErrorChoice.SkipAll) c.SkipAllErrors = true;
                if (choice is ErrorChoice.Skip or ErrorChoice.SkipAll) { c.Op.Skipped++; return false; }
                if (choice == ErrorChoice.Cancel) { c.Op.Cts.Cancel(); throw new OperationCanceledException(); }
            }
        }
    }

    async Task<ConflictChoice> AskConflict(Ctx c, string src, string dst)
    {
        if (c.AllConflicts is { } all) return all;
        bool sd = Directory.Exists(src), td = Directory.Exists(dst);
        var si = sd ? (FileSystemInfo)new DirectoryInfo(src) : new FileInfo(src);
        var ti = td ? (FileSystemInfo)new DirectoryInfo(dst) : new FileInfo(dst);
        var conflict = new Conflict(src, dst, sd, sd ? 0 : ((FileInfo)si).Length, si.LastWriteTime, td, td ? 0 : ((FileInfo)ti).Length, ti.LastWriteTime);
        var (choice, forAll) = await prompts.ResolveConflict(c.Op, conflict);
        if (forAll) c.AllConflicts = choice;
        if (choice == ConflictChoice.Cancel) { c.Op.Cts.Cancel(); throw new OperationCanceledException(); }
        return choice;
    }

    /// <summary>Gets an existing item out of the way: to the trash when possible (undo restores it), else deleted.</summary>
    async Task<bool> Displace(Ctx c, string target)
    {
        if (trash != null && trash.CanTrash(target))
        {
            TrashToken? token = null;
            if (!await Guard(c, target, () => token = trash.MoveToTrash(target))) return false;
            c.Op.UndoSteps.Add(new UndoTrashed(token!));
            return true;
        }
        c.Op.Irreversible = true;
        return await Guard(c, target, () => DeleteTree(target, c.Ct));
    }

    // ---------- copy / move ----------

    async Task Transfer(Ctx c, bool move)
    {
        var op = c.Op;
        var target = op.TargetDir ?? throw new IOException(L.T("No destination folder."));
        if (!Directory.Exists(target)) throw new DirectoryNotFoundException(L.F("The destination folder \"{0}\" does not exist.", target));
        var sources = move ? NameRules.WithoutNested(op.Sources) : op.Sources.Distinct(NameRules.PathComparer).ToArray();
        foreach (var s in sources)
        {
            if (!NameRules.Exists(s)) throw new FileNotFoundException(L.T("The item is no longer there; nothing was changed."), s);
            if (Directory.Exists(s) && NameRules.IsInside(target, s) && !(move && NameRules.PathsEqual(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(s))!, target)))
                throw new IOException(L.F("\"{0}\" cannot be put inside itself.", Path.GetFileName(s)));
        }
        MeasureAll(c, sources);
        foreach (var s in sources)
        {
            c.Ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(s));
            var dst = Path.Combine(target, name);
            if (NameRules.PathsEqual(s, dst))
            {
                if (move) { op.DoneItems++; continue; }             // moved into the folder it is in: nothing to do
                dst = NameRules.DuplicatePath(s);                  // copied beside itself, as Explorer does
                await CopyTop(c, s, dst);
                continue;
            }
            if (move) await MoveTop(c, s, dst); else await CopyTop(c, s, dst);
        }
    }

    async Task CopyTop(Ctx c, string src, string dst)
    {
        var result = await CopyItem(c, src, dst, record: true);
        if (result != null) c.Op.Results.Add(result);
    }

    /// <summary>
    /// Copies a file or folder; returns the path written, or null when skipped. With <paramref name="record"/>,
    /// an item this creates is added to the undo steps (inside a folder the copy created, the folder covers it;
    /// inside a folder merged into, each new item is recorded on its own).
    /// </summary>
    async Task<string?> CopyItem(Ctx c, string src, string dst, bool record)
    {
        c.Ct.ThrowIfCancellationRequested();
        bool srcDir = Directory.Exists(src);
        if (NameRules.Exists(dst))
        {
            bool dstDir = Directory.Exists(dst);
            var choice = await AskConflict(c, src, dst);
            if (choice == ConflictChoice.Skip) { c.Op.Skipped++; c.Op.AddBytes(srcDir ? 0 : SafeLength(src)); return null; }
            if (choice == ConflictChoice.KeepBoth) dst = NameRules.Unique(Path.GetDirectoryName(dst)!, Path.GetFileName(dst));
            // Replace a file (or a file with a folder): the old one goes to the trash first.
            // Replace a folder with a folder: merge, each clash inside asked on its own.
            else if (!(srcDir && dstDir) && !await Displace(c, dst)) return null;
        }
        if (srcDir)
        {
            bool created = !Directory.Exists(dst);
            if (!await Guard(c, dst, () => Directory.CreateDirectory(dst))) return null;
            if (created && record) c.Op.UndoSteps.Add(new UndoCreated(dst));
            c.Op.DoneItems++;
            foreach (var e in FsReader.List(src))
            {
                if (e.IsLink && e.IsDirectory) continue;           // never follow junctions
                await CopyItem(c, Path.Combine(src, e.Name), Path.Combine(dst, e.Name), record: !created);
            }
            await Guard(c, dst, () => Directory.SetLastWriteTimeUtc(dst, Directory.GetLastWriteTimeUtc(src)));
            return dst;
        }
        c.Op.Current = src;
        bool ok = await Guard(c, src, () => CopyFile(c, src, dst));
        if (ok && record) c.Op.UndoSteps.Add(new UndoCreated(dst));
        c.Op.DoneItems++;
        c.Progress();
        return ok ? dst : null;
    }

    static long SafeLength(string p) { try { return new FileInfo(p).Length; } catch (IOException) { return 0; } }

    void CopyFile(Ctx c, string src, string dst)
    {
        long written = 0;
        try
        {
            using (var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, Buffer, FileOptions.SequentialScan))
            using (var output = new FileStream(dst, FileMode.CreateNew, FileAccess.Write, FileShare.None, Buffer, FileOptions.SequentialScan))
            {
                output.SetLength(input.Length);
                var buf = new byte[Buffer];
                int n;
                while ((n = input.Read(buf, 0, buf.Length)) > 0)
                {
                    c.Ct.ThrowIfCancellationRequested();
                    output.Write(buf, 0, n);
                    written += n; c.Op.AddBytes(n);
                    c.Progress();
                }
                output.SetLength(written);
            }
            File.SetAttributes(dst, File.GetAttributes(src) & ~FileAttributes.ReadOnly);
            File.SetLastWriteTimeUtc(dst, File.GetLastWriteTimeUtc(src));
            if (File.GetAttributes(src).HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(dst, File.GetAttributes(dst) | FileAttributes.ReadOnly);
        }
        catch
        {
            // A half-written file is never left behind (cancel or failure).
            c.Op.AddBytes(-written);
            try { if (File.Exists(dst)) File.Delete(dst); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    async Task MoveTop(Ctx c, string src, string dst)
    {
        var moved = await MoveItem(c, src, dst);
        if (moved != null) c.Op.Results.Add(moved);
    }

    /// <summary>Moves a file or folder: a rename on the same volume, copy then delete across volumes.</summary>
    async Task<string?> MoveItem(Ctx c, string src, string dst)
    {
        c.Ct.ThrowIfCancellationRequested();
        bool srcDir = Directory.Exists(src);
        if (NameRules.Exists(dst))
        {
            bool dstDir = Directory.Exists(dst);
            var choice = await AskConflict(c, src, dst);
            if (choice == ConflictChoice.Skip) { c.Op.Skipped++; return null; }
            if (choice == ConflictChoice.KeepBoth) dst = NameRules.Unique(Path.GetDirectoryName(dst)!, Path.GetFileName(dst));
            else if (srcDir && dstDir)
            {
                // Merge: move each child in, then remove the emptied source folder.
                foreach (var e in FsReader.List(src)) await MoveItem(c, Path.Combine(src, e.Name), Path.Combine(dst, e.Name));
                if (!FsReader.List(src).Any()) await Guard(c, src, () => Directory.Delete(src));
                return dst;
            }
            else if (!await Displace(c, dst)) return null;
        }
        c.Op.Current = src;
        if (NameRules.SameVolume(src, dst))
        {
            long size = srcDir ? 0 : SafeLength(src);
            bool ok = await Guard(c, src, () => { if (srcDir) Directory.Move(src, dst); else File.Move(src, dst); });
            if (!ok) return null;
            c.Op.UndoSteps.Add(new UndoMoved(src, dst));
            c.Op.AddBytes(srcDir ? Measure(dst, c.Ct).bytes : size);
            c.Op.DoneItems++;
            c.Progress();
            return dst;
        }
        // Across volumes: copy, and only once the copy is whole, delete the source.
        var copied = await CopyItem(c, src, dst, record: false);
        if (copied == null) return null;
        if (!await Guard(c, src, () => DeleteTree(src, c.Ct))) return copied;
        c.Op.UndoSteps.Add(new UndoMoved(src, copied));
        return copied;
    }

    // ---------- other operations ----------

    async Task Duplicate(Ctx c)
    {
        MeasureAll(c, c.Op.Sources);
        foreach (var s in c.Op.Sources)
        {
            if (!NameRules.Exists(s)) throw new FileNotFoundException(L.T("The item is no longer there."), s);
            await CopyTop(c, s, NameRules.DuplicatePath(s));
        }
    }

    async Task Rename(Ctx c)
    {
        var src = c.Op.Sources[0];
        var name = c.Op.NewName ?? throw new IOException(L.T("No new name."));
        if (NameRules.Validate(name) is { } why) throw new IOException(why);
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(src)) ?? throw new IOException(L.T("The parent folder is unavailable."));
        var dst = Path.Combine(parent, name);
        if (!NameRules.Exists(src)) throw new FileNotFoundException(L.T("The item is no longer there."), src);
        bool caseOnly = NameRules.PathsEqual(src, dst);
        if (!caseOnly && NameRules.Exists(dst)) throw new IOException(L.F("\"{0}\" already exists here.", name));
        bool dir = Directory.Exists(src);
        await Guard(c, src, () =>
        {
            if (caseOnly && OperatingSystem.IsWindows())
            {
                // A change of capitals only: through a temporary name, which Windows needs for folders.
                var tmp = Path.Combine(parent, $".explo-rename-{Guid.NewGuid():N}");
                if (dir) { Directory.Move(src, tmp); Directory.Move(tmp, dst); } else { File.Move(src, tmp); File.Move(tmp, dst); }
            }
            else if (dir) Directory.Move(src, dst);
            else File.Move(src, dst);
        });
        c.Op.UndoSteps.Add(new UndoMoved(src, dst));
        c.Op.Results.Add(dst);
        c.Op.DoneItems = c.Op.TotalItems = 1;
    }

    async Task Create(Ctx c, bool folder)
    {
        var parent = c.Op.TargetDir ?? throw new IOException(L.T("No folder to create in."));
        var name = folder ? (string.IsNullOrWhiteSpace(c.Op.NewName) ? "New folder" : c.Op.NewName!.Trim()) : NameRules.NoteFileName(c.Op.NewName ?? "");
        if (NameRules.Validate(name) is { } why) throw new IOException(why);
        string path = NameRules.Unique(parent, name);
        await Guard(c, path, () =>
        {
            if (folder) Directory.CreateDirectory(path);
            else using (new FileStream(path, FileMode.CreateNew, FileAccess.Write)) { }
        });
        c.Op.UndoSteps.Add(new UndoCreated(path));
        c.Op.Results.Add(path);
        c.Op.DoneItems = c.Op.TotalItems = 1;
    }

    async Task TrashItems(Ctx c)
    {
        if (trash == null) throw new IOException((OperatingSystem.IsWindows() ? L.T("There is no Recycle Bin on this system.") : L.T("There is no trash on this system.")));
        var items = NameRules.WithoutNested(c.Op.Sources);
        c.Op.TotalItems = items.Length;
        foreach (var p in items)
        {
            c.Ct.ThrowIfCancellationRequested();
            if (!NameRules.Exists(p)) { c.Op.DoneItems++; continue; }
            if (!trash.CanTrash(p)) throw new IOException(L.F("\"{0}\" cannot go to the {1}; delete it permanently instead.", Path.GetFileName(p), trash.DisplayName));
            c.Op.Current = p;
            TrashToken? token = null;
            if (await Guard(c, p, () => token = trash.MoveToTrash(p))) c.Op.UndoSteps.Add(new UndoTrashed(token!));
            c.Op.DoneItems++;
            c.Progress();
        }
    }

    async Task DeleteItems(Ctx c)
    {
        var items = NameRules.WithoutNested(c.Op.Sources);
        MeasureAll(c, items);
        foreach (var p in items)
        {
            c.Ct.ThrowIfCancellationRequested();
            if (!NameRules.Exists(p)) continue;
            await Guard(c, p, () => DeleteTree(p, c.Ct, c));
        }
    }

    /// <summary>Deletes a file or folder tree. Links inside are removed, never followed.</summary>
    static void DeleteTree(string path, CancellationToken ct, Ctx? c = null)
    {
        if (File.Exists(path))
        {
            long len = SafeLength(path);
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
            if (c != null) { c.Op.AddBytes(len); c.Op.DoneItems++; c.Progress(); }
            return;
        }
        if (!Directory.Exists(path)) return;
        var info = new DirectoryInfo(path);
        if (info.LinkTarget != null || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) { Directory.Delete(path); return; }
        foreach (var e in FsReader.List(path))
        {
            ct.ThrowIfCancellationRequested();
            DeleteTree(Path.Combine(path, e.Name), ct, c);
        }
        info.Attributes = FileAttributes.Directory;
        Directory.Delete(path);
        if (c != null) { c.Op.DoneItems++; c.Progress(); }
    }

    // ---------- archives ----------

    /// <summary>
    /// Extracts into a hidden staging folder on the destination volume, then moves what came out into place,
    /// asking about clashes as a copy does. Nothing half-extracted is ever left in the destination, and undo
    /// sends what was extracted to the trash.
    /// </summary>
    async Task Extract(Ctx c)
    {
        var op = c.Op;
        var archive = op.Sources.Count == 1 ? op.Sources[0] : throw new IOException(L.T("Extract takes one archive."));
        var target = op.TargetDir ?? throw new IOException(L.T("No destination folder."));
        if (!File.Exists(archive)) throw new FileNotFoundException(L.T("The archive is no longer there."), archive);
        var reader = Archives.ReaderFor(archive) ?? throw new IOException(
            L.F("Explo cannot read \"{0}\": install 7-Zip (7-zip.org) for this format.", Path.GetFileName(archive)));
        Directory.CreateDirectory(target);
        var items = reader.List(archive, c.Ct);
        long total = 0;
        foreach (var i in items)
            if (op.Entries == null || op.Entries.Any(w => i.Path == w || i.Path.StartsWith(w + "/", StringComparison.Ordinal))) total += i.Size;
        op.TotalBytes = total;
        c.Progress(true);
        var staging = Path.Combine(target, $".explo-extract-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            File.SetAttributes(staging, File.GetAttributes(staging) | FileAttributes.Hidden);
            op.Current = archive;
            long last = 0;
            reader.Extract(archive, op.Entries, staging, done => { op.AddBytes(done - last); last = done; c.Progress(); }, c.Ct);
            if (Archives.OriginMark is { } mark)
                foreach (var f in Directory.EnumerateFiles(staging, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
                    mark.Propagate(archive, f);
            // Entries picked inside the archive come out at the top, not under their archive folders.
            var tops = new List<string>();
            if (op.Entries is { Count: > 0 })
            {
                foreach (var e in op.Entries)
                {
                    var p = Path.Combine(staging, e.Replace('/', Path.DirectorySeparatorChar));
                    if (NameRules.Exists(p)) tops.Add(p);
                }
            }
            else tops.AddRange(FsReader.List(staging).Select(e => Path.Combine(staging, e.Name)));
            string into = target;
            if (op.NewName != null)
            {
                // "Extract to folder": a new folder of its own, so there is nothing to clash with.
                into = NameRules.Unique(target, op.NewName);
                Directory.CreateDirectory(into);
                op.UndoSteps.Add(new UndoCreated(into));
                op.Results.Add(into);
            }
            op.TotalItems = tops.Count;
            foreach (var t in tops)
            {
                c.Ct.ThrowIfCancellationRequested();
                var placed = await PlaceExtracted(c, t, Path.Combine(into, Path.GetFileName(t)), record: op.NewName == null);
                if (placed != null && op.NewName == null) op.Results.Add(placed);
                op.DoneItems++;
            }
        }
        finally
        {
            try { DeleteTree(staging, CancellationToken.None); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Moves one extracted item from staging into place (a rename: same volume).</summary>
    async Task<string?> PlaceExtracted(Ctx c, string src, string dst, bool record)
    {
        bool srcDir = Directory.Exists(src);
        if (NameRules.Exists(dst))
        {
            bool dstDir = Directory.Exists(dst);
            var choice = await AskConflict(c, src, dst);
            if (choice == ConflictChoice.Skip) { c.Op.Skipped++; return null; }
            if (choice == ConflictChoice.KeepBoth) dst = NameRules.Unique(Path.GetDirectoryName(dst)!, Path.GetFileName(dst));
            else if (srcDir && dstDir)
            {
                // Merge into the existing folder: each clash inside is asked on its own.
                foreach (var e in FsReader.List(src)) await PlaceExtracted(c, Path.Combine(src, e.Name), Path.Combine(dst, e.Name), record: true);
                return dst;
            }
            else if (!await Displace(c, dst)) return null;
        }
        if (!await Guard(c, dst, () => { if (srcDir) Directory.Move(src, dst); else File.Move(src, dst); })) return null;
        if (record) c.Op.UndoSteps.Add(new UndoCreated(dst));
        return dst;
    }

    async Task Compress(Ctx c)
    {
        var op = c.Op;
        var target = op.TargetDir ?? throw new IOException(L.T("No destination folder."));
        var name = op.NewName ?? throw new IOException(L.T("No archive name."));
        if (NameRules.Validate(name) is { } why) throw new IOException(why);
        var sources = NameRules.WithoutNested(op.Sources);
        foreach (var s in sources) if (!NameRules.Exists(s)) throw new FileNotFoundException(L.T("The item is no longer there; nothing was changed."), s);
        MeasureAll(c, sources);
        var zip = NameRules.Unique(target, name);
        var partial = Path.Combine(target, $".explo-{Guid.NewGuid():N}.partial");
        try
        {
            long last = 0;
            ManagedArchiveReader.CreateZip(sources, partial, done => { op.AddBytes(done - last); last = done; c.Progress(); }, c.Ct);
            await Guard(c, zip, () => File.Move(partial, zip));
        }
        finally
        {
            try { if (File.Exists(partial)) File.Delete(partial); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        if (File.Exists(zip)) { op.UndoSteps.Add(new UndoCreated(zip)); op.Results.Add(zip); }
        op.DoneItems = op.TotalItems;
    }

    static void TestArchive(Ctx c)
    {
        var op = c.Op;
        var archive = op.Sources[0];
        var reader = Archives.ReaderFor(archive) ?? throw new IOException(L.F("Explo cannot read \"{0}\".", Path.GetFileName(archive)));
        op.TotalBytes = reader.List(archive, c.Ct).Sum(i => i.Size);
        op.Current = archive;
        long last = 0;
        reader.Test(archive, done => { op.AddBytes(done - last); last = done; c.Progress(); }, c.Ct);
        op.TotalItems = op.DoneItems = 1;
    }

    // ---------- undo ----------

    async Task UndoOp(Ctx c)
    {
        var target = c.Op.Reverses ?? throw new IOException(L.T("Nothing to undo."));
        var steps = target.UndoSteps.AsEnumerable().Reverse().ToArray();
        c.Op.TotalItems = steps.Length;
        foreach (var s in steps)
        {
            c.Ct.ThrowIfCancellationRequested();
            switch (s)
            {
                case UndoMoved m:
                    c.Op.Current = m.To;
                    if (!NameRules.Exists(m.To)) throw new IOException(L.F("\"{0}\" is no longer where it was moved; undo stopped.", Path.GetFileName(m.To)));
                    if (NameRules.Exists(m.From) && !NameRules.PathsEqual(m.From, m.To)) throw new IOException(L.F("\"{0}\" is taken again; undo stopped.", m.From));
                    await Guard(c, m.To, () =>
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(m.From)!);
                        if (Directory.Exists(m.To)) Directory.Move(m.To, m.From); else File.Move(m.To, m.From);
                    });
                    break;
                case UndoCreated cr:
                    c.Op.Current = cr.Path;
                    if (!NameRules.Exists(cr.Path)) break;
                    if (trash == null || !trash.CanTrash(cr.Path)) throw new IOException(L.F("\"{0}\" cannot be sent to the trash, so undo leaves it.", Path.GetFileName(cr.Path)));
                    await Guard(c, cr.Path, () => trash.MoveToTrash(cr.Path));
                    break;
                case UndoTrashed t:
                    c.Op.Current = t.Token.OriginalPath;
                    if (trash == null) break;
                    bool ok = false;
                    await Guard(c, t.Token.OriginalPath, () => ok = trash.Restore(t.Token));
                    if (!ok) throw new IOException(L.F("\"{0}\" could not be restored from the {1} (it was removed there, or its place is taken).", Path.GetFileName(t.Token.OriginalPath), trash.DisplayName));
                    c.Op.Results.Add(t.Token.OriginalPath);
                    break;
            }
            c.Op.DoneItems++;
            c.Progress();
        }
    }

    public void Dispose()
    {
        channel.Writer.TryComplete();
        lock (all) foreach (var o in all) o.Cancel();
    }
}
