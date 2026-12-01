// Explo, MIT License. See LICENSE.
// Derived from UltraExplorer (https://github.com/So2K/UltraExplorer),
//   src/UltraExplorer/Services/Archives/ArchiveZoneHelper.cs (Capture, Apply, SupportsNamedStreams, Zone).
//   Copyright (c) 2026 UltraExplorer contributors, MIT License.

using System.Runtime.InteropServices;
using System.Text;
using Explo.FileSystem;

namespace Explo.Platform.Windows;

/// <summary>
/// Windows marks a downloaded file with a "Zone.Identifier" stream ("Mark of the Web"). The mark belongs to the
/// archive, not to its entries, so each extracted file gets a byte-for-byte copy; a stricter mark already on a
/// file is kept. Volumes without named streams (FAT32, exFAT) cannot carry it, as with Windows' own copy.
/// </summary>
public sealed class ZoneOriginMark : IOriginMark
{
    const string StreamSuffix = ":Zone.Identifier";
    const int MaximumBytes = 32 * 1024;
    string? lastArchive;
    byte[]? lastBytes;

    public void Propagate(string archive, string extractedFile)
    {
        byte[]? bytes;
        lock (this)
        {
            if (lastArchive != archive) { lastBytes = Capture(archive); lastArchive = archive; }
            bytes = lastBytes;
        }
        if (bytes != null) Apply(bytes, extractedFile);
    }

    /// <summary>Only an absent stream means unmarked; other read failures are not quietly downgraded.</summary>
    internal static byte[]? Capture(string path)
    {
        try
        {
            using var stream = new FileStream(path + StreamSuffix, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length == 0) return null;
            if (stream.Length > MaximumBytes) throw new InvalidDataException("The archive's origin mark is too large to copy safely.");
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            return bytes;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 50 or 87 or 123) { return null; }   // no named streams here
    }

    static void Apply(byte[] bytes, string output)
    {
        if ((File.GetAttributes(output) & FileAttributes.Directory) != 0) return;
        if (!SupportsNamedStreams(output)) return;
        if (Capture(output) is { } existing && Zone(existing) is { } prior && Zone(bytes) is { } source && prior > source) return;
        var written = File.GetLastWriteTimeUtc(output);
        using (var stream = new FileStream(output + StreamSuffix, FileMode.Create, FileAccess.Write, FileShare.Read))
            stream.Write(bytes);
        try { File.SetLastWriteTimeUtc(output, written); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    const uint FileNamedStreams = 0x00040000;

    /// <summary>Whether the volume holding a path keeps named streams; true when it cannot be told.</summary>
    static bool SupportsNamedStreams(string path)
    {
        var volume = new char[1024];
        if (!GetVolumePathNameW(Path.GetFullPath(path), volume, (uint)volume.Length)) return true;
        var root = new string(volume, 0, Array.IndexOf(volume, '\0'));
        return !GetVolumeInformationW(root, null, 0, out _, out _, out var flags, null, 0) || (flags & FileNamedStreams) != 0;
    }

    internal static int? Zone(byte[] bytes)
    {
        var text = bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xfe }) ? Encoding.Unicode.GetString(bytes)
            : bytes.AsSpan().StartsWith(new byte[] { 0xfe, 0xff }) ? Encoding.BigEndianUnicode.GetString(bytes)
            : Encoding.UTF8.GetString(bytes);
        foreach (var line in text.Split('\n'))
        {
            var value = line.Trim();
            if (value.StartsWith("ZoneId=", StringComparison.OrdinalIgnoreCase) && int.TryParse(value.AsSpan(7), out var zone) && zone is >= 0 and <= 4) return zone;
        }
        return null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetVolumePathNameW(string fileName, [Out] char[] volumePathName, uint bufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetVolumeInformationW(string rootPathName, char[]? volumeName, uint volumeNameSize,
        out uint serialNumber, out uint maximumComponentLength, out uint fileSystemFlags, char[]? fileSystemName, uint fileSystemNameSize);
}
