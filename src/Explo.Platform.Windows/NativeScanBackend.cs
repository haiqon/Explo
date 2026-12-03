// Explo, MIT License. See LICENSE.
using Explo.Core;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Explo.StorageEngine;

namespace Explo.Platform.Windows;

/// <summary>
/// The native storage engine (Explo.Native.dll, derived from WarpTree's MFT scanner). Uses the raw MFT
/// when the process is elevated and the path is an NTFS volume root, otherwise the native parallel walk.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class NativeScanBackend : IScanBackend
{
    const string Dll = "Explo.Native.dll";
    static readonly Lazy<bool> available = new(() =>
    {
        try { return NativeLibrary.TryLoad(Dll, typeof(NativeScanBackend).Assembly, null, out _) && explo_api_version() == 1; }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { return false; }
    });

    public static bool Available => available.Value;
    public string Name => L.T("Native engine");
    public bool CanScan(string root) => Available && Directory.Exists(root);

    public StorageIndex Scan(string root, IProgress<long>? progress, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        return ScanRaw(root, 0, progress, ct).ToIndex(root, sw.Elapsed);
    }

    /// <summary>For <see cref="ScanRaw"/>: read the MFT or fail, never walk.</summary>
    internal const int MftOnly = 2;

    internal static RawScan ScanRaw(string root, int flagsForScan, IProgress<long>? progress, CancellationToken ct)
    {
        var state = new ProgressState(progress, ct);
        var handle = GCHandle.Alloc(state);
        IntPtr ix;
        int err;
        try
        {
            fixed (char* r = root)
                ix = explo_scan(r, flagsForScan, &OnProgress, GCHandle.ToIntPtr(handle), &err);
        }
        finally { handle.Free(); }
        ct.ThrowIfCancellationRequested();
        if (ix == IntPtr.Zero) throw new IOException($"Native scan of {root} failed (error {err}).");
        try
        {
            int n = (int)explo_count(ix);
            var parent = new uint[n]; var first = new uint[n]; var kids = new uint[n];
            var flags = new uint[n]; var size = new ulong[n]; var name = new string[n];
            var buf = new char[1024];
            NodeInfo info;
            for (uint i = 0; i < n; i++)
            {
                explo_node(ix, i, &info);
                parent[i] = info.parent; first[i] = info.first_child; kids[i] = info.child_count;
                flags[i] = info.flags; size[i] = info.size;
                fixed (char* b = buf)
                {
                    int len = explo_name(ix, i, b, buf.Length);
                    if (len >= buf.Length) { buf = new char[len + 1]; fixed (char* b2 = buf) explo_name(ix, i, b2, buf.Length); }
                    name[i] = new string(buf, 0, Math.Min(len, buf.Length - 1));
                }
            }
            string note;
            fixed (char* nb = buf) { int len = explo_note(ix, nb, buf.Length); note = new string(buf, 0, Math.Min(len, buf.Length - 1)); }
            return new RawScan(explo_method(ix), note, parent, first, kids, flags, size, name);
        }
        finally { explo_free(ix); }
    }

    sealed class ProgressState(IProgress<long>? p, CancellationToken ct)
    {
        public readonly IProgress<long>? P = p;
        public readonly CancellationToken Ct = ct;
        public long Last;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    static int OnProgress(ulong items, IntPtr user)
    {
        var s = (ProgressState)GCHandle.FromIntPtr(user).Target!;
        if (s.Ct.IsCancellationRequested) return 1;
        if ((long)items - Interlocked.Read(ref s.Last) > 5000) { Interlocked.Exchange(ref s.Last, (long)items); s.P?.Report((long)items); }
        return 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NodeInfo
    {
        public uint parent, first_child, child_count, flags;
        public ulong size, allocated;
        public long mtime;
    }

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int explo_api_version();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr explo_scan(char* root, int flags, delegate* unmanaged[Cdecl]<ulong, IntPtr, int> progress, IntPtr user, int* error);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void explo_free(IntPtr ix);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int explo_method(IntPtr ix);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern uint explo_count(IntPtr ix);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int explo_note(IntPtr ix, char* buf, int cap);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int explo_node(IntPtr ix, uint id, NodeInfo* info);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int explo_name(IntPtr ix, uint id, char* buf, int cap);
}
