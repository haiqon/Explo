// Explo, MIT License. See LICENSE.
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace Explo.Core;

/// <summary>A release newer than this copy, and the file of it that updates this copy (null: none fits).</summary>
public sealed record UpdateRelease(string Version, string PageUrl, string? AssetName, string? AssetUrl, long AssetSize, string? SumsUrl)
{
    /// <summary>This copy can install it itself; otherwise Explo can only point to the release page.</summary>
    public bool CanInstall => AssetUrl != null && SumsUrl != null;
}

/// <summary>
/// How this copy of Explo replaces itself with a downloaded release, registered by the platform layer
/// (<see cref="PlatformServices"/>). Without one, Explo tells about a new version and links to its page.
/// </summary>
public interface IUpdateInstaller
{
    /// <summary>The release file that updates this copy, e.g. "Explo-0.3.0-alpha-win-x64-setup.exe"; null when it can't update itself.</summary>
    string? AssetFor(string version);

    /// <summary>
    /// Starts installing a downloaded, verified file. True when Explo should now quit: the new version starts by
    /// itself, unless <paramref name="start"/> is false.
    /// </summary>
    bool Apply(string file, string version, bool start = true);
}

/// <summary>
/// Updates from Explo's GitHub releases: the latest release is read from the GitHub API, compared with this
/// version, and its file for this copy is downloaded and checked against the release's SHA256SUMS.txt.
/// Nothing about the user is sent; the request carries only "Explo/version" as its user agent.
/// </summary>
public static class Updates
{
    const string GitHub = "https://github.com/";

    /// <summary>"owner/name" of Explo's repository, from <see cref="AppInfo.RepositoryUrl"/>.</summary>
    public static string? Repo => AppInfo.RepositoryUrl is { } u && u.StartsWith(GitHub, StringComparison.OrdinalIgnoreCase) ? u[GitHub.Length..].Trim('/') : null;

    static readonly HttpClient http = CreateClient();

