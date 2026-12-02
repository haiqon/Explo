// Explo, MIT License. See LICENSE.
using System.IO.Compression;
using System.Text;
using Explo.Core;
using Explo.Platform.Windows;
using Xunit;

namespace Explo.Tests;

public sealed class UpdateTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "explo-update-" + Guid.NewGuid().ToString("N")[..8]);

    public UpdateTests() => Directory.CreateDirectory(dir);
    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    // Explo ships Windows builds for x64 only, so only an x64 process is offered a file (the tests also run on arm64 Macs).
    static bool X64 => System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64;

    [Theory]
    [InlineData("0.2.1-alpha", "0.2.0-alpha", 1)]
    [InlineData("0.2.0", "0.2.0-alpha", 1)]
    [InlineData("v0.3.0-alpha", "0.2.9", 1)]
    [InlineData("0.2.0-alpha.10", "0.2.0-alpha.9", 1)]
    [InlineData("0.2.0-beta", "0.2.0-alpha", 1)]
    [InlineData("0.2.1-alpha+abc", "0.2.1-alpha", 0)]
    [InlineData("0.10.0", "0.9.0", 1)]
    public void Versions_compare_as_semantic_versions(string a, string b, int sign)
    {
        Assert.Equal(sign, Math.Sign(Updates.Compare(a, b)));
        Assert.Equal(-sign, Math.Sign(Updates.Compare(b, a)));
    }

    sealed class Fixed(string? asset) : IUpdateInstaller
    {
        public string? AssetFor(string version) => asset?.Replace("{v}", version);
        public bool Apply(string file, string version, bool start = true) => false;
    }

    static string Release(string tag, bool pre = false, params string[] assets)
    {
        string a = string.Join(",", assets.Select(n => $$"""{"name":"{{n}}","size":123,"browser_download_url":"https://github.com/haiqon/Explo/releases/download/{{tag}}/{{n}}"}""")
            .Append("""{"name":"evil.exe","browser_download_url":"https://example.invalid/evil.exe"}"""));
        return $$"""{"tag_name":"{{tag}}","draft":false,"prerelease":{{(pre ? "true" : "false")}},"html_url":"https://github.com/haiqon/Explo/releases/tag/{{tag}}","assets":[{{a}}]}""";
    }

    [Fact]
    public void A_newer_release_names_this_copys_file_and_its_checksums()
    {
        var json = Release("v0.3.0-alpha", false, "Explo-0.3.0-alpha-win-x64-setup.exe", "Explo-0.3.0-alpha-win-x64-portable.zip", "SHA256SUMS.txt");
        var r = Updates.Parse(json, "0.2.1-alpha", new Fixed("Explo-{v}-win-x64-setup.exe"))!;
        Assert.Equal("0.3.0-alpha", r.Version);
        Assert.True(r.CanInstall);
        Assert.Equal("Explo-0.3.0-alpha-win-x64-setup.exe", r.AssetName);
        Assert.StartsWith("https://github.com/haiqon/Explo/releases/download/", r.AssetUrl);
        Assert.EndsWith("SHA256SUMS.txt", r.SumsUrl);
        Assert.Equal(123, r.AssetSize);

        // Not newer, a pre-release, or a copy that can't install: nothing to install.
        Assert.Null(Updates.Parse(json, "0.3.0-alpha", new Fixed("x")));
        Assert.Null(Updates.Parse(Release("v0.4.0", true), "0.2.1-alpha", new Fixed("x")));
        var notice = Updates.Parse(json, "0.2.1-alpha", null)!;
        Assert.False(notice.CanInstall);
        Assert.Equal("https://github.com/haiqon/Explo/releases/tag/v0.3.0-alpha", notice.PageUrl);
        // Only files under this repository's release downloads are taken.
        Assert.Null(Updates.Parse(json, "0.2.1-alpha", new Fixed("evil.exe"))!.AssetUrl);
        // No checksums in the release: it can't be verified, so it isn't installed.
        Assert.False(Updates.Parse(Release("v0.3.0-alpha", false, "Explo-0.3.0-alpha-win-x64-setup.exe"), "0.2.1-alpha", new Fixed("Explo-{v}-win-x64-setup.exe"))!.CanInstall);
    }

    [Fact]
    public void Checksums_are_read_per_file()
    {
        string h1 = new('a', 64), h2 = new('B', 64);
        string sums = $"{h1}  Explo-1-win-x64-setup.exe\n{h2} *Explo-1-linux-x64.tar.gz\r\nnot a line\n";
        Assert.Equal(h1, Updates.ExpectedHash(sums, "Explo-1-win-x64-setup.exe"));
        Assert.Equal(h2.ToLowerInvariant(), Updates.ExpectedHash(sums, "Explo-1-linux-x64.tar.gz"));
        Assert.Null(Updates.ExpectedHash(sums, "Explo-1-win-x64-portable.zip"));
        var f = Path.Combine(dir, "x.bin");
        File.WriteAllText(f, "abc");
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", Updates.HashOf(f));
    }

    static MemoryStream PortableZip(string top, params (string Name, string Text)[] files)
    {
        var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var (n, t) in files)
                using (var w = new StreamWriter(z.CreateEntry(top + "/" + n).Open(), Encoding.UTF8)) w.Write(t);
        ms.Position = 0;
        return ms;
    }

    /// <summary>A zip with these exact entry names (name, text, name, text…).</summary>
    static MemoryStream PortableZip(string name1, string text1, string name2, string text2)
    {
        var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var (n, t) in new[] { (name1, text1), (name2, text2) })
                using (var w = new StreamWriter(z.CreateEntry(n).Open(), Encoding.UTF8)) w.Write(t);
        ms.Position = 0;
        return ms;
    }

    [Fact]
    public void A_portable_copy_is_updated_in_place_and_keeps_its_data()
    {
        File.WriteAllText(Path.Combine(dir, "Explo.exe"), "v1");
        File.WriteAllText(Path.Combine(dir, "Explo.portable"), "marker");
        Directory.CreateDirectory(Path.Combine(dir, "Data"));
        File.WriteAllText(Path.Combine(dir, "Data", "state.json"), "mine");
        var u = new WindowsUpdater(dir);
        Assert.Equal(X64 ? "Explo-0.3.0-win-x64-portable.zip" : null, u.AssetFor("0.3.0"));

        // The running exe is open: it is renamed aside, the new one written beside it.
        using (File.Open(Path.Combine(dir, "Explo.exe"), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        {
            int n = WindowsUpdater.UnpackPortable(dir, PortableZip("Explo-0.3.0-win-x64-portable",
                ("Explo.exe", "v2"), ("Explo.portable", "marker"), ("licenses/a.txt", "A"), ("Data/state.json", "theirs")));
            Assert.Equal(3, n);
        }
        Assert.Equal("v2", File.ReadAllText(Path.Combine(dir, "Explo.exe")));
        Assert.Equal("A", File.ReadAllText(Path.Combine(dir, "licenses", "a.txt")));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(dir, "Data", "state.json")));

        WindowsUpdater.CleanUp(dir);
        Assert.Empty(Directory.GetFiles(dir, "*.old", SearchOption.AllDirectories));

        // An archive written by Windows PowerShell 5.1 ('\' between folders, as Explo 0.2.1's) works too.
        WindowsUpdater.UnpackPortable(dir, PortableZip(@"Explo-0.3.1-win-x64-portable\Explo.exe", "v3", @"Explo-0.3.1-win-x64-portable\licenses\b.txt", "B"));
        Assert.Equal("v3", File.ReadAllText(Path.Combine(dir, "Explo.exe")));
        Assert.Equal("B", File.ReadAllText(Path.Combine(dir, "licenses", "b.txt")));

        // Not a portable archive, or one that reaches outside: refused.
        Assert.Throws<InvalidDataException>(() => WindowsUpdater.UnpackPortable(dir, PortableZip("x", ("readme.txt", "no exe"))));
        Assert.Throws<InvalidDataException>(() => WindowsUpdater.UnpackPortable(dir, PortableZip("p", ("Explo.exe", "x"), ("../escape.txt", "x"))));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(dir)!, "escape.txt")));
    }

    [Fact]
    public void Which_file_updates_which_copy()
    {
        var u = new WindowsUpdater(dir);
        Assert.Null(u.AssetFor("0.3.0"));                                   // a development build
        File.WriteAllText(Path.Combine(dir, Installation.Manifest), "Explo 0.2.1\nExplo.exe\n");
        Assert.Equal(X64 ? "Explo-0.3.0-win-x64-setup.exe" : null, u.AssetFor("0.3.0"));
        Assert.False(new WindowsUpdater(Path.Combine(dir, "nothing-here")).Apply("x", "0.3.0"));
    }
}
