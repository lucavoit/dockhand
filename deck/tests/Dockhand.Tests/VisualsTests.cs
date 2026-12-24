using System.Text.Json;
using Dockhand.Actions.Desktop;
using Dockhand.Actions.Info;
using Dockhand.Core;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Core.Rendering;
using Dockhand.Core.Runtime;
using Dockhand.Device;
using Dockhand.Editor;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Dockhand.Tests;

/// <summary>Live states, day and night, album colors and movement: the drawing, and what reaches the deck.</summary>
public sealed class VisualsTests : IAsyncDisposable
{
    private static readonly DeviceModel Model = DeviceModels.Find(0x0300, 0x3002)!; // the AKP03E

    private readonly string _root = Path.Combine(Path.GetTempPath(), "deck-vis-" + Guid.NewGuid().ToString("N"));
    private readonly FakeDeviceSource _device = new(Model);
    private readonly Music _music = new();
    private IHost? _host;

    private sealed class Music : IGroupData
    {
        public GroupTrack? Now { get; set; }
        public void Prepare(string show) { }
        public IReadOnlyList<GroupMetric> Metrics() => [];
        public GroupTrack? Track() => Now;
    }

    /// <summary>A plain key in one color.</summary>
    private sealed class PlainAction : DeckAction<LabelSettings>
    {
        public override void RenderPlaceholder(KeyCanvas canvas) => canvas.Surface(baseColor: KeyCanvas.Color(Settings.Color ?? "#000000"));
    }

    /// <summary>A key whose state the test sets.</summary>
    [LiveState("calm", "Calm", "#34d399")]
    [LiveState("alarm", "Alarm", "#ef4444", LiveLook.Fill)]
    private sealed class AlarmAction : DeckAction
    {
        public static volatile bool Alarm;
        public override Task OnAppearAsync() { RedrawEvery(TimeSpan.FromMilliseconds(50)); return Task.CompletedTask; }
        public override void RenderPlaceholder(KeyCanvas canvas)
        {
            if (!canvas.Live(Alarm ? "alarm" : "calm", out _))
                canvas.Surface();
        }
    }

