// Explo, MIT License. See LICENSE.
using Explo.Core;
using Explo.Rendering;
using SkiaSharp;

namespace Explo.UI;

/// <summary>Settings overlay: General preferences and the About &amp; Credits page.</summary>
public sealed partial class Stage
{
    bool settingsOpen;
    int settingsTab;
    float aboutScroll, aboutScrollTarget, aboutContentH;
    float generalScroll, generalScrollTarget, generalContentH;

    public void OpenSettings(int tab) { lock (Sync) { settingsOpen = true; settingsTab = tab; } Host?.Frame(); }

    void DrawSettings()
    {
        float o = ui.Sp("settingsOpen", 0, 380, 0.9f).To(settingsOpen ? 1 : 0, dt);
        if (o < 0.005f) return;
        ui.PointerOverUi = true;
        P.Fill(new SKRect(0, 0, W, H), 0, new SKColor(0, 0, 0, (byte)(130 * Math.Clamp(o, 0, 1))));

        float cw = Math.Min(W - 48, 860), ch = Math.Min(H - 48, 640);
        var r = new SKRect(W / 2 - cw / 2, H / 2 - ch / 2, W / 2 + cw / 2, H / 2 + ch / 2);
        float sc = 0.94f + 0.06f * o;
        P.C.Save();
        P.C.Scale(sc, sc, r.MidX, r.MidY);
        P.Glass(r, 22, Math.Clamp(o, 0, 1));

        // Clicking the dim backdrop closes the overlay.
        if (ui.Pressed && !r.Contains(ui.Mx, ui.My)) settingsOpen = false;

        // Sidebar
        float sx = r.Left + 18, sy = r.Top + 22;
        P.Text(L.T("Settings"), sx, sy + 6, 17, Theme.Text, true);
        sy += 36;
        string[] tabs = { L.T("General"), L.T("About") };
        for (int i = 0; i < tabs.Length; i++)
        {
            var tr = new SKRect(sx - 6, sy, r.Left + 180, sy + 34);
            bool hot = ui.Hot(tr);
            if (hot) ui.Cursor = 1;
            if (hot && ui.Pressed) ui.Active = "tab" + i;
            if (ui.Active == "tab" + i && ui.Released && hot) settingsTab = i;
            float on = ui.Sp("tab" + i, settingsTab == i ? 1 : 0, 520, 0.85f).To(settingsTab == i ? 1 : 0, dt);
            if (hot && on < 0.99f) P.Fill(tr, 10, Theme.CtlHot.A(0.6f * (1 - on)));
            P.Highlight(tr, 10, on);
            P.Text(tabs[i], tr.Left + 12, tr.MidY, 13, Theme.Mix(Theme.Dim, Theme.Text, Math.Max(on, hot ? 0.6f : 0)), on > 0.5f);
            sy += 40;
        }
        if (ui.Button("closeSettings", new SKRect(sx - 6, r.Bottom - 52, r.Left + 180, r.Bottom - 18), L.T("Close"))) settingsOpen = false;
        P.Line(r.Left + 196, r.Top + 18, r.Left + 196, r.Bottom - 18, Theme.Line.A(0.7f));

        var content = new SKRect(r.Left + 216, r.Top + 18, r.Right - 22, r.Bottom - 18);
        P.C.Save();
        // Clip at the divider and the card's inner edge, not at the content's own edge: the logo's glow at the
        // top left of About was cut off in straight lines there.
        P.C.ClipRect(new SKRect(r.Left + 198, r.Top + 4, r.Right - 4, r.Bottom - 4));
        if (settingsTab == 0) DrawGeneral(content); else DrawAbout(content);
        P.C.Restore();
        P.C.Restore();
    }

