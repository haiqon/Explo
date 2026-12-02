// Explo, MIT License. See LICENSE.
using Explo.Animation;
using Explo.FileSystem;
using Explo.Rendering;
using Explo.Shell;
using Explo.StorageEngine;
using SkiaSharp;

namespace Explo.UI;

/// <summary>
/// Developer workspace: every git repository in (or around) the shown folder is read with the installed git,
/// run as its own process. Changed files get a coloured dot on the map, folders that hold changes a ring in the
/// colour of the most pressing change inside; the info panel shows the branch and its distance from upstream,
/// and the Repositories card lists them all with their project kinds, a terminal and VS Code.
/// </summary>
public sealed partial class Stage
{
    /// <summary>At most this many repositories are read per tab (a folder of many clones stays quick).</summary>
    public const int MaxRepos = 50;

    static readonly SKColor GitRed = new(255, 96, 96), GitBlue = new(120, 170, 255);

    static SKColor GitColor(GitChange c) => c switch
    {
        GitChange.Conflicted => GitRed,
        GitChange.Deleted => GitRed.A(0.85f),
        GitChange.Modified => Theme.Warn,
        GitChange.Renamed => GitBlue,
        GitChange.Added => Theme.Ok,
        _ => Theme.Ok.A(0.65f),
    };

    /// <summary>Which change a folder ring shows when several are inside: the one that most needs looking at.</summary>
    static int Urgency(GitChange c) => c switch
    {
        GitChange.Conflicted => 5, GitChange.Modified => 4, GitChange.Deleted => 3, GitChange.Renamed => 2, GitChange.Added => 1, _ => 0,
    };

    static string GitWord(GitChange c) => c switch
    {
        GitChange.Conflicted => L.T("conflicted"), GitChange.Deleted => L.T("deleted"), GitChange.Modified => L.T("modified"),
        GitChange.Renamed => L.T("renamed"), GitChange.Added => L.T("added"), _ => L.T("new, not tracked"),
    };

    /// <summary>Finds the repositories of a fresh index and reads them (after a scan).</summary>
    void FindRepos()
    {
        var pane = cur;
        pane.repoRoots.Clear();
        if (pane.ix is not { } index || pane.isArchive) { pane.repos = Array.Empty<RepoInfo>(); pane.gitGen++; return; }
        // The repository the root lies in, then every .git below it.
        if (Git.RootOf(index.RootPath) is { } above) pane.repoRoots.Add(above);
        for (uint i = 1; i < index.Count && pane.repoRoots.Count < MaxRepos; i++)
        {
            if (!index.IsAlive(i) || index.Name[(int)i] != ".git") continue;
            var p = index.Parent[(int)i];
            var root = Path.TrimEndingDirectorySeparator(index.PathOf(p));
            if (!pane.repoRoots.Any(r => NameRules.PathsEqual(r, root))) pane.repoRoots.Add(root);
        }
        if (pane.repoRoots.Count == 0) { pane.repos = Array.Empty<RepoInfo>(); pane.gitGen++; return; }
        RefreshGit(pane);
    }

    /// <summary>Reads every known repository of a tab again, in the background.</summary>
    void RefreshGit(Pane pane)
    {
        pane.gitDue = -1;
        if (pane.gitBusy) { pane.gitAgain = true; return; }
        if (pane.repoRoots.Count == 0) return;
        pane.gitBusy = true;
        var roots = pane.repoRoots.ToArray();
        var index = pane.ix;
        Task.Run(() =>
        {
            var list = new List<RepoInfo>();
            foreach (var r in roots)
            {
                if (!Directory.Exists(r)) continue;
                list.Add(new RepoInfo(r, Git.Status(r), ProjectKinds.Of(r)));
            }
            Later(pane, () =>
            {
                pane.gitBusy = false;
                if (pane.ix != index) return;   // rescanned meanwhile: that scan reads them again
                pane.repos = list;
                pane.gitGen++;
                if (pane.gitAgain) { pane.gitAgain = false; RefreshGit(pane); }
            });
        });
    }

    /// <summary>Called for each tab every frame: a short while after the last change on disk, git is asked again.</summary>
    void GitTick()
    {
        if (cur.gitDue >= 0 && time >= cur.gitDue) RefreshGit(cur);
        else if (cur.gitDue >= 0) WakeAt(cur.gitDue);
    }

