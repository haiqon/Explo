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
public sealed unsafe class NativeScanBackend : IPartialScanBackend
{
    const string Dll = "Explo.Native.dll";
    static readonly Lazy<bool> available = new(() =>
    {
        try { return NativeLibrary.TryLoad(Dll, typeof(NativeScanBackend).Assembly, null, out _) && explo_api_version() == 2; }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { return false; }
    });

    public static bool Available => available.Value;
    public string Name => L.T("Native engine");
    public bool CanScan(string root) => Available && Directory.Exists(root);

    public StorageIndex Scan(string root, IProgress<long>? progress, CancellationToken ct) => Scan(root, progress, null, ct);

    public StorageIndex Scan(string root, IProgress<long>? progress, Action<StorageIndex>? partial, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        return ScanRaw(root, 0, progress, ct, partial).ToIndex(root, sw.Elapsed);
    }

    /// <summary>Threads of the walk; 0 is the engine's choice (the bench compares others).</summary>
    public static int Threads { get; set; }

    /// <summary>For <see cref="ScanRaw"/>: read the MFT or fail, never walk.</summary>
    internal const int MftOnly = 2;

    internal static RawScan ScanRaw(string root, int flagsForScan, IProgress<long>? progress, CancellationToken ct, Action<StorageIndex>? partial = null)
    {
        var state = new ProgressState(progress, ct) { Root = root, Partial = partial };
        var handle = GCHandle.Alloc(state);
        IntPtr ix;
        int err;
        try
        {
            fixed (char* r = root)
                ix = explo_scan2(r, flagsForScan, Threads, &OnProgress, partial != null ? &OnPartial : null, GCHandle.ToIntPtr(handle), &err);
        }
        finally { handle.Free(); }
        ct.ThrowIfCancellationRequested();
        if (ix == IntPtr.Zero) throw err > 0 ? new IOException(new System.ComponentModel.Win32Exception(err).Message) : new IOException($"Native scan of {root} failed (error {err}).");
        try
        {
            int n = (int)explo_count(ix);
            var parent = new uint[n]; var first = new uint[n]; var kids = new uint[n];
            var flags = new uint[n]; var size = new ulong[n]; var name = new string[n];
            var buf = new char[1024];
            var sw = Stopwatch.StartNew();
            // All nodes in one call; asking for each took two calls per item.
            var off = new uint[n]; var lens = new ushort[n];
            char* pool;
            fixed (uint* p = parent, f = first, k = kids, g = flags, o = off) fixed (ulong* z = size) fixed (ushort* l = lens)
                pool = explo_export(ix, p, f, k, g, z, o, l);
            IntPtr names = (IntPtr)pool;
            Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, Math.Max(1, n), 32768), range =>
            {
                for (int i = range.Item1; i < Math.Min(n, range.Item2); i++) name[i] = new string((char*)names + off[i], 0, lens[i]);
            });
            var t = new double[7];
            fixed (double* tp = t) explo_timings(ix, tp, t.Length);
            string timing = string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"scan {t[0]:0.0} s ({t[6]:0} threads; thread-seconds: open {t[1]:0.0}, list {t[2]:0.0}, record {t[3]:0.0}, wait {t[4]:0.0}), tree and totals {t[5]:0.00} s, to managed {sw.Elapsed.TotalSeconds:0.00} s");
            string note;
            fixed (char* nb = buf) { int len = explo_note(ix, nb, buf.Length); note = new string(buf, 0, Math.Min(len, buf.Length - 1)); }
            return new RawScan(explo_method(ix), note, parent, first, kids, flags, size, name) { Denied = (int)explo_denied(ix), Timing = timing };
        }
        finally { explo_free(ix); }
    }

    sealed class ProgressState(IProgress<long>? p, CancellationToken ct)
    {
        public readonly IProgress<long>? P = p;
        public readonly CancellationToken Ct = ct;
        public long Last;
        public string Root = "";
        public Action<StorageIndex>? Partial;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    static int OnProgress(ulong items, IntPtr user)
    {
        var s = (ProgressState)GCHandle.FromIntPtr(user).Target!;
        if (s.Ct.IsCancellationRequested) return 1;
        if ((long)items - Interlocked.Read(ref s.Last) > 5000) { Interlocked.Exchange(ref s.Last, (long)items); s.P?.Report((long)items); }
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    static void OnPartial(PartialNode* nodes, int count, char* names, ulong items, IntPtr user)
    {
        var s = (ProgressState)GCHandle.FromIntPtr(user).Target!;
        if (s.Partial == null || s.Ct.IsCancellationRequested || count == 0) return;
        try
        {
            // Parents come first; their children are put side by side, as an index wants them.
            var kids = new int[count];
            for (int i = 1; i < count; i++) kids[nodes[i].Parent]++;
            var at = new uint[count];
            var of = new List<int>[count];
            for (int i = 1; i < count; i++) (of[nodes[i].Parent] ??= new List<int>(kids[nodes[i].Parent])).Add(i);
            var parent = new uint[count]; var first = new uint[count]; var n = new uint[count];
            var flags = new uint[count]; var size = new ulong[count]; var name = new string[count];
            var order = new int[count];
            uint end = 1;
            for (uint i = 0; i < end; i++)
            {
                int o = order[i];
                var x = nodes[o];
                parent[i] = i == 0 ? StorageIndex.NoParent : at[x.Parent];
                at[o] = i;
                flags[i] = x.Dir != 0 ? StorageIndex.DirFlag : 0;
                size[i] = x.Size;
                name[i] = i == 0 ? s.Root : new string(names + x.NameOffset, 0, (int)x.NameLength);
                first[i] = end;
                if (of[o] is { } l) { n[i] = (uint)l.Count; foreach (var k in l) order[end++] = k; }
            }
            s.Partial(new StorageIndex(s.Root, ScanMethod.Walk, parent, first, n, flags, size, name) { Partial = true });
        }
        catch (Exception) { }   // a view that failed is skipped: the scan itself goes on (an exception must not cross into native code)
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PartialNode { public uint Parent, Dir; public ulong Size; public uint NameOffset, NameLength; }

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int explo_api_version();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    static extern IntPtr explo_scan2(char* root, int flags, int threads, delegate* unmanaged[Cdecl]<ulong, IntPtr, int> progress,
                                     delegate* unmanaged[Cdecl]<PartialNode*, int, char*, ulong, IntPtr, void> partial, IntPtr user, int* error);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern char* explo_export(IntPtr ix, uint* parent, uint* first, uint* kids, uint* flags, ulong* size, uint* nameOff, ushort* nameLen);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern uint explo_denied(IntPtr ix);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int explo_timings(IntPtr ix, double* t, int cap);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void explo_free(IntPtr ix);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int explo_method(IntPtr ix);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern uint explo_count(IntPtr ix);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int explo_note(IntPtr ix, char* buf, int cap);
}
