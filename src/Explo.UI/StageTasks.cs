// Explo, MIT License. See LICENSE.
using Explo.FileSystem;
using Explo.Rendering;
using Explo.Shell;
using SkiaSharp;

namespace Explo.UI;

/// <summary>
/// The task list of a Files tab: an indicator in the status bar and, on a click, a compact panel with every copy,
/// move and delete of this Explo (all its windows share one queue): what it does, from where to where, its progress
/// and state, with Cancel and "Retry failed".
/// </summary>
public sealed partial class Stage
{
    bool tasksOpen;
    /// <summary>The panel and the indicator as drawn last frame (the panel blocks the pointer for what is under it).</summary>
    SKRect tasksR, tasksAnchor;
    readonly HashSet<int> tasksExpanded = new();
    float tasksScroll;

    /// <summary>The task list is open (tests, shots).</summary>
    public bool TasksOpen => tasksOpen;
    public void OpenTasksForShot(bool open = true) => Later(() => tasksOpen = open);
    /// <summary>Retries the failed items of an operation (tests).</summary>
    public FileOperation? RetryFailedForTest(FileOperation op) => Ops.RetryFailed(op, this);

    static string OpStateLabel(FileOperation op) => op.State switch
    {
        OpState.Queued => op.Cancelled.IsCancellationRequested ? L.T("Cancelled") : L.T("Waiting"),
        OpState.Running => op.AwaitingAnswer ? L.T("Waiting for your decision") : L.T("Running"),
        OpState.Done => op.FailureCount > 0 ? L.T("Done with errors") : L.T("Done"),
        OpState.Failed => L.T("Failed"),
        _ => L.T("Cancelled"),
    };

    static SKColor OpColor(FileOperation op) =>
        op.AwaitingAnswer ? Theme.Warn :
        op.Retried ? Theme.Dim :
        op.State == OpState.Failed || op.HasFailures ? Theme.Warn :
        op.State == OpState.Done ? Theme.Ok :
        op.State == OpState.Cancelled ? Theme.Dim : Theme.Accent;

    /// <summary>"From → to" of an operation: its source folder(s) and destination.</summary>
    string OpFromTo(FileOperation op)
    {
        var parents = op.Sources.Select(s => AddressBar.Parent(s) ?? s).Distinct(NameRules.PathComparer).ToList();
        string from = parents.Count == 0 ? "" : parents.Count == 1 ? parents[0] : L.P(parents.Count - 1, "{1} and {0} more folder|{1} and {0} more folders", parents[0]);
        string? to = op.Kind switch
        {
            OpKind.Trash => Bin,
            OpKind.Delete => null,
            OpKind.Rename => null,
            _ => op.Pairs != null && op.Pairs.Select(x => x.TargetDir).Distinct(NameRules.PathComparer).Count() > 1 ? L.T("their folders") : op.TargetDir,
        };
        if (op.Kind == OpKind.Undo) return op.Reverses?.Title ?? "";
        if (from.Length == 0) return to ?? "";
        return to == null ? from : from + "  →  " + to;
    }

    /// <summary>Bytes or items done, speed and time left while running; the state with its error once it ends.</summary>
    string OpDetail(FileOperation op)
    {
        string state = OpStateLabel(op);
        if (op.State != OpState.Running)
        {
            if (op.State == OpState.Failed && op.Error != null) return state + ": " + op.Error;
            if (op.Finished && op.FailureCount > 0) return state + " · " + L.P(op.FailureCount, "{0} item failed|{0} items failed");
            if (op.State == OpState.Cancelled && op.DoneItems > 0) return state + " · " + L.P(op.TotalItems, "{1:N0} of {0:N0} item done|{1:N0} of {0:N0} items done", op.DoneItems);
            if (op.State == OpState.Done && op.Skipped > 0) return state + " · " + L.P(op.Skipped, "{0} skipped|{0} skipped");
            return state;
        }
        if (op.AwaitingAnswer) return state;
        if (op.TotalBytes > 0)
        {
            double secs = Math.Max(0.05, op.Clock.Elapsed.TotalSeconds);
            double speed = op.DoneBytes / secs;
            double left = speed > 0 ? (op.TotalBytes - op.DoneBytes) / speed : 0;
            return left >= 1
                ? L.F("{0} of {1} · {2}/s · {3:0} s left", Theme.Bytes((ulong)Math.Max(0, op.DoneBytes)), Theme.Bytes((ulong)op.TotalBytes), Theme.Bytes((ulong)speed), left)
                : L.F("{0} of {1} · {2}/s", Theme.Bytes((ulong)Math.Max(0, op.DoneBytes)), Theme.Bytes((ulong)op.TotalBytes), Theme.Bytes((ulong)speed));
        }
        return op.TotalItems > 0 ? L.P(op.TotalItems, "{1:N0} of {0:N0} item|{1:N0} of {0:N0} items", op.DoneItems) : L.T("Working…");
    }

