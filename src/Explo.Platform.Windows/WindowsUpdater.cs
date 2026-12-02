// Explo, MIT License. See LICENSE.
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Explo.Core;

namespace Explo.Platform.Windows;

/// <summary>
/// Updates a Windows copy of Explo in place:
/// - installed by the setup (an Explo.installed manifest beside Explo.exe): the new setup runs silently into the
///   same folder, replaces the files (the running ones are renamed aside) and starts the new Explo;
/// - portable (an Explo.portable marker): the new portable zip is unpacked over this folder, leaving the Data
///   folder alone, and the new Explo is started.
/// A development build (neither) can't update itself.
/// </summary>
public sealed class WindowsUpdater : IUpdateInstaller
{
    readonly string dir;

    public WindowsUpdater(string? dir = null) => this.dir = Path.GetFullPath(dir ?? AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar);

    bool Installed => File.Exists(Path.Combine(dir, Installation.Manifest));
    bool Portable => File.Exists(Path.Combine(dir, "Explo.portable"));

    public string? AssetFor(string version)
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64) return null;
        return Installed ? $"Explo-{version}-win-x64-setup.exe" : Portable ? $"Explo-{version}-win-x64-portable.zip" : null;
    }

    public bool Apply(string file, string version, bool start = true)
    {
        if (Installed)
        {
            // Silent setup into this folder; it keeps the shortcuts and the "Installed apps" entry and starts Explo.
            var psi = new ProcessStartInfo(file) { UseShellExecute = false };
            psi.ArgumentList.Add("/S");
            psi.ArgumentList.Add("/D=" + dir);
            if (!start) psi.ArgumentList.Add("/norun");
            Process.Start(psi);
            return true;
        }
        if (Portable)
        {
            using (var s = File.OpenRead(file)) UnpackPortable(dir, s);
            if (start) Process.Start(new ProcessStartInfo(Path.Combine(dir, "Explo.exe")) { UseShellExecute = false, WorkingDirectory = dir });
            return true;
        }
        return false;
    }

    /// <summary>
    /// Unpacks a portable zip ("Explo-x-win-x64-portable/..." inside) over <paramref name="dir"/>. Files in use are
    /// renamed to *.old (removed at the next start); the Data folder and anything else not in the zip stay.
    /// </summary>
    public static int UnpackPortable(string dir, Stream zipStream)
    {
        dir = Path.GetFullPath(dir);
        string root = dir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using var zip = new ZipArchive(zipStream, ZipArchiveMode.Read);
        // Archives made by Windows PowerShell 5.1 (Explo 0.2.1 and earlier) separate folders with ''.
        static string Name(ZipArchiveEntry e) => e.FullName.Replace('\\', '/');
        // The archive holds one top folder; strip it.
        var tops = zip.Entries.Select(e => Name(e).Split('/')[0]).Distinct().ToList();
        string? top = tops.Count == 1 ? tops[0] : null;
        if (top == null || !zip.Entries.Any(e => Name(e) == top + "/Explo.exe"))
            throw new InvalidDataException("This is not a portable Explo archive.");
        int n = 0;
        foreach (var e in zip.Entries)
        {
            string name = Name(e);
            if (name.EndsWith('/')) continue;
            string rel = name[(top.Length + 1)..];
            if (rel.StartsWith("Data/", StringComparison.OrdinalIgnoreCase)) continue;
            string target = Path.GetFullPath(Path.Combine(dir, rel));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The archive names a file outside the folder: " + name);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (File.Exists(target))
            {
                try { File.Delete(target); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { File.Move(target, target + ".old", true); }
            }
            e.ExtractToFile(target, overwrite: false);
            n++;
        }
        return n;
    }

    /// <summary>Removes the *.old files an update left beside Explo (they were in use then). Best effort.</summary>
    public static void CleanUp(string? dir = null)
    {
        dir ??= AppContext.BaseDirectory;
        if (!File.Exists(Path.Combine(dir, Installation.Manifest)) && !File.Exists(Path.Combine(dir, "Explo.portable"))) return;
        try
        {
            foreach (var old in Directory.EnumerateFiles(dir, "*.old", SearchOption.AllDirectories))
                try { File.Delete(old); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
