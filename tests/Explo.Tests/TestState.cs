// Explo, MIT License. See LICENSE.
using System.Runtime.CompilerServices;

namespace Explo.Tests;

/// <summary>
/// Points Explo's state folder (workspace, timeline snapshots) at a temporary folder for the whole test run,
/// before anything reads it, so tests never write into the user's own %LOCALAPPDATA%\Explo.
/// </summary>
static class TestState
{
    public static readonly string Dir = Path.Combine(Path.GetTempPath(), "explo-tests-state-" + Guid.NewGuid().ToString("N")[..8]);

    [ModuleInitializer]
    internal static void Init()
    {
        Environment.SetEnvironmentVariable("EXPLO_STATE_DIR", Dir);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { Directory.Delete(Dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } };
    }
}
