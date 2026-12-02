// Explo, MIT License. See LICENSE.
// Which formats get which preview, and the "show the real header of anything else" fallback, follow
//   UltraExplorer (https://github.com/So2K/UltraExplorer), src/UltraExplorer/Services/UniversalThumbnail.cs
//   (DocumentExtensions, ReadFallback). Copyright (c) 2026 UltraExplorer contributors, MIT License.

using System.IO.Compression;
using System.Text;
using Explo.Core;
using Explo.FileSystem;
using SkiaSharp;

namespace Explo.Preview;

/// <summary>One entry of an archive listing.</summary>
public readonly record struct ArchiveEntry(string Name, long Size, long Packed, bool IsFolder);

/// <summary>A preview of one file: an image, text, an archive listing or raw bytes, with facts about it.</summary>
public sealed class PreviewResult : IDisposable
{
    public SKImage? Image { get; init; }
    public string? Text { get; init; }
    public IReadOnlyList<ArchiveEntry>? Entries { get; init; }
    public byte[]? Bytes { get; init; }
    /// <summary>"image", "text", "archive", "hex" or "none".</summary>
    public string Kind { get; init; } = "none";
    /// <summary>Facts shown under the preview: dimensions, lines, encoding, entries, where the picture came from.</summary>
    public IReadOnlyList<(string Key, string Value)> Details { get; init; } = Array.Empty<(string, string)>();
    /// <summary>Only the beginning of the file is shown.</summary>
    public bool Truncated { get; init; }
    /// <summary>A <see cref="Details"/> key in the interface language. Keys stay English (tests match them); this
    /// lists every key as a literal, so the catalogs have them for <c>L.T(key)</c> where the details are drawn.</summary>
    public static string Label(string key) => key switch
    {
        "Dimensions" => L.T("Dimensions"),
        "Format" => L.T("Format"),
        "Frames" => L.T("Frames"),
        "Lines" => L.T("Lines"),
        "Lines shown" => L.T("Lines shown"),
        "Encoding" => L.T("Encoding"),
        "Entries" => L.T("Entries"),
        "Unpacked" => L.T("Unpacked"),
        "Ratio" => L.T("Ratio"),
        "Read by" => L.T("Read by"),
        "Signature" => L.T("Signature"),
        "Picture" => L.T("Picture"),
        "Size" => L.T("Size"),
        _ => L.T(key),
    };
    public void Dispose() => Image?.Dispose();
}

public interface IPreviewProvider
{
    bool CanPreview(string path);
    /// <param name="maxSide">Largest image side wanted; Quick Look asks for more than the info panel.</param>
    /// <param name="full">Quick Look: as much of the file as is useful, not a glance.</param>
    PreviewResult? Load(string path, int maxSide, bool full, CancellationToken ct);
}

/// <summary>
/// Previews for every file: images through Skia, text and code, zip-family archives as a listing, platform
/// backends (thumbnail handlers for PDF, video, documents) where registered, and the file's own bytes for
/// anything else.
/// </summary>
public sealed class PreviewService
{
    readonly List<IPreviewProvider> providers = new();

    public PreviewService(IEnumerable<IPreviewProvider>? platform = null)
    {
        providers.Add(new ImagePreview());
        providers.Add(new TextPreview());
        providers.Add(new ZipPreview());
        providers.Add(new ArchiveListPreview());
        foreach (var p in platform ?? PlatformServices.Get<IPreviewProvider[]>() ?? Array.Empty<IPreviewProvider>()) providers.Add(p);
        providers.Add(new HexPreview());
    }

    public PreviewResult? Load(string path, int maxSide = 512, CancellationToken ct = default, bool full = false)
    {
        foreach (var p in providers)
        {
            ct.ThrowIfCancellationRequested();
            if (!p.CanPreview(path)) continue;
            try
            {
                var r = p.Load(path, maxSide, full, ct);
                if (r != null) return r;   // a provider that can't handle this file passes it on
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
            {
                if (p is HexPreview) return null;
            }
        }
        return null;
    }

    public static bool IsText(string path) => TextPreview.Exts.Contains(Path.GetExtension(path));
}

sealed class ImagePreview : IPreviewProvider
{
    static readonly HashSet<string> Exts = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".ico", ".wbmp", ".heic", ".heif", ".avif", ".dng" };
    public bool CanPreview(string path) => Exts.Contains(Path.GetExtension(path));

