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
/// <summary>
/// What to do about an item that failed. SkipAll skips this and every later failure of the operation; Admin goes on
/// with administrator rights (offered when <see cref="FileOperation.CanUseAdmin"/>).
/// </summary>
public enum ErrorChoice { Retry, Skip, Cancel, SkipAll, Admin }

/// <summary>An item already sits where another is going.</summary>
public sealed record Conflict(string Source, string Target, bool SourceIsDir, long SourceSize, DateTime SourceTime,
                              bool TargetIsDir, long TargetSize, DateTime TargetTime);

/// <summary>Questions an operation asks while it runs. The UI answers them; the operation waits.</summary>
public interface IOperationPrompts
{
    Task<(ConflictChoice Choice, bool ForAll)> ResolveConflict(FileOperation op, Conflict conflict);
    Task<ErrorChoice> ResolveError(FileOperation op, string path, Exception error);
}

/// <summary>
/// The questions of a queue shared by several windows: each operation asks the window that started it
/// (<see cref="FileOperation.Asker"/>); one whose window has closed asks the most recently opened window still open.
/// </summary>
public sealed class PromptRouter : IOperationPrompts
{
    readonly List<IOperationPrompts> live = new();
    public void Add(IOperationPrompts p) { lock (live) live.Add(p); }
    public void Remove(IOperationPrompts p) { lock (live) live.Remove(p); }
    public IOperationPrompts? Any { get { lock (live) return live.Count > 0 ? live[^1] : null; } }

    public Task<(ConflictChoice Choice, bool ForAll)> ResolveConflict(FileOperation op, Conflict conflict) =>
        Any?.ResolveConflict(op, conflict) ?? Task.FromResult((ConflictChoice.Cancel, false));
    public Task<ErrorChoice> ResolveError(FileOperation op, string path, Exception error) =>
        Any?.ResolveError(op, path, error) ?? Task.FromResult(ErrorChoice.Cancel);
}

/// <summary>One step that reverses part of a finished operation.</summary>
public abstract record UndoStep;
/// <summary>Something the operation created: undone by sending it to the trash (never destroyed outright).</summary>
public sealed record UndoCreated(string Path) : UndoStep;
/// <summary>Something the operation moved or renamed: undone by moving it back.</summary>
public sealed record UndoMoved(string From, string To) : UndoStep;
/// <summary>Something the operation sent to the trash: undone by restoring it.</summary>
public sealed record UndoTrashed(TrashToken Token) : UndoStep;

/// <summary>An item a copy or move could not handle, with where it was going (a retry sends it there again).</summary>
public sealed record OpFailure(string Source, string TargetDir, string Error);

