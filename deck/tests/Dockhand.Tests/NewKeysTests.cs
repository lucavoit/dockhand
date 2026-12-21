using System.Text.Json;
using Dockhand.Actions.Desktop;
using Dockhand.Actions.Info;
using Dockhand.Core.Configuration;
using Dockhand.Core.Rendering;
using SkiaSharp;

namespace Dockhand.Tests;

public sealed class NewKeysTests
{
    // 4×4 GIF: a red frame for 100 ms, then a blue one for 200 ms.
    private const string TwoFrameGif = "R0lGODlhBAAEAIEAAP8AAAAAAAAAAAAAACH/C05FVFNDQVBFMi4wAwEAAAAh+QQACgAAACwAAAAABAAEAAAICQABCBxIsCCAgAAh+QQBFAABACwAAAAABAAEAIEAAP8AAAAAAAAAAAAICQABCBxIsCCAgAA7";

    private static SKColor Pixel(SKImage image)
    {
        using var bitmap = SKBitmap.FromImage(image);
        return bitmap.GetPixel(1, 1);
    }

    [Fact]
    public void Gif_frames_follow_the_clock()
    {
        var gif = AnimatedImage.Decode(Convert.FromBase64String(TwoFrameGif))!;
        Assert.True(gif.IsAnimated);
        Assert.Equal([100, 200], gif.Durations);
        Assert.Equal(300, gif.LoopMs);
        Assert.Equal(TimeSpan.FromMilliseconds(100), gif.FrameInterval);
        Assert.True(Pixel(gif.FrameAt(TimeSpan.FromMilliseconds(50))).Red > 200);
        Assert.True(Pixel(gif.FrameAt(TimeSpan.FromMilliseconds(150))).Blue > 200);
        Assert.True(Pixel(gif.FrameAt(TimeSpan.FromMilliseconds(350))).Red > 200); // loops
    }

    [Fact]
    public void Gif_files_load_and_are_cached()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dockhand-{Guid.NewGuid():N}.gif");
        File.WriteAllBytes(path, Convert.FromBase64String(TwoFrameGif));
        try
        {
            var first = AnimatedImage.Load(path);
            Assert.NotNull(first);
            Assert.Same(first, AnimatedImage.Load(path));
            Assert.Null(AnimatedImage.Load(path + ".missing"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Timer_press_starts_and_pauses_double_press_and_hold_reset()
    {
        long now = 10_000;
        var timer = new TimerAction(() => now);
        async Task Press(long holdMs = 0)
        {
            await timer.OnKeyDownAsync();
            now += holdMs;
            await timer.OnKeyUpAsync();
        }

        await Press();
        Assert.True(timer.IsRunning);
        now += 1000;
        await Press();
        Assert.False(timer.IsRunning);

        now += 1000;
        await Press();               // start again
        now += 200;
        await Press();               // double press: reset
        Assert.False(timer.IsRunning);
        Assert.Equal(TimeSpan.Zero, timer.Shown);

        now += 1000;
        await Press();
        Assert.True(timer.IsRunning);
        now += 1000;
        await Press(holdMs: 1000);   // hold: reset
        Assert.False(timer.IsRunning);
        Assert.Equal(TimeSpan.Zero, timer.Shown);
    }

    [Fact]
    public void Screenshot_and_close_and_browser_settings_resolve()
    {
        foreach (var mode in new[] { "snip", "screen", "window", "clipboard" })
            Assert.NotEmpty(Dockhand.Actions.Desktop.WindowsInput.ParseChord(ScreenshotAction.Chord(mode)));
        Assert.Equal("spotify", CloseAction.ProcessName(" Spotify.exe ").ToLowerInvariant());

        var web = LaunchAction.StartInfo(new LaunchSettings { Path = "https://github.com", Browser = "firefox" });
        Assert.Equal("firefox", web.FileName);
        Assert.Equal(["https://github.com"], web.ArgumentList);
        Assert.Equal("https://github.com", LaunchAction.StartInfo(new LaunchSettings { Path = "https://github.com" }).FileName);
    }

    [Fact]
    public void Old_sleep_setting_still_reads_and_new_one_wins()
    {
        var old = JsonSerializer.Deserialize<Profile>("""{ "sleepAfterMinutes": 7 }""", ProfileJson.Options)!;
        Assert.Equal(7, old.EffectiveSleepMinutes);
        var both = JsonSerializer.Deserialize<Profile>("""{ "sleepAfterMinutes": 7, "screen": { "sleepAfterMinutes": 20, "screensaverAfterMinutes": 5 } }""", ProfileJson.Options)!;
        Assert.Equal(20, both.EffectiveSleepMinutes);
        Assert.Equal(5, both.Screen!.ScreensaverAfterMinutes);
        Assert.DoesNotContain("sleepAfterMinutes\": 0", JsonSerializer.Serialize(new Profile(), ProfileJson.Options));
    }
}
