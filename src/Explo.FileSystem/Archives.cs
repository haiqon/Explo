// Explo, MIT License. See LICENSE.
// Which files open as folders (IsBrowsable, multi-part RAR and split ".001" rules, ExtensionsOf), the archive
// stem used for "Extract to <name>", and the refusal to extract through links follow UltraExplorer
//   (https://github.com/So2K/UltraExplorer), src/UltraExplorer/Services/Archives/ArchiveFormats.cs and
//   ArchiveService.cs (StemOf, EnsureSafeOutput). Copyright (c) 2026 UltraExplorer contributors, MIT License.
// UltraExplorer loads 7-Zip's 7z.dll in its own process. Explo keeps 7-Zip (LGPL) a separate program: it runs
// an installed 7z executable and reads its output; zip and tar are read with .NET's own libraries.

using System.Diagnostics;
using Explo.Core;
using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Explo.FileSystem;

/// <summary>One item inside an archive. <see cref="Path"/> uses '/' and never starts with one.</summary>
public readonly record struct ArchiveItem(string Path, long Size, long Packed, bool IsFolder, DateTime? Modified);

/// <summary>Lists, extracts and tests one family of archive formats.</summary>
public interface IArchiveReader
{
    string Name { get; }
    bool CanRead(string archive);
    IReadOnlyList<ArchiveItem> List(string archive, CancellationToken ct);
    /// <summary>
    /// Extracts <paramref name="entries"/> (all when null) under <paramref name="dest"/>, keeping their paths.
    /// <paramref name="progress"/> gets bytes written so far.
    /// </summary>
    void Extract(string archive, IReadOnlyCollection<string>? entries, string dest, Action<long> progress, CancellationToken ct);
    /// <summary>Reads every entry through, checking what the format can check (CRC). Throws on damage.</summary>
    void Test(string archive, Action<long> progress, CancellationToken ct);
}

/// <summary>Carries a downloaded archive's "came from the internet" mark onto what is extracted from it.</summary>
public interface IOriginMark
{
    void Propagate(string archive, string extractedFile);
}

public static class ArchiveFormats
{
    static readonly HashSet<string> Browsable = new(StringComparer.OrdinalIgnoreCase)
    {
        "zip", "7z", "rar", "tar", "tgz", "tbz", "tbz2", "txz", "tzst", "tlz", "taz",
        "gz", "bz2", "xz", "zst", "lz", "lzma", "z",
        "cab", "iso", "wim", "arj", "lzh", "lha", "cpio", "rpm", "deb", "dmg", "vhd", "vhdx", "squashfs",
        "001",
    };

    /// <summary>Whether a file of this name is an archive Explo opens as a folder (not every container: an .exe or a .docx stays a file).</summary>
    public static bool IsBrowsable(string name)
    {
        name = Path.GetFileName(name);
        int dot = name.LastIndexOf('.');
        if (dot <= 0 || dot == name.Length - 1) return false;
        var ext = name[(dot + 1)..];
        if (!Browsable.Contains(ext)) return false;
        // A multi-part RAR opens by its first part only: the rest are the same archive again.
        if (ext.Equals("rar", StringComparison.OrdinalIgnoreCase))
        {
            var stem = name[..dot];
            int part = stem.LastIndexOf(".part", StringComparison.OrdinalIgnoreCase);
            if (part > 0 && int.TryParse(stem[(part + 5)..], out var number)) return number == 1;
        }
        // ".001" only as the first volume of a split archive: "x.7z.001".
        if (ext == "001")
        {
            var inner = name[..dot];
            int innerDot = inner.LastIndexOf('.');
            return innerDot > 0 && Browsable.Contains(inner[(innerDot + 1)..]);
        }
        return true;
    }

    /// <summary>The extensions a file name carries, last first: "a.tar.gz" is gz, then tar.</summary>
    public static IEnumerable<string> ExtensionsOf(string path)
    {
        var parts = Path.GetFileName(path).Split('.');
        for (int i = parts.Length - 1; i >= 1; i--) yield return parts[i];
    }

    /// <summary>The archive's name without its archive extensions: "photos.tar.gz" → "photos".</summary>
    public static string StemOf(string archive)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(archive));
        while (Path.GetExtension(name) is { Length: > 1 } ext && IsBrowsable("x" + ext) || name.EndsWith(".001", StringComparison.Ordinal))
        {
            var shorter = Path.GetFileNameWithoutExtension(name);
            if (shorter.Length == 0) break;
            name = shorter;
        }
        return name;
    }
}

