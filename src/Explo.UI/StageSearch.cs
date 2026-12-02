// Explo, MIT License. See LICENSE.
// Results ranked and highlighted the way UltraExplorer's search shows them
//   (https://github.com/So2K/UltraExplorer, src/UltraExplorer/Services/Search/SearchQuery.cs Highlights,
//   SearchRanking.cs). Copyright (c) 2026 UltraExplorer contributors, MIT License.

using Explo.Animation;
using Explo.Rendering;
using Explo.Search;
using SkiaSharp;

namespace Explo.UI;

/// <summary>
/// Advanced search: the query language of <see cref="SearchQuery"/>, a results panel above the dock (filters
/// as chips, highlighted names, folder, size; ↑ ↓ Enter, Ctrl+Enter opens), progress while dates or contents
/// are checked on disk, recent searches and the syntax when the box is empty.
/// </summary>
public sealed partial class Stage
{
    const float ResultRow = 32, ResultsHead = 34, ResultsFoot = 28;
    const int ResultsShown = 500;

    void SetQuery(string q)
    {
        query = q;
        searchCts?.Cancel();
        cur.resultSel = 0; cur.resultScroll = 0;
        cur.searchProgress = (0, 0);
        var parsed = cur.parsedQuery = q.Trim().Length == 0 ? null : SearchQuery.Parse(q);
        if (search == null || parsed == null || parsed.IsEmpty)
        {
            searchHits.Clear(); searchResults.Clear(); searchBusy = false; cur.searchNote = parsed?.Errors.Count > 0 ? NotUnderstood + string.Join(", ", parsed.Errors) : null;
            return;
        }
        var cts = searchCts = new CancellationTokenSource();
        var s = search;
        searchBusy = true;
        var pane = cur;
        uint here = ix == null ? 0 : ix.IsDir(selected) ? selected : ix.Parent[selected];
        if (ix != null && !ix.IsAlive(here)) here = 0;
        Task.Run(() =>
        {
            try
            {
                var result = s.Search(parsed, here, cts.Token, (done, total) => { pane.searchProgress = (done, total); Host?.Frame(); });
                Later(pane, () =>
                {
                    if (cts != searchCts) return;
                    searchHits.Clear(); foreach (var id in result.Hits) searchHits.Add(id);
                    searchResults = result.Hits.Take(ResultsShown).ToList();
                    cur.searchNote = result.Note;
                    searchBusy = false;
                });
            }
            catch (OperationCanceledException) { }
        });
    }

    /// <summary>Remembers a search that was used (a result revealed or opened), newest first.</summary>
    void RememberSearch()
    {
        var q = query.Trim();
        if (q.Length == 0) return;
        State.RecentSearches.RemoveAll(s => s == q);
        State.RecentSearches.Insert(0, q);
        if (State.RecentSearches.Count > 12) State.RecentSearches.RemoveRange(12, State.RecentSearches.Count - 12);
    }

    void SearchIn(uint folder)
    {
        if (ix == null) return;
        var path = ix.PathOf(folder).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        searchFocus = true;
        SetQuery($"path:\"{path}\" ");
    }

    /// <summary>Keys while the search box has focus. True when handled.</summary>
    bool SearchKey(Keys k)
    {
        int n = searchResults.Count;
        switch (k)
        {
            case Keys.Escape: if (query.Length > 0) SetQuery(""); else searchFocus = false; return true;
            case Keys.Back: if (query.Length > 0) SetQuery(ctrl ? "" : query[..^1]); return true;
            case Keys.Down: if (n > 0) cur.resultSel = Math.Min(n - 1, cur.resultSel + 1); KeepResultVisible(); return true;
            case Keys.Up: if (n > 0) cur.resultSel = Math.Max(0, cur.resultSel - 1); KeepResultVisible(); return true;
            case Keys.PageDown: if (n > 0) cur.resultSel = Math.Min(n - 1, cur.resultSel + 10); KeepResultVisible(); return true;
            case Keys.PageUp: if (n > 0) cur.resultSel = Math.Max(0, cur.resultSel - 10); KeepResultVisible(); return true;
            case Keys.Enter:
                if (n > 0)
                {
                    var id = searchResults[Math.Clamp(cur.resultSel, 0, n - 1)];
                    RememberSearch();
                    if (ctrl && ix != null && !ix.IsDir(id)) OpenFile(ix.PathOf(id));
                    else Reveal(id);
                }
                return true;
        }
        return false;
    }