    public PreviewResult? Load(string path, int maxSide, bool full, CancellationToken ct)
    {
        using var codec = SKCodec.Create(path);
        if (codec == null) return null;          // a format this Skia build can't decode: let the platform try
        var info = codec.Info;
        float s = Math.Min(1f, maxSide / (float)Math.Max(info.Width, info.Height));
        var size = codec.GetScaledDimensions(s);
        using var bmp = SKBitmap.Decode(codec, new SKImageInfo(Math.Max(1, size.Width), Math.Max(1, size.Height)))
                        ?? SKBitmap.Decode(path) ?? throw new InvalidDataException("Decode failed");
        var details = new List<(string, string)> { ("Dimensions", $"{info.Width:N0} × {info.Height:N0}"), ("Format", codec.EncodedFormat.ToString().ToUpperInvariant()) };
        if (codec.FrameCount > 1) details.Add(("Frames", codec.FrameCount.ToString("N0")));
        return new PreviewResult { Image = SKImage.FromBitmap(bmp), Kind = "image", Details = details };
    }
}

sealed class TextPreview : IPreviewProvider
{
    internal static readonly HashSet<string> Exts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".text", ".md", ".markdown", ".rst", ".log", ".nfo", ".csv", ".tsv", ".json", ".jsonl", ".jsonc", ".xml",
        ".yaml", ".yml", ".toml", ".ini", ".cfg", ".conf", ".config", ".properties", ".env", ".gitignore", ".gitattributes",
        ".editorconfig", ".cs", ".csx", ".csproj", ".props", ".targets", ".vb", ".fs", ".fsx", ".sln", ".slnx", ".xaml",
        ".resx", ".c", ".h", ".cpp", ".hpp", ".cc", ".cxx", ".hxx", ".m", ".mm", ".swift", ".js", ".jsx", ".mjs", ".ts",
        ".tsx", ".vue", ".svelte", ".html", ".htm", ".css", ".scss", ".less", ".py", ".pyi", ".rb", ".rs", ".go", ".java",
        ".kt", ".kts", ".php", ".lua", ".dart", ".ps1", ".psm1", ".psd1", ".bat", ".cmd", ".sh", ".bash", ".zsh", ".fish",
        ".sql", ".graphql", ".proto", ".hlsl", ".glsl", ".shader", ".tex", ".bib", ".diff", ".patch", ".reg", ".manifest",
        ".svg", ".cmake", ".gradle", ".dockerfile", ".srt", ".vtt", ".license",
    };
    public bool CanPreview(string path) => Exts.Contains(Path.GetExtension(path))
        || Path.GetFileName(path) is "Makefile" or "Dockerfile" or "LICENSE" or "README" or "CMakeLists.txt";

    public PreviewResult? Load(string path, int maxSide, bool full, CancellationToken ct)
    {
        int limit = full ? 1 << 20 : 8192;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var buf = new char[limit];
        int n = r.ReadBlock(buf, 0, buf.Length);
        var text = new string(buf, 0, n);
        if (text.IndexOf('\0') >= 0) return null;   // binary after all: the hex view shows it better
        bool cut = fs.Length > fs.Position || !r.EndOfStream;
        int lines = 1; foreach (char c in text) if (c == '\n') lines++;
        var details = new List<(string, string)> { (cut ? "Lines shown" : "Lines", lines.ToString("N0")), ("Encoding", r.CurrentEncoding.WebName.ToUpperInvariant()) };
        return new PreviewResult { Text = text, Kind = "text", Truncated = cut, Details = details };
    }
}

/// <summary>Zip and the formats built on it (Office documents, jar, nupkg, apk, epub…), listed from the central directory.</summary>
sealed class ZipPreview : IPreviewProvider
{
    static readonly HashSet<string> Exts = new(StringComparer.OrdinalIgnoreCase)
    { ".zip", ".jar", ".war", ".nupkg", ".snupkg", ".apk", ".aab", ".epub", ".vsix", ".xpi", ".appx", ".msix", ".whl", ".ipa" };
    public bool CanPreview(string path) => Exts.Contains(Path.GetExtension(path));

    public PreviewResult? Load(string path, int maxSide, bool full, CancellationToken ct)
    {
        using var z = ZipFile.OpenRead(path);
        int limit = full ? 20_000 : 200;
        var list = new List<ArchiveEntry>(Math.Min(limit, z.Entries.Count));
        long size = 0, packed = 0;
        foreach (var e in z.Entries)
        {
            size += e.Length; packed += e.CompressedLength;
            if (list.Count < limit) list.Add(new ArchiveEntry(e.FullName, e.Length, e.CompressedLength, e.FullName.EndsWith('/')));
        }
        var details = new List<(string, string)>
        {
            ("Entries", z.Entries.Count.ToString("N0")),
            ("Unpacked", Bytes(size)),
            ("Ratio", size > 0 ? $"{100.0 * packed / size:0}%" : "—"),
        };
        return new PreviewResult { Entries = list, Kind = "archive", Truncated = z.Entries.Count > limit, Details = details };
    }