/// <summary>The archive readers available here: .NET's own for zip and tar, an installed 7-Zip for the rest.</summary>
public static class Archives
{
    static IReadOnlyList<IArchiveReader>? readers;
    /// <summary>Set by the platform bootstrap; null where there is no such mark.</summary>
    public static IOriginMark? OriginMark { get; set; }

    public static IReadOnlyList<IArchiveReader> Readers => readers ??= Build();

    static IReadOnlyList<IArchiveReader> Build()
    {
        var l = new List<IArchiveReader> { new ManagedArchiveReader() };
        if (SevenZipTool.Find() is { } exe) l.Add(new SevenZipTool(exe));
        return l;
    }

    /// <summary>For tests: use exactly these readers.</summary>
    public static void UseReaders(IReadOnlyList<IArchiveReader> r) => readers = r;

    public static IArchiveReader? ReaderFor(string archive) => Readers.FirstOrDefault(r => r.CanRead(archive));

    /// <summary>A file Explo can look inside: browsable by name, and some reader handles it.</summary>
    public static bool CanBrowse(string path) => ArchiveFormats.IsBrowsable(path) && ReaderFor(path) != null;

    /// <summary>The entry path inside an archive for a full virtual path under it ("a.zip\docs\b.md" → "docs/b.md").</summary>
    public static string Inner(string archive, string fullPath)
    {
        var rel = Path.GetRelativePath(archive, fullPath);
        return rel == "." ? "" : rel.Replace('\\', '/');
    }

    /// <summary>
    /// A safe output path for an entry under <paramref name="root"/>: no rooted names, no "..", no drive or
    /// device names, and nothing that would land outside the root (zip slip).
    /// </summary>
    public static string SafeOutput(string root, string entry)
    {
        var parts = entry.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) throw new InvalidDataException(L.T("An entry has no name."));
        foreach (var p in parts)
            if (p is "." or ".." || p.Contains(':') || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 && OperatingSystem.IsWindows())
                throw new InvalidDataException(L.F("Refusing an unsafe entry name: \"{0}\"", entry));
        var full = Path.GetFullPath(Path.Combine(root, Path.Combine(parts)));
        var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootFull, NameRules.PathComparison)) throw new InvalidDataException(L.F("Refusing an entry outside the destination: \"{0}\"", entry));
        return full;
    }

    /// <summary>Refuses to write through a symbolic link or junction between <paramref name="output"/> and <paramref name="root"/>.</summary>
    public static void EnsureNoLinks(string output, string root)
    {
        var stop = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        for (var cur = Path.GetFullPath(output); !string.IsNullOrEmpty(cur); cur = Path.GetDirectoryName(cur))
        {
            try
            {
                var a = File.GetAttributes(cur);
                if ((a & FileAttributes.ReparsePoint) != 0)
                {
                    FileSystemInfo e = (a & FileAttributes.Directory) != 0 ? new DirectoryInfo(cur) : new FileInfo(cur);
                    if (e.LinkTarget is not null) throw new IOException(L.F("Cannot extract through a symbolic link or junction: {0}", cur));
                }
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            if (NameRules.PathsEqual(Path.TrimEndingDirectorySeparator(cur), stop)) return;
        }
    }
}

/// <summary>Zip (and its relatives), tar, and tar or single files compressed with gzip, read by .NET itself.</summary>
public sealed class ManagedArchiveReader : IArchiveReader
{
    public string Name => L.T("built in");

    enum Kind { None, Zip, Tar, TarGz, Gz }

    static Kind KindOf(string archive)
    {
        var exts = ArchiveFormats.ExtensionsOf(archive).Select(e => e.ToLowerInvariant()).Take(2).ToArray();
        if (exts.Length == 0) return Kind.None;
        return exts[0] switch
        {
            "zip" => Kind.Zip,
            "tar" => Kind.Tar,
            "tgz" or "taz" => Kind.TarGz,
            "gz" => exts.Length > 1 && exts[1] == "tar" ? Kind.TarGz : Kind.Gz,
            _ => Kind.None,
        };
    }

    public bool CanRead(string archive) => KindOf(archive) != Kind.None;