/// <summary>One queued or running file operation, observed by the UI.</summary>
public sealed class FileOperation
{
    static int nextId;
    public int Id { get; } = Interlocked.Increment(ref nextId);
    public OpKind Kind { get; init; }
    public IReadOnlyList<string> Sources { get; init; } = Array.Empty<string>();
    public string? TargetDir { get; init; }
    /// <summary>
    /// A copy or move whose items go to different folders (a retry of failed items, which sat at different depths):
    /// each source with its own destination folder. Null: every source goes to <see cref="TargetDir"/>.
    /// </summary>
    public IReadOnlyList<(string Source, string TargetDir)>? Pairs { get; init; }
    /// <summary>The operation this one retries (its failed items).</summary>
    public FileOperation? RetryOf { get; init; }
    /// <summary>Who answers this operation's questions (the window that started it); null: the queue's default.</summary>
    public IOperationPrompts? Asker { get; internal set; }
    /// <summary>The operation is waiting for an answer to a conflict or an error.</summary>
    public bool AwaitingAnswer { get; internal set; }
    /// <summary>The error being asked about is a refused access that <see cref="ErrorChoice.Admin"/> can get past.</summary>
    public bool CanUseAdmin { get; set; }
    readonly List<OpFailure> failures = new();
    readonly List<string> completed = new();
    /// <summary>Items that failed (skipped after an error, or not reached because the operation failed).</summary>
    public IReadOnlyList<OpFailure> Failures { get { lock (failures) return failures.ToArray(); } }
    public int FailureCount { get { lock (failures) return failures.Count; } }
    internal void AddFailure(OpFailure f) { lock (failures) failures.Add(f); }
    /// <summary>
    /// Moves across volumes whose copy is whole but whose original could not be deleted (source → copy). A retry
    /// then only deletes the original, so the file is neither copied again nor doubled.
    /// </summary>
    readonly Dictionary<string, string> copiedOnly = new(NameRules.PathComparer);
    internal void AddCopiedOnly(string source, string copy) { lock (copiedOnly) copiedOnly[source] = copy; }
    /// <summary>The whole copy an operation of this retry chain left for a source, if it still matches the source.</summary>
    internal string? FinishedCopyOf(string source)
    {
        for (var op = RetryOf; op != null; op = op.RetryOf)
        {
            string? copy;
            lock (op.copiedOnly) if (!op.copiedOnly.TryGetValue(source, out copy)) continue;
            try
            {
                var s = new FileInfo(source); var d = new FileInfo(copy);
                // FAT and exFAT keep times to two seconds.
                return s.Exists && d.Exists && s.Length == d.Length && Math.Abs((s.LastWriteTimeUtc - d.LastWriteTimeUtc).TotalSeconds) <= 2 ? copy : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }
        return null;
    }
    /// <summary>Top-level items that were completely handled (shown when an operation is cancelled part way).</summary>
    public IReadOnlyList<string> Completed { get { lock (completed) return completed.ToArray(); } }
    internal void AddCompleted(string s) { lock (completed) completed.Add(s); }
    /// <summary>The latest retry of the failed items.</summary>
    public FileOperation? RetriedBy { get; internal set; }
    /// <summary>Its failed items were taken over by a retry (which keeps its own failures); a cancelled retry does not count.</summary>
    public bool Retried => RetriedBy is { } r && r.State != OpState.Cancelled && !r.Cancelled.IsCancellationRequested;
    /// <summary>Finished, but some items failed and no retry took them over: they can be retried.</summary>
    public bool HasFailures => Finished && FailureCount > 0 && !Retried;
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

    /// <summary>Raised (on the worker thread) whenever an operation changes state or makes progress.</summary>
    public event Action<FileOperation>? Changed;

    public FileOperationQueue(ITrash? trash, IOperationPrompts prompts)
    {
        this.trash = trash; this.prompts = prompts;
        worker = Task.Run(Run);
    }

    public ITrash? Trash => trash;

    /// <summary>Does refused steps with administrator rights, when the user allows it; null where there is none.</summary>
    public IAdminHelper? AdminHelper { get; set; } = PlatformServices.Get<IAdminHelper>();

    public IReadOnlyList<FileOperation> Operations { get { lock (all) return all.ToArray(); } }

    public FileOperation Enqueue(OpKind kind, IEnumerable<string> sources, string? targetDir = null, string? newName = null, IReadOnlyList<string>? entries = null,
                                 IOperationPrompts? asker = null)
    {
        // The paths are fixed now: what the user picked and where to, whatever the window shows later.
        var op = new FileOperation { Kind = kind, Sources = sources.ToArray(), TargetDir = targetDir, NewName = newName, Entries = entries, Asker = asker };
        return Add(op);
    }

    FileOperation Add(FileOperation op)
    {
        op.TitleOf ??= () => Describe(op);
        lock (all) { all.Add(op); if (all.Count > 200) all.RemoveAll(o => o.Finished && all.IndexOf(o) < all.Count - 100); }
        channel.Writer.TryWrite(op);
        Changed?.Invoke(op);
        return op;
    }

    /// <summary>
    /// Queues the items of a copy or move that failed, each to the folder it was going to. They are checked again
    /// when the retry runs (source still there, destination reachable). Null when there is nothing to retry.
    /// </summary>
    public FileOperation? RetryFailed(FileOperation failed, IOperationPrompts? asker = null)
    {
        if (!failed.HasFailures || failed.Kind is not (OpKind.Copy or OpKind.Move)) return null;
        var pairs = failed.Failures.Select(f => (f.Source, f.TargetDir)).Distinct().ToArray();
        var op = new FileOperation
        {
            Kind = failed.Kind, Sources = pairs.Select(p => p.Source).ToArray(), Pairs = pairs,
            TargetDir = pairs.Select(p => p.TargetDir).Distinct(NameRules.PathComparer).Count() == 1 ? pairs[0].TargetDir : failed.TargetDir,
            RetryOf = failed, Asker = asker ?? failed.Asker,
        };
        op.TitleOf = () => L.F("Retry: {0}", Describe(op));
        failed.RetriedBy = op;
        return Add(op);
    }

    /// <summary>Forgets finished operations (the task list's "Clear"); those that can still be undone are kept.</summary>
    public void RemoveFinished()
    {
        lock (all) all.RemoveAll(o => o.Finished && !o.CanUndo && !o.HasFailures);
    }

    /// <summary>Operations a window asked about go to another one (or the default) when that window closes.</summary>
    public void Reassign(IOperationPrompts from, IOperationPrompts? to)
    {
        lock (all) foreach (var o in all) if (ReferenceEquals(o.Asker, from)) o.Asker = to;
    }

    /// <summary>Queues the reversal of the most recent operation that can be undone.</summary>
    public FileOperation? UndoLast(IOperationPrompts? asker = null)
    {
        FileOperation? last;
        lock (all) last = all.LastOrDefault(o => o.CanUndo);
        if (last == null) return null;
        var op = new FileOperation { Kind = OpKind.Undo, Reverses = last, Asker = asker };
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
            var ctx = new Ctx(this, op);
            try
            {
                await Execute(ctx);
                op.State = op.Cts.IsCancellationRequested ? OpState.Cancelled : OpState.Done;
            }
            catch (OperationCanceledException) { op.State = OpState.Cancelled; }
            catch (Exception ex) { op.State = OpState.Failed; op.Error = ex.Message; }
            finally { ctx.Admin?.Dispose(); }   // administrator rights last for one task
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
        /// <summary>The administrator helper the user allowed for this operation.</summary>
        public IAdminSession? Admin;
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

    IOperationPrompts PromptsFor(FileOperation op) => op.Asker ?? prompts;

    /// <summary>
    /// Runs an action, asking Retry / Skip / Cancel when it fails. Returns false when skipped. A skipped
    /// <paramref name="item"/> (source and destination folder of a copy or move) is kept for "Retry failed".
    /// <paramref name="admin"/> is the same action as a step for the administrator helper: when access was refused the
    /// user can allow it, for this operation only; <paramref name="viaAdmin"/> then gets what the step returned.
    /// </summary>
    async Task<bool> Guard(Ctx c, string path, Action action, (string Source, string TargetDir)? item = null,
                           AdminStep? admin = null, Action<TrashToken?>? viaAdmin = null)
    {
        while (true)
        {
            c.Ct.ThrowIfCancellationRequested();
            Exception ex;
            try { action(); return true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ex = e; }
            bool offer = Refused(ex) && admin != null && c.Admin == null && AdminHelper != null;
            if (Refused(ex) && admin != null && c.Admin is { } session)
            {
                try
                {
                    var result = session.Run(admin, n => { c.Op.AddBytes(n); c.Progress(); }, c.Ct);
                    viaAdmin?.Invoke(result);
                    return true;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ex = e; }
            }
            if (c.SkipAllErrors) { Failed(ex); return false; }
            c.Op.Current = path;
            ErrorChoice choice;
            c.Op.CanUseAdmin = offer;
            c.Op.AwaitingAnswer = true; c.Progress(true);
            try { choice = await PromptsFor(c.Op).ResolveError(c.Op, path, ex); }
            finally { c.Op.AwaitingAnswer = false; c.Op.CanUseAdmin = false; c.Progress(true); }
            if (choice == ErrorChoice.Admin && offer)
            {
                // Declined or not started: the question comes again, with the other answers.
                try { c.Admin = AdminHelper!.Start(c.Ct); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { DiagLog.Write("admin", "helper did not start: " + e.Message); }
                continue;
            }
            if (choice == ErrorChoice.SkipAll) c.SkipAllErrors = true;
            if (choice is ErrorChoice.Skip or ErrorChoice.SkipAll) { Failed(ex); return false; }
            if (choice == ErrorChoice.Cancel) { c.Op.Cts.Cancel(); throw new OperationCanceledException(); }
        }

        // Moving a folder reports a refused access as an IOException with code 5.
        static bool Refused(Exception ex) => ex is UnauthorizedAccessException || ex.HResult == unchecked((int)0x80070005);

        void Failed(Exception ex)
        {
            c.Op.Skipped++;
            if (item is { } i) c.Op.AddFailure(new OpFailure(i.Source, i.TargetDir, ex.Message));
        }
    }

    async Task<ConflictChoice> AskConflict(Ctx c, string src, string dst)
    {
        if (c.AllConflicts is { } all) return all;
        bool sd = Directory.Exists(src), td = Directory.Exists(dst);
        var si = sd ? (FileSystemInfo)new DirectoryInfo(src) : new FileInfo(src);
        var ti = td ? (FileSystemInfo)new DirectoryInfo(dst) : new FileInfo(dst);
        var conflict = new Conflict(src, dst, sd, sd ? 0 : ((FileInfo)si).Length, si.LastWriteTime, td, td ? 0 : ((FileInfo)ti).Length, ti.LastWriteTime);
        (ConflictChoice choice, bool forAll) answer;
        c.Op.AwaitingAnswer = true; c.Progress(true);
        try { answer = await PromptsFor(c.Op).ResolveConflict(c.Op, conflict); }
        finally { c.Op.AwaitingAnswer = false; c.Progress(true); }
        var (choice, forAll) = answer;
        if (forAll) c.AllConflicts = choice;
        if (choice == ConflictChoice.Cancel) { c.Op.Cts.Cancel(); throw new OperationCanceledException(); }
        return choice;
    }

    /// <summary>Gets an existing item out of the way: to the trash when possible (undo restores it), else deleted.</summary>
    async Task<bool> Displace(Ctx c, string target, (string, string)? item = null)
    {
        if (trash != null && trash.CanTrash(target))
        {
            TrashToken? token = null;
            if (!await Guard(c, target, () => token = trash.MoveToTrash(target), item, new(AdminVerb.Trash, target), k => token = k)) return false;
            c.Op.UndoSteps.Add(new UndoTrashed(token!));
            return true;
        }
        c.Op.Irreversible = true;
        return await Guard(c, target, () => FileWork.DeleteTree(target, c.Ct), item, new(AdminVerb.Delete, target));
    }

    // ---------- copy / move ----------

    async Task Transfer(Ctx c, bool move)
    {
        var op = c.Op;
        (string Source, string TargetDir)[] pairs;
        if (op.Pairs != null) pairs = op.Pairs.ToArray();
        else
        {
            var target = op.TargetDir ?? throw new IOException(L.T("No destination folder."));
            var sources = move ? NameRules.WithoutNested(op.Sources) : op.Sources.Distinct(NameRules.PathComparer).ToArray();
            pairs = sources.Select(s => (s, target)).ToArray();
        }
        bool retry = op.Pairs != null;
        try
        {
            // Everything is checked before anything changes: the destinations are reachable, the sources still there
            // (a retry skips the ones that went and keeps them as failed), nothing goes inside itself.
            foreach (var t in pairs.Select(p => p.TargetDir).Distinct(NameRules.PathComparer))
                if (!Directory.Exists(t)) throw new DirectoryNotFoundException(L.F("The destination folder \"{0}\" is not available.", t));
            var ready = new List<(string Source, string TargetDir)>();
            foreach (var (s, target) in pairs)
            {
                if (!NameRules.Exists(s))
                {
                    if (!retry) throw new FileNotFoundException(L.T("The item is no longer there; nothing was changed."), s);
                    op.AddFailure(new OpFailure(s, target, L.T("The item is no longer there.")));
                    continue;
                }
                if (Directory.Exists(s) && NameRules.IsInside(target, s) && !(move && NameRules.PathsEqual(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(s))!, target)))
                    throw new IOException(L.F("\"{0}\" cannot be put inside itself.", Path.GetFileName(s)));
                ready.Add((s, target));
            }
            pairs = ready.ToArray();
        }
        catch (Exception ex) when (ex is IOException)
        {
            // Nothing was done: every item stays to be retried once the problem is fixed (a drive plugged back in).
            foreach (var (s, t) in pairs) op.AddFailure(new OpFailure(s, t, ex.Message));
            throw;
        }
        MeasureAll(c, pairs.Select(p => p.Source));
        for (int i = 0; i < pairs.Length; i++)
        {
            var (s, target) = pairs[i];
            c.Ct.ThrowIfCancellationRequested();
            int failedBefore = op.FailureCount;
            try
            {
                var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(s));
                var dst = Path.Combine(target, name);
                string? done;
                if (NameRules.PathsEqual(s, dst))
                {
                    if (move) { op.DoneItems++; op.AddCompleted(s); continue; }   // moved into the folder it is in: nothing to do
                    done = await CopyTop(c, s, NameRules.DuplicatePath(s));       // copied beside itself, as Explorer does
                }
                else done = move ? await MoveTop(c, s, dst) : await CopyTop(c, s, dst);
                if (done != null && op.FailureCount == failedBefore) op.AddCompleted(s);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The operation stops here (the destination went away, say): this item and the ones not reached yet
                // are the failed ones.
                for (int j = i; j < pairs.Length; j++) op.AddFailure(new OpFailure(pairs[j].Source, pairs[j].TargetDir, ex.Message));
                throw;
            }
        }
    }

    async Task<string?> CopyTop(Ctx c, string src, string dst)
    {
        var result = await CopyItem(c, src, dst, record: true);
        if (result != null) c.Op.Results.Add(result);
        return result;
    }

    static string ParentOf(string path) => Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) ?? path;

