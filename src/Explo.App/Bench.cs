// Explo, MIT License. See LICENSE.
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Explo.Search;
using Explo.UI;
using Explo.Workspaces;
using SkiaSharp;

namespace Explo.App;

/// <summary>
/// Headless measurements on a real folder: scan, frame times of every view (settled and while the camera
/// flies), memory allocated per frame, search latency, and the process's memory. Only the report is written,
/// and the kept scan in the state folder (EXPLO_STATE_DIR).
///   Explo --bench report.txt --root &lt;folder&gt; [--size 1600x1000] [--frames 120] [--scan-only]
/// </summary>
static class Bench
{
    public static int Run(string[] args)
    {
        string Arg(string name, string def) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : def; }
        string outPath = args[1];
        string root = Arg("--root", Environment.CurrentDirectory);
        var size = Arg("--size", "1600x1000").Split('x').Select(int.Parse).ToArray();
        int frames = int.Parse(Arg("--frames", "120"), CultureInfo.InvariantCulture);
        var r = new StringBuilder();
        void Line(string s) { r.AppendLine(s); Console.WriteLine(s); }

        var stage = Bootstrap.CreateStage(new WorkspaceState());
        stage.FixedDt = 1 / 60f;
        using var surface = SKSurface.Create(new SKImageInfo(size[0], size[1], SKColorType.Bgra8888, SKAlphaType.Premul));
        // --nodraw: a canvas that records nothing, to tell Explo's own work from Skia's rasterising.
        using var noDraw = new SKNoDrawCanvas(size[0], size[1]);
        bool logicOnly = args.Contains("--nodraw");
        void Draw() => stage.Frame(logicOnly ? noDraw : surface.Canvas, size[0], size[1], surface);

        Line($"Explo bench  {DateTime.Now:yyyy-MM-dd HH:mm}  .NET {Environment.Version}  {Environment.ProcessorCount} threads  {size[0]}x{size[1]}");
        Line($"root: {root}" + (logicOnly ? "   (--nodraw: Explo's own work only)" : ""));

        // Scan.
        var sw = Stopwatch.StartNew();
        stage.Scan(root);
        string? first = null;
        int views = 0, version = -1, seen = 0;
        double slowest = 0;
        while (!stage.Ready && sw.Elapsed < TimeSpan.FromMinutes(15) && stage.ScanError == null)
        {
            Thread.Sleep(5);
            long a = Stopwatch.GetTimestamp();
            stage.Frame(surface.Canvas, size[0], size[1], surface);
            slowest = Math.Max(slowest, Stopwatch.GetElapsedTime(a).TotalMilliseconds);
            if (stage.Index is not { } shown) continue;
            first ??= $"{(shown.Partial ? "a part of the running scan" : "the kept scan of " + stage.SnapshotAt)}, {shown.LiveCount:N0} items, after {sw.ElapsedMilliseconds:N0} ms";
            if (shown.Version != version) { version = shown.Version; views++; seen = shown.LiveCount; }
        }
        if (!stage.Ready) { Line("scan did not finish" + (stage.ScanError is { } e ? ": " + e : "")); File.WriteAllText(outPath, r.ToString()); return 1; }
        var ix = stage.Index!;
        Line($"first map: {first ?? "the finished scan"}");
        if (first != null) Line($"  {views} views until the scan was done, {seen:N0} items in the last");
        Line($"  longest frame while scanning: {slowest:N0} ms");
        Line($"scan: {ix.Count:N0} items in {ix.Elapsed.TotalMilliseconds:N0} ms (until ready {sw.ElapsedMilliseconds:N0} ms), method {ix.Method}, {ix.Denied:N0} folders not readable");
        if (ix.Timing != null) Line("  " + ix.Timing);
        if (args.Contains("--scan-only"))
        {
            // Writing the kept scan goes on behind the map: it is part of what is measured, and of the next run.
            stage.FinishKeeping();
            using var me = Process.GetCurrentProcess();
            Line($"  kept scan written after {sw.ElapsedMilliseconds:N0} ms; peak working set {me.PeakWorkingSet64 / 1048576.0:N0} MB");
            File.WriteAllText(outPath, r.ToString());
            stage.Dispose();
            return 0;
        }
        for (int i = 0; i < 30; i++) Draw();   // first fit and warm-up (JIT, glyph caches)

