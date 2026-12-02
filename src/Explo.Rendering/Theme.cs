// Explo, MIT License. See LICENSE.
// Derived from Chop (https://github.com/whostea/chop), Ui.cs (class Th)
//   Copyright (c) 2026 whostea, MIT License.

using SkiaSharp;

namespace Explo.Rendering;

/// <summary>Explo's palette: Chop's dark glass look, with an accent for storage data.</summary>
public static class Theme
{
    public static readonly SKColor Bg = new(11, 12, 15), Grid = new(19, 21, 26), GridMajor = new(27, 30, 37), Axis = new(46, 51, 63);
    public static readonly SKColor Panel = new(21, 23, 29), Ctl = new(35, 39, 48), CtlHot = new(48, 53, 65), Line = new(52, 58, 71);
    public static readonly SKColor Text = new(222, 226, 234), Dim = new(124, 132, 148), Accent = new(255, 92, 147), AccentHot = new(255, 130, 172);
    /// <summary>Where the accent gradient ends (the violet of the logo): primary buttons run Accent → AccentTo.</summary>
    public static readonly SKColor AccentTo = new(176, 98, 255), AccentToHot = new(198, 132, 255);
    /// <summary>Destructive actions: red, never the pink accent, so they can't be mistaken for "OK".</summary>
    public static readonly SKColor Danger = new(236, 74, 84), DangerTo = new(196, 44, 92), DangerHot = new(255, 100, 106), DangerToHot = new(222, 62, 112);
    public static readonly SKColor Ok = new(94, 230, 160), Warn = new(255, 176, 84), Card = new(26, 29, 36), OnAccent = new(20, 10, 14);

    /// <summary>Category hues (file types, tags, notes).</summary>
    public static readonly SKColor[] Hues =
    {
        new(255, 206, 92), new(92, 200, 255), new(120, 230, 150), new(178, 140, 255),
        new(255, 120, 170), new(255, 150, 90), new(110, 220, 220), new(200, 200, 120),
    };

    public static SKColor Mix(SKColor a, SKColor b, float t)
    {
        t = Math.Clamp(t, 0, 1);
        return new SKColor((byte)(a.Red + (b.Red - a.Red) * t), (byte)(a.Green + (b.Green - a.Green) * t),
                           (byte)(a.Blue + (b.Blue - a.Blue) * t), (byte)(a.Alpha + (b.Alpha - a.Alpha) * t));
    }

    public static SKColor A(this SKColor c, float alpha) => c.WithAlpha((byte)Math.Clamp(c.Alpha * alpha, 0, 255));

    public static string Bytes(ulong b)
    {
        string[] u = { Explo.Core.L.T("B"), Explo.Core.L.T("KB"), Explo.Core.L.T("MB"), Explo.Core.L.T("GB"), Explo.Core.L.T("TB"), Explo.Core.L.T("PB") };
        double v = b; int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{b} {u[0]}" : $"{v:0.#} {u[i]}";
    }
}
