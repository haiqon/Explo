// Explo, MIT License. See LICENSE.
using Explo.Core;
using System.Diagnostics;
using System.Text;

namespace Explo.FileSystem;

/// <summary>What git says about one path in a working tree.</summary>
public enum GitChange { Modified, Added, Deleted, Renamed, Untracked, Conflicted }

/// <summary>The state of one repository: branch, distance from its upstream, and every changed path.</summary>
public sealed class RepoStatus
{
    public required string Root { get; init; }
    public string? Branch { get; init; }
    public string? Upstream { get; init; }
    public int Ahead { get; init; }
    public int Behind { get; init; }
    /// <summary>Path relative to <see cref="Root"/> (with the system's separator) → what changed.</summary>
    public IReadOnlyDictionary<string, GitChange> Changes { get; init; } = new Dictionary<string, GitChange>();
    /// <summary>Why the status could not be read (git missing, not a repository, timed out).</summary>
    public string? Error { get; init; }

    public int Count(GitChange kind) => Changes.Values.Count(c => c == kind);
}

/// <summary>
/// Reads repositories through an installed git, run as its own process (Explo ships none and links none):
/// <c>git status --porcelain=v2 --branch -z</c>, with <c>GIT_OPTIONAL_LOCKS=0</c> so a status never takes the
/// index lock another git command might be waiting for.
/// </summary>
public static class Git
{
    static string? exe;
    static bool looked;

    public static string? Exe
    {
        get
        {
            if (looked) return exe;
            looked = true;
            exe = Find();
            return exe;
        }
    }

    static string? Find()
    {
        var names = OperatingSystem.IsWindows() ? new[] { "git.exe" } : new[] { "git" };
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).ToList();
        if (OperatingSystem.IsWindows())
            foreach (var pf in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
                if (!string.IsNullOrEmpty(pf)) dirs.Add(Path.Combine(pf, "Git", "cmd"));
        foreach (var d in dirs)
            foreach (var n in names)
            {
                try { var p = Path.Combine(d.Trim('"'), n); if (File.Exists(p)) return p; }
                catch (ArgumentException) { }
            }
        return null;
    }

    /// <summary>The working tree that holds <paramref name="path"/>: the nearest folder with a .git folder or file.</summary>
    public static string? RootOf(string path)
    {
        for (var d = Directory.Exists(path) ? path : Path.GetDirectoryName(path); !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d))
        {
            var g = Path.Combine(d, ".git");
            if (Directory.Exists(g) || File.Exists(g)) return Path.TrimEndingDirectorySeparator(d);
        }
        return null;
    }

    public static RepoStatus Status(string root, CancellationToken ct = default)
    {
        if (Exe is not { } git) return new RepoStatus { Root = root, Error = L.T("git is not installed") };
        var psi = new ProcessStartInfo(git)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8, WorkingDirectory = root,
        };
        foreach (var a in new[] { "-c", "core.quotepath=off", "status", "--porcelain=v2", "--branch", "-z", "--untracked-files=all" }) psi.ArgumentList.Add(a);
        psi.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        try
        {
            using var p = Process.Start(psi) ?? throw new IOException("git did not start");
            p.StandardInput.Close();
            var err = p.StandardError.ReadToEndAsync(ct);
            var outTask = p.StandardOutput.ReadToEndAsync(ct);
            using var reg = ct.Register(() => { try { p.Kill(true); } catch (InvalidOperationException) { } });
            if (!p.WaitForExit(20_000)) { try { p.Kill(true); } catch (InvalidOperationException) { } return new RepoStatus { Root = root, Error = L.T("git status took too long") }; }
            ct.ThrowIfCancellationRequested();
            var output = outTask.Result;
            if (p.ExitCode != 0)
                return new RepoStatus { Root = root, Error = err.Result.Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? L.F("git exited with {0}", p.ExitCode) };
            return Parse(root, output);
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new RepoStatus { Root = root, Error = ex.Message };
        }
    }

    /// <summary>Reads <c>git status --porcelain=v2 --branch -z</c> output.</summary>
    public static RepoStatus Parse(string root, string output)
    {
        string? branch = null, upstream = null;
        int ahead = 0, behind = 0;
        var changes = new Dictionary<string, GitChange>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var parts = output.Split('\0');
        string Local(string p) => p.Replace('/', Path.DirectorySeparatorChar).TrimEnd(Path.DirectorySeparatorChar);
        for (int i = 0; i < parts.Length; i++)
        {
            var line = parts[i];
            if (line.Length == 0) continue;
            if (line.StartsWith("# branch.head ", StringComparison.Ordinal)) { branch = line[14..]; if (branch == "(detached)") branch = "detached HEAD"; continue; }
            if (line.StartsWith("# branch.upstream ", StringComparison.Ordinal)) { upstream = line[18..]; continue; }
            if (line.StartsWith("# branch.ab ", StringComparison.Ordinal))
            {
                var ab = line[12..].Split(' ');
                if (ab.Length == 2) { int.TryParse(ab[0].TrimStart('+'), out ahead); int.TryParse(ab[1].TrimStart('-'), out behind); }
                continue;
            }
            if (line[0] == '#') continue;
            switch (line[0])
            {
                case '1':
                    {
                        // 1 XY sub mH mI mW hH hI path
                        var f = line.Split(' ', 9);
                        if (f.Length < 9) break;
                        changes[Local(f[8])] = Kind(f[1]);
                        break;
                    }
                case '2':
                    {
                        // 2 XY sub mH mI mW hH hI Xscore path, then the original path as the next field
                        var f = line.Split(' ', 10);
                        if (f.Length < 10) break;
                        changes[Local(f[9])] = GitChange.Renamed;
                        i++;   // the original path
                        break;
                    }
                case 'u':
                    {
                        var f = line.Split(' ', 11);
                        if (f.Length < 11) break;
                        changes[Local(f[10])] = GitChange.Conflicted;
                        break;
                    }
                case '?':
                    if (line.Length > 2) changes[Local(line[2..])] = GitChange.Untracked;
                    break;
            }
        }
        return new RepoStatus { Root = root, Branch = branch, Upstream = upstream, Ahead = ahead, Behind = behind, Changes = changes };
    }

    static GitChange Kind(string xy)
    {
        if (xy.Contains('D')) return GitChange.Deleted;
        if (xy[0] == 'A') return GitChange.Added;
        if (xy.Contains('R') || xy.Contains('C')) return GitChange.Renamed;
        return GitChange.Modified;
    }
}
