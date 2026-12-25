using Avalonia.Controls;
using Dockhand.Core;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Core.Rendering;
using Dockhand.Core.Rendering.Scenes;
using Dockhand.Core.Runtime;
using Dockhand.Device;
using Dockhand.Editor;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SkiaSharp;
using Control = Dockhand.Device.Control;

namespace Dockhand.Tests;

/// <summary>Holiday themes: their dates, what wins over them, and what reaches the deck.</summary>
public sealed class HolidayTests : IAsyncDisposable
{
    private static readonly DeviceModel Model = DeviceModels.Find(0x0300, 0x3002)!;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "deck-hol-" + Guid.NewGuid().ToString("N"));
    private readonly FakeDeviceSource _device = new(Model);
    private IHost? _host;

    [LiveState("on", "On", "#34d399")]
    [LiveState("muted", "Muted", "#ef4444", LiveLook.Fill)]
    private sealed class MicAction : DeckAction
    {
        public static volatile bool Muted;
        public override Task OnAppearAsync() { RedrawEvery(TimeSpan.FromMilliseconds(100)); return Task.CompletedTask; }
        public override void RenderPlaceholder(KeyCanvas canvas)
        {
            if (!canvas.Live(Muted ? "muted" : "on", out _))
                canvas.Surface();
        }
    }

    private static HolidaySettings AllOn() => new() { Dates = Holiday.All.ToDictionary(h => h.Name, h => new HolidayDates { On = true, Before = h.Before, After = h.After }) };

    [Theory]
    [InlineData(2024, 3, 31), InlineData(2025, 4, 20), InlineData(2026, 4, 5), InlineData(2027, 3, 28), InlineData(2038, 4, 25), InlineData(2285, 3, 22)]
    public void Easter_is_worked_out_for_each_year(int year, int month, int day) => Assert.Equal(new DateOnly(year, month, day), Holiday.EasterSunday(year));

    [Theory]
    [InlineData("2026-10-16", null), InlineData("2026-10-17", "Halloween"), InlineData("2026-11-01", "Halloween"), InlineData("2026-11-02", null)]
    [InlineData("2026-11-30", null), InlineData("2026-12-01", "Christmas"), InlineData("2026-12-29", "Christmas"), InlineData("2026-12-30", "New Year")]
    [InlineData("2027-01-01", "New Year"), InlineData("2027-01-02", "New Year"), InlineData("2027-01-03", null)]
    [InlineData("2027-03-13", null), InlineData("2027-03-14", "Easter"), InlineData("2027-03-29", "Easter"), InlineData("2027-03-30", null)]
    public void Each_theme_comes_and_goes_on_its_days(string today, string? theme) => Assert.Equal(theme, Holiday.On(AllOn(), DateOnly.Parse(today))?.Holiday.Name);

    [Fact]
    public void The_nearer_holiday_shows_and_one_sent_away_stays_away_for_a_year()
    {
        var settings = AllOn();
        settings.Dates![Holiday.Christmas].After = 20;
        Assert.Equal(Holiday.NewYear, Holiday.On(settings, new DateOnly(2026, 12, 30))?.Holiday.Name);
        Assert.Equal(Holiday.Christmas, Holiday.On(settings, new DateOnly(2027, 1, 3))?.Holiday.Name); // still in Christmas' longer range
        settings.Skip = new DateOnly(2026, 12, 25);
        Assert.Null(Holiday.On(settings, new DateOnly(2026, 12, 24)));
        Assert.Equal(Holiday.NewYear, Holiday.On(settings, new DateOnly(2026, 12, 30))?.Holiday.Name);
        Assert.Equal(Holiday.Christmas, Holiday.On(settings, new DateOnly(2027, 12, 24))?.Holiday.Name);
        Assert.Null(Holiday.On(new HolidaySettings(), new DateOnly(2026, 12, 24))); // nothing comes on unless asked for
    }

    [Fact]
    public void A_page_and_a_key_with_an_own_look_win_over_a_holiday()
    {
        var profile = ProfileJson.Parse("""
            { "theme": "Glass", "pages": { "main": { "keys": [ { "action": "x" }, { "action": "x", "style": { "background": "#ff0000" } }, { "action": "x", "style": { "textColor": "#ff0000" } } ] }, "own": { "theme": "Cartoon" } } }
            """);
        Assert.Equal(["Christmas", "Cartoon", "Glass"], [Themes.NameFor(profile, "main", "Christmas"), Themes.NameFor(profile, "own", "Christmas"), Themes.NameFor(profile, "main")]);
        var style = Themes.StyleOf(profile, "main", night: true, "Christmas");
        SceneKey? Of(int key) => Themes.ForKey(style, profile.Pages["main"].Keys[key], key)!.Scene;
        Assert.Equal((2, 3, 2), (Of(2)!.Key, Of(2)!.Columns, Of(2)!.Rows));
        Assert.Null(Of(1));
        Assert.NotNull(Of(0));
        Assert.Null(Themes.StyleOf(profile, "own", true, "Christmas")!.Scene);
        Assert.Null(Themes.SaverStyle(profile, true, "Christmas")!.Scene); // the screensaver only takes the colors
    }

    [Fact]
    public void A_theme_made_earlier_under_the_same_name_is_kept()
    {
        var profile = ProfileJson.Parse("""{ "theme": "christmas", "themes": { "christmas": { "day": { "background": "#123456" } } }, "pages": { "main": { "theme": "Christmas" } } }""");
        Assert.Equal(("christmas 2", "christmas 2"), (profile.Theme, profile.Pages["main"].Theme));
        Assert.Equal("#123456", profile.Themes["christmas 2"].Day.Background);
    }

    [Fact]
    public void Text_and_icons_can_be_read_on_every_scene()
    {
        foreach (var (name, theme) in Themes.Holidays)
        {
            var scene = HolidayScene.Of(theme.Scene)!;
            Assert.True(theme.Day.Reads, name);
            var colors = theme.Day.Filled();
            Assert.All(colors[1..], c => Assert.True(Contrast.Between(c, scene.Halo) >= 3, $"{name} {c}"));
            Assert.Equal(colors[0], scene.Face);
        }
    }

    [Fact]
    public void Every_scene_moves_and_reacts_unless_told_not_to()
    {
        foreach (var (name, theme) in Themes.Holidays)
        {
            var scene = HolidayScene.Of(theme.Scene)!;
            static byte[] Png(SceneFace f, double t, double poke = -1) => KeyRenderer.RenderPreviewPng(f, t, poke);
            for (var key = 0; key < 6; key++)
            {
                var moving = new SceneFace(new SceneKey(scene, HolidaySettings.Full, key), null);
                var still = new SceneFace(new SceneKey(scene, HolidaySettings.None, key), null);
                Assert.Equal(Png(still, 1), Png(still, 9));
                Assert.NotEqual(Png(moving, 1), Png(moving, 1, 0.5));
            }
            Assert.Contains(Enumerable.Range(0, 6), k => !Png(new(new(scene, HolidaySettings.Full, k), null), 1).SequenceEqual(Png(new(new(scene, HolidaySettings.Full, k), null), 2.5)));
            var passes = Enumerable.Range(0, 120).Count(t => new SceneKey(scene, HolidaySettings.Calm).Moves(t));
            Assert.InRange(passes, 10, 90); // now and then
        }
    }

    [Fact]
    public void Pictures_for_looking_at()
    {
        if (Environment.GetEnvironmentVariable("DOCKHAND_SCREENSHOTS") is not { Length: > 0 } output)
            return;
        using var catalog = new ActionCatalogView();
        var profile = ProfileJson.Parse("""
            { "pages": { "main": { "keys": [ { "action": "system.url", "settings": { "url": "https://example.com", "label": "Board", "icon": "layout-dashboard" } }, { "action": "info.timer", "settings": { "label": "Tea", "minutes": 3 } }, { "action": "info.clock" },
              { "action": "system.launch", "settings": { "label": "Mixer", "icon": "sliders-horizontal" } }, { "action": "system.hotkey", "settings": { "keys": ["Win+Shift+S"], "label": "Snip", "icon": "camera" } }, { "action": "media.key" } ] } } }
            """);
        const int gap = 22, w = 3 * 144 + 2 * gap, h = 2 * 144 + gap;
        using var surface = SKSurface.Create(new SKImageInfo((w * 2 + 40) * 2, (h * 4 + 100) * 2));
        surface.Canvas.Clear(new SKColor(20, 20, 24));
        surface.Canvas.Scale(2);
        for (var i = 0; i < 4; i++)
        {
            for (var poked = 0; poked < 2; poked++)
            {
                var style = Themes.StyleOf(profile, Themes.Holidays[i].Theme, true);
                for (var key = 0; key < 6; key++)
                {
                    surface.Canvas.Save();
                    surface.Canvas.Translate(poked * (w + 40) + key % 3 * (144 + gap), i * (h + 30) + key / 3 * (144 + gap));
                    var slot = profile.Pages["main"].Keys[key];
                    catalog.OnScene(poked == 1 && key == 5 ? null : slot, style, profile, key, 6)!.Draw(surface.Canvas, poked == 0 ? 2.3 : 9.5, poked == 1 && key == 5 ? 0.5 : -1);
                    surface.Canvas.Restore();
                }
            }
        }
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(Path.Combine(output, "holiday-scenes.png"), data.ToArray());
    }

    // ---- on the deck ----

    private async Task<DeckRuntime> StartAsync(string profile, Action<DeckRuntime>? before = null)
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "profile.json");
        File.WriteAllText(path, profile);
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddDeckRuntime(new DeckPaths(path, Path.Combine(_root, "data")), _device);
        builder.Services.AddDeckAction<MicAction>("test.mic");
        _host = builder.Build();
        var runtime = _host.Services.GetRequiredService<DeckRuntime>();
        before?.Invoke(runtime);
        await _host.StartAsync();
        return runtime;
    }

    private List<byte[]> Sent(int key) => [.. _device.Stream!.Frames(Model.PacketSize).Where(f => f.Key == key).Select(f => f.Jpeg)];

    private static async Task Until(Func<bool> met, int seconds = 10)
    {
        for (var i = 0; i < seconds * 50 && !met(); i++)
            await Task.Delay(20);
        Assert.True(met());
    }

    private static SKColor Middle(byte[] picture)
    {
        using var bitmap = SKBitmap.Decode(picture);
        return bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2);
    }

    [Fact]
    public async Task The_scene_goes_on_until_the_deck_sleeps_and_returns_with_it()
    {
        var deck = await StartAsync("""{ "theme": "Christmas", "pages": { "main": { "keys": [ { "action": "test.mic" } ] } } }""");
        await Until(() => Sent(0).Count > 8 && Sent(5).Count > 8); // key 5 is empty and shows its piece as well
        deck.Sleep();
        await Task.Delay(200);
        var asleep = Sent(5).Count;
        await Task.Delay(600);
        Assert.Equal(asleep, Sent(5).Count);
        deck.Wake();
        await Until(() => Sent(5).Count > asleep + 5);
    }

    [Fact]
    public async Task Without_movement_the_deck_gets_nothing_to_do()
    {
        await StartAsync("""{ "theme": "New Year", "visuals": { "holidays": { "movement": "none" } }, "pages": { "main": { "keys": [ null ] } } }""");
        await Until(() => Sent(5).Count > 0);
        await Task.Delay(800);
        var before = Sent(5).Count;
        await Task.Delay(800);
        Assert.Equal(before, Sent(5).Count);
    }

    [Fact]
    public async Task Muted_is_red_over_every_scene()
    {
        MicAction.Muted = false;
        await StartAsync("""{ "theme": "Halloween", "pages": { "main": { "keys": [ { "action": "test.mic" } ] } } }""");
        await Until(() => Sent(0).Count > 0);
        Assert.False(Middle(Sent(0)[^1]) is { Red: > 200, Green: < 110 });
        MicAction.Muted = true;
        await Until(() => Middle(Sent(0)[^1]) is { Red: > 200, Green: < 110, Blue: < 110 });
        MicAction.Muted = false;
    }

    [Fact]
    public async Task A_holiday_begins_and_ends_by_itself_and_the_own_theme_returns()
    {
        var now = new DateTime(2026, 11, 30, 12, 0, 0);
        await StartAsync("""{ "theme": "Modern", "visuals": { "holidays": { "movement": "none", "dates": { "Christmas": { "on": true, "before": 24, "after": 4 } } } }, "pages": { "main": { "keys": [ null, { "action": "test.mic" } ] } } }""",
            r => r.Clock = () => now);
        await Until(() => Sent(0).Count > 0);
        Assert.True(Contrast.Luminance(Middle(Sent(0)[^1])) < 0.001); // an empty key is dark
        now = new DateTime(2026, 12, 1, 0, 0, 5);
        await Until(() => Middle(Sent(0)[^1]) is { Blue: > 60 });
        now = new DateTime(2026, 12, 30, 0, 0, 5);
        await Until(() => Contrast.Luminance(Middle(Sent(0)[^1])) < 0.001);
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }
}