    // ---------- the indicator ----------

    /// <summary>"1 task running · Waiting: 2": tasks waiting for their turn are not counted as running.</summary>
    public static string TasksLabel(int unfinished, int waiting)
    {
        int now = unfinished - waiting;
        string? run = now > 0 ? L.P(now, "{0} task running|{0} tasks running") : null;
        string? wait = waiting > 0 ? L.T("Waiting") + ": " + waiting : null;
        return run != null && wait != null ? run + " · " + wait : run ?? wait ?? L.T("Tasks");
    }

    /// <summary>The indicator at the right of the status bar; returns where it starts (the status text stays left of it).</summary>
    float DrawTasksIndicator(SKRect status)
    {
        var ops = Ops.Operations;
        tasksAnchor = SKRect.Empty;
        if (ops.Count == 0 && !tasksOpen) return status.Right;
        int running = ops.Count(o => !o.Finished);
        bool asking = ops.Any(o => o.AwaitingAnswer);
        bool failed = ops.Any(o => o.HasFailures || o.State == OpState.Failed && !o.Retried);
        string label = asking ? L.T("A task needs your decision") : running > 0 ? TasksLabel(running, ops.Count(o => o.State == OpState.Queued && !o.Finished)) : L.T("Tasks");
        float w = P.Measure(label, 11.5f) + (running > 0 ? 74 : 30);
        var r = new SKRect(status.Right - w - 6, status.Top + 2, status.Right - 6, status.Bottom - 2);
        tasksAnchor = r;
        bool hot = ui.Hot(r);
        if (hot) { ui.Cursor = 1; ui.PointerOverUi = true; }
        var col = asking || failed ? Theme.Warn : running > 0 ? Theme.AccentHot : Theme.Dim;
        P.Fill(r, r.Height / 2, (hot || tasksOpen ? Theme.CtlHot : Theme.Ctl).A(0.9f));
        if (tasksOpen) P.Stroke(r, r.Height / 2, Theme.Accent.A(0.6f), 1);
        float x = r.Left + 10;
        P.Circle(x + 3, r.MidY, 3.2f, col);
        x += 12;
        x += P.Text(label, x, r.MidY, 11.5f, asking ? Theme.Warn : Theme.Text) + 8;
        if (running > 0)
        {
            // The running task's progress, small.
            var run = ops.FirstOrDefault(o => o.State == OpState.Running);
            var bar = new SKRect(x, r.MidY - 2, r.Right - 10, r.MidY + 2);
            P.Fill(bar, 2, Theme.Line);
            if (run != null && run.Fraction > 0) P.Fill(new SKRect(bar.Left, bar.Top, bar.Left + bar.Width * (float)run.Fraction, bar.Bottom), 2, col);
            Working();
        }
        if (hot && ui.Pressed) ui.Active = "tasks-ind";
        if (ui.Active == "tasks-ind" && ui.Released && hot) tasksOpen = !tasksOpen;
        if (hot && !tasksOpen) Tip(r, L.T("Copies, moves and deletes of every Explo window"));
        return r.Left - 8;
    }

    // ---------- the panel ----------