    int VisibleResultRows => Math.Max(1, (int)((resultsR.Height - ResultsHead - ResultsFoot - 8) / ResultRow));

    void KeepResultVisible()
    {
        int rows = VisibleResultRows;
        if (cur.resultSel < cur.resultScroll) cur.resultScroll = cur.resultSel;
        if (cur.resultSel >= cur.resultScroll + rows) cur.resultScroll = cur.resultSel - rows + 1;
    }

    void LayoutResults()
    {
        resultsR = SKRect.Empty;
        if (!searchFocus) return;
        float w = Math.Min(W - 40, 640);
        float maxH = Math.Max(160, dockR.Top - 10 - 120);
        float h;
        if (query.Trim().Length == 0)
            h = Math.Min(maxH, 46 + 24 * Math.Min(6, State.RecentSearches.Count) + (State.RecentSearches.Count > 0 ? 30 : 0) + 22 * SyntaxHelp.Length + 20);
        else
        {
            int rows = Math.Max(1, Math.Min(12, searchResults.Count));
            h = Math.Min(maxH, ResultsHead + ResultsFoot + 8 + rows * ResultRow);
        }
        resultsR = new SKRect(dockR.MidX - w / 2, dockR.Top - 10 - h, dockR.MidX + w / 2, dockR.Top - 10);
        ui.Block(resultsR);
    }

    // Built when drawn, so the explanations follow the interface language (the examples are syntax and stay as they are).
    static (string Example, string What)[] SyntaxHelp => new (string, string)[]
    {
        ("report 2026", L.T("all words in the name")),
        ("\"two words\"   a|b   !tmp", L.T("phrase · either · not")),
        ("*.jpg   ext:png;gif   file:   folder:", L.T("patterns, extensions, kind")),
        ("size:>100mb   size:huge   type:video", L.T("size and type, from the index")),
        ("dm:today   dm:last7days   dm:older1year", L.T("modified / created (read from disk)")),
        ("content:\"TODO\"   regex:^IMG_\\d+", L.T("inside text files · name pattern")),
        ("path:docs\\   depth:<=2   sort:size", L.T("path, depth, order")),
    };

    /// <summary>A search note in the interface language. Notes are kept in English (they are matched by their start).</summary>
    static string NoteText(string note) =>
        note.StartsWith(NotUnderstood) ? L.F("Not understood: {0}", note[NotUnderstood.Length..]) : note switch
        {
            "largest first" => L.T("largest first"),
            "by name" => L.T("by name"),
            "newest first" => L.T("newest first"),
            "best matches first" => L.T("best matches first"),
            "Dates and contents can't be searched inside an archive: extract it first." => L.T("Dates and contents can't be searched inside an archive: extract it first."),
            _ when note.StartsWith("more than ") && note.EndsWith(" matches: largest first") => L.F("more than {0} matches: largest first", note["more than ".Length..^" matches: largest first".Length]),
            _ => L.T(note),
        };
    const string NotUnderstood = "Not understood: ";