    /// <summary>
    /// Copies a file or folder; returns the path written, or null when skipped. With <paramref name="record"/>,
    /// an item this creates is added to the undo steps (inside a folder the copy created, the folder covers it;
    /// inside a folder merged into, each new item is recorded on its own).
    /// </summary>
    async Task<string?> CopyItem(Ctx c, string src, string dst, bool record)
    {
        c.Ct.ThrowIfCancellationRequested();
        bool srcDir = Directory.Exists(src);
        var item = (src, ParentOf(dst));
        if (NameRules.Exists(dst))
        {
            bool dstDir = Directory.Exists(dst);
            var choice = await AskConflict(c, src, dst);
            if (choice == ConflictChoice.Skip) { c.Op.Skipped++; c.Op.AddBytes(srcDir ? 0 : SafeLength(src)); return null; }
            if (choice == ConflictChoice.KeepBoth) dst = NameRules.Unique(Path.GetDirectoryName(dst)!, Path.GetFileName(dst));
            // Replace a file (or a file with a folder): the old one goes to the trash first.
            // Replace a folder with a folder: merge, each clash inside asked on its own.
            else if (!(srcDir && dstDir) && !await Displace(c, dst, item)) return null;
        }
        if (srcDir)
        {
            bool created = !Directory.Exists(dst);
            if (!await Guard(c, dst, () => Directory.CreateDirectory(dst), item, new(AdminVerb.CreateFolder, dst))) return null;
            if (created && record) c.Op.UndoSteps.Add(new UndoCreated(dst));
            c.Op.DoneItems++;
            foreach (var e in FsReader.List(src))
            {
                if (e.IsLink && e.IsDirectory) continue;           // never follow junctions
                await CopyItem(c, Path.Combine(src, e.Name), Path.Combine(dst, e.Name), record: !created);
            }
            await Guard(c, dst, () => Directory.SetLastWriteTimeUtc(dst, Directory.GetLastWriteTimeUtc(src)), admin: new(AdminVerb.StampFolder, dst, src));
            return dst;
        }
        c.Op.Current = src;
        bool ok = await Guard(c, src, () => FileWork.CopyFile(src, dst, n => { c.Op.AddBytes(n); c.Progress(); }, c.Ct), item, new(AdminVerb.CopyFile, src, dst));
        if (ok && record) c.Op.UndoSteps.Add(new UndoCreated(dst));
        c.Op.DoneItems++;
        c.Progress();
        return ok ? dst : null;
    }