    private async Task<DeckRuntime> StartAsync(string profile, Action<DeckRuntime>? before = null)
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "profile.json");
        File.WriteAllText(path, profile);
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddDeckRuntime(new DeckPaths(path, Path.Combine(_root, "data")), _device);
        builder.Services.AddSingleton<IGroupData>(_music);
        builder.Services.AddDeckAction<PlainAction>("test.plain");
        builder.Services.AddDeckAction<AlarmAction>("test.alarm");
        _host = builder.Build();
        var runtime = _host.Services.GetRequiredService<DeckRuntime>();
        before?.Invoke(runtime);
        await _host.StartAsync();
        return runtime;
    }

    private List<byte[]> Sent(int key) => [.. _device.Stream!.Frames(Model.PacketSize).Where(f => f.Key == key).Select(f => f.Jpeg)];

    private static SKColor Middle(byte[] picture)
    {
        using var bitmap = SKBitmap.Decode(picture);
        return bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2);
    }

    private static bool Near(SKColor a, SKColor b, int by = 30) =>
        Math.Abs(a.Red - b.Red) < by && Math.Abs(a.Green - b.Green) < by && Math.Abs(a.Blue - b.Blue) < by;

    private bool Shows(int key, SKColor color) => Sent(key) is [.., var last] && Near(Middle(last), color);

    private const string TwoPages = """
        "pages": {
          "one": { "keys": [ { "action": "test.plain", "settings": { "color": "#ff0000" } }, { "action": "test.plain", "settings": { "color": "#ff0000" } } ] },
          "two": { "keys": [ { "action": "test.plain", "settings": { "color": "#0000ff" } }, null, { "action": "test.plain", "settings": { "color": "#0000ff" } } ] } }
        """;

    // ---- movement ----

    [Theory]
    [InlineData(MotionSettings.Flap), InlineData(MotionSettings.Slide), InlineData(MotionSettings.Deal), InlineData(MotionSettings.Fade)]
    public async Task A_page_change_moves_and_ends_on_the_new_page(string kind)
    {
        var runtime = await StartAsync($$"""{ "visuals": { "motion": { "page": "{{kind}}" } }, {{TwoPages}} }""");
        await Wait.Until(() => Shows(0, SKColors.Red) && Shows(1, SKColors.Red) && Shows(5, SKColors.Black));

        // A PC that stands still for a moment skips pictures, which is what it should do: the first key of
        // "deal" is done after 0.2 s. So one of a few changes has to move, but each must end right.
        var most = 0;
        for (var attempt = 0; attempt < 5 && most < 2; attempt++)
        {
            runtime.GoToPage("one");
            await Wait.Until(() => Shows(0, SKColors.Red) && Shows(1, SKColors.Red) && Shows(2, SKColors.Black));
            await Task.Delay(attempt == 0 ? 0 : 600); // until the way back is over
            var before = Sent(0).Count;
            runtime.GoToPage("two");
            await Wait.Until(() => Shows(0, SKColors.Blue) && Shows(1, SKColors.Black) && Shows(2, SKColors.Blue), because: "the new page is there");
            await Task.Delay(300);
            Assert.True(Shows(0, SKColors.Blue) && Shows(1, SKColors.Black) && Shows(2, SKColors.Blue), "nothing of the old page comes back");
            most = Sent(0).Count - before;
            Assert.InRange(most, 1, 8); // never more than planned
        }
        Assert.True(most >= 2, "no page change moved");
    }

    [Fact]
    public async Task Without_animations_a_page_change_is_one_picture()
    {
        var runtime = await StartAsync($$"""{ "visuals": { "motion": { "page": "none", "press": "none" } }, {{TwoPages}} }""");
        await Wait.Until(() => Shows(0, SKColors.Red));
        var before = Sent(0).Count;
        runtime.Simulate(new InputEvent(Control.Key(0), InputKind.Down));
        runtime.GoToPage("two");
        await Wait.Until(() => Shows(0, SKColors.Blue));
        await Task.Delay(200);
        Assert.Equal(1, Sent(0).Count - before);
    }

    [Fact]
    public async Task Quick_page_changes_end_on_the_last_page()
    {
        var runtime = await StartAsync("{ " + TwoPages + " }");
        await Wait.Until(() => Shows(0, SKColors.Red));
        for (var i = 0; i < 7; i++)
        {
            runtime.NextPage();
            await Task.Delay(40);
        }
        await Wait.Until(() => Shows(0, SKColors.Blue) && Shows(1, SKColors.Black) && Shows(2, SKColors.Blue));
        await Task.Delay(300);
        Assert.True(Shows(0, SKColors.Blue) && Shows(1, SKColors.Black));
    }

    [Theory]
    [InlineData(MotionSettings.Dip), InlineData(MotionSettings.Ripple), InlineData(MotionSettings.Bounce), InlineData(MotionSettings.Invert)]
    public async Task A_pressed_key_moves_alone_and_comes_to_rest(string kind)
    {
        var runtime = await StartAsync($$"""{ "visuals": { "motion": { "press": "{{kind}}" } }, {{TwoPages}} }""");
        await Wait.Until(() => Shows(0, SKColors.Red) && Shows(1, SKColors.Red));
        var (rest, before, other) = (Sent(0)[^1], Sent(0).Count, Sent(1).Count);
        // Looks through all pictures: on a busy PC the movement can be over before the next look at the last one.
        // If the PC stood still for the whole movement, there was none to see, so it may take another press.
        bool Moved() => Sent(0).Skip(before).Any(p => !p.AsSpan().SequenceEqual(rest));
        for (var attempt = 0; attempt < 5 && !Moved(); attempt++)
        {
            runtime.Simulate(new InputEvent(Control.Key(0), InputKind.Down));
            await Task.Delay(500);
        }
        Assert.True(Moved(), "no press moved the key");
        await Wait.Until(() => Sent(0)[^1].AsSpan().SequenceEqual(rest), because: "it comes to rest");
        Assert.Equal(other, Sent(1).Count);
    }

    [Fact]
    public async Task The_screensaver_ends_a_movement()
    {
        var runtime = await StartAsync("{ \"screen\": { \"screensaverBackground\": \"#00ff00\" }, " + TwoPages + " }");
        await Wait.Until(() => Shows(0, SKColors.Red));
        runtime.GoToPage("two");
        await Task.Delay(100);
        runtime.StartScreensaver();
        await Task.Delay(500);
        Assert.True(Shows(3, SKColors.Lime), "no key picture lands on the screensaver");
        runtime.StopScreensaver();
        await Wait.Until(() => Shows(0, SKColors.Blue));
    }

    [Fact]
    public async Task The_speed_check_counts_and_brings_the_page_back()
    {
        var runtime = await StartAsync("{ " + TwoPages + " }");
        await Wait.Until(() => Shows(0, SKColors.Red));
        var speed = await runtime.MeasureSpeedAsync(TimeSpan.FromMilliseconds(300));
        Assert.NotNull(speed);
        Assert.Equal(6, speed.Keys);
        Assert.True(speed.PicturesPerSecond > 0);
        Assert.InRange(speed.KilobytesPerKey, 0.5, 10);
        await Wait.Until(() => Shows(0, SKColors.Red));
    }

    // ---- live states ----

    [Fact]
    public async Task A_state_change_reaches_the_deck_and_can_be_turned_off()
    {
        AlarmAction.Alarm = false;
        await StartAsync("""{ "pages": { "main": { "keys": [ { "action": "test.alarm" }, { "action": "test.alarm", "live": { "alarm": { "color": "#0000ff" } } }, { "action": "test.alarm", "live": { "alarm": { "look": "icon" } } } ] } } }""");
        await Wait.Until(() => Shows(0, KeyCanvas.DefaultSurface));
        AlarmAction.Alarm = true;
        await Wait.Until(() => Shows(0, KeyCanvas.Color("#ef4444")) && Shows(1, SKColors.Blue));
        Assert.True(Shows(2, KeyCanvas.DefaultSurface), "this key only colors its icon");
        File.WriteAllText(Path.Combine(_root, "profile.json"), """{ "visuals": { "liveStates": false }, "pages": { "main": { "keys": [ { "action": "test.alarm" } ] } } }""");
        await Wait.Until(() => Shows(0, KeyCanvas.DefaultSurface), because: "live states are off");
        AlarmAction.Alarm = false;
    }

    [Fact]
    public void Every_state_of_the_built_in_keys_can_be_drawn_in_every_look()
    {
        using var catalog = new ActionCatalogView();
        var actions = catalog.Registry.All.Where(r => LiveStateAttribute.Of(r.ActionType).Count > 0).ToList();
        Assert.Equal(["audio.mute", "info.stats", "info.timer", "media.key", "toggl.timer"], actions.Select(a => a.Id).Order());
        foreach (var states in actions.Select(a => LiveStateAttribute.Of(a.ActionType)))
            foreach (var state in states)
                foreach (var preset in new[] { KeyStyle.Modern, KeyStyle.Glass, KeyStyle.Cartoon })
                    foreach (var look in state.Progress ? LiveLook.Measured : LiveLook.Simple)
                    {
                        var style = new KeyStyle { Preset = preset, Live = new LiveKey(states, new Dictionary<string, LiveLook> { [state.Id] = new() { Look = look, Color = "#3366ff" } }) };
                        KeyRenderer.RenderPreviewPng(c =>
                        {
                            Assert.True(c.Live(state.Id, out var shown, progress: 0.5f));
                            Assert.Equal(look, shown.Look);
                            Assert.True(preset != KeyStyle.Modern || look != LiveLook.Fill || Contrast.Between(c.IconColor(shown.Color), c.Face) > 2.9, "the icon can be seen on the fill");
                        }, style: style);
                    }
    }

    [Fact]
    public void Only_a_finished_timer_pulses_by_itself()
    {
        using var catalog = new ActionCatalogView();
        var pulsing = catalog.Registry.All.SelectMany(r => LiveStateAttribute.Of(r.ActionType).Where(s => s.Pulse).Select(s => $"{r.Id} {s.Id}"));
        Assert.Equal(["info.timer done"], pulsing);
        Assert.Equal(LiveLook.Frame, LiveStateAttribute.Of(typeof(AudioMuteAction)).Single(s => s.Id == "muted").Look);
    }

    [Theory]
    [InlineData(20, "#38bdf8"), InlineData(75, "#f59e0b"), InlineData(95, "#ef4444")]
    public void Pc_stats_rise_in_the_color_of_their_load(double load, string color)
    {
        var action = new StatsAction();
        action.Setup(null, null);
        action.Feed(load);
        var style = new KeyStyle { Live = new LiveKey(LiveStateAttribute.Of(typeof(StatsAction)), null) };
        using var picture = SKBitmap.Decode(KeyRenderer.RenderPreviewPng(action.Render, style: style));
        var filled = KeyCanvas.Mix(KeyCanvas.DefaultSurface, KeyCanvas.Color(color), 0.5f);
        Assert.True(Near(picture.GetPixel(6, 140), filled));
        Assert.True(Near(picture.GetPixel(6, (int)(144 * (1 - load / 100)) - 4), KeyCanvas.DefaultSurface), "above the level it is empty");
    }

    // ---- day and night ----

    [Theory]
    [InlineData("07:00", "19:00", 6, false), InlineData("07:00", "19:00", 7, true), InlineData("07:00", "19:00", 19, false)]
    [InlineData("20:00", "06:00", 23, true), InlineData("20:00", "06:00", 12, false), InlineData("soon", "19:00", 8, true)]
    public void The_day_can_start_and_end_at_any_time(string day, string night, int hour, bool isDay) =>
        Assert.Equal(isDay, new ThemeSettings { DayFrom = day, NightFrom = night }.IsDay(new TimeOnly(hour, 0)));

    [Fact]
    public async Task The_deck_turns_with_the_time_and_a_key_keeps_its_own_background()
    {
        var now = new DateTime(2026, 12, 23, 18, 59, 0);
        var runtime = await StartAsync("""
            { "brightness": 55, "visuals": { "theme": { "switch": "time", "night": { "palette": "harbour", "brightness": 40 } } },
              "pages": { "main": { "keys": [ { "action": "test.plain" }, { "action": "test.plain", "style": { "background": "#ff0000" } } ] } } }
            """, r => r.Clock = () => now);
        await Wait.Until(() => Shows(0, KeyCanvas.Color("#f7f7f5")) && Shows(1, SKColors.Red));
        Assert.Equal(100, runtime.Brightness);
        now = now.AddMinutes(1);
        await Wait.Until(() => Shows(0, KeyCanvas.Color("#0c2a35")));
        Assert.Equal(40, runtime.Brightness);
        Assert.True(Shows(1, SKColors.Red));
    }

    [Fact]
    public async Task The_deck_follows_windows()
    {
        bool? dark = false;
        var runtime = await StartAsync("""{ "visuals": { "theme": { "switch": "windows" } }, "pages": { "main": { "keys": [ { "action": "test.plain" } ] } } }""", r => r.WindowsIsDark = () => dark);
        await Wait.Until(() => Shows(0, KeyCanvas.Color("#f7f7f5")));
        dark = true;
        await Wait.Until(() => Shows(0, KeyCanvas.Color("#1a1b20")));
        Assert.Equal(70, runtime.Brightness);
    }

    [Theory]
    [InlineData("paper"), InlineData("sky"), InlineData("citrus"), InlineData("ink"), InlineData("harbour"), InlineData("ember")]
    [InlineData("Modern"), InlineData("Glass"), InlineData("Cartoon"), InlineData("Solarized"), InlineData("Monokai"), InlineData("Mocha")]
    public void Text_and_icons_can_be_read_on_every_palette(string palette)
    {
        var theme = Themes.BuiltIn.Concat(ThemeFiles.ReadyMade).FirstOrDefault(t => t.Name == palette).Theme
            ?? new DeckTheme { Day = DeckPalettes.Of(palette), Night = DeckPalettes.Of(palette) };
        foreach (var (preset, night) in new[] { KeyStyle.Modern, KeyStyle.Glass, KeyStyle.Cartoon }.SelectMany(p => new[] { (p, false), (p, true) }))
        {
            var style = (theme with { Look = preset }).StyleAt(night);
            KeyRenderer.RenderPreviewPng(c =>
            {
                c.Surface(Theme.Warn);
                foreach (var accent in new[] { Theme.Warn, Theme.Ok, Theme.Error, KeyCanvas.Color("#38bdf8") })
                    Assert.True(Contrast.Between(c.IconColor(accent), c.Face) >= 2.9, $"{palette} {preset} {accent}");
            }, style: style);
        }
    }

    // ---- album colors ----

    private static SKImage Cover(SKColor main, SKColor second, SKColor spot)
    {
        using var surface = SKSurface.Create(new SKImageInfo(300, 300));
        surface.Canvas.Clear(main);
        using var paint = new SKPaint { Color = second };
        surface.Canvas.DrawRect(0, 200, 300, 100, paint);
        paint.Color = spot;
        surface.Canvas.DrawCircle(150, 90, 45, paint);
        return surface.Snapshot();
    }

    [Fact]
    public void A_cover_gives_its_field_a_second_color_and_its_brightest_spot()
    {
        using var cover = Cover(new SKColor(20, 40, 120), new SKColor(150, 60, 120), new SKColor(255, 210, 40));
        var colors = AlbumColors.From(cover);
        Assert.True(Near(colors.Base, new SKColor(20, 40, 120)));
        Assert.True(Near(colors.Support, new SKColor(150, 60, 120)));
        Assert.True(Near(colors.Accent, new SKColor(255, 210, 40)));
        using var gray = Cover(SKColors.Gray, SKColors.Gray, SKColors.Gray);
        Assert.True(Near(AlbumColors.From(gray).Accent, SKColors.Gray)); // one color is enough
    }

    [Fact]
    public async Task The_deck_takes_the_songs_colors_and_gives_them_back()
    {
        AlarmAction.Alarm = true;
        using var cover = Cover(new SKColor(20, 40, 220), new SKColor(20, 40, 160), SKColors.Yellow);
        GroupTrack Song(bool playing) => new("Song", "Artist", cover, playing, TimeSpan.Zero, TimeSpan.Zero);
        await StartAsync("""{ "visuals": { "album": { "keys": "all" } }, "pages": { "main": { "keys": [ { "action": "test.plain" }, { "action": "test.alarm" } ] } } }""");
        await Wait.Until(() => Shows(0, SKColors.Black));
        _music.Now = Song(playing: true);
        await Wait.Until(() => Middle(Sent(0)[^1]) is { Blue: > 90, Red: < 40 }, because: "the key turned blue");
        Assert.True(Shows(1, KeyCanvas.Color("#ef4444")), "an alarm stays red");
        _music.Now = Song(playing: false);
        await Wait.Until(() => Shows(0, SKColors.Black), because: "paused");
        AlarmAction.Alarm = false;
    }

    // ---- profile ----

    [Fact]
    public void Older_profiles_stay_as_they_are()
    {
        var profile = ProfileJson.Parse("""{ "pages": { "main": { "keys": [ { "action": "audio.mute" } ] } } }""");
        Assert.Null(profile.Visuals);
        Assert.True(new ThemeSettings().NightAt(DateTime.Now, () => false)); // dark, as always
        Assert.Equal(AlbumSettings.None, new AlbumSettings().Keys);
        var json = JsonSerializer.Serialize(profile, ProfileJson.Options);
        Assert.DoesNotContain("visuals", json);
        Assert.DoesNotContain("\"live\"", json);
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }
}