    public IReadOnlyList<ArchiveItem> List(string archive, CancellationToken ct)
    {
        var l = new List<ArchiveItem>();
        switch (KindOf(archive))
        {
            case Kind.Zip:
                using (var z = ZipFile.OpenRead(archive))
                    foreach (var e in z.Entries)
                    {
                        ct.ThrowIfCancellationRequested();
                        bool dir = e.FullName.EndsWith('/') || e.FullName.EndsWith('\\');
                        l.Add(new ArchiveItem(Clean(e.FullName), dir ? 0 : e.Length, dir ? 0 : e.CompressedLength, dir, e.LastWriteTime.LocalDateTime));
                    }
                break;
            case Kind.Tar:
            case Kind.TarGz:
                ForEachTar(archive, ct, e => l.Add(new ArchiveItem(Clean(e.Name), e.EntryType == TarEntryType.Directory ? 0 : e.Length, 0,
                    e.EntryType == TarEntryType.Directory, e.ModificationTime.LocalDateTime)), dataNeeded: false);
                break;
            case Kind.Gz:
                l.Add(new ArchiveItem(Path.GetFileNameWithoutExtension(archive), GzipLength(archive), new FileInfo(archive).Length, false, File.GetLastWriteTime(archive)));
                break;
        }
        return l.Where(i => i.Path.Length > 0).ToList();
    }

    static string Clean(string p) => p.Replace('\\', '/').TrimStart('/').TrimEnd('/');

    /// <summary>A gzip file records its uncompressed size (mod 4 GB) in its last four bytes.</summary>
    static long GzipLength(string path)
    {
        using var f = File.OpenRead(path);
        if (f.Length < 18) return 0;
        f.Seek(-4, SeekOrigin.End);
        Span<byte> b = stackalloc byte[4];
        f.ReadExactly(b);
        return BitConverter.ToUInt32(b);
    }

    static void ForEachTar(string archive, CancellationToken ct, Action<TarEntry> each, bool dataNeeded)
    {
        using var f = File.OpenRead(archive);
        Stream s = KindOf(archive) == Kind.TarGz ? new GZipStream(f, CompressionMode.Decompress) : f;
        using var r = new TarReader(s, leaveOpen: false);
        while (r.GetNextEntry(copyData: false) is { } e)
        {
            ct.ThrowIfCancellationRequested();
            if (e.EntryType is TarEntryType.GlobalExtendedAttributes or TarEntryType.ExtendedAttributes) continue;
            each(e);
        }
    }

    static bool Wanted(string path, IReadOnlyCollection<string>? entries)
    {
        if (entries == null) return true;
        foreach (var w in entries)
            if (path.Equals(w, StringComparison.Ordinal) || path.StartsWith(w + "/", StringComparison.Ordinal)) return true;
        return false;
    }

