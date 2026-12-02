// Explo, MIT License. See LICENSE.
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Principal;

namespace Explo.Platform.Windows;

/// <summary>
/// Running Explo with administrator rights (Settings → General → Run as administrator). Explo asks for them itself
/// at start (the UAC prompt) instead of declaring requireAdministrator in its manifest, so the headless modes
/// (--shot, --bench, --icon, --uninstall), the tests and the setup's "start Explo" keep working without a prompt,
/// and a declined prompt still starts Explo with normal rights.
/// </summary>
[SupportedOSPlatform("windows")]
public static class Elevation
{
    static readonly Lazy<bool> elevated = new(() =>
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    });

    /// <summary>This process has administrator rights (UAC elevated, or UAC is off for an administrator).</summary>
    public static bool IsElevated => elevated.Value;

    /// <summary>
    /// Starts this executable again with administrator rights and the same arguments. True when the elevated copy
    /// started (this one should exit); false when the user declined the prompt or it could not be shown.
    /// </summary>
    public static bool Relaunch(IEnumerable<string> args)
    {
        if (Environment.ProcessPath is not { } exe) return false;
        var psi = new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas", WorkingDirectory = Environment.CurrentDirectory };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.ArgumentList.Add("--elevated");   // never asks twice, even if the token says otherwise
        try { using var p = Process.Start(psi); return p != null; }
        catch (Win32Exception) { return false; }   // 1223: the user chose No
    }
}