    void DrawResults()
    {
        var r = resultsR;
        P.Glass(r, 14);
        if (query.Trim().Length == 0) { DrawSearchHelp(r); return; }
        if (ix == null) return;

        // Filters as chips: what the box understood.
        float cx = r.Left + 12, cy = r.Top + ResultsHead / 2 + 2;
        var q = cur.parsedQuery;
        if (q != null)
        {
            foreach (var chip in q.Describe().Append(q.Sort != SearchSort.Relevance ? "sort: " + q.Sort.ToString().ToLowerInvariant() : null).Where(c => c != null).Take(8))
            {
                float tw = P.Measure(chip!, 11) + 16;
                if (cx + tw > r.Right - 12) break;
                var cr = new SKRect(cx, cy - 10, cx + tw, cy + 10);
                P.FillGradient(cr, 10, Theme.Accent.A(0.26f), Theme.AccentTo.A(0.20f), horizontal: true);
                P.Stroke(new SKRect(cr.Left + 0.5f, cr.Top + 0.5f, cr.Right - 0.5f, cr.Bottom - 0.5f), 9.5f, Theme.Accent.A(0.35f), 1);
                P.Text(chip, cr.MidX, cr.MidY, 11, Theme.Text, false, 0);
                cx += tw + 6;
            }
            foreach (var e in q.Errors.Take(3))
            {
                var label = "? " + e;
                float tw = P.Measure(label, 11) + 16;
                if (cx + tw > r.Right - 12) break;
                var cr = new SKRect(cx, cy - 10, cx + tw, cy + 10);
                P.Fill(cr, 10, Theme.Warn.A(0.18f));
                P.Text(label, cr.MidX, cr.MidY, 11, Theme.Warn, false, 0);
                cx += tw + 6;
            }
        }

        var list = new SKRect(r.Left + 6, r.Top + ResultsHead, r.Right - 6, r.Bottom - ResultsFoot);
        int n = searchResults.Count, rows = VisibleResultRows;
        if (ui.Hot(r) && ui.Wheel != 0 && n > rows)
        {
            cur.resultScroll = Math.Clamp(cur.resultScroll - Math.Sign(ui.Wheel) * 3, 0, n - rows);
            ui.Wheel = 0;
        }
        cur.resultScroll = Math.Clamp(cur.resultScroll, 0, Math.Max(0, n - rows));
        if (n == 0)
        {
            string msg = searchBusy ? (cur.searchProgress.total > 0 ? L.F("Checking on disk… {0:N0} of {1:N0}", cur.searchProgress.done, cur.searchProgress.total) : L.T("Searching…"))
                                    : cur.searchNote?.StartsWith("Not understood") == true || cur.searchNote?.StartsWith("Dates") == true ? NoteText(cur.searchNote!) : L.T("No matches");
            P.Text(P.Fit(msg, list.Width - 20, 12), list.MidX, list.MidY, 12, Theme.Dim, false, 0);
        }
        P.C.Save();
        P.C.ClipRect(list);
        for (int i = cur.resultScroll; i < Math.Min(n, cur.resultScroll + rows + 1); i++)
        {
            uint id = searchResults[i];
            if (!ix.IsAlive(id)) continue;
            float y = list.Top + (i - cur.resultScroll) * ResultRow;
            var row = new SKRect(list.Left, y, list.Right, y + ResultRow);
            bool hot = ui.Hot(row) && list.Contains(ui.Mx, ui.My);
            bool on = i == cur.resultSel;
            if (on) P.Highlight(row, 8, 1);
            else if (hot) P.Fill(row, 8, Theme.CtlHot.A(0.8f));
            if (hot) ui.Cursor = 1;
            if (hot && ui.Pressed) { ui.Active = "res" + id; cur.resultSel = i; }
            if (ui.Active == "res" + id && ui.Released && hot)
            {
                RememberSearch();
                if (ui.Double && !ix.IsDir(id)) OpenFile(ix.PathOf(id)); else Reveal(id);
            }
            bool dir = ix.IsDir(id);
            if (dir) P.Fill(new SKRect(row.Left + 8, row.MidY - 4, row.Left + 16, row.MidY + 4), 2, Theme.Accent.A(0.85f));
            else P.Circle(row.Left + 12, row.MidY, 4, Theme.Hues[CategoryHue(ix.Name[id])]);
            string size = Theme.Bytes(ix.Size[id]);
            float sw = P.Measure(size, 11);
            float nameMax = (row.Width - sw - 44) * 0.62f;
            float x = row.Left + 24;
            x += DrawHighlighted(ix.Name[id], x, row.MidY, nameMax, q) + 10;
            uint parent = ix.Parent[id];
            string where = parent == 0 || parent == StorageEngine.StorageIndex.NoParent ? "" : Path.GetRelativePath(ix.RootPath, ix.PathOf(parent));
            if (where.Length > 0) P.Text(P.Fit(where, row.Right - sw - 22 - x, 11), x, row.MidY, 11, Theme.Dim.A(0.85f));
            P.Text(size, row.Right - 10, row.MidY, 11, Theme.Dim, false, 1);
        }
        P.C.Restore();
        if (n > rows)
        {
            // Scroll bar.
            float th = Math.Max(20, list.Height * rows / n), ty = list.Top + (list.Height - th) * cur.resultScroll / Math.Max(1, n - rows);
            P.Fill(new SKRect(r.Right - 5, ty, r.Right - 2, ty + th), 1.5f, Theme.Dim.A(0.5f));
        }

        // Footer: how many, how ordered, progress.
        float fy = r.Bottom - ResultsFoot / 2;
        string count = searchBusy
            ? (cur.searchProgress.total > 0 ? L.F("checking {0:N0} / {1:N0} on disk…", cur.searchProgress.done, cur.searchProgress.total) : L.T("searching…"))
            : searchHits.Count == 0 ? "" : searchHits.Count > n ? L.P(searchHits.Count, "{0:N0} match · first {1:N0} listed|{0:N0} matches · first {1:N0} listed", n) : L.P(searchHits.Count, "{0:N0} match|{0:N0} matches");
        if (!searchBusy && cur.searchNote != null && searchHits.Count > 0) count += " · " + NoteText(cur.searchNote);
        P.Text(P.Fit(count, r.Width - 260, 11), r.Left + 14, fy, 11, Theme.Dim);
        P.Text(L.T("↑ ↓  Enter go to  ·  Ctrl+Enter open"), r.Right - 14, fy, 11, Theme.Dim.A(0.75f), false, 1);
        if (searchBusy) Working();
    }

