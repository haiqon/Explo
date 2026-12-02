// Explo, MIT License. See LICENSE.
// Written for Explo from the Windows documentation (FSCTL_READ_UNPRIVILEGED_USN_JOURNAL, USN_RECORD_V2,
//   OpenFileById); no upstream code.

using Explo.Core;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Explo.FileSystem;
using Microsoft.Win32.SafeHandles;

namespace Explo.Platform.Windows;

/// <summary>
/// Watches a folder through the volume's NTFS change journal (USN journal). Unlike file system events it cannot
/// overflow while Explo is busy: it reads on from the last position it saw, and renames come as old/new pairs
/// tied by the file's id, so moves between folders keep their identity. Uses the unprivileged read (Windows 10
/// 1709 and later), so Explo does not need to run as administrator; where it fails, the factory falls back.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class UsnChangeWatcher : IChangeWatcher
{
    const uint FsctlQueryUsnJournal = 0x000900F4, FsctlReadUnprivilegedUsnJournal = 0x000903AB;
    const uint ReasonDataOverwrite = 0x1, ReasonDataExtend = 0x2, ReasonDataTruncation = 0x4, ReasonFileCreate = 0x100,
               ReasonFileDelete = 0x200, ReasonRenameOld = 0x1000, ReasonRenameNew = 0x2000;
    const uint Interesting = ReasonDataOverwrite | ReasonDataExtend | ReasonDataTruncation | ReasonFileCreate | ReasonFileDelete | ReasonRenameOld | ReasonRenameNew;
    const int ErrorHandleEof = 38, ErrorJournalDeleteInProgress = 1178, ErrorJournalNotActive = 1179, ErrorJournalEntryDeleted = 1181;

    readonly SafeFileHandle volume;
    readonly ChangeBatcher batcher;
    readonly Thread thread;
    readonly CancellationTokenSource stop = new();
    readonly Dictionary<ulong, string?> dirs = new();
    readonly Dictionary<ulong, (string? Path, string? Folder, bool Dir)> renamedFrom = new();
    readonly string volumeRoot;
    ulong journalId;
    long next;

    public string Root { get; }
    public string Method => L.T("USN journal");
    /// <summary>How long to wait between reads when nothing changed.</summary>
    public TimeSpan Poll = TimeSpan.FromMilliseconds(250);
    public event Action<IReadOnlyList<FsChange>>? Changes;

    public UsnChangeWatcher(string root)
    {
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        volumeRoot = Path.GetPathRoot(Root) ?? throw new ArgumentException("No volume for " + root);
        if (volumeRoot.Length != 3 || volumeRoot[1] != ':') throw new NotSupportedException("The USN journal is read for drive-letter volumes only.");
        if (Root.Length == 2) Root = volumeRoot;

        // The journal is read through a handle to the volume's root folder (read-attributes only) with the
        // unprivileged read, which needs no administrator rights and leaves out what the user may not see.
        // Measured on Windows 11 without elevation: a handle to the volume itself fails the journal query with
        // ERROR_INVALID_FUNCTION; the folder handle works. The same path is used when elevated, so there is
        // one way of reading, and it is the tested one. The unprivileged read gives no names: see Record.
        volume = CreateFileW(volumeRoot, FileReadAttributes, ShareAll, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero);
        if (volume.IsInvalid) throw new IOException($"Cannot open {volumeRoot}: {LastError()}");
        try
        {
            if (!Query(out journalId, out next)) throw new IOException("No change journal: " + LastError());
            // One read up front proves the journal is readable with this handle, before the caller relies on it.
            var buf = new byte[4096];
            if (!Read(buf, next, out _)) throw new IOException("The change journal cannot be read: " + LastError());
        }
        catch { volume.Dispose(); throw; }

        batcher = new ChangeBatcher(Root, b => Changes?.Invoke(b));
        thread = new Thread(Loop) { IsBackground = true, Name = "Explo USN watcher", Priority = ThreadPriority.BelowNormal };
        thread.Start();
    }

    bool Query(out ulong id, out long nextUsn)
    {
        var o = new byte[80];
        id = 0; nextUsn = 0;
        if (!DeviceIoControl(volume, FsctlQueryUsnJournal, IntPtr.Zero, 0, o, o.Length, out _, IntPtr.Zero)) return false;
        id = BitConverter.ToUInt64(o, 0);
        nextUsn = BitConverter.ToInt64(o, 16);
        return true;
    }

    bool Read(byte[] buf, long start, out int got)
    {
        // READ_USN_JOURNAL_DATA_V0: StartUsn, ReasonMask, ReturnOnlyOnClose, Timeout, BytesToWaitFor, UsnJournalID.
        var input = new byte[40];
        BitConverter.TryWriteBytes(input.AsSpan(0), start);
        BitConverter.TryWriteBytes(input.AsSpan(8), Interesting);
        BitConverter.TryWriteBytes(input.AsSpan(12), 0u);
        BitConverter.TryWriteBytes(input.AsSpan(16), 0UL);
        BitConverter.TryWriteBytes(input.AsSpan(24), 0UL);
        BitConverter.TryWriteBytes(input.AsSpan(32), journalId);
        var h = GCHandle.Alloc(input, GCHandleType.Pinned);
        try
        {
            return DeviceIoControl(volume, FsctlReadUnprivilegedUsnJournal,
                                   h.AddrOfPinnedObject(), input.Length, buf, buf.Length, out got, IntPtr.Zero);
        }
        finally { h.Free(); }
    }

    void Loop()
    {
        var buf = new byte[64 * 1024];
        while (!stop.IsCancellationRequested)
        {
            try
            {
                if (!Read(buf, next, out int got))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == ErrorHandleEof) { Wait(); continue; }
                    if (err is ErrorJournalEntryDeleted or ErrorJournalNotActive or ErrorJournalDeleteInProgress)
                    {
                        // The journal wrapped or was recreated: what happened in between is unknown.
                        Wait();
                        if (Query(out journalId, out next)) batcher.Add(new FsChange(ChangeKind.Rescan, Root));
                        continue;
                    }
                    Wait();
                    continue;
                }
                long nextUsn = BitConverter.ToInt64(buf, 0);
                if (got <= 8 || nextUsn == next) { next = nextUsn; Wait(); continue; }
                Parse(buf, got);
                next = nextUsn;
            }
            catch (Exception) when (!stop.IsCancellationRequested) { Wait(); }
        }
    }

    static string LastError() => new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message;

    void Wait() => stop.Token.WaitHandle.WaitOne(Poll);

    void Parse(byte[] buf, int got)
    {
        int at = 8;
        while (at + 60 <= got)
        {
            int len = BitConverter.ToInt32(buf, at);
            if (len <= 0 || at + len > got) break;
            ushort major = BitConverter.ToUInt16(buf, at + 4);
            if (major == 2)
            {
                ulong frn = BitConverter.ToUInt64(buf, at + 8), parent = BitConverter.ToUInt64(buf, at + 16);
                uint reason = BitConverter.ToUInt32(buf, at + 40), attrs = BitConverter.ToUInt32(buf, at + 52);
                int nameLen = BitConverter.ToUInt16(buf, at + 56), nameOff = BitConverter.ToUInt16(buf, at + 58);
                string name = System.Text.Encoding.Unicode.GetString(buf, at + nameOff, nameLen);
                Record(frn, parent, reason, (attrs & 0x10) != 0, name);
            }
            at += len;
        }
    }

    void Record(ulong frn, ulong parent, uint reason, bool dir, string name)
    {
        var folder = DirPath(parent);
        // The unprivileged read leaves names out (a name, when present, is used): the path is found from the
        // file's id (where it is now) or from what was seen of it before.
        string? path = name.Length > 0 && folder != null ? Path.Combine(folder, name) : null;
        // The journal covers the whole volume: what happens in folders outside the root is passed over before
        // any path is looked up.
        bool here = folder != null && Inside(folder);
        string? known = Known(frn);
        // A folder under the root moved or went away: cached paths below it are stale.
        if (here && dir && (reason & (ReasonRenameOld | ReasonRenameNew | ReasonFileDelete)) != 0) { dirs.Clear(); files.Clear(); }

        if ((reason & ReasonRenameOld) != 0)
        {
            if (here) renamedFrom[frn] = (path ?? known, folder, dir);
            return;
        }
        if ((reason & ReasonRenameNew) != 0)
        {
            bool oldIn = renamedFrom.Remove(frn, out var old);
            if (!here && !oldIn) return;
            if (here) path ??= PathById(frn); else path = null;
            FsChange OldGone() => old.Path != null ? new FsChange(ChangeKind.Deleted, old.Path, null, dir) : new FsChange(ChangeKind.Rescan, old.Folder!);
            if (path == null)
            {
                // Gone again before it was looked at: only the old folder can be re-read.
                if (oldIn) batcher.Add(OldGone());
                return;
            }
            Remember(frn, path);
            bool newIn = Inside(path);
            if (newIn && oldIn) batcher.Add(new FsChange(ChangeKind.Renamed, path, old.Path, dir, old.Path == null ? old.Folder : null));
            else if (newIn) batcher.Add(new FsChange(ChangeKind.Created, path, null, dir));
            else if (oldIn) batcher.Add(OldGone());
            return;
        }
        if ((reason & ReasonFileDelete) != 0)
        {
            if (!here) return;
            path ??= known;
            files.Remove(frn);
            batcher.Add(path != null ? new FsChange(ChangeKind.Deleted, path, null, dir) : new FsChange(ChangeKind.Rescan, folder!));
            return;
        }
        if (!here) return;
        path ??= PathById(frn);
        if (path == null || !Inside(path)) return;
        Remember(frn, path);
        if ((reason & ReasonFileCreate) != 0) batcher.Add(new FsChange(ChangeKind.Created, path, null, dir));
        else if (!dir) batcher.Add(new FsChange(ChangeKind.Changed, path, null, false));
    }

    bool Inside(string path) => NameRules.PathsEqual(path, Root) || NameRules.IsInside(path, Root);

    /// <summary>Paths seen of items under the root, by file id: what a later delete or rename was called.</summary>
    readonly Dictionary<ulong, string> files = new();

    string? Known(ulong frn) => files.TryGetValue(frn, out var p) ? p : null;

    void Remember(ulong frn, string path)
    {
        if (!Inside(path)) { files.Remove(frn); return; }
        if (files.Count > 200_000) files.Clear();
        files[frn] = path;
    }

    /// <summary>The current path of a folder by its file reference number (cached).</summary>
    string? DirPath(ulong frn)
    {
        if (dirs.TryGetValue(frn, out var p)) return p;
        if (dirs.Count > 50_000) dirs.Clear();
        p = PathById(frn);
        // Only folders that exist are cached; a miss is retried next time (the folder may appear later).
        if (p != null) dirs[frn] = p;
        return p;
    }

    /// <summary>Where the item with this id is now; null when it no longer exists or may not be seen.</summary>
    string? PathById(ulong frn)
    {
        var id = new FileIdDescriptor { Size = 24, Type = 0, FileId = (long)frn };
        using var h = OpenFileById(volume, ref id, FileReadAttributes, ShareAll, IntPtr.Zero, FileFlagBackupSemantics);
        if (h.IsInvalid) return null;
        var b = new char[1024];
        uint n = GetFinalPathNameByHandleW(h, b, (uint)b.Length, 0);
        if (n == 0 || n >= b.Length) return null;
        var p = new string(b, 0, (int)n);
        if (p.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + p[8..];
        if (p.StartsWith(@"\\?\", StringComparison.Ordinal)) return p[4..];
        return p;
    }

    public void Dispose()
    {
        stop.Cancel();
        thread.Join(2000);
        batcher.Dispose();
        volume.Dispose();
    }

    const uint FileReadAttributes = 0x80, ShareAll = 7, OpenExisting = 3, FileFlagBackupSemantics = 0x02000000;

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct FileIdDescriptor
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public int Type;
        [FieldOffset(8)] public long FileId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle dev, uint code, IntPtr inBuf, int inSize, byte[] outBuf, int outSize, out int returned, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern SafeFileHandle OpenFileById(SafeFileHandle hint, ref FileIdDescriptor id, uint access, uint share, IntPtr sa, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, char[] buf, uint size, uint flags);
}

/// <summary>The USN journal where it can be read, file system events otherwise.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsChangeWatcherFactory : IChangeWatcherFactory
{
    /// <summary>Why the journal was not used for the last watcher, or null.</summary>
    public string? LastFallbackReason { get; private set; }

    public IChangeWatcher Create(string root)
    {
        try { LastFallbackReason = null; return new UsnChangeWatcher(root); }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException or UnauthorizedAccessException)
        {
            LastFallbackReason = ex.Message;
            return new FileSystemChangeWatcher(root);
        }
    }
}