/// <summary>Holiday themes in the editor.</summary>
public sealed class HolidayEditorTests : EditorWindowTests
{
    private const string Office = """
        { "startPage": "Office", "style": { "background": "#1a1b20" }, "pages": {
          "Office": { "keys": [ { "action": "audio.mute", "settings": { "device": "microphone" } }, { "action": "info.timer", "settings": { "label": "Tea", "minutes": 3 } }, { "action": "info.clock" },
                                { "action": "system.url", "settings": { "url": "https://example.com", "label": "Board", "icon": "layout-dashboard" } },
                                { "action": "system.hotkey", "settings": { "keys": ["Win+Shift+S"], "label": "Snip", "icon": "camera" } }, { "action": "system.hotkey", "settings": { "keys": ["Ctrl+Shift+M"], "label": "Chat", "icon": "message-circle" } } ],
                      "knobs": [ { "action": "deck.brightness" }, { "action": "media.volume" } ] } } }
        """;

    [Fact]
    public Task The_tour_through_the_holiday_themes()
    {
        var session = Session(Office);
        session.Clock = () => new DateTime(2026, 12, 24, 12, 0, 0);
        return WithWindow(session, async d =>
        {
            Profile Now() => session.Document.Profile;
            async Task Shot(string name, string? into = null)
            {
                if (into is not null)
                    d.Find<Avalonia.Controls.Control>(into).BringIntoView();
                await d.Settle();
                await Task.Delay(300);
                await d.Settle();
                d.Shot(name);
            }
            await d.Click("DeckButton");
            await d.Click("ChangeTheme");
            await d.Click("Theme_Halloween");
            Assert.Equal("Halloween", Now().Theme);
            Assert.True(session.SceneMoves);
            await Shot("holiday-1-choose.png", "OpenDates");
            await d.Click("Theme_NewYear");
            await Shot("holiday-1b-new-year.png");
            await d.Click("Theme_Easter");
            await Shot("holiday-1c-easter.png");
            await d.Click("Theme_Christmas");

            await d.Click("EditTheme");
            Assert.Null(d.Try<Button>("Color_Background"));
            await d.Click("ShowPress");
            await Shot("holiday-2-edit.png");
            await d.Click("Movement_calm");
            Assert.Equal(HolidaySettings.Calm, Now().Visuals!.Holidays!.Movement);
            await d.Click("Movement_none");
            Assert.False(session.SceneMoves);
            Assert.Null(d.Try<Button>("ShowPress"));
            await d.Click("Movement_full");
            Assert.Null(Now().Visuals); // as it was
            await d.Click("DeckBack");

            // By date: on, with the usual days, and with own ones.
            await d.Click("Theme_Modern");
            await d.Click("OpenDates");
            d.Find<ToggleSwitch>("Dates_Christmas").IsChecked = true;
            await d.Settle();
            Assert.Equal("On from 1 December until 29 December.", d.Find<TextBlock>("Range_Christmas").Text);
            Assert.Equal(("Modern", "Christmas"), (Now().Theme, session.ThemeName));
            d.Find<NumericUpDown>("Before_Christmas").Value = 10;
            await d.Settle();
            Assert.Equal("On from 15 December until 29 December.", d.Find<TextBlock>("Range_Christmas").Text);
            Assert.True(d.Find<Button>("Reset_Christmas").IsVisible);
            d.Find<ToggleSwitch>("Dates_Easter").IsChecked = true;
            await d.Settle();
            Assert.Equal("On from 14 March until 29 March 2027.", d.Find<TextBlock>("Range_Easter").Text);
            await Shot("holiday-3-dates.png");
            await d.Click("Reset_Christmas");
            Assert.Equal(24, Now().Visuals!.Holidays!.Dates!["Christmas"].Before);
            await d.Click("DeckBack");

            // Another theme sends the holiday away for this year, and choosing it brings it back.
            await d.Click("Theme_Glass");
            Assert.Equal(("Glass", "Glass"), (Now().Theme, session.ThemeName));
            await d.Click("Theme_Christmas");
            Assert.Equal(("Glass", "Christmas"), (Now().Theme, session.ThemeName));
            await d.Click("DeckBack");
            await Shot("holiday-4-deck.png");

            // Turned off on its own screen, the theme from before is back and that screen closes.
            await d.Click("EditTheme");
            d.Find<ToggleSwitch>("Dates_Christmas").IsChecked = false;
            await d.Settle();
            Assert.Equal((DeckScreen.Main, "Glass"), (session.ThemeScreen, session.ThemeName));
        }, height: 860);
    }
}