        // Deep items to fly to: the largest file at each of a few depths.
        var targets = new List<string>();
        {
            int Depth(uint id) { int d = 0; while (id != 0) { id = ix.Parent[(int)id]; d++; } return d; }
            var byDepth = new Dictionary<int, (uint id, ulong size)>();
            for (uint i = 1; i < ix.Count; i++)
            {
                if (!ix.IsAlive(i) || ix.IsDir(i)) continue;
                int d = Depth(i);
                if (d < 3 || d > 9) continue;
                if (!byDepth.TryGetValue(d, out var best) || ix.Size[(int)i] > best.size) byDepth[d] = (i, ix.Size[(int)i]);
            }
            targets.AddRange(byDepth.OrderBy(kv => kv.Key).Select(kv => ix.Name[(int)kv.Value.id]).Take(4));
        }

        (double avg, double p95, double max, double kb) Measure(int n)
        {
            var t = new double[n];
            long alloc0 = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < n; i++)
            {
                long a = Stopwatch.GetTimestamp();
                Draw();
                surface.Flush();
                t[i] = Stopwatch.GetElapsedTime(a).TotalMilliseconds;
            }
            long alloc = GC.GetAllocatedBytesForCurrentThread() - alloc0;
            Array.Sort(t);
            return (t.Average(), t[(int)(n * 0.95)], t[^1], alloc / 1024.0 / n);
        }

        string F((double avg, double p95, double max, double kb) m) =>
            $"avg {m.avg,6:0.00} ms  p95 {m.p95,6:0.00}  max {m.max,6:0.00}  alloc {m.kb,7:0.0} KB/frame";

        Line("");
        Line("frames (render thread, CPU raster; the window uses the GPU, so these are upper bounds):");
        int gc0 = GC.CollectionCount(0), gc1 = GC.CollectionCount(1), gc2 = GC.CollectionCount(2);
        foreach (var v in Enum.GetValues<ViewMode>())
        {
            stage.SetViewForShot(v);
            for (int i = 0; i < 40; i++) Draw();
            var settled = Measure(frames);
            Line($"  {v,-9} settled  {F(settled)}");
            if (targets.Count > 0)
            {
                var all = new List<double>(); double kb = 0; int n = 0;
                foreach (var name in targets)
                {
                    stage.SelectByName(name);
                    var m = Measure(Math.Max(30, frames / 2));
                    all.Add(m.avg); all.Add(m.p95); kb += m.kb; n++;
                    stage.SelectByName(ix.Name[0]);
                    Measure(20);
                }
                Line($"  {v,-9} flying   avg {all.Where((_, i) => i % 2 == 0).Average(),6:0.00} ms  p95 {all.Where((_, i) => i % 2 == 1).Max(),6:0.00}          alloc {kb / n,7:0.0} KB/frame");
            }
        }
        stage.SetViewForShot(ViewMode.Map);
        Line($"  GCs during frames: gen0 {GC.CollectionCount(0) - gc0}, gen1 {GC.CollectionCount(1) - gc1}, gen2 {GC.CollectionCount(2) - gc2}");

        // Search.
        Line("");
        Line("search (whole index):");
        var search = new NameSearch(ix);
        foreach (var q in new[] { "a", "dll", "*.json", "ext:png;jpg size:>100kb", "readme", "type:code depth:<=4", "regex:^[a-z]+\\d+\\.", "sort:size x" })
        {
            var query = SearchQuery.Parse(q);
            search.Search(query, 0);   // warm
            var a = Stopwatch.GetTimestamp();
            const int Runs = 5;
            int hits = 0;
            for (int i = 0; i < Runs; i++) hits = search.Search(query, 0).Hits.Count;
            Line($"  {q,-28} {Stopwatch.GetElapsedTime(a).TotalMilliseconds / Runs,8:0.0} ms  {hits,9:N0} hits");
        }

        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        using var proc = Process.GetCurrentProcess();
        Line("");
        Line($"memory: managed {GC.GetTotalMemory(false) / 1048576.0:0.0} MB, working set {proc.WorkingSet64 / 1048576.0:0.0} MB, private {proc.PrivateMemorySize64 / 1048576.0:0.0} MB");
        File.WriteAllText(outPath, r.ToString());
        stage.Dispose();
        return 0;
    }
}
