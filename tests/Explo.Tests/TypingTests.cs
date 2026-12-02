// Explo, MIT License. See LICENSE.
// The typing animation of text fields (Ui.TypedText, Ui.Caret).
using Explo.UI;
using SkiaSharp;
using Xunit;

namespace Explo.Tests;

public sealed class TypingTests
{
    const float X = 10, Cy = 20, Size = 16;

    sealed class Rig : IDisposable
    {
        public readonly Ui Ui = new();
        readonly SKSurface s = SKSurface.Create(new SKImageInfo(200, 40));
        int saved;

        /// <summary>One frame with the field showing <paramref name="text"/> and the caret after it.</summary>
        public SKBitmap Frame(string text, bool caret = false, string? save = null)
        {
            s.Canvas.Clear(new SKColor(21, 23, 29));
            Ui.P.C = s.Canvas; Ui.Dt = 1 / 60f; Ui.Now += Ui.Dt;   // the Stage sets the clock; here the test does
            Ui.BeginFrame();
            float w = Ui.TypedText("f", text, X, Cy, Size, SKColors.White);
            if (caret) Ui.Caret("f", X + w + 2, Cy, 18, new SKColor(255, 130, 172));
            Ui.EndFrame();
            var bmp = new SKBitmap(200, 40);
            s.ReadPixels(bmp.Info, bmp.GetPixels(), bmp.RowBytes, 0, 0);
            var dir = Environment.GetEnvironmentVariable("EXPLO_BUTTON_SHOTS");
            if (save != null && !string.IsNullOrEmpty(dir))
            {
                using var img = SKImage.FromBitmap(bmp);
                using var png = img.Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(Path.Combine(dir, $"{save}-{saved++:00}.png"), png.ToArray());
            }
            return bmp;
        }

        public void Dispose() => s.Dispose();
    }

    /// <summary>How much white text there is in columns x0..x1 (sum of brightness above the background).</summary>
    static double Ink(SKBitmap b, int x0, int x1)
    {
        double sum = 0;
        for (int y = 0; y < b.Height; y++)
            for (int x = x0; x < x1; x++) { var c = b.GetPixel(x, y); sum += Math.Max(0, c.Red - 21); }
        return sum;
    }

    [Fact]
    public void A_field_that_just_opened_shows_its_text_at_once()
    {
        using var rig = new Rig();
        using var first = rig.Frame("report.pdf");
        using var later = rig.Frame("report.pdf");
        Assert.Equal(Ink(later, 0, 200), Ink(first, 0, 200), 3);
    }

    [Fact]
    public void A_typed_letter_fades_in_and_the_rest_stays()
    {
        using var rig = new Rig();
        for (int i = 0; i < 3; i++) rig.Frame("ab", save: "type").Dispose();
        float wAb = rig.Ui.P.Measure("ab", Size);
        int x0 = (int)(X + wAb) + 1, x1 = x0 + 12;
        using var typed = rig.Frame("abc", save: "type");
        double start = Ink(typed, x0, x1), before = Ink(typed, 0, x0 - 1);
        for (int i = 0; i < 4; i++) rig.Frame("abc", save: "type").Dispose();
        using var mid = rig.Frame("abc", save: "type");
        for (int i = 0; i < 20; i++) rig.Frame("abc", save: "type").Dispose();
        using var done = rig.Frame("abc", save: "type");
        double end = Ink(done, x0, x1);
        Assert.True(end > 0, "the letter is drawn");
        Assert.True(start < end * 0.35, $"first frame {start:0} vs final {end:0}: the new letter starts faint");
        Assert.InRange(Ink(mid, x0, x1), start, end);
        Assert.Equal(Ink(done, 0, x0 - 1), before, 3);                    // "ab" did not animate again
    }

    [Fact]
    public void The_caret_glides_to_where_the_text_now_ends()
    {
        using var rig = new Rig();
        for (int i = 0; i < 3; i++) rig.Frame("a", caret: true).Dispose();
        using var next = rig.Frame("a long word", caret: true, save: "caret");
        float target = X + rig.Ui.P.Measure("a long word", Size) + 2;
        // On the first frame after the jump the caret is still on its way: no caret pixels at the target yet.
        static bool CaretAt(SKBitmap b, float x) { var c = b.GetPixel((int)MathF.Round(x), (int)Cy); return c.Red > 150 && c.Blue > 100 && c.Green < 170; }
        Assert.False(CaretAt(next, target));
        // Settled after about 0.2 s; checked at 0.33 s, while the caret is still solid (it blinks after 0.5 s at rest).
        for (int i = 0; i < 20; i++) rig.Frame("a long word", caret: true, save: "caret").Dispose();
        using var settled = rig.Frame("a long word", caret: true);
        Assert.True(CaretAt(settled, target) || CaretAt(settled, target - 1) || CaretAt(settled, target + 1));
    }
}
