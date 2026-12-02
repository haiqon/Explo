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

    public void BeginFrame() { PointerOverUi = false; Cursor = 0; NextWake = float.PositiveInfinity; }
    public void EndFrame() { if (!Down) Active = null; }

    /// <summary>Seconds on the Stage's clock, set every frame: the clock of the typing animations.</summary>
    public float Now;
    /// <summary>Seconds until a widget needs the next frame (the caret's next blink); infinity when none does.</summary>
    public float NextWake;

    // ---------- typing ----------

    /// <summary>What a text field showed last: its text, when each character appeared, and the caret.</summary>
    sealed class Typing
    {
        public string Text = "";
        public float[] Born = Array.Empty<float>();
        public float LastSeen = -10, LastEdit = -10, CaretTarget = float.NaN;
    }
    readonly Dictionary<string, Typing> typing = new();
    const float TypeIn = 0.18f;

    Typing TypingFor(string id)
    {
        if (!typing.TryGetValue(id, out var t)) typing[id] = t = new Typing();
        return t;
    }

    /// <summary>
    /// Draws the text of a field being typed in. Characters that were not there on the last frame rise a little and
    /// fade in; the rest is plain text. A field that was not drawn a moment ago (a dialog just opened) shows its
    /// text at once: only typing animates. Returns the width of the text.
    /// </summary>
    public float TypedText(string id, string text, float x, float cy, float size, SKColor color, bool bold = false)
    {
        var t = TypingFor(id);
        bool fresh = Now - t.LastSeen > 0.25f;
        t.LastSeen = Now;
        if (text != t.Text)
        {
            var born = new float[text.Length];
            if (fresh) Array.Fill(born, -10f);
            else
            {
                // Keep the times of the characters on either side of the edit; the inserted ones are new.
                int pre = 0, old = t.Text.Length;
                while (pre < text.Length && pre < old && text[pre] == t.Text[pre]) pre++;
                int suf = 0;
                while (suf < text.Length - pre && suf < old - pre && text[^(suf + 1)] == t.Text[^(suf + 1)]) suf++;
                for (int i = 0; i < text.Length; i++)
                    born[i] = i < pre ? t.Born[i] : i >= text.Length - suf ? t.Born[old - (text.Length - i)] : Now;
                t.LastEdit = Now;
            }
            t.Text = text; t.Born = born;
        }
        bool moving = false;
        foreach (var b in t.Born) if (Now - b < TypeIn) { moving = true; break; }
        if (!moving) return P.Text(text, x, cy, size, color, bold);


        Explo.Animation.Anim.Busy = true;
        for (int i = 0; i < text.Length; i++)
        {
            float age = (Now - t.Born[i]) / TypeIn;
            float e = age >= 1 ? 1 : 1 - (1 - age) * (1 - age) * (1 - age);     // ease out
            // Positions from the width of the prefix, so kerning matches the plain text exactly.
            float cx = x + (i == 0 ? 0 : P.Measure(text[..i], size, bold));
            P.Text(text[i].ToString(), cx, cy + (1 - e) * size * 0.45f, size, color.A(Math.Clamp(age < 0 ? 0 : e, 0, 1)), bold);
        }
        return P.Measure(text, size, bold);
    }

    /// <summary>
    /// The text caret of a field: glides to a new position instead of jumping, stays solid while typing or moving,
    /// and blinks softly after half a second of rest.
    /// </summary>
    public void Caret(string id, float x, float cy, float height, SKColor c)
    {
        var t = TypingFor(id);
        var sp = Sp(id + "caret", x, 900, 0.9f);
        if (float.IsNaN(t.CaretTarget) || Now - t.LastSeen > 0.25f) sp.Snap(x);    // a field just shown: no flight
        if (Math.Abs(x - t.CaretTarget) > 0.5f) t.LastEdit = Now;
        t.CaretTarget = x;
        t.LastSeen = Now;
        float cx = sp.To(x, Dt);
        // Solid while typing; then on and off every 0.53 s. Each edge of the blink is one timed frame, so a field
        // waiting for input costs two frames a second, not sixty.
        float rest = Now - t.LastEdit;
        float a = 1, next = 0.5f - rest;
        if (rest >= 0.5f)
        {
            float phase = (rest - 0.5f) % 1.06f;
            a = phase < 0.53f ? 0.15f : 1;
            next = (phase < 0.53f ? 0.53f : 1.06f) - phase;
        }
        NextWake = Math.Min(NextWake, Math.Max(0.01f, next));
        P.Line(cx, cy - height / 2, cx, cy + height / 2, c.A(a), 1.5f);
    }

    /// <summary>
    /// A push button in the glass style of the panels: a raised control with a lit top edge and a soft shadow.
    /// <paramref name="primary"/> (and a toggle that is <paramref name="on"/>) fills with the accent gradient of the
    /// logo and glows; <paramref name="danger"/> is the same in red. Hover lifts and brightens it, press sinks it.
    /// </summary>
    public bool Button(string id, SKRect r, string label, bool on = false, bool primary = false, bool enabled = true, float size = 12.5f, bool danger = false)
    {
        bool hot = enabled && Hot(r);
        if (hot) { PointerOverUi = true; Cursor = 1; }
        if (hot && Pressed) Active = id;
        bool held = Active == id && Down;
        bool click = Active == id && Released && hot;
        float h = Sp(id + "h").To(hot ? 1 : 0, Dt), pr = Sp(id + "p", 0, 900, 0.75f).To(held ? 1 : 0, Dt), o = Sp(id + "o").To(on || primary || danger ? 1 : 0, Dt);
        float rad = Math.Min(10, r.Height / 2);
        if (!enabled)
        {
            P.Fill(r, rad, Theme.Ctl.A(0.45f));
            P.Stroke(Inset(r, 0.5f), rad - 0.5f, SKColors.White.A(0.05f), 1);
            P.Text(label, r.MidX, r.MidY, size, Theme.Dim.A(0.6f), false, 0);
            return false;
        }
        float sc = 1 - 0.04f * pr;
        C.Save();
        C.Scale(sc, sc, r.MidX, r.MidY);
        C.Translate(0, -1.0f * h * (1 - pr));                                    // hover lifts it a pixel

        // Shadow under every button; accent buttons also glow in their own colours.
        P.Glow(r, rad, 10, 3 - 2 * pr, new SKColor(0, 0, 0, (byte)(110 + 40 * h)));
        // Hover warms the gradient only part of the way: all the way, it turned pastel.
        float hv = 0.5f * h;
        SKColor a = danger ? Theme.Mix(Theme.Danger, Theme.DangerHot, hv) : Theme.Mix(Theme.Accent, Theme.AccentHot, hv);
        SKColor b = danger ? Theme.Mix(Theme.DangerTo, Theme.DangerToHot, hv) : Theme.Mix(Theme.AccentTo, Theme.AccentToHot, hv);
        if (o > 0.01f) P.Glow(r, rad, 18, 4, Theme.Mix(a, b, 0.5f).A((0.30f + 0.22f * h) * o * (1 - 0.5f * pr)));

        if (o < 0.99f)
        {
            var top = Theme.Mix(new SKColor(46, 51, 63), new SKColor(62, 68, 84), h);
            var bottom = Theme.Mix(new SKColor(31, 35, 44), new SKColor(42, 47, 59), h);
            P.FillGradient(r, rad, top, bottom);
        }
        if (o > 0.01f) P.FillGradient(r, rad, a.A(o), b.A(o), horizontal: true);
        if (pr > 0.01f) P.Fill(r, rad, SKColors.Black.A(0.18f * pr));          // pressed: sinks and darkens
        P.Bevel(r, rad, (0.8f + 0.5f * h + 0.4f * o) * (1 - 0.6f * pr));
        if (h > 0.01f && o < 0.99f) P.Stroke(Inset(r, 0.5f), rad - 0.5f, Theme.Accent.A(0.5f * h * (1 - o)), 1);

        var text = Theme.Mix(Theme.Mix(Theme.Text, SKColors.White, h), danger ? SKColors.White : Theme.OnAccent, o);
        P.Text(label, r.MidX, r.MidY, size, text, o > 0.5f, 0);
        C.Restore();
        return click;
    }

    static SKRect Inset(SKRect r, float d) { r.Inflate(-d, -d); return r; }

    /// <summary>Segmented choice with a pill that slides to the selected item.</summary>
    public int Segments(string id, SKRect r, string[] items, int sel)
    {
        float rad = Math.Min(10, r.Height / 2), w = r.Width / items.Length;
        if (Hot(r)) PointerOverUi = true;
        // A sunken track (dark at the top, a faint rim) and a raised pill in the accent gradient.
        P.FillGradient(r, rad, new SKColor(24, 27, 34), new SKColor(33, 37, 46));
        P.Stroke(Inset(r, 0.5f), rad - 0.5f, SKColors.White.A(0.06f), 1);
        float x = Sp(id + "x", sel, 520, 0.8f).To(sel, Dt);
        var pill = new SKRect(r.Left + x * w + 2, r.Top + 2, r.Left + (x + 1) * w - 2, r.Bottom - 2);
        P.Glow(pill, rad - 2, 12, 2, Theme.Mix(Theme.Accent, Theme.AccentTo, 0.5f).A(0.35f));
        P.FillGradient(pill, rad - 2, Theme.Accent, Theme.AccentTo, horizontal: true);
        P.Bevel(pill, rad - 2, 1.3f);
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
        float rr = r.Height / 2;
        if (o > 0.01f) P.Glow(r, rr, 12, 2, Theme.Mix(Theme.Accent, Theme.AccentTo, 0.5f).A(0.3f * o));
        P.FillGradient(r, rr, new SKColor(34, 38, 47), new SKColor(50, 55, 68));      // sunken track
        if (o > 0.01f) P.FillGradient(r, rr, Theme.Accent.A(o), Theme.AccentTo.A(o), horizontal: true);
        if (o < 0.99f) P.Stroke(r, rr, new SKColor(255, 255, 255, (byte)(50 * (1 - o))), 1);
        float kr = rr - 3, kx = r.Left + rr + (r.Width - r.Height) * o;
        P.Glow(new SKRect(kx - kr, r.MidY - kr, kx + kr, r.MidY + kr), kr, 5, 1.5f, SKColors.Black.A(0.45f));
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
