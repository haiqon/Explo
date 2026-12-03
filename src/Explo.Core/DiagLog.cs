// Explo, MIT License. See LICENSE.
using System.Globalization;
using System.Text;

namespace Explo.Core;

/// <summary>
/// A small local journal of file exchange with other programs (clipboard, drag and drop, the operations that follow),
/// kept to explain a failure that cannot be repeated. It stays in the state folder, is never sent anywhere, and is
/// limited to two files of <see cref="MaxBytes"/>. Writing never throws and never makes the caller wait for the disk.
/// </summary>
public static class DiagLog
{
    public const long MaxBytes = 1 << 20;
    static readonly object gate = new();
    static readonly StringBuilder pending = new();
    static bool writing;

    /// <summary>The journal. The previous one is kept beside it as exchange.old.log.</summary>
    public static string FilePath => ExploPaths.File("exchange.log");

    /// <summary>"elevated" or "normal": set once at start, written with every line.</summary>
    public static string Rights { get; set; } = "unknown";

    public static void Write(string area, string message)
    {
        // One event is one line, whatever a file name contains.
        message = message.Replace('\r', ' ').Replace('\n', ' ');
        string line = string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} pid={Environment.ProcessId} rights={Rights} [{area}] {message}");
        lock (gate)
        {
            pending.AppendLine(line);
            if (writing) return;
            writing = true;
        }
        ThreadPool.QueueUserWorkItem(_ => Drain());
    }

    /// <summary>Paths for one line: how many, and the first few.</summary>
    public static string Paths(IReadOnlyList<string> paths) =>
        $"{paths.Count} item(s): " + string.Join(" | ", paths.Take(5).Select(p => '"' + p + '"')) + (paths.Count > 5 ? " | …" : "");

    static void Drain()
    {
        while (true)
        {
            string text;
            lock (gate)
            {
                if (pending.Length == 0) { writing = false; Monitor.PulseAll(gate); return; }
                text = pending.ToString();
                pending.Clear();
            }
            try
            {
                var f = new FileInfo(FilePath);
                if (f.Exists && f.Length > MaxBytes) File.Move(FilePath, Path.ChangeExtension(FilePath, ".old.log"), overwrite: true);
                // Two Explo processes may write at once (one elevated, one not).
                using var s = new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                s.Write(Encoding.UTF8.GetBytes(text));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { }
        }
    }

    /// <summary>Waits until everything written so far is in the file (tests).</summary>
    public static void Flush(int timeoutMs = 2000)
    {
        long until = Environment.TickCount64 + timeoutMs;
        lock (gate)
            while (writing)
            {
                long left = until - Environment.TickCount64;
                if (left <= 0) return;
                Monitor.Wait(gate, (int)left);
            }
    }
}