    public void Extract(string archive, IReadOnlyCollection<string>? entries, string dest, Action<long> progress, CancellationToken ct)
    {
        long done = 0;
        var buf = new byte[1 << 20];
        void Pump(Stream src, string output)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            Archives.EnsureNoLinks(output, dest);
            using var o = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            int n;
            while ((n = src.Read(buf, 0, buf.Length)) > 0) { ct.ThrowIfCancellationRequested(); o.Write(buf, 0, n); done += n; progress(done); }
        }
        switch (KindOf(archive))
        {
            case Kind.Zip:
                using (var z = ZipFile.OpenRead(archive))
                    foreach (var e in z.Entries)
                    {
                        ct.ThrowIfCancellationRequested();
                        var p = Clean(e.FullName);
                        if (p.Length == 0 || !Wanted(p, entries)) continue;
                        var output = Archives.SafeOutput(dest, p);
                        if (e.FullName.EndsWith('/') || e.FullName.EndsWith('\\')) { Directory.CreateDirectory(output); continue; }
                        using (var s = e.Open()) Pump(s, output);
                        File.SetLastWriteTime(output, e.LastWriteTime.LocalDateTime);
                    }
                break;
            case Kind.Tar:
            case Kind.TarGz:
                {
                    using var f = File.OpenRead(archive);
                    Stream s = KindOf(archive) == Kind.TarGz ? new GZipStream(f, CompressionMode.Decompress) : f;
                    using var r = new TarReader(s);
                    while (r.GetNextEntry() is { } e)
                    {
                        ct.ThrowIfCancellationRequested();
                        var p = Clean(e.Name);
                        if (p.Length == 0 || !Wanted(p, entries)) continue;
                        var output = Archives.SafeOutput(dest, p);
                        if (e.EntryType == TarEntryType.Directory) { Directory.CreateDirectory(output); continue; }
                        // Links, devices and the like are not recreated: only regular files and folders.
                        if (e.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile) || e.DataStream == null) continue;
                        Pump(e.DataStream, output);
                        File.SetLastWriteTime(output, e.ModificationTime.LocalDateTime);
                    }
                    break;
                }
            case Kind.Gz:
                {
                    var name = Path.GetFileNameWithoutExtension(archive);
                    if (!Wanted(name, entries)) break;
                    using var f = File.OpenRead(archive);
                    using var g = new GZipStream(f, CompressionMode.Decompress);
                    Pump(g, Archives.SafeOutput(dest, name));
                    break;
                }
        }
    }

    public void Test(string archive, Action<long> progress, CancellationToken ct)
    {
        long done = 0;
        var buf = new byte[1 << 20];
        void Drain(Stream s) { int n; while ((n = s.Read(buf, 0, buf.Length)) > 0) { ct.ThrowIfCancellationRequested(); done += n; progress(done); } }
        switch (KindOf(archive))
        {
            case Kind.Zip:
                // Reading an entry to its end checks its CRC-32 (.NET throws InvalidDataException on a mismatch).
                using (var z = ZipFile.OpenRead(archive))
                    foreach (var e in z.Entries) { if (e.FullName.EndsWith('/')) continue; using var s = e.Open(); Drain(s); }
                break;
            case Kind.Tar:
            case Kind.TarGz:
                {
                    using var f = File.OpenRead(archive);
                    Stream st = KindOf(archive) == Kind.TarGz ? new GZipStream(f, CompressionMode.Decompress) : f;
                    using var r = new TarReader(st);
                    while (r.GetNextEntry() is { } e) if (e.DataStream != null) Drain(e.DataStream);
                    break;
                }
            case Kind.Gz:
                using (var f = File.OpenRead(archive)) using (var g = new GZipStream(f, CompressionMode.Decompress)) Drain(g);
                break;
        }
    }

    /// <summary>Packs files and folders into a new zip (paths relative to their own parent), reporting bytes read.</summary>
    public static void CreateZip(IReadOnlyList<string> sources, string zipPath, Action<long> progress, CancellationToken ct)
    {
        long done = 0;
        var buf = new byte[1 << 20];
        using var fs = new FileStream(zipPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var z = new ZipArchive(fs, ZipArchiveMode.Create);
        void AddFile(string file, string name)
        {
            var e = z.CreateEntry(name, CompressionLevel.Optimal);
            e.LastWriteTime = File.GetLastWriteTime(file);
            using var src = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var dst = e.Open();
            int n;
            while ((n = src.Read(buf, 0, buf.Length)) > 0) { ct.ThrowIfCancellationRequested(); dst.Write(buf, 0, n); done += n; progress(done); }
        }
        foreach (var s in sources)
        {
            ct.ThrowIfCancellationRequested();
            var baseDir = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(s))!;
            string Rel(string p) => Path.GetRelativePath(baseDir, p).Replace('\\', '/');
            if (File.Exists(s)) { AddFile(s, Rel(s)); continue; }
            var stack = new Stack<string>(); stack.Push(s);
            while (stack.Count > 0)
            {
                var d = stack.Pop();
                var list = FsReader.List(d);
                if (list.Count == 0) z.CreateEntry(Rel(d) + "/");
                foreach (var e in list)
                {
                    var p = Path.Combine(d, e.Name);
                    if (e.IsDirectory) { if (!e.IsLink) stack.Push(p); }
                    else AddFile(p, Rel(p));
                }
            }
        }
    }
}

/// <summary>
/// An installed 7-Zip, run as its own process (7-Zip is LGPL; Explo neither ships nor loads it): every format
/// 7-Zip reads, listed with <c>7z l -slt</c>, extracted with <c>7z x</c>, tested with <c>7z t</c>.
/// Password-protected archives are refused instead of waiting for a password on the console.
/// </summary>
public sealed class SevenZipTool : IArchiveReader
{
    readonly string exe;
    public SevenZipTool(string exe) { this.exe = exe; }
    public string Name => "7-Zip";

    public static string? Find()
    {
        var names = OperatingSystem.IsWindows() ? new[] { "7z.exe" } : new[] { "7zz", "7z", "7za" };
        var dirs = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            foreach (var pf in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
                if (!string.IsNullOrEmpty(pf)) dirs.Add(Path.Combine(pf, "7-Zip"));
        }
        dirs.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
        foreach (var d in dirs)
            foreach (var n in names)
            {
                try { var p = Path.Combine(d, n); if (File.Exists(p)) return p; }
                catch (ArgumentException) { }
            }
        return null;
    }

