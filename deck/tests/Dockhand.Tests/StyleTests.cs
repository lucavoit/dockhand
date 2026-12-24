using System.Text.Json;
using Dockhand.Core.Configuration;
using Dockhand.Core.Rendering;
using Dockhand.Device;
using Dockhand.Editor;
using SkiaSharp;

namespace Dockhand.Tests;

public sealed class StyleTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "deck-style-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Key_values_win_over_deck_values()
    {
        var deck = new KeyStyle { Font = "Inter", TextColor = "#ffffff", Background = "#000000" };
        var key = new KeyStyle { TextColor = "#ff0000", TextSize = 150 };
        var merged = KeyStyle.Merge(deck, key)!;
        Assert.Equal("Inter", merged.Font);
        Assert.Equal("#ff0000", merged.TextColor);
        Assert.Equal(150, merged.TextSize);
        Assert.Equal("#000000", merged.Background);
        Assert.Null(KeyStyle.Merge(null, new KeyStyle()));
        Assert.Same(deck, KeyStyle.Merge(deck, null));
    }

    [Fact]
    public void Background_and_text_colour_apply_to_any_action()
    {
        var style = new KeyStyle { Background = "#102030", TextColor = "#ff0000" };
        using var bitmap = Draw(style, c =>
        {
            c.Clear(SKColors.Black);
            c.Rect(0, 60, 144, 24, SKColors.White); // a white bar is not text: keeps its colour
            c.Text("HHHH", KeyCanvas.Center, 130, 30, SKColors.White);
        });
        Assert.Equal(new SKColor(0x10, 0x20, 0x30), bitmap.GetPixel(2, 2));
        Assert.Equal(SKColors.White, bitmap.GetPixel(72, 72));
        Assert.Contains(Pixels(bitmap, 120, 144), p => p.Red > 200 && p.Green < 60 && p.Blue < 60);
        Assert.DoesNotContain(Pixels(bitmap, 120, 144), p => p.Red > 200 && p.Green > 200 && p.Blue > 200);
    }

    [Fact]
    public void Coloured_text_keeps_its_colour()
    {
        var style = new KeyStyle { TextColor = "#ff0000" };
        using var bitmap = Draw(style, c =>
        {
            c.Clear(SKColors.Black);
            c.Text("HHHH", KeyCanvas.Center, 100, 40, new SKColor(0x34, 0xd3, 0x99));
        });
        Assert.DoesNotContain(Pixels(bitmap, 60, 110), p => p.Red > 200 && p.Green < 60);
        Assert.Contains(Pixels(bitmap, 60, 110), p => p.Green > 180);
    }

    [Fact]
    public void Text_size_scales_text()
    {
        static int Lit(SKBitmap b) => Pixels(b, 0, 144).Count(p => p.Red > 128);
        using var normal = Draw(null, c => { c.Clear(SKColors.Black); c.Text("Hello", KeyCanvas.Center, 80, 20, SKColors.White); });
        using var big = Draw(new KeyStyle { TextSize = 200 }, c => { c.Clear(SKColors.Black); c.Text("Hello", KeyCanvas.Center, 80, 20, SKColors.White); });
        Assert.True(Lit(big) > Lit(normal) * 2.5, $"{Lit(big)} vs {Lit(normal)}");
    }

    [Theory]
    [InlineData(KeyStyle.Modern)]
    [InlineData(KeyStyle.Glass)]
    [InlineData(KeyStyle.Cartoon)]
    public void Frames_leave_almost_the_whole_key_to_the_content(string preset)
    {
        var area = default(SKRect);
        using var _ = Draw(new KeyStyle { Preset = preset }, c =>
        {
            c.Surface(SKColors.Orange);
            area = c.Canvas.TotalMatrix.MapRect(new SKRect(0, 0, KeyCanvas.Size, KeyCanvas.Size));
        });
        Assert.True(area.Width >= 0.95f * KeyCanvas.Size - 0.01f, $"{preset}: {area.Width}");
    }

    [Fact]
    public void Icon_size_scales_icons_but_never_into_the_label()
    {
        static (float Y, float Size) Layout(KeyStyle? style, string label)
        {
            (float, float) result = default;
            using var _ = Draw(style, c => c.IconAndLabel((x, y, size) => result = (y, size), label, SKColors.White));
            return result;
        }
        Assert.Equal(74, Layout(null, "Mute").Size);
        Assert.Equal(37, Layout(new KeyStyle { IconSize = 50 }, "Mute").Size);
        Assert.Equal(92.5f, Layout(new KeyStyle { IconSize = 125 }, "Mute").Size);
        Assert.True(Layout(new KeyStyle { IconSize = 120 }, "").Size > Layout(null, "").Size);
        foreach (var textSize in new[] { 50, 100, 200 })
        {
            var (y, size) = Layout(new KeyStyle { IconSize = 200, TextSize = textSize }, "Two words");
            Assert.True(y - size / 2 >= 8);
            Assert.True(y + size / 2 <= 138 - 23 * textSize / 100f, $"text {textSize}%: icon ends at {y + size / 2}");
        }
        Assert.Equal(130, KeyStyle.Merge(new KeyStyle { IconSize = 130 }, new KeyStyle { TextSize = 90 })!.IconSize);
        Assert.NotEqual(Slot.StyleKey(new KeyStyle { IconSize = 130 }), Slot.StyleKey(new KeyStyle { IconSize = 140 })); // redraws on change
    }

    [Fact]
    public void Style_round_trips_through_the_profile_and_the_editor()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "profile.json");
        File.WriteAllText(path, """
            { "style": { "font": "Inter", "background": "#111111" },
              "pages": { "main": { "keys": [ { "action": "info.clock", "style": { "textColor": "#38bdf8" } } ] } } }
            """);
        var profile = ProfileJson.Parse(File.ReadAllText(path));
        Assert.Equal("Inter", profile.Themes[Themes.Mine].Font); // the deck's look is a theme now
        Assert.Null(profile.Style);
        Assert.Equal("#38bdf8", profile.Pages["main"].Keys[0]!.Style!.TextColor);

        using var session = new EditorSession(new DeckPaths(path, Path.Combine(_dir, "data")),
            client: new Dockhand.Core.Remote.DeckClient("dockhand-test-" + Guid.NewGuid().ToString("N")));
        var before = session.KeyImage(0);

        // Same values from the form: nothing changes.
        session.SetStyle(Control.Key(0), EditorSession.StyleValues(session.SlotOf(Control.Key(0))!.Style));
        session.SetSizes(100, 100);
        session.EditTheme(t => t with { Font = "Inter" });
        Assert.False(session.Document.Dirty);

        session.SetStyle(Control.Key(0), JsonSerializer.SerializeToElement(new { textColor = "#ff0000", textSize = 120 }));
        session.EditTheme(t => t with { Font = null, Day = t.Day with { Background = "#202020" } });
        session.SetSizes(130, 100);
        Assert.True(session.Document.Dirty);
        Assert.NotEqual(before, session.KeyImage(0));
        session.SaveIfDirty();

        var saved = ProfileJson.Parse(File.ReadAllText(path));
        Assert.Equal("#202020", saved.Themes[Themes.Mine].Day.Background);
        Assert.Null(saved.Themes[Themes.Mine].Font);
        Assert.Equal((130, null), (saved.Style!.TextSize, saved.Style.IconSize));
        Assert.Equal(120, saved.Pages["main"].Keys[0]!.Style!.TextSize);

        session.SetStyle(Control.Key(0), null);
        session.SetSizes(100, 100);
        session.SaveIfDirty();
        Assert.DoesNotContain("style", File.ReadAllText(path));
    }

    [Fact]
    public void Built_in_icons_load_search_and_draw()
    {
        Assert.True(IconLibrary.Entries.Count > 1500);
        Assert.Equal("mic", IconLibrary.Search("mic")[0].Name);
        Assert.Contains(IconLibrary.Search("microphone"), e => e.Name == "mic");
        Assert.Empty(IconLibrary.Search("zzzz-nothing"));
        Assert.Equal("brand:spotify", IconLibrary.Search("spotify", brands: true)[0].Name);
        Assert.DoesNotContain(IconLibrary.Search("mic", brands: true), e => !e.IsBrand);
        Assert.Equal(new SKColor(0x1E, 0xD7, 0x60), IconLibrary.KeyColor("brand:spotify"));
        Assert.NotEqual(new SKColor(0x18, 0x17, 0x17), IconLibrary.KeyColor("brand:github")); // too dark for a key: lightened
        Assert.Null(IconLibrary.KeyColor("mic"));
        using var bitmap = Draw(null, c =>
        {
            c.Clear(SKColors.Black);
            Assert.True(c.Icon("mic", KeyCanvas.Center, KeyCanvas.Center, 96, SKColors.White));
            Assert.False(c.Icon("not-an-icon", 0, 0, 10, SKColors.White));
        });
        Assert.Contains(Pixels(bitmap, 0, 144), p => p.Red > 200);
    }

    private static SKBitmap Draw(KeyStyle? style, Action<KeyCanvas> draw) =>
        SKBitmap.Decode(KeyRenderer.RenderPreviewPng(draw, style: style));

    private static IEnumerable<SKColor> Pixels(SKBitmap b, int y0, int y1)
    {
        for (var y = y0; y < Math.Min(y1, b.Height); y++)
            for (var x = 0; x < b.Width; x++)
                yield return b.GetPixel(x, y);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }
}
