using Dockhand.Core.Popups;
using Dockhand.Core.Runtime;
using Dockhand.Device;
using SkiaSharp;
using Control = Dockhand.Device.Control;

namespace Dockhand.Tests;

/// <summary>The on-screen deck: what the keyboard and the mouse do to it, and its picture.</summary>
public sealed class DeckOverlayTests
{
    private static byte[] Png(SKColor color, string text)
    {
        using var bitmap = new SKBitmap(64, 64);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(color);
        using var paint = new SKPaint { Color = SKColors.White, IsAntialias = true };
        using var font = new SKFont(SKTypeface.Default, 26);
        canvas.DrawText(text, 14, 42, SKTextAlign.Left, font, paint);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    private static DeckSnapshot Snapshot(long version = 1, string page = "Zeit", int keys = 6) => new(version, page, ["Zeit", "Media", "Stats"], "Ajazz AKP03E", 70, false, keys, 3, 3,
        Enumerable.Range(0, keys).ToDictionary(i => i, i => (byte[]?)Png(i % 2 == 0 ? new SKColor(0x1D, 0x4E, 0x89) : new SKColor(0x2F, 0x6B, 0x3D), (i + 1).ToString())));

    private static DeckOverlayModel Model(DeckSnapshot? s = null)
    {
        var model = new DeckOverlayModel();
        model.Update(s ?? Snapshot());
        return model;
    }

    [Theory]
    [InlineData(1, ControlType.Key, 0)]
    [InlineData(6, ControlType.Key, 5)]
    [InlineData(7, ControlType.Button, 0)]
    [InlineData(9, ControlType.Button, 2)]
    public void Digits_press_keys_then_round_buttons(int digit, ControlType type, int index) =>
        Assert.Equal(new OverlayCommand.PressControl(new Control(type, index)), Model().Digit(digit));

    [Fact]
    public void Digits_past_the_last_control_do_nothing() => Assert.Null(Model().Digit(10));

    [Fact]
    public void Arrows_move_the_selection_and_enter_presses_it()
    {
        var model = Model();
        Assert.Equal(Control.Key(0), model.Selected);
        model.Handle(OverlayKey.Right);
        model.Handle(OverlayKey.Down);
        Assert.Equal(Control.Key(4), model.Selected);
        Assert.Equal(new OverlayCommand.PressControl(Control.Key(4)), model.Handle(OverlayKey.Enter));
        model.Handle(OverlayKey.Down); // round buttons
        model.Handle(OverlayKey.Down); // knobs
        model.Handle(OverlayKey.Down); // nothing below: stays
        Assert.Equal(Control.Knob(1), model.Selected);
        Assert.Equal(new OverlayCommand.TurnKnob(1, -1), model.Handle(OverlayKey.TurnLeft));
        Assert.Equal(new OverlayCommand.TurnKnob(1, 1), model.Handle(OverlayKey.TurnRight));
    }

    [Fact]
    public void Turning_only_works_on_a_knob()
    {
        var model = Model();
        Assert.Null(model.Handle(OverlayKey.TurnLeft)); // a key is selected
    }

    [Fact]
    public void Pages_wrap_and_esc_closes()
    {
        Assert.Equal(new OverlayCommand.GoToPage("Media"), Model().Handle(OverlayKey.NextPage));
        Assert.Equal(new OverlayCommand.GoToPage("Stats"), Model().Handle(OverlayKey.PreviousPage));
        Assert.IsType<OverlayCommand.Close>(Model().Handle(OverlayKey.Escape));
    }

    [Fact]
    public void Clicks_hit_keys_knob_thirds_and_page_arrows()
    {
        var model = Model();
        var s = model.Size;
        // The first key is at the top left of the key grid, below the header.
        var key = model.Click(DeckOverlayModel.Margin + 14 + 40, DeckOverlayModel.Margin + 14 + 30 + 40);
        Assert.Equal(new OverlayCommand.PressControl(Control.Key(0)), key);
        // The right-hand page arrow
        Assert.Equal(new OverlayCommand.GoToPage("Media"), model.Click(s.Width - DeckOverlayModel.Margin - 14 - 14, DeckOverlayModel.Margin + 14 + 15));
        // The knob row is the last one: left third, middle, right third of the first knob.
        float y = s.Height - DeckOverlayModel.Margin - 14 - 22 - 10 - 20, left = DeckOverlayModel.Margin + 14;
        Assert.Equal(new OverlayCommand.TurnKnob(0, -1), model.Click(left + 5, y));
        Assert.Equal(new OverlayCommand.PressControl(Control.Knob(0)), model.Click(left + 42, y));
        Assert.Equal(new OverlayCommand.TurnKnob(0, 1), model.Click(left + 75, y));
        Assert.Null(model.Click(1, 1)); // the shadow margin
    }

    [Fact]
    public void A_different_deck_shape_keeps_the_selection_inside()
    {
        var model = Model();
        model.Handle(OverlayKey.Down);
        model.Handle(OverlayKey.Right);
        model.Update(Snapshot(2, keys: 3));
        Assert.NotNull(model.Selected);
    }

    [Fact]
    public void It_draws_the_keys()
    {
        var model = Model();
        model.Handle(OverlayKey.Right);
        var size = model.Size;
        using var surface = SKSurface.Create(new SKImageInfo((int)size.Width * 2, (int)size.Height * 2, SKColorType.Bgra8888, SKAlphaType.Premul));
        model.Paint(surface.Canvas, 2);
        using var image = surface.Snapshot();
        using var bitmap = SKBitmap.FromImage(image);
        Assert.Equal(0, bitmap.GetPixel(2, 2).Alpha); // the corner is see-through
        // The first key's picture is blue where the key is.
        var inside = bitmap.GetPixel((int)((DeckOverlayModel.Margin + 14 + 70) * 2), (int)((DeckOverlayModel.Margin + 14 + 30 + 60) * 2));
        Assert.True(inside.Blue > inside.Red, $"expected the blue key picture, got {inside}");
        if (Environment.GetEnvironmentVariable("DOCKHAND_SCREENSHOTS") is { Length: > 0 } output)
        {
            using var png = image.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(Path.Combine(output, "deck-overlay.png"), png.ToArray());
        }
    }
}
