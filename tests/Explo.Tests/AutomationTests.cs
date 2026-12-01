// Explo, MIT License. See LICENSE.
// Automation rules: planning (conditions, tokens, what is left alone), the store, and runs on a Stage
// through the operation queue (by hand, with Undo, and by themselves). Everything happens in temp folders.
using Explo.FileSystem;
using Explo.Indexer;
using Explo.Platform.Windows;
using Explo.Search;
using Explo.Shell;
using Explo.UI;
using Explo.Workspaces;
using SkiaSharp;
using Xunit;

namespace Explo.Tests;

[Collection("automation")]   // the Stage tests share the run's rules.json
public sealed class AutomationTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "explo-auto-" + Guid.NewGuid().ToString("N")[..8]);
    string Inbox => Path.Combine(root, "inbox");

    public AutomationTests()
    {
        Directory.CreateDirectory(Path.Combine(Inbox, "deep"));
        Write("report.pdf", 3000, new DateTime(2025, 3, 14));
        Write("photo.jpg", 5000, new DateTime(2026, 1, 2));
        Write("notes.txt", 10, new DateTime(2026, 11, 30));
        Write(Path.Combine("deep", "old.pdf"), 2000, new DateTime(2020, 6, 1));
    }

    void Write(string rel, int bytes, DateTime when)
    {
        var p = Path.Combine(Inbox, rel);
        File.WriteAllBytes(p, new byte[bytes]);
        File.SetLastWriteTime(p, when);
    }

    public void Dispose() { try { Directory.Delete(root, true); } catch (IOException) { } }

    static readonly DateTime Now = new(2026, 12, 1, 12, 0, 0);

    [Fact]
    public void Plans_moves_by_type_and_date_and_leaves_taken_places_alone()
    {
        var rule = new AutomationRule { Folder = Inbox, Condition = "", Action = RuleAction.MoveTo, Target = Path.Combine(root, "sorted", "{type}", "{yyyy}") };
        var plan = AutomationPlanner.Plan(rule, Now);
        Assert.Empty(plan.Errors);
        Assert.Equal(3, plan.Steps.Count);   // not the subfolder
        var pdf = plan.Steps.Single(s => s.Source.EndsWith("report.pdf"));
        Assert.Equal(Path.Combine(root, "sorted", "Documents", "2025", "report.pdf"), pdf.Destination);
        Assert.Contains(plan.Steps, s => s.Destination == Path.Combine(root, "sorted", "Images", "2026", "photo.jpg"));

        // Subfolders, a condition with on-disk dates, and a destination that is taken.
        rule.IncludeSubfolders = true;
        rule.Condition = "ext:pdf dm:older1year";
        Directory.CreateDirectory(Path.Combine(root, "sorted", "Documents", "2025"));
        File.WriteAllText(Path.Combine(root, "sorted", "Documents", "2025", "report.pdf"), "already here");
        plan = AutomationPlanner.Plan(rule, Now);
        Assert.Equal(2, plan.Steps.Count);
        Assert.Equal("a file with this name is there", plan.Steps.Single(s => s.Source.EndsWith("report.pdf")).Skipped);
        Assert.Null(plan.Steps.Single(s => s.Source.EndsWith("old.pdf")).Skipped);
        Assert.Equal(1, plan.RunnableCount);
    }

    [Fact]
    public void Destination_inside_the_folder_is_never_picked_up_again()
    {
        var rule = new AutomationRule { Folder = Inbox, IncludeSubfolders = true, Action = RuleAction.MoveTo, Target = Path.Combine(Inbox, "Sorted", "{ext}") };
        Directory.CreateDirectory(Path.Combine(Inbox, "Sorted", "pdf"));
        File.WriteAllText(Path.Combine(Inbox, "Sorted", "pdf", "done.pdf"), "x");
        var plan = AutomationPlanner.Plan(rule, Now);
        Assert.DoesNotContain(plan.Steps, s => s.Source.Contains("done.pdf"));
        Assert.Contains(plan.Steps, s => s.Destination == Path.Combine(Inbox, "Sorted", "txt", "notes.txt"));
        Assert.Equal(Path.Combine(Inbox, "Sorted"), AutomationPlanner.FixedPart(rule.Target));
    }

    [Fact]
    public void Plans_renames_with_counters_and_dates()
    {
        var rule = new AutomationRule { Folder = Inbox, Condition = "!ext:txt", Action = RuleAction.Rename, Pattern = "{date:yyyy-MM-dd} {parent} {n:00}{ext}" };
        var plan = AutomationPlanner.Plan(rule, Now);
        Assert.Empty(plan.Errors);
        var names = plan.Steps.Select(s => Path.GetFileName(s.Destination!)).ToList();
        Assert.Equal(new[] { "2026-01-02 inbox 01.jpg", "2025-03-14 inbox 02.pdf" }, names);   // sorted by name: photo, report

        // Two files to one name: the second is left alone.
        rule.Pattern = "same{ext}";
        rule.Condition = "ext:pdf;jpg;txt";
        plan = AutomationPlanner.Plan(rule, Now);
        Assert.Equal(3, plan.RunnableCount);   // .jpg, .txt, .pdf differ by extension
        rule.Pattern = "same.bin";
        plan = AutomationPlanner.Plan(rule, Now);
        Assert.Equal(1, plan.RunnableCount);
        Assert.Equal(2, plan.Steps.Count(s => s.Skipped == "another file gets this name"));
    }

    [Fact]
    public void Checks_explain_what_is_wrong()
    {
        Assert.Contains("Choose a folder.", AutomationPlanner.Check(new AutomationRule()));
        Assert.Contains(AutomationPlanner.Check(new AutomationRule { Folder = Inbox, Target = "relative\\path" }), e => e.Contains("full path"));
        Assert.Contains(AutomationPlanner.Check(new AutomationRule { Folder = Inbox, Target = Path.Combine(root, "{nope}") }), e => e.Contains("{nope}"));
        Assert.Contains(AutomationPlanner.Check(new AutomationRule { Folder = Inbox, Action = RuleAction.Rename, Pattern = "a/b" }), e => e.Contains("/"));
        Assert.Contains(AutomationPlanner.Check(new AutomationRule { Folder = Inbox, Action = RuleAction.Trash, RunOnChange = true }), e => e.Contains("trash"));
        Assert.NotEmpty(AutomationPlanner.Check(new AutomationRule { Folder = Inbox, Target = Path.Combine(root, "x"), Condition = "size:>>" }));
        Assert.Empty(AutomationPlanner.Check(new AutomationRule { Folder = Inbox, Target = Path.Combine(root, "x", "{type}") }));
    }

    [Fact]
    public void Store_round_trips()
    {
        var file = Path.Combine(root, "rules.json");
        var s = AutomationStore.Load(file);
        var r = new AutomationRule { Name = "A", Folder = Inbox, Action = RuleAction.Rename, Pattern = "{n}{ext}", RunOnChange = true };
        s.Put(r);
        var c = r.Clone(); c.Name = "B"; s.Put(c);
        var again = AutomationStore.Load(file);
        Assert.Single(again.Rules);
        Assert.Equal("B", again.Rules[0].Name);
        Assert.Equal(RuleAction.Rename, again.Rules[0].Action);
        Assert.Contains("\"Rename\"", File.ReadAllText(file));
        again.Remove(r.Id);
        Assert.Empty(AutomationStore.Load(file).Rules);

        // A file that can't be read is kept aside, never silently replaced.
        File.WriteAllText(file, "{ \"Rules\": [ { \"Name\": \"kept\", ");   // cut off
        var broken = AutomationStore.Load(file);
        Assert.NotNull(broken.LoadError);
        Assert.True(File.Exists(file + ".unreadable"));
        broken.Put(new AutomationRule { Name = "new" });
        Assert.Contains("kept", File.ReadAllText(file + ".unreadable"));
    }

    sealed class Rig : IDisposable
    {
        public readonly Stage Stage;
        readonly SKSurface surface = SKSurface.Create(new SKImageInfo(1400, 900));
        public Rig(ITrash trash) { Stage = new Stage(new IndexService(), new DefaultShellService(), new WorkspaceState(), new InProcessClipboard(), trash) { FixedDt = 1 / 60f }; }
        public void Frames(int n) { for (int i = 0; i < n; i++) { Stage.Frame(surface.Canvas, 1400, 900, surface); Thread.Sleep(2); } }
        public void Pump(Func<bool> until, string what, int max = 3000) { for (int i = 0; i < max && !until(); i++) Frames(1); Assert.True(until(), what); }
        public void Dispose() { Stage.Dispose(); surface.Dispose(); }
    }

    void Cleanup(Rig rig) { foreach (var r in rig.Stage.RulesForTest.Rules.Where(r => r.Folder.StartsWith(root)).ToList()) rig.Stage.RulesForTest.Remove(r.Id); }

    [Fact]
    public void A_rule_runs_from_the_card_and_undoes()
    {
        using var rig = new Rig(new FreedesktopTrash(Path.Combine(root, ".trash")));
        rig.Stage.Scan(Inbox);
        rig.Pump(() => rig.Stage.Ready, "scan");
        try
        {
            var rule = new AutomationRule { Name = "Docs " + root, Folder = Inbox, Condition = "ext:pdf;txt", Target = Path.Combine(root, "out", "{ext}") };
            rig.Stage.RulesForTest.Put(rule);
            rig.Stage.AutomationForShot();
            rig.Frames(3);
            rig.Stage.SelectRuleForTest(rig.Stage.RulesForTest.Rules.FindIndex(r => r.Id == rule.Id));
            rig.Pump(() => rig.Stage.PlannedRunnable == 2 && !rig.Stage.AutomationPlanning, "planned");
            rig.Stage.RunSelectedRuleForTest();
            rig.Pump(() => File.Exists(Path.Combine(root, "out", "pdf", "report.pdf")) && File.Exists(Path.Combine(root, "out", "txt", "notes.txt")) && !rig.Stage.Ops.Operations.Any(o => !o.Finished), "moved");
            Assert.False(File.Exists(Path.Combine(Inbox, "report.pdf")));
            Assert.True(File.Exists(Path.Combine(Inbox, "photo.jpg")));
            Assert.Equal(2, rig.Stage.RulesForTest.Rules.First(r => r.Id == rule.Id).LastCount);
            // The card plans again: nothing left.
            rig.Pump(() => rig.Stage.PlannedRunnable == 0 && !rig.Stage.AutomationPlanning, "replanned");

            // Undo, one operation per destination folder.
            foreach (var _ in new[] { 1, 2 })
            {
                var u = rig.Stage.Ops.UndoLast()!;
                rig.Pump(() => u.Finished, "undo");
            }
            Assert.True(File.Exists(Path.Combine(Inbox, "report.pdf")));
            Assert.True(File.Exists(Path.Combine(Inbox, "notes.txt")));

            // A trash rule asks first.
            var trash = new AutomationRule { Name = "Trash " + root, Folder = Inbox, Condition = "ext:txt", Action = RuleAction.Trash };
            rig.Stage.RulesForTest.Put(trash);
            rig.Stage.SelectRuleForTest(rig.Stage.RulesForTest.Rules.FindIndex(r => r.Id == trash.Id));
            rig.Pump(() => rig.Stage.PlannedRunnable == 1 && !rig.Stage.AutomationPlanning, "trash planned");
            rig.Stage.RunSelectedRuleForTest();
            rig.Frames(10);
            Assert.True(File.Exists(Path.Combine(Inbox, "notes.txt")));   // waiting for the answer
            rig.Stage.ConfirmDialogForTest();
            rig.Pump(() => !File.Exists(Path.Combine(Inbox, "notes.txt")), "trashed");
        }
        finally { Cleanup(rig); }
    }

    [Fact]
    public void A_rule_runs_by_itself_when_files_arrive()
    {
        using var rig = new Rig(new FreedesktopTrash(Path.Combine(root, ".trash")));
        Assert.True(rig.Stage.RunRulesByThemselves());
        rig.Stage.AutoSettleSeconds = 0.3;
        rig.Stage.AutoDelaySeconds = 0.2f;
        try
        {
            var rule = new AutomationRule { Name = "Auto " + root, Folder = Inbox, Condition = "ext:zip", Target = Path.Combine(root, "archives"), RunOnChange = true };
            rig.Stage.RulesForTest.Put(rule);
            rig.Frames(10);   // the watcher starts
            Assert.False(Directory.Exists(Path.Combine(root, "archives")));   // nothing matched before
            File.WriteAllBytes(Path.Combine(Inbox, "new.zip"), new byte[100]);
            File.WriteAllBytes(Path.Combine(Inbox, "keep.txt"), new byte[100]);
            rig.Pump(() => File.Exists(Path.Combine(root, "archives", "new.zip")), "moved by itself", 4000);
            Assert.True(File.Exists(Path.Combine(Inbox, "keep.txt")));

            // Off: no more.
            var off = rule.Clone(); off.Enabled = false; rig.Stage.RulesForTest.Put(off);
            rig.Frames(5);
            File.WriteAllBytes(Path.Combine(Inbox, "later.zip"), new byte[100]);
            rig.Frames(200);
            Thread.Sleep(500);
            rig.Frames(100);
            Assert.True(File.Exists(Path.Combine(Inbox, "later.zip")));

            // A second Stage (another window) can't run rules by themselves while this one does.
            using var other = new Rig(new FreedesktopTrash(Path.Combine(root, ".trash2")));
            Assert.False(other.Stage.RunRulesByThemselves());
        }
        finally { Cleanup(rig); }
    }
}
