// Explo, MIT License. See LICENSE.
// Every destructive test works inside its own temporary folder (and a temporary trash folder).
using Explo.FileSystem;
using Explo.Platform.Windows;
using Xunit;

namespace Explo.Tests;

/// <summary>Answers prompts from a script and records what was asked.</summary>
sealed class ScriptedPrompts : IOperationPrompts
{
    public ConflictChoice Conflict = ConflictChoice.Skip;
    public bool ForAll;
    public ErrorChoice Error = ErrorChoice.Skip;
    public int Conflicts, Errors;
    public Task<(ConflictChoice, bool)> ResolveConflict(FileOperation op, Conflict c) { Conflicts++; return Task.FromResult((Conflict, ForAll)); }
    public Task<ErrorChoice> ResolveError(FileOperation op, string path, Exception e) { Errors++; return Task.FromResult(Error); }
}

public sealed class OpsFixture : IDisposable
{
    public readonly string Root = Path.Combine(Path.GetTempPath(), "explo-ops-" + Guid.NewGuid().ToString("N"));
    public string Work => Path.Combine(Root, "work");
    public string TrashDir => Path.Combine(Root, "trash");
    public OpsFixture() { Directory.CreateDirectory(Root); }
    public void Dispose() { try { Directory.Delete(Root, true); } catch (IOException) { } }
}

public class FileOperationTests : IClassFixture<OpsFixture>
{
    readonly string dir;
    readonly FreedesktopTrash trash;

