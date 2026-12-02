// Explo, MIT License. See LICENSE.
// Animation Lab: a developer card for the delete animation (command palette → "Animation Lab"). It plays the
// shredder on a sample item, frame by frame if wanted, with every option of ShredOptions. Nothing is deleted.
using System.Diagnostics;
using Explo.Animation;
using Explo.Rendering;
using SkiaSharp;

namespace Explo.UI;

public sealed partial class Stage
{
    sealed class LabState
    {
        public bool Closing, Playing = true, Dragging;
        public float Ms, Speed = 1;
        public int Quality = 1, Duration = 1, Seed = 1;
        public bool Sparks = true, Scraps = true, Blade = true, Perspective = true, Mesh, FixedSeed = true, Light, Transparent;
        public ShredRenderer? Fx;
        public string Built = "";
        public double DrawMs, FrameMs = 16.7;
    }

    LabState? lab;
    static readonly string[] LabQualities = { "Low", "Original", "High", "Ultra" };
    static readonly float[] LabDurations = { 0.5f, 1, 2 };
    static readonly float[] LabSpeeds = { 0.1f, 0.25f, 0.5f, 1 };

    void OpenLab() => lab = new LabState();
    /// <summary>Shots and tests: the Animation Lab, stopped at <paramref name="ms"/>.</summary>
    public void LabForShot(float ms = 400, bool mesh = false) => Later(() => { lab = new LabState { Playing = false, Ms = ms, Mesh = mesh }; });
    public bool LabOpen => lab != null;

    ShredOptions LabOptions(LabState l) => ShredOptions.For((ShredQuality)l.Quality) with
    {
        DurationMs = 1150 * LabDurations[l.Duration],
        EnableSparks = l.Sparks, EnableDebris = l.Scraps, EnableBlade = l.Blade, EnablePerspective = l.Perspective,
        Seed = l.FixedSeed ? l.Seed : null,
    };

    bool LabKey(Keys k)
    {
        if (lab == null || lab.Closing) return false;
        var l = lab;
        float life = l.Fx?.Plan.O.LifeMs ?? 1350, step = (l.Fx?.Plan.O.DurationMs ?? 1150) / Math.Max(1, l.Fx?.Plan.O.KeyframeIntervals ?? 26);
        switch (k)
        {
            case Keys.Escape: l.Closing = true; break;
            case Keys.Space: LabToggle(l); break;
            case Keys.Left: l.Playing = false; l.Ms = Math.Max(0, (MathF.Ceiling(l.Ms / step - 0.001f) - 1) * step); break;
            case Keys.Right: l.Playing = false; l.Ms = Math.Min(life, (MathF.Floor(l.Ms / step + 0.001f) + 1) * step); break;
            case Keys.Home: l.Ms = 0; break;
        }
        return true;
    }

    void LabToggle(LabState l)
    {
        if (l.Playing) { l.Playing = false; return; }
        if (l.Fx != null && l.Ms >= l.Fx.Plan.O.LifeMs) l.Ms = 0;
        l.Playing = true;
    }

    /// <summary>The sample item: a file card drawn the way the map draws one, or the Explo logo on transparency.</summary>
    SKImage LabSample(float w, float h, float k, bool transparent)
    {
        using var surf = SKSurface.Create(new SKImageInfo((int)MathF.Ceiling(w * k), (int)MathF.Ceiling(h * k), SKColorType.Rgba8888, SKAlphaType.Premul));
        var c = surf.Canvas;
        c.Clear(SKColors.Transparent);
        c.Scale(k);
        var old = P.C; P.C = c;
        try
        {
            if (transparent) P.Logo(w / 2, h / 2, Math.Min(w, h) * 0.9f, glow: false);
            else
            {
                var r = new SKRect(0, 0, w, h);
                P.Fill(r, 10, Theme.Mix(new SKColor(30, 33, 41), Theme.Hues[3 % Theme.Hues.Length], 0.42f));
                P.Stroke(r, 10, new SKColor(255, 255, 255, 14), 1);
                P.Text("Quarterly report.txt", 12, 22, 14, Theme.Text.A(0.95f));
                P.Text("52.7 KB · text document", 12, 42, 11.5f, Theme.Dim);
                for (int i = 0; i < 6; i++) P.Fill(new SKRect(12, 62 + i * 11, 12 + (w - 24) * (i % 3 == 2 ? 0.6f : 0.92f), 66 + i * 11), 2, Theme.Text.A(0.16f));
            }
        }
        finally { P.C = old; }
        return surf.Snapshot();
    }

