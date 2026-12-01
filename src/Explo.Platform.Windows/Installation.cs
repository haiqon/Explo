// Explo, MIT License. See LICENSE.
// Derived from Chop (https://github.com/whostea/chop),
//   setup/Setup.cs (Install, Shortcut) and Cfg.cs (Updater.Uninstall)
//   Copyright (c) 2026 whostea, MIT License.
// Changed for Explo: the payload is a folder (zip) instead of one exe, the installed files are listed in a
// manifest, and uninstalling removes only those files, shortcuts that point into the folder, and the
// uninstall entry that names the folder. Files the user put there and the user's state stay.
using System.Diagnostics;
using System.IO.Compression;
using Microsoft.Win32;

namespace Explo.Platform.Windows;

public sealed record InstallOptions(bool StartMenu = true, bool Desktop = true, bool Register = true);

/// <summary>Per-user installation (no administrator rights) into %LOCALAPPDATA%\Programs\Explo.</summary>
public static class Installation
{
    /// <summary>The manifest the installer writes: "Explo version" on the first line, then each installed file.</summary>
    public const string Manifest = "Explo.installed";
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Explo";
    const string Exe = "Explo.exe", Link = "Explo.lnk";

    public static string DefaultDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Explo");
    static string StartMenuLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Link);
    static string DesktopLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Link);

    /// <summary>The files a previous install recorded, relative to <paramref name="dir"/>; empty when there is none.</summary>
    public static List<string> InstalledFiles(string dir)
    {
        var m = Path.Combine(dir, Manifest);
        if (!File.Exists(m)) return new();
        return File.ReadAllLines(m).Skip(1).Where(l => l.Length > 0).ToList();
    }

    /// <summary>Extracts the payload into <paramref name="dir"/>, replaces an earlier install there, and records what it wrote.</summary>
    public static void Install(string dir, Stream payloadZip, string version, InstallOptions o)
    {
        dir = Path.GetFullPath(dir);
        Directory.CreateDirectory(dir);
        string root = dir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var old in Directory.EnumerateFiles(dir, "*.old", SearchOption.AllDirectories))
            try { File.Delete(old); } catch (IOException) { } catch (UnauthorizedAccessException) { }

        var before = InstalledFiles(dir);
        var written = new List<string>();
        using (var zip = new ZipArchive(payloadZip, ZipArchiveMode.Read, leaveOpen: true))
        {
            foreach (var e in zip.Entries)
            {
                if (e.FullName.EndsWith('/')) continue;                       // folder entry
                string target = Path.GetFullPath(Path.Combine(dir, e.FullName));
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The payload names a file outside the install folder: " + e.FullName);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                MakeRoom(target);
                e.ExtractToFile(target, overwrite: false);
                written.Add(Path.GetRelativePath(dir, target));
            }
        }
        // Files the earlier version installed and this one doesn't carry any more.
        foreach (var rel in before.Except(written, StringComparer.OrdinalIgnoreCase))
            Remove(dir, rel, later: null);
        File.WriteAllLines(Path.Combine(dir, Manifest), new[] { "Explo " + version }.Concat(written));

        string exe = Path.Combine(dir, Exe);
        if (o.StartMenu) Shortcut(StartMenuLink, exe);
        if (o.Desktop) Shortcut(DesktopLink, exe);
        if (!o.Register) return;
        using var k = Registry.CurrentUser.CreateSubKey(UninstallKey);
        k.SetValue("DisplayName", "Explo");
        k.SetValue("DisplayVersion", version);
        k.SetValue("Publisher", "Explo contributors");
        k.SetValue("DisplayIcon", exe);
        k.SetValue("InstallLocation", dir);
        k.SetValue("UninstallString", $"\"{exe}\" --uninstall");
        k.SetValue("NoModify", 1, RegistryValueKind.DWord);
        k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        long bytes = written.Sum(r => new FileInfo(Path.Combine(dir, r)).Length);
        k.SetValue("EstimatedSize", (int)(bytes / 1024), RegistryValueKind.DWord);
    }

    /// <summary>A running Explo.exe (or a loaded DLL) can't be overwritten but can be renamed out of the way.</summary>
    static void MakeRoom(string target)
    {
        if (!File.Exists(target)) return;
        try { File.Delete(target); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { File.Move(target, target + ".old", true); }
    }

    public sealed record UninstallResult(int Removed, int Left, bool Scheduled);

    /// <summary>
    /// Removes what the installer put into <paramref name="dir"/>. Does nothing to a folder without the manifest
    /// (a portable or development copy). Files still in use (the running Explo.exe) are deleted by a short script
    /// a few seconds later when <paramref name="scheduleLocked"/> is set.
    /// </summary>
    public static UninstallResult Uninstall(string dir, bool scheduleLocked = true)
    {
        dir = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar);
        if (!File.Exists(Path.Combine(dir, Manifest))) return new(0, 0, false);
        foreach (var lnk in new[] { StartMenuLink, DesktopLink })
            if (PointsInto(lnk, dir)) try { File.Delete(lnk); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        string? registered;
        using (var k = Registry.CurrentUser.OpenSubKey(UninstallKey)) registered = k?.GetValue("InstallLocation") as string;
        if (registered != null && string.Equals(Path.GetFullPath(registered).TrimEnd('\\'), dir, StringComparison.OrdinalIgnoreCase))
            Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);

        var later = new List<string>();
        var files = InstalledFiles(dir);
        files.Add(Manifest);
        int removed = 0;
        foreach (var rel in files) if (Remove(dir, rel, later)) removed++;
        foreach (var old in Directory.EnumerateFiles(dir, "*.old", SearchOption.AllDirectories))
            try { File.Delete(old); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { later.Add(old); }
        var folders = Directory.EnumerateDirectories(dir, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length).Append(dir).ToList();
        foreach (var d in folders) RemoveIfEmpty(d);

        bool scheduled = false;
        if (later.Count > 0 && scheduleLocked)
        {
            // Wait for this process to exit, then delete the remaining files and the folders they leave empty
            // ("rd" without /s removes only empty folders).
            var cmd = Path.Combine(Path.GetTempPath(), $"explo-uninstall-{Guid.NewGuid():N}.cmd");
            var lines = new List<string> { "@echo off", "ping -n 4 127.0.0.1 >nul" };
            lines.AddRange(later.Select(f => $"del /f /q \"{f}\" 2>nul"));
            lines.AddRange(folders.Select(d => $"rd \"{d}\" 2>nul"));
            lines.Add("del /f /q \"%~f0\"");
            File.WriteAllLines(cmd, lines);
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{cmd}\"") { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
            scheduled = true;
        }
        return new(removed, later.Count, scheduled);
    }

    static bool Remove(string dir, string rel, List<string>? later)
    {
        string f = Path.GetFullPath(Path.Combine(dir, rel));
        if (!f.StartsWith(dir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) || !File.Exists(f)) return false;
        try { File.Delete(f); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { later?.Add(f); return false; }
    }

    static void RemoveIfEmpty(string d)
    {
        try { if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static bool PointsInto(string lnk, string dir)
    {
        if (!File.Exists(lnk)) return false;
        try
        {
            dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            string target = sh.CreateShortcut(lnk).TargetPath;
            return target.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception) { return false; }   // COM unavailable or an unreadable link: leave it
    }

    static void Shortcut(string lnk, string target)
    {
        dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        dynamic s = sh.CreateShortcut(lnk);
        s.TargetPath = target;
        s.WorkingDirectory = Path.GetDirectoryName(target);
        s.Description = "Explo: spatial file explorer";
        s.IconLocation = target + ",0";
        s.Save();
    }
}
