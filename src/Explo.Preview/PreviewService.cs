// Explo, MIT License. See LICENSE.
using SkiaSharp;

namespace Explo.Preview;

/// <summary>A preview of one file: an image, text, or nothing.</summary>
public sealed class PreviewResult : IDisposable
{
    public SKImage? Image { get; init; }
    public string? Text { get; init; }
    public string Kind { get; init; } = "none";
    public void Dispose() => Image?.Dispose();
}

public interface IPreviewProvider
{
    bool CanPreview(string path);
    PreviewResult Load(string path, int maxSide, CancellationToken ct);
}

/// <summary>Cross-platform providers: images through Skia, text files as their first lines.</summary>
public sealed class PreviewService
{
    readonly List<IPreviewProvider> providers = new() { new ImagePreview(), new TextPreview() };

    /// <summary>Platform backends (PDF, video, 3D, archives) add providers here; they are tried first.</summary>
    public void Add(IPreviewProvider p) => providers.Insert(0, p);

    public PreviewResult? Load(string path, int maxSide = 512, CancellationToken ct = default)
    {
        foreach (var p in providers)
            if (p.CanPreview(path))
                try { return p.Load(path, maxSide, ct); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
        return null;
    }
}

sealed class ImagePreview : IPreviewProvider
{
    static readonly HashSet<string> Exts = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".ico" };
    public bool CanPreview(string path) => Exts.Contains(Path.GetExtension(path));

    public PreviewResult Load(string path, int maxSide, CancellationToken ct)
    {
        using var codec = SKCodec.Create(path) ?? throw new InvalidDataException("Unsupported image");
        var info = codec.Info;
        float s = Math.Min(1f, maxSide / (float)Math.Max(info.Width, info.Height));
        var size = codec.GetScaledDimensions(s);
        using var bmp = SKBitmap.Decode(codec, new SKImageInfo(Math.Max(1, size.Width), Math.Max(1, size.Height)))
                        ?? SKBitmap.Decode(path) ?? throw new InvalidDataException("Decode failed");
        return new PreviewResult { Image = SKImage.FromBitmap(bmp), Kind = "image" };
    }
}

sealed class TextPreview : IPreviewProvider
{
    static readonly HashSet<string> Exts = new(StringComparer.OrdinalIgnoreCase)
    { ".txt", ".md", ".cs", ".cpp", ".h", ".c", ".json", ".xml", ".yml", ".yaml", ".toml", ".ini", ".log", ".py", ".js", ".ts", ".css", ".html", ".csproj", ".sln", ".ps1", ".sh", ".bat" };
    public bool CanPreview(string path) => Exts.Contains(Path.GetExtension(path));

    public PreviewResult Load(string path, int maxSide, CancellationToken ct)
    {
        using var r = new StreamReader(path, detectEncodingFromByteOrderMarks: true);
        var buf = new char[8192];
        int n = r.ReadBlock(buf, 0, buf.Length);
        return new PreviewResult { Text = new string(buf, 0, n), Kind = "text" };
    }
}
