// Explo, MIT License. See LICENSE.
// Windows Shell services of the Files view: places, icons and type names, shortcuts and the Recycle Bin.
using System.Runtime.Versioning;
using Explo.Platform.Windows;
using Explo.Shell;
using Xunit;

namespace Explo.Tests;

public class ShellPlacesTests
{
    static string TempDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "explo-shell-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(d);
        return d;
    }

    [Fact]
    public void Known_folders_and_drives_are_listed()
    {
        if (!OperatingSystem.IsWindows()) return;
        var places = new WindowsPlaces();
        var known = places.KnownFolders();
        Assert.Contains(known, p => p.Kind == PlaceKind.KnownFolder && Directory.Exists(p.Path) && p.Name.Length > 0
            && (p.Path.EndsWith("Downloads", StringComparison.OrdinalIgnoreCase) || p.Path.Equals(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), StringComparison.OrdinalIgnoreCase)));
        Assert.All(known, p => Assert.True(Directory.Exists(p.Path), p.Path));

        var system = Path.GetPathRoot(Environment.SystemDirectory)!;
        var drives = places.Drives();
        var c = Assert.Single(drives, d => string.Equals(d.Path, system, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(PlaceKind.Drive, c.Kind);
        Assert.True(c.Ready);
        Assert.True(c.TotalBytes > 0 && c.FreeBytes > 0 && c.FreeBytes <= c.TotalBytes);
        Assert.Contains(system.TrimEnd('\\'), c.Name);   // "Local Disk (C:)"
        Assert.NotNull(places.NetworkLocations());
        Assert.Empty(places.SharesOf(@"\\explo-no-such-server-" + Guid.NewGuid().ToString("N")[..6], new CancellationTokenSource(TimeSpan.FromSeconds(3)).Token));
    }

    [Fact]
    public void Icons_and_type_names_come_from_the_shell()
    {
        if (!OperatingSystem.IsWindows()) return;
        var icons = new WindowsFileIcons();
        foreach (var size in new[] { 16, 32 })
        {
            var img = icons.Icon(@"C:\nowhere\x.txt", false, size);
            Assert.NotNull(img);
            Assert.Equal(size, img!.Width);
            Assert.Equal(size, img.Height);
            Assert.Equal(size * size * 4, img.Bgra.Length);
            Assert.Contains(img.Bgra.Where((_, i) => i % 4 == 3), a => a != 0);
            Assert.Same(img, icons.Icon(@"D:\other\y.TXT", false, size));   // cached per extension
        }
        var folder = icons.Icon(Path.GetTempPath(), true, 32);
        Assert.NotNull(folder);
        Assert.Contains(folder!.Bgra.Where((_, i) => i % 4 == 3), a => a != 0);
        Assert.NotNull(icons.Icon(Environment.ProcessPath ?? Path.Combine(Environment.SystemDirectory, "notepad.exe"), false, 48));
        Assert.False(string.IsNullOrWhiteSpace(icons.TypeName("a.txt", false)));
        Assert.False(string.IsNullOrWhiteSpace(icons.TypeName("folder", true)));
        Assert.NotEqual(icons.TypeName("a.txt", false), icons.TypeName("folder", true));
    }

    [Fact]
    public void A_shortcut_resolves_to_its_target()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = TempDir();
        try
        {
            var target = Path.Combine(dir, "target file.txt");
            File.WriteAllText(target, "x");
            var lnk = Path.Combine(dir, "link.lnk");
            WindowsLinkResolver.Create(lnk, target);
            var resolver = new WindowsLinkResolver();
            Assert.Equal(target, resolver.Target(lnk), ignoreCase: true);
            File.Delete(target);
            Assert.Null(resolver.Target(lnk));   // broken
            Assert.Null(resolver.Target(Path.Combine(dir, "missing.lnk")));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact, SupportedOSPlatform("windows")]
    public void Recycle_bin_lists_restores_and_deletes_our_own_item()
    {
        if (!OperatingSystem.IsWindows()) return;
        var trash = new WindowsTrash();
        var bin = new WindowsRecycleBin();
        var dir = TempDir();
        try
        {
            var file = Path.Combine(dir, "explo-bin-test.txt");
            File.WriteAllText(file, "recycled content");
            if (!trash.CanTrash(file)) return;   // temp folder not on a drive with a Recycle Bin

            trash.MoveToTrash(file);
            Assert.False(File.Exists(file));
            var item = Assert.Single(bin.List(), i => string.Equals(i.OriginalPath, file, StringComparison.OrdinalIgnoreCase));
            Assert.Equal("explo-bin-test.txt", item.Name);
            Assert.False(item.IsDirectory);
            Assert.Equal(16, item.Size);
            Assert.True(File.Exists(item.DataPath));
            Assert.True((DateTime.UtcNow - item.DeletedUtc).Duration() < TimeSpan.FromMinutes(5));

            Assert.Equal(file, bin.Restore(item), ignoreCase: true);
            Assert.Equal("recycled content", File.ReadAllText(file));
            Assert.DoesNotContain(bin.List(), i => i.DataPath == item.DataPath);

            trash.MoveToTrash(file);
            var again = Assert.Single(bin.List(), i => string.Equals(i.OriginalPath, file, StringComparison.OrdinalIgnoreCase));
            // Restoring onto a taken name puts it beside: "name (2).ext".
            File.WriteAllText(file, "new");
            var beside = bin.Restore(again);
            Assert.Equal(Path.Combine(dir, "explo-bin-test (2).txt"), beside, ignoreCase: true);
            Assert.Equal("recycled content", File.ReadAllText(beside));

            trash.MoveToTrash(beside);
            var third = Assert.Single(bin.List(), i => string.Equals(i.OriginalPath, beside, StringComparison.OrdinalIgnoreCase));
            bin.Delete(third);
            Assert.False(File.Exists(third.DataPath));
            Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(third.DataPath)!, "$I" + Path.GetFileName(third.DataPath)[2..])));
            Assert.DoesNotContain(bin.List(), i => string.Equals(i.OriginalPath, beside, StringComparison.OrdinalIgnoreCase));
            Assert.False(File.Exists(beside));

            // Only entries of this user's own bin are accepted.
            Assert.Throws<IOException>(() => bin.Delete(third with { DataPath = Path.Combine(dir, "$Rfake.txt") }));
        }
        finally { Directory.Delete(dir, true); }
    }
}
