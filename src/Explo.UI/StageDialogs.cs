// Explo, MIT License. See LICENSE.
// Dialogs are drawn as Chop's glass cards over a dimmed backdrop, with spring-eased open/close
//   (https://github.com/whostea/chop, StageDraw.cs Glass, Ui.cs Button/Switch). Copyright (c) 2026 whostea, MIT License.

using Explo.FileSystem;
using Explo.Rendering;
using SkiaSharp;

namespace Explo.UI;

/// <summary>Modal dialogs: confirmation, text input, file conflicts, operation errors, and properties.</summary>
public sealed partial class Stage : IOperationPrompts
{
    sealed class DialogButton
    {
        public string Label = "";
        public bool Primary, Danger;
        public int Result;
    }

    sealed class Dialog
    {
        public string Title = "", Body = "";
        public List<DialogButton> Buttons = new();
        /// <summary>Called once with the chosen button's result (-1 for Escape / closed by cancellation).</summary>
        public Action<int>? Done;
        public int EscapeResult = -1, EnterResult = -1;

        // Text field
        public bool HasField;
        public string FieldLabel = "", Text = "";
        public int Caret, Anchor;
        public Func<string, string?>? Validate;
        public string? FieldError;

        // "Do this for all" switch (conflicts)
        public string? SwitchLabel;
        public bool SwitchOn;

        // Rows of label/value (conflicts, properties)
        public List<(string Label, string Value)> Rows = new();
        public bool Closed;
        public float Opened;
    }

    readonly List<Dialog> dialogs = new();

    /// <summary>Dialogs on screen (tests).</summary>
    public int DialogCount { get { lock (Sync) return dialogs.Count; } }
    /// <summary>Presses a button of the topmost dialog by its label (tests).</summary>
    public void AnswerDialogForTest(string label) => Later(() =>
    {
        if (dialogs.Count > 0 && dialogs[^1].Buttons.FirstOrDefault(b => b.Label == label) is { } b) Close(dialogs[^1], b.Result);
    });

    // ---------- opening ----------

    void Confirm(string title, string body, string ok, bool danger, Action onOk)
    {
        dialogs.Add(new Dialog
        {
            Title = title, Body = body, EscapeResult = 0, EnterResult = 1,
            Buttons = { new() { Label = L.T("Cancel"), Result = 0 }, new() { Label = ok, Primary = true, Danger = danger, Result = 1 } },
            Done = r => { if (r == 1) onOk(); },
        });
    }

    void Input(string title, string label, string initial, bool selectStem, Func<string, string?> validate, Action<string> onOk)
    {
        int stem = initial.Length;
        if (selectStem) { int dot = initial.LastIndexOf('.'); if (dot > 0) stem = dot; }
        var d = new Dialog
        {
            Title = title, HasField = true, FieldLabel = label, Text = initial, Anchor = 0, Caret = stem,
            Validate = validate, EscapeResult = 0, EnterResult = 1,
            Buttons = { new() { Label = L.T("Cancel"), Result = 0 }, new() { Label = L.T("OK"), Primary = true, Result = 1 } },
        };
        d.Done = r => { if (r == 1) onOk(d.Text); };
        dialogs.Add(d);
    }

    // ---------- questions from running operations (worker thread) ----------