    /// <summary>Changes on disk: a repository's state is read again once they settle (a new .git starts a search).</summary>
    void GitAfterChanges(IReadOnlyList<FsChange> batch)
    {
        if (cur.isArchive) return;
        bool newRepo = batch.Any(c => Path.GetFileName(Path.TrimEndingDirectorySeparator(c.Path)) == ".git" && c.Kind != ChangeKind.Deleted);
        if (newRepo) { FindRepos(); return; }
        if (cur.repoRoots.Count > 0) cur.gitDue = time + 0.8f;
    }

    /// <summary>A path's change, or a folder's most pressing change inside, keyed by node id (cached per index version).</summary>
    (GitChange kind, bool inside)? GitFor(uint id)
    {
        var p = cur;
        if (p.ix == null || p.repos.Count == 0) return null;
        if (p.gitIds == null || p.gitIx != p.ix || p.gitIxVersion != p.ix.Version || p.gitIdsGen != p.gitGen)
        {
            var own = new Dictionary<uint, GitChange>();
            var inside = new Dictionary<uint, GitChange>();
            foreach (var repo in p.repos)
            {
                if (repo.Status.Error != null) continue;
                uint? top = p.ix.Find(repo.Root);
                foreach (var (rel, kind) in repo.Status.Changes)
                {
                    var full = Path.Combine(repo.Root, rel);
                    uint at;
                    if (p.ix.Find(full) is uint fid) { own[fid] = kind; at = p.ix.Parent[(int)fid]; }
                    else
                    {
                        // Deleted (or outside this tab): the nearest folder the map shows carries it.
                        var d = Path.GetDirectoryName(full);
                        uint? near = null;
                        while (d != null && (near = p.ix.Find(d)) == null) d = Path.GetDirectoryName(d);
                        if (near == null) continue;
                        at = near.Value;
                    }
                    // Up to the repository's folder (or the tab's root when the repository lies above it).
                    for (uint a = at; a != StorageIndex.NoParent; a = a == 0 ? StorageIndex.NoParent : p.ix.Parent[(int)a])
                    {
                        if (!inside.TryGetValue(a, out var was) || Urgency(kind) > Urgency(was)) inside[a] = kind;
                        if (top == a) break;
                    }
                }
            }
            p.gitIds = own; p.gitInside = inside;
            p.gitIx = p.ix; p.gitIxVersion = p.ix.Version; p.gitIdsGen = p.gitGen;
        }
        if (p.gitIds.TryGetValue(id, out var k)) return (k, false);
        if (p.gitInside!.TryGetValue(id, out var ki)) return (ki, true);
        return null;
    }

    /// <summary>The repository a path lies in (the deepest one).</summary>
    RepoInfo? RepoOf(string path)
    {
        RepoInfo? best = null;
        foreach (var r in cur.repos)
            if (IsUnder(path, r.Root) && (best == null || r.Root.Length > best.Root.Length)) best = r;
        return best;
    }

    static bool IsUnder(string path, string root)
    {
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var r = Path.TrimEndingDirectorySeparator(root);
        var p = Path.TrimEndingDirectorySeparator(path);
        return p.Equals(r, cmp) || p.StartsWith(r + Path.DirectorySeparatorChar, cmp);
    }

    /// <summary>The badge on a card: a dot for a changed item, a ring for a folder that holds changes.</summary>
    void DrawGitBadge(SKRect s, (GitChange kind, bool inside) g)
    {
        float m = Math.Min(s.Width, s.Height);
        if (m < 10) return;
        float r = Math.Clamp(m * 0.05f, 2.5f, 5.5f);
        float cx = s.Left + r + Math.Clamp(m * 0.06f, 3, 9), cy = s.Bottom - r - Math.Clamp(m * 0.06f, 3, 9);
        var c = GitColor(g.kind);
        if (g.inside) P.Ring(cx, cy, r, c, 1.6f);
        else { P.Circle(cx, cy, r + 1.2f, Theme.Bg.A(0.7f)); P.Circle(cx, cy, r, c); }
    }

