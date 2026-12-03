// Explo, MIT License. See LICENSE.
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Explo.Core;
using Explo.FileSystem;
using Explo.StorageEngine;

namespace Explo.Platform.Windows;

/// <summary>
/// Administrator rights for one thing at a time, while Explo itself keeps the user's normal rights (so Explorer can
/// drag files into it). Explo starts its own executable with the UAC prompt as "--admin-helper" and talks to it
/// over a pipe made for that one process. The helper knows two requests, scanning a drive and the steps of
/// <see cref="AdminVerb"/>, and ends when the pipe closes: after the scan, or with the file task.
///
/// Both ends check the process at the other one. The helper connects without letting the other side act with its
/// rights, writes no settings or journal, and never opens anything.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class AdminHelper : IAdminHelper, IAdminScan
{
    const int Version = 1;
    const byte Progress = 1, Done = 2, Refused = 3, Failed = 4;

    internal sealed record Request(AdminStep? Step, string? ScanRoot);

    // ---------- Explo's side ----------

    public bool CanScan(string root)
    {
        if (!NativeScanBackend.Available || !NameRules.IsRoot(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        try
        {
            var d = new DriveInfo(root);
            return d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady && d.DriveFormat == "NTFS";
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return false; }
    }

    public StorageIndex? Scan(string root, IProgress<long>? progress, CancellationToken ct)
    {
        using var s = Launch(ct);
        return s?.Scan(root, progress, ct);
    }

    public IAdminSession? Start(CancellationToken ct) => Launch(ct);

    static Session? Launch(CancellationToken ct)
    {
        if (Environment.ProcessPath is not { } exe) return null;
        using var me = WindowsIdentity.GetCurrent();
        string name = "explo-admin-" + Guid.NewGuid().ToString("N");
        // Only this user and administrators (the helper may run under another administrator's account).
        var access = new PipeSecurity();
        access.AddAccessRule(new PipeAccessRule(me.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        access.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        var pipe = NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 1 << 16, 1 << 16, access);
        Process? p = null;
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas", WorkingDirectory = AppContext.BaseDirectory, WindowStyle = ProcessWindowStyle.Hidden };
            foreach (var a in new[] { "--admin-helper", name, Environment.ProcessId.ToString(), me.User!.Value, L.Current }) psi.ArgumentList.Add(a);
            try { p = Process.Start(psi); }
            catch (Win32Exception ex)
            {
                DiagLog.Write("admin", ex.NativeErrorCode == 1223 ? "permission declined" : $"helper did not start, error {ex.NativeErrorCode}");
                if (ex.NativeErrorCode == 1223) { pipe.Dispose(); return null; }
                throw new IOException(ex.Message);
            }
            if (p == null) throw new IOException(L.T("The administrator helper stopped."));
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                pipe.WaitForConnectionAsync(limit.Token).GetAwaiter().GetResult();
                if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out uint client) || client != (uint)p.Id)
                    throw new IOException(L.T("The administrator helper stopped."));
                var s = new Session(pipe, limit.Token);
                DiagLog.Write("admin", $"helper {p.Id} started");
                return s;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException(L.T("The administrator helper stopped.")); }
        }
        catch { pipe.Dispose(); throw; }
        finally { p?.Dispose(); }
    }

    /// <summary>The asking end of the pipe.</summary>
    internal sealed class Session : IAdminSession
    {
        readonly Stream pipe;
        readonly CancellableReads reads;
        readonly BinaryReader r;
        readonly BinaryWriter w;
        bool broken;

        public Session(Stream pipe, CancellationToken ct)
        {
            this.pipe = pipe;
            reads = new CancellableReads(pipe) { Ct = ct };
            r = new BinaryReader(new BufferedStream(reads, 1 << 16), Encoding.UTF8);
            w = new BinaryWriter(pipe, Encoding.UTF8, leaveOpen: true);
            if (r.ReadInt32() != Version) throw new IOException(L.T("The administrator helper stopped."));
        }

        public TrashToken? Run(AdminStep step, Action<long>? bytes, CancellationToken ct)
        {
            DiagLog.Write("admin", $"{step.Verb} \"{step.Path}\"" + (step.Target != null ? $" \"{step.Target}\"" : ""));
            return Ask(new Request(step, null), bytes, ct, () => JsonSerializer.Deserialize<TrashToken?>(r.ReadString()));
        }

        public StorageIndex Scan(string root, IProgress<long>? progress, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            return Ask(new Request(null, root), n => progress?.Report(n), ct, () => RawScan.Read(r).ToIndex(root, sw.Elapsed));
        }

        T Ask<T>(Request q, Action<long>? progress, CancellationToken ct, Func<T> result)
        {
            if (broken) throw new IOException(L.T("The administrator helper stopped."));
            reads.Ct = ct;
            try
            {
                w.Write(JsonSerializer.Serialize(q)); w.Flush();
                while (true)
                    switch (r.ReadByte())
                    {
                        case Progress: progress?.Invoke(r.ReadInt64()); break;
                        case Done: return result();
                        case Refused: throw new StepException(new UnauthorizedAccessException(r.ReadString()));
                        case Failed: throw new StepException(new IOException(r.ReadString()));
                        default: throw new IOException(L.T("The administrator helper stopped."));
                    }
            }
            catch (StepException ex) { throw ex.InnerException!; }   // the step failed; the helper is fine
            catch (OperationCanceledException) { broken = true; pipe.Dispose(); throw; }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                broken = true;
                DiagLog.Write("admin", "helper lost: " + ex.Message);
                throw new IOException(L.T("The administrator helper stopped."), ex);
            }
        }

        public void Dispose() { pipe.Dispose(); }

        sealed class StepException(Exception inner) : Exception(inner.Message, inner);
    }

    /// <summary>Blocking reads that end when the task is cancelled (a plain blocking pipe read would not).</summary>
    sealed class CancellableReads(Stream s) : Stream
    {
        public CancellationToken Ct;
        public override int Read(byte[] buffer, int offset, int count) => s.ReadAsync(buffer.AsMemory(offset, count), Ct).AsTask().GetAwaiter().GetResult();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // ---------- the helper's side ----------

    /// <summary>Explo --admin-helper &lt;pipe&gt; &lt;process id&gt; &lt;user&gt; &lt;language&gt;.</summary>
    public static int Main(string[] args)
    {
        if (args.Length < 5 || !args[1].StartsWith("explo-admin-", StringComparison.Ordinal) || !uint.TryParse(args[2], out uint asker)) return 2;
        L.Use(args[4]);
        try
        {
            // Identification: the process at the other end can see who this is, but not act with its rights.
            using var pipe = new NamedPipeClientStream(".", args[1], PipeDirection.InOut, PipeOptions.None, TokenImpersonationLevel.Identification);
            pipe.Connect(10_000);
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out uint server) || server != asker || !SameProgram(asker)) return 3;
            Serve(pipe, new WindowsTrash(), WindowsTrash.Sid == args[3]);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException) { return 1; }
    }

    static bool SameProgram(uint pid)
    {
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return string.Equals(p.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or Win32Exception or InvalidOperationException) { return false; }
    }

    /// <summary>Answers requests until the other end closes the pipe.</summary>
    /// <param name="sameUser">False when another administrator's account gave the permission: their Recycle Bin is not the user's.</param>
    internal static void Serve(Stream pipe, ITrash trash, bool sameUser)
    {
        using var r = new BinaryReader(pipe, Encoding.UTF8, leaveOpen: true);
        var buffered = new BufferedStream(pipe, 1 << 16);   // not disposed: that would flush into a pipe that may be gone
        var w = new BinaryWriter(buffered, Encoding.UTF8, leaveOpen: true);
        w.Write(Version); w.Flush();
        while (true)
        {
            Request? q;
            try { q = JsonSerializer.Deserialize<Request>(r.ReadString()); }
            catch (Exception ex) when (ex is EndOfStreamException or IOException or JsonException) { return; }
            using var gone = new CancellationTokenSource();   // the other end went away: stop the work
            void Report(long n)
            {
                lock (w)
                {
                    if (gone.IsCancellationRequested) return;
                    try { w.Write(Progress); w.Write(n); w.Flush(); }
                    catch (IOException) { gone.Cancel(); }
                }
            }
            long owed = 0, last = 0;
            void Bytes(long n)
            {
                owed += n;
                if (Environment.TickCount64 - last < 50) return;
                last = Environment.TickCount64;
                Report(owed); owed = 0;
            }
            try
            {
                if (q?.ScanRoot is { } root)
                {
                    var raw = NativeScanBackend.ScanRaw(root, NativeScanBackend.MftOnly, new Counter(Report), gone.Token);
                    lock (w) { w.Write(Done); raw.Write(w); w.Flush(); }
                }
                else if (q?.Step is { } step)
                {
                    if (!sameUser && step.Verb == AdminVerb.Trash)
                        throw new IOException(L.F("\"{0}\" cannot go to the {1}; delete it permanently instead.", Path.GetFileName(step.Path), trash.DisplayName));
                    var token = AdminWork.Run(step, trash, Bytes, gone.Token);
                    if (owed != 0) Report(owed);
                    w.Write(Done); w.Write(JsonSerializer.Serialize(token)); w.Flush();
                }
                else return;
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                if (gone.IsCancellationRequested) return;
                if (owed != 0) Report(owed);
                try { w.Write(ex is UnauthorizedAccessException ? Refused : Failed); w.Write(ex.Message); w.Flush(); }
                catch (IOException) { return; }
            }
        }
    }

    sealed class Counter(Action<long> a) : IProgress<long> { public void Report(long v) => a(v); }

    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetNamedPipeClientProcessId(IntPtr pipe, out uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out uint pid);
}