    void DrawTasks()
    {
        tasksR = SKRect.Empty;
        if (!tasksOpen || active.files == null && heavy == null || tasksAnchor.IsEmpty) return;
        var ops = Ops.Operations.Reverse().ToList();   // newest first
        float w = Math.Min(480, W - 32);
        float maxH = Math.Max(200, H * 0.62f);
        // Row heights: title, from → to, bar, detail; more lines when expanded.
        float RowH(FileOperation op) => 82 + (tasksExpanded.Contains(op.Id) ? ExpandedLines(op).Count * 17 + 6 : 0);
        float content = ops.Sum(RowH);
        float h = Math.Min(maxH, 50 + Math.Max(44, content) + 8);
        var r = new SKRect(tasksAnchor.Right - w, tasksAnchor.Top - 8 - h, tasksAnchor.Right, tasksAnchor.Top - 8);
        if (r.Left < 16) r.Offset(16 - r.Left, 0);
        tasksR = r;
        ui.Block(r);
        P.Glass(r, 16);
        float x = r.Left + 16, y = r.Top + 24;
        P.Text(L.T("Tasks"), x, y, 14, Theme.Text, true);
        P.Text(L.T("all windows"), x + P.Measure(L.T("Tasks"), 14, true) + 10, y, 11, Theme.Dim);
        var close = new SKRect(r.Right - 38, y - 12, r.Right - 14, y + 12);
        if (ui.Button("tasks-close", close, "✕", size: 11)) tasksOpen = false;
        string clear = L.T("Clear finished");
        float cwid = P.Measure(clear, 11.5f) + 22;
        var clearB = new SKRect(close.Left - 8 - cwid, y - 12, close.Left - 8, y + 12);
        if (ui.Button("tasks-clear", clearB, clear, enabled: ops.Any(o => o.Finished), size: 11.5f)) { Ops.RemoveFinished(); tasksExpanded.Clear(); }
        var list = new SKRect(r.Left + 8, r.Top + 46, r.Right - 8, r.Bottom - 8);
        if (ops.Count == 0)
        {
            P.Text(L.T("No tasks. Copies, moves and deletes show up here."), r.MidX, list.MidY, 12, Theme.Dim, false, 0);
            ClickOutsideCloses(r);
            return;
        }
        float extent = list.Height;
        if (ui.Hot(list) && wheel != 0) { tasksScroll -= wheel * 60; wheel = 0; }
        tasksScroll = Math.Clamp(tasksScroll, 0, Math.Max(0, content - extent));
        P.C.Save();
        P.C.ClipRect(list);
        float ry = list.Top - tasksScroll;
        foreach (var op in ops)
        {
            float rh = RowH(op);
            var row = new SKRect(list.Left, ry, list.Right, ry + rh);
            ry += rh;
            if (row.Bottom < list.Top || row.Top > list.Bottom) continue;
            DrawTaskRow(op, row);
        }
        P.C.Restore();
        if (content > extent)
        {
            float frac = extent / content, pos = tasksScroll / Math.Max(1, content - extent);
            float th = Math.Max(24, list.Height * frac), ty = list.Top + (list.Height - th) * pos;
            P.Fill(new SKRect(list.Right - 3, ty, list.Right, ty + th), 1.5f, SKColors.White.A(0.22f));
        }
        if (ops.Any(o => !o.Finished)) Working();
        ClickOutsideCloses(r);
    }

    void ClickOutsideCloses(SKRect r)
    {
        if ((ui.Pressed || rPressed) && !r.Contains(mx, my) && !tasksAnchor.Contains(mx, my) && dialogs.Count == 0) tasksOpen = false;
    }

    /// <summary>What an expanded row lists: the items done and the items that failed (a few of each).</summary>
    List<(string Text, SKColor Color)> ExpandedLines(FileOperation op)
    {
        var lines = new List<(string, SKColor)>();
        var done = op.Completed;
        if (done.Count > 0)
        {
            lines.Add((L.P(done.Count, "Done ({0}):|Done ({0}):"), Theme.Dim));
            foreach (var d in done.Take(5)) lines.Add(("✓  " + Path.GetFileName(Path.TrimEndingDirectorySeparator(d)), Theme.Ok));
            if (done.Count > 5) lines.Add((L.P(done.Count - 5, "…and {0} more|…and {0} more"), Theme.Dim));
        }
        else if (op.State == OpState.Cancelled) lines.Add((L.T("Nothing was completed before the cancel."), Theme.Dim));
        var failed = op.Failures;
        if (failed.Count > 0)
        {
            lines.Add((L.P(failed.Count, "Failed ({0}):|Failed ({0}):"), Theme.Dim));
            foreach (var f in failed.Take(5)) lines.Add(("✕  " + Path.GetFileName(Path.TrimEndingDirectorySeparator(f.Source)) + " — " + f.Error, Theme.Warn));
            if (failed.Count > 5) lines.Add((L.P(failed.Count - 5, "…and {0} more|…and {0} more"), Theme.Dim));
        }
        if (op.State == OpState.Cancelled && op.Sources.Count > done.Count)
        {
            var left = op.Sources.Where(s => !done.Contains(s, NameRules.PathComparer)).ToList();
            lines.Add((L.P(left.Count, "Not done ({0}):|Not done ({0}):"), Theme.Dim));
            foreach (var s in left.Take(4)) lines.Add(("·  " + Path.GetFileName(Path.TrimEndingDirectorySeparator(s)), Theme.Text.A(0.7f)));
            if (left.Count > 4) lines.Add((L.P(left.Count - 4, "…and {0} more|…and {0} more"), Theme.Dim));
        }
        return lines;
    }

