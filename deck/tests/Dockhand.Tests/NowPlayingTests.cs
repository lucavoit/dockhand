using System.Text.Json;
using Dockhand.Actions.Media;
using Dockhand.Actions.Toggl;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Core.Rendering;
using Dockhand.Core;
using Dockhand.Device;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Dockhand.Tests;

public sealed class NowPlayingTests
{
    private sealed class FakeSource : IMediaSource
    {
        public event Action? Changed;
        public IReadOnlyList<MediaTrack> Tracks { get; set; } = [];
        public bool Broken { get; set; }
        public bool Disposed { get; private set; }
        public Task<IReadOnlyList<MediaTrack>> ReadAsync(CancellationToken ct) =>
            Broken ? throw new InvalidOperationException("no") : Task.FromResult(Tracks);
        public void Raise() => Changed?.Invoke();
        public void Dispose() => Disposed = true;
    }

    private static readonly string[] Looks =
        [.. typeof(NowPlayingSettings).GetProperty(nameof(NowPlayingSettings.Look))!
            .GetCustomAttributes(typeof(ChoicesAttribute), false).Cast<ChoicesAttribute>().Single().Values];

    internal static SKImage Cover(int width = 300, int height = 300)
    {
        using var surface = SKSurface.Create(new SKImageInfo(width, height));
        using var paint = new SKPaint { IsAntialias = true };
        paint.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(width, height),
            [new SKColor(0xFF, 0x7A, 0x59), new SKColor(0xC0, 0x3A, 0x8A), new SKColor(0x2B, 0x2F, 0x77)], SKShaderTileMode.Clamp);
        surface.Canvas.DrawPaint(paint);
        paint.Shader = null;
        paint.Color = new SKColor(0xFF, 0xE0, 0x8A);
        surface.Canvas.DrawCircle(width * 0.62f, height * 0.38f, height * 0.2f, paint);
        paint.Color = new SKColor(0x1A, 0x1C, 0x4A);
        for (var i = 0; i < 4; i++)
            surface.Canvas.DrawOval(width * (0.1f + i * 0.28f), height * 0.98f, width * 0.24f, height * (0.2f + i % 2 * 0.12f), paint);
        return surface.Snapshot();
    }

    internal static MediaTrack Song(bool playing = true, bool cover = true, string title = "Midnight Harbour", string artist = "The Paper Boats") =>
        new("Spotify.exe", title, artist, playing)
        {
            Cover = cover ? Cover() : null,
            Position = TimeSpan.FromSeconds(82),
            Length = TimeSpan.FromSeconds(214),
        };

    private static NowPlayingAction Action(object? settings = null, NowPlayingService? service = null)
    {
        var action = new NowPlayingAction(service ?? new NowPlayingService(() => null)) { Moment = TimeSpan.FromSeconds(1.3) };
        action.BindSettings(settings is null ? null : JsonSerializer.SerializeToElement(settings));
        return action;
    }

    private static byte[] Draw(NowPlayingAction action, MediaTrack? track, string preset = KeyStyle.Modern, int textSize = 100) =>
        KeyRenderer.RenderPreviewPng(c =>
        {
            if (track is null)
                action.Render(c);
            else
                action.Draw(c, track);
        }, style: new KeyStyle { Preset = preset, TextSize = textSize });

    [Fact]
    public void Every_look_draws_something_different_in_every_style()
    {
        foreach (var preset in new[] { KeyStyle.Modern, KeyStyle.Glass, KeyStyle.Cartoon })
        {
            var images = Looks.Select(look => Convert.ToBase64String(Draw(Action(new { look }), Song(), preset))).ToList();
            Assert.Equal(Looks.Length, images.Distinct().Count());
        }
    }

    [Fact]
    public void Looks_cope_with_missing_and_odd_data()
    {
        var songs = new[]
        {
            Song(cover: false),
            Song(title: "Pneumonoultramicroscopicsilicovolcanoconiosis und noch viel mehr Text", artist: ""),
            Song(title: "夜に駆ける 🎵", artist: "Кино"),
            Song(playing: false),
            Song() with { Length = TimeSpan.Zero },
            Song() with { Cover = Cover(640, 360) },
        };
        foreach (var look in Looks)
        {
            foreach (var song in songs)
                Assert.NotEmpty(Draw(Action(new { look }), song, KeyStyle.Cartoon, 150));
        }
    }

    [Theory]
    [InlineData("spotify:", "spotify")]
    [InlineData(@"C:\Users\me\AppData\Roaming\Spotify\Spotify.exe", "Spotify")]
    [InlineData("vlc", "vlc")]
    [InlineData("", null)]
    public void App_name_comes_from_a_link_or_a_program(string app, string? name) => Assert.Equal(name, NowPlayingAction.AppName(app));

    [Fact]
    public void Websites_follow_any_player_because_they_play_in_the_browser()
    {
        Assert.Null(NowPlayingAction.SessionNames(new NowPlayingSettings { App = "https://music.youtube.com" }, _ => null));
        Assert.Null(NowPlayingAction.SessionNames(new NowPlayingSettings { OnlyThisApp = false }, _ => null));
    }

    [Fact]
    public async Task Another_player_behind_a_link_is_recognised()
    {
        const string program = @"C:\Users\me\AppData\Local\Programs\Spotifast\spotifast.exe";
        Assert.Equal(["spotify"], NowPlayingAction.SessionNames(new NowPlayingSettings(), _ => null)!);
        var viaLink = NowPlayingAction.SessionNames(new NowPlayingSettings(), scheme => scheme == "spotify" ? program : null)!;
        Assert.Equal(["spotify", "spotifast"], viaLink);
        var direct = NowPlayingAction.SessionNames(new NowPlayingSettings { App = program }, _ => throw new InvalidOperationException("not a link"))!;
        Assert.Equal(["spotifast"], direct);

        var service = new NowPlayingService(() => new FakeSource { Tracks = [new("chrome.exe", "Video", "", true), new("spotifast.exe", "Song", "Band", true)] });
        await service.RefreshAsync(CancellationToken.None);
        Assert.Equal("Song", service.Find(viaLink)!.Title);
        Assert.Equal("Song", service.Find(direct)!.Title);
        // Same logo as Spotify itself while nothing plays.
        Assert.Equal(Draw(Action(), null), Draw(Action(new { app = program }), null));
    }

    [Fact]
    public async Task A_playing_track_wins_and_other_apps_are_left_out()
    {
        var source = new FakeSource
        {
            Tracks = [new("chrome.exe", "Video", "", true), new("SpotifyAB.SpotifyMusic_x!Spotify", "Song", "Band", false), new("vlc.exe", "Film", "", true)],
        };
        var service = new NowPlayingService(() => source);
        await service.RefreshAsync(CancellationToken.None);
        Assert.Equal("Song", service.Find(["spotify"])!.Title);
        Assert.Equal("Video", service.Find(null)!.Title);
        Assert.Null(service.Find(["foobar"]));
    }

    [Fact]
    public async Task A_broken_source_means_nothing_is_playing_not_a_broken_key()
    {
        var source = new FakeSource { Tracks = [Song()] };
        var service = new NowPlayingService(() => source);
        await service.RefreshAsync(CancellationToken.None);
        Assert.Single(service.Tracks);
        source.Broken = true;
        await service.RefreshAsync(CancellationToken.None);
        Assert.Empty(service.Tracks);
    }

    [Fact]
    public void Position_counts_on_while_playing_and_stops_at_the_end()
    {
        var past = System.Diagnostics.Stopwatch.GetTimestamp() - 10 * System.Diagnostics.Stopwatch.Frequency;
        var song = Song() with { ReadAt = past };
        Assert.InRange(song.PositionNow.TotalSeconds, 92, 95);
        Assert.Equal(82, (song with { Playing = false }).PositionNow.TotalSeconds);
        Assert.Equal(1f, (song with { Position = TimeSpan.FromSeconds(210) }).Progress);
        Assert.Null((song with { Length = TimeSpan.Zero }).Progress);
    }

    [Fact]
    public void Spotifys_frame_is_cut_off_but_normal_covers_stay_whole()
    {
        using var surface = SKSurface.Create(new SKImageInfo(300, 300));
        surface.Canvas.Clear(SKColors.Transparent);
        using var art = Cover(234, 234);
        surface.Canvas.DrawImage(art, 33, 0);
        Assert.Equal(234, CoverArt.WithoutSpotifyFrame(surface.Snapshot()).Width);
        Assert.Equal(300, CoverArt.WithoutSpotifyFrame(Cover()).Width);
    }

    [Fact]
    public async Task The_key_goes_from_logo_to_song_and_back()
    {
        var dir = Directory.CreateTempSubdirectory("dockhand-now").FullName;
        File.WriteAllText(Path.Combine(dir, "profile.json"), """{ "pages": { "main": { "keys": [ { "action": "media.nowPlaying" } ] } } }""");
        var source = new FakeSource();
        var connected = 0;
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddDeckRuntime(new DeckPaths(Path.Combine(dir, "profile.json"), Path.Combine(dir, "data")), new FakeDeviceSource(DeviceModels.All[0]) { Plugged = false });
        builder.Services.AddSingleton(new NowPlayingService(() => { connected++; return source; }));
        builder.Services.AddDeckService<NowPlayingService>(); // keeps the one above
        builder.Services.AddDeckAction<NowPlayingAction>("media.nowPlaying");
        using var host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            var runtime = host.Services.GetRequiredService<Dockhand.Core.Runtime.DeckRuntime>();
            string? Image() => runtime.Snapshot().Frames is { } f && f.GetValueOrDefault(0) is { } png ? Convert.ToBase64String(png) : null;
            await Wait.Until(() => connected == 1 && Image() is not null, because: "service started by the key");
            await Task.Delay(300, TestContext.Current.CancellationToken);
            var logo = Image();

            source.Tracks = [Song()];
            source.Raise();
            await Wait.Until(() => Image() != logo, because: "song shown");
            source.Tracks = [Song(playing: false)];
            source.Raise();
            await Wait.Until(() => Image() == logo, because: "logo when paused");
        }
        finally
        {
            await host.StopAsync(CancellationToken.None);
            Directory.Delete(dir, recursive: true);
        }
        Assert.True(source.Disposed);
    }

    /// <summary>Windows only: Windows is asked which program opens a kind of link.</summary>
    [Fact]
    public void Windows_names_the_program_behind_a_link()
    {
        if (!OperatingSystem.IsWindows())
            return;
        Assert.EndsWith(".exe", NowPlayingAction.LinkProgram("http"), StringComparison.OrdinalIgnoreCase);
        Assert.Null(NowPlayingAction.LinkProgram("dockhand-no-such-link"));
    }

    /// <summary>Windows only: Microsoft's interface can be loaded and asked, whatever is playing.</summary>
    [Fact]
    public async Task Windows_media_sessions_can_be_read()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
            return;
        using var source = new WindowsMediaSource();
        Assert.NotNull(await source.ReadAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>All looks in all three styles, and Toggl keys for spacing (only with DOCKHAND_SCREENSHOTS set).</summary>
    [Fact]
    public void Gallery()
    {
        var output = Environment.GetEnvironmentVariable("DOCKHAND_SCREENSHOTS");
        if (string.IsNullOrEmpty(output))
            return;
        var presets = new[] { KeyStyle.Modern, KeyStyle.Glass, KeyStyle.Cartoon };
        var keys = new List<(string? Name, Func<string, byte[]> Png)> { ("nothing", p => Draw(Action(), null, p)) };
        keys.AddRange(Looks.Select(look => ((string?)look, (Func<string, byte[]>)(p => Draw(Action(new { look }), Song(), p)))));
        keys.Add(("paused", p => Draw(Action(), Song(playing: false), p)));
        Sheet(Path.Combine(output, "now-playing.png"), keys, presets, 6);
        Sheet(Path.Combine(output, "now-playing-no-cover.png"),
            [.. Looks.Select(look => ((string?)look, (Func<string, byte[]>)(p => Draw(Action(new { look }), Song(cover: false), p))))], presets, 5);
        Sheet(Path.Combine(output, "toggl.png"), [.. TogglKeys(100), .. TogglKeys(130)], presets, 6);
    }

    private static List<(string?, Func<string, byte[]>)> TogglKeys(int textSize)
    {
        var service = new TogglService(null!);
        service.SetProjects([new(1, 9, "Web Shop", "#2da608", true)]);
        service.Apply([new(5, 9, 1, "x", DateTimeOffset.UtcNow.AddMinutes(-42), -1)]);
        (string?, Func<string, byte[]>) Key(object settings) => (null, preset =>
        {
            var action = new TogglSwitchAction(service);
            action.BindSettings(JsonSerializer.SerializeToElement(settings));
            return KeyRenderer.RenderPreviewPng(action.Render, style: new KeyStyle { Preset = preset, TextSize = textSize });
        });
        return
        [
            Key(new { projectId = 1, projectName = "Web Shop", projectColor = "#2da608", icon = "shopping-cart" }),
            Key(new { projectId = 2, projectName = "Data Editor", projectColor = "#0b83d9", icon = "pencil" }),
            Key(new { projectId = 3, projectName = "Infra", projectColor = "#9e5bd9", icon = "server" }),
            Key(new { projectId = 1, projectName = "Web Shop", projectColor = "#2da608" }),
            Key(new { projectId = 3, projectName = "Data Editor Next", projectColor = "#d94182" }),
            Key(new { icon = "square" }),
        ];
    }

    private static void Sheet(string path, List<(string? Name, Func<string, byte[]> Png)> keys, string[] presets, int cols)
    {
        const int cell = 144, gap = 16, caption = 26;
        var rows = (keys.Count + cols - 1) / cols;
        using var surface = SKSurface.Create(new SKImageInfo(cols * (cell + gap) + gap, presets.Length * (rows * (cell + gap + caption) + gap) + gap));
        surface.Canvas.Clear(new SKColor(0x0A, 0x0D, 0x14));
        using var font = new SKFont(SKTypeface.Default, 15);
        using var paint = new SKPaint { Color = new SKColor(0x97, 0xA1, 0xB3), IsAntialias = true };
        for (var p = 0; p < presets.Length; p++)
        {
            for (var i = 0; i < keys.Count; i++)
            {
                using var key = SKImage.FromEncodedData(keys[i].Png(presets[p]));
                var x = gap + i % cols * (cell + gap);
                var y = gap + p * (rows * (cell + gap + caption) + gap) + i / cols * (cell + gap + caption);
                surface.Canvas.Save();
                surface.Canvas.ClipRoundRect(new SKRoundRect(new SKRect(x, y, x + cell, y + cell), 14), antialias: true);
                surface.Canvas.DrawImage(key, x, y);
                surface.Canvas.Restore();
                if (keys[i].Name is { } name)
                    surface.Canvas.DrawText(name, x + cell / 2, y + cell + 20, SKTextAlign.Center, font, paint);
            }
        }
        using var png = surface.Snapshot().Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, png.ToArray());
    }
}
