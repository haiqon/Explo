// Explo, MIT License. See LICENSE.
// Developer workspace: git status read through the installed git, its badges on the map, and project kinds.
// Every repository is made inside a temporary folder of its own.
using System.Diagnostics;
using Explo.FileSystem;
using Explo.Indexer;
using Explo.Shell;
using Explo.UI;
using Explo.Workspaces;
using SkiaSharp;
using Xunit;

namespace Explo.Tests;

public sealed class GitTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "explo-git-" + Guid.NewGuid().ToString("N")[..8]);
    string Repo => Path.Combine(root, "app");

    public GitTests() => Directory.CreateDirectory(root);

    public void Dispose()
    {
        // git makes its object files read-only.
        try
        {
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(root, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static void Run(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo(Git.Exe!) { WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-c", "user.name=Explo Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false", "-c", "core.autocrlf=false" }) psi.ArgumentList.Add(a);
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEnd();
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, $"git {string.Join(' ', args)}: {err}");
    }

    /// <summary>A repository with one commit: README.md, src/main.cs, src/old.cs, and a package.json.</summary>
    void MakeRepo()
    {
        Directory.CreateDirectory(Path.Combine(Repo, "src"));
        File.WriteAllText(Path.Combine(Repo, "README.md"), "hello\n");
        File.WriteAllText(Path.Combine(Repo, "src", "main.cs"), "class A {}\n");
        File.WriteAllText(Path.Combine(Repo, "src", "old.cs"), "class B {}\n");
        File.WriteAllText(Path.Combine(Repo, "package.json"), "{}\n");
        Run(Repo, "init", "-q", "-b", "main");
        Run(Repo, "add", "-A");
        Run(Repo, "commit", "-q", "-m", "first");
    }

    [Fact]
    public void Parses_porcelain_v2()
    {
        var output = string.Join('\0',
            "# branch.oid 0123", "# branch.head feature/x", "# branch.upstream origin/feature/x", "# branch.ab +2 -1",
            "1 .M N... 100644 100644 100644 aaa bbb src/a file.cs",
            "1 A. N... 000000 100644 100644 000 ccc new.txt",
            "1 .D N... 100644 100644 000000 ddd ddd gone.txt",
            "2 R. N... 100644 100644 100644 eee eee R100 docs/to.md", "docs/from.md",
            "u UU N... 100644 100644 100644 100644 a b c clash.txt",
            "? notes/todo.txt", "! ignored.log", "");
        var st = Git.Parse("R", output);
        Assert.Equal("feature/x", st.Branch);
        Assert.Equal("origin/feature/x", st.Upstream);
        Assert.Equal((2, 1), (st.Ahead, st.Behind));
        char s = Path.DirectorySeparatorChar;
        Assert.Equal(GitChange.Modified, st.Changes[$"src{s}a file.cs"]);
        Assert.Equal(GitChange.Added, st.Changes["new.txt"]);
        Assert.Equal(GitChange.Deleted, st.Changes["gone.txt"]);
        Assert.Equal(GitChange.Renamed, st.Changes[$"docs{s}to.md"]);
        Assert.False(st.Changes.ContainsKey($"docs{s}from.md"));
        Assert.Equal(GitChange.Conflicted, st.Changes["clash.txt"]);
        Assert.Equal(GitChange.Untracked, st.Changes[$"notes{s}todo.txt"]);
        Assert.Equal(6, st.Changes.Count);   // the ignored file is not a change
    }

    [Fact]
    public void Reads_a_real_repository()
    {
        if (Git.Exe == null) return;   // no git on this machine: nothing to read (reported by the next test too)
        MakeRepo();
        File.AppendAllText(Path.Combine(Repo, "src", "main.cs"), "// edit\n");
        File.Delete(Path.Combine(Repo, "src", "old.cs"));
        Directory.CreateDirectory(Path.Combine(Repo, "docs"));
        File.WriteAllText(Path.Combine(Repo, "docs", "näme ü.md"), "x");
        var st = Git.Status(Repo);
        Assert.Null(st.Error);
        Assert.Equal("main", st.Branch);
        Assert.Null(st.Upstream);
        Assert.Equal(GitChange.Modified, st.Changes[Path.Combine("src", "main.cs")]);
        Assert.Equal(GitChange.Deleted, st.Changes[Path.Combine("src", "old.cs")]);
        Assert.Equal(GitChange.Untracked, st.Changes[Path.Combine("docs", "näme ü.md")]);
        Assert.Equal(Path.TrimEndingDirectorySeparator(Repo), Git.RootOf(Path.Combine(Repo, "src", "main.cs")));
        Assert.Contains("Node.js", ProjectKinds.Of(Repo));

        // Not a repository: git's own message, no exception.
        var plain = Path.Combine(root, "plain");
        Directory.CreateDirectory(plain);
        Assert.NotNull(Git.Status(plain).Error);
    }

    sealed class Rig : IDisposable
    {
        public readonly Stage Stage = new(new IndexService(), new DefaultShellService(), new WorkspaceState(), new InProcessClipboard()) { FixedDt = 1 / 60f };
        readonly SKSurface surface = SKSurface.Create(new SKImageInfo(1400, 900));
        public void Frames(int n) { for (int i = 0; i < n; i++) { Stage.Frame(surface.Canvas, 1400, 900, surface); Thread.Sleep(2); } }
        public void Pump(Func<bool> until, string what) { for (int i = 0; i < 3000 && !until(); i++) Frames(1); Assert.True(until(), what); }
        public void Dispose() { Stage.Dispose(); surface.Dispose(); }
    }

    [Fact]
    public void Map_shows_changes_and_follows_edits()
    {
        if (Git.Exe == null) return;
        MakeRepo();
        File.AppendAllText(Path.Combine(Repo, "README.md"), "more\n");
        Directory.CreateDirectory(Path.Combine(root, "other"));
        File.WriteAllText(Path.Combine(root, "other", "x.bin"), "x");

        using var rig = new Rig();
        rig.Stage.Scan(root);
        rig.Pump(() => rig.Stage.Ready && rig.Stage.RepoCount == 1 && !rig.Stage.GitBusy, "repository found");
        var repo = rig.Stage.ReposForTest[0];
        Assert.Equal(Path.TrimEndingDirectorySeparator(Repo), repo.Root);
        Assert.Equal("main", repo.Status.Branch);
        Assert.Equal("Modified", rig.Stage.GitChangeForTest(Path.Combine(Repo, "README.md")));
        Assert.Equal("inside:Modified", rig.Stage.GitChangeForTest(Repo));
        Assert.Null(rig.Stage.GitChangeForTest(Path.Combine(Repo, "src", "main.cs")));
        Assert.Null(rig.Stage.GitChangeForTest(Path.Combine(root, "other")));

        // An edit on disk shows once the watcher reports it and git is asked again.
        File.AppendAllText(Path.Combine(Repo, "src", "main.cs"), "// edit\n");
        rig.Pump(() => rig.Stage.GitChangeForTest(Path.Combine(Repo, "src", "main.cs")) == "Modified", "edit seen");
        Assert.Equal("inside:Modified", rig.Stage.GitChangeForTest(Path.Combine(Repo, "src")));
        // A commit clears them.
        Run(Repo, "commit", "-q", "-am", "second");
        rig.Pump(() => rig.Stage.GitChangeForTest(Repo) == null && !rig.Stage.GitBusy, "commit seen");

        // The card opens and closes.
        rig.Stage.ReposForShot();
        rig.Frames(30);
        rig.Stage.Push(new In { Kind = InKind.Key, Key = Keys.Escape });
        rig.Frames(60);
    }
}
