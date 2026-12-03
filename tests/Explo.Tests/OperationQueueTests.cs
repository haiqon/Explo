// Explo, MIT License. See LICENSE.
// The task queue: cancelling a waiting or a running task, partial failures and "Retry failed" (only the failed items,
// checked again first), moves across volumes that delete each original only after its copy, and questions that go
// to the window that started the task. Every test works inside its own temporary folder.
using Explo.FileSystem;
using Explo.Platform.Windows;
using Xunit;

namespace Explo.Tests;

/// <summary>Answers from a callback, so a test can hold a task on its question.</summary>
sealed class HookPrompts : IOperationPrompts
{
    public Func<FileOperation, Conflict, Task<(ConflictChoice, bool)>> OnConflict = (_, _) => Task.FromResult((ConflictChoice.Skip, false));
    public Func<FileOperation, string, Exception, Task<ErrorChoice>> OnError = (_, _, _) => Task.FromResult(ErrorChoice.Skip);
    public int Conflicts, Errors;
    public Task<(ConflictChoice, bool)> ResolveConflict(FileOperation op, Conflict c) { Conflicts++; return OnConflict(op, c); }
    public Task<ErrorChoice> ResolveError(FileOperation op, string path, Exception e) { Errors++; return OnError(op, path, e); }
}