    void DrawGeneral(SKRect r)
    {
        // Wheel scrolls the page (eased), as on About.
        if (r.Contains(ui.Mx, ui.My) && wheel != 0) { generalScrollTarget -= wheel * 60; wheel = 0; }
        generalScrollTarget = Math.Clamp(generalScrollTarget, 0, Math.Max(0, generalContentH - r.Height));
        generalScroll = ui.Sp("generalScroll").To(generalScrollTarget, dt);
        float y = r.Top + 18 - generalScroll, x = r.Left, top = y;
        P.Text(L.T("General"), x, y, 20, Theme.Text, true);
        y += 40;
        bool Row(string id, string title, string hint, bool value)
        {
            P.Text(title, x, y, 13.5f, Theme.Text, true);
            bool v = ui.Switch(id, new SKRect(r.Right - 52, y - 4, r.Right - 8, y + 20), value);
            Hint(hint, r.Right - 70 - x);
            return v;
        }
        // The hint under a setting, wrapped short of the control on the right (translations run longer).
        void Hint(string hint, float width)
        {
            var lines = P.Wrap(hint, width, 11.5f);
            for (int i = 0; i < lines.Count; i++) P.Text(lines[i], x, y + 19 + i * 16, 11.5f, Theme.Dim);
            y += 56 + (lines.Count - 1) * 16;
        }
        y = DrawLanguage(r, x, y);
        State.ColorByType = Row("sw.color", L.T("Colour files by type"), L.T("Images, video, documents, code… each get a hue on the map."), State.ColorByType);
        State.InertialPan = Row("sw.inertia", L.T("Inertial panning"), L.T("The map keeps gliding briefly after you let go."), State.InertialPan);
        State.PreferNativeEngine = Row("sw.native", L.T("Use the native storage engine"), L.T("Fast NTFS indexing on Windows. Applies to the next scan."), State.PreferNativeEngine);
        State.KeepTimeline = Row("sw.timeline", L.T("Keep a size history"), L.T("A small snapshot of folder sizes after each scan (at most hourly), for the disk timeline."), State.KeepTimeline);
        bool keep = Row("sw.maps", L.T("Keep the last scan"), L.T("A large map opens at once from its last finished scan while the disk is checked again. File names and sizes are kept in Explo's own folder; switching it off deletes them."), State.KeepSnapshots);
        if (keep != State.KeepSnapshots) { State.KeepSnapshots = keep; if (!keep) { var store = Maps; Task.Run(store.Clear); } }
        P.Text(L.T("Delete animation"), x, y, 13.5f, Theme.Text, true);
        State.DeleteAnimation = ui.Segments("seg.delete", new SKRect(r.Right - 230, y - 6, r.Right - 8, y + 22), new[] { L.T("Shredder"), L.T("Fade"), L.T("None") }, Math.Clamp(State.DeleteAnimation, 0, 2));
        Hint(ReducedMotion && State.DeleteAnimation == 0 ? L.T("The system asks for less motion: items fade instead.") : L.T("Deleted items go through a paper shredder, fade, or just go."), r.Right - 250 - x);
        if (OperatingSystem.IsWindows())
            State.AlwaysAdmin = Row("sw.admin", L.T("Run as administrator"),
                (shell.IsElevated ? L.T("Now running as administrator.") : L.T("Now running with normal rights."))
                + " " + L.T("Not needed for everyday use: a fast drive scan or a refused file task asks for the rights on its own. Applies at the next start. Files can't be dragged in from Explorer while Explo runs as administrator."),
                State.AlwaysAdmin);
        State.CheckUpdates = Row("sw.updates", L.T("Check for updates"),
            L.T("Once a day Explo asks GitHub for a newer release and offers to install it. Nothing about you is sent.")
            + (UpdateStatus.Length > 0 ? " " + UpdateStatus : ""), State.CheckUpdates);
        SetWatching(Row("sw.watch", L.T("Watch for changes"), L.F("Files added, renamed or deleted by any program appear on the map at once. Now: {0}.", WatchStatus()), State.WatchChanges));

        y += 6;
        P.Text(L.T("STORAGE ENGINE"), x, y, 10.5f, Theme.Dim, true);
        y += 22;
        foreach (var b in indexer.Backends)
        {
            P.Circle(x + 5, y, 4, b.CanScan(scanRoot ?? ExploPaths.DefaultRoot) ? Theme.Ok : Theme.Dim);
            P.Text(b.Name, x + 18, y, 12.5f, Theme.Text);
            y += 22;
        }
        y += 14;
        P.Text(L.T("SHORTCUTS"), x, y, 10.5f, Theme.Dim, true);
        y += 22;
        foreach (var (k, d) in new[]
        {
            (L.T("Wheel"), L.T("zoom at the cursor")), (L.T("Drag / right-drag"), L.T("pan")), (L.T("Click / double-click"), L.T("select / fly in or open")),
            ("F, Home, Backspace", L.T("fit selection, fit all, go up")), (L.F("{0} or {1}", "/", "Ctrl+F"), L.F("search (filters: {0})", "size:, type:, dm:, content:…")), ("↑ ↓, Enter, Ctrl+Enter", L.T("pick a result, go to it, open it")), ("Ctrl+B", L.T("spaces: workspaces, places, marks")), ("Ctrl+K, Ctrl+Shift+P", L.T("command palette")), ("Ctrl+O, F5", L.T("open folder, rescan")),
            ("Ctrl+C / X / V, Ctrl+D", L.T("copy / cut / paste, duplicate")), ("F2, Ctrl+Shift+N", L.T("rename, new folder")),
            ("Del / Shift+Del, Ctrl+Z", L.F("{0} / delete permanently, undo", Bin)), (L.T("Ctrl / Shift+click, box drag"), L.T("select several")),
            (L.T("Right-click, Alt+Enter"), L.T("menu, properties")), ("Ctrl+, / F1", L.T("settings / about")), ("F11", L.T("full screen")), (L.F("{0} to {1}", 1, 8), L.T("views: map, classic, tiles, bubbles, sunburst, flame, tree, city")),
            ("Space", L.T("Quick Look (arrows: previous / next, Esc: close)")), ("Ctrl+T, Ctrl+W", L.T("duplicate tab, close tab")), ("Ctrl+Tab, Ctrl+Shift+Tab", L.T("next / previous tab")),
            (L.F("{0}, drag the divider", "Ctrl+\\"), L.T("split view")), (L.T("Drag a tab, middle-click"), L.T("reorder, close")),
        })
        {
            P.Text(P.Fit(k, 182, 12), x, y, 12, Theme.Text);
            P.Text(d, x + 190, y, 12, Theme.Dim);
            y += 20;
        }
        generalContentH = y - top + 10;
    }