    static HttpClient CreateClient()
    {
        var h = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 }) { Timeout = Timeout.InfiniteTimeSpan };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Explo/" + AppInfo.Version.Split('-')[0]);
        return h;
    }

    // ---------- versions ----------

    /// <summary>
    /// Semantic version order: 0.2.1 &gt; 0.2.1-alpha &gt; 0.2.0; pre-release parts compare numerically when both are
    /// numbers, else as text. A leading "v" and build metadata ("+...") are ignored.
    /// </summary>
    public static int Compare(string a, string b)
    {
        static (int[] core, string[] pre) Split(string v)
        {
            v = v.Trim().TrimStart('v', 'V');
            int plus = v.IndexOf('+'); if (plus >= 0) v = v[..plus];
            int dash = v.IndexOf('-');
            string core = dash >= 0 ? v[..dash] : v, pre = dash >= 0 ? v[(dash + 1)..] : "";
            var nums = core.Split('.').Select(p => int.TryParse(p, out int n) ? n : 0).ToList();
            while (nums.Count < 3) nums.Add(0);
            return (nums.ToArray(), pre.Length == 0 ? Array.Empty<string>() : pre.Split('.'));
        }
        var (ca, pa) = Split(a); var (cb, pb) = Split(b);
        for (int i = 0; i < Math.Max(ca.Length, cb.Length); i++)
        {
            int x = i < ca.Length ? ca[i] : 0, y = i < cb.Length ? cb[i] : 0;
            if (x != y) return x.CompareTo(y);
        }
        if (pa.Length == 0 || pb.Length == 0) return pb.Length.CompareTo(pa.Length);   // a release beats its pre-releases
        for (int i = 0; i < Math.Min(pa.Length, pb.Length); i++)
        {
            bool na = int.TryParse(pa[i], out int x), nb = int.TryParse(pb[i], out int y);
            int c = na && nb ? x.CompareTo(y) : na ? -1 : nb ? 1 : string.CompareOrdinal(pa[i], pb[i]);
            if (c != 0) return Math.Sign(c);
        }
        return pa.Length.CompareTo(pb.Length);
    }

    // ---------- checking ----------

    /// <summary>
    /// The release a GitHub "latest release" answer describes, when it is newer than <paramref name="current"/>;
    /// null when it isn't (or is a draft or pre-release). Only files under this repository's release downloads count.
    /// </summary>
    public static UpdateRelease? Parse(string json, string current, IUpdateInstaller? installer)
    {
        using var d = JsonDocument.Parse(json);
        var r = d.RootElement;
        if (Bool(r, "draft") || Bool(r, "prerelease")) return null;
        string tag = Str(r, "tag_name") ?? "";
        string version = tag.TrimStart('v', 'V');
        if (version.Length == 0 || Compare(version, current) <= 0) return null;
        string page = Str(r, "html_url") ?? (Repo is { } rp ? $"{GitHub}{rp}/releases" : "");
        string? want = installer?.AssetFor(version);
        string? assetUrl = null, sumsUrl = null; long size = 0;
        string prefix = Repo is { } repo ? $"{GitHub}{repo}/releases/download/" : "\0";
        if (r.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            foreach (var a in assets.EnumerateArray())
            {
                string? name = Str(a, "name"), url = Str(a, "browser_download_url");
                if (name == null || url == null || !url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (want != null && name == want) { assetUrl = url; size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out long n) ? n : 0; }
                else if (name == "SHA256SUMS.txt") sumsUrl = url;
            }
        return new UpdateRelease(version, page, assetUrl != null ? want : null, assetUrl, size, sumsUrl);

        static bool Bool(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
        static string? Str(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }

    /// <summary>Asks GitHub for the latest release. Null when there is none newer (or the repository has no releases).</summary>
    public static async Task<UpdateRelease?> CheckAsync(IUpdateInstaller? installer, CancellationToken ct = default)
    {
        if (Repo is not { } repo) return null;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repo}/releases/latest");
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var res = await http.SendAsync(req, cts.Token).ConfigureAwait(false);
        if (res.StatusCode == HttpStatusCode.NotFound) return null;
        res.EnsureSuccessStatusCode();
        return Parse(await res.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false), AppInfo.Version, installer);
    }

    // ---------- downloading ----------

    /// <summary>The SHA-256 a SHA256SUMS.txt lists for <paramref name="name"/> ("hash  name" or "hash *name" lines).</summary>
    public static string? ExpectedHash(string sums, string name)
    {
        foreach (var raw in sums.Split('\n'))
        {
            var line = raw.Trim();
            int sp = line.IndexOf(' ');
            if (sp != 64) continue;
            string file = line[sp..].Trim().TrimStart('*');
            if (file == name) return line[..64].ToLowerInvariant();
        }
        return null;
    }

    /// <summary>Hex SHA-256 of a file.</summary>
    public static string HashOf(string file)
    {
        using var s = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(s));
    }

    /// <summary>
    /// Downloads the release's file for this copy into <paramref name="dir"/> and checks it against SHA256SUMS.txt.
    /// Returns the file; throws when it can't be fetched or doesn't match (a mismatching file is deleted).
    /// </summary>
    public static async Task<string> DownloadAsync(UpdateRelease r, string dir, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (!r.CanInstall) throw new InvalidOperationException("This release has no file for this copy of Explo.");
        string sums = await http.GetStringAsync(r.SumsUrl, ct).ConfigureAwait(false);
        string want = ExpectedHash(sums, r.AssetName!) ?? throw new InvalidDataException($"{r.AssetName} is not listed in SHA256SUMS.txt.");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, r.AssetName!), part = file + ".part";
        using (var res = await http.GetAsync(r.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            res.EnsureSuccessStatusCode();
            long total = res.Content.Headers.ContentLength ?? r.AssetSize;
            await using var src = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var dst = File.Create(part);
            var buf = new byte[1 << 16];
            long got = 0; int n;
            while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                got += n;
                if (total > 0) progress?.Report(Math.Min(1, (double)got / total));
            }
        }
        if (HashOf(part) != want)
        {
            File.Delete(part);
            throw new InvalidDataException($"{r.AssetName} does not match its checksum; it was not installed.");
        }
        File.Move(part, file, true);
        return file;
    }
}
