// Explo, MIT License. See LICENSE.
// The push button drawn by Ui.Button: it still clicks, and hover / press / kind change how it looks.
using Explo.UI;
using SkiaSharp;
using Xunit;

namespace Explo.Tests;

public sealed class ButtonTests
{
    static readonly SKRect R = new(20, 20, 140, 54);

    /// <summary>Runs <paramref name="frames"/> frames of one button with the pointer at (mx, my); returns the last frame.</summary>
    static SKBitmap Render(Ui ui, SKSurface s, float mx, float my, int frames, Func<bool>? each = null, bool primary = false, bool danger = false)
    {
        for (int i = 0; i < frames; i++)
        {
            s.Canvas.Clear(new SKColor(21, 23, 29));
            ui.P.C = s.Canvas; ui.Mx = mx; ui.My = my; ui.Dt = 1 / 60f;
            ui.BeginFrame();
            each?.Invoke();
            ui.Button("b", R, "Button", primary: primary, danger: danger);
            ui.EndFrame();
            ui.Pressed = ui.Released = false;
        }
        var bmp = new SKBitmap(160, 74);
        s.ReadPixels(bmp.Info, bmp.GetPixels(), bmp.RowBytes, 0, 0);
        MaybeSave(bmp, $"{(danger ? "danger" : primary ? "primary" : "plain")}-{(ui.Down ? "down" : mx > 0 ? "hover" : "rest")}");
        return bmp;
    }

    /// <summary>With EXPLO_BUTTON_SHOTS set to a folder, the frames are written there to look at.</summary>
    static void MaybeSave(SKBitmap bmp, string name)
    {
        var dir = Environment.GetEnvironmentVariable("EXPLO_BUTTON_SHOTS");
        if (string.IsNullOrEmpty(dir)) return;
        using var img = SKImage.FromBitmap(bmp);
        using var png = img.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(Path.Combine(dir, name + ".png"), png.ToArray());
    }

    static double Brightness(SKBitmap b)
    {
        double sum = 0; int n = 0;
        for (int y = (int)R.Top + 6; y < R.Bottom - 6; y++)
            for (int x = (int)R.Left + 4; x < R.Left + 18; x++) { var c = b.GetPixel(x, y); sum += c.Red + c.Green + c.Blue; n++; }
        return sum / n;
    }

    [Fact]
    public void Clicks_when_released_over_it()
    {
        var ui = new Ui();
        using var s = SKSurface.Create(new SKImageInfo(160, 74));
        bool clicked = false;
        void Frame(bool pressed, bool down, bool released)
        {
            ui.P.C = s.Canvas; ui.Mx = R.MidX; ui.My = R.MidY; ui.Dt = 1 / 60f;
            ui.Pressed = pressed; ui.Down = down; ui.Released = released;
            ui.BeginFrame();
            clicked |= ui.Button("b", R, "OK", danger: true);
            ui.EndFrame();
        }
        Frame(true, true, false);
        Assert.False(clicked);
        Frame(false, false, true);
        Assert.True(clicked);
        Assert.True(ui.PointerOverUi);
    }

    [Fact]
    public void Hover_brightens_and_press_darkens_every_kind()
    {
        foreach (var (primary, danger) in new[] { (false, false), (true, false), (false, true) })
        {
            var ui = new Ui();
            using var s = SKSurface.Create(new SKImageInfo(160, 74));
            using var rest = Render(ui, s, -100, -100, 60, primary: primary, danger: danger);
            using var hover = Render(ui, s, R.MidX, R.MidY, 60, primary: primary, danger: danger);
            ui.Down = true; ui.Active = "b";
            using var down = Render(ui, s, R.MidX, R.MidY, 60, primary: primary, danger: danger);
            ui.Down = false;
            double r0 = Brightness(rest), h = Brightness(hover), d = Brightness(down);
            Assert.True(h > r0 + 6, $"hover {h:0} vs rest {r0:0} (primary {primary}, danger {danger})");
            Assert.True(d < h - 6, $"pressed {d:0} vs hover {h:0} (primary {primary}, danger {danger})");
        }
    }

    [Fact]
    public void Danger_is_red_and_primary_runs_from_pink_to_violet()
    {
        var ui = new Ui();
        using var s = SKSurface.Create(new SKImageInfo(160, 74));
        using var danger = Render(ui, s, -100, -100, 60, danger: true);
        var c = danger.GetPixel((int)R.Left + 10, (int)R.MidY + 6);
        Assert.True(c.Red > 150 && c.Red > c.Blue + 60 && c.Red > c.Green + 80, $"danger pixel {c}");

        var ui2 = new Ui();
        using var primary = Render(ui2, s, -100, -100, 60, primary: true);
        var left = primary.GetPixel((int)R.Left + 8, (int)R.MidY + 8);
        var right = primary.GetPixel((int)R.Right - 8, (int)R.MidY + 8);
        Assert.True(left.Red > right.Red && right.Blue > left.Blue, $"gradient {left} → {right}");
    }
}