    public FileOperationTests(OpsFixture fx)
    {
        dir = Path.Combine(fx.Work, Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        trash = new FreedesktopTrash(Path.Combine(fx.TrashDir, Guid.NewGuid().ToString("N")[..8]));
    }

    string F(string rel, string text = "x")
    {
        var p = Path.Combine(dir, rel.Replace('\\', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
        return p;
    }

    string D(string rel) { var p = Path.Combine(dir, rel.Replace('\\', Path.DirectorySeparatorChar)); Directory.CreateDirectory(p); return p; }

    static async Task<FileOperation> Done(FileOperation op)
    {
        for (int i = 0; i < 500 && !op.Finished; i++) await Task.Delay(10);
        Assert.True(op.Finished, "operation did not finish");
        return op;
    }

    FileOperationQueue Queue(ScriptedPrompts? p = null) => new(trash, p ?? new ScriptedPrompts());

    [Fact]
    public async Task Copy_folder_with_progress_then_undo_sends_copy_to_trash()
    {
        F("src/a.txt", new string('a', 5000)); F("src/sub/b.txt", "bb");
        var dst = D("dst");
        using var q = Queue();
        var op = await Done(q.Enqueue(OpKind.Copy, new[] { Path.Combine(dir, "src") }, dst));
        Assert.Equal(OpState.Done, op.State);
        Assert.Equal(File.ReadAllText(Path.Combine(dir, "src/a.txt")), File.ReadAllText(Path.Combine(dst, "src/a.txt")));
        Assert.True(File.Exists(Path.Combine(dst, "src/sub/b.txt")));
        Assert.Equal(5002, op.TotalBytes);
        Assert.Equal(op.TotalBytes, op.DoneBytes);

        var undo = await Done(q.UndoLast()!);
        Assert.Equal(OpState.Done, undo.State);
        Assert.False(Directory.Exists(Path.Combine(dst, "src")));
        Assert.True(Directory.Exists(Path.Combine(dir, "src")));      // the original is untouched
    }

    [Fact]
    public async Task Copy_into_same_folder_names_the_copy_like_explorer()
    {
        var a = F("report.txt", "r");
        using var q = Queue();
        await Done(q.Enqueue(OpKind.Copy, new[] { a }, dir));
        await Done(q.Enqueue(OpKind.Duplicate, new[] { a }));
        Assert.True(File.Exists(Path.Combine(dir, "report - Copy.txt")));
        Assert.True(File.Exists(Path.Combine(dir, "report - Copy (2).txt")));
    }

    [Fact]
    public async Task Conflict_replace_trashes_old_and_undo_restores_it()
    {
        var src = F("in/doc.txt", "new");
        var dst = D("out"); F("out/doc.txt", "old");
        var p = new ScriptedPrompts { Conflict = ConflictChoice.Replace };
        using var q = Queue(p);
        var op = await Done(q.Enqueue(OpKind.Copy, new[] { src }, dst));
        Assert.Equal(1, p.Conflicts);
        Assert.Equal("new", File.ReadAllText(Path.Combine(dst, "doc.txt")));
        Assert.False(op.Irreversible);

        await Done(q.UndoLast()!);
        Assert.Equal("old", File.ReadAllText(Path.Combine(dst, "doc.txt")));
    }

    [Fact]
    public async Task Conflict_skip_and_keep_both()
    {
        var src = F("in2/doc.txt", "new");
        var dst = D("out2"); F("out2/doc.txt", "old");
        using (var q = Queue(new ScriptedPrompts { Conflict = ConflictChoice.Skip }))
        {
            var op = await Done(q.Enqueue(OpKind.Copy, new[] { src }, dst));
            Assert.Equal(1, op.Skipped);
            Assert.Equal("old", File.ReadAllText(Path.Combine(dst, "doc.txt")));
        }
        using (var q = Queue(new ScriptedPrompts { Conflict = ConflictChoice.KeepBoth }))
        {
            await Done(q.Enqueue(OpKind.Copy, new[] { src }, dst));
            Assert.Equal("old", File.ReadAllText(Path.Combine(dst, "doc.txt")));
            Assert.Equal("new", File.ReadAllText(Path.Combine(dst, "doc (2).txt")));
        }
    }

    [Fact]
    public async Task Conflict_choice_for_all_is_asked_once()
    {
        F("src/a.txt", "new"); F("src/b.txt", "new"); F("src/c.txt", "new");
        F("dst/a.txt", "old"); F("dst/b.txt", "old"); F("dst/c.txt", "old");
        var p = new ScriptedPrompts { Conflict = ConflictChoice.KeepBoth, ForAll = true };
        using var q = Queue(p);
        var srcs = new[] { "a.txt", "b.txt", "c.txt" }.Select(n => Path.Combine(dir, "src", n)).ToArray();
        var op = await Done(q.Enqueue(OpKind.Copy, srcs, Path.Combine(dir, "dst")));
        Assert.Equal(OpState.Done, op.State);
        Assert.Equal(1, p.Conflicts);
        foreach (var n in new[] { "a", "b", "c" })
        {
            Assert.Equal("old", File.ReadAllText(Path.Combine(dir, "dst", n + ".txt")));
            Assert.Equal("new", File.ReadAllText(Path.Combine(dir, "dst", n + " (2).txt")));
        }
    }

    [Fact]
    public async Task Folder_replace_merges_and_asks_per_clash()
    {
        F("m1/x/one.txt", "1"); F("m1/x/same.txt", "new");
        var dst = D("m2"); F("m2/x/same.txt", "old"); F("m2/x/keep.txt", "k");
        var p = new ScriptedPrompts { Conflict = ConflictChoice.Replace };
        using var q = Queue(p);
        await Done(q.Enqueue(OpKind.Copy, new[] { Path.Combine(dir, "m1/x") }, dst));
        Assert.Equal(2, p.Conflicts);                                  // the folder, then the file inside
        Assert.Equal("new", File.ReadAllText(Path.Combine(dst, "x/same.txt")));
        Assert.True(File.Exists(Path.Combine(dst, "x/one.txt")));
        Assert.True(File.Exists(Path.Combine(dst, "x/keep.txt")));

        await Done(q.UndoLast()!);
        Assert.False(File.Exists(Path.Combine(dst, "x/one.txt")));     // created by the copy: undone
        Assert.Equal("old", File.ReadAllText(Path.Combine(dst, "x/same.txt")));
        Assert.True(File.Exists(Path.Combine(dst, "x/keep.txt")));      // never touched
    }

    [Fact]
    public async Task Move_and_undo_moves_back()
    {
        var a = F("mv/a.txt", "a"); var sub = D("mv/sub"); F("mv/sub/b.txt", "b");
        var dst = D("mvdst");
        using var q = Queue();
        await Done(q.Enqueue(OpKind.Move, new[] { a, sub }, dst));
        Assert.False(File.Exists(a)); Assert.True(File.Exists(Path.Combine(dst, "a.txt")));
        Assert.True(File.Exists(Path.Combine(dst, "sub/b.txt")));
        await Done(q.UndoLast()!);
        Assert.True(File.Exists(a)); Assert.True(File.Exists(Path.Combine(sub, "b.txt")));
        Assert.False(File.Exists(Path.Combine(dst, "a.txt")));
    }

    [Fact]
    public async Task Move_folder_into_itself_is_refused_without_changes()
    {
        var p = D("self"); var inner = D("self/inner");
        using var q = Queue();
        var op = await Done(q.Enqueue(OpKind.Move, new[] { p }, inner));
        Assert.Equal(OpState.Failed, op.State);
        Assert.True(Directory.Exists(inner));
    }

    [Fact]
    public async Task Rename_including_case_only_and_undo()
    {
        var a = F("ren/Name.txt");
        using var q = Queue();
        var op = await Done(q.Enqueue(OpKind.Rename, new[] { a }, newName: "name.txt"));
        Assert.Equal(OpState.Done, op.State);
        Assert.Contains("name.txt", Directory.GetFiles(Path.Combine(dir, "ren")).Select(Path.GetFileName));
        await Done(q.UndoLast()!);
        Assert.Contains("Name.txt", Directory.GetFiles(Path.Combine(dir, "ren")).Select(Path.GetFileName));

        // '/' is not allowed in a name anywhere ('<' is allowed on macOS and Linux).
        var bad = await Done(q.Enqueue(OpKind.Rename, new[] { a }, newName: "a/b.txt"));
        Assert.Equal(OpState.Failed, bad.State);
    }

    [Fact]
    public async Task New_folder_and_file_get_unique_names()
    {
        using var q = Queue();
        var f1 = await Done(q.Enqueue(OpKind.NewFolder, Array.Empty<string>(), dir, "New folder"));
        var f2 = await Done(q.Enqueue(OpKind.NewFolder, Array.Empty<string>(), dir, "New folder"));
        var t = await Done(q.Enqueue(OpKind.NewFile, Array.Empty<string>(), dir, "Notes 10.03"));
        Assert.EndsWith("New folder", f1.Results[0]);
        Assert.EndsWith("New folder (2)", f2.Results[0]);
        Assert.EndsWith("Notes 10.03.txt", t.Results[0]);
        Assert.True(File.Exists(t.Results[0]));
    }

    [Fact]
    public async Task Trash_and_undo_restores()
    {
        var a = F("tr/a.txt", "keep me"); var d = D("tr/d"); F("tr/d/inside.txt");
        using var q = Queue();
        await Done(q.Enqueue(OpKind.Trash, new[] { a, d, Path.Combine(d, "inside.txt") }));
        Assert.False(File.Exists(a)); Assert.False(Directory.Exists(d));
        await Done(q.UndoLast()!);
        Assert.Equal("keep me", File.ReadAllText(a));
        Assert.True(File.Exists(Path.Combine(d, "inside.txt")));
    }

    [Fact]
    public async Task Permanent_delete_removes_tree_and_is_not_undoable()
    {
        var d = D("del"); F("del/x/y.txt");
        using var q = Queue();
        var op = await Done(q.Enqueue(OpKind.Delete, new[] { d }));
        Assert.False(Directory.Exists(d));
        Assert.False(op.CanUndo);
    }

    [Fact]
    public async Task Cancel_mid_copy_leaves_no_partial_file()
    {
        var big = Path.Combine(dir, "big.bin");
        using (var fs = File.Create(big)) fs.SetLength(400L << 20);   // 400 MB, sparse-ish
        var dst = D("bigdst");
        using var q = Queue();
        // Cancelled from the first progress report (after the first 1 MB block), so always mid-copy: polling
        // from here raced the copy under load and sometimes came after it had finished.
        q.Changed += o => { if (o.Kind == OpKind.Copy && o.DoneBytes > 0 && o.DoneBytes < o.TotalBytes) o.Cancel(); };
        var op = q.Enqueue(OpKind.Copy, new[] { big }, dst);
        await Done(op);
        Assert.Equal(OpState.Cancelled, op.State);
        Assert.False(File.Exists(Path.Combine(dst, "big.bin")));
    }

    [Fact]
    public async Task Locked_file_asks_and_skip_continues()
    {
        if (!OperatingSystem.IsWindows()) return;                       // share modes are a Windows thing
        var a = F("lock/a.txt", "a"); var b = F("lock/b.txt", "b");
        var dst = D("lockdst");
        var p = new ScriptedPrompts { Error = ErrorChoice.Skip };
        using var hold = new FileStream(a, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var q = Queue(p);
        var op = await Done(q.Enqueue(OpKind.Copy, new[] { a, b }, dst));
        Assert.Equal(1, p.Errors);
        Assert.Equal(1, op.Skipped);
        Assert.True(File.Exists(Path.Combine(dst, "b.txt")));
        Assert.False(File.Exists(Path.Combine(dst, "a.txt")));
    }

    [Fact]
    public async Task Skip_all_skips_later_failures_without_asking()
    {
        if (!OperatingSystem.IsWindows()) return;
        var a = F("lock2/a.txt", "a"); var b = F("lock2/b.txt", "b"); var c = F("lock2/c.txt", "c");
        var dst = D("lock2dst");
        var p = new ScriptedPrompts { Error = ErrorChoice.SkipAll };
        using var ha = new FileStream(a, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var hb = new FileStream(b, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var q = Queue(p);
        var op = await Done(q.Enqueue(OpKind.Copy, new[] { a, b, c }, dst));
        Assert.Equal(1, p.Errors);
        Assert.Equal(2, op.Skipped);
        Assert.True(File.Exists(Path.Combine(dst, "c.txt")));
    }

    [Fact]
    public void Name_rules()
    {
        Assert.NotNull(NameRules.Validate(""));
        Assert.NotNull(NameRules.Validate("a/b"));
        Assert.Null(NameRules.Validate("ok name.txt"));
        Assert.Equal("Plan v2. draft.txt", NameRules.NoteFileName("Plan v2. draft"));
        Assert.Equal("readme.md", NameRules.NoteFileName("readme.md"));
        string a = Path.Combine(Path.GetTempPath(), "a"), ab = Path.Combine(a, "b");
        Assert.Equal(new[] { a }, NameRules.WithoutNested(new[] { a, ab }));
        Assert.False(NameRules.IsInside(Path.Combine(Path.GetTempPath(), "Database"), Path.Combine(Path.GetTempPath(), "Data")));
    }

    [Fact]
    public void Windows_recycle_bin_round_trip_on_a_temp_file()
    {
        if (!OperatingSystem.IsWindows()) return;
        var a = F("bin/explo-recycle-test.txt", "recycled");
        var t = new WindowsTrash();
        Assert.True(t.CanTrash(a));
        var token = t.MoveToTrash(a);
        Assert.False(File.Exists(a));
        Assert.True(File.Exists(token.StoredPath));
        Assert.True(t.Restore(token));
        Assert.Equal("recycled", File.ReadAllText(a));
        File.Delete(a);
    }
}