    void DrawLab()
    {
        if (lab == null) return;
        var l = lab;
        var spr = ui.Sp("lab", 0, 380, 0.8f);
        spr.T = l.Closing ? 0 : 1;
        float s = spr.Step(dt);
        if (Math.Abs(spr.X - spr.T) > 0.002f || Math.Abs(spr.V) > 0.01f) Anim.Busy = true;
        if (l.Closing && s < 0.02f) { l.Fx?.Dispose(); lab = null; return; }
        float a = Math.Clamp(s, 0, 1);
        P.Fill(new SKRect(0, 0, W, H), 0, new SKColor(0, 0, 0, (byte)(120 * a)));
        float cw = Math.Min(W - 32, 1000), ch = Math.Min(H - 32, 640);
        var r = new SKRect(W / 2 - cw / 2, H / 2 - ch / 2 + (1 - s) * 24, W / 2 + cw / 2, H / 2 + ch / 2 + (1 - s) * 24);
        ui.Block(new SKRect(0, 0, W, H));
        P.Glow(r, 22, 40, 14, new SKColor(0, 0, 0, (byte)(160 * a)));
        P.Glass(r, 22, a);
        if (s < 0.5f || l.Closing) return;

        P.Text(L.T("Animation Lab"), r.Left + 22, r.Top + 28, 16, Theme.Text, true);
        P.Text(L.T("The delete animation, frame by frame. Nothing is deleted here."), r.Left + 22, r.Top + 47, 11.5f, Theme.Dim);
        if (ui.Button("lab-close", new SKRect(r.Right - 54, r.Top + 14, r.Right - 16, r.Top + 46), "×", size: 18)) { l.Closing = true; return; }

        // Controls on the right.
        float cx = r.Right - 300, cy = r.Top + 78, cr = r.Right - 18;
        void Label(string t) { P.Text(t, cx, cy, 10.5f, Theme.Dim, true); cy += 12; }
        Label(L.T("QUALITY"));
        l.Quality = ui.Segments("lab-q", new SKRect(cx, cy, cr, cy + 28), Array.ConvertAll(LabQualities, L.T), l.Quality); cy += 44;
        Label(L.T("DURATION"));
        l.Duration = ui.Segments("lab-d", new SKRect(cx, cy, cr, cy + 28), new[] { "0.5×", L.T("1× (1150 ms)"), "2×" }, l.Duration); cy += 44;
        Label(L.T("PLAYBACK SPEED"));
        int sp = Array.IndexOf(LabSpeeds, l.Speed);
        sp = ui.Segments("lab-sp", new SKRect(cx, cy, cr, cy + 28), new[] { "0.1×", "0.25×", "0.5×", "1×" }, sp < 0 ? 3 : sp);
        l.Speed = LabSpeeds[sp]; cy += 46;
        bool Sw(string id, string title, bool v)
        {
            P.Text(title, cx, cy + 8, 12.5f, Theme.Text);
            v = ui.Switch(id, new SKRect(cr - 44, cy - 4, cr, cy + 20), v);
            cy += 30;
            return v;
        }
        l.Sparks = Sw("lab-sparks", L.T("Sparks"), l.Sparks);
        l.Scraps = Sw("lab-scraps", L.T("Paper scraps"), l.Scraps);
        l.Blade = Sw("lab-blade", L.T("Blade"), l.Blade);
        l.Perspective = Sw("lab-persp", L.T("Perspective and curl"), l.Perspective);
        l.Mesh = Sw("lab-mesh", L.T("Show the mesh"), l.Mesh);
        l.Light = Sw("lab-light", L.T("Light background"), l.Light);
        l.Transparent = Sw("lab-transp", L.T("Transparent sample"), l.Transparent);
        l.FixedSeed = Sw("lab-seed", L.F("Fixed seed ({0})", l.Seed), l.FixedSeed);
        if (ui.Button("lab-newseed", new SKRect(cx, cy, cx + 130, cy + 30), L.T("New seed"))) { l.Seed = l.Seed % 9999 + 1; l.FixedSeed = true; }

        // The stage on the left.
        var pv = new SKRect(r.Left + 18, r.Top + 70, cx - 22, r.Bottom - 118);
        P.Fill(pv, 14, l.Light ? new SKColor(236, 238, 243) : new SKColor(16, 18, 23));
        float iw = Math.Min(300, pv.Width * 0.5f), ih = l.Transparent ? iw * 0.6f : iw * 0.5f;
        float k = Math.Min(DeviceScale(), 2);
        string key = $"{l.Quality}|{l.Duration}|{l.Sparks}|{l.Scraps}|{l.Blade}|{l.Perspective}|{l.FixedSeed}|{l.Seed}|{l.Transparent}|{iw}|{k}";
        if (key != l.Built || l.Fx == null)
        {
            l.Fx?.Dispose();
            l.Fx = new ShredRenderer(new ShredPlan(iw, ih, LabOptions(l)), LabSample(iw, ih, k, l.Transparent), k);
            l.Built = key;
        }
        var fx = l.Fx;
        float life = fx.Plan.O.LifeMs;
        if (l.Playing && !l.Dragging)
        {
            l.Ms += dt * 1000 * l.Speed;
            if (l.Ms >= life) { l.Ms = life; l.Playing = false; }
            Anim.Busy = true;
        }
        var origin = new SKPoint(pv.MidX - iw / 2, pv.Top + Math.Max(24, pv.Height * 0.16f));
        P.C.Save();
        P.C.ClipRect(pv);
        var sw = Stopwatch.StartNew();
        fx.Draw(P.C, origin, l.Ms, l.Mesh);
        l.DrawMs = sw.Elapsed.TotalMilliseconds;
        P.C.Restore();

        // Timeline: progress, the 27 keyframes, the feed's end; drag to scrub.
        var tl = new SKRect(pv.Left, pv.Bottom + 14, pv.Right, pv.Bottom + 30);
        P.Fill(new SKRect(tl.Left, tl.MidY - 3, tl.Right, tl.MidY + 3), 3, Theme.Ctl);
        float dur = fx.Plan.O.DurationMs, frac = Math.Clamp(l.Ms / life, 0, 1);
        P.Fill(new SKRect(tl.Left, tl.MidY - 3, tl.Left + tl.Width * frac, tl.MidY + 3), 3, Theme.Accent);
        int K = fx.Plan.O.KeyframeIntervals;
        for (int i = 0; i <= K; i++)
        {
            float x = tl.Left + tl.Width * (dur * i / K) / life;
            P.Fill(new SKRect(x - 0.5f, tl.Top + 2, x + 0.5f, tl.Bottom - 2), 0, Theme.Text.A(0.35f));
        }
        float feedX = tl.Left + tl.Width * fx.Plan.FeedMs / life;
        P.Fill(new SKRect(feedX - 1, tl.Top, feedX + 1, tl.Bottom), 1, Theme.Warn);
        float knob = tl.Left + tl.Width * frac;
        P.Circle(knob, tl.MidY, 7, Theme.Text);
        if (ui.Hot(new SKRect(tl.Left - 8, tl.Top - 6, tl.Right + 8, tl.Bottom + 6)) && ui.Pressed) { l.Dragging = true; l.Playing = false; }
        if (l.Dragging)
        {
            l.Ms = Math.Clamp((ui.Mx - tl.Left) / tl.Width, 0, 1) * life;
            if (!ui.Down) l.Dragging = false;
            Anim.Busy = true;
        }

        // Transport and figures.
        float by = tl.Bottom + 12, bx = pv.Left;
        SKRect B(float w) { var b = new SKRect(bx, by, bx + w, by + 32); bx += w + 8; return b; }
        if (ui.Button("lab-play", B(96), l.Playing ? L.T("Pause") : l.Ms >= life ? L.T("Replay") : L.T("Play"), primary: true)) LabToggle(l);
        if (ui.Button("lab-stop", B(70), L.T("Stop"))) { l.Playing = false; l.Ms = 0; }
        if (ui.Button("lab-prev", B(110), L.T("← Keyframe"))) LabKey(Keys.Left);
        if (ui.Button("lab-next", B(110), L.T("Keyframe →"))) LabKey(Keys.Right);
        l.FrameMs = l.FrameMs * 0.9 + dt * 1000 * 0.1;
        int key27 = (int)MathF.Round(Math.Min(l.Ms, dur) / dur * K);
        P.Text(L.F("{0:0} / {1:0} ms (+{2:0} cleanup)", l.Ms, dur, fx.Plan.O.CleanupMs) + " · " + L.F("keyframe {0} of {1}", key27, K) + " · " + (l.Ms < fx.Plan.FeedMs ? L.T("feeding") : l.Ms < dur ? L.T("falling") : L.T("done")),
            bx + 8, by + 10, 11.5f, Theme.Text);
        P.Text(L.F("{0} strips × {1} = {2} segments", fx.Plan.Strips.Length, fx.Plan.O.SegmentsPerStrip, fx.Segments) + " · " + L.P(fx.Plan.Scraps.Length, "{0} scrap|{0} scraps") + " · " + L.P(fx.Plan.Sparks.Length, "{0} spark|{0} sparks")
            + " · " + L.F("effect {0:0.00} ms", l.DrawMs) + " · " + L.F("{0:0} fps", 1000 / Math.Max(1, l.FrameMs)) + " · " + L.P(shreds.Count, "{0} more in the map|{0} more in the map"),
            bx + 8, by + 26, 11, Theme.Dim);
    }
}
