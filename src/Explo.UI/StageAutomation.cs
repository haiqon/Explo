// Explo, MIT License. See LICENSE.
using Explo.Animation;
using Explo.FileSystem;
using Explo.Rendering;
using Explo.Search;
using Explo.Core;
using SkiaSharp;

namespace Explo.UI;

/// <summary>
/// Automation: file rules (a folder, a condition in the search language, and an action with tokens) that
/// can be previewed, run by hand, or run by themselves when files arrive in the folder. Every run goes
/// through the operation queue, so it shows progress and can be undone; nothing is ever overwritten (a
/// file whose destination is taken is left where it is), and trash rules never run by themselves.
/// </summary>
public sealed partial class Stage
{
    AutomationStore? rulesStore;
    AutomationStore Rules => rulesStore ??= AutomationStore.Load(ExploPaths.File("rules.json"));

    FileStream? ruleLock;

    /// <summary>
    /// Lets this Stage run rules by themselves. Only one process may: the first takes an exclusive lock on
    /// automation.lock in the state folder (others show and run rules by hand only). False when another
    /// Explo already runs them.
    /// </summary>
    public bool RunRulesByThemselves()
    {
        if (ruleLock != null) return true;
        try { ruleLock = new FileStream(ExploPaths.File("automation.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>How long a file must have been left alone before a rule that runs by itself takes it.</summary>
    public double AutoSettleSeconds { get; set; } = 2;
    /// <summary>How long after the last change in a watched folder its rules run.</summary>
    public float AutoDelaySeconds { get; set; } = 1.5f;

    sealed class AutoCard
    {
        public int Sel;
        public AutomationPlan? Plan;
        public int PlannedVersion = -1;
        public CancellationTokenSource? Cts;
        public bool Planning, Closing;
        public float ListScroll, PlanScroll;
    }
    AutoCard? autoCard;
    bool rulesErrorShown;

    string[] ActionNames => new[] { L.T("Move to"), L.T("Copy to"), L.T("Rename"), Bin };

    void OpenAutomation(string? newRuleFolder = null)
    {
        autoCard = new AutoCard();
        if (Rules.LoadError is { } le && !rulesErrorShown) { rulesErrorShown = true; Toast(le); }
        if (newRuleFolder != null) NewRule(newRuleFolder);
        else if (Rules.Rules.Count == 0 && ix != null && !InArchive) NewRule(ix.RootPath);
    }

    void CloseAutomation()
    {
        if (autoCard == null) return;
        autoCard.Cts?.Cancel();
        autoCard.Closing = true;
    }

    void NewRule(string folder)
    {
        var r = new AutomationRule
        {
            Name = L.F("Sort {0}", Pane.TitleOf(folder)), Folder = Path.TrimEndingDirectorySeparator(folder), Condition = "",
            Action = RuleAction.MoveTo, Target = Path.Combine(folder, "Sorted", "{type}"), Enabled = false,
        };
        Rules.Put(r);
        if (autoCard != null) autoCard.Sel = Rules.Rules.Count - 1;
    }

    AutomationRule? SelectedRule => autoCard != null && autoCard.Sel >= 0 && autoCard.Sel < Rules.Rules.Count ? Rules.Rules[autoCard.Sel] : null;

    void EditRule(Action<AutomationRule> change)
    {
        if (SelectedRule is not { } r) return;
        var copy = r.Clone();
        change(copy);
        Rules.Put(copy);
    }

    /// <summary>Plans the selected rule again when it changed (in the background; the card shows the result).</summary>
    void PlanIfNeeded(AutoCard t)
    {
        var r = SelectedRule;
        int want = r == null ? -1 : Rules.Version * 1000 + t.Sel;
        if (t.PlannedVersion == want) return;
        t.PlannedVersion = want;
        t.Cts?.Cancel();
        t.Plan = null; t.PlanScroll = 0;
        if (r == null) { t.Planning = false; return; }
        var cts = t.Cts = new CancellationTokenSource();
        t.Planning = true;
        var rule = r.Clone();
        Task.Run(() =>
        {
            try
            {
                var plan = AutomationPlanner.Plan(rule, DateTime.Now, cts.Token);
                Later(() => { if (autoCard == t && t.Cts == cts) { t.Plan = plan; t.Planning = false; } });
            }
            catch (OperationCanceledException) { }
        });
    }

    /// <summary>Runs a plan on the queue: one operation per destination folder (or per renamed file), so Undo works.</summary>
    int RunPlan(AutomationPlan plan, bool quiet = false)
    {
        var steps = plan.Runnable.ToList();
        if (steps.Count == 0) { if (!quiet) Toast(L.T("Nothing to do")); return 0; }
        var rule = plan.Rule;
        int queued = 0;
        switch (rule.Action)
        {
            case RuleAction.Trash:
                Ops.Enqueue(OpKind.Trash, steps.Select(s => s.Source));
                queued = steps.Count;
                break;
            case RuleAction.Rename:
                foreach (var s in steps) { Ops.Enqueue(OpKind.Rename, new[] { s.Source }, newName: Path.GetFileName(s.Destination!)); queued++; }
                break;
            default:
                foreach (var g in steps.GroupBy(s => Path.GetDirectoryName(s.Destination!)!, NameRules.PathComparer))
                {
                    try { Directory.CreateDirectory(g.Key); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Toast(L.F("Could not make \"{0}\": {1}", g.Key, ex.Message)); continue; }
                    Ops.Enqueue(rule.Action == RuleAction.CopyTo ? OpKind.Copy : OpKind.Move, g.Select(s => s.Source), g.Key);
                    queued += g.Count();
                }
                break;
        }
        var stored = Rules.Rules.FirstOrDefault(x => x.Id == rule.Id);
        if (stored != null) { var c = stored.Clone(); c.LastRunUtc = DateTime.UtcNow; c.LastCount = queued; Rules.Put(c); }
        string done = rule.Action switch
        {
            RuleAction.MoveTo => L.P(queued, "{1}: {0:N0} file moved|{1}: {0:N0} files moved", rule.Name),
            RuleAction.CopyTo => L.P(queued, "{1}: {0:N0} file copied|{1}: {0:N0} files copied", rule.Name),
            RuleAction.Rename => L.P(queued, "{1}: {0:N0} file renamed|{1}: {0:N0} files renamed", rule.Name),
            _ => L.P(queued, "{1}: {0:N0} file sent to the {2}|{1}: {0:N0} files sent to the {2}", rule.Name, Bin),
        };
        Toast(quiet ? L.F("{0} (by itself)", done) : done, L.T("Undo"), Undo);
        return queued;
    }

    void RunSelectedRule()
    {
        if (autoCard?.Plan is not { } plan || autoCard.Planning) return;
        if (plan.Errors.Count > 0 && plan.RunnableCount == 0) return;
        if (plan.Rule.Action == RuleAction.Trash)
            Confirm(L.F("Send to the {0}?", Bin), L.P(plan.RunnableCount, "{0:N0} file matched by \"{1}\" goes to the {2}.|{0:N0} files matched by \"{1}\" go to the {2}.", plan.Rule.Name, Bin), L.F("Move to {0}", Bin), true, () => RunPlan(plan));
        else RunPlan(plan);
        if (autoCard != null) autoCard.PlannedVersion = -1;   // plan again: what is left
    }

    // ---------- rules that run by themselves ----------

    sealed class RuleWatch { public IChangeWatcher? W; public string Folder = ""; public bool Deep; public float Due = -1; public bool Busy; }
    readonly Dictionary<string, RuleWatch> ruleWatches = new();
    int ruleWatchVersion = -1;

    /// <summary>Called every frame: keeps a watcher on each automatic rule's folder and runs the rule once changes settle.</summary>
    void AutomationTick()
    {
        if (ruleLock == null) return;
        if (rulesStore == null && !File.Exists(ExploPaths.File("rules.json"))) return;
        var store = Rules;
        if (ruleWatchVersion != store.Version)
        {
            ruleWatchVersion = store.Version;
            var live = store.Rules.Where(r => r.Enabled && r.RunOnChange && AutomationPlanner.Check(r).Count == 0).ToList();
            foreach (var id in ruleWatches.Keys.ToList())
                if (live.All(r => r.Id != id) || live.First(r => r.Id == id) is var lr && (lr.Folder != ruleWatches[id].Folder))
                {
                    ruleWatches[id].W?.Dispose();
                    ruleWatches.Remove(id);
                }
            foreach (var r in live)
            {
                if (ruleWatches.ContainsKey(r.Id)) continue;
                var rw = new RuleWatch { Folder = r.Folder, Deep = r.IncludeSubfolders };
                try
                {
                    var w = watchers.Create(r.Folder);
                    w.Changes += _ => Later(() => { if (rw.W == w) rw.Due = time + AutoDelaySeconds; });
                    rw.W = w;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException)
                {
                    Toast(L.F("Rule \"{0}\" can't watch its folder: {1}", r.Name, ex.Message));
                }
                ruleWatches[r.Id] = rw;
            }
        }
        foreach (var (id, rw) in ruleWatches)
        {
            if (rw.Due >= 0 && !rw.Busy && time < rw.Due) WakeAt(rw.Due);
            if (rw.Due < 0 || time < rw.Due || rw.Busy) continue;
            rw.Due = -1;
            if (store.Rules.FirstOrDefault(r => r.Id == id) is not { } rule) continue;
            rw.Busy = true;
            var copy = rule.Clone();
            double settle = AutoSettleSeconds;
            Task.Run(() =>
            {
                var plan = AutomationPlanner.Plan(copy, DateTime.Now);
                // Only files nobody is writing: unchanged for a moment and openable on their own.
                var ready = plan.Steps.Select(s => s.Skipped == null && !Settled(s.Source, settle) ? s with { Skipped = StillWritten } : s).ToList();
                bool again = ready.Any(s => s.Skipped == StillWritten);
                Later(() =>
                {
                    rw.Busy = false;
                    if (again) rw.Due = time + (float)Math.Max(0.5, settle);
                    if (plan.Errors.Count == 0) RunPlan(plan with { Steps = ready }, quiet: true);
                });
            });
        }
    }

    static bool Settled(string path, double seconds)
    {
        try
        {
            if ((DateTime.UtcNow - File.GetLastWriteTimeUtc(path)).TotalSeconds < seconds) return false;
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    void StopRuleWatches()
    {
        foreach (var rw in ruleWatches.Values) rw.W?.Dispose();
        ruleWatches.Clear();
        ruleLock?.Dispose(); ruleLock = null;
    }

    // ---------- the card ----------

    bool AutomationKey(Keys k)
    {
        if (autoCard == null || autoCard.Closing) return false;
        var t = autoCard;
        switch (k)
        {
            case Keys.Escape: CloseAutomation(); break;
            case Keys.Up: if (t.Sel > 0) t.Sel--; break;
            case Keys.Down: if (t.Sel < Rules.Rules.Count - 1) t.Sel++; break;
            case Keys.Enter when ctrl: RunSelectedRule(); break;
        }
        return true;
    }

    void EditText(string title, string label, string value, Func<string, string?> validate, Action<AutomationRule, string> set) =>
        Input(title, label, value, false, validate, v => EditRule(r => set(r, v.Trim())));

    void DrawAutomation()
    {
        if (autoCard == null) return;
        var t = autoCard;
        var spr = ui.Sp("auto", 0, 380, 0.8f);
        spr.T = t.Closing ? 0 : 1;
        float s = spr.Step(dt);
        if (Math.Abs(spr.X - spr.T) > 0.002f || Math.Abs(spr.V) > 0.01f) Anim.Busy = true;
        if (t.Planning) Working();
        if (t.Closing && s < 0.02f) { autoCard = null; return; }
        float a = Math.Clamp(s, 0, 1);
        P.Fill(new SKRect(0, 0, W, H), 0, new SKColor(0, 0, 0, (byte)(120 * a)));
        float cw = Math.Clamp(W * 0.8f, Math.Min(W - 32, 860), 1400), ch = Math.Clamp(H * 0.84f, Math.Min(H - 32, 560), 1000);
        var r = new SKRect(W / 2 - cw / 2, H / 2 - ch / 2 + (1 - s) * 24, W / 2 + cw / 2, H / 2 + ch / 2 + (1 - s) * 24);
        ui.Block(new SKRect(0, 0, W, H));
        P.Glow(r, 22, 40, 14, new SKColor(0, 0, 0, (byte)(160 * a)));
        P.Glass(r, 22, a);
        if (s < 0.5f || t.Closing) return;
        t.Sel = Math.Clamp(t.Sel, 0, Math.Max(0, Rules.Rules.Count - 1));
        PlanIfNeeded(t);

        float x = r.Left + 22, y = r.Top + 30;
        if (ui.Button("au-close", new SKRect(r.Right - 54, r.Top + 14, r.Right - 16, r.Top + 46), "×", size: 18)) { CloseAutomation(); return; }
        P.Text(L.T("Automation"), x, y - 2, 16, Theme.Text, true);
        P.Text(L.T("Rules that move, copy, rename or recycle the files of a folder. Every run can be undone."), x, y + 17, 11.5f, Theme.Dim);

        // Rules on the left.
        var left = new SKRect(r.Left + 16, r.Top + 66, r.Left + 16 + Math.Min(300, cw * 0.28f), r.Bottom - 16);
        P.Fill(left, 14, new SKColor(0, 0, 0, 70));
        P.Text(L.T("RULES"), left.Left + 14, left.Top + 20, 10.5f, Theme.Dim, true);
        if (ui.Button("au-new", new SKRect(left.Left + 10, left.Top + 36, left.Right - 10, left.Top + 66), L.T("New rule"), enabled: ix != null && !InArchive))
            NewRule(ix!.RootPath);
        var list = new SKRect(left.Left + 6, left.Top + 76, left.Right - 6, left.Bottom - 6);
        const float Row = 50;
        var rules = Rules.Rules;
        if (rules.Count == 0) P.Text(L.T("No rules yet"), list.MidX, list.Top + 30, 12, Theme.Dim, false, 0);
        float maxScroll = Math.Max(0, rules.Count * Row - list.Height);
        if (list.Contains(mx, my) && ui.Wheel != 0) { t.ListScroll = Math.Clamp(t.ListScroll - ui.Wheel * 60, 0, maxScroll); ui.Wheel = 0; }
        t.ListScroll = Math.Clamp(t.ListScroll, 0, maxScroll);
        P.C.Save();
        P.C.ClipRect(list);
        for (int i = (int)(t.ListScroll / Row); i < rules.Count; i++)
        {
            var row = new SKRect(list.Left, list.Top + i * Row - t.ListScroll, list.Right, list.Top + i * Row - t.ListScroll + Row - 4);
            if (row.Top > list.Bottom) break;
            var rule = rules[i];
            bool hot = ui.Hot(row) && list.Contains(mx, my);
            if (i == t.Sel) P.Highlight(row, 10, 1);
            else if (hot) P.Fill(row, 10, Theme.CtlHot.A(0.6f));
            var dot = !rule.Enabled ? Theme.Dim : rule.RunOnChange ? Theme.Ok : Theme.Accent;
            P.Circle(row.Left + 14, row.Top + 16, 4.5f, dot);
            P.Text(P.Fit(rule.Name, row.Width - 36, 13, true), row.Left + 26, row.Top + 16, 13, rule.Enabled ? Theme.Text : Theme.Dim, true);
            string sub = (rule.Enabled ? rule.RunOnChange ? L.T("runs by itself") : L.T("run by hand") : L.T("off")) +
                         (rule.LastRunUtc is { } lr ? " · " + L.F("last {0:MMM d, HH:mm} ({1})", lr.ToLocalTime(), rule.LastCount) : "");
            P.Text(P.Fit(sub, row.Width - 36, 11), row.Left + 26, row.Top + 34, 11, Theme.Dim);
            if (hot) { ui.Cursor = 1; if (ui.Pressed) t.Sel = i; }
        }
        P.C.Restore();

        // The selected rule on the right.
        var ed = new SKRect(left.Right + 16, r.Top + 66, r.Right - 16, r.Bottom - 16);
        if (SelectedRule is not { } sel)
        {
            P.Text(L.T("Make a rule to sort a folder: by type, by date, by name, or anything the search language can say."), ed.MidX, ed.MidY, 12.5f, Theme.Dim, false, 0);
            return;
        }
        float ex = ed.Left + 4, ey = ed.Top + 14, labelW = 128, vx = ex + labelW, vw = ed.Right - vx - 4;
        void Label(string l) => P.Text(l, ex, ey, 11.5f, Theme.Dim);
        // A value line that opens an editor when clicked.
        void Value(string id, string text, string placeholder, Action edit, float right)
        {
            var vr = new SKRect(vx, ey - 14, right, ey + 14);
            bool hot = ui.Hot(vr);
            P.Well(vr, 8, ui.Sp(id + "h").To(hot ? 1 : 0, dt), 0);
            P.Text(P.Fit(text.Length > 0 ? text : placeholder, vr.Width - 20, 12.5f), vr.Left + 10, ey, 12.5f, text.Length > 0 ? Theme.Text : Theme.Dim);
            if (hot) { ui.Cursor = 1; if (ui.Pressed) ui.Active = id; }
            if (ui.Active == id && ui.Released && hot) edit();
        }
        float Btn(string id, string label, float right, Action run, bool enabled = true)
        {
            float w = P.Measure(label, 12) + 24;
            if (ui.Button(id, new SKRect(right - w, ey - 14, right, ey + 14), label, enabled: enabled, size: 12)) run();
            return right - w - 6;
        }

        Label(L.T("Name"));
        Value("au-name", sel.Name, "", () => EditText(L.T("Rule name"), L.T("Name"), sel.Name, v => v.Trim().Length == 0 ? L.T("Give it a name.") : null, (rr, v) => rr.Name = v), vx + vw * 0.6f);
        bool on = ui.Switch("au-enabled", new SKRect(ed.Right - 52, ey - 12, ed.Right - 8, ey + 12), sel.Enabled);
        P.Text(L.T("On"), ed.Right - 60, ey, 11.5f, Theme.Dim, false, 1);
        if (on != sel.Enabled) EditRule(rr => rr.Enabled = on);
        ey += 40;

        Label(L.T("Folder"));
        float fr = Btn("au-pickf", L.T("Pick…"), ed.Right - 4, () => Host?.PickFolder(p => Later(() => EditRule(rr => rr.Folder = p))));
        fr = Btn("au-heref", L.T("This tab's folder"), fr, () => { var p = ix!.RootPath; EditRule(rr => rr.Folder = p); }, ix != null && !InArchive);
        Value("au-folder", sel.Folder, L.T("a full path"), () => EditText(L.T("Folder"), L.T("Full path"), sel.Folder, v => Directory.Exists(v.Trim()) ? null : L.T("There is no such folder."), (rr, v) => rr.Folder = v), fr);
        ey += 34;
        Label("");
        bool deep = ui.Switch("au-deep", new SKRect(vx, ey - 12, vx + 44, ey + 12), sel.IncludeSubfolders);
        if (deep != sel.IncludeSubfolders) EditRule(rr => rr.IncludeSubfolders = deep);
        P.Text(L.T("Include subfolders"), vx + 54, ey, 12, Theme.Text);
        ey += 40;

        Label(L.T("Files that match"));
        Value("au-cond", sel.Condition, L.F("every file (or e.g. {0})", "ext:pdf;docx dm:older30days size:>10mb"), () =>
            EditText(L.T("Condition"), L.T("Search language"), sel.Condition, v => SearchQuery.Parse(v).Errors.FirstOrDefault(), (rr, v) => rr.Condition = v), ed.Right - 4);
        ey += 22;
        var q = SearchQuery.Parse(sel.Condition);
        string desc = q.Errors.Count > 0 ? string.Join("; ", q.Errors) : q.IsEmpty ? L.T("every file") : string.Join(" · ", q.Describe());
        P.Text(P.Fit(desc, vw, 11), vx + 4, ey, 11, q.Errors.Count > 0 ? Theme.Warn : Theme.Dim);
        ey += 30;

        Label(L.T("Action"));
        int act = ui.Segments("au-act", new SKRect(vx, ey - 15, vx + Math.Min(vw, 460), ey + 15), ActionNames, (int)sel.Action);
        if (act != (int)sel.Action) EditRule(rr => { rr.Action = (RuleAction)act; if (rr.Action == RuleAction.Trash) rr.RunOnChange = false; });
        ey += 40;
        if (sel.Action is RuleAction.MoveTo or RuleAction.CopyTo)
        {
            Label(L.T("Destination"));
            float tr = Btn("au-pickt", L.T("Pick…"), ed.Right - 4, () => Host?.PickFolder(p => Later(() => EditRule(rr => rr.Target = p))));
            Value("au-target", sel.Target, L.T("a full path, tokens allowed"), () =>
                EditText(L.T("Destination"), L.F("Folder (tokens: {0})", "{type} {ext} {yyyy} {MM} {dd} {date:…} {parent}"), sel.Target, _ => null, (rr, v) => rr.Target = v), tr);
            ey += 22;
            P.Text(L.F("Tokens: {0} Images, Documents… · {1} pdf · {2} of the file's date · {3}", "{type}", "{ext}", "{yyyy} {MM} {dd}", "{parent}"), vx + 4, ey, 11, Theme.Dim);
            ey += 30;
        }
        else if (sel.Action == RuleAction.Rename)
        {
            Label(L.T("New name"));
            Value("au-pattern", sel.Pattern, "{name}{ext}", () =>
                EditText(L.T("Name pattern"), L.F("Name (tokens: {0})", "{name} {ext} {n} {n:000} {date:yyyy-MM-dd} {parent} {type}"), sel.Pattern, _ => null, (rr, v) => rr.Pattern = v), ed.Right - 4);
            ey += 22;
            P.Text(L.F("Tokens: {0} without extension · {1} with its dot · {2} or {3} counter · {4} · {5}", "{name}", "{ext}", "{n}", "{n:000}", "{date:yyyy-MM-dd}", "{parent}"), vx + 4, ey, 11, Theme.Dim);
            ey += 30;
        }
        else ey += 4;

        Label(L.T("By itself"));
        bool canAuto = sel.Action != RuleAction.Trash;
        bool auto = ui.Switch("au-auto", new SKRect(vx, ey - 12, vx + 44, ey + 12), sel.RunOnChange && canAuto);
        if (canAuto && auto != sel.RunOnChange) EditRule(rr => rr.RunOnChange = auto);
        string autoText = !canAuto ? L.T("Rules that recycle files run only when you start them")
               : ruleLock == null ? L.T("Run when files arrive in the folder (another open Explo window runs these)")
               : L.T("Run when files arrive in the folder (while Explo is open), once they are no longer being written");
        P.Text(P.Fit(autoText, ed.Right - (vx + 54) - 4, 12), vx + 54, ey, 12, canAuto ? Theme.Text : Theme.Dim);
        ey += 34;

        // Preview.
        var pv = new SKRect(ed.Left, ey, ed.Right, ed.Bottom - 50);
        P.Fill(pv, 12, new SKColor(0, 0, 0, 70));
        var plan = t.Plan;
        string head = t.Planning ? L.T("Looking at the folder…")
            : plan == null ? ""
            : plan.Errors.Count > 0 && plan.Steps.Count == 0 ? plan.Errors[0]
            : Verb(sel.Action, plan.RunnableCount, plan.Steps.Count) + (plan.Steps.Count > plan.RunnableCount ? " " + L.P(plan.Steps.Count - plan.RunnableCount, "({0:N0} left alone)|({0:N0} left alone)") : "")
              + (plan.Errors.Count > 0 ? " · " + plan.Errors[0] : "");
        P.Text(P.Fit(head, pv.Width - 28, 12), pv.Left + 14, pv.Top + 18, 12, plan?.Errors.Count > 0 && plan.Steps.Count == 0 ? Theme.Warn : Theme.Text, true);
        var pl = new SKRect(pv.Left + 6, pv.Top + 34, pv.Right - 6, pv.Bottom - 6);
        if (plan != null && plan.Steps.Count > 0)
        {
            const float PRow = 24;
            float pmax = Math.Max(0, plan.Steps.Count * PRow - pl.Height);
            if (pl.Contains(mx, my) && ui.Wheel != 0) { t.PlanScroll = Math.Clamp(t.PlanScroll - ui.Wheel * 60, 0, pmax); ui.Wheel = 0; }
            t.PlanScroll = Math.Clamp(t.PlanScroll, 0, pmax);
            P.C.Save();
            P.C.ClipRect(pl);
            float half = pl.Width * 0.42f;
            for (int i = (int)(t.PlanScroll / PRow); i < plan.Steps.Count; i++)
            {
                float ry = pl.Top + i * PRow - t.PlanScroll + PRow / 2;
                if (ry > pl.Bottom + PRow) break;
                var st = plan.Steps[i];
                bool skip = st.Skipped != null;
                var rel = Path.GetRelativePath(sel.Folder, st.Source);
                P.Text(P.Fit(rel, half - 20, 12), pl.Left + 10, ry, 12, skip ? Theme.Dim : Theme.Text);
                P.Text("→", pl.Left + half, ry, 12, Theme.Dim, false, 0);
                string to = skip ? L.F("left alone: {0}", st.SkippedText) : st.Destination == null ? Bin :
                            sel.Action == RuleAction.Rename ? Path.GetFileName(st.Destination) : Path.GetDirectoryName(st.Destination)!;
                P.Text(P.Fit(to, pl.Width - half - 30, 12), pl.Left + half + 16, ry, 12, skip ? Theme.Dim : sel.Action == RuleAction.Trash ? Theme.Warn : Theme.Ok);
            }
            P.C.Restore();
        }

        // Buttons.
        float by = ed.Bottom - 38;
        int n = plan?.RunnableCount ?? 0;
        if (ui.Button("au-run", new SKRect(ed.Right - 170, by, ed.Right, by + 34), n > 0 ? L.P(n, "Run now ({0:N0})|Run now ({0:N0})") : L.T("Run now"), primary: true, enabled: n > 0 && !t.Planning))
            RunSelectedRule();
        if (ui.Button("au-del", new SKRect(ed.Left, by, ed.Left + 120, by + 34), L.T("Delete rule")))
        {
            var id = sel.Id; var name = sel.Name;
            Confirm(L.T("Delete this rule?"), L.F("\"{0}\" is removed. Files it moved stay where they are.", name), L.T("Delete"), true, () => Rules.Remove(id));
        }
        if (ui.Button("au-dup", new SKRect(ed.Left + 128, by, ed.Left + 248, by + 34), L.T("Duplicate")))
        {
            var c = sel.Clone(); c.Id = Guid.NewGuid().ToString("N")[..12]; c.Name = L.F("{0} (copy)", sel.Name); c.Enabled = false; c.LastRunUtc = null; c.LastCount = 0;
            Rules.Put(c);
            t.Sel = Rules.Rules.Count - 1;
        }
    }

    /// <summary>The preview's head line: how many of the matching files the rule would move, copy, rename or recycle.</summary>
    string Verb(RuleAction a, int runnable, int total) => a switch
    {
        RuleAction.MoveTo => L.P(total, "{1:N0} of {0:N0} matching file would be moved|{1:N0} of {0:N0} matching files would be moved", runnable),
        RuleAction.CopyTo => L.P(total, "{1:N0} of {0:N0} matching file would be copied|{1:N0} of {0:N0} matching files would be copied", runnable),
        RuleAction.Rename => L.P(total, "{1:N0} of {0:N0} matching file would be renamed|{1:N0} of {0:N0} matching files would be renamed", runnable),
        _ => L.P(total, "{1:N0} of {0:N0} matching file would be sent to the {2}|{1:N0} of {0:N0} matching files would be sent to the {2}", runnable, Bin),
    };

    /// <summary>Why a file a rule would take was left alone: it is still being written (English; translated where shown).</summary>
    const string StillWritten = "still being written";

    // ---------- headless helpers (tests, screenshots) ----------

    public void AutomationForShot() => Later(() => OpenAutomation());
    public bool AutomationPlanning { get { lock (Sync) return autoCard?.Planning ?? false; } }
    public AutomationStore RulesForTest { get { lock (Sync) return Rules; } }
    public void SelectRuleForTest(int i) => Later(() => { if (autoCard != null) autoCard.Sel = i; });
    public int PlannedRunnable { get { lock (Sync) return autoCard?.Plan?.RunnableCount ?? -1; } }
    public void RunSelectedRuleForTest() => Later(RunSelectedRule);
    public void ConfirmDialogForTest() => Later(() => { if (dialogs.Count > 0) Close(dialogs[^1], dialogs[^1].EnterResult); });
}