/// <summary>A scan as the native engine returns it, before it becomes a <see cref="StorageIndex"/>; it also crosses the pipe in this form.</summary>
internal sealed record RawScan(int Method, string Note, uint[] Parent, uint[] First, uint[] Kids, uint[] Flags, ulong[] Size, string[] Name)
{
    /// <summary>Of a walk; the MFT has neither, so they do not cross the pipe.</summary>
    public int Denied { get; init; }
    public string? Timing { get; init; }

    public StorageIndex ToIndex(string root, TimeSpan elapsed)
    {
        if (Name.Length > 0) Name[0] = root;
        return new StorageIndex(root, (ScanMethod)Method, Parent, First, Kids, Flags, Size, Name) { Elapsed = elapsed, Note = Note.Length > 0 ? Note : null, Denied = Denied, Timing = Timing };
    }

    public void Write(BinaryWriter w)
    {
        w.Write(Method); w.Write(Note); w.Write(Parent.Length);
        for (int i = 0; i < Parent.Length; i++)
        {
            w.Write(Parent[i]); w.Write(First[i]); w.Write(Kids[i]); w.Write(Flags[i]); w.Write(Size[i]);
            // As UTF-16: an NTFS name need not be valid text, and must come back exactly.
            w.Write((ushort)Name[i].Length); w.Write(MemoryMarshal.AsBytes(Name[i].AsSpan()));
        }
    }

    public static RawScan Read(BinaryReader r)
    {
        int method = r.ReadInt32(); var note = r.ReadString(); int n = r.ReadInt32();
        var s = new RawScan(method, note, new uint[n], new uint[n], new uint[n], new uint[n], new ulong[n], new string[n]);
        var chars = new char[ushort.MaxValue];
        for (int i = 0; i < n; i++)
        {
            s.Parent[i] = r.ReadUInt32(); s.First[i] = r.ReadUInt32(); s.Kids[i] = r.ReadUInt32(); s.Flags[i] = r.ReadUInt32(); s.Size[i] = r.ReadUInt64();
            var name = chars.AsSpan(0, r.ReadUInt16());
            r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(name));
            s.Name[i] = new string(name);
        }
        return s;
    }
}