    /// <summary>Settings → General → Language: one chip per language in its own name, and "System".</summary>
    float DrawLanguage(SKRect r, float x, float y)
    {
        P.Text(L.T("Language"), x, y, 13.5f, Theme.Text, true);
        string sys = L.Resolve(System.Globalization.CultureInfo.CurrentUICulture.Name);
        string sysName = L.Languages.First(l => l.Code == sys).Native;
        P.Text(L.F("The interface language. System uses the language of your system: now {0}.", sysName), x, y + 19, 11.5f, Theme.Dim);
        y += 40;
        float cx = x, chipH = 28, gap = 6;
        void Chip(string code, string label)
        {
            float w = P.Measure(label, 12) + 26;
            if (cx + w > r.Right - 8) { cx = x; y += chipH + gap; }
            bool on = State.Language == code;
            if (ui.Button("lang." + (code.Length == 0 ? "system" : code), new SKRect(cx, y, cx + w, y + chipH), label, on, size: 12) && !on)
            {
                State.Language = code;
                L.Use(code);
            }
            cx += w + gap;
        }
        Chip("", L.T("System"));
        foreach (var l in L.Languages) Chip(l.Code, l.Native);
        return y + chipH + 30;
    }

    void DrawAbout(SKRect r)
    {
        // Wheel scrolls the page (eased).
        if (r.Contains(ui.Mx, ui.My) && wheel != 0) { aboutScrollTarget -= wheel * 60; wheel = 0; }
        aboutScrollTarget = Math.Clamp(aboutScrollTarget, 0, Math.Max(0, aboutContentH - r.Height));
        aboutScroll = ui.Sp("aboutScroll").To(aboutScrollTarget, dt);
        float x = r.Left, w = r.Width - 8;
        float y = r.Top + 10 - aboutScroll, top = y;

        // Identity
        DrawLogo(x + 34, y + 34, 64);
        P.Text(AppInfo.Name, x + 84, y + 22, 26, Theme.Text, true);
        P.Text(AppInfo.TaglineText, x + 84, y + 50, 12.5f, Theme.Dim);
        y += 88;

        void KV(string k, string v) { P.Text(k, x, y, 12, Theme.Dim); P.Text(v, x + 120, y, 12, Theme.Text); y += 20; }
        KV(L.T("Version"), AppInfo.Version);
        y = DrawUpdateRow(x + 120, y + 6) - 4;
        KV(L.T("Build"), AppInfo.Build);
        KV(L.T("Commit"), AppInfo.Commit);
        KV(L.T("Platform"), $"{PlatformServices.Name} · .NET {Environment.Version}");
        P.Text(L.T("Repository"), x, y, 12, Theme.Dim);
        if (AppInfo.RepositoryUrl is { } repo) { if (ui.Link("repo", x + 120, y, repo)) shell.Open(repo); }
        else P.Text(L.T("not published yet"), x + 120, y, 12, Theme.Text);
        y += 32;

        void Section(string title) { P.Text(title.ToUpperInvariant(), x, y, 10.5f, Theme.Accent, true); y += 22; }
        void Para(string text, SKColor col, float size = 12)
        {
            foreach (var line in P.Wrap(text, w, size)) { P.Text(line, x, y, size, col); y += size + 6; }
            y += 4;
        }

        Section(L.T("Explo Development Team"));
        if (Credits.ExploTeam.Count == 0) Para(L.T("Explo contributors. No contributions recorded yet; see CONTRIBUTORS.md."), Theme.Text);
        else foreach (var c in Credits.ExploTeam) { if (ui.Link("team" + c.Login, x, y, "@" + c.Login)) shell.Open(c.Profile); y += 20; }
        y += 12;

        Section(L.T("Original Project Authors"));
        Para(L.T("Explo is built on code from these MIT-licensed projects. Their authors are credited for their original work; they are not part of the Explo team and have not endorsed Explo."), Theme.Dim, 11.5f);
        y += 4;
        int n = Credits.Upstream.Count;
        float gap = 12, cardW = (w - gap * (n - 1)) / n, cardH = 0;
        // Measure the tallest card so the row lines up.
        foreach (var p in Credits.Upstream) cardH = Math.Max(cardH, 120 + P.Wrap(p.UsedText, cardW - 28, 11.5f).Count * 17);
        for (int i = 0; i < n; i++)
        {
            var p = Credits.Upstream[i];
            var cr = new SKRect(x + i * (cardW + gap), y, x + i * (cardW + gap) + cardW, y + cardH);
            bool hot = ui.Hot(cr);
            float h = ui.Sp("card" + i).To(hot ? 1 : 0, dt);
            P.Glow(cr, 14, 20, 6, new SKColor(0, 0, 0, (byte)(70 + 50 * h)));
            P.Fill(cr, 14, Theme.Mix(Theme.Card, Theme.CtlHot, 0.3f * h));
            P.Stroke(cr, 14, Theme.Mix(new SKColor(255, 255, 255, 24), Theme.Accent.A(0.6f), h));
            float cx = cr.Left + 14, cy = cr.Top + 24;
            P.Text(p.Name, cx, cy, 15, Theme.Text, true);
            P.Text("v" + p.Version, cr.Right - 14, cy, 11, Theme.Dim, false, 1);
            cy += 20;
            P.Text(L.F("by {0}", p.Owner), cx, cy, 12, Theme.Dim);
            cy += 22;
            foreach (var line in P.Wrap(p.UsedText, cardW - 28, 11.5f)) { P.Text(line, cx, cy, 11.5f, Theme.Text.A(0.9f)); cy += 17; }
            cy = cr.Bottom - 40;
            P.Text(L.F("{0} License", p.License), cx, cy, 11, Theme.Dim);
            if (ui.Link("gh" + i, cx, cr.Bottom - 20, p.Repository.Replace("https://", ""), 11)) shell.Open(p.Repository);
        }
        y += cardH + 24;

        Section(L.T("Upstream Contributors"));
        Para(L.T("From the public GitHub contributor lists of each repository. Accounts without a GitHub profile are not named."), Theme.Dim, 11.5f);
        foreach (var p in Credits.Upstream)
        {
            P.Text(p.Name, x, y, 12.5f, Theme.Text, true);
            y += 20;
            foreach (var c in p.Contributors)
            {
                if (ui.Link($"c{p.Name}{c.Login}", x + 14, y, "@" + c.Login)) shell.Open(c.Profile);
                P.Text(L.P(c.Commits, "{0} commit · {1}|{0} commits · {1}", c.NoteText), x + 150, y, 11.5f, Theme.Dim);
                y += 19;
            }
            y += 6;
        }
        y += 10;

        Section(L.T("Third-party Libraries"));
        foreach (var l in Credits.Libraries)
        {
            P.Text(l.Name, x, y, 12, Theme.Text);
            P.Text(l.Version, x + 170, y, 11.5f, Theme.Dim);
            P.Text(l.License, x + 250, y, 11.5f, Theme.Dim);
            P.Text(P.Fit(l.UseText, w - 400, 11.5f), x + 400, y, 11.5f, Theme.Dim);
            y += 20;
        }
        y += 16;

        Section(L.T("Open-source Licenses"));
        Para(L.F("Explo is released under the {0} License. Chop, WarpTree and UltraExplorer are MIT-licensed; their license texts and all third-party notices ship in the licenses folder and THIRD-PARTY-NOTICES.md.", Credits.ExploLicense), Theme.Text);
        var licDir = Path.Combine(AppContext.BaseDirectory, "licenses");
        if (Directory.Exists(licDir) && ui.Button("openLicenses", new SKRect(x, y, x + 170, y + 30), L.T("Open licenses folder"))) shell.Open(licDir);
        if (Directory.Exists(licDir)) y += 42;
        y += 8;

        Section(L.T("Copyright Notices"));
        P.Text(Credits.ExploCopyright, x, y, 12, Theme.Text); y += 20;
        foreach (var p in Credits.Upstream) { P.Text($"{p.Name}: {p.Copyright}", x, y, 12, Theme.Text); y += 20; }
        y += 20;

        aboutContentH = y - top + 10;
    }
}