    /// <summary>A name with the searched words picked out; returns the width drawn.</summary>
    float DrawHighlighted(string name, float x, float cy, float maxW, SearchQuery? q)
    {
        const float size = 12.5f;
        if (q == null || P.Measure(name, size) > maxW) return P.Text(P.Fit(name, maxW, size), x, cy, size, Theme.Text);
        var spans = q.Highlights(name);
        float x0 = x;
        int at = 0;
        foreach (var (s, l) in spans)
        {
            if (s > at) x += P.Text(name[at..s], x, cy, size, Theme.Text);
            x += P.Text(name.Substring(s, l), x, cy, size, Theme.Accent, true);
            at = s + l;
        }
        if (at < name.Length) x += P.Text(name[at..], x, cy, size, Theme.Text);
        return x - x0;
    }

    void DrawSearchHelp(SKRect r)
    {
        float x = r.Left + 16, y = r.Top + 22;
        if (State.RecentSearches.Count > 0)
        {
            P.Text(L.T("RECENT"), x, y, 10.5f, Theme.Dim, true);
            y += 22;
            foreach (var s in State.RecentSearches.Take(6).ToArray())
            {
                var row = new SKRect(r.Left + 6, y - 12, r.Right - 6, y + 12);
                bool hot = ui.Hot(row);
                if (hot) { ui.Cursor = 1; P.Fill(row, 8, Theme.CtlHot.A(0.8f)); }
                if (hot && ui.Pressed) ui.Active = "recent" + s;
                if (ui.Active == "recent" + s && ui.Released && hot) { SetQuery(s); return; }
                P.Text(P.Fit(s, row.Width - 20, 12.5f), x, y, 12.5f, Theme.Text);
                y += 24;
            }
            y += 8;
        }
        P.Text(L.T("SYNTAX"), x, y, 10.5f, Theme.Dim, true);
        y += 22;
        foreach (var (ex, what) in SyntaxHelp)
        {
            if (y > r.Bottom - 10) break;
            P.Mono(ex, x, y, 11.5f, Theme.Text);
            P.Text(what, r.Right - 16, y, 11, Theme.Dim, false, 1);
            y += 22;
        }
    }

    // ---------- headless helpers (tests) ----------

    public int SearchResultCount { get { lock (Sync) return active.searchBusy ? 0 : active.searchResults.Count; } }
}
