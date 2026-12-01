// Explo, MIT License. See LICENSE.
using System.Text;

namespace Explo.FileSystem;

/// <summary>
/// Mount points on Linux, from /proc/self/mountinfo. A walk of "/" must not descend into kernel and pseudo
/// filesystems (/proc, /sys, /dev…): their "files" are not stored anywhere, some report huge sizes, and
/// some block when read. Elsewhere nothing is skipped.
/// </summary>
public static class Mounts
{
    /// <summary>Filesystem types that hold no stored data.</summary>
    public static readonly HashSet<string> Virtual = new(StringComparer.Ordinal)
    {
        "proc", "sysfs", "devtmpfs", "devpts", "cgroup", "cgroup2", "securityfs", "pstore", "debugfs", "tracefs",
        "configfs", "fusectl", "mqueue", "hugetlbfs", "bpf", "autofs", "binfmt_misc", "efivarfs", "rpc_pipefs",
        "nsfs", "selinuxfs", "ramfs", "fuse.gvfsd-fuse", "fuse.portal",
    };

    /// <summary>(mount point, filesystem type) for each line of a mountinfo file.</summary>
    public static List<(string Path, string Type)> Parse(string mountinfo)
    {
        var list = new List<(string, string)>();
        foreach (var raw in mountinfo.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            // id parent major:minor root mount-point options [optional fields…] - fstype source super-options
            var dash = line.IndexOf(" - ", StringComparison.Ordinal);
            if (dash < 0) continue;
            var left = line[..dash].Split(' ');
            var right = line[(dash + 3)..].Split(' ');
            if (left.Length < 5 || right.Length < 1) continue;
            list.Add((Unescape(left[4]), right[0]));
        }
        return list;
    }

    /// <summary>mountinfo writes space, tab, newline and backslash as \040, \011, \012 and \134.</summary>
    static string Unescape(string s)
    {
        if (!s.Contains('\\')) return s;
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\' && IsOctal(s, i + 1))
            {
                sb.Append((char)Convert.ToInt32(s.Substring(i + 1, 3), 8));
                i += 3;
            }
            else sb.Append(s[i]);
        }
        return sb.ToString();
    }

    static bool IsOctal(string s, int at) => at + 3 <= s.Length && s.Substring(at, 3).All(c => c is >= '0' and <= '7');

    static List<string>? mountPoints;
    static long mountsReadAt;

    /// <summary>The mount point that holds a path (Linux), from a table read at most every few seconds; null elsewhere.</summary>
    public static string? MountPointOf(string fullPath)
    {
        if (!OperatingSystem.IsLinux()) return null;
        var list = mountPoints;
        if (list == null || Environment.TickCount64 - mountsReadAt > 5000)
        {
            try { list = Parse(File.ReadAllText("/proc/self/mountinfo")).Select(m => m.Path).Distinct().OrderByDescending(p => p.Length).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
            mountPoints = list; mountsReadAt = Environment.TickCount64;
        }
        return MountPointOf(fullPath, list);
    }

    /// <summary>The longest mount point that is the path or one of its parents.</summary>
    public static string? MountPointOf(string fullPath, IReadOnlyList<string> mountPointsLongestFirst)
    {
        foreach (var m in mountPointsLongestFirst)
            if (m == "/" || fullPath == m || fullPath.StartsWith(m + "/", StringComparison.Ordinal)) return m;
        return null;
    }

    /// <summary>The virtual mount points to leave out of a walk (empty off Linux, or when /proc can't be read).</summary>
    public static HashSet<string> VirtualMountPoints()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (!OperatingSystem.IsLinux()) return set;
        try
        {
            foreach (var (path, type) in Parse(File.ReadAllText("/proc/self/mountinfo")))
                if (Virtual.Contains(type) && path != "/") set.Add(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return set;
    }
}
