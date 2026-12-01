// Explo, MIT License. See LICENSE.
// Linux pieces that are plain logic and run on any OS: the mount table, file URIs and the clipboard formats
// file managers use. What needs a Linux desktop (the tools, D-Bus, the window) is not tested here.
using Explo.FileSystem;
using Explo.Platform.Linux;
using Xunit;

namespace Explo.Tests;

public sealed class LinuxTests
{
    const string MountInfo = """
        22 1 8:2 / / rw,relatime shared:1 - ext4 /dev/sda2 rw
        23 22 0:21 / /proc rw,nosuid,nodev,noexec,relatime shared:12 - proc proc rw
        24 22 0:22 / /sys rw,nosuid shared:2 - sysfs sysfs rw
        25 22 0:5 / /dev rw,nosuid shared:3 - devtmpfs udev rw,size=8000k
        26 25 0:23 / /dev/pts rw shared:4 - devpts devpts rw
        40 22 8:17 / /mnt/My\040Disk rw,relatime shared:20 - ext4 /dev/sdb1 rw
        41 22 0:40 / /run/user/1000 rw shared:21 - tmpfs tmpfs rw
        42 22 8:3 / /home rw,relatime - btrfs /dev/sda3 rw
        bad line without dash
        """;

    [Fact]
    public void Mountinfo_is_parsed_with_escapes_and_virtual_types()
    {
        var m = Mounts.Parse(MountInfo);
        Assert.Equal(8, m.Count);
        Assert.Contains(("/mnt/My Disk", "ext4"), m);
        Assert.Contains(("/proc", "proc"), m);
        var virt = m.Where(x => Mounts.Virtual.Contains(x.Type)).Select(x => x.Path).ToList();
        Assert.Equal(new[] { "/proc", "/sys", "/dev", "/dev/pts" }, virt);
        Assert.DoesNotContain("/run/user/1000", virt);   // tmpfs holds real (if temporary) files

        var points = m.Select(x => x.Path).OrderByDescending(p => p.Length).ToList();
        Assert.Equal("/home", Mounts.MountPointOf("/home/me/a.txt", points));
        Assert.Equal("/", Mounts.MountPointOf("/homework/a.txt", points));          // not /home
        Assert.Equal("/mnt/My Disk", Mounts.MountPointOf("/mnt/My Disk", points));
        Assert.Equal("/", Mounts.MountPointOf("/etc/hosts", points));
        // Off Linux the live lookup answers nothing and SameVolume keeps comparing drives.
        if (!OperatingSystem.IsLinux())
        {
            Assert.Null(Mounts.MountPointOf("/home"));
            Assert.Empty(Mounts.VirtualMountPoints());
        }
    }

    [Fact]
    public void File_uris_round_trip()
    {
        foreach (var p in new[] { "/home/me/a b.txt", "/tmp/ünïcödé/файл.md", "/x/100%#?.txt", "/plain/path" })
        {
            var u = FileUri.From(p);
            Assert.StartsWith("file:///", u);
            Assert.DoesNotContain(' ', u);
            Assert.Equal(p, FileUri.ToPath(u));
        }
        Assert.Equal("file:///home/me/a%20b.txt", FileUri.From("/home/me/a b.txt"));
        Assert.Equal("/srv/x", FileUri.ToPath("file://localhost/srv/x"));
        Assert.Null(FileUri.ToPath("file://otherhost/srv/x"));
        Assert.Null(FileUri.ToPath("https://example.invalid/x"));
    }

    [Fact]
    public void Clipboard_formats_of_file_managers()
    {
        var paths = new[] { "/home/me/a b.txt", "/home/me/dir" };
        var g = ClipboardFormats.ToGnome(paths, cut: true);
        Assert.Equal("cut\nfile:///home/me/a%20b.txt\nfile:///home/me/dir", g);
        var back = ClipboardFormats.FromGnome(g)!.Value;
        Assert.True(back.Cut);
        Assert.Equal(paths, back.Paths);
        Assert.False(ClipboardFormats.FromGnome(ClipboardFormats.ToGnome(paths, false))!.Value.Cut);
        Assert.Null(ClipboardFormats.FromGnome("hello"));

        var u = ClipboardFormats.ToUriList(paths);
        Assert.EndsWith("\r\n", u);
        Assert.Equal(paths, ClipboardFormats.FromUriList("# comment\r\n" + u));
        Assert.Null(ClipboardFormats.FromUriList("just text"));
    }

    [Fact]
    public void Same_volume_on_this_system()
    {
        var a = Path.Combine(Path.GetTempPath(), "x");
        Assert.True(NameRules.SameVolume(a, Path.Combine(Path.GetTempPath(), "y", "z")));
        if (OperatingSystem.IsWindows()) Assert.False(NameRules.SameVolume(@"C:\a", @"\\server\share\b"));
    }
}
