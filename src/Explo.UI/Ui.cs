// Explo, MIT License. See LICENSE.
// Derived from Chop (https://github.com/whostea/chop), Ui.cs (widgets of class Ui)
//   Copyright (c) 2026 whostea, MIT License.

using Explo.Animation;
using Explo.Rendering;
using SkiaSharp;

namespace Explo.UI;

/// <summary>
/// Tiny immediate-mode UI on a Skia canvas: every widget is drawn and hit-tested in the same call,
/// and each one owns a few springs (hover, press, value) so everything eases instead of snapping.
/// </summary>
public sealed class Ui
{
    public readonly Painter P = new();
    public SKCanvas C => P.C;
    public float Mx, My, Dt, Wheel;
    public bool Down, Pressed, Released, Double, RPressed, Enabled = true;
    /// <summary>Widget that captured the mouse on press; released at the end of the frame the button goes up.</summary>
    public string? Active;
    /// <summary>Set by any widget under the pointer this frame (the canvas then ignores the pointer).</summary>
    public bool PointerOverUi;
    public int Cursor;

    readonly Dictionary<string, Spring> springs = new();

    public Spring Sp(string id, float init = 0, float k = 420, float d = 1)
    {
        if (!springs.TryGetValue(id, out var s)) springs[id] = s = new Spring(init, k, d);
        return s;
    }

    public bool Hot(SKRect r) => Enabled && r.Contains(Mx, My);

    /// <summary>Marks a panel as UI so clicks on it don't reach the canvas.</summary>
    public void Block(SKRect r) { if (r.Contains(Mx, My)) PointerOverUi = true; }

    public void BeginFrame() { PointerOverUi = false; Cursor = 0; }
    public void EndFrame() { if (!Down) Active = null; }

    public bool Button(string id, SKRect r, string label, bool on = false, bool primary = false, bool enabled = true, float size = 12.5f)
    {
        bool hot = enabled && Hot(r);
        if (hot) { PointerOverUi = true; Cursor = 1; }
        if (hot && Pressed) Active = id;
        bool held = Active == id && Down;
        bool click = Active == id && Released && hot;
        float h = Sp(id + "h").To(hot ? 1 : 0, Dt), pr = Sp(id + "p", 0, 900, 0.75f).To(held ? 1 : 0, Dt), o = Sp(id + "o").To(on || primary ? 1 : 0, Dt);
        float sc = 1 - 0.06f * pr;
        C.Save();
        C.Scale(sc, sc, r.MidX, r.MidY);
        float rad = Math.Min(10, r.Height / 2);
        var col = Theme.Mix(Theme.Mix(Theme.Ctl, Theme.CtlHot, h), Theme.Mix(Theme.Accent, Theme.AccentHot, h), o);
        if (o > 0.01f) P.Glow(r, rad, 16, 3, Theme.Accent.A(0.35f * o));
        P.Fill(r, rad, enabled ? col : Theme.Ctl.A(0.5f));
        P.Text(label, r.MidX, r.MidY, size, enabled ? Theme.Mix(Theme.Text, Theme.OnAccent, o) : Theme.Dim.A(0.6f), o > 0.5f, 0);
        C.Restore();
        return click;
    }

    /// <summary>Segmented choice with a pill that slides to the selected item.</summary>
    public int Segments(string id, SKRect r, string[] items, int sel)
    {
        float rad = Math.Min(10, r.Height / 2), w = r.Width / items.Length;
        if (Hot(r)) PointerOverUi = true;
        P.Fill(r, rad, Theme.Ctl);
        float x = Sp(id + "x", sel, 520, 0.8f).To(sel, Dt);
        var pill = new SKRect(r.Left + x * w + 2, r.Top + 2, r.Left + (x + 1) * w - 2, r.Bottom - 2);
        P.Glow(pill, rad - 2, 12, 2, Theme.Accent.A(0.3f));
        P.Fill(pill, rad - 2, Theme.Accent);
        for (int i = 0; i < items.Length; i++)
        {
            var ir = new SKRect(r.Left + i * w, r.Top, r.Left + (i + 1) * w, r.Bottom);
            string iid = id + i;
            if (Hot(ir)) Cursor = 1;
            if (Hot(ir) && Pressed) Active = iid;
            if (Active == iid && Released && Hot(ir)) sel = i;
            float near = 1 - Math.Min(1, Math.Abs(x - i));
            P.Text(items[i], ir.MidX, ir.MidY, 12, Theme.Mix(Hot(ir) ? Theme.Text : Theme.Dim, Theme.OnAccent, near), near > 0.5f, 0);
        }
        return sel;
    }

    /// <summary>iOS-style switch.</summary>
    public bool Switch(string id, SKRect r, bool on)
    {
        bool hot = Hot(r);
        if (hot) { PointerOverUi = true; Cursor = 1; }
        if (hot && Pressed) Active = id;
        if (Active == id && Released && hot) on = !on;
        float o = Sp(id + "o", on ? 1 : 0, 520, 0.7f).To(on ? 1 : 0, Dt);
        // Off, the track needs its own edge: on a glass panel the plain control colour vanished (QA).
        P.Fill(r, r.Height / 2, Theme.Mix(Theme.CtlHot, Theme.Accent, o));
        if (o < 0.99f) P.Stroke(r, r.Height / 2, new SKColor(255, 255, 255, (byte)(50 * (1 - o))), 1);
        float kr = r.Height / 2 - 3, kx = r.Left + r.Height / 2 + (r.Width - r.Height) * o;
        P.Circle(kx, r.MidY, kr, SKColors.White);
        return on;
    }

    /// <summary>Underlined-on-hover text link. Returns true when clicked.</summary>
    public bool Link(string id, float x, float cy, string text, float size = 12)
    {
        float w = P.Measure(text, size);
        var r = new SKRect(x - 2, cy - size * 0.8f, x + w + 2, cy + size * 0.8f);
        bool hot = Hot(r);
        if (hot) { PointerOverUi = true; Cursor = 1; }
        if (hot && Pressed) Active = id;
        float h = Sp(id + "h").To(hot ? 1 : 0, Dt);
        var col = Theme.Mix(new SKColor(120, 190, 255), Theme.Text, h);
        P.Text(text, x, cy, size, col);
        if (h > 0.01f) P.Line(x, cy + size * 0.62f, x + w * h, cy + size * 0.62f, col.A(h), 1);
        return Active == id && Released && hot;
    }
}
