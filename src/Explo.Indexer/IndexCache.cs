// Explo, MIT License. See LICENSE.
using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using Explo.Core;
using Explo.StorageEngine;

namespace Explo.Indexer;

/// <summary>Keeps what was read with administrator rights from programs without them.</summary>
public interface IPrivateFile
{
    /// <summary>Only administrators may open the file from now on. Throws when that cannot be set.</summary>
    void AdministratorsOnly(string path);
}

/// <summary>A scan kept from before, when it was taken, and the folders known to have changed since.</summary>
public sealed record CachedIndex(StorageIndex Index, DateTime TakenUtc, IReadOnlyList<string> Changed);

/// <summary>
/// The last finished scan of each root, kept in the state folder so a map opens at once while the disk is checked again.
/// A scan of the user's own rights and one with administrator rights are kept apart, and a program reads only the one
/// of its own rights: what only an administrator may see never comes up in an ordinary start.
/// </summary>
public sealed class IndexCache
{
    const ulong Magic = 0x31305849_4F4C5058;   // version in the last byte: another format is another number
    /// <summary>Snapshots kept, newest first, and the disk space they may take together.</summary>
    public int Keep = 12;
    public long MaxBytes = 1L << 30;
    public const int MaxChanged = 5000;

    readonly string dir;
    readonly bool elevated;
    readonly IPrivateFile? guard;
    static readonly object gate = new();

    public IndexCache(string stateDir, bool? elevated = null, IPrivateFile? guard = null)
    {
        dir = Path.Combine(stateDir, "maps");
        this.elevated = elevated ?? Environment.IsPrivilegedProcess;
        this.guard = guard ?? PlatformServices.Get<IPrivateFile>();
    }