    public bool CanRead(string archive) => ArchiveFormats.IsBrowsable(archive);

    (int code, string output, string error) Run(IEnumerable<string> args, CancellationToken ct, Action<string>? onLine = null)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new IOException(L.T("7-Zip did not start."));
        p.StandardInput.Close();   // never wait on a console prompt
        var err = new StringBuilder();
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (err) err.AppendLine(e.Data); };
        p.BeginErrorReadLine();
        var output = new StringBuilder();
        using var reg = ct.Register(() => { try { p.Kill(true); } catch (InvalidOperationException) { } });
        string? line;
        while ((line = p.StandardOutput.ReadLine()) != null)
        {
            onLine?.Invoke(line);
            if (onLine == null) output.AppendLine(line);
        }
        p.WaitForExit();
        ct.ThrowIfCancellationRequested();
        lock (err) return (p.ExitCode, output.ToString(), err.ToString());
    }

    // -p with a value that is not the password: an encrypted archive then fails instead of asking on the console.
    const string NoPassword = "-p\u0001explo";

    /// <summary>Why 7-Zip failed: its first message line, for the caller's sentence.</summary>
    static string Reason(int code, string error)
    {
        var msg = error.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith("7-Zip", StringComparison.Ordinal)) ?? L.F("exit code {0}", code);
        if (msg.Contains("password", StringComparison.OrdinalIgnoreCase)) msg = L.T("the archive is password-protected, which Explo does not open yet");
        return msg;
    }

    public IReadOnlyList<ArchiveItem> List(string archive, CancellationToken ct)
    {
        var (code, output, error) = Run(new[] { "l", "-slt", "-sccUTF-8", NoPassword, "--", archive }, ct);
        if (code > 1) throw new IOException(L.F("7-Zip could not list the archive: {0}", Reason(code, error)));
        var l = new List<ArchiveItem>();
        // After the "----------" line, each item is a block of "Key = Value" lines separated by blank lines.
        int start = output.IndexOf("\n----------", StringComparison.Ordinal);
        if (start < 0) return l;
        string? path = null; long size = 0, packed = 0; bool folder = false; DateTime? mod = null;
        void Flush()
        {
            if (path != null && path.Length > 0) l.Add(new ArchiveItem(path.Replace('\\', '/').Trim('/'), folder ? 0 : size, packed, folder, mod));
            path = null; size = packed = 0; folder = false; mod = null;
        }
        foreach (var raw in output[(start + 11)..].Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0) { Flush(); continue; }
            int eq = line.IndexOf(" = ", StringComparison.Ordinal);
            if (eq < 0) continue;
            var key = line[..eq]; var val = line[(eq + 3)..];
            switch (key)
            {
                case "Path": Flush(); path = val; break;
                case "Size": long.TryParse(val, out size); break;
                case "Packed Size": long.TryParse(val, out packed); break;
                case "Folder": folder = val == "+"; break;
                case "Attributes": if (val.StartsWith('D')) folder = true; break;
                case "Modified": if (DateTime.TryParse(val, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var d)) mod = d; break;
            }
        }
        Flush();
        return l;
    }

    public void Extract(string archive, IReadOnlyCollection<string>? entries, string dest, Action<long> progress, CancellationToken ct)
    {
        long total = 0;
        var items = List(archive, ct);
        foreach (var i in items) if (entries == null || entries.Any(w => i.Path == w || i.Path.StartsWith(w + "/", StringComparison.Ordinal))) total += i.Size;
        foreach (var i in items) Archives.SafeOutput(dest, i.Path);   // refuse the whole archive if any name is unsafe
        var args = new List<string> { "x", "-y", "-bsp1", "-bso0", "-sccUTF-8", NoPassword, "-o" + dest, "--", archive };
        if (entries != null) args.AddRange(entries.Select(e => e.Replace('/', Path.DirectorySeparatorChar)));
        var (code, _, error) = Run(args, ct, line =>
        {
            // Progress lines look like " 42% 7 - name": report that share of the bytes.
            var t = line.Trim();
            int pct = t.IndexOf('%');
            if (pct > 0 && int.TryParse(t[..pct].Trim(), out var v)) progress(total * v / 100);
        });
        if (code > 1) throw new IOException(L.F("7-Zip could not extract: {0}", Reason(code, error)));
        progress(total);
    }

    public void Test(string archive, Action<long> progress, CancellationToken ct)
    {
        var (code, _, error) = Run(new[] { "t", "-bso0", "-bsp0", NoPassword, "--", archive }, ct);
        if (code != 0) throw new IOException(L.F("7-Zip could not verify the archive: {0}", Reason(code, error)));
    }
}

