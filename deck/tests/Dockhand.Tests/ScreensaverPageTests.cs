using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Dockhand.Core.Configuration;
using Dockhand.Core.Rendering;
using Dockhand.Core.Runtime;
using Dockhand.Editor;
using SkiaSharp;
using Control = Dockhand.Device.Control;

namespace Dockhand.Tests;

/// <summary>The screensaver page: what its keys can show, and designing it in the editor.</summary>
public sealed class ScreensaverPageTests : EditorWindowTests
{
    private static readonly DateTime Now = new(2026, 12, 23, 9, 41, 0);

    private static ScreenSettings Parse(string screen) => ProfileJson.Parse($$"""{ "startPage": "main", "pages": { "main": {} }, "screen": {{screen}} }""").Screen!;

    private static byte[] Key(ScreenSettings settings, int key = 0) => DeckRuntime.ScreensaverKey(settings, key, 6, Now);

    private static string Picture(int width = 640, int height = 300)
    {
        var path = Path.Combine(Path.GetTempPath(), $"saver-{Guid.NewGuid():N}.png");
        using var cover = NowPlayingTests.Cover(width, height);
        using var png = cover.Encode();
        File.WriteAllBytes(path, png.ToArray());
        return path;
    }

    [Theory]
    [InlineData("""{ "action": "toggl.timer" }""")]
    [InlineData("""{ "action": "media.nowPlaying", "settings": { "label": "Secret" } }""")]
    [InlineData("""{ "show": "toggl.timer", "label": "Secret" }""")]
    [InlineData("""{ "show": "desk/live", "text": "Secret", "label": "Secret", "icon": "radio" }""")]
    [InlineData("""{ "show": "Text", "label": "Secret" }""")]
    [InlineData("""{ "label": "Secret", "seeThrough": false }""")]
    [InlineData("null")]
    public void Anything_else_written_into_the_profile_shows_only_the_background(string entry)
    {
        var empty = Key(Parse("""{ "screensaverBackground": "#0000ff", "keys": [] }"""));
        Assert.Equal(empty, Key(Parse($$"""{ "screensaverBackground": "#0000ff", "keys": [ {{entry}} ] }""")));
        Assert.NotEqual(empty, Key(Parse("""{ "screensaverBackground": "#0000ff", "keys": [ { "show": "text", "label": "Hello" } ] }""")));
    }

    [Fact]
    public void Older_profiles_keep_their_clock_and_date()
    {
        Assert.Equal([null, "clock", null, null, "date", null], new ScreenSettings().Tiles(3, 2).Select(t => t?.Show));
        Assert.All(new ScreenSettings { ScreensaverClock = false }.Tiles(3, 2), Assert.Null);
        Assert.All(new ScreenSettings { Keys = [] }.Tiles(3, 2), Assert.Null);
        Assert.False(new ScreenSettings { Keys = [] }.IsDefault); // "no clock" has to be saved
        Assert.Equal(15, new ScreenSettings { Keys = [.. Enumerable.Repeat<SaverTile?>(new SaverTile { Show = "date" }, 40)] }.Tiles(5, 3).Count);
    }

    [Fact]
    public void Tiles_lie_on_the_picture_and_a_picture_fills_its_key()
    {
        var picture = Picture();
        try
        {
            var plain = new ScreenSettings { ScreensaverBackground = "#ffffff", ScreensaverImage = "square", Keys = [] };
            SKColor Corner(SaverTile? tile, string background = "#ffffff")
            {
                plain.Keys = [tile];
                using var key = SKBitmap.Decode(DeckRuntime.ScreensaverKey(plain, 0, 6, Now));
                return key.GetPixel(2, 2);
            }
            Assert.Equal(SKColors.White, Corner(null));
            var shaded = Corner(new SaverTile { Show = SaverTile.Text, Label = "Hi" });
            Assert.InRange(shaded.Red, 100, 150); // darker, so that the words can be read, but still there
            Assert.InRange(Corner(new SaverTile { Show = SaverTile.Clock, SeeThrough = false }).Red, 0, 40);
            Assert.NotEqual(SKColors.White, Corner(new SaverTile { Show = SaverTile.Picture, Image = picture }));
            Assert.Equal(SKColors.White, Corner(new SaverTile { Show = SaverTile.Picture, Image = "/gone.png" }));
        }
        finally
        {
            File.Delete(picture);
        }
    }

    [Fact]
    public void It_is_drawn_only_as_often_as_something_on_it_changes()
    {
        TimeSpan Every(params SaverTile[] tiles) => DeckRuntime.SaverInterval(new ScreenSettings(), tiles);
        Assert.Equal(Timeout.InfiniteTimeSpan, Every(new SaverTile { Show = SaverTile.Text, Label = "Hi", Icon = "moon" }));
        Assert.Equal(TimeSpan.FromSeconds(1), Every(new SaverTile { Show = SaverTile.Clock }));
        var gif = Path.Combine(Path.GetTempPath(), $"saver-{Guid.NewGuid():N}.gif");
        File.WriteAllBytes(gif, TwoFrames);
        try
        {
            Assert.InRange(Every(new SaverTile { Show = SaverTile.Clock }, new SaverTile { Show = SaverTile.Picture, Image = gif }), TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(500));
            Assert.Equal(Timeout.InfiniteTimeSpan, Every(new SaverTile { Show = "toggl.timer", Image = gif }));
        }
        finally
        {
            File.Delete(gif);
        }
    }

    /// <summary>A 1×1 GIF with two frames of 100 ms.</summary>
    private static readonly byte[] TwoFrames =
    [
        .. "GIF89a"u8, 1, 0, 1, 0, 0x80, 0, 0, 0, 0, 0, 255, 255, 255,
        0x21, 0xF9, 4, 0, 10, 0, 0, 0, 0x2C, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 0x44, 1, 0,
        0x21, 0xF9, 4, 0, 10, 0, 0, 0, 0x2C, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 0x4C, 1, 0, 0x3B,
    ];

