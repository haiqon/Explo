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
        P.Text("Settings", sx, sy + 6, 17, Theme.Text, true);
        sy += 36;
        string[] tabs = { "General", "About" };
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
        if (ui.Button("closeSettings", new SKRect(sx - 6, r.Bottom - 52, r.Left + 180, r.Bottom - 18), "Close")) settingsOpen = false;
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
        P.Text("General", x, y, 20, Theme.Text, true);
        y += 40;
        bool Row(string id, string title, string hint, bool value)
        {
            P.Text(title, x, y, 13.5f, Theme.Text, true);
            P.Text(hint, x, y + 19, 11.5f, Theme.Dim);
            bool v = ui.Switch(id, new SKRect(r.Right - 52, y - 4, r.Right - 8, y + 20), value);
            y += 56;
            return v;
        }
        State.ColorByType = Row("sw.color", "Colour files by type", "Images, video, documents, code… each get a hue on the map.", State.ColorByType);
        State.InertialPan = Row("sw.inertia", "Inertial panning", "The map keeps gliding briefly after you let go.", State.InertialPan);
        State.PreferNativeEngine = Row("sw.native", "Use the native storage engine", "Fast NTFS indexing on Windows. Applies to the next scan.", State.PreferNativeEngine);
        State.KeepTimeline = Row("sw.timeline", "Keep a size history", "A small snapshot of folder sizes after each scan (at most hourly), for the disk timeline.", State.KeepTimeline);
        P.Text("Delete animation", x, y, 13.5f, Theme.Text, true);
        P.Text(ReducedMotion && State.DeleteAnimation == 0 ? "The system asks for less motion: items fade instead." : "Deleted items go through a paper shredder, fade, or just go.", x, y + 19, 11.5f, Theme.Dim);
        State.DeleteAnimation = ui.Segments("seg.delete", new SKRect(r.Right - 230, y - 6, r.Right - 8, y + 22), new[] { "Shredder", "Fade", "None" }, Math.Clamp(State.DeleteAnimation, 0, 2));
        y += 56;
        SetWatching(Row("sw.watch", "Watch for changes", "Files added, renamed or deleted by any program appear on the map at once. Now: " + WatchStatus() + ".", State.WatchChanges));

        y += 6;
        P.Text("STORAGE ENGINE", x, y, 10.5f, Theme.Dim, true);
        y += 22;
        foreach (var b in indexer.Backends)
        {
            P.Circle(x + 5, y, 4, b.CanScan(scanRoot ?? ExploPaths.DefaultRoot) ? Theme.Ok : Theme.Dim);
            P.Text(b.Name, x + 18, y, 12.5f, Theme.Text);
            y += 22;
        }
        y += 14;
        P.Text("SHORTCUTS", x, y, 10.5f, Theme.Dim, true);
        y += 22;
        foreach (var (k, d) in new[]
        {
            ("Wheel", "zoom at the cursor"), ("Drag / right-drag", "pan"), ("Click / double-click", "select / fly in or open"),
            ("F, Home, Backspace", "fit selection, fit all, go up"), ("/ or Ctrl+F", "search (filters: size:, type:, dm:, content:…)"), ("↑ ↓, Enter, Ctrl+Enter", "pick a result, go to it, open it"), ("Ctrl+B", "spaces: workspaces, places, marks"), ("Ctrl+K, Ctrl+Shift+P", "command palette"), ("Ctrl+O, F5", "open folder, rescan"),
            ("Ctrl+C / X / V, Ctrl+D", "copy / cut / paste, duplicate"), ("F2, Ctrl+Shift+N", "rename, new folder"),
            ("Del / Shift+Del, Ctrl+Z", $"{Bin} / delete permanently, undo"), ("Ctrl / Shift+click, box drag", "select several"),
            ("Right-click, Alt+Enter", "menu, properties"), ("Ctrl+, / F1", "settings / about"), ("F11", "full screen"), ("1 to 8", "views: map, classic, tiles, bubbles, sunburst, flame, tree, city"),
            ("Space", "Quick Look (arrows: previous / next, Esc: close)"), ("Ctrl+T, Ctrl+W", "duplicate tab, close tab"), ("Ctrl+Tab, Ctrl+Shift+Tab", "next / previous tab"),
            (@"Ctrl+\, drag the divider", "split view"), ("Drag a tab, middle-click", "reorder, close"),
        })
        {
            P.Text(k, x, y, 12, Theme.Text);
            P.Text(d, x + 190, y, 12, Theme.Dim);
            y += 20;
        }
        generalContentH = y - top + 10;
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
        P.Text(AppInfo.Tagline, x + 84, y + 50, 12.5f, Theme.Dim);
        y += 88;

        void KV(string k, string v) { P.Text(k, x, y, 12, Theme.Dim); P.Text(v, x + 120, y, 12, Theme.Text); y += 20; }
        KV("Version", AppInfo.Version);
        KV("Build", AppInfo.Build);
        KV("Commit", AppInfo.Commit);
        KV("Platform", $"{PlatformServices.Name} · .NET {Environment.Version}");
        P.Text("Repository", x, y, 12, Theme.Dim);
        if (AppInfo.RepositoryUrl is { } repo) { if (ui.Link("repo", x + 120, y, repo)) shell.Open(repo); }
        else P.Text("not published yet", x + 120, y, 12, Theme.Text);
        y += 32;

        void Section(string title) { P.Text(title.ToUpperInvariant(), x, y, 10.5f, Theme.Accent, true); y += 22; }
        void Para(string text, SKColor col, float size = 12)
        {
            foreach (var line in P.Wrap(text, w, size)) { P.Text(line, x, y, size, col); y += size + 6; }
            y += 4;
        }

        Section("Explo Development Team");
        if (Credits.ExploTeam.Count == 0) Para("Explo contributors. No contributions recorded yet; see CONTRIBUTORS.md.", Theme.Text);
        else foreach (var c in Credits.ExploTeam) { if (ui.Link("team" + c.Login, x, y, "@" + c.Login)) shell.Open(c.Profile); y += 20; }
        y += 12;

        Section("Original Project Authors");
        Para("Explo is built on code from these MIT-licensed projects. Their authors are credited for their original work; "
           + "they are not part of the Explo team and have not endorsed Explo.", Theme.Dim, 11.5f);
        y += 4;
        int n = Credits.Upstream.Count;
        float gap = 12, cardW = (w - gap * (n - 1)) / n, cardH = 0;
        // Measure the tallest card so the row lines up.
        foreach (var p in Credits.Upstream) cardH = Math.Max(cardH, 120 + P.Wrap(p.Used, cardW - 28, 11.5f).Count * 17);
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
            P.Text("by " + p.Owner, cx, cy, 12, Theme.Dim);
            cy += 22;
            foreach (var line in P.Wrap(p.Used, cardW - 28, 11.5f)) { P.Text(line, cx, cy, 11.5f, Theme.Text.A(0.9f)); cy += 17; }
            cy = cr.Bottom - 40;
            P.Text($"{p.License} License", cx, cy, 11, Theme.Dim);
            if (ui.Link("gh" + i, cx, cr.Bottom - 20, p.Repository.Replace("https://", ""), 11)) shell.Open(p.Repository);
        }
        y += cardH + 24;

        Section("Upstream Contributors");
        Para("From the public GitHub contributor lists of each repository. Accounts without a GitHub profile are not named.", Theme.Dim, 11.5f);
        foreach (var p in Credits.Upstream)
        {
            P.Text(p.Name, x, y, 12.5f, Theme.Text, true);
            y += 20;
            foreach (var c in p.Contributors)
            {
                if (ui.Link($"c{p.Name}{c.Login}", x + 14, y, "@" + c.Login)) shell.Open(c.Profile);
                P.Text($"{c.Commits} commits · {c.Note}", x + 150, y, 11.5f, Theme.Dim);
                y += 19;
            }
            y += 6;
        }
        y += 10;

        Section("Third-party Libraries");
        foreach (var l in Credits.Libraries)
        {
            P.Text(l.Name, x, y, 12, Theme.Text);
            P.Text(l.Version, x + 170, y, 11.5f, Theme.Dim);
            P.Text(l.License, x + 250, y, 11.5f, Theme.Dim);
            P.Text(P.Fit(l.Use, w - 400, 11.5f), x + 400, y, 11.5f, Theme.Dim);
            y += 20;
        }
        y += 16;

        Section("Open-source Licenses");
        Para($"Explo is released under the {Credits.ExploLicense} License. Chop, WarpTree and UltraExplorer are MIT-licensed; "
           + "their license texts and all third-party notices ship in the licenses folder and THIRD-PARTY-NOTICES.md.", Theme.Text);
        var licDir = Path.Combine(AppContext.BaseDirectory, "licenses");
        if (Directory.Exists(licDir) && ui.Button("openLicenses", new SKRect(x, y, x + 170, y + 30), "Open licenses folder")) shell.Open(licDir);
        if (Directory.Exists(licDir)) y += 42;
        y += 8;

        Section("Copyright Notices");
        P.Text(Credits.ExploCopyright, x, y, 12, Theme.Text); y += 20;
        foreach (var p in Credits.Upstream) { P.Text($"{p.Name}: {p.Copyright}", x, y, 12, Theme.Text); y += 20; }
        y += 20;

        aboutContentH = y - top + 10;
    }
}