    public Task<(ConflictChoice Choice, bool ForAll)> ResolveConflict(FileOperation op, Conflict c)
    {
        var tcs = new TaskCompletionSource<(ConflictChoice, bool)>(TaskCreationOptions.RunContinuationsAsynchronously);
        Later(() =>
        {
            string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(c.Target));
            string folder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(c.Target)) ?? c.Target;
            bool merge = c.SourceIsDir && c.TargetIsDir;
            var d = new Dialog
            {
                Title = merge ? L.T("Merge folders?") : L.T("Replace or skip?"),
                Body = merge
                    ? L.F("\"{0}\" already exists in {1}. Replace merges the two folders; files with the same name are asked about again.", name, folder)
                    : L.F("\"{0}\" already exists in {1}. A replaced item goes to the {2} where possible.", name, folder, Ops.Trash?.DisplayName ?? L.T("trash")),
                SwitchLabel = L.T("Do this for the remaining conflicts"),
                EscapeResult = (int)ConflictChoice.Cancel, EnterResult = (int)ConflictChoice.KeepBoth,
                Rows =
                {
                    // Which task asks: several can wait in the queue, from this window or another.
                    (L.T("Task"), op.Title),
                    (L.T("Incoming"), Describe(c.SourceIsDir, c.SourceSize, c.SourceTime)),
                    (L.T("Existing"), Describe(c.TargetIsDir, c.TargetSize, c.TargetTime)),
                },
                Buttons =
                {
                    new() { Label = L.T("Cancel"), Result = (int)ConflictChoice.Cancel },
                    new() { Label = L.T("Skip"), Result = (int)ConflictChoice.Skip },
                    new() { Label = L.T("Keep both"), Result = (int)ConflictChoice.KeepBoth },
                    new() { Label = merge ? L.T("Merge") : L.T("Replace"), Primary = true, Result = (int)ConflictChoice.Replace },
                },
            };
            d.Done = r => tcs.TrySetResult(r < 0 ? (ConflictChoice.Cancel, false) : ((ConflictChoice)r, d.SwitchOn));
            Show(d, op);
        });
        return tcs.Task;
    }

    public Task<ErrorChoice> ResolveError(FileOperation op, string path, Exception error)
    {
        var tcs = new TaskCompletionSource<ErrorChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        Later(() =>
        {
            var d = new Dialog
            {
                Title = L.F("Problem with \"{0}\"", Path.GetFileName(Path.TrimEndingDirectorySeparator(path))),
                Body = error.Message + "\n" + path,
                Rows = { (L.T("Task"), op.Title) },
                EscapeResult = (int)ErrorChoice.Cancel, EnterResult = (int)ErrorChoice.Retry,
                Buttons =
                {
                    new() { Label = L.T("Cancel operation"), Result = (int)ErrorChoice.Cancel },
                    new() { Label = L.T("Skip all"), Result = (int)ErrorChoice.SkipAll },
                    new() { Label = L.T("Skip"), Result = (int)ErrorChoice.Skip },
                    new() { Label = L.T("Try again"), Primary = true, Result = (int)ErrorChoice.Retry },
                },
            };
            if (op.CanUseAdmin)
            {
                d.Body += "\n" + L.T("Windows asks for permission, and only this task gets administrator rights.");
                d.Buttons[^1].Primary = false;
                d.Buttons.Add(new() { Label = L.T("Continue as administrator"), Primary = true, Result = (int)ErrorChoice.Admin });
            }
            d.Done = r => tcs.TrySetResult(r < 0 ? ErrorChoice.Cancel : (ErrorChoice)r);
            Show(d, op);
        });
        return tcs.Task;
    }

    /// <summary>Shows a question of a running operation; cancelling the operation (✕ in the panel) answers it with Cancel.</summary>
    void Show(Dialog d, FileOperation op)
    {
        dialogs.Add(d);
        op.Cancelled.Register(() => Later(() => Close(d, -1)));
    }

    static string Describe(bool dir, long size, DateTime time) =>
        L.F("{0} · modified {1}", dir ? L.T("Folder") : Theme.Bytes((ulong)Math.Max(0, size)), time.ToLocalTime().ToString("g"));

    void Close(Dialog d, int result)
    {
        if (d.Closed) return;
        if (result == d.EnterResult && d.HasField)
        {
            d.FieldError = d.Validate?.Invoke(d.Text);
            if (d.FieldError != null) return;
        }
        d.Closed = true;
        dialogs.Remove(d);
        d.Done?.Invoke(result);
    }

    // ---------- properties ----------

    void ShowProperties()
    {
        if (ix == null) return;
        var items = SelectedItems();
        var ids = items.Length > 0 ? items : new[] { selected };
        var d = new Dialog { Title = L.T("Properties"), EscapeResult = 0, EnterResult = 0 };
        string? one = ids.Length == 1 ? ix.PathOf(ids[0]) : null;

        if (one != null)
        {
            uint id = ids[0];
            bool dir = ix.IsDir(id);
            d.Title = id == 0 ? ix.RootPath : ix.Name[id];
            d.Rows.Add((L.T("Type"), dir ? L.T("Folder") : Path.GetExtension(one) is { Length: > 1 } e ? L.F("{0} file", e[1..].ToUpperInvariant()) : L.T("File")));
            d.Rows.Add((L.T("Location"), Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(one)) ?? one));
            d.Rows.Add((L.T("Size"), L.P((long)ix.Size[id], "{1} ({0:N0} byte)|{1} ({0:N0} bytes)", Theme.Bytes(ix.Size[id]))));
            if (dir)
            {
                var (files, folders) = CountUnder(id);
                d.Rows.Add((L.T("Contains"), L.P(files, "{0:N0} file|{0:N0} files") + ", " + L.P(folders, "{0:N0} folder|{0:N0} folders")));
            }
            try
            {
                FileSystemInfo fi = dir ? new DirectoryInfo(one) : new FileInfo(one);
                if (fi.Exists)
                {
                    d.Rows.Add((L.T("Created"), fi.CreationTime.ToString("F")));
                    d.Rows.Add((L.T("Modified"), fi.LastWriteTime.ToString("F")));
                    d.Rows.Add((L.T("Accessed"), fi.LastAccessTime.ToString("F")));
                    var attrs = new List<string>();
                    if (fi.Attributes.HasFlag(FileAttributes.ReadOnly)) attrs.Add(L.T("Read-only"));
                    if (fi.Attributes.HasFlag(FileAttributes.Hidden)) attrs.Add(L.T("Hidden"));
                    if (fi.Attributes.HasFlag(FileAttributes.System)) attrs.Add(L.T("System"));
                    if (fi.Attributes.HasFlag(FileAttributes.Compressed)) attrs.Add(L.T("Compressed"));
                    if (fi.Attributes.HasFlag(FileAttributes.Encrypted)) attrs.Add(L.T("Encrypted"));
                    if (fi.LinkTarget != null) attrs.Add(L.F("Link to {0}", fi.LinkTarget));
                    d.Rows.Add((L.T("Attributes"), attrs.Count > 0 ? string.Join(", ", attrs) : L.T("None")));
                }
                else d.Rows.Add((L.T("State"), L.T("No longer exists on disk")));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { d.Rows.Add((L.T("State"), ex.Message)); }
        }
        else
        {
            ulong total = 0; int dirs = 0;
            foreach (var i in ids) { total += ix.Size[i]; if (ix.IsDir(i)) dirs++; }
            d.Title = L.P(ids.Length, "{0:N0} item|{0:N0} items");
            d.Rows.Add((L.T("Selection"), L.P(ids.Length - dirs, "{0:N0} file|{0:N0} files") + ", " + L.P(dirs, "{0:N0} folder|{0:N0} folders")));
            d.Rows.Add((L.T("Total size"), L.P((long)total, "{1} ({0:N0} byte)|{1} ({0:N0} bytes)", Theme.Bytes(total))));
            var parents = ids.Select(i => ix.Parent[i]).Distinct().ToArray();
            d.Rows.Add((L.T("Location"), parents.Length == 1 && parents[0] != StorageEngine.StorageIndex.NoParent ? ix.PathOf(parents[0]) : L.T("Several folders")));
        }

        d.Buttons.Add(new() { Label = L.T("Copy path"), Result = 2 });
        if (one != null && shell.CanShowProperties) d.Buttons.Add(new() { Label = L.T("Windows properties…"), Result = 1 });
        d.Buttons.Add(new() { Label = L.T("Close"), Primary = true, Result = 0 });
        var paths = ids.Select(i => ix.PathOf(i)).ToArray();
        d.Done = r =>
        {
            if (r == 1 && one != null) Host?.SystemProperties(one);
            else if (r == 2) { Host?.CopyText(string.Join(Environment.NewLine, paths)); Toast(paths.Length == 1 ? L.T("Path copied") : L.P(paths.Length, "{0} path copied|{0} paths copied")); }
        };
        dialogs.Add(d);
    }

    (long files, long folders) CountUnder(uint id)
    {
        long f = 0, d = 0;
        using var _ = ix!.ReadLock();
        var stack = new Stack<uint>();
        stack.Push(id);
        while (stack.Count > 0)
        {
            foreach (var k in ix.ChildIds(stack.Pop()))
            {
                if (ix.IsDir(k)) { d++; stack.Push(k); } else f++;
            }
        }
        return (f, d);
    }

    // ---------- keyboard ----------

    void DialogKey(Keys k)
    {
        var d = dialogs[^1];
        if (k == Keys.Escape) { Close(d, d.EscapeResult); return; }
        if (k == Keys.Enter) { Close(d, d.EnterResult); return; }
        if (!d.HasField) return;
        int lo = Math.Min(d.Caret, d.Anchor), hi = Math.Max(d.Caret, d.Anchor);
        switch (k)
        {
            case Keys.A when ctrl: d.Anchor = 0; d.Caret = d.Text.Length; break;
            case Keys.Left:
                if (!shift && lo != hi) d.Caret = d.Anchor = lo;
                else { d.Caret = ctrl ? WordLeft(d.Text, d.Caret) : Math.Max(0, d.Caret - 1); if (!shift) d.Anchor = d.Caret; }
                break;
            case Keys.Right:
                if (!shift && lo != hi) d.Caret = d.Anchor = hi;
                else { d.Caret = ctrl ? WordRight(d.Text, d.Caret) : Math.Min(d.Text.Length, d.Caret + 1); if (!shift) d.Anchor = d.Caret; }
                break;
            case Keys.Home: d.Caret = 0; if (!shift) d.Anchor = 0; break;
            case Keys.End: d.Caret = d.Text.Length; if (!shift) d.Anchor = d.Caret; break;
            case Keys.Back:
                if (lo != hi) Replace(d, "");
                else if (d.Caret > 0) { int from = ctrl ? WordLeft(d.Text, d.Caret) : d.Caret - 1; d.Anchor = from; Replace(d, ""); }
                break;
            case Keys.Delete:
                if (lo != hi) Replace(d, "");
                else if (d.Caret < d.Text.Length) { d.Anchor = ctrl ? WordRight(d.Text, d.Caret) : d.Caret + 1; Replace(d, ""); }
                break;
        }
    }

    void DialogText(string s)
    {
        var d = dialogs[^1];
        if (!d.HasField) return;
        var clean = new string(s.Where(ch => !char.IsControl(ch)).ToArray());
        if (clean.Length > 0) Replace(d, clean);
    }

    static void Replace(Dialog d, string with)
    {
        int lo = Math.Min(d.Caret, d.Anchor), hi = Math.Max(d.Caret, d.Anchor);
        d.Text = d.Text[..lo] + with + d.Text[hi..];
        d.Caret = d.Anchor = lo + with.Length;
        d.FieldError = null;
    }

    static int WordLeft(string s, int i)
    {
        while (i > 0 && !char.IsLetterOrDigit(s[i - 1])) i--;
        while (i > 0 && char.IsLetterOrDigit(s[i - 1])) i--;
        return i;
    }

    static int WordRight(string s, int i)
    {
        while (i < s.Length && !char.IsLetterOrDigit(s[i])) i++;
        while (i < s.Length && char.IsLetterOrDigit(s[i])) i++;
        return i;
    }

    // ---------- drawing ----------

    void DrawDialogs()
    {
        // The backdrop eases with the topmost dialog; only that one is drawn and live.
        float target = dialogs.Count > 0 ? 1 : 0;
        float bo = ui.Sp("dlgBack", 0, 380, 0.9f).To(target, dt);
        if (bo > 0.005f) P.Fill(new SKRect(0, 0, W, H), 0, new SKColor(0, 0, 0, (byte)(120 * Math.Clamp(bo, 0, 1))));
        if (dialogs.Count == 0) return;
        var d = dialogs[^1];
        ui.PointerOverUi = true;
        d.Opened = Math.Min(1, d.Opened + dt * 6);
        float o = 1 - (1 - d.Opened) * (1 - d.Opened);

        // Wide enough for every button (a mark's colour choices), within the window.
        float buttonsW = d.Buttons.Sum(b => Math.Max(84, P.Measure(b.Label, 12.5f, b.Primary) + 28) + 8) + 48;
        float w = Math.Min(W - 48, Math.Max(d.Rows.Count > 4 ? 560 : 480, buttonsW));
        float pad = 24, inner = w - pad * 2;
        var bodyLines = d.Body.Length > 0 ? d.Body.Split('\n').SelectMany(l => P.Wrap(l, inner, 12.5f)).ToList() : new List<string>();
        float labelW = d.Rows.Count > 0 ? d.Rows.Max(r => P.Measure(r.Label, 12)) + 18 : 0;
        var rowLines = d.Rows.Select(r => P.Wrap(r.Value, inner - labelW, 12)).ToList();

        float h = pad + 22 + 12;
        h += bodyLines.Count * 19 + (bodyLines.Count > 0 ? 8 : 0);
        h += rowLines.Sum(l => l.Count * 18 + 6) + (rowLines.Count > 0 ? 8 : 0);
        if (d.HasField) h += 18 + 38 + 22;
        if (d.SwitchLabel != null) h += 34;
        h += 36 + pad;
        h = Math.Min(h, H - 32);

        var r = new SKRect(W / 2 - w / 2, H / 2 - h / 2, W / 2 + w / 2, H / 2 + h / 2);
        float sc = 0.94f + 0.06f * o;
        P.C.Save();
        P.C.Scale(sc, sc, r.MidX, r.MidY);
        P.Glass(r, 20, Math.Clamp(o, 0, 1));
        P.C.Save();
        P.C.ClipRect(r);

        float x = r.Left + pad, y = r.Top + pad + 10;
        P.Text(P.Fit(d.Title, inner, 16, true), x, y, 16, Theme.Text, true);
        y += 26;
        foreach (var l in bodyLines) { P.Text(l, x, y, 12.5f, Theme.Dim); y += 19; }
        if (bodyLines.Count > 0) y += 8;
        for (int i = 0; i < d.Rows.Count; i++)
        {
            P.Text(d.Rows[i].Label, x, y, 12, Theme.Dim);
            foreach (var l in rowLines[i]) { P.Text(l, x + labelW, y, 12, Theme.Text); y += 18; }
            y += 6;
        }
        if (rowLines.Count > 0) y += 8;

        if (d.HasField) { DrawField(d, new SKRect(x, y, r.Right - pad, y + 18 + 38), ref y); }

        if (d.SwitchLabel != null)
        {
            var sr = new SKRect(x, y + 4, x + 38, y + 26);
            d.SwitchOn = ui.Switch("dlgSwitch", sr, d.SwitchOn);
            P.Text(d.SwitchLabel, sr.Right + 10, sr.MidY, 12, Theme.Text);
            y += 34;
        }

        // Buttons, right-aligned, primary last.
        float bx = r.Right - pad, by = r.Bottom - pad - 34;
        for (int i = d.Buttons.Count - 1; i >= 0; i--)
        {
            var b = d.Buttons[i];
            float bw = Math.Max(84, P.Measure(b.Label, 12.5f, b.Primary) + 28);
            var br = new SKRect(bx - bw, by, bx, by + 34);
            // A destructive action is red, never the pink accent, so it can't be mistaken for "OK".
            bool click = ui.Button("dlgb" + i, br, b.Label, primary: b.Primary && !b.Danger, danger: b.Danger);
            if (click) { Close(d, b.Result); break; }
            bx -= bw + 8;
        }
        P.C.Restore();
        P.C.Restore();
    }

    void DrawField(Dialog d, SKRect area, ref float y)
    {
        P.Text(d.FieldLabel, area.Left, y + 6, 12, Theme.Dim);
        var fr = new SKRect(area.Left, y + 18, area.Right, y + 18 + 36);
        bool hot = ui.Hot(fr);
        if (hot) ui.Cursor = 2;
        // The field has the focus while the dialog is open: a well with the accent ring (amber when the text is not valid).
        P.Well(fr, 10, hot ? 1 : 0, d.FieldError != null ? 0 : 1);
        if (d.FieldError != null) P.Stroke(new SKRect(fr.Left + 0.5f, fr.Top + 0.5f, fr.Right - 0.5f, fr.Bottom - 0.5f), 9.5f, Theme.Warn.A(0.85f), 1.4f);

        float tx = fr.Left + 12, size = 13;
        // Scroll the text so the caret stays visible.
        float caretX = P.Measure(d.Text[..d.Caret], size);
        float room = fr.Width - 24;
        float scroll = Math.Max(0, caretX - room + 4);
        if (hot && ui.Pressed)
        {
            // The caret goes to the character boundary nearest the click.
            int at = 0; float best = float.MaxValue;
            for (int i = 0; i <= d.Text.Length; i++)
            {
                float dx = Math.Abs(tx - scroll + P.Measure(d.Text[..i], size) - ui.Mx);
                if (dx < best) { best = dx; at = i; }
            }
            d.Caret = at; if (!shift) d.Anchor = at;
            if (ui.Double) { d.Anchor = WordLeft(d.Text, at); d.Caret = WordRight(d.Text, at); }
        }

        P.C.Save();
        P.C.ClipRect(new SKRect(fr.Left + 6, fr.Top, fr.Right - 6, fr.Bottom));
        int lo = Math.Min(d.Caret, d.Anchor), hi = Math.Max(d.Caret, d.Anchor);
        if (lo != hi)
        {
            float sx0 = tx - scroll + P.Measure(d.Text[..lo], size), sx1 = tx - scroll + P.Measure(d.Text[..hi], size);
            P.FillGradient(new SKRect(sx0, fr.MidY - 10, sx1, fr.MidY + 10), 3, Theme.Accent.A(0.45f), Theme.AccentTo.A(0.45f), horizontal: true);
        }
        ui.TypedText("dlgfield", d.Text, tx - scroll, fr.MidY, size, Theme.Text);
        ui.Caret("dlgfield", tx - scroll + caretX, fr.MidY, 18, Theme.AccentHot);
        P.C.Restore();
        y = fr.Bottom + 6;
        if (d.FieldError != null) P.Text(P.Fit(d.FieldError, area.Width, 11.5f), area.Left, y + 8, 11.5f, Theme.Warn);
        y += 22;
    }

    // ---------- headless helpers ----------

    public void DialogForShot(string kind) => Later(() =>
    {
        if (ix == null) return;
        switch (kind)
        {
            case "rename": BeginRename(); break;
            case "mark": AskMark(selected); break;
            case "delete": AskDeletePermanently(); break;
            case "properties": ShowProperties(); break;
            case "duplicate": Duplicate(); break;
            case "refused":
                _ = ResolveError(new FileOperation { CanUseAdmin = true }, ix.PathOf(selected), new UnauthorizedAccessException($"Access to the path '{ix.PathOf(selected)}' is denied."));
                break;
            case "conflict":
                {
                    var p = ix.PathOf(selected);
                    var t = DateTime.UtcNow;
                    _ = ResolveConflict(new FileOperation(), new Conflict(p, p, ix.IsDir(selected), (long)ix.Size[selected], t.AddDays(-1), ix.IsDir(selected), (long)ix.Size[selected] / 2 + 1, t.AddDays(-30)));
                    break;
                }
        }
    });
}