public sealed class OperationQueueTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "explo-queue-" + Guid.NewGuid().ToString("N")[..8]);
    readonly FreedesktopTrash trash;

    public OperationQueueTests()
    {
        Directory.CreateDirectory(dir);
        trash = new FreedesktopTrash(Path.Combine(dir, ".trash"));
    }

    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    string F(string rel, string text = "x")
    {
        var p = Path.Combine(dir, rel.Replace('\\', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
        return p;
    }

    string D(string rel) { var p = Path.Combine(dir, rel); Directory.CreateDirectory(p); return p; }

    static async Task<FileOperation> Done(FileOperation op)
    {
        for (int i = 0; i < 1000 && !op.Finished; i++) await Task.Delay(10);
        Assert.True(op.Finished, "the task did not finish");
        return op;
    }

    [Fact]
    public async Task Cancelling_a_waiting_task_keeps_it_from_starting()
    {
        F("src/a.txt"); F("dst/a.txt", "old");
        F("src2/b.txt");
        var hold = new TaskCompletionSource<(ConflictChoice, bool)>();
        var prompts = new HookPrompts { OnConflict = (_, _) => hold.Task };
        using var q = new FileOperationQueue(trash, prompts);
        // The first task waits on its conflict; the second one waits in the queue behind it.
        var first = q.Enqueue(OpKind.Copy, new[] { Path.Combine(dir, "src", "a.txt") }, Path.Combine(dir, "dst"));
        var second = q.Enqueue(OpKind.Copy, new[] { Path.Combine(dir, "src2", "b.txt") }, Path.Combine(dir, "dst"));
        for (int i = 0; i < 300 && !first.AwaitingAnswer; i++) await Task.Delay(10);
        Assert.True(first.AwaitingAnswer, "the first task asks about its conflict");
        Assert.Equal(OpState.Queued, second.State);
        second.Cancel();
        hold.SetResult((ConflictChoice.Skip, false));
        await Done(first);
        await Done(second);
        Assert.Equal(OpState.Cancelled, second.State);
        Assert.False(File.Exists(Path.Combine(dir, "dst", "b.txt")), "the cancelled task never ran");
        Assert.Equal("old", File.ReadAllText(Path.Combine(dir, "dst", "a.txt")));
    }

    [Fact]
    public async Task Cancelling_a_running_task_tells_which_items_were_done()
    {
        var a = F("src/1.txt"); var b = F("src/2.txt"); var c = F("src/3.txt"); var d = F("src/4.txt");
        F("dst/3.txt", "old");
        FileOperation? running = null;
        // The third item clashes: the user cancels the task while it asks.
        var prompts = new HookPrompts { OnConflict = (op, _) => { op.Cancel(); return Task.FromResult((ConflictChoice.Cancel, false)); } };
        using var q = new FileOperationQueue(trash, prompts);
        running = await Done(q.Enqueue(OpKind.Copy, new[] { a, b, c, d }, Path.Combine(dir, "dst")));
        Assert.Equal(OpState.Cancelled, running.State);
        Assert.Equal(new[] { a, b }, running.Completed);
        Assert.True(File.Exists(Path.Combine(dir, "dst", "2.txt")));
        Assert.False(File.Exists(Path.Combine(dir, "dst", "4.txt")));
        Assert.Equal(0, running.FailureCount);
    }

    [Fact]
    public async Task Conflict_answers_go_to_the_window_that_started_the_task()
    {
        F("src/a.txt", "new"); F("dst/a.txt", "old");
        var queueDefault = new HookPrompts();
        var windowA = new HookPrompts { OnConflict = (_, _) => Task.FromResult((ConflictChoice.Replace, false)) };
        var windowB = new HookPrompts { OnConflict = (_, _) => Task.FromResult((ConflictChoice.Skip, false)) };
        using var q = new FileOperationQueue(trash, queueDefault);
        var op = await Done(q.Enqueue(OpKind.Copy, new[] { Path.Combine(dir, "src", "a.txt") }, Path.Combine(dir, "dst"), asker: windowA));
        Assert.Equal(1, windowA.Conflicts);
        Assert.Equal(0, windowB.Conflicts + queueDefault.Conflicts);
        Assert.Equal("new", File.ReadAllText(Path.Combine(dir, "dst", "a.txt")));   // A's answer: replace

        // A window that closes hands its tasks to the others (the queue's default router).
        F("src/b.txt", "new"); F("dst/b.txt", "old");
        var router = new PromptRouter();
        router.Add(windowB);
        using var shared = new FileOperationQueue(trash, router);
        var hold = new TaskCompletionSource<(ConflictChoice, bool)>();
        var first = shared.Enqueue(OpKind.Copy, new[] { Path.Combine(dir, "src", "b.txt") }, Path.Combine(dir, "dst"), asker: new HookPrompts { OnConflict = (_, _) => hold.Task });
        var later = shared.Enqueue(OpKind.Copy, new[] { Path.Combine(dir, "src", "a.txt") }, Path.Combine(dir, "dst"), asker: windowA);
        shared.Reassign(windowA, null);   // window A closes while its task waits
        hold.SetResult((ConflictChoice.Skip, false));
        await Done(first); await Done(later);
        Assert.Equal(1, windowB.Conflicts);   // B (the router's live window) answered A's task
    }

    [Fact]
    public async Task Partial_failure_retries_only_the_failed_items()
    {
        if (!OperatingSystem.IsWindows()) return;   // a file held open can't be read elsewhere
        var a = F("src/a.txt", "a"); var locked = F("src/locked.txt", "l"); var c = F("src/c.txt", "c");
        var dst = D("dst");
        var prompts = new HookPrompts { OnError = (_, _, _) => Task.FromResult(ErrorChoice.Skip) };
        using var q = new FileOperationQueue(trash, prompts);
        FileOperation op;
        using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            op = await Done(q.Enqueue(OpKind.Copy, new[] { a, locked, c }, dst));
        Assert.Equal(OpState.Done, op.State);
        Assert.True(op.HasFailures);
        var failure = Assert.Single(op.Failures);
        Assert.Equal(locked, failure.Source);
        Assert.Equal(dst, failure.TargetDir);
        Assert.Equal(new[] { a, c }, op.Completed);
        var before = File.GetLastWriteTimeUtc(Path.Combine(dst, "a.txt"));

        // Retry: only the failed file, to where it was going.
        File.SetLastWriteTimeUtc(Path.Combine(dst, "a.txt"), before.AddHours(-1));
        var retry = await Done(q.RetryFailed(op)!);
        Assert.Equal(OpState.Done, retry.State);
        Assert.Equal(new[] { locked }, retry.Sources);
        Assert.Equal("l", File.ReadAllText(Path.Combine(dst, "locked.txt")));
        Assert.Equal(before.AddHours(-1), File.GetLastWriteTimeUtc(Path.Combine(dst, "a.txt")));   // a.txt untouched
        Assert.Equal(0, prompts.Conflicts);
        Assert.False(retry.HasFailures);
        // The first task has nothing left to retry: a second press must not copy the file again.
        Assert.False(op.HasFailures);
        Assert.Null(q.RetryFailed(op));
    }

    [Fact]
    public async Task A_cancelled_retry_leaves_the_failed_items_to_retry_again()
    {
        if (!OperatingSystem.IsWindows()) return;
        var locked = F("src/locked.txt", "l");
        var dst = D("dst");
        // The retry waits on its question until it is cancelled, so it cannot finish first.
        using var q = new FileOperationQueue(trash, new HookPrompts { OnError = async (o, _, _) =>
        {
            if (o.RetryOf != null) await Task.Delay(Timeout.Infinite, o.Cancelled).ContinueWith(_ => { });
            return ErrorChoice.Skip;
        } });
        FileOperation op;
        using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            op = await Done(q.Enqueue(OpKind.Copy, new[] { locked }, dst));
            var first = q.RetryFailed(op)!;
            first.Cancel();
            await Done(first);
        }
        Assert.True(op.HasFailures);
        await Done(q.RetryFailed(op)!);
        Assert.Equal("l", File.ReadAllText(Path.Combine(dst, "locked.txt")));
    }

    [Fact]
    public async Task A_failed_item_inside_a_folder_is_retried_into_its_own_subfolder()
    {
        if (!OperatingSystem.IsWindows()) return;
        F("src/top.txt"); var deep = F("src/sub/deep.txt", "deep");
        var dst = D("dst");
        using var q = new FileOperationQueue(trash, new HookPrompts());
        FileOperation op;
        using (new FileStream(deep, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            op = await Done(q.Enqueue(OpKind.Copy, new[] { Path.Combine(dir, "src") }, dst));
        var f = Assert.Single(op.Failures);
        Assert.Equal(Path.Combine(dst, "src", "sub"), f.TargetDir);
        Assert.Empty(op.Completed);   // the folder was not completely copied
        await Done(q.RetryFailed(op)!);
        Assert.Equal("deep", File.ReadAllText(Path.Combine(dst, "src", "sub", "deep.txt")));
    }

    [Fact]
    public async Task Retry_checks_the_destination_again_and_keeps_the_items_when_it_is_gone()
    {
        if (!OperatingSystem.IsWindows()) return;
        var locked = F("src/locked.txt", "l");
        var dst = D("dst");
        using var q = new FileOperationQueue(trash, new HookPrompts());
        FileOperation op;
        using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            op = await Done(q.Enqueue(OpKind.Copy, new[] { locked }, dst));
        Assert.True(op.HasFailures);
        // The destination goes away (an unplugged drive): the retry changes nothing and keeps the item to retry.
        Directory.Delete(dst, true);
        var retry = await Done(q.RetryFailed(op)!);
        Assert.Equal(OpState.Failed, retry.State);
        Assert.Contains("not available", retry.Error);
        Assert.Equal(locked, Assert.Single(retry.Failures).Source);
        // Back again: the retry of the retry works.
        Directory.CreateDirectory(dst);
        var again = await Done(q.RetryFailed(retry)!);
        Assert.Equal(OpState.Done, again.State);
        Assert.True(File.Exists(Path.Combine(dst, "locked.txt")));
    }

    [Fact]
    public async Task A_move_across_volumes_deletes_each_original_only_after_its_copy()
    {
        if (!OperatingSystem.IsWindows()) return;
        // "\\?\C:\…" is another path root than "C:\…", so the move takes the across-volumes way on real files.
        F("src/Album/one.jpg", "1"); var held = F("src/Album/two.jpg", "2"); F("src/Album/Inner/three.jpg", "3");
        var dst = D("dst");
        var far = @"\\?\" + dst;
        Assert.False(NameRules.SameVolume(Path.Combine(dir, "src", "Album"), far));
        using var q = new FileOperationQueue(trash, new HookPrompts { OnError = (_, _, _) => Task.FromResult(ErrorChoice.Skip) });
        FileOperation op;
        // two.jpg can be read (copied) but not deleted while it is open without delete sharing.
        using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.Read))
            op = await Done(q.Enqueue(OpKind.Move, new[] { Path.Combine(dir, "src", "Album") }, far));
        Assert.Equal(OpState.Done, op.State);
        // Every file was copied; the originals went except the one that could not be deleted, which stays with its folder.
        Assert.Equal("1", File.ReadAllText(Path.Combine(dst, "Album", "one.jpg")));
        Assert.Equal("2", File.ReadAllText(Path.Combine(dst, "Album", "two.jpg")));
        Assert.Equal("3", File.ReadAllText(Path.Combine(dst, "Album", "Inner", "three.jpg")));
        Assert.False(File.Exists(Path.Combine(dir, "src", "Album", "one.jpg")));
        Assert.False(Directory.Exists(Path.Combine(dir, "src", "Album", "Inner")));
        Assert.True(File.Exists(held), "an original is kept until it can be removed");
        Assert.Equal(Path.GetFullPath(held), Path.GetFullPath(Assert.Single(op.Failures).Source));
    }

    [Fact]
    public async Task A_move_across_volumes_keeps_the_original_of_a_file_whose_copy_failed()
    {
        if (!OperatingSystem.IsWindows()) return;
        var ok = F("src/ok.txt", "ok"); var locked = F("src/locked.txt", "locked");
        var dst = D("dst");
        using var q = new FileOperationQueue(trash, new HookPrompts { OnError = (_, _, _) => Task.FromResult(ErrorChoice.Skip) });
        FileOperation op;
        using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            op = await Done(q.Enqueue(OpKind.Move, new[] { ok, locked }, @"\\?\" + dst));
        Assert.False(File.Exists(ok));
        Assert.True(File.Exists(Path.Combine(dst, "ok.txt")));
        Assert.True(File.Exists(locked), "not copied, so not deleted");
        Assert.False(File.Exists(Path.Combine(dst, "locked.txt")), "no half-written copy");
        Assert.Equal(locked, Assert.Single(op.Failures).Source);
        // Retry moves it now.
        var retry = await Done(q.RetryFailed(op)!);
        Assert.Equal(OpState.Done, retry.State);
        Assert.False(File.Exists(locked));
        Assert.Equal("locked", File.ReadAllText(Path.Combine(dst, "locked.txt")));
    }

    [Theory]
    [InlineData(1, 0, "1 task running")]
    [InlineData(3, 2, "1 task running · Waiting: 2")]
    [InlineData(2, 0, "2 tasks running")]
    [InlineData(1, 1, "Waiting: 1")]
    public void The_indicator_counts_waiting_tasks_apart_from_running_ones(int unfinished, int waiting, string label) =>
        Assert.Equal(label, Explo.UI.Stage.TasksLabel(unfinished, waiting));
}