    /// <summary>Lines for the info panel: the repository's branch and its changes, and this item's own state.</summary>
    void DrawGitInfo(uint id, float x, ref float y, float w)
    {
        if (ix == null || cur.repos.Count == 0) return;
        var path = ix.PathOf(id);
        if (RepoOf(path) is not { } repo) return;
        var st = repo.Status;
        if (st.Error != null) { P.Text(P.Fit("git: " + st.Error, w, 11.5f), x, y, 11.5f, Theme.Dim); y += 18; return; }
        string ab = st.Upstream == null ? L.T("no upstream") : st.Ahead == 0 && st.Behind == 0 ? L.T("up to date") : $"↑{st.Ahead} ↓{st.Behind}";
        P.Text(P.Fit(L.F("branch {0} · {1}", st.Branch ?? "?", ab), w, 11.5f), x, y, 11.5f, GitBlue);
        y += 18;
        if (GitFor(id) is { } g)
        {
            string what = g.inside ? L.P(ChangesUnder(repo, path), "changes inside ({0})|changes inside ({0})") : GitWord(g.kind);
            P.Circle(x + 5, y, 4, GitColor(g.kind));
            P.Text(P.Fit(what, w - 16, 11.5f), x + 16, y, 11.5f, Theme.Text.A(0.9f));
            y += 18;
        }
        else if (st.Changes.Count == 0 && NameRules.PathsEqual(Path.TrimEndingDirectorySeparator(path), repo.Root))
        {
            P.Text(L.T("working tree clean"), x, y, 11.5f, Theme.Dim); y += 18;
        }
    }

    static int ChangesUnder(RepoInfo repo, string folder)
    {
        int n = 0;
        foreach (var rel in repo.Status.Changes.Keys) if (IsUnder(Path.Combine(repo.Root, rel), folder)) n++;
        return n;
    }

    static string Summary(RepoStatus st)
    {
        if (st.Error != null) return st.Error;
        if (st.Changes.Count == 0) return L.T("clean");
        var parts = new List<string>();
        void P(GitChange k, Func<int, string> words) { int n = st.Count(k); if (n > 0) parts.Add(words(n)); }
        P(GitChange.Conflicted, n => L.P(n, "{0} conflicted|{0} conflicted")); P(GitChange.Modified, n => L.P(n, "{0} modified|{0} modified")); P(GitChange.Added, n => L.P(n, "{0} added|{0} added"));
        P(GitChange.Renamed, n => L.P(n, "{0} renamed|{0} renamed")); P(GitChange.Deleted, n => L.P(n, "{0} deleted|{0} deleted")); P(GitChange.Untracked, n => L.P(n, "{0} untracked|{0} untracked"));
        return string.Join(", ", parts);
    }

    // ---------- terminal and editor ----------

    /// <summary>The folder a menu action works in: the item when it is a folder, its parent otherwise.</summary>
    string? FolderOf(uint id)
    {
        if (ix == null || InArchive) return null;
        return ix.IsDir(id) ? ix.PathOf(id) : Path.GetDirectoryName(ix.PathOf(id));
    }

    void OpenTerminalIn(string folder)
    {
        if (!DevTools.OpenTerminal(folder)) Toast(L.T("No terminal could be started here."));
    }

    void OpenInCode(string path)
    {
        if (!DevTools.OpenInVsCode(path)) Toast(L.T("VS Code could not be started."));
    }

    // ---------- the Repositories card ----------

    sealed class ReposCard { public Pane Pane = null!; public float Scroll; public bool Closing; }
    ReposCard? reposCard;

    void OpenRepos()
    {
        if (ix == null || InArchive) return;
        if (cur.repos.Count == 0 && !cur.gitBusy) { Toast(Git.Exe == null ? L.T("git is not installed, so repositories can't be read.") : L.T("No git repositories in this folder.")); return; }
        reposCard = new ReposCard { Pane = cur };
        RefreshGit(cur);
    }

    void CloseRepos() { if (reposCard != null) reposCard.Closing = true; }

    bool ReposKey(Keys k)
    {
        if (reposCard == null || reposCard.Closing) return false;
        if (k == Keys.Escape) CloseRepos();
        if (k == Keys.F5) RefreshGit(reposCard.Pane);
        return true;
    }