    [Fact]
    public void Pictures_on_keys_travel_with_an_export()
    {
        var (picture, archive) = (Picture(), Path.Combine(Path.GetTempPath(), $"saver-{Guid.NewGuid():N}.dockhand"));
        try
        {
            var screen = JsonSerializer.Serialize(new { keys = new object?[] { null, new { show = "picture", image = picture } } });
            Assert.Equal(1, ProfileArchive.Export($$"""{ "pages": { "main": {} }, "screen": {{screen}} }""", archive));
        }
        finally
        {
            File.Delete(picture);
            File.Delete(archive);
        }
    }

    [Fact]
    public Task The_page_is_designed_like_any_other_but_does_nothing()
    {
        var session = Session(Plain);
        string?[] Shows() => [.. Enumerable.Range(0, 6).Select(i => session.TileOf(Control.Key(i))?.Show)];
        return WithWindow(session, async d =>
        {
            session.Select(Control.Knob(0));
            await d.Click("SaverTab");
            Assert.True(session.OnSaver);
            Assert.False(session.Document.Dirty); // looking changes nothing
            Assert.Equal(Control.Key(0), session.Selected);
            Assert.Equal(["Tile_Saver_clock", "Tile_Saver_date", "Tile_Saver_text", "Tile_Saver_picture"], d.Tiles.Select(t => t.Name));
            Assert.Null(d.Try<Button>("PressNow"));
            Assert.False(d.Find<TextBox>("ShelfSearch").IsVisible);
            Assert.Equal([null, "clock", null, null, "date", null], Shows());

            await d.DragTo("Tile_Saver_text", Control.Key(0));
            Assert.Equal(["text", "clock", null, null, "date", null], Shows());
            d.Find<TextBox>("Field_label").Text = "Back at 14:00";
            await d.Settle();
            Assert.Equal("Back at 14:00", session.TileOf(Control.Key(0))!.Label);

            // The background's form was made before that; it must not bring the old text back.
            d.Window.GetLogicalDescendants().OfType<ComboBox>().Single().SelectedItem = ScreenSettings.Fit;
            await d.Settle();
            Assert.Equal((ScreenSettings.Fit, "Back at 14:00"), (session.Screen.ScreensaverFit, session.TileOf(Control.Key(0))!.Label));

            await d.DragTo("Tile_Saver_clock", Control.Knob(0)); // no screen there
            await d.DragTo("Tile_Saver_clock", Control.Button(1));
            Assert.Equal(["text", "clock", null, null, "date", null], Shows());

            session.Select(Control.Key(5));
            await d.Click("Tile_Saver_picture");
            Assert.Equal("picture", Shows()[5]);
            await d.Click("RemoveTile");
            Assert.Null(Shows()[5]);

            // Moving, copying and clearing work as on a page, but only with what belongs here.
            Assert.True(session.Move(Control.Key(0), Control.Key(1)));
            Assert.Equal(["clock", "text", null, null, "date", null], Shows());
            session.Copy(Control.Key(4));
            Assert.True(session.Paste(Control.Key(2)));
            Assert.False(session.CanPaste(Control.Knob(0)));
            Assert.Equal(["clock", "text", "date", null, "date", null], Shows());

            // Undo from another page leads back here.
            session.SelectPage("main");
            Assert.False(session.OnSaver);
            session.Copy(Control.Key(0));
            Assert.Equal("system.url", session.SelectedSlot is null ? session.SlotOf(Control.Key(0))!.Action : "system.url");
            session.Undo();
            await d.Settle();
            Assert.True(session.OnSaver);
            Assert.Equal(["clock", "text", null, null, "date", null], Shows());
            Assert.Equal("system.url", session.Document.Get("main", Control.Key(0))!.Action);
        });
    }

    [Fact]
    public Task An_action_copied_on_a_page_can_not_be_pasted_on_the_screensaver()
    {
        var session = Session(Plain);
        return WithWindow(session, async d =>
        {
            session.Copy(Control.Key(0));
            await d.Click("SaverTab");
            Assert.False(session.CanPaste(Control.Key(0)));
            Assert.False(session.Paste(Control.Key(0)));
            Assert.Null(session.TileOf(Control.Key(0)));

            // Trying the keys leads back to a page: nothing can be pressed here.
            await d.Click("DeckButton");
            Assert.True(session.OnSaver);
            session.TryKeys = true;
            Assert.False(session.OnSaver);
        });
    }

    [Fact]
    public Task Screenshots()
    {
        var picture = Picture();
        var screen = JsonSerializer.Serialize(new
        {
            screensaverImage = picture,
            screensaverAfterMinutes = 5,
            keys = new object?[] { new { show = "text", label = "Back at 14:00", icon = "coffee" }, new { show = "clock", withDate = true }, null, null, new { show = "date", seeThrough = false }, new { show = "picture", image = "moon" } },
        });
        return WithWindow(Session($$"""{ "startPage": "main", "pages": { "main": {}, "work": {}, "music": {} }, "screen": {{screen}} }"""), async d =>
        {
            await d.Click("SaverTab");
            d.Shot("saver-page.png");
            d.Hold("Tile_Saver_clock", d.At(d.Window.FrameOf(Control.Key(3))));
            d.Shot("saver-drag.png");
            d.Window.MouseUp(d.At(d.Window.FrameOf(Control.Key(3))), MouseButton.Left);
            d.Window.Width = d.Window.MinWidth;
            await d.Settle();
            d.Shot("saver-narrow.png");
            File.Delete(picture);
        }, height: 1000);
    }
}
