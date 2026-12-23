using System.Text.Json;
using Dockhand.Actions.Desktop;
using Dockhand.Actions.Info;
using Dockhand.Actions.ShareNot;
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
        async Task Press()
        {
            await timer.OnKeyDownAsync();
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
        await Press();
        await timer.OnOwnExtraPressAsync(); // the runtime calls this on a double or long press
        Assert.False(timer.IsRunning);
        Assert.Equal(TimeSpan.Zero, timer.Shown);

        now += 1000;
        await Press();
        Assert.True(timer.IsRunning);
        now += 1000;
        await Press();
        await timer.OnOwnExtraPressAsync();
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

public sealed class ScriptAndStatsTests
{
    [Fact]
    public void Inline_scripts_are_encoded_and_files_run_from_their_folder()
    {
        var inline = Dockhand.Actions.Desktop.ScriptAction.StartInfo(new() { Script = "Write-Output 'hi \"there\"'" });
        Assert.Equal("powershell.exe", inline.FileName);
        var encoded = inline.ArgumentList[inline.ArgumentList.IndexOf("-EncodedCommand") + 1];
        Assert.Equal("Write-Output 'hi \"there\"'", System.Text.Encoding.Unicode.GetString(Convert.FromBase64String(encoded)));
        Assert.True(inline.RedirectStandardOutput);

        var folder = Path.Combine(Path.GetTempPath(), "scripts");
        var path = Path.Combine(folder, "backup.ps1");
        var file = Dockhand.Actions.Desktop.ScriptAction.StartInfo(new() { File = path, Shell = "pwsh", Hidden = false });
        Assert.Equal("pwsh.exe", file.FileName);
        Assert.Contains("-NoExit", file.ArgumentList);
        Assert.Equal(path, file.ArgumentList[file.ArgumentList.IndexOf("-File") + 1]);
        Assert.Equal(Path.GetFullPath(folder), file.WorkingDirectory);
    }

    [Fact]
    public void Stats_format_rates_and_read_disks()
    {
        Assert.Equal("1.5 MB/s", Dockhand.Actions.Desktop.SystemStats.Rate(1_500_000));
        Assert.Equal("12 KB/s", Dockhand.Actions.Desktop.SystemStats.Rate(12_000));
        var root = OperatingSystem.IsWindows() ? "C:" : "/";
        Assert.InRange(Dockhand.Actions.Desktop.SystemStats.DiskUsed(root)!.Value, 0, 100);
        Assert.Null(Dockhand.Actions.Desktop.SystemStats.DiskUsed("Q:\\does-not-exist"));
        _ = Dockhand.Actions.Desktop.SystemStats.Read(); // never throws, off Windows too
    }

    /// <summary>A 216×72 picture, left half red, right half lime, on 3×2 keys (432×288).</summary>
    [Theory]
    [InlineData("fill", 100, "10,5 red", "420,280 lime")]
    [InlineData("fit", 100, "10,20 blue", "10,144 red", "420,144 lime", "420,270 blue")]
    [InlineData("fit", 200, "10,5 red", "420,280 lime")]
    [InlineData("stretch", 100, "10,5 red", "210,280 red", "222,5 lime", "420,280 lime")]
    [InlineData("tile", 100, "10,5 red", "120,5 lime", "230,5 red", "10,280 red", "420,280 lime")]
    [InlineData("tile", 50, "10,5 red", "60,5 lime", "120,5 red")]
    [InlineData("center", 100, "100,144 blue", "120,144 red", "310,144 lime", "330,144 blue")]
    [InlineData("center", 50, "120,144 blue", "200,144 red")]
    public void Screensaver_picture_is_placed_like_a_wallpaper(string fit, int scale, params string[] pixels)
    {
        using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(216, 72));
        surface.Canvas.Clear(SkiaSharp.SKColors.Red);
        using (var lime = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.Lime })
            surface.Canvas.DrawRect(108, 0, 108, 72, lime);
        using var picture = surface.Snapshot();
        var settings = new ScreenSettings { ScreensaverFit = fit, ScreensaverScale = scale, ScreensaverBackground = "#0000ff", ScreensaverClock = false };
        Assert.False(settings.IsDefault);
        foreach (var expected in pixels)
        {
            var (at, name) = (expected.Split(' ')[0].Split(',').Select(int.Parse).ToArray(), expected.Split(' ')[1]);
            using var key = SkiaSharp.SKBitmap.Decode(Dockhand.Core.Rendering.KeyRenderer.RenderPreviewPng(c =>
                Dockhand.Core.Runtime.DeckRuntime.DrawScreensaver(c, settings, picture, null, at[0] / 144, at[1] / 144, 3, 2, default)));
            var pixel = key.GetPixel(at[0] % 144, at[1] % 144);
            var color = name switch { "red" => SkiaSharp.SKColors.Red, "lime" => SkiaSharp.SKColors.Lime, _ => SkiaSharp.SKColors.Blue };
            Assert.True(pixel == color, $"{fit} {scale}% at {at[0]},{at[1]}: {pixel}, not {name}");
        }
    }

    [Fact]
    public void Stats_press_opens_task_manager()
    {
        var start = Dockhand.Actions.Info.StatsAction.TaskManager;
        Assert.True(start.UseShellExecute); // without the shell, Windows refuses to start it with normal rights
        Assert.EndsWith("Taskmgr.exe", start.FileName);
        if (OperatingSystem.IsWindows())
            Assert.True(File.Exists(start.FileName), start.FileName);
    }
}