    void DrawRepos()
    {
        if (reposCard == null) return;
        var t = reposCard;
        var spr = ui.Sp("repos", 0, 380, 0.8f);
        spr.T = t.Closing ? 0 : 1;
        float s = spr.Step(dt);
        if (Math.Abs(spr.X - spr.T) > 0.002f || Math.Abs(spr.V) > 0.01f) Anim.Busy = true;
        if (t.Pane.gitBusy) Working();
        if (t.Closing && s < 0.02f) { reposCard = null; return; }
        float a = Math.Clamp(s, 0, 1);
        P.Fill(new SKRect(0, 0, W, H), 0, new SKColor(0, 0, 0, (byte)(120 * a)));
        float cw = Math.Clamp(W * 0.7f, Math.Min(W - 32, 680), 1200), ch = Math.Clamp(Math.Min(H * 0.78f, 104 + Math.Max(1, t.Pane.repos.Count) * 64f), Math.Min(H - 32, 200), 900);
        var r = new SKRect(W / 2 - cw / 2, H / 2 - ch / 2 + (1 - s) * 24, W / 2 + cw / 2, H / 2 + ch / 2 + (1 - s) * 24);
        ui.Block(new SKRect(0, 0, W, H));
        P.Glow(r, 22, 40, 14, new SKColor(0, 0, 0, (byte)(160 * a)));
        P.Glass(r, 22, a);
        if (s < 0.5f || t.Closing) return;

        float x = r.Left + 22, y = r.Top + 30, bx = r.Right - 16;
        SKRect Btn(float w) { var b = new SKRect(bx - w, r.Top + 14, bx, r.Top + 46); bx -= w + 8; return b; }
        if (ui.Button("rp-close", Btn(38), "×", size: 18)) { CloseRepos(); return; }
        if (ui.Button("rp-refresh", Btn(100), t.Pane.gitBusy ? L.T("Reading…") : L.T("Refresh"), enabled: !t.Pane.gitBusy)) RefreshGit(t.Pane);
        var repos = t.Pane.repos;
        P.Text(L.T("Repositories"), x, y - 2, 16, Theme.Text, true);
        string sub = L.P(repos.Count, "{0} under {1}|{0} under {1}", t.Pane.ix?.RootPath) + (t.Pane.repoRoots.Count >= MaxRepos ? " " + L.F("(the first {0})", MaxRepos) : "");
        P.Text(P.Fit(sub, bx - x - 10, 11.5f), x, y + 17, 11.5f, Theme.Dim);

        var list = new SKRect(r.Left + 16, r.Top + 64, r.Right - 16, r.Bottom - 16);
        P.Fill(list, 12, new SKColor(0, 0, 0, 70));
        if (repos.Count == 0) { P.Text(t.Pane.gitBusy ? L.T("Asking git…") : L.T("No repositories"), list.MidX, list.MidY, 12.5f, Theme.Dim, false, 0); return; }
        const float Row = 64;
        float maxScroll = Math.Max(0, repos.Count * Row - list.Height + 8);
        if (list.Contains(mx, my) && ui.Wheel != 0) { t.Scroll = Math.Clamp(t.Scroll - ui.Wheel * 60, 0, maxScroll); ui.Wheel = 0; }
        t.Scroll = Math.Clamp(t.Scroll, 0, maxScroll);
        bool code = DevTools.VsCode != null;
        P.C.Save();
        P.C.ClipRect(list);
        for (int i = (int)(t.Scroll / Row); i < repos.Count; i++)
        {
            float ry = list.Top + 4 + i * Row - t.Scroll;
            if (ry > list.Bottom) break;
            var repo = repos[i];
            var st = repo.Status;
            var row = new SKRect(list.Left + 6, ry, list.Right - 6, ry + Row - 6);
            if (ui.Hot(row) && list.Contains(mx, my)) P.Fill(row, 10, Theme.CtlHot.A(0.5f));
            // Buttons on the right.
            float rb = row.Right - 8;
            SKRect RowBtn(float w) { var b = new SKRect(rb - w, row.MidY - 15, rb, row.MidY + 15); rb -= w + 6; return b; }
            bool usable = list.Contains(mx, my);
            if (code && ui.Button("rp-code" + i, RowBtn(76), "VS Code", enabled: true) && usable) OpenInCode(repo.Root);
            if (ui.Button("rp-term" + i, RowBtn(84), L.T("Terminal"), enabled: true) && usable) OpenTerminalIn(repo.Root);
            if (ui.Button("rp-go" + i, RowBtn(52), L.T("Go"), primary: true) && usable)
            {
                var root = repo.Root;
                CloseRepos();
                GoToPath(root);
                break;
            }
            // The repository: name, branch, changes, project kinds.
            float tx = row.Left + 14, tw = rb - tx - 10;
            var dot = st.Error != null ? Theme.Dim : st.Count(GitChange.Conflicted) > 0 ? GitRed : st.Changes.Count > 0 ? Theme.Warn : Theme.Ok;
            P.Circle(tx + 4, row.Top + 18, 4.5f, dot);
            float nw = P.Text(P.Fit(Pane.TitleOf(repo.Root), tw * 0.5f, 13.5f, true), tx + 16, row.Top + 18, 13.5f, Theme.Text, true);
            string br = st.Error != null ? "" : $"{st.Branch ?? "?"}" + (st.Upstream == null ? "" : st.Ahead == 0 && st.Behind == 0 ? " · " + L.T("up to date") : $" · ↑{st.Ahead} ↓{st.Behind}");
            P.Text(P.Fit(br, tw - nw - 30, 11.5f), tx + 16 + nw + 12, row.Top + 18, 11.5f, GitBlue);
            string kinds = repo.Kinds.Count == 0 ? "" : "   ·   " + string.Join(", ", repo.Kinds);
            P.Text(P.Fit(Summary(st) + kinds, tw - 16, 11.5f), tx + 16, row.Top + 38, 11.5f, Theme.Dim);
        }
        P.C.Restore();
    }

