// Explo, MIT License. See LICENSE.
namespace Explo.Shell;

/// <summary>
/// The navigation pane where the platform has no shell of its own to ask (macOS, Linux, tests): the home folders
/// .NET knows and the mounted drives. No network locations and no shares.
/// </summary>
public sealed class DefaultShellPlaces : IShellPlaces
{
    public IReadOnlyList<NavPlace> KnownFolders()
    {
        var list = new List<NavPlace>();
        void Add(Environment.SpecialFolder f, string? sub = null)
        {
            var p = Environment.GetFolderPath(f);
            if (string.IsNullOrEmpty(p)) return;
            if (sub != null) p = Path.Combine(p, sub);
            if (Directory.Exists(p) && !list.Any(x => x.Path == p)) list.Add(new NavPlace(Path.GetFileName(p), p, PlaceKind.KnownFolder));
        }
        Add(Environment.SpecialFolder.Desktop);
        Add(Environment.SpecialFolder.UserProfile, "Downloads");
        Add(Environment.SpecialFolder.MyDocuments);
        Add(Environment.SpecialFolder.MyPictures);
        Add(Environment.SpecialFolder.MyMusic);
        Add(Environment.SpecialFolder.MyVideos);
        return list;
    }

    public IReadOnlyList<NavPlace> Drives()
    {
        var list = new List<NavPlace>();
        DriveInfo[] all;
        try { all = DriveInfo.GetDrives(); } catch (IOException) { return list; }
        foreach (var d in all)
        {
            try
            {
                if (d.DriveType is DriveType.Ram or DriveType.Unknown or DriveType.NoRootDirectory) continue;
                // Linux lists every pseudo file system; keep / and what is mounted for the user.
                if (!OperatingSystem.IsWindows() && d.Name != "/" && !d.Name.StartsWith("/media") && !d.Name.StartsWith("/mnt") && !d.Name.StartsWith("/Volumes") && !d.Name.StartsWith("/run/media")) continue;
                bool ready = d.IsReady;
                string label = ready && !string.IsNullOrEmpty(d.VolumeLabel) ? d.VolumeLabel : d.Name;
                list.Add(new NavPlace(label, d.RootDirectory.FullName, d.DriveType == DriveType.Network ? PlaceKind.NetworkDrive : PlaceKind.Drive,
                                      ready ? d.TotalSize : null, ready ? d.AvailableFreeSpace : null, ready));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return list;
    }

    public IReadOnlyList<NavPlace> NetworkLocations() => Array.Empty<NavPlace>();
    public IReadOnlyList<string> SharesOf(string server, CancellationToken ct) => Array.Empty<string>();
}
