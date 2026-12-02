// Explo, MIT License. See LICENSE.
using Explo.Core;
using Explo.Rendering;
using SkiaSharp;

namespace Explo.UI;

// Updates: at most once a day after the window opens (Settings → General → Check for updates), or on request from
// About or the command palette. A newer release shows a notice with Update; Update downloads this copy's file,
// checks it against the release's checksums and hands it to the platform's installer, and Explo closes while the
// new version starts. A copy that can't update itself (a development build, macOS, Linux) links to the release.
public sealed partial class Stage
{
    UpdateRelease? update;
    string updateStatus = "";
    bool updateBusy;
    volatile float updateProgress = -1;

    /// <summary>What the update check last found, for Settings and About.</summary>
    public string UpdateStatus => updateStatus;

    /// <summary>Checks for a newer release. Automatic checks (manual false) run at most once in 20 hours and only when enabled.</summary>
    public void CheckForUpdates(bool manual)
    {
        if (updateBusy) return;
        if (!manual && (!State.CheckUpdates || DateTime.UtcNow - State.LastUpdateCheck < TimeSpan.FromHours(20))) return;
        if (Updates.Repo == null) { if (manual) Toast(L.T("This build has no release channel to update from.")); return; }
        updateBusy = true;
        updateStatus = L.T("Checking for updates…");
        var installer = PlatformServices.Get<IUpdateInstaller>();
        Task.Run(async () =>
        {
            try
            {
                var r = await Updates.CheckAsync(installer);
                Later(() =>
                {
                    updateBusy = false;
                    State.LastUpdateCheck = DateTime.UtcNow;
                    update = r;
                    if (r == null)
                    {
                        updateStatus = L.F("Explo {0} is the latest version.", AppInfo.Version);
                        if (manual) Toast(updateStatus);
                    }
                    else
                    {
                        updateStatus = L.F("Explo {0} is available.", r.Version);
                        Toast(updateStatus, r.CanInstall ? L.T("Update") : L.T("Download"), InstallUpdate);
                    }
                });
            }
            catch (Exception ex)
            {
                Later(() =>
                {
                    updateBusy = false;
                    updateStatus = L.F("Couldn't check for updates: {0}", ex.Message);
                    if (manual) Toast(updateStatus);
                });
            }
        });
    }

    /// <summary>Downloads and installs the release found by the last check (or opens its page when this copy can't).</summary>
    public void InstallUpdate()
    {
        var r = update;
        if (r == null || updateBusy) return;
        if (!r.CanInstall) { shell.Open(r.PageUrl); return; }
        var installer = PlatformServices.Get<IUpdateInstaller>();
        if (installer == null) { shell.Open(r.PageUrl); return; }
        updateBusy = true;
        updateProgress = 0;
        updateStatus = L.F("Downloading Explo {0}…", r.Version);
        Toast(updateStatus);
        string dir = Path.Combine(Path.GetTempPath(), "Explo-update");
        var progress = new Progress(this);
        Task.Run(async () =>
        {
            try
            {
                string file = await Updates.DownloadAsync(r, dir, progress);
                Later(() =>
                {
                    updateStatus = L.F("Installing Explo {0}…", r.Version);
                    try
                    {
                        if (installer.Apply(file, r.Version)) { Host?.Quit(); return; }
                        updateBusy = false; updateProgress = -1;
                        shell.Open(r.PageUrl);
                    }
                    catch (Exception ex) { Failed(ex); }
                });
            }
            catch (Exception ex) { Later(() => Failed(ex)); }
        });

        void Failed(Exception ex)
        {
            updateBusy = false; updateProgress = -1;
            updateStatus = L.F("The update failed: {0}", ex.Message);
            Toast(updateStatus, L.T("Download"), () => shell.Open(r.PageUrl));
        }
    }

    /// <summary>The download's share done, 0 to 1, or -1 when nothing is downloading.</summary>
    public float UpdateProgress => updateProgress;

    sealed class Progress(Stage s) : IProgress<double>
    {
        public void Report(double v) { s.updateProgress = (float)v; s.Host?.Frame(); }
    }

    /// <summary>About: the version line's button and what the last check found.</summary>
    float DrawUpdateRow(float x, float y)
    {
        string label = updateBusy ? (updateProgress >= 0 ? L.F("Downloading… {0:P0}", updateProgress) : L.T("Checking…"))
                     : update != null ? (update.CanInstall ? L.F("Update to {0}", update.Version) : L.F("Download {0}", update.Version))
                     : L.T("Check for updates");
        float w = P.Measure(label, 12) + 28;
        if (ui.Button("update", new SKRect(x, y - 14, x + w, y + 14), label, primary: update != null && !updateBusy, size: 12) && !updateBusy)
        {
            if (update != null) InstallUpdate(); else CheckForUpdates(true);
        }
        if (updateStatus.Length > 0) P.Text(P.Fit(updateStatus, 420, 11.5f), x + w + 12, y, 11.5f, Theme.Dim);
        return y + 34;
    }
}