    // ---------- headless helpers (tests, screenshots) ----------

    public void ReposForShot() => Later(OpenRepos);
    public bool GitBusy { get { lock (Sync) return active.gitBusy; } }
    public int RepoCount { get { lock (Sync) return active.repos.Count; } }
    public IReadOnlyList<RepoInfo> ReposForTest { get { lock (Sync) return active.repos; } }
    public string? GitChangeForTest(string path)
    {
        lock (Sync)
        {
            string? r = null;
            On(active, () => { if (ix?.Find(path) is uint id && GitFor(id) is { } g) r = (g.inside ? "inside:" : "") + g.kind; });
            return r;
        }
    }
}

/// <summary>A repository as a tab knows it: git's status and what kind of project it holds.</summary>
public sealed record RepoInfo(string Root, RepoStatus Status, IReadOnlyList<string> Kinds);

/// <summary>Project kinds, from the marker files in a repository's top folder.</summary>
public static class ProjectKinds
{
    static readonly (string pattern, string kind)[] Markers =
    {
        ("*.sln", ".NET"), ("*.slnx", ".NET"), ("*.csproj", ".NET"), ("*.fsproj", ".NET"), ("global.json", ".NET"),
        ("package.json", "Node.js"), ("Cargo.toml", "Rust"), ("go.mod", "Go"),
        ("pyproject.toml", "Python"), ("requirements.txt", "Python"), ("setup.py", "Python"),
        ("pom.xml", "Java"), ("build.gradle", "Java/Kotlin"), ("build.gradle.kts", "Java/Kotlin"),
        ("CMakeLists.txt", "C/C++"), ("Makefile", "Make"), ("meson.build", "C/C++"),
        ("Gemfile", "Ruby"), ("composer.json", "PHP"), ("pubspec.yaml", "Dart"), ("Package.swift", "Swift"),
        ("*.uproject", "Unreal"), ("project.godot", "Godot"), ("Dockerfile", "Docker"),
    };

    public static IReadOnlyList<string> Of(string folder)
    {
        var kinds = new List<string>();
        try
        {
            foreach (var (pattern, kind) in Markers)
                if (!kinds.Contains(kind) && Directory.EnumerateFiles(folder, pattern, SearchOption.TopDirectoryOnly).Any()) kinds.Add(kind);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return kinds;
    }
}