    internal static string Bytes(long b) => b < 1024 ? L.F("{0} B", b) : b < 1 << 20 ? L.F("{0:0.#} KB", b / 1024.0) : b < 1L << 30 ? L.F("{0:0.#} MB", b / 1048576.0) : L.F("{0:0.##} GB", b / 1073741824.0);
}

/// <summary>Every other archive Explo can open (7z, rar, tar, iso…), listed through its archive reader.</summary>
sealed class ArchiveListPreview : IPreviewProvider
{
    public bool CanPreview(string path) => ArchiveFormats.IsBrowsable(path) && Archives.ReaderFor(path) != null;

    public PreviewResult? Load(string path, int maxSide, bool full, CancellationToken ct)
    {
        var reader = Archives.ReaderFor(path);
        if (reader == null) return null;
        var items = reader.List(path, ct);
        int limit = full ? 20_000 : 200;
        long size = 0, packed = 0;
        foreach (var i in items) { size += i.Size; packed += i.Packed; }
        // A solid archive packs files together: per-file packed sizes are unknown there ("—").
        bool solid = items.Any(i => !i.IsFolder && i.Size > 0 && i.Packed == 0);
        var list = items.Take(limit).Select(i => new ArchiveEntry(i.IsFolder ? i.Path + "/" : i.Path, i.Size, solid ? -1 : i.Packed, i.IsFolder)).ToList();
        var details = new List<(string, string)> { ("Entries", items.Count.ToString("N0")), ("Unpacked", ZipPreview.Bytes(size)) };
        if (packed > 0 && size > 0) details.Add(("Ratio", $"{100.0 * packed / size:0}%"));
        details.Add(("Read by", reader.Name));
        return new PreviewResult { Entries = list, Kind = "archive", Truncated = items.Count > limit, Details = details };
    }
}

/// <summary>Anything else: the file's first bytes, which at least show what it really is.</summary>
sealed class HexPreview : IPreviewProvider
{
    public bool CanPreview(string path) => true;

    public PreviewResult? Load(string path, int maxSide, bool full, CancellationToken ct)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buf = new byte[(int)Math.Min(fs.Length, full ? 64 * 1024 : 512)];
        int n = fs.ReadAtLeast(buf, buf.Length, throwOnEndOfStream: false);
        if (n < buf.Length) Array.Resize(ref buf, n);
        var details = new List<(string, string)> { ("Signature", Signature(buf)) };
        return new PreviewResult { Bytes = buf, Kind = "hex", Truncated = fs.Length > n, Details = details };
    }

    /// <summary>What the first bytes say the file is, for a handful of common signatures.</summary>
    internal static string Signature(byte[] b)
    {
        bool Starts(params byte[] s) => b.Length >= s.Length && b.AsSpan(0, s.Length).SequenceEqual(s);
        if (Starts(0x4D, 0x5A)) return L.T("Windows executable (MZ)");
        if (Starts(0x7F, 0x45, 0x4C, 0x46)) return L.T("ELF executable");
        if (Starts(0x25, 0x50, 0x44, 0x46)) return L.T("PDF document");
        if (Starts(0x50, 0x4B, 0x03, 0x04)) return L.T("Zip container");
        if (Starts(0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C)) return L.T("7-Zip archive");
        if (Starts(0x52, 0x61, 0x72, 0x21)) return L.T("RAR archive");
        if (Starts(0x1F, 0x8B)) return L.T("gzip stream");
        if (Starts(0x89, 0x50, 0x4E, 0x47)) return L.T("PNG image");
        if (Starts(0xFF, 0xD8, 0xFF)) return L.T("JPEG image");
        if (Starts(0x49, 0x44, 0x33) || Starts(0xFF, 0xFB)) return L.T("MP3 audio");
        if (Starts(0x4F, 0x67, 0x67, 0x53)) return L.T("Ogg stream");
        if (Starts(0x66, 0x4C, 0x61, 0x43)) return L.T("FLAC audio");
        if (Starts(0x1A, 0x45, 0xDF, 0xA3)) return "Matroska / WebM";
        if (b.Length >= 8 && b[4] == 0x66 && b[5] == 0x74 && b[6] == 0x79 && b[7] == 0x70) return "MP4 / QuickTime";
        if (Starts(0x52, 0x49, 0x46, 0x46)) return "RIFF (WAV, AVI, WebP)";
        if (Starts(0xD0, 0xCF, 0x11, 0xE0)) return L.T("OLE compound file (old Office)");
        if (Starts(0x53, 0x51, 0x4C, 0x69, 0x74, 0x65)) return L.T("SQLite database");
        if (b.Length == 0) return L.T("empty file");
        return L.T("unknown");
    }
}