    void DrawTaskRow(FileOperation op, SKRect row)
    {
        var inner = new SKRect(row.Left + 8, row.Top + 4, row.Right - 8, row.Bottom - 4);
        if (ui.Hot(inner)) P.Fill(inner, 10, Theme.CtlHot.A(0.35f));
        float x = inner.Left + 8, right = inner.Right - 8;
        float y = inner.Top + 14;
        var col = OpColor(op);

        // Buttons on the right of the title line.
        bool expandable = op.Completed.Count > 0 || op.FailureCount > 0 || op.State == OpState.Cancelled;
        if (!op.Finished)
        {
            var b = new SKRect(right - 64, y - 11, right, y + 11);
            if (ui.Button("task-cancel" + op.Id, b, L.T("Cancel"), size: 11)) op.Cancel();
            right = b.Left - 6;
        }
        if (op.HasFailures && op.Kind is OpKind.Copy or OpKind.Move)
        {
            string retry = L.T("Retry failed");
            float rw = P.Measure(retry, 11) + 20;
            var b = new SKRect(right - rw, y - 11, right, y + 11);
            if (ui.Button("task-retry" + op.Id, b, retry, primary: true, size: 11)) Ops.RetryFailed(op, this);
            right = b.Left - 6;
        }
        if (expandable)
        {
            var b = new SKRect(right - 26, y - 11, right, y + 11);
            bool open = tasksExpanded.Contains(op.Id);
            if (ui.Button("task-more" + op.Id, b, open ? "▴" : "▾", size: 11)) { if (!tasksExpanded.Remove(op.Id)) tasksExpanded.Add(op.Id); }
            if (ui.Hot(b)) Tip(b, open ? L.T("Hide the items") : L.T("Show which items were done and which failed"));
            right = b.Left - 6;
        }
        P.Text(P.Fit(op.Title, right - x, 12.5f, true), x, y, 12.5f, Theme.Text, true);
        y += 19;
        P.Text(FitStart(OpFromTo(op), inner.Right - 8 - x, 11), x, y, 11, Theme.Dim);
        y += 13;
        var bar = new SKRect(x, y, inner.Right - 8, y + 5);
        P.Fill(bar, 2.5f, Theme.Ctl);
        float f = (float)op.Fraction;
        if (op.State == OpState.Done && op.FailureCount == 0) f = 1;
        if (f > 0.002f) P.Fill(new SKRect(bar.Left, bar.Top, bar.Left + bar.Width * f, bar.Bottom), 2.5f, col);
        else if (op.State == OpState.Running && !op.AwaitingAnswer)
        {
            float t0 = time * 1.4f % 1;   // indeterminate while measuring
            P.Fill(new SKRect(bar.Left + bar.Width * t0 * 0.8f, bar.Top, bar.Left + bar.Width * (t0 * 0.8f + 0.2f), bar.Bottom), 2.5f, col.A(0.7f));
            WakeIn(1 / 30f);
        }
        y += 19;
        string detail = OpDetail(op);
        if (op.State == OpState.Running && !op.AwaitingAnswer && op.Current != null) detail += "  ·  " + Path.GetFileName(op.Current);
        P.Text(P.Fit(detail, inner.Right - 8 - x, 11), x, y, 11, op.AwaitingAnswer || op.HasFailures || op.State == OpState.Failed && !op.Retried ? Theme.Warn : Theme.Dim);
        if (tasksExpanded.Contains(op.Id))
        {
            y += 20;
            foreach (var (text, c) in ExpandedLines(op))
            {
                P.Text(P.Fit(text, inner.Right - 8 - x - 10, 11), x + 10, y, 11, c);
                y += 17;
            }
        }
    }
}