    static long SafeLength(string p) { try { return new FileInfo(p).Length; } catch (IOException) { return 0; } }

    async Task<string?> MoveTop(Ctx c, string src, string dst)
    {
        var moved = await MoveItem(c, src, dst);
        if (moved != null) c.Op.Results.Add(moved);
        return moved;
    }

    /// <summary>
    /// Moves a file or folder: a rename on the same volume. Across volumes a folder is made at the destination and
    /// its contents moved one by one, each original deleted only once its own copy is whole; a file that failed or
    /// was skipped stays where it was, with its folder.
    /// </summary>
    async Task<string?> MoveItem(Ctx c, string src, string dst)
    {
        c.Ct.ThrowIfCancellationRequested();
        bool srcDir = Directory.Exists(src);
        var item = (src, ParentOf(dst));
        if (!srcDir && c.Op.FinishedCopyOf(src) is { } finished)
        {
            // Copied earlier, only the original was left behind.
            c.Op.Current = src;
            long size = SafeLength(src);
            var left = await DeleteOriginal(c, src, finished, item);
            c.Op.AddBytes(size); c.Op.DoneItems++; c.Progress();
            return left;
        }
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
                if (!FsReader.List(src).Any()) await Guard(c, src, () => Directory.Delete(src), item, new(AdminVerb.DeleteEmptyFolder, src));
                return dst;
            }
            else if (!await Displace(c, dst, item)) return null;
        }
        c.Op.Current = src;
        if (NameRules.SameVolume(src, dst))
        {
            long size = srcDir ? 0 : SafeLength(src);
            bool ok = await Guard(c, src, () => { if (srcDir) Directory.Move(src, dst); else File.Move(src, dst); }, item, new(AdminVerb.Move, src, dst));
            if (!ok) return null;
            c.Op.UndoSteps.Add(new UndoMoved(src, dst));
            c.Op.AddBytes(srcDir ? Measure(dst, c.Ct).bytes : size);
            c.Op.DoneItems++;
            c.Progress();
            return dst;
        }
        if (srcDir)
        {
            bool created = !Directory.Exists(dst);
            if (!await Guard(c, dst, () => Directory.CreateDirectory(dst), item, new(AdminVerb.CreateFolder, dst))) return null;
            if (created) c.Op.UndoSteps.Add(new UndoCreated(dst));
            c.Op.DoneItems++;
            foreach (var e in FsReader.List(src))
            {
                if (e.IsLink && e.IsDirectory) continue;   // a junction is never followed; it stays in the source
                await MoveItem(c, Path.Combine(src, e.Name), Path.Combine(dst, e.Name));
            }
            await Guard(c, dst, () => Directory.SetLastWriteTimeUtc(dst, Directory.GetLastWriteTimeUtc(src)), admin: new(AdminVerb.StampFolder, dst, src));
            // The source folder goes only when everything in it went.
            if (!FsReader.List(src).Any()) await Guard(c, src, () => { new DirectoryInfo(src).Attributes = FileAttributes.Directory; Directory.Delete(src); }, item, new(AdminVerb.DeleteEmptyFolder, src));
            return dst;
        }
        // A file across volumes: copy, and only once the copy is whole, delete the original.
        var copied = await CopyItem(c, src, dst, record: false);
        return copied == null ? null : await DeleteOriginal(c, src, copied, item);
    }

    /// <summary>The second half of a move across volumes: the copy is whole, so the original goes.</summary>
    async Task<string?> DeleteOriginal(Ctx c, string src, string copied, (string, string) item)
    {
        if (!await Guard(c, src, () => { File.SetAttributes(src, File.GetAttributes(src) & ~FileAttributes.ReadOnly); File.Delete(src); }, item, new(AdminVerb.Delete, src)))
        {
            c.Op.AddCopiedOnly(src, copied);
            c.Op.UndoSteps.Add(new UndoCreated(copied));   // the copy stays; the original was not removed
            return copied;
        }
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
        bool renamed = await Guard(c, src, () =>
        {
            if (caseOnly && OperatingSystem.IsWindows())
            {
                // A change of capitals only: through a temporary name, which Windows needs for folders.
                var tmp = Path.Combine(parent, $".explo-rename-{Guid.NewGuid():N}");
                if (dir) { Directory.Move(src, tmp); Directory.Move(tmp, dst); } else { File.Move(src, tmp); File.Move(tmp, dst); }
            }
            else if (dir) Directory.Move(src, dst);
            else File.Move(src, dst);
        }, admin: new(AdminVerb.Move, src, dst));
        if (!renamed) return;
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
        bool made = await Guard(c, path, () =>
        {
            if (folder) Directory.CreateDirectory(path);
            else using (new FileStream(path, FileMode.CreateNew, FileAccess.Write)) { }
        }, admin: new(folder ? AdminVerb.CreateFolder : AdminVerb.CreateFile, path));
        if (!made) return;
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
            if (await Guard(c, p, () => token = trash.MoveToTrash(p), admin: new(AdminVerb.Trash, p), viaAdmin: k => token = k)) c.Op.UndoSteps.Add(new UndoTrashed(token!));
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
            await Guard(c, p, () => FileWork.DeleteTree(p, c.Ct, (n, items) => { c.Op.AddBytes(n); c.Op.DoneItems += items; c.Progress(); }), admin: new(AdminVerb.Delete, p));
        }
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
            try { FileWork.DeleteTree(staging, CancellationToken.None); } catch (IOException) { } catch (UnauthorizedAccessException) { }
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
                    }, admin: new(AdminVerb.Move, m.To, m.From));
                    break;
                case UndoCreated cr:
                    c.Op.Current = cr.Path;
                    if (!NameRules.Exists(cr.Path)) break;
                    if (trash == null || !trash.CanTrash(cr.Path)) throw new IOException(L.F("\"{0}\" cannot be sent to the trash, so undo leaves it.", Path.GetFileName(cr.Path)));
                    await Guard(c, cr.Path, () => trash.MoveToTrash(cr.Path), admin: new(AdminVerb.Trash, cr.Path));
                    break;
                case UndoTrashed t:
                    c.Op.Current = t.Token.OriginalPath;
                    if (trash == null) break;
                    bool ok = false;
                    await Guard(c, t.Token.OriginalPath, () => ok = trash.Restore(t.Token), admin: new(AdminVerb.Restore, t.Token.OriginalPath, Token: t.Token), viaAdmin: _ => ok = true);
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