    string FileOf(string root, bool admin)
    {
        // The user too: a portable copy is used by several people.
        var key = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)).ToUpperInvariant() + "\n" + Environment.UserDomainName + "\\" + Environment.UserName;
        return Path.Combine(dir, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..24] + (admin ? ".admin" : ".user") + ".map");
    }

    /// <summary>What tells one volume from another at the same letter or mount point.</summary>
    static string VolumeOf(string root)
    {
        try
        {
            var d = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root)) is { Length: > 0 } r ? r : root);
            return d.IsReady ? $"{d.DriveType}|{d.DriveFormat}|{d.TotalSize}|{d.VolumeLabel}|{d.RootDirectory.CreationTimeUtc.Ticks}" : "";
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { return ""; }   // a network share
    }

    /// <summary>Keeps a finished scan. The index is copied under its lock; writing goes on without it.</summary>
    /// <param name="adminRights">The scan saw what administrators see.</param>
    public bool Save(StorageIndex ix, DateTime takenUtc, bool adminRights)
    {
        if (ix.Partial || ix.Method == ScanMethod.Archive) return false;
        adminRights |= elevated;
        if (adminRights && guard == null && OperatingSystem.IsWindows()) return false;
        uint[] kids; byte[] dirs; ulong[] size; string[] name; int n;
        using (ix.ReadLock())
        {
            // Breadth first: a folder's children lie side by side, so their number is all a folder needs.
            n = ix.LiveCount;
            kids = new uint[n]; dirs = new byte[n]; size = new ulong[n]; name = new string[n];
            var order = new uint[n];
            int end = 1;
            for (int i = 0; i < end; i++)
            {
                uint id = order[i];
                size[i] = ix.Size[id]; name[i] = ix.Name[id]; dirs[i] = ix.IsDir(id) ? (byte)1 : (byte)0;
                foreach (var k in ix.ChildIds(id)) if (end < n) { order[end++] = k; kids[i]++; }
            }
            if (end != n) return false;
        }
        lock (gate)
        {
            Directory.CreateDirectory(dir);
            var file = FileOf(ix.RootPath, adminRights);
            var tmp = file + ".tmp";
            try
            {
                using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.Read | FileShare.Delete, 1 << 20))
                {
                    if (adminRights)
                    {
                        if (OperatingSystem.IsWindows()) guard!.AdministratorsOnly(tmp);
                        else File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    }
                    using var w = new BinaryWriter(f, Encoding.UTF8);
                    w.Write(Magic); w.Write(ix.RootPath); w.Write(VolumeOf(ix.RootPath)); w.Write(takenUtc.Ticks); w.Write(adminRights);
                    w.Write((int)ix.Method); w.Write(ix.Denied); w.Write(n);
                    Block<uint>(w, kids); Block<byte>(w, dirs); Block<ulong>(w, size);
                    foreach (var s in name) Text(w, s);
                    w.Write(Magic);
                }
                File.Move(tmp, file, overwrite: true);
                File.Delete(file + ".changed");
            }
            catch { try { File.Delete(tmp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } throw; }
            Trim(file);
        }
        return true;
    }

    static void Block<T>(BinaryWriter w, T[] a) where T : unmanaged => w.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes<T>(a));

    // One byte a character where that holds the name, two otherwise: exact also for names that are not valid text.
    static void Text(BinaryWriter w, string s)
    {
        bool wide = false;
        foreach (char c in s) if (c > 255) { wide = true; break; }
        w.Write((uint)s.Length << 1 | (wide ? 1u : 0u));
        if (wide) { w.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(s.AsSpan())); return; }
        Span<byte> b = s.Length <= 512 ? stackalloc byte[s.Length] : new byte[s.Length];
        for (int i = 0; i < s.Length; i++) b[i] = (byte)s[i];
        w.Write(b);
    }

    /// <summary>The snapshot of this root that this program's rights allow; null when there is none, or it cannot be used.</summary>
    public CachedIndex? Load(string root)
    {
        var file = FileOf(root, elevated);
        if (!File.Exists(file)) return null;
        try
        {
            var b = File.ReadAllBytes(file);
            int at = 0;
            ReadOnlySpan<byte> Take(long count)
            {
                if (count < 0 || at + count > b.Length) throw new InvalidDataException();
                var s = b.AsSpan(at, (int)count); at += (int)count;
                return s;
            }
            using var ms = new MemoryStream(b);
            using var r = new BinaryReader(ms, Encoding.UTF8);
            if (r.ReadUInt64() != Magic || BitConverter.ToUInt64(b, b.Length - 8) != Magic) return null;
            var rootPath = r.ReadString();
            var volume = r.ReadString();
            var taken = new DateTime(r.ReadInt64(), DateTimeKind.Utc);
            if (r.ReadBoolean() != elevated) return null;
            var method = (ScanMethod)r.ReadInt32();
            int denied = r.ReadInt32(), n = r.ReadInt32();
            if (n < 1 || volume != VolumeOf(root)) return null;
            at = (int)ms.Position;
            var kids = new uint[n]; var size = new ulong[n]; var flags = new uint[n]; var parent = new uint[n]; var first = new uint[n]; var name = new string[n];
            Take(4L * n).CopyTo(System.Runtime.InteropServices.MemoryMarshal.AsBytes(kids.AsSpan()));
            var d = Take(n);
            for (int i = 0; i < n; i++) flags[i] = d[i] != 0 ? StorageIndex.DirFlag : 0;
            Take(8L * n).CopyTo(System.Runtime.InteropServices.MemoryMarshal.AsBytes(size.AsSpan()));
            var start = new int[n];
            for (int i = 0; i < n; i++)
            {
                start[i] = at;
                uint len = BitConverter.ToUInt32(Take(4));
                Take((long)(len >> 1) << (int)(len & 1));
            }
            Parallel.For(0, (n + 32767) / 32768, c =>
            {
                for (int i = c * 32768; i < Math.Min(n, (c + 1) * 32768); i++)
                {
                    uint len = BitConverter.ToUInt32(b, start[i]);
                    int chars = (int)(len >> 1);
                    name[i] = (len & 1) != 0 ? new string(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, char>(b.AsSpan(start[i] + 4, chars * 2)))
                                             : Encoding.Latin1.GetString(b, start[i] + 4, chars);
                }
            });
            parent[0] = StorageIndex.NoParent;
            long next = 1;
            for (int i = 0; i < n; i++)
            {
                first[i] = (uint)next;
                if (next + kids[i] > n || kids[i] > 0 && next <= i) throw new InvalidDataException();
                for (uint k = 0; k < kids[i]; k++) parent[next + k] = (uint)i;
                next += kids[i];
            }
            if (next != n) throw new InvalidDataException();
            var index = new StorageIndex(rootPath, method, parent, first, kids, flags, size, name) { Denied = denied };
            return new CachedIndex(index, taken, ReadChanged(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or OverflowException or OutOfMemoryException)
        {
            DiagLog.Write("scan", $"snapshot of \"{root}\" not used: {ex.Message}");
            return null;
        }
    }

    static IReadOnlyList<string> ReadChanged(string file)
    {
        try { return File.Exists(file + ".changed") ? File.ReadAllLines(file + ".changed") : Array.Empty<string>(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    /// <summary>Folders that changed after the snapshot was taken: read first when it is shown again.</summary>
    public void SaveChanged(string root, IEnumerable<string> folders)
    {
        var file = FileOf(root, elevated);
        var list = folders.Where(f => f.IndexOfAny(new[] { '\r', '\n' }) < 0).Take(MaxChanged).ToArray();
        lock (gate)
        {
            if (list.Length == 0 || !File.Exists(file)) return;
            try { File.WriteAllLines(file + ".changed", ReadChanged(file).Union(list).Take(MaxChanged).ToArray()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Deletes every snapshot (the setting was switched off).</summary>
    public void Clear()
    {
        lock (gate)
            if (Directory.Exists(dir))
                foreach (var f in Directory.GetFiles(dir))
                    try { File.Delete(f); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    void Trim(string just)
    {
        long sum = 0; int n = 0;
        foreach (var f in new DirectoryInfo(dir).GetFiles("*.map").OrderByDescending(f => f.LastWriteTimeUtc))
        {
            sum += f.Length; n++;
            if (f.FullName == just || n <= Keep && sum <= MaxBytes) continue;
            try { f.Delete(); File.Delete(f.FullName + ".changed"); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
