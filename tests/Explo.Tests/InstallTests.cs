// Explo, MIT License. See LICENSE.
// Portable mode and the per-user installer's file handling. Everything happens inside a temporary folder:
// no shortcuts and no uninstall entry are written (InstallOptions(false, false, false)).
using System.IO.Compression;
using Explo.Core;
using Explo.Platform.Windows;
using Xunit;

namespace Explo.Tests;

public sealed class InstallTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "explo-install-" + Guid.NewGuid().ToString("N")[..8]);
    static readonly InstallOptions NothingOutside = new(StartMenu: false, Desktop: false, Register: false);

    public InstallTests() => Directory.CreateDirectory(dir);
    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    static MemoryStream Zip(params (string name, string text)[] files)
    {
        var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in files)
                using (var w = new StreamWriter(z.CreateEntry(name).Open())) w.Write(text);
        ms.Position = 0;
        return ms;
    }

    [Fact]
    public void State_goes_beside_the_executable_only_with_the_portable_marker()
    {
        var exeDir = Directory.CreateDirectory(Path.Combine(dir, "app")).FullName;
        var local = Path.Combine(dir, "local");
        Assert.Equal(Path.Combine(local, "Explo"), ExploPaths.Resolve(null, exeDir, local));
        File.WriteAllText(Path.Combine(exeDir, ExploPaths.PortableMarker), "");
        Assert.Equal(Path.Combine(exeDir, "Data"), ExploPaths.Resolve(null, exeDir, local));
        Assert.Equal(@"X:\custom", ExploPaths.Resolve(@"X:\custom", exeDir, local));   // the variable still wins
    }

    [Fact]
    public void Install_replaces_an_earlier_version_and_uninstall_leaves_the_users_files()
    {
        if (!OperatingSystem.IsWindows()) return;   // the setup (registry, shortcuts, "rd" clean-up) is Windows only
        var target = Path.Combine(dir, "Programs", "Explo");
        using (var v1 = Zip(("Explo.exe", "v1"), ("old.dll", "gone in v2"), ("licenses/a.txt", "A")))
            Installation.Install(target, v1, "0.1.0", NothingOutside);
        Assert.Equal("v1", File.ReadAllText(Path.Combine(target, "Explo.exe")));
        Assert.Equal(new[] { "Explo.exe", "old.dll", Path.Combine("licenses", "a.txt") }, Installation.InstalledFiles(target));

        File.WriteAllText(Path.Combine(target, "my notes.txt"), "the user's");
        using (var v2 = Zip(("Explo.exe", "v2"), ("licenses/a.txt", "A2")))
            Installation.Install(target, v2, "0.2.0", NothingOutside);
        Assert.Equal("v2", File.ReadAllText(Path.Combine(target, "Explo.exe")));
        Assert.False(File.Exists(Path.Combine(target, "old.dll")));               // no longer shipped
        Assert.StartsWith("Explo 0.2.0", File.ReadAllText(Path.Combine(target, Installation.Manifest)));

        var r = Installation.Uninstall(target, scheduleLocked: false);
        Assert.Equal(0, r.Left);
        Assert.False(File.Exists(Path.Combine(target, "Explo.exe")));
        Assert.False(Directory.Exists(Path.Combine(target, "licenses")));
        Assert.Equal("the user's", File.ReadAllText(Path.Combine(target, "my notes.txt")));   // never installed, never removed
    }

    [Fact]
    public void Uninstall_ignores_a_folder_the_installer_did_not_create()
    {
        File.WriteAllText(Path.Combine(dir, "Explo.exe"), "portable copy");
        var r = Installation.Uninstall(dir, scheduleLocked: false);
        Assert.Equal(0, r.Removed);
        Assert.True(File.Exists(Path.Combine(dir, "Explo.exe")));
    }

    [Fact]
    public void A_payload_cannot_write_outside_the_install_folder()
    {
        var target = Path.Combine(dir, "in");
        using var evil = Zip(("../escaped.txt", "x"));
        Assert.Throws<InvalidDataException>(() => Installation.Install(target, evil, "0", NothingOutside));
        Assert.False(File.Exists(Path.Combine(dir, "escaped.txt")));
    }
}