/// <summary>
/// Entries taken out of archives so other programs (and previews) can open them: kept under the temp folder,
/// one folder per archive version (path, size and time), so a changed archive never serves stale copies.
/// </summary>
public static class ArchiveCache
{
    public static string Root => Path.Combine(Path.GetTempPath(), "Explo", "Archives");
    static readonly Dictionary<string, object> gates = new();

    /// <summary>For a path inside a browsable archive file, the archive and the entry path; null for ordinary paths.</summary>
    public static (string Archive, string Inner)? Split(string path)
    {
        if (NameRules.Exists(path)) return null;
        for (var p = Path.GetDirectoryName(path); !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
        {
            if (Directory.Exists(p)) return null;
            if (!File.Exists(p)) continue;
            if (!ArchiveFormats.IsBrowsable(p)) return null;
            // An archive inside the archive: the entry belongs to the innermost one ("a.zip\b.zip\c.txt").
            var parts = Archives.Inner(p, path).Split('/');
            for (int k = parts.Length - 2; k >= 0; k--)
                if (ArchiveFormats.IsBrowsable(parts[k]))
                    return (Path.Combine(p, Path.Combine(parts[..(k + 1)])), string.Join('/', parts[(k + 1)..]));
            return (p, string.Join('/', parts));
        }
        return null;
    }

    public static bool IsInside(string path) => Split(path) != null;

    /// <summary>
    /// A real path for <paramref name="path"/>: itself on disk, or the entry extracted to the cache when it is inside
    /// an archive (entries in an archive inside an archive included). Null when the entry is larger than
    /// <paramref name="maxBytes"/> or cannot be read.
    /// </summary>
    public static string? Local(string path, CancellationToken ct = default, long maxBytes = long.MaxValue)
    {
        if (Split(path) is not { } s) return path;
        var archive = Local(s.Archive, ct, long.MaxValue) ?? throw new FileNotFoundException(L.T("The archive is no longer there."), s.Archive);
        var reader = Archives.ReaderFor(archive) ?? throw new IOException(L.F("Explo cannot read \"{0}\".", Path.GetFileName(archive)));
        var fi = new FileInfo(archive);
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{fi.FullName.ToLowerInvariant()}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}")))[..20];
        var dir = Path.Combine(Root, key);
        var output = Archives.SafeOutput(dir, s.Inner);
        object gate;
        lock (gates) { if (!gates.TryGetValue(key, out gate!)) gates[key] = gate = new object(); }
        lock (gate)
        {
            if (File.Exists(output) || Directory.Exists(output)) return output;
            if (maxBytes != long.MaxValue)
            {
                long size = reader.List(archive, ct).Where(i => i.Path == s.Inner || i.Path.StartsWith(s.Inner + "/", StringComparison.Ordinal)).Sum(i => i.Size);
                if (size > maxBytes) return null;
            }
            // Extracted beside, then moved in whole: a cancelled extraction never looks finished.
            var staging = Path.Combine(dir, $".part-{Guid.NewGuid():N}");
            Directory.CreateDirectory(staging);
            try
            {
                reader.Extract(archive, new[] { s.Inner }, staging, _ => { }, ct);
                var got = Archives.SafeOutput(staging, s.Inner);
                if (!File.Exists(got) && !Directory.Exists(got)) throw new FileNotFoundException(L.T("The archive has no such entry."), s.Inner);
                if (Archives.OriginMark is { } mark && File.Exists(got)) mark.Propagate(archive, got);
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                if (Directory.Exists(got)) Directory.Move(got, output); else File.Move(got, output);
            }
            finally { try { Directory.Delete(staging, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            return output;
        }
    }

    /// <summary>Removes cached extractions older than <paramref name="age"/> (files still open are left).</summary>
    public static void Clean(TimeSpan age)
    {
        if (!Directory.Exists(Root)) return;
        foreach (var d in Directory.EnumerateDirectories(Root))
        {
            try { if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(d) > age) Directory.Delete(d, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
